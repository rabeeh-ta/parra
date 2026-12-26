using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// The person's own OpenAI API key, kept in Windows Credential Manager.
static class OpenAIKey {
    private const string Target = "Parra OpenAI API key";
    private const int Generic = 1, LocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential {
        public int Flags, Type;
        public string TargetName, Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);

    public static bool Exists => Read() != null;

    public static string Read() {
        if (!CredRead(Target, Generic, 0, out var pointer)) return null;
        try {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return credential.BlobSize == 0 ? null : Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2);
        } finally {
            CredFree(pointer);
        }
    }

    public static bool Save(string key) {
        var blob = Marshal.StringToCoTaskMemUni(key);
        try {
            var credential = new Credential {
                Type = Generic, TargetName = Target, UserName = "Parra", Persist = LocalMachine,
                Blob = blob, BlobSize = key.Length * 2
            };
            return CredWrite(ref credential, 0);
        } finally {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public static void Remove() => CredDelete(Target, Generic, 0);
}

/// One dictation through the OpenAI Realtime API. It connects when recording starts and streams audio
/// while the person talks, so letting go only has to commit the last moment of speech. If the live
/// connection fails, it uploads the whole recording to the file transcription endpoint instead.
sealed class OpenAIDictation : ILiveDictation {
    private static readonly Uri Service = new Uri("wss://api.openai.com/v1/realtime?intent=transcription");
    private const string LiveModel = "gpt-live-transcribe";
    private const string FileModel = "gpt-transcribe";
    /// About 100 ms of 24 kHz PCM16, so each message carries a useful amount of audio.
    private const int ChunkBytes = 4_800;

    private readonly SerialQueue queue = new SerialQueue();
    private readonly string key;
    private readonly WebSocket socket;
    private readonly Resampler resampler = new Resampler();
    private readonly Queue<string> outbox = new Queue<string>();
    /// Everything recorded, at 16 kHz, in case the live connection drops.
    private readonly MemoryStream recording = new MemoryStream();
    /// Resampled audio not yet sent.
    private readonly MemoryStream unsent = new MemoryStream();
    private readonly Dictionary<string, string> finished = new Dictionary<string, string>();
    private readonly TaskCompletionSource<string> result =
        new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool sending, configured, committed, liveFailed, fallingBack, closed;
    private string itemID;
    private CancellationTokenSource timeout;

    public string ServiceName => "OpenAI";
    public Task<string> Result => result.Task;

    public OpenAIDictation(string key) {
        this.key = key;
        socket = new WebSocket(Service, 10_000, ("Authorization", "Bearer " + key), ("User-Agent", "Parra/0.3"));
        queue.Post(() => {
            Receive();
            Send("{\"type\":\"session.update\",\"session\":{\"type\":\"transcription\",\"audio\":{\"input\":{"
                + "\"format\":{\"type\":\"audio/pcm\",\"rate\":24000},"
                + "\"transcription\":{\"model\":\"" + LiveModel + "\"},"
                + "\"turn_detection\":null}}}}");
        });
    }

    /// Adds 16 kHz mono PCM16 from the microphone.
    public void Append(byte[] chunk) => queue.Post(() => {
        if (committed || closed) return;
        recording.Write(chunk, 0, chunk.Length);
        if (liveFailed) return;
        Hold(resampler.Convert(chunk));
        if (configured && unsent.Length >= ChunkBytes) FlushAudio();
    });

    /// Recording is over: ask for the final transcript now, before any earlier dictation has pasted.
    public void Commit() => queue.Post(() => {
        if (committed || closed) return;
        committed = true;
        if (liveFailed) { FallBack(); return; }
        Hold(resampler.Convert(new byte[0], ending: true));
        if (configured) SendCommit();
        // Still connecting. Give it a moment, then upload the recording instead.
        StartTimeout(configured ? 10 : 3);
    });

    /// Drops a recording that won't be transcribed, closing the connection so nothing is billed.
    public void Cancel() => queue.Post(Close);

    // MARK: Live connection

    private void Send(string text) {
        outbox.Enqueue(text);
        Pump();
    }

    /// Sends one message at a time, so audio always arrives in order.
    private async void Pump() {
        if (sending) return;
        sending = true;
        try {
            while (!closed && !liveFailed && outbox.Count > 0) await socket.Send(outbox.Dequeue());
        } catch (Exception error) {
            FailLive("send: " + error.Message);
        }
        sending = false;
    }

    private void Hold(byte[] audio) => unsent.Write(audio, 0, audio.Length);

    private void FlushAudio() {
        var audio = unsent.ToArray();
        unsent.SetLength(0);
        for (var offset = 0; offset < audio.Length; offset += ChunkBytes * 3) {
            Send("{\"type\":\"input_audio_buffer.append\",\"audio\":\""
                + Convert.ToBase64String(audio, offset, Math.Min(ChunkBytes * 3, audio.Length - offset)) + "\"}");
        }
    }

    private void SendCommit() {
        FlushAudio();
        Send("{\"type\":\"input_audio_buffer.commit\"}");
    }

    private async void Receive() {
        try {
            while (!closed && !liveFailed) Handle(await socket.Receive());
        } catch (Exception error) {
            FailLive("connection: " + error.Message);
        }
    }

    private void Handle(string message) {
        if (closed || liveFailed) return;
        var json = Json.Read(message);
        var item = json.Text("item_id");
        switch (json.Text("type")) {
            case "session.updated":
                if (configured) return;
                configured = true;
                if (committed) {
                    SendCommit();
                    StartTimeout(10);
                } else {
                    FlushAudio();
                }
                break;
            case "input_audio_buffer.committed":
                itemID = item;
                if (itemID != null && finished.TryGetValue(itemID, out var text)) Deliver(text);
                break;
            case "conversation.item.input_audio_transcription.completed":
                if (item == null) return;
                finished[item] = json.Text("transcript") ?? "";
                if (item == itemID) Deliver(finished[item]);
                break;
            case "conversation.item.input_audio_transcription.failed":
                if (itemID == null || item == itemID) FailLive("transcription failed");
                break;
            case "error":
                FailLive(message);
                break;
        }
    }

    private void StartTimeout(double seconds) {
        timeout?.Cancel();
        timeout = queue.After(seconds, () => FailLive("timed out"));
    }

    /// The live path broke. Finish with an upload once recording ends.
    private void FailLive(string reason) {
        if (liveFailed || closed) return;
        liveFailed = true;
        Trace.WriteLine("Parra: OpenAI live transcription failed (" + reason + "); uploading the recording instead");
        timeout?.Cancel();
        socket.Close();
        if (committed) FallBack();
    }

    private async void FallBack() {
        if (fallingBack || closed) return;
        fallingBack = true;
        try {
            Deliver(await OpenAIVoice.TranscribeFile(recording.ToArray(), key, FileModel));
        } catch (Exception error) {
            Close();
            result.TrySetException(error);
        }
    }

    private void Deliver(string text) {
        Close();
        result.TrySetResult(text.Trim());
    }

    private void Close() {
        if (closed) return;
        closed = true;
        timeout?.Cancel();
        socket.Close(finished: true);
    }
}

/// Turns Parra's 16 kHz recording into the 24 kHz audio the Realtime API takes. One per dictation,
/// so the filter carries over between chunks without clicks.
sealed class Resampler {
    /// How many recorded samples shape each new one.
    private const int Span = 16;
    /// Three new samples cover the time of two recorded ones, so they land on thirds of a sample.
    private static readonly double[][] Weights = { WeightsAt(0), WeightsAt(1), WeightsAt(2) };

    /// Recorded samples still needed, starting with silence before the recording.
    private readonly List<short> samples = new List<short>(new short[Span / 2 - 1]);
    /// Where the next new sample falls, in thirds of a recorded sample.
    private int position = (Span / 2 - 1) * 3;

    public byte[] Convert(byte[] chunk, bool ending = false) {
        for (var index = 0; index + 1 < chunk.Length; index += 2) samples.Add(BitConverter.ToInt16(chunk, index));
        if (ending) samples.AddRange(new short[Span / 2]);
        var converted = new MemoryStream();
        for (; position / 3 + Span / 2 < samples.Count; position += 2) {
            var first = position / 3 - Span / 2 + 1;
            var weights = Weights[position % 3];
            var sum = 0.0;
            for (var index = 0; index < Span; index++) sum += samples[first + index] * weights[index];
            var sample = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(sum)));
            converted.Write(BitConverter.GetBytes(sample), 0, 2);
        }
        var used = position / 3 - Span / 2 + 1;
        samples.RemoveRange(0, used);
        position -= used * 3;
        return converted.ToArray();
    }

    /// A windowed sinc centred `thirds` of a sample after the middle, scaled to keep the volume.
    private static double[] WeightsAt(int thirds) {
        var weights = new double[Span];
        var total = 0.0;
        for (var index = 0; index < Span; index++) {
            var distance = index - (Span / 2 - 1) - thirds / 3.0;
            var window = 0.5 + 0.5 * Math.Cos(Math.PI * distance / (Span / 2 + 1));
            weights[index] = window * (distance == 0 ? 1 : Math.Sin(Math.PI * distance) / (Math.PI * distance));
            total += weights[index];
        }
        for (var index = 0; index < Span; index++) weights[index] /= total;
        return weights;
    }
}

static class OpenAIVoice {
    private static readonly Uri Service = new Uri("https://api.openai.com/v1/audio/transcriptions");

    /// Uploads a finished 16 kHz recording to the file transcription endpoint.
    public static async Task<string> TranscribeFile(byte[] audio, string key, string model) {
        var modelField = new ByteArrayContent(Encoding.UTF8.GetBytes(model));
        modelField.Headers.TryAddWithoutValidation("Content-Disposition", "form-data; name=\"model\"");
        using var request = new HttpRequestMessage(HttpMethod.Post, Service) {
            Content = CodexVoice.Form(modelField, CodexVoice.WavFile(audio))
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", "Parra/0.3");
        var (status, body) = await CodexVoice.Send(request);
        switch (status) {
            case >= 200 and < 300:
                var text = Json.Read(body).Text("text") ?? throw new VoiceFailure("OpenAI returned an unreadable transcript");
                return text.Trim();
            case 401: throw new VoiceFailure("OpenAI rejected your API key. Change it in Parra.");
            case 403: throw new VoiceFailure("Your OpenAI key can’t use " + model);
            case 429: throw new VoiceFailure("OpenAI rate limit or quota reached");
            default:
                var message = Json.Read(body).Object("error").Text("message");
                throw new VoiceFailure(message != null ? "OpenAI: " + message : "OpenAI returned HTTP " + status);
        }
    }
}

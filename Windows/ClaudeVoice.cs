using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

interface ITranscriptionHarness {
    /// Turns 16 kHz mono PCM16 into text.
    Task<string> Transcribe(byte[] audio);
}

/// A dictation that connects when recording starts and hears the audio as it's recorded.
interface ILiveDictation {
    string ServiceName { get; }
    /// Adds 16 kHz mono PCM16 from the microphone.
    void Append(byte[] chunk);
    /// Recording is over: ask for the final transcript.
    void Commit();
    /// The transcript, once it arrives.
    Task<string> Result { get; }
    /// Drops a recording that won't be transcribed.
    void Cancel();
}

/// A problem worth telling the person about, in words for them.
sealed class VoiceFailure : Exception {
    public VoiceFailure(string message) : base(message) {}
}

sealed class ClaudeVoice : ITranscriptionHarness {
    /// Where Claude Code keeps its sign-in on Windows.
    private static string CredentialsFile => Path.Combine(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
        ".credentials.json");

    private static string EnvironmentToken => Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN");

    /// Whether Claude Code has a sign-in to use.
    public static bool HasSignIn => EnvironmentToken != null || !string.IsNullOrEmpty(SignIn().Text("accessToken"));

    /// The sign-in, or null. The file can exist without one, since it also holds MCP sign-ins.
    private static Dictionary<string, object> SignIn() {
        try { return Json.Read(File.ReadAllText(CredentialsFile)).Object("claudeAiOauth"); }
        catch (Exception) { return null; }
    }

    internal static string Token() {
        if (EnvironmentToken is string token) return token;
        var signIn = SignIn();
        var accessToken = signIn.Text("accessToken");
        if (string.IsNullOrEmpty(accessToken)) throw new VoiceFailure("Sign in with claude auth login");
        if (signIn.Value("expiresAt") is object expiry
            && Convert.ToDouble(expiry) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) {
            throw new VoiceFailure("Open Claude Code to renew your sign-in");
        }
        return accessToken;
    }

    /// Sends a finished recording in one go. Used when a live dictation's connection drops.
    public Task<string> Transcribe(byte[] audio) {
        var queue = new SerialQueue();
        var transcript = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Post(async () => {
            try {
                var stream = new VoiceStream(Token(), live: false, queue);
                stream.Send(audio);
                stream.Close();
                transcript.SetResult(await stream.Transcript);
            } catch (Exception error) {
                transcript.SetException(error);
            }
        });
        return transcript.Task;
    }
}

/// One dictation through Claude Code's voice service. Like Claude Code, it streams audio while the
/// person talks, so when they let go the service has already heard nearly all of it. If the
/// connection drops, it sends the whole recording again on a new one once recording ends.
sealed class ClaudeDictation : ILiveDictation {
    private readonly SerialQueue queue = new SerialQueue();
    private readonly MemoryStream recording = new MemoryStream();
    private readonly TaskCompletionSource<string> result =
        new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    private VoiceStream stream;
    private bool committed, liveFailed, fallingBack, cancelled;

    public string ServiceName => Harness.Claude.Name;
    public Task<string> Result => result.Task;

    public ClaudeDictation() => queue.Post(Listen);

    private async void Listen() {
        try {
            stream = new VoiceStream(ClaudeVoice.Token(), live: true, queue);
            result.TrySetResult(await stream.Transcript);
        } catch (Exception error) {
            FailLive(error);
        }
    }

    public void Append(byte[] chunk) => queue.Post(() => {
        if (committed || cancelled || result.Task.IsCompleted) return;
        recording.Write(chunk, 0, chunk.Length);
        if (!liveFailed) stream?.Send(chunk);
    });

    public void Commit() => queue.Post(() => {
        if (committed || cancelled || result.Task.IsCompleted) return;
        committed = true;
        if (liveFailed) FallBack(); else stream?.Close();
    });

    public void Cancel() => queue.Post(() => {
        cancelled = true;
        stream?.Cancel();
    });

    private void FailLive(Exception error) {
        if (liveFailed || cancelled) return;
        liveFailed = true;
        Trace.WriteLine("Parra: Claude Voice live stream failed (" + error.Message + "); sending the recording again");
        stream = null;
        if (committed) FallBack();
    }

    private async void FallBack() {
        if (fallingBack || cancelled) return;
        fallingBack = true;
        try { result.TrySetResult(await new ClaudeVoice().Transcribe(recording.ToArray())); }
        catch (Exception error) { result.TrySetException(error); }
    }
}

/// One connection to Claude Code's voice service. All of its work runs on the queue.
sealed class VoiceStream {
    private static readonly Uri Service = new Uri("wss://api.anthropic.com/api/ws/speech_to_text/voice_stream"
        + "?encoding=linear16&sample_rate=16000&channels=1&endpointing_ms=300&utterance_end_ms=1000"
        + "&language=en&use_conversation_engine=true");

    private readonly SerialQueue queue;
    private readonly WebSocket socket;
    /// Whether audio arrives as it's recorded. If so, the service has caught up by the time
    /// recording ends, and the first endpoint after CloseStream marks the end, as in Claude Code.
    /// A finished recording sent in one go is far ahead of the service, so an endpoint then may
    /// only be a pause between sentences.
    private readonly bool live;
    private readonly TaskCompletionSource<string> completion =
        new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    /// Text and audio messages, as strings and byte arrays.
    private readonly Queue<object> outbox = new Queue<object>();
    private readonly List<string> segments = new List<string>();
    private string partial = "";
    private bool sending, closing, closed, finished;
    private CancellationTokenSource timeout, idle;

    /// Everything heard, once the service has caught up.
    public Task<string> Transcript => completion.Task;

    public VoiceStream(string token, bool live, SerialQueue queue) {
        this.live = live;
        this.queue = queue;
        socket = new WebSocket(Service, 12_000,
            ("Authorization", "Bearer " + token),
            ("User-Agent", "Parra/0.1"),
            ("x-app", "cli"),
            ("anthropic-client-platform", "Windows"));
        Receive();
        Enqueue("{\"type\":\"KeepAlive\"}");
    }

    /// Queues 16 kHz mono PCM16, sent in 100 ms messages.
    public void Send(byte[] audio) {
        if (closing) return;
        for (var offset = 0; offset < audio.Length; offset += 3_200) {
            var message = new byte[Math.Min(3_200, audio.Length - offset)];
            Buffer.BlockCopy(audio, offset, message, 0, message.Length);
            Enqueue(message);
        }
    }

    /// No more audio: ask for the rest of the transcript.
    public void Close() {
        if (closing) return;
        closing = true;
        Enqueue("{\"type\":\"CloseStream\"}");
    }

    public void Cancel() {
        if (!finished) ShutDown();
    }

    private void Enqueue(object message) {
        outbox.Enqueue(message);
        Pump();
    }

    /// Sends one message at a time, so audio always arrives in order.
    private async void Pump() {
        if (sending) return;
        sending = true;
        try {
            while (!finished && outbox.Count > 0) {
                var message = outbox.Dequeue();
                await (message is string text ? socket.Send(text) : socket.Send((byte[])message));
                if (closing && outbox.Count == 0 && !closed && !finished) {
                    closed = true;
                    CloseSent();
                }
            }
        } catch (Exception error) {
            Fail(error);
        }
        sending = false;
    }

    /// CloseStream is out. Wait for the transcript to settle, but not forever.
    private void CloseSent() {
        if (live) {
            // Claude Code's limits: give up after 1.5 s if nothing more arrives, or 5 s in all.
            timeout = queue.After(5, Finish);
            StartIdleTimeout(1.5);
        } else {
            // The service may still be working through the recording. Wait until it goes quiet.
            timeout = queue.After(30, Finish);
            StartIdleTimeout(3);
        }
    }

    private void StartIdleTimeout(double seconds) {
        idle?.Cancel();
        idle = queue.After(seconds, Finish);
    }

    private async void Receive() {
        try {
            while (!finished) Handle(Json.Read(await socket.Receive()));
        } catch (Exception error) {
            if (closed && socket.ClosedNormally) Finish(); else Fail(error);
        }
    }

    private void Handle(Dictionary<string, object> message) {
        if (finished) return;
        switch (message.Text("type")) {
            case "TranscriptText":
            case "TranscriptInterim":
                if (message.Text("data") is string text && text != "") partial = text;
                if (closed) {
                    // Still transcribing. Claude Code stops its 1.5 s wait here; a recording sent
                    // in one go restarts its quiet period instead.
                    if (live) idle?.Cancel(); else StartIdleTimeout(3);
                }
                break;
            case "TranscriptEndpoint":
                segments.Add(partial);
                partial = "";
                if (closed) {
                    if (live) Finish(); else StartIdleTimeout(3);
                }
                break;
            case "TranscriptError":
            case "error":
                Fail(new VoiceFailure("Claude Voice rejected the recording"));
                break;
        }
    }

    private void Finish() {
        if (finished) return;
        ShutDown();
        completion.SetResult(string.Join(" ", segments.Append(partial).Where(text => text != "")).Trim());
    }

    private void Fail(Exception error) {
        if (finished) return;
        ShutDown();
        completion.SetException(error);
    }

    private void ShutDown() {
        finished = true;
        timeout?.Cancel();
        idle?.Cancel();
        outbox.Clear();
        socket.Close();
    }
}

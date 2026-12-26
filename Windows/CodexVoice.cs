using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

sealed class CodexVoice : ITranscriptionHarness {
    private static readonly Uri Service = new Uri("https://chatgpt.com/backend-api/transcribe");

    /// Codex's sign-in file. Codex can use the Windows keyring instead, but only if asked to, and then
    /// it encrypts the sign-in for itself, so Parra can't use it.
    private static string AuthFile => Path.Combine(
        Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"),
        "auth.json");

    /// Whether Codex has a ChatGPT sign-in.
    public static bool HasSignIn => ChatGPTTokens() != null;

    /// The ChatGPT tokens Codex saved, or null when it's signed out or signed in with an API key.
    private static Dictionary<string, object> ChatGPTTokens() {
        Dictionary<string, object> auth;
        try { auth = Json.Read(File.ReadAllText(AuthFile)); }
        catch (Exception) { return null; }
        if (!(auth.Text("auth_mode") is null or "chatgpt" or "chatgptAuthTokens")) return null;
        var tokens = auth.Object("tokens");
        return string.IsNullOrEmpty(tokens.Text("access_token")) ? null : tokens;
    }

    public async Task<string> Transcribe(byte[] audio) {
        var tokens = ChatGPTTokens() ?? throw new VoiceFailure("Sign in with ChatGPT using codex login");
        using var request = new HttpRequestMessage(HttpMethod.Post, Service) {
            Content = Form(WavFile(audio))
        };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + tokens.Text("access_token"));
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("originator", "Codex Desktop");
        request.Headers.TryAddWithoutValidation("User-Agent", "Parra/0.2");
        if (tokens.Text("account_id") is string account && account != "") {
            request.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", account);
        }
        var (status, body) = await Send(request);
        switch (status) {
            case >= 200 and < 300:
                var text = Json.Read(body).Text("text") ?? throw new VoiceFailure("Codex Voice returned an unreadable transcript");
                return text.Trim();
            case 401: throw new VoiceFailure("Renew your ChatGPT sign-in with codex login");
            case 403: throw new VoiceFailure("Codex Voice access was denied");
            case 429: throw new VoiceFailure("Codex Voice is rate limited. Try again shortly.");
            default: throw new VoiceFailure("Codex Voice returned HTTP " + status);
        }
    }

    /// Sends a request that carries a sign-in or key: no cookies, and no following it to another address.
    public static async Task<(int status, string body)> Send(HttpRequestMessage request) {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) {
            Timeout = TimeSpan.FromSeconds(60)
        };
        request.Headers.ExpectContinue = false;
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync()));
    }

    public static HttpContent Form(params HttpContent[] fields) {
        var boundary = "parra-" + Guid.NewGuid();
        var form = new MultipartFormDataContent(boundary);
        foreach (var field in fields) form.Add(field);
        // .NET puts the boundary in quotes, which some servers don't expect.
        form.Headers.Remove("Content-Type");
        form.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
        return form;
    }

    /// The recording as a WAV upload named "file".
    public static HttpContent WavFile(byte[] audio) {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + audio.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write((short)1); // Mono
        writer.Write(16_000);
        writer.Write(32_000);
        writer.Write((short)2); // Bytes per frame
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(audio.Length);
        writer.Write(audio);
        var content = new ByteArrayContent(file.ToArray());
        content.Headers.TryAddWithoutValidation("Content-Disposition", "form-data; name=\"file\"; filename=\"dictation.wav\"");
        content.Headers.TryAddWithoutValidation("Content-Type", "audio/wav");
        return content;
    }
}

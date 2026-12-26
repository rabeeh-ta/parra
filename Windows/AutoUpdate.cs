using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

/// Installs a newer release without asking: downloads its Parra.exe and opens it. That copy installs
/// itself the same way a manual install does (see SelfInstall): it quits this one, replaces it,
/// reopens and deletes the download.
static class AutoUpdate {
    private const string Prefix = "Parra-update-";

    /// Downloads the new Parra and returns where it is, or null when any step fails.
    public static async Task<string> Prepare(Uri app) {
        var file = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid() + ".exe");
        try {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
            File.WriteAllBytes(file, await client.GetByteArrayAsync(app));
            if (FileVersionInfo.GetVersionInfo(file).ProductName == "Parra") return file;
        } catch (Exception error) {
            Trace.WriteLine("Parra: couldn't download the update (" + error.Message + ")");
        }
        Discard(file);
        return null;
    }

    /// Opens the downloaded Parra, which takes over from this copy.
    public static bool Launch(string file) {
        try {
            using var process = Process.Start(new ProcessStartInfo(file) { UseShellExecute = false });
            return process != null;
        } catch (Exception error) {
            Trace.WriteLine("Parra: couldn't open the update (" + error.Message + ")");
            Discard(file);
            return false;
        }
    }

    /// Deletes an update's download once the copy that ran from it has quit. Leaves any other file
    /// alone, such as a Parra.exe the person downloaded and may want to keep.
    public static async void Discard(string file) {
        if (!Path.GetFileName(file).StartsWith(Prefix) || Path.GetDirectoryName(file) != Path.GetTempPath().TrimEnd('\\')) return;
        for (var attempt = 0; attempt < 10; attempt++) {
            try { File.Delete(file); return; }
            catch (Exception) { await Task.Delay(1_000); }
        }
    }
}

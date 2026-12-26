using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

/// Opening a downloaded Parra installs it: Parra quits any older copy, copies itself into the person's
/// Programs folder, adds itself to Start, and reopens from there. No administrator needed.
static class SelfInstall {
    /// Passed to the installed copy, followed by the file it was installed from.
    public const string InstalledFlag = "--installed-from";
    /// What Windows Settings runs to remove Parra.
    public const string UninstallFlag = "--uninstall";
    /// The hidden window every running Parra has, so another copy can find it.
    public const string WindowTitle = "Parra messages";
    public const int ShowMessage = Win32.WM_APP + 1, QuitMessage = Win32.WM_APP + 2;

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Parra";
    private static readonly string Source = Assembly.GetExecutingAssembly().Location;
    private static readonly string Destination = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Parra\Parra.exe");
    private static readonly string StartShortcut = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Parra.lnk");

    /// Whether this copy is a release opened from somewhere else, such as Downloads. A local build isn't one.
    public static bool IsInstaller =>
        ReleaseUpdates.Current != null && !string.Equals(Source, Destination, StringComparison.OrdinalIgnoreCase);

    /// The file this copy was installed from, when this launch came from the installer.
    public static string InstalledFrom {
        get {
            var arguments = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(arguments, InstalledFlag);
            return index < 0 ? null : arguments.ElementAtOrDefault(index + 1) ?? "";
        }
    }

    /// Copies this app into Programs and opens the copy, which takes over. Returns false when it
    /// couldn't, so this copy carries on running instead.
    public static bool Install() {
        QuitOtherCopy();
        var previous = Destination + ".old";
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(Destination));
            File.Delete(previous);
            if (File.Exists(Destination)) File.Move(Destination, previous);
            // Only the bytes: the person already chose to open this copy, so Windows needn't ask
            // again for the installed one.
            File.WriteAllBytes(Destination, File.ReadAllBytes(Source));
            AddToStart();
            AddToInstalledApps();
            using var process = Process.Start(new ProcessStartInfo(Destination, InstalledFlag + " \"" + Source + "\"") { UseShellExecute = false });
        } catch (Exception error) {
            Trace.WriteLine("Parra: couldn't install (" + error.Message + ")");
            // Put the old copy back rather than leave nothing installed.
            try {
                if (File.Exists(previous)) {
                    File.Delete(Destination);
                    File.Move(previous, Destination);
                }
            } catch (Exception) {}
            return false;
        }
        try { File.Delete(previous); } catch (Exception) {} // The next install tries again.
        return true;
    }

    /// Removes Parra and everything it saved.
    public static void Uninstall() {
        var answer = MessageBox.Show("This also deletes your settings, your last transcripts and the OpenAI API key you saved in Parra, if any.",
                                     "Remove Parra?", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        QuitOtherCopy();
        Defaults.RemoveAll();
        OpenAIKey.Remove();
        File.Delete(StartShortcut);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        // A running app can't delete itself, so leave that to a command that waits for it to quit.
        var folder = Path.GetDirectoryName(Destination);
        var cleanUp = "/d /c ping -n 3 127.0.0.1 >nul & del \"" + Destination + "\" \"" + Destination + ".old\" & rmdir \"" + folder + "\"";
        Process.Start(new ProcessStartInfo("cmd.exe", cleanUp) {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
        })?.Dispose();
    }

    /// The hidden window of the Parra already running, or zero.
    public static IntPtr RunningCopy => Win32.FindWindow(null, WindowTitle);

    /// Quits an older Parra so it releases the shortcut and its file can be replaced.
    private static void QuitOtherCopy() {
        var window = RunningCopy;
        if (window == IntPtr.Zero) return;
        Win32.GetWindowThreadProcessId(window, out var id);
        try {
            using var other = Process.GetProcessById(id);
            Win32.PostMessage(window, QuitMessage, IntPtr.Zero, IntPtr.Zero);
            if (!other.WaitForExit(3_000)) {
                other.Kill();
                other.WaitForExit(1_000);
            }
        } catch (Exception) {} // It has already quit.
    }

    private static void AddToInstalledApps() {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Parra");
        key.SetValue("DisplayIcon", Destination);
        key.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(Source).FileVersion);
        key.SetValue("Publisher", "Parra");
        key.SetValue("InstallLocation", Path.GetDirectoryName(Destination));
        key.SetValue("EstimatedSize", (int)(new FileInfo(Source).Length / 1024));
        key.SetValue("UninstallString", "\"" + Destination + "\" " + UninstallFlag);
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
    }

    // MARK: Start menu

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink {}

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr data, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    private static void AddToStart() {
        var link = (IShellLink)new ShellLink();
        link.SetPath(Destination);
        link.SetDescription("Hold a key, talk, let go");
        ((IPersistFile)link).Save(StartShortcut, true);
    }
}

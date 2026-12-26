using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MenuItem = System.Windows.Forms.MenuItem;

/// Parra by the clock on the taskbar: the shortcut, the recording, and what becomes of it.
sealed class Parra {
    private sealed class Dictation {
        public byte[] Audio;
        public Harness Harness;
        /// Set when the audio streamed to the service while the person talked.
        public ILiveDictation Live;
        public PasteDestination Destination;

        public string ServiceName => Live?.ServiceName ?? Harness.Name;
        public Task<string> Transcribe() => Live?.Result ?? Task.Run(() => Harness.Provider.Transcribe(Audio));
    }

    private static Mutex onlyCopy;

    private readonly Microphone microphone = new Microphone();
    private readonly Indicator indicator = new Indicator();
    private Harness harness = Harness.Claude;
    private HwndSource messages;
    private TrayIcon tray;
    private Shortcut shortcut = Shortcut.Initial;
    private readonly List<Shortcut> customShortcuts = new List<Shortcut>();
    private HoldKey hotkey;
    private CapsLockKey capsLock;
    private object recording;
    private ILiveDictation liveDictation;
    private bool releasing, isTranscribing, configuringShortcut;
    private readonly Queue<Dictation> pendingDictations = new Queue<Dictation>();
    private MemoryStream audio = new MemoryStream();
    private double peak;
    private readonly List<string> history = new List<string>();
    private DispatcherTimer updateTimer;
    private UpdateStatus updateStatus = ReleaseUpdates.Current == null ? UpdateStatus.Unavailable : UpdateStatus.NotChecked;
    private Onboarding onboarding;
    private SettingsWindow settings;

    [STAThread]
    private static void Main(string[] arguments) {
        if (arguments.Contains(SelfInstall.UninstallFlag)) { SelfInstall.Uninstall(); return; }
        if (!SelfInstall.IsInstaller && !IsOnlyCopy()) return;
        // Drawing on the graphics card would load its whole driver, about 90 MB, for a few small windows.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var parra = new Parra();
        app.Startup += (_, _) => parra.Launch();
        app.Exit += (_, _) => parra.Stop();
        app.Run();
    }

    /// Opening Parra while it's running shows its Settings, since its icon can be hidden by Windows.
    private static bool IsOnlyCopy() {
        onlyCopy = new Mutex(true, "Parra", out var isFirst);
        if (isFirst) return true;
        AllowSetForegroundWindow(-1);
        Win32.PostMessage(SelfInstall.RunningCopy, SelfInstall.ShowMessage, IntPtr.Zero, IntPtr.Zero);
        return false;
    }

    /// The free harness is the default. A saved OpenAI API key is a paid, opt-in upgrade that takes over
    /// until the person picks a harness again.
    private static bool UsesOpenAIKey => Defaults.Flag("useOpenAIKey") && OpenAIKey.Exists;

    private async void Launch() {
        if (!SelfInstall.IsInstaller) { Start(); return; }
        // Opened from a download: install and hand over to that copy before taking the shortcut, so
        // the two never compete for it.
        indicator.Show("Installing Parra…");
        if (await Task.Run(SelfInstall.Install)) { Application.Current.Shutdown(); return; }
        indicator.Hide();
        if (!IsOnlyCopy()) { Application.Current.Shutdown(); return; }
        Start();
        MessageBox.Show("Parra runs from here for now. To try again, quit Parra and open this file once more.",
                        "Couldn’t install Parra", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Start() {
        messages = new HwndSource(new HwndSourceParameters(SelfInstall.WindowTitle) { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) });
        messages.AddHook(Receive);
        FollowForegroundWindow();
        if (ReleaseUpdates.Current != null) {
            CheckForUpdates();
            updateTimer = new DispatcherTimer(TimeSpan.FromHours(6), DispatcherPriority.Background, (_, _) => CheckForUpdates(), Dispatcher.CurrentDispatcher);
        }
        harness = Harness.Named(Defaults.Text("harness")) ?? Harness.Claude;
        history.AddRange(Defaults.List("history").Take(5));
        customShortcuts.AddRange(Defaults.List("customShortcuts").Select(Shortcut.FromSaved).Where(choice => choice != null));
        tray = new TrayIcon(FillMenu);

        var saved = Shortcut.FromSaved(Defaults.Text("shortcut"));
        if (!Register(saved ?? Shortcut.Initial)) {
            // Other apps like Ctrl+Alt+Space too. Without a choice to respect, use the next one that's free.
            if ((saved == null || saved.UsesCapsLock) && Shortcut.HoldOptions.Any(Register)) {
                indicator.Show((saved ?? Shortcut.Initial).Label + " unavailable · Using " + shortcut.Label, 5);
            } else {
                indicator.Show("Shortcut unavailable. Choose another in Parra Settings.", 4);
            }
        }
        var installedFrom = SelfInstall.InstalledFrom;
        if (!string.IsNullOrEmpty(installedFrom)) AutoUpdate.Discard(installedFrom);
        // Walk new people through setup; skip it for anyone already set up.
        if (installedFrom == null && Defaults.Flag("setupComplete")) return;
        if (SetupProbe.IsComplete) {
            Defaults.Set("setupComplete", true);
            if (installedFrom != null) indicator.Show("Parra is installed · " + shortcut.ReadyHint, 4);
        } else {
            ShowSetup();
        }
    }

    private void Stop() {
        updateTimer?.Stop();
        microphone.Stop();
        capsLock?.Dispose();
        hotkey?.Dispose();
        tray?.Dispose();
        messages?.Dispose();
    }

    private IntPtr Receive(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled) {
        switch (message) {
            case Win32.WM_HOTKEY:
                if (hotkey != null && (int)wParam == hotkey.Id) hotkey.Press();
                break;
            case SelfInstall.ShowMessage:
                ShowSettings();
                break;
            case SelfInstall.QuitMessage:
                Application.Current.Shutdown();
                break;
        }
        return IntPtr.Zero;
    }

    private void ShowSetup() {
        onboarding ??= new Onboarding(new Onboarding.Hooks {
            Shortcut = () => shortcut,
            Harness = () => harness,
            ChooseHarness = Use,
            UsesOpenAIKey = () => UsesOpenAIKey,
            SaveOpenAIKey = SaveOpenAIKey,
            UseOpenAIKey = () => Defaults.Set("useOpenAIKey", true),
            UseFreeHarness = () => Defaults.Set("useOpenAIKey", false),
            Finish = () => {
                Defaults.Set("setupComplete", true);
                indicator.Show(shortcut.ReadyHint, 3);
            },
            Close = () => onboarding = null
        });
        onboarding.Show();
    }

    private void ShowSettings() {
        if (settings == null) {
            settings = new SettingsWindow(new SettingsWindow.Hooks {
                Services = () => ServiceRows.State.Current(harness, UsesOpenAIKey),
                ChooseHarness = choice => {
                    Defaults.Set("useOpenAIKey", false);
                    Use(choice);
                },
                UseOpenAIKey = () => Defaults.Set("useOpenAIKey", true),
                SaveOpenAIKey = SaveOpenAIKey,
                RemoveOpenAIKey = () => {
                    OpenAIKey.Remove();
                    Defaults.Remove("useOpenAIKey");
                },
                Shortcut = () => hotkey != null || capsLock != null ? shortcut : null,
                CustomShortcuts = () => customShortcuts,
                SelectShortcut = ChooseShortcut,
                RecordShortcut = RecordShortcut,
                RemoveShortcut = RemoveShortcut,
                UpdateStatus = () => updateStatus,
                CheckForUpdates = () => CheckForUpdates(manual: true),
                OpenReleasePage = Open
            });
            settings.Window.Closed += (_, _) => settings = null;
        }
        settings.Show();
    }

    private static bool SaveOpenAIKey(string key) {
        if (!OpenAIKey.Save(key)) return false;
        Defaults.Set("useOpenAIKey", true);
        return true;
    }

    private static void Open(Uri page) => Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();

    // MARK: Menu

    private void FillMenu(System.Windows.Forms.Menu.MenuItemCollection items) {
        var usingKey = UsesOpenAIKey;
        var harnesses = Harness.All.Select(choice => new MenuItem(choice.IsInstalled ? choice.Name : choice.InstallMessage, (_, _) => SelectHarness(choice)) {
            RadioCheck = true, Checked = !usingKey && choice == harness
        });
        var key = new MenuItem(OpenAIKey.Exists ? "OpenAI API · Paid" : "Add OpenAI API Key…", (_, _) => SelectOpenAIKey()) {
            RadioCheck = true, Checked = usingKey
        };
        items.Add(new MenuItem("Harness", harnesses.Append(new MenuItem("-")).Append(key).ToArray()));
        items.Add(new MenuItem("History", history.Count == 0
            ? new[] { new MenuItem("No transcripts yet") { Enabled = false } }
            : history.Select(text => new MenuItem(MenuTitle(text), (_, _) => UseTranscript(text))).ToArray()));
        items.Add("-");
        if (ReleaseUpdates.Current != null) {
            var page = updateStatus.Page;
            var progress = updateStatus == UpdateStatus.Checking ? "Checking for Updates…" : "Installing Update…";
            if (page != null) items.Add("Download Update…", (_, _) => Open(page));
            else if (updateStatus.IsBusy) items.Add(new MenuItem(progress) { Enabled = false });
            else items.Add("Check for Updates…", (_, _) => CheckForUpdates(manual: true));
        }
        // Offer the guide only while something is missing; it comes back if access or sign-in is lost.
        if (!SetupProbe.IsComplete) items.Add("Set Up Parra…", (_, _) => ShowSetup());
        items.Add("Settings…", (_, _) => ShowSettings());
        items.Add("-");
        items.Add("Quit Parra", (_, _) => Application.Current.Shutdown());
    }

    private static string MenuTitle(string text) {
        // Counts whole letters, so one made of several characters, as in Malayalam, is never cut in half.
        var line = new StringInfo(Regex.Replace(text, @"\s+", " ").Trim());
        // An & would underline the letter after it.
        return (line.LengthInTextElements > 56 ? line.SubstringByTextElements(0, 56) + "…" : line.String).Replace("&", "&&");
    }

    private void SelectHarness(Harness choice) {
        if (recording != null) return;
        if (!choice.IsInstalled) { indicator.Show(choice.InstallMessage, 5); return; }
        Defaults.Set("useOpenAIKey", false);
        Use(choice);
    }

    private void SelectOpenAIKey() {
        if (recording != null) return;
        if (!OpenAIKey.Exists) { ShowSettings(); return; }
        Defaults.Set("useOpenAIKey", true);
        indicator.Show("Using your OpenAI API key", 2);
    }

    private void Use(Harness choice) {
        harness = choice;
        Defaults.Set("harness", choice.Name);
    }

    // MARK: Updates

    /// A manual check says how it went; the automatic ones stay quiet unless they find an update.
    private async void CheckForUpdates(bool manual = false) {
        if (ReleaseUpdates.Current == null || updateStatus.IsBusy) return;
        if (manual) updateStatus = UpdateStatus.Checking;
        ReleaseUpdates.Update update;
        try {
            update = await ReleaseUpdates.Current.Check();
        } catch (Exception) {
            if (!manual) return;
            updateStatus = UpdateStatus.CheckFailed;
            ShowDictationStatus("Couldn’t check for updates", 3);
            return;
        }
        if (updateStatus == UpdateStatus.Updating) return;
        if (update == null) {
            updateStatus = UpdateStatus.UpToDate;
            if (manual) ShowDictationStatus("Parra is up to date", 2);
            return;
        }
        if (manual) ShowDictationStatus("Downloading update…", 3);
        await InstallUpdate(update);
    }

    /// Nothing is being recorded, transcribed or pasted, so restarting Parra loses nothing.
    private bool IsIdle => recording == null && !isTranscribing && pendingDictations.Count == 0 && !configuringShortcut;

    /// Installs a newer release by itself, waiting until Parra is idle. If that fails, the menu
    /// and Settings offer the release page instead, and the next check tries again.
    private async Task InstallUpdate(ReleaseUpdates.Update update) {
        updateStatus = UpdateStatus.Updating;
        var app = await AutoUpdate.Prepare(update.App);
        while (app != null && !IsIdle) await Task.Delay(TimeSpan.FromSeconds(30));
        if (app == null || !AutoUpdate.Launch(app)) updateStatus = UpdateStatus.InstallFailed(update.Page);
    }

    // MARK: Shortcut

    private bool Register(Shortcut choice) {
        if (choice.UsesCapsLock) {
            if (capsLock != null) return true;
            var key = CapsLockKey.Start(ToggleRecording);
            if (key == null) return false;
            hotkey?.Dispose();
            hotkey = null;
            capsLock = key;
        } else {
            if (hotkey != null && choice.Equals(shortcut)) return true;
            var next = HoldKey.Register(messages.Handle, choice, Press, Release);
            if (next == null) return false;
            hotkey?.Dispose();
            hotkey = next;
            capsLock?.Dispose();
            capsLock = null;
        }
        shortcut = choice;
        return true;
    }

    private void ChooseShortcut(Shortcut choice) {
        if (recording == null && !configuringShortcut) Activate(choice);
    }

    private void RecordShortcut() {
        if (recording != null || configuringShortcut) return;
        configuringShortcut = true;
        // Free the active shortcut, so recording it again doesn't look like a conflict.
        hotkey?.Dispose();
        hotkey = null;
        var choice = new ShortcutRecorder(Shortcut.BuiltIns.Concat(customShortcuts).ToArray()).Run();
        configuringShortcut = false;
        if (choice != null && Activate(choice)) return;
        if (capsLock == null && !Register(shortcut)) indicator.Show("Shortcut unavailable. Choose another in Parra Settings.", 4);
    }

    private void RemoveShortcut(Shortcut choice) {
        if (recording != null || configuringShortcut || !customShortcuts.Remove(choice)) return;
        SaveCustomShortcuts();
        if (hotkey == null || !choice.Equals(shortcut)) {
            indicator.Show("Removed " + choice.Label, 2);
            return;
        }
        if (Shortcut.HoldOptions.Any(Register)) {
            indicator.Show("Removed · " + shortcut.ReadyHint, 3);
        } else {
            hotkey.Dispose();
            hotkey = null;
            shortcut = Shortcut.Initial;
            indicator.Show("Removed · Choose a new shortcut in Parra Settings", 4);
        }
        Defaults.Set("shortcut", shortcut.Saved);
    }

    private bool Activate(Shortcut choice) {
        if (!Register(choice)) {
            indicator.Show(choice.Label + (choice.UsesCapsLock ? " unavailable" : " is already in use"), 4);
            return false;
        }
        if (!choice.IsBuiltIn && !customShortcuts.Contains(choice)) {
            customShortcuts.Add(choice);
            if (customShortcuts.Count > 5) customShortcuts.RemoveAt(0);
            SaveCustomShortcuts();
        }
        Defaults.Set("shortcut", shortcut.Saved);
        indicator.Show(shortcut.ReadyHint, 2.5);
        return true;
    }

    private void SaveCustomShortcuts() => Defaults.Set("customShortcuts", customShortcuts.Select(choice => choice.Saved).ToArray());

    // MARK: Dictation

    private void ToggleRecording() {
        if (recording == null) Press(); else Release();
    }

    private void Press() {
        if (configuringShortcut || recording != null) return;
        var usingKey = UsesOpenAIKey;
        if (!usingKey && !harness.IsInstalled) { indicator.Show(harness.InstallMessage, 5); return; }
        if (!MicrophoneAccess.IsGranted) { indicator.Show("Allow microphone access in Windows Settings", 4); return; }
        if (Win32.OutranksParra(Win32.GetForegroundWindow())) {
            indicator.Show("Parra can’t type into apps running as administrator", 4);
            return;
        }
        var key = usingKey ? OpenAIKey.Read() : null;
        if (usingKey && key == null) { indicator.Show("Couldn’t read your OpenAI API key", 4); return; }
        // Connect now, so the audio streams while the person talks.
        ILiveDictation live = usingKey ? new OpenAIDictation(key) : harness == Harness.Claude ? new ClaudeDictation() : null;
        var id = new object();
        recording = id;
        liveDictation = live;
        audio = new MemoryStream();
        peak = 0;
        try {
            microphone.Start((chunk, level) => {
                if (recording != id) return;
                audio.Write(chunk, 0, chunk.Length);
                live?.Append(chunk);
                peak = Math.Max(peak, level);
                indicator.Append(level);
                if (audio.Length >= 32_000 * 120) Release();
            });
            indicator.Show();
        } catch (VoiceFailure error) {
            recording = null;
            liveDictation = null;
            live?.Cancel();
            indicator.Show(error.Message, 3);
        }
    }

    /// People let go as their last word ends, often a moment before. Keep listening briefly so it isn't clipped.
    private static readonly TimeSpan RecordingTail = TimeSpan.FromSeconds(0.4);

    private async void Release() {
        if (recording == null || releasing) return;
        releasing = true;
        await Task.Delay(RecordingTail);
        releasing = false;
        StopRecording();
    }

    private void StopRecording() {
        if (recording == null) return;
        microphone.Stop();
        recording = null;
        var live = liveDictation;
        liveDictation = null;
        if (audio.Length < 9_600) {
            live?.Cancel();
            indicator.Show(shortcut.TooShortHint, 2);
            return;
        }
        if (peak < 0.02) {
            live?.Cancel();
            indicator.Show("No speech detected", 2);
            return;
        }
        // Ask for the transcript now, even if an earlier dictation is still pasting.
        live?.Commit();
        pendingDictations.Enqueue(new Dictation { Audio = audio.ToArray(), Harness = harness, Live = live, Destination = new PasteDestination() });
        indicator.Show("Transcribing…");
        TranscribePending();
    }

    private async void TranscribePending() {
        if (isTranscribing) return;
        isTranscribing = true;
        while (pendingDictations.Count > 0) {
            var dictation = pendingDictations.Dequeue();
            try {
                await Finish(await dictation.Transcribe(), dictation);
            } catch (VoiceFailure error) {
                ShowDictationStatus(error.Message, 5);
            } catch (Exception error) {
                Trace.WriteLine("Parra: dictation failed (" + error + ")");
                ShowDictationStatus("Couldn’t reach " + dictation.ServiceName, 4);
            }
        }
        isTranscribing = false;
    }

    private void ShowDictationStatus(string message, double dismissAfter) {
        if (recording == null) indicator.Show(message, dismissAfter);
    }

    private async Task Finish(string text, Dictation dictation) {
        if (text == "") {
            ShowDictationStatus("No speech detected", 2);
            return;
        }
        history.Insert(0, text);
        if (history.Count > 5) history.RemoveAt(5);
        Defaults.Set("history", history.ToArray());
        var pasted = dictation.Destination.Paste(text);
        if (pasted == null) {
            ShowDictationStatus("Focus changed · Transcript saved to History", 4);
            return;
        }
        if (recording == null && pendingDictations.Count == 0) indicator.Hide();
        await pasted;
    }

    // MARK: History

    private delegate void ForegroundChanged(IntPtr hook, uint change, IntPtr window, int item, int child, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, ForegroundChanged callback, int process, int thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    /// The taskbar and the panel behind its arrow, which come to the front when the person opens Parra's menu.
    private static readonly string[] TaskbarWindows = {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"
    };
    private IntPtr lastWindow;
    private ForegroundChanged foregroundChanged;

    /// Remembers which window the person was in before they opened Parra's menu.
    private void FollowForegroundWindow() {
        lastWindow = Win32.GetForegroundWindow();
        foregroundChanged = (_, _, window, _, _, _, _) => {
            if (!TaskbarWindows.Contains(Win32.ClassName(window))) lastWindow = window;
        };
        // Skips Parra's own windows.
        SetWinEventHook(3, 3, IntPtr.Zero, foregroundChanged, 0, 0, 2);
    }

    /// Copies a History transcript, then pastes it where the cursor was before the menu opened.
    /// Unlike dictation, the text stays on the clipboard afterwards.
    private async void UseTranscript(string text) {
        if (!Clipboard.SetText(text)) { ShowDictationStatus("Another app is using the clipboard", 3); return; }
        Win32.SetForegroundWindow(lastWindow);
        // Give the app a moment to put the cursor back.
        await Task.Delay(150);
        if (!new PasteDestination().PasteClipboard()) ShowDictationStatus("Transcript copied", 1.5);
    }
}

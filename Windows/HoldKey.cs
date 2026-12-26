using System;
using System.Windows.Threading;

/// A shortcut held while talking. Windows only reports the press, so Parra watches for the release.
sealed class HoldKey : IDisposable {
    private static int lastId;

    private readonly IntPtr window;
    private readonly Shortcut shortcut;
    private readonly Action onPress, onRelease;
    private readonly DispatcherTimer watch;
    private KeyboardHook repeats;

    /// Matches the WM_HOTKEY messages that belong to this shortcut.
    public readonly int Id = ++lastId;

    private HoldKey(IntPtr window, Shortcut shortcut, Action onPress, Action onRelease) {
        this.window = window;
        this.shortcut = shortcut;
        this.onPress = onPress;
        this.onRelease = onRelease;
        watch = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Input, (_, _) => CheckRelease(), Dispatcher.CurrentDispatcher);
        watch.Stop();
    }

    /// Takes the shortcut, or returns null when Windows or another app already has it.
    public static HoldKey Register(IntPtr window, Shortcut shortcut, Action onPress, Action onRelease) {
        var key = new HoldKey(window, shortcut, onPress, onRelease);
        return Win32.RegisterHotKey(window, key.Id, shortcut.Modifiers | Win32.MOD_NOREPEAT, shortcut.Code) ? key : null;
    }

    public void Press() {
        if (watch.IsEnabled) return;
        // Someone who lets go of Ctrl and Alt first is still holding Space, which would now repeat
        // into their document. Keep it from typing until it comes up.
        repeats = new KeyboardHook((key, down) => down && key == shortcut.Code);
        watch.Start();
        onPress();
    }

    private void CheckRelease() {
        if (Win32.IsDown(shortcut.Code)) return;
        StopWatching();
        onRelease();
    }

    private void StopWatching() {
        watch.Stop();
        repeats?.Dispose();
        repeats = null;
    }

    public void Dispose() {
        StopWatching();
        Win32.UnregisterHotKey(window, Id);
    }
}

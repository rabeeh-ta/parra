using System;
using System.Windows.Threading;

/// Turns each physical Caps Lock tap into one start/stop toggle and keeps the
/// lock itself switched off, so Caps Lock acts as a dedicated dictation key.
sealed class CapsLockKey : IDisposable {
    private readonly KeyboardHook hook;
    private bool isDown;

    private CapsLockKey(Action onTap) {
        var main = Dispatcher.CurrentDispatcher;
        // Swallowing the key means Windows never toggles the lock or its light.
        hook = new KeyboardHook((key, down) => {
            if (key != Win32.VK_CAPITAL) return false;
            if (down && !isDown) main.BeginInvoke(onTap);
            isDown = down;
            return true;
        });
    }

    /// Takes over Caps Lock, or returns null when Windows refuses.
    public static CapsLockKey Start(Action onTap) {
        var key = new CapsLockKey(onTap);
        if (!key.hook.IsInstalled) return null;
        TurnOff();
        return key;
    }

    public void Dispose() => hook.Dispose();

    /// Switches the Caps Lock state (and its light) off if it's on.
    private static void TurnOff() {
        if ((Win32.GetKeyState(Win32.VK_CAPITAL) & 1) != 0) Win32.Send((Win32.VK_CAPITAL, true), (Win32.VK_CAPITAL, false));
    }
}

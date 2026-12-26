using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

/// Where the person was typing when they finished talking.
sealed class PasteDestination {
    /// Terminals that take Ctrl+V as a control character and paste with Shift+Insert: Git Bash and PuTTY.
    private static readonly string[] ShiftInsertWindows = { "mintty", "PuTTY" };
    /// A key no app uses. Pressed alongside Alt or Win, it stops them from opening a menu when they come up.
    private const uint Mask = 0xE8;

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInfo {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Win32.Rect CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);

    private readonly IntPtr window = Win32.GetForegroundWindow();
    private readonly IntPtr focus;

    public PasteDestination() => focus = FocusedControl(window);

    private static IntPtr FocusedControl(IntPtr window) {
        var info = new ThreadInfo { Size = Marshal.SizeOf(typeof(ThreadInfo)) };
        return GetGUIThreadInfo(Win32.GetWindowThreadProcessId(window, out _), ref info) ? info.Focus : IntPtr.Zero;
    }

    /// Whether Parra can still paste here: the window is in front, isn't Parra's own, and takes its keys.
    private bool IsReady {
        get {
            if (window == IntPtr.Zero || Win32.GetForegroundWindow() != window) return false;
            Win32.GetWindowThreadProcessId(window, out var process);
            return process != Process.GetCurrentProcess().Id && !Win32.OutranksParra(window);
        }
    }

    /// Pastes the current clipboard into the focused app, leaving the clipboard as it is.
    public bool PasteClipboard() => IsReady && PressPaste();

    /// Pastes text and puts the clipboard back. Returns null when the person has moved elsewhere,
    /// or a task that ends once the next paste can start.
    public Task Paste(string text) {
        if (!IsReady || focus != IntPtr.Zero && FocusedControl(window) != focus) return null;
        var previous = Clipboard.Read();
        if (previous == null || !Clipboard.LendText(text)) return null;
        var count = Clipboard.ChangeCount;
        // Windows opens the clipboard itself within 25 ms of a change. An app pasting at that moment gets nothing.
        Thread.Sleep(50);
        PressPaste();
        return Restore(previous, count);
    }

    private static async Task Restore(List<(uint, byte[])> previous, uint count) {
        // Let the destination consume this paste before another transcript uses the clipboard.
        await Task.Delay(700);
        if (Clipboard.ChangeCount == count) Clipboard.Restore(previous);
    }

    private bool PressPaste() {
        // The person may already be holding the shortcut for their next dictation. Lift those keys
        // for a moment, or the app would see Ctrl+Alt+V.
        var held = new[] {
            Win32.VK_LCONTROL, Win32.VK_RCONTROL, Win32.VK_LMENU, Win32.VK_RMENU,
            Win32.VK_LSHIFT, Win32.VK_RSHIFT, Win32.VK_LWIN, Win32.VK_RWIN
        }.Where(Win32.IsDown).ToArray();
        var (modifier, key) = ShiftInsertWindows.Contains(Win32.ClassName(window))
            ? (Win32.VK_LSHIFT, Win32.VK_INSERT) : (Win32.VK_LCONTROL, (uint)'V');
        var mask = held.Length == 0 ? new (uint, bool)[0] : new[] { (Mask, true), (Mask, false) };
        return Win32.Send(mask
            .Concat(held.Select(name => (name, false)))
            .Concat(new[] { (modifier, true), (key, true), (key, false), (modifier, false) })
            .Concat(held.Select(name => (name, true)))
            .Concat(mask).ToArray());
    }
}

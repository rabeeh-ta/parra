using System;
using System.Runtime.InteropServices;
using System.Threading;

/// Sees every key before apps do, and can keep one from reaching them. It has a thread of its own,
/// because Windows drops a hook that answers slowly.
sealed class KeyboardHook : IDisposable {
    private delegate IntPtr Callback(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Event {
        public uint Key, Scan, Flags, Time;
        public UIntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int kind, Callback callback, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    private static extern int GetMessage(IntPtr message, IntPtr window, uint first, uint last);
    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint thread, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string name);

    private readonly Func<uint, bool, bool> swallow;
    private readonly Callback callback;
    private uint thread;

    public bool IsInstalled { get; private set; }

    /// `swallow` gets each key and whether it went down, on the hook's thread. True keeps it from apps.
    public KeyboardHook(Func<uint, bool, bool> swallow) {
        this.swallow = swallow;
        callback = Handle;
        var ready = new ManualResetEventSlim();
        new Thread(() => {
            thread = GetCurrentThreadId();
            var hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            IsInstalled = hook != IntPtr.Zero;
            ready.Set();
            if (!IsInstalled) return;
            var message = Marshal.AllocHGlobal(64);
            while (GetMessage(message, IntPtr.Zero, 0, 0) > 0) {}
            Marshal.FreeHGlobal(message);
            UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Parra keyboard", Priority = ThreadPriority.Highest }.Start();
        ready.Wait();
    }

    public void Dispose() => PostThreadMessage(thread, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);

    private IntPtr Handle(int code, IntPtr message, IntPtr data) {
        if (code == 0) {
            var pressed = Marshal.PtrToStructure<Event>(data);
            // Bit 7 marks a key coming up. Parra's own key presses pass straight through.
            if (pressed.Extra != Win32.Signature && swallow(pressed.Key, (pressed.Flags & 0x80) == 0)) return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }
}

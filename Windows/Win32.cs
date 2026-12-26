using System;
using System.Runtime.InteropServices;
using System.Text;

/// The Windows calls more than one file needs. Calls only one file makes live in that file.
static class Win32 {
    public const int WM_HOTKEY = 0x0312, WM_QUIT = 0x0012, WM_APP = 0x8000;
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    public const uint VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12,
        VK_CAPITAL = 0x14, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_INSERT = 0x2D, VK_DELETE = 0x2E,
        VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_F1 = 0x70, VK_F8 = 0x77, VK_F24 = 0x87,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

    /// Marks the key presses Parra sends, so its own keyboard hook lets them through. Spells "Parr".
    public static readonly UIntPtr Signature = new UIntPtr(0x50617272);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(uint key);
    [DllImport("user32.dll")]
    public static extern short GetKeyState(uint key);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string windowClass, string title);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

    public static string ClassName(IntPtr window) {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    public static bool IsDown(uint key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    // MARK: Sending keys

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyPress {
        public ushort Key, Scan;
        public uint Flags, Time;
        public UIntPtr Extra;
        // Windows sizes this for a mouse event, the largest kind.
        public int Padding1, Padding2;
    }

    /// The key press is a struct of its own so it lines up on both 32-bit and 64-bit Windows.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input {
        public uint Type;
        public KeyPress Press;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint type);

    /// Sends key events in one go, so nothing the person types can land between them.
    public static bool Send(params (uint key, bool down)[] keys) {
        var inputs = Array.ConvertAll(keys, item => new Input {
            Type = 1,
            Press = new KeyPress {
                Key = (ushort)item.key,
                Scan = (ushort)MapVirtualKey(item.key, 0),
                Flags = (item.down ? 0u : 2u) | (item.key is VK_INSERT or VK_RCONTROL or VK_RMENU or VK_LWIN or VK_RWIN ? 1u : 0u),
                Extra = Signature
            }
        });
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input))) == inputs.Length;
    }

    // MARK: Administrator apps

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int process);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr information, int length, out int needed);
    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    /// Whether the window belongs to an app running with more rights than Parra, such as one opened
    /// as administrator. Windows hides the keyboard from Parra there, and refuses its paste.
    public static bool OutranksParra(IntPtr window) {
        GetWindowThreadProcessId(window, out var id);
        if (id == 0) return false;
        var process = OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5;
        try { return Integrity(process) > Integrity(GetCurrentProcess()); }
        finally { CloseHandle(process); }
    }

    private static int Integrity(IntPtr process) {
        // Only a process above ours keeps its token from us.
        if (!OpenProcessToken(process, 8, out var token)) return int.MaxValue;
        var information = Marshal.AllocHGlobal(256);
        try {
            if (!GetTokenInformation(token, 25, information, 256, out _)) return 0;
            return Marshal.ReadInt32(GetSidSubAuthority(Marshal.ReadIntPtr(information), 0));
        } finally {
            Marshal.FreeHGlobal(information);
            CloseHandle(token);
        }
    }
}

namespace System.Runtime.CompilerServices {
    /// C# records need this type, which .NET Framework is too old to have.
    static class IsExternalInit {}
}

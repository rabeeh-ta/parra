using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

/// The clipboard, one format at a time. .NET's own clipboard can't put back everything it reads.
static class Clipboard {
    private const uint UnicodeText = 13;
    // Marks Windows and clipboard managers respect, so a dictation passing through isn't kept in Win+V
    // or copied to the person's other devices.
    private static readonly uint[] Private = {
        RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
        RegisterClipboardFormat("CanIncludeInClipboardHistory"),
        RegisterClipboardFormat("CanUploadToCloudClipboard")
    };

    /// Goes up whenever anything changes the clipboard.
    public static uint ChangeCount => GetClipboardSequenceNumber();

    public static bool SetText(string text) => Write(new[] { (UnicodeText, TextData(text)) });

    /// Puts text on the clipboard for a moment, without leaving a trace of it.
    public static bool LendText(string text) => Write(new[] { (UnicodeText, TextData(text)) }.Concat(Private.Select(format => (format, new byte[4]))));

    /// Everything on the clipboard, or null when another app is holding it.
    public static List<(uint format, byte[] data)> Read() {
        if (!Open()) return null;
        try {
            var items = new List<(uint, byte[])>();
            for (var format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format)) {
                if (!IsMemory(format)) continue;
                var handle = GetClipboardData(format);
                var pointer = handle == IntPtr.Zero ? IntPtr.Zero : GlobalLock(handle);
                if (pointer == IntPtr.Zero) continue;
                var data = new byte[(long)GlobalSize(handle)];
                Marshal.Copy(pointer, data, 0, data.Length);
                GlobalUnlock(handle);
                items.Add((format, data));
            }
            return items;
        } finally {
            CloseClipboard();
        }
    }

    /// Puts back what Read found. It was in the clipboard history before, so it needn't go in twice.
    public static void Restore(List<(uint format, byte[] data)> items) {
        var missing = Private.Where(format => items.All(item => item.format != format)).Select(format => (format, new byte[4]));
        Write(items.Count == 0 ? items : items.Concat(missing));
    }

    private static bool Write(IEnumerable<(uint format, byte[] data)> items) {
        if (!Open()) return false;
        try {
            EmptyClipboard();
            var written = true;
            foreach (var (format, data) in items) {
                var handle = GlobalAlloc(2, (UIntPtr)Math.Max(1, data.Length));
                var pointer = GlobalLock(handle);
                Marshal.Copy(data, 0, pointer, data.Length);
                GlobalUnlock(handle);
                // Windows owns the memory once it accepts it.
                if (SetClipboardData(format, handle) != IntPtr.Zero) continue;
                GlobalFree(handle);
                written = false;
            }
            return written;
        } finally {
            CloseClipboard();
        }
    }

    /// Only one app can use the clipboard at a time, usually for a few milliseconds.
    private static bool Open() {
        for (var attempt = 0; attempt < 20; attempt++) {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    /// Whether a format is plain memory. The others are drawing handles, which Windows recreates
    /// from the bitmap and metafile formats that are, or belong to the app that copied them.
    private static bool IsMemory(uint format) =>
        !(format is 2 or 3 or 9 or 14 or (>= 0x80 and <= 0x8E) or (>= 0x200 and <= 0x3FF));

    private static byte[] TextData(string text) => System.Text.Encoding.Unicode.GetBytes(text + "\0");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr handle);
}

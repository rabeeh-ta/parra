using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;

sealed class Shortcut : IEquatable<Shortcut> {
    public static readonly Shortcut Initial = new Shortcut(Win32.VK_SPACE, Win32.MOD_CONTROL | Win32.MOD_ALT, "Ctrl+Alt+Space");
    public static readonly Shortcut F8 = new Shortcut(Win32.VK_F8, 0, "F8");
    public static readonly Shortcut CapsLock = new Shortcut(Win32.VK_CAPITAL, 0, "Caps Lock");
    public static readonly Shortcut[] HoldOptions = { Initial, F8 };
    public static readonly Shortcut[] BuiltIns = { Initial, F8, CapsLock };

    public readonly uint Code, Modifiers;
    public readonly string Label;

    private Shortcut(uint code, uint modifiers, string label) {
        Code = code;
        Modifiers = modifiers;
        Label = label;
    }

    public bool UsesCapsLock => Equals(CapsLock);
    public bool IsBuiltIn => BuiltIns.Contains(this);
    public string ReadyHint => UsesCapsLock ? "Tap Caps Lock to dictate · tap again to send" : "Hold " + Label + " to dictate";
    public string TooShortHint => UsesCapsLock ? "Tap Caps Lock, speak, then tap it again" : "Hold " + Label + " while you speak";

    // Two shortcuts match when they use the same keys, whatever their labels say.
    public bool Equals(Shortcut other) => other != null && Code == other.Code && Modifiers == other.Modifiers;
    public override bool Equals(object other) => Equals(other as Shortcut);
    public override int GetHashCode() => (int)(Code << 4 | Modifiers);

    /// How Parra saves a shortcut: its key code, its modifiers and its label.
    public string Saved => Code + " " + Modifiers + " " + Label;

    public static Shortcut FromSaved(string saved) {
        var parts = (saved ?? "").Split(new[] { ' ' }, 3);
        return parts.Length == 3 && uint.TryParse(parts[0], out var code) && uint.TryParse(parts[1], out var modifiers)
            ? new Shortcut(code, modifiers, parts[2]) : null;
    }

    /// The keys to draw, one cap each: Ctrl, Alt, Space.
    public string[] Keycaps {
        get {
            var modifiers = ModifierNames(Modifiers);
            return modifiers.Append(Label.Substring(modifiers.Sum(name => name.Length + 1))).ToArray();
        }
    }

    public static string[] ModifierNames(uint modifiers) =>
        new[] { (Win32.MOD_CONTROL, "Ctrl"), (Win32.MOD_ALT, "Alt"), (Win32.MOD_SHIFT, "Shift"), (Win32.MOD_WIN, "Win") }
            .Where(item => (modifiers & item.Item1) != 0).Select(item => item.Item2).ToArray();

    private static readonly Dictionary<uint, string> KeyNames = new Dictionary<uint, string> {
        [Win32.VK_SPACE] = "Space", [Win32.VK_RETURN] = "Enter", [Win32.VK_TAB] = "Tab", [Win32.VK_BACK] = "Backspace",
        [Win32.VK_DELETE] = "Delete", [Win32.VK_INSERT] = "Insert", [Win32.VK_LEFT] = "←", [Win32.VK_RIGHT] = "→",
        [Win32.VK_UP] = "↑", [Win32.VK_DOWN] = "↓", [Win32.VK_HOME] = "Home", [Win32.VK_END] = "End",
        [Win32.VK_PRIOR] = "Page Up", [Win32.VK_NEXT] = "Page Down"
    };

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicode(uint key, uint scan, byte[] state, StringBuilder text, int length, uint flags);

    /// The shortcut for a key press, or what's wrong with it. The label is null for a key Parra can't name.
    public static (Shortcut shortcut, string label, string problem) Capture(uint code, uint modifiers) {
        var prefix = string.Concat(ModifierNames(modifiers).Select(name => name + "+"));
        if (code >= Win32.VK_F1 && code <= Win32.VK_F24) {
            var name = prefix + "F" + (code - Win32.VK_F1 + 1);
            return (new Shortcut(code, modifiers, name), name, null);
        }
        if (!KeyNames.TryGetValue(code, out var key)) {
            // The key as printed. The number pad has digits too, so say which one it is.
            var printed = (char)(MapVirtualKey(code, 2) & 0xFFFF);
            if (printed <= ' ' || char.IsControl(printed)) return (null, null, "Parra can’t use that key. Try another one.");
            key = (code >= 0x60 && code <= 0x6F ? "Num " : "") + char.ToUpperInvariant(printed);
        }
        var label = prefix + key;
        var strong = modifiers & ~Win32.MOD_SHIFT;
        if (strong == 0) return (null, label, "On its own, that key would type while you talk. Add Ctrl and Alt, as in Ctrl+Alt+D.");
        if (strong == Win32.MOD_CONTROL) return (null, label, "Apps use Ctrl shortcuts, like Ctrl+C for Copy. Add Alt.");
        if (strong == Win32.MOD_ALT) return (null, label, "Alt with a key opens menus. Add Ctrl.");
        if (strong == Win32.MOD_WIN) return (null, label, "Windows uses Win shortcuts, like Win+E. Add Ctrl or Alt.");
        return (new Shortcut(code, modifiers, label), label, null);
    }

    /// The character the shortcut would otherwise type, if any. Many layouts use Ctrl+Alt as AltGr, for
    /// characters like €. The shortcut still works there; it only takes that character's place.
    public string Replaces {
        get {
            if ((Modifiers & ~Win32.MOD_SHIFT) != (Win32.MOD_CONTROL | Win32.MOD_ALT)) return null;
            var state = new byte[256];
            state[Win32.VK_CONTROL] = state[Win32.VK_MENU] = 0x80;
            if ((Modifiers & Win32.MOD_SHIFT) != 0) state[Win32.VK_SHIFT] = 0x80;
            var text = new StringBuilder(8);
            // Flag 4 leaves the keyboard's own state alone.
            var length = ToUnicode(Code, MapVirtualKey(Code, 0), state, text, text.Capacity, 4);
            return length > 0 && text[0] > ' ' ? text.ToString(0, length) : null;
        }
    }

    /// A reason the shortcut can't be used, or null when it's free.
    public static string Conflict(Shortcut shortcut) {
        const int id = 0xBFFF;
        if (!Win32.RegisterHotKey(IntPtr.Zero, id, shortcut.Modifiers | Win32.MOD_NOREPEAT, shortcut.Code)) {
            return "Windows or another app already uses " + shortcut.Label + ". Try another one.";
        }
        Win32.UnregisterHotKey(IntPtr.Zero, id);
        return null;
    }
}

/// The window that listens for a new shortcut.
sealed class ShortcutRecorder {
    private static readonly Dictionary<uint, uint> ModifierKeys = new Dictionary<uint, uint> {
        [Win32.VK_LCONTROL] = Win32.MOD_CONTROL, [Win32.VK_RCONTROL] = Win32.MOD_CONTROL,
        [Win32.VK_LMENU] = Win32.MOD_ALT, [Win32.VK_RMENU] = Win32.MOD_ALT,
        [Win32.VK_LSHIFT] = Win32.MOD_SHIFT, [Win32.VK_RSHIFT] = Win32.MOD_SHIFT,
        [Win32.VK_LWIN] = Win32.MOD_WIN, [Win32.VK_RWIN] = Win32.MOD_WIN
    };

    private readonly Shortcut[] known;
    private readonly Window window;
    private readonly TextBlock keys = Look.Text("", 26, Palette.Label);
    private readonly TextBlock message = Look.Caption("", 340);
    private readonly PushButton saveButton;
    private readonly HashSet<uint> held = new HashSet<uint>();
    private Shortcut pending, selected;
    private (string keys, string message, bool isProblem) state = (null, "Press Esc to cancel.", false);
    private bool keyPressedWhileHeld;

    public ShortcutRecorder(Shortcut[] known) {
        this.known = known;
        saveButton = new PushButton("Use Shortcut", () => Finish(pending), primary: true);
        keys.HorizontalAlignment = HorizontalAlignment.Center;
        var well = Look.Card(keys, new Thickness(12, 0, 12, 0), Palette.Control);
        well.Height = 64;
        message.MinHeight = 32;
        message.VerticalAlignment = VerticalAlignment.Top;
        var buttons = Look.Row(10, new PushButton("Cancel", () => Finish(null)), saveButton);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Look.Column(12,
            Look.Text("Press the keys you want to use", 14, Palette.Label, FontWeights.SemiBold),
            Look.Caption("Hold them while you talk. Use Ctrl and Alt with a key, as in Ctrl+Alt+D, or press a function key or Caps Lock.", 340),
            well, message, buttons);
        content.Margin = new Thickness(20, 18, 20, 18);
        window = Look.Window("New Shortcut", content);
        window.ShowInTaskbar = false;
        Render();
    }

    /// Shows the recorder and returns the chosen shortcut, or null if the person cancels.
    public Shortcut Run() {
        var isActive = false;
        window.Activated += (_, _) => isActive = true;
        window.Deactivated += (_, _) => {
            isActive = false;
            held.Clear();
        };
        // Reads keys ahead of Windows, so pressing Win or Alt+Space here only records it.
        using var hook = new KeyboardHook((key, down) => {
            if (!isActive) return false;
            window.Dispatcher.BeginInvoke(new Action(() => Changed(key, down)));
            return true;
        });
        window.Loaded += (_, _) => window.Activate();
        window.ShowDialog();
        return selected;
    }

    private void Changed(uint key, bool down) {
        if (ModifierKeys.ContainsKey(key)) {
            ModifiersChanged(key, down);
        } else if (down && held.Add(key)) {
            Capture(key);
        } else if (!down) {
            held.Remove(key);
        }
    }

    private uint Modifiers => held.Where(ModifierKeys.ContainsKey).Aggregate(0u, (all, key) => all | ModifierKeys[key]);

    private void Capture(uint key) {
        if (key == Win32.VK_ESCAPE) { Finish(null); return; }
        if (key == Win32.VK_CAPITAL) {
            pending = Shortcut.CapsLock;
            state = ("Caps Lock", "Tap to start, tap again to send. While it’s your shortcut, Caps Lock won’t type capitals.", false);
            Render();
            return;
        }
        if (key == Win32.VK_RETURN && Modifiers == 0 && pending != null) { Finish(pending); return; }
        keyPressedWhileHeld = true;
        var (shortcut, label, problem) = Shortcut.Capture(key, Modifiers);
        if (shortcut != null) {
            Consider(shortcut);
        } else {
            pending = null;
            state = (label, problem, true);
        }
        Render();
    }

    private void Consider(Shortcut shortcut) {
        if (known.FirstOrDefault(shortcut.Equals) is Shortcut existing) {
            pending = existing;
            state = (existing.Label, "Already in your list. Press Enter to switch to it.", false);
        } else if (Shortcut.Conflict(shortcut) is string problem) {
            pending = null;
            state = (shortcut.Label, problem, true);
        } else {
            pending = shortcut;
            state = (shortcut.Label, shortcut.Replaces is string typed
                ? "Press Enter to save it. Your keyboard won’t type " + typed + " with those keys any more."
                : "Press Enter to save it, or press other keys to try again.", false);
        }
    }

    private void ModifiersChanged(uint key, bool down) {
        if (down) held.Add(key); else held.Remove(key);
        if (Modifiers == 0) keyPressedWhileHeld = false;
        // Keep showing the captured keys while they're released.
        Render(Modifiers == 0 || keyPressedWhileHeld ? null : string.Join("+", Shortcut.ModifierNames(Modifiers)) + "+…");
    }

    private void Render(string preview = null) {
        var isProblem = preview == null && state.isProblem;
        var shown = preview ?? state.keys;
        keys.Text = shown ?? "Waiting for keys…";
        keys.FontSize = shown == null ? 15 : 24;
        keys.FontWeight = shown == null ? FontWeights.Normal : FontWeights.SemiBold;
        keys.Foreground = (shown == null ? Palette.TertiaryLabel : isProblem ? Palette.SecondaryLabel : Palette.Label).Brush();
        message.Text = preview == null ? state.message : "Now press a key.";
        message.Foreground = (isProblem ? Palette.Red : Palette.SecondaryLabel).Brush();
        saveButton.IsEnabled = pending != null;
    }

    private void Finish(Shortcut shortcut) {
        selected = shortcut;
        window.Close();
    }
}

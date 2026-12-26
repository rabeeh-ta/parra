using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

/// An animated picture of one setup step. Drawn in code with Parra's colours, so it follows light and dark mode.
abstract class Scene : FrameworkElement {
    /// Holds the animation at one moment. Used for still renders.
    public double? PinnedTime { get; set; }
    protected virtual double Loop => 6;
    /// The moment shown when Windows' animation effects are off: the step already done.
    protected virtual double RestingTime => Loop - 0.6;

    private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private readonly Stopwatch elapsed = new Stopwatch();
    private DrawingContext context;

    protected Scene() {
        Loaded += (_, _) => { elapsed.Restart(); timer.Start(); };
        Unloaded += (_, _) => timer.Stop();
        timer.Tick += (_, _) => { if (PinnedTime == null && SystemParameters.ClientAreaAnimation) InvalidateVisual(); };
    }

    private double Time => PinnedTime ?? (SystemParameters.ClientAreaAnimation ? elapsed.Elapsed.TotalSeconds % Loop : RestingTime);

    protected Rect Bounds => new Rect(0, 0, ActualWidth, ActualHeight);
    protected double MidX => ActualWidth / 2;
    protected double MidY => ActualHeight / 2;

    protected override void OnRender(DrawingContext context) {
        if (ActualWidth < 2 || ActualHeight < 2) return;
        this.context = context;
        Fill(Bounds, 12, Palette.Label.Faded(0.04));
        Clipped(Bounds, 12, () => Draw(Time));
        Outline(Bounds, 12, Palette.Separator);
    }

    protected abstract void Draw(double t);

    // MARK: Drawing helpers

    protected void Fill(Rect rect, double radius, Color color) =>
        context.DrawRoundedRectangle(color.Brush(), null, rect, radius, radius);

    protected void Outline(Rect rect, double radius, Color color, double width = 1) {
        rect.Inflate(-width / 2, -width / 2);
        context.DrawRoundedRectangle(null, new Pen(color.Brush(), width), rect, radius, radius);
    }

    protected void Dot(Point center, double radius, Color color) => context.DrawEllipse(color.Brush(), null, center, radius, radius);

    protected void Clipped(Rect rect, double radius, Action body) {
        context.PushClip(new RectangleGeometry(rect, radius, radius));
        body();
        context.Pop();
    }

    protected void Faded(double opacity, Action body) {
        context.PushOpacity(opacity);
        body();
        context.Pop();
    }

    /// A soft shadow under a rounded shape: faint copies, each a little larger.
    protected void Shadow(Rect rect, double radius, double blur = 14, double alpha = 0.2) {
        const int layers = 12;
        for (var layer = 0; layer < layers; layer++) {
            var grow = blur * Math.Pow((layer + 1.0) / layers, 2);
            var spread = rect;
            spread.Offset(0, 3);
            spread.Inflate(grow, grow);
            Fill(spread, radius + grow, Colors.Black.Faded(alpha / layers));
        }
    }

    private FormattedText Words(string text, double size, FontWeight weight, Color color, FontFamily font) =>
        Look.Formatted(text, size, color.Brush(), weight, this, font);

    protected double TextWidth(string text, double size, FontWeight? weight = null, FontFamily font = null) =>
        Math.Ceiling(Words(text, size, weight ?? FontWeights.Normal, Palette.Label, font).WidthIncludingTrailingWhitespace);

    /// Draws text vertically centred in `rect`.
    protected void Write(string text, Rect rect, double size, FontWeight? weight = null, Color? color = null,
                         TextAlignment align = TextAlignment.Center, FontFamily font = null, bool wrap = false) {
        var words = Words(text, size, weight ?? FontWeights.Normal, color ?? Palette.Label, font);
        words.MaxTextWidth = Math.Max(1, rect.Width);
        words.TextAlignment = align;
        words.Trimming = TextTrimming.CharacterEllipsis;
        if (!wrap) words.MaxLineCount = 1;
        context.DrawText(words, new Point(rect.X, rect.Y + (rect.Height - words.Height) / 2));
    }

    protected void Symbol(string glyph, Rect rect, double size, Color? color = null) => Write(glyph, rect, size, null, color, font: Look.Icons);

    protected void Image(ImageSource image, Rect rect) => context.DrawImage(image, rect);

    private static readonly ImageSource Mic = BitmapFrame.Create(typeof(Scene).Assembly.GetManifestResourceStream("MenuBarMic.png"),
                                                                 BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    /// Parra's own microphone, in the text colour.
    protected void ParraMic(Rect rect) {
        context.PushOpacityMask(new ImageBrush(Mic) { Stretch = Stretch.Uniform });
        context.DrawRectangle(Palette.Label.Brush(), null, rect);
        context.Pop();
    }

    protected void Pulse(Rect rect, double radius, double t) {
        var progress = t % 1.4 / 1.4;
        var grow = 2 + progress * 7;
        rect.Inflate(grow, grow);
        context.DrawRoundedRectangle(null, new Pen(Palette.Accent.Faded(0.85 * (1 - progress)).Brush(), 2), rect, radius + grow, radius + grow);
    }

    protected void Ripple(Point point, double progress) {
        if (progress > 0 && progress < 1) Dot(point, 4 + progress * 16, Palette.Accent.Faded(0.5 * (1 - progress)));
    }

    /// The Windows arrow pointer with its tip at `tip`.
    protected void Pointer(Point tip) {
        var shape = new[] { (0.0, 0.0), (0.0, 17.0), (4.0, 13.4), (6.6, 19.4), (9.2, 18.3), (6.7, 12.4), (12.0, 12.0) }
            .Select(point => new Point(tip.X + point.Item1, tip.Y + point.Item2)).ToArray();
        var arrow = new PathGeometry(new[] { new PathFigure(shape[0], new[] { new PolyLineSegment(shape.Skip(1), true) }, true) });
        context.DrawGeometry(Brushes.White, new Pen(Colors.Black.Faded(0.85).Brush(), 1.2) { LineJoin = PenLineJoin.Round }, arrow);
    }

    protected void Badge(int number, Point center) {
        context.DrawEllipse(Palette.Accent.Brush(), new Pen(Palette.Window.Brush(), 1.5), center, 9, 9);
        Write(number.ToString(), new Rect(center.X - 9, center.Y - 9, 18, 18), 10.5, FontWeights.Bold, Palette.OnAccent);
    }

    /// A caption with a step number in front of it.
    protected void Numbered(int number, string caption, double centerX, double y, bool active) {
        var width = TextWidth(caption, 12, FontWeights.Medium);
        var left = centerX - (width + 24) / 2;
        Badge(number, new Point(left + 9, y));
        Write(caption, new Rect(left + 24, y - 9, width + 4, 18), 12, FontWeights.Medium,
              active ? Palette.Label : Palette.SecondaryLabel, TextAlignment.Left);
    }

    protected void Checkmark(Point center, double size) {
        Dot(center, size / 2, Palette.Green);
        var corner = new Point(center.X - size / 2, center.Y - size / 2);
        var tick = new PathGeometry(new[] {
            new PathFigure(new Point(corner.X + size * 0.28, corner.Y + size * 0.52), new[] {
                new PolyLineSegment(new[] {
                    new Point(corner.X + size * 0.44, corner.Y + size * 0.68), new Point(corner.X + size * 0.73, corner.Y + size * 0.35)
                }, true)
            }, false)
        });
        context.DrawGeometry(null, new Pen((Palette.IsDark ? Colors.Black : Colors.White).Brush(), Math.Max(2, size * 0.09)) {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        }, tick);
    }

    /// A finished step: a large symbol with a green tick and a caption.
    protected void Done(string glyph, string caption) {
        var circle = new Rect(MidX - 42, MidY - 58, 84, 84);
        Fill(circle, 42, Palette.Control);
        Outline(circle, 42, Palette.Separator);
        Symbol(glyph, circle, 32);
        Checkmark(new Point(circle.Right - 10, circle.Bottom - 10), 28);
        Write(caption, new Rect(0, circle.Bottom + 14, ActualWidth, 20), 14, FontWeights.SemiBold);
    }

    /// Minimise, maximise and close, at the right of a title bar.
    protected void CaptionButtons(Rect bar, Color color) {
        var glyphs = new[] { "\uE921", "\uE922", "\uE8BB" };
        for (var index = 0; index < 3; index++) Symbol(glyphs[index], new Rect(bar.Right - 84 + index * 28, bar.Y, 28, bar.Height), 8, color);
    }

    protected void Toggle(Rect rect, double on, bool dimmed = false) => Faded(dimmed ? 0.5 : 1, () => {
        if (on > 0.5) Fill(rect, rect.Height / 2, Palette.Accent); else Outline(rect, rect.Height / 2, Palette.Label.Faded(0.5), 1.2);
        var knob = rect.Height - 8;
        Dot(new Point(rect.X + 4 + knob / 2 + (rect.Width - knob - 8) * on, rect.Y + rect.Height / 2), knob / 2,
            on > 0.5 ? Palette.OnAccent : Palette.Label.Faded(0.65));
    });

    protected void TextField(Rect rect, string text, bool caret) {
        Fill(rect, 6, Palette.IsDark ? Palette.Window : Colors.White);
        Outline(rect, 6, Palette.Separator);
        var inner = new Rect(rect.X + 10, rect.Y, rect.Width - 20, rect.Height);
        Write(text, inner, 12.5, align: TextAlignment.Left);
        if (caret) Fill(new Rect(inner.X + (text == "" ? 0 : TextWidth(text, 12.5)) + 1, rect.Y + rect.Height / 2 - 8, 1.5, 16), 0, Palette.Accent);
    }

    /// Parra's on-screen indicator: a dark capsule with a waveform, or a short message.
    protected void Indicator(Point center, double width, double[] levels, string message = null) {
        var rect = new Rect(center.X - width / 2, center.Y - 20, width, 40);
        Shadow(rect, 20, 8, 0.25);
        Fill(rect, 20, Color.FromArgb(250, 26, 26, 26));
        Outline(rect, 20, Colors.White.Faded(0.15));
        if (message != null) {
            Write(message, rect, 11.5, FontWeights.Medium, Colors.White);
            return;
        }
        Dot(new Point(rect.X + 17, center.Y), 3, Color.FromRgb(255, 99, 102));
        for (var index = 0; index < Math.Min(levels.Length, (int)((width - 44) / 6)); index++) {
            var height = 4 + levels[index] * (13 + index % 3 * 3);
            Fill(new Rect(rect.X + 30 + index * 6, center.Y - height / 2, 3, height), 1.5, Colors.White.Faded(0.45 + levels[index] * 0.55));
        }
    }

    protected void Keycap(string key, Rect rect, bool pressed, bool dark = false) {
        var depth = Math.Max(3, rect.Height * 0.08);
        var radius = rect.Height * 0.14;
        var face = new Rect(rect.X, rect.Y + (pressed ? depth * 0.8 : 0), rect.Width, rect.Height - depth);
        Fill(new Rect(rect.X, rect.Y + depth, rect.Width, rect.Height - depth), radius, dark ? Color.FromRgb(13, 13, 13) : Palette.Label.Faded(0.28));
        Fill(face, radius, pressed ? Palette.Accent : dark ? Color.FromRgb(66, 66, 66) : Palette.Control);
        if (!pressed && !dark) Outline(face, radius, Palette.Label.Faded(0.14));
        Write(key, face, key.Length > 1 ? Math.Min(13, face.Height * 0.34) : face.Height * 0.4, FontWeights.Medium,
              pressed ? Palette.OnAccent : dark ? Colors.White : Palette.Label);
    }

    /// A row of keycaps, shrunk to fit `maxWidth` when needed.
    protected void Keycaps(string[] keys, Point center, double height, bool pressed, double maxWidth) {
        var widths = keys.Select(key => key.Length == 1 ? height
            : Math.Max(height * 1.2, TextWidth(key, Math.Min(13, height * 0.34), FontWeights.Medium) + height * 0.6)).ToArray();
        var gap = height * 0.16;
        var total = widths.Sum() + gap * (keys.Length - 1);
        var scale = Math.Min(1, maxWidth / total);
        var x = center.X - total * scale / 2;
        for (var index = 0; index < keys.Length; index++) {
            Keycap(keys[index], new Rect(x, center.Y - height * scale / 2, widths[index] * scale, height * scale), pressed);
            x += (widths[index] + gap) * scale;
        }
    }

    protected static double Phase(double t, double start, double end) => Math.Min(1, Math.Max(0, (t - start) / (end - start)));
    protected static double Eased(double x) => x * x * (3 - 2 * x);
    protected static Point Mix(Point a, Point b, double amount) => new Point(a.X + (b.X - a.X) * amount, a.Y + (b.Y - a.Y) * amount);
    protected static bool Blink(double t) => (int)(t * 2.4) % 2 == 0;
    /// The part of `text` typed once `progress` has passed.
    protected static string Typed(string text, double progress) => text.Substring(0, (int)(progress * text.Length));

    /// Lively, made-up voice levels for `count` waveform bars at time `t`.
    protected static double[] Voice(int count, double t) => Enumerable.Range(0, count)
        .Select(bar => 0.2 + 0.8 * Math.Abs(Math.Sin(t * 7.3 + bar * 0.9) * Math.Sin(t * 2.9 + bar * 0.41))).ToArray();
}

/// Hold the shortcut, speak, and the words appear.
sealed class WelcomeScene : Scene {
    private readonly Shortcut shortcut;

    public WelcomeScene(Shortcut shortcut) => this.shortcut = shortcut;

    protected override double Loop => 6.4;
    protected override double RestingTime => 5.6;

    protected override void Draw(double t) {
        const double width = 156, gap = 40, height = 118;
        var left = MidX - (width * 3 + gap * 2) / 2;
        var top = MidY - (height + 34) / 2;
        var tiles = Enumerable.Range(0, 3).Select(index => new Rect(left + index * (width + gap), top, width, height)).ToArray();
        var held = shortcut.UsesCapsLock ? t > 0.3 && t < 0.6 || t > 3.0 && t < 3.3 : t > 0.3 && t < 3.2;
        var speaking = t > 0.6 && t < 3.1;
        var transcribing = t >= 3.1 && t < 3.6;
        var active = new[] { t > 0.3 && t < 3.3, speaking || transcribing, t >= 3.6 };
        var middle = top + height / 2;

        for (var index = 0; index < 3; index++) {
            Fill(tiles[index], 12, Palette.Control);
            Outline(tiles[index], 12, active[index] ? Palette.Accent : Palette.Separator, active[index] ? 2 : 1);
            if (index < 2) Write("→", new Rect(tiles[index].Right, top, gap, height), 18, null, Palette.TertiaryLabel);
        }

        Keycaps(shortcut.Keycaps, new Point(tiles[0].X + width / 2, middle), 42, held, width - 20);
        Indicator(new Point(tiles[1].X + width / 2, middle), 136, speaking ? Voice(16, t) : Enumerable.Repeat(0.04, 16).ToArray(),
                  transcribing ? "Transcribing…" : null);
        var typed = Phase(t, 3.6, 4.9);
        TextField(new Rect(tiles[2].X + 12, middle - 17, width - 24, 34), Typed("See you at 3 pm!", typed), Blink(t) || t > 3.6 && typed < 1);

        var captions = new[] { shortcut.UsesCapsLock ? "Tap Caps Lock" : "Hold " + shortcut.Label, "Speak", "Your words appear" };
        for (var index = 0; index < 3; index++) Numbered(index + 1, captions[index], tiles[index].X + width / 2, tiles[index].Bottom + 16, active[index]);
    }
}

/// Windows Settings at Privacy & security → Microphone, with both switches being turned on.
sealed class MicrophoneScene : Scene {
    private readonly bool granted;

    public MicrophoneScene(bool granted) => this.granted = granted;

    protected override double RestingTime => 4.2;

    protected override void Draw(double t) {
        if (granted) {
            Done("\uE720", "Microphone is on");
            return;
        }
        var frame = new Rect(MidX - 270, MidY - 88, 540, 176);
        Shadow(frame, 8);
        Fill(frame, 8, Palette.Window);
        Outline(frame, 8, Palette.Separator);
        Write("Settings", new Rect(frame.X + 14, frame.Y, 100, 26), 10.5, null, Palette.SecondaryLabel, TextAlignment.Left);
        CaptionButtons(new Rect(frame.X, frame.Y, frame.Width, 26), Palette.SecondaryLabel);

        // Sidebar
        var items = new[] {
            ("\uE770", "System"), ("\uE702", "Bluetooth & devices"), ("\uE774", "Network & internet"),
            ("\uE771", "Personalization"), ("\uEA18", "Privacy & security")
        };
        for (var index = 0; index < items.Length; index++) {
            var row = new Rect(frame.X + 8, frame.Y + 32 + index * 27, 148, 24);
            var selected = index == items.Length - 1;
            if (selected) {
                Fill(row, 4, Palette.Label.Faded(0.08));
                Fill(new Rect(row.X, row.Y + 6, 3, 12), 1.5, Palette.Accent);
            }
            Symbol(items[index].Item1, new Rect(row.X + 8, row.Y, 16, row.Height), 12, selected ? Palette.Label : Palette.SecondaryLabel);
            Write(items[index].Item2, new Rect(row.X + 30, row.Y, row.Width - 34, row.Height), 11, null, null, TextAlignment.Left);
        }

        // The microphone page
        var pane = new Rect(frame.X + 176, frame.Y + 32, frame.Width - 194, frame.Height - 40);
        Write("Privacy & security  ›  Microphone", new Rect(pane.X, pane.Y, pane.Width, 22), 13.5, FontWeights.SemiBold, null, TextAlignment.Left);
        var first = Eased(Phase(t, 1.5, 1.7));
        var second = Eased(Phase(t, 3.1, 3.3));
        var fade = 1 - Phase(t, 5.7, 5.9);
        var one = Setting(1, new Rect(pane.X, pane.Y + 32, pane.Width, 40), "Microphone access", first * fade);
        var two = Setting(2, new Rect(pane.X, pane.Y + 78, pane.Width, 40), "Let desktop apps access your microphone", second * fade);
        if (first == 0) Pulse(one, 9, t); else if (second == 0) Pulse(two, 9, t);

        var start = new Point(frame.Right + 30, frame.Bottom + 24);
        Point target = Center(one), next = Center(two);
        Pointer(t < 2 ? Mix(start, target, Eased(Phase(t, 0.3, 1.4))) : Mix(target, next, Eased(Phase(t, 2.2, 3))));
        Ripple(target, Phase(t, 1.5, 2.1));
        Ripple(next, Phase(t, 3.1, 3.7));
    }

    private static Point Center(Rect rect) => new Point(rect.X + rect.Width / 2 + 4, rect.Y + rect.Height / 2 + 3);

    /// One switch on its card. Returns where the switch is.
    private Rect Setting(int number, Rect card, string title, double on) {
        Fill(card, 5, Palette.Control);
        Outline(card, 5, Palette.Separator);
        Badge(number, new Point(card.X + 18, card.Y + card.Height / 2));
        Write(title, new Rect(card.X + 36, card.Y, card.Width - 90, card.Height), 11.5, null, null, TextAlignment.Left);
        var toggle = new Rect(card.Right - 48, card.Y + card.Height / 2 - 9, 36, 18);
        Toggle(toggle, on);
        return toggle;
    }
}

/// The shortcut keys being held, the waveform while you talk, and where Parra's menu lives.
sealed class ShortcutScene : Scene {
    private readonly Shortcut shortcut;

    public ShortcutScene(Shortcut shortcut) => this.shortcut = shortcut;

    protected override double RestingTime => 2;

    protected override void Draw(double t) {
        // Keys
        var capsLock = shortcut.UsesCapsLock;
        var held = capsLock ? t > 0.6 && t < 0.9 || t > 3.0 && t < 3.3 : t > 0.6 && t < 3.2;
        var recording = t > 0.8 && t < 3.2;
        Keycaps(shortcut.Keycaps, new Point(MidX, 44), 48, held, 360);
        var caption = t < 0.6 ? "Click into a text box, then…"
            : recording ? capsLock ? "Tap, talk, then tap again" : "Keep holding while you talk"
            : capsLock ? "Tapped again: Parra types your words" : "Let go: Parra types your words";
        Write(caption, new Rect(0, 78, ActualWidth, 18), 12, FontWeights.Medium, Palette.SecondaryLabel);

        // The on-screen indicator
        var center = new Point(MidX, 132);
        if (recording) Indicator(center, 176, Voice(21, t)); else if (t >= 3.2 && t < 4.0) Indicator(center, 176, null, "Transcribing…");

        // Taskbar
        var bar = new Rect(0, ActualHeight - 34, ActualWidth, 34);
        Fill(bar, 0, Palette.Label.Faded(0.06));
        var middle = bar.Y + bar.Height / 2;
        for (var index = 0; index < 5; index++) {
            var spot = new Rect(MidX - 78 + index * 32, middle - 9, 18, 18);
            if (index == 0) {
                for (var pane = 0; pane < 4; pane++) Fill(new Rect(spot.X + 1 + pane % 2 * 8.5, spot.Y + 1 + pane / 2 * 8.5, 7.5, 7.5), 1, Palette.Accent);
            } else {
                Fill(spot, 4, Palette.Label.Faded(0.14));
            }
        }
        Write("9:41 AM", new Rect(bar.Right - 74, bar.Y, 60, bar.Height), 11, align: TextAlignment.Right);
        Symbol("\uE83F", new Rect(bar.Right - 96, bar.Y, 20, bar.Height), 13);
        Symbol("\uE767", new Rect(bar.Right - 118, bar.Y, 20, bar.Height), 12);
        Symbol("\uE701", new Rect(bar.Right - 140, bar.Y, 20, bar.Height), 12);
        var parra = new Rect(bar.Right - 174, middle - 12, 26, 24);
        Fill(parra, 5, Palette.Label.Faded(0.12));
        Pulse(parra, 5, t);
        ParraMic(new Rect(parra.X + 5, parra.Y + 4, 16, 16));
        Symbol("\uE70E", new Rect(parra.X - 26, bar.Y, 20, bar.Height), 9);
        Write("Parra’s menu ↓", new Rect(parra.Right - 132, bar.Y - 26, 128, 16), 11, FontWeights.Medium, Palette.SecondaryLabel, TextAlignment.Right);
    }
}

/// PowerShell with the command to run, or the finished connection once a harness is ready.
sealed class HarnessScene : Scene {
    private readonly string command, note, name, detail;

    private HarnessScene(string command, string note, string name, string detail) {
        this.command = command;
        this.note = note;
        this.name = name;
        this.detail = detail;
    }

    public static HarnessScene Command(string command, string note) => new HarnessScene(command, note, null, null);
    /// What turns speech into text, and how it connects.
    public static HarnessScene Ready(string name, string detail) => new HarnessScene(null, null, name, detail);

    protected override double RestingTime => 4;

    protected override void Draw(double t) {
        if (command != null) Terminal(t); else Connected(t);
    }

    private void Terminal(double t) {
        var frame = new Rect(MidX - 250, MidY - 80, 500, 160);
        Shadow(frame, 8);
        Fill(frame, 8, Color.FromRgb(12, 12, 12));
        var bar = new Rect(frame.X, frame.Y, frame.Width, 28);
        Clipped(frame, 8, () => Fill(bar, 0, Color.FromRgb(44, 44, 44)));
        Outline(frame, 8, Colors.White.Faded(0.12));
        Write("PowerShell", new Rect(bar.X + 14, bar.Y, 200, bar.Height), 11, null, Colors.White.Faded(0.8), TextAlignment.Left);
        CaptionButtons(bar, Colors.White.Faded(0.6));

        const string prompt = "PS> ";
        var typed = Phase(t, 0.5, 0.6);
        var shown = Typed(command, typed);
        var line = new Rect(frame.X + 16, frame.Y + 42, frame.Width - 32, 18);
        var promptWidth = TextWidth(prompt, 12, font: Look.Mono);
        Write(prompt, line, 12, null, Colors.White.Faded(0.7), TextAlignment.Left, Look.Mono);
        Write(shown, new Rect(line.X + promptWidth, line.Y, line.Width - promptWidth, line.Height), 12, null, Colors.White, TextAlignment.Left, Look.Mono);
        if (Blink(t)) {
            var end = shown == "" ? 0 : TextWidth(shown, 12, font: Look.Mono);
            Fill(new Rect(line.X + promptWidth + end + 1, line.Y + 2, 7, 14), 0, Colors.White.Faded(0.9));
        }
        if (t > 2) Write("# " + note, new Rect(line.X, line.Bottom + 10, line.Width, 18), 12, null, Colors.White.Faded(0.45), TextAlignment.Left, Look.Mono);
        var keys = new Rect(frame.Right - 196, frame.Bottom - 50, 180, 34);
        var pasting = t > 0.2 && t < 0.6;
        Keycap("Ctrl", new Rect(keys.X, keys.Y, 46, 34), pasting, dark: true);
        Keycap("V", new Rect(keys.X + 52, keys.Y, 34, 34), pasting, dark: true);
        Keycap("Enter", new Rect(keys.X + 104, keys.Y, 76, 34), t > 1.7 && t < 2.1, dark: true);
    }

    private void Connected(double t) {
        var y = MidY - 12;
        var nodes = new[] { MidX - 190, MidX, MidX + 190 };
        for (var index = 0; index < 2; index++) {
            for (var x = nodes[index] + 54; x < nodes[index + 1] - 54; x += 9) Fill(new Rect(x, y - 1, 4, 2), 1, Palette.Label.Faded(0.2));
            var travel = (t * 0.6 + index * 0.5) % 1;
            Dot(new Point(nodes[index] + 54 + (nodes[index + 1] - nodes[index] - 108) * travel, y), 4, Palette.Accent);
        }
        var mic = new Rect(nodes[0] - 34, y - 34, 68, 68);
        Fill(mic, 34, Palette.Control);
        Outline(mic, 34, Palette.Separator);
        Symbol("\uE720", mic, 26);

        var card = new Rect(nodes[1] - 62, y - 32, 124, 64);
        Shadow(card, 12, 8, 0.12);
        Fill(card, 12, Palette.Control);
        Outline(card, 12, Palette.Separator);
        Write(name, new Rect(card.X, card.Y + 10, card.Width, 22), 13, FontWeights.SemiBold);
        Write(detail, new Rect(card.X, card.Y + 34, card.Width, 16), 11, null, Palette.Green);
        Checkmark(new Point(card.Right - 4, card.Y + 4), 22);

        TextField(new Rect(nodes[2] - 60, y - 17, 120, 34), "Hello, world", Blink(t));

        var captions = new[] { "Your voice", "Turns it into text", "Typed at your cursor" };
        for (var index = 0; index < 3; index++) {
            Write(captions[index], new Rect(nodes[index] - 80, y + 46, 160, 18), 12, FontWeights.Medium, Palette.SecondaryLabel);
        }
    }
}

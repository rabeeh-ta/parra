using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

/// The dark capsule at the bottom of the screen: a waveform while recording, or a short message.
sealed class Indicator {
    /// Room around the capsule for its shadow.
    private const double Margin = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo {
        public int Size;
        public Win32.Rect Monitor, WorkArea;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32.Point point);
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Win32.Point point, int flags);
    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    private readonly Capsule capsule = new Capsule { Margin = new Thickness(Margin) };
    private readonly Window panel;
    private readonly DispatcherTimer hideTimer = new DispatcherTimer();

    public Indicator() {
        panel = new Window {
            Content = capsule, Title = "Parra", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        // Clicks go through it, it never takes the keyboard, and it stays out of Alt+Tab.
        panel.SourceInitialized += (_, _) => {
            var handle = new WindowInteropHelper(panel).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x20 | 0x80);
        };
        hideTimer.Tick += (_, _) => Hide();
    }

    /// Shows a message, or the waveform when there is none.
    public void Show(string message = null, double dismissAfter = 0) {
        hideTimer.Stop();
        capsule.Reset(message);
        // The waveform is 176 wide and messages 320, or more when the words need it.
        var width = message == null ? 176 : Math.Max(320, capsule.MessageWidth + 44);
        Place(width + Margin * 2, 46 + Margin * 2);
        panel.Show();
        if (dismissAfter <= 0) return;
        hideTimer.Interval = TimeSpan.FromSeconds(dismissAfter);
        hideTimer.Start();
    }

    public void Append(double level) => capsule.Append(level);

    public void Hide() {
        hideTimer.Stop();
        panel.Hide();
    }

    /// Centres the panel above the taskbar of the screen the pointer is on.
    private void Place(double width, double height) {
        var window = new WindowInteropHelper(panel).EnsureHandle();
        GetCursorPos(out var pointer);
        var monitor = MonitorFromPoint(pointer, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        GetMonitorInfo(monitor, ref info);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
        var area = info.WorkArea;
        var x = (int)((area.Left + area.Right) / 2 - width * scale / 2);
        var y = (int)(area.Bottom - (height - Margin + 26) * scale);
        // Move it first: arriving on a screen with another scale makes Windows resize it.
        SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, 0x1 | 0x4 | 0x10);
        SetWindowPos(window, new IntPtr(-1), x, y, (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 0x10);
    }

    private sealed class Capsule : FrameworkElement {
        private readonly double[] levels = new double[21];
        private string message;

        public Capsule() => Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.35 };

        public double MessageWidth => Words().Width;

        public void Reset(string message) {
            this.message = message;
            Array.Clear(levels, 0, levels.Length);
            InvalidateVisual();
        }

        public void Append(double level) {
            Array.Copy(levels, 1, levels, 0, levels.Length - 1);
            levels[levels.Length - 1] = level;
            InvalidateVisual();
        }

        private FormattedText Words() => Look.Formatted(message ?? "", 12.5, Brushes.White, FontWeights.Medium, this);

        protected override void OnRender(DrawingContext context) {
            if (ActualWidth < 2 || ActualHeight < 2) return;
            var middle = ActualHeight / 2;
            context.DrawRoundedRectangle(Color.FromArgb(250, 26, 26, 26).Brush(), new Pen(Colors.White.Faded(0.15).Brush(), 1),
                                         new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), middle - 0.5, middle - 0.5);
            if (message != null) {
                var words = Words();
                context.DrawText(words, new Point((ActualWidth - words.Width) / 2, middle - words.Height / 2));
                return;
            }
            context.DrawEllipse(Color.FromRgb(255, 99, 102).Brush(), null, new Point(19, middle), 3, 3);
            foreach (var (level, index) in levels.Select((level, index) => (level, index))) {
                var height = 4 + level * (17 + index % 3 * 4);
                context.DrawRoundedRectangle(Colors.White.Faded(0.45 + level * 0.55).Brush(), null,
                                             new Rect(33 + index * 6, middle - height / 2, 3, height), 1.5, 1.5);
            }
        }
    }
}

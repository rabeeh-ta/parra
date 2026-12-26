using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

/// Parra's colours, following Windows' light or dark mode and accent colour.
static class Palette {
    private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    /// Light or dark mode or the accent changed. Raised on the main thread.
    public static event Action Changed;

    public static bool IsDark { get; private set; }
    /// The taskbar has a mode of its own.
    public static bool IsTaskbarDark { get; private set; }
    public static Color Label { get; private set; }
    public static Color Window { get; private set; }
    public static Color Control { get; private set; }
    public static Color Accent { get; private set; }
    /// Text on the accent colour.
    public static Color OnAccent { get; private set; }
    public static Color Green { get; private set; }
    public static Color Orange { get; private set; }
    public static Color Red { get; private set; }

    public static Color SecondaryLabel => Label.Faded(0.62);
    public static Color TertiaryLabel => Label.Faded(0.4);
    public static Color Separator => Label.Faded(0.13);

    static Palette() {
        Read();
        SystemEvents.UserPreferenceChanged += (_, change) => {
            if (change.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color) {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => { Read(); Changed?.Invoke(); }));
            }
        };
    }

    private static void Read() {
        IsDark = Registry.GetValue(Personalize, "AppsUseLightTheme", 1) is 0;
        IsTaskbarDark = Registry.GetValue(Personalize, "SystemUsesLightTheme", 1) is 0;
        Label = IsDark ? Colors.White : Color.FromRgb(0x1B, 0x1B, 0x1B);
        Window = IsDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3);
        Control = IsDark ? Color.FromRgb(0x2D, 0x2D, 0x2D) : Colors.White;
        Green = IsDark ? Color.FromRgb(0x6C, 0xCB, 0x5F) : Color.FromRgb(0x0F, 0x7B, 0x0F);
        Orange = IsDark ? Color.FromRgb(0xFC, 0xB3, 0x4C) : Color.FromRgb(0xB4, 0x5F, 0x06);
        Red = IsDark ? Color.FromRgb(0xFF, 0x99, 0xA4) : Color.FromRgb(0xC4, 0x2B, 0x1C);
        // Stored as ABGR.
        var accent = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) as int? ?? unchecked((int)0xFFD47800);
        Accent = Color.FromRgb((byte)accent, (byte)(accent >> 8), (byte)(accent >> 16));
        OnAccent = 0.299 * Accent.R + 0.587 * Accent.G + 0.114 * Accent.B > 160 ? Colors.Black : Colors.White;
    }

    public static Color Faded(this Color color, double opacity) =>
        Color.FromArgb((byte)(color.A * opacity), color.R, color.G, color.B);

    public static SolidColorBrush Brush(this Color color) {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// The pieces Parra's windows are built from.
static class Look {
    public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");
    /// Windows' own icons, under their Windows 11 name and then their Windows 10 one.
    public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static readonly ImageSource AppIcon = Imaging.CreateBitmapSourceFromHIcon(
        new System.Drawing.Icon(typeof(Look).Assembly.GetManifestResourceStream("Parra.ico"), 48, 48).Handle, Int32Rect.Empty, null);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// A fixed window sized to its contents, in the current colours.
    public static Window Window(string title, UIElement content, bool canMinimize = false) {
        var window = new Window {
            Title = title, Content = content, Icon = AppIcon, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = canMinimize ? ResizeMode.CanMinimize : ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true, FontFamily = Font
        };
        window.SourceInitialized += (_, _) => Colour(window);
        return window;
    }

    /// Matches a window and its title bar to light or dark mode.
    public static void Colour(Window window) {
        window.Background = Palette.Window.Brush();
        var dark = Palette.IsDark ? 1 : 0;
        DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref dark, sizeof(int));
    }

    /// Shows a window in front, even when Parra was in the background.
    public static void BringForward(this Window window) {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
    }

    public static TextBlock Text(string text, double size, Color color, FontWeight? weight = null, double width = double.NaN) => new TextBlock {
        Text = text, FontFamily = Font, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Foreground = color.Brush(), Width = width,
        TextWrapping = double.IsNaN(width) ? TextWrapping.NoWrap : TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };

    public static TextBlock Caption(string text, double width = double.NaN) => Text(text, 12, Palette.SecondaryLabel, null, width);

    public static TextBlock Icon(string glyph, double size, Color color) {
        var icon = Text(glyph, size, color);
        icon.FontFamily = Icons;
        return icon;
    }

    public static StackPanel Column(double spacing, params UIElement[] views) => Stack(Orientation.Vertical, spacing, views);
    public static StackPanel Row(double spacing, params UIElement[] views) => Stack(Orientation.Horizontal, spacing, views);

    private static StackPanel Stack(Orientation orientation, double spacing, UIElement[] views) {
        var stack = new StackPanel { Orientation = orientation };
        foreach (var view in views) {
            if (stack.Children.Count > 0) {
                stack.Children.Add(new Border {
                    Width = orientation == Orientation.Horizontal ? spacing : 0, Height = orientation == Orientation.Vertical ? spacing : 0
                });
            }
            stack.Children.Add(view);
        }
        return stack;
    }

    /// One view that fills the line, and another at its end.
    public static DockPanel Line(UIElement leading, UIElement trailing) {
        var line = new DockPanel();
        if (trailing != null) {
            DockPanel.SetDock(trailing, Dock.Right);
            line.Children.Add(trailing);
        }
        line.Children.Add(leading);
        return line;
    }

    /// A rounded panel.
    public static Border Card(UIElement content, Thickness padding, Color? tint = null, Color? border = null) => new Border {
        Child = content, Padding = padding, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
        Background = (tint ?? Palette.Label.Faded(0.04)).Brush(), BorderBrush = (border ?? Palette.Separator).Brush()
    };

    public static FormattedText Formatted(string text, double size, Brush brush, FontWeight weight, Visual visual, FontFamily font = null) =>
        new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                          new Typeface(font ?? Font, FontStyles.Normal, weight, FontStretches.Normal), size, brush,
                          VisualTreeHelper.GetDpi(visual).PixelsPerDip);
}

/// A push button in Parra's colours. .NET's own only comes in light mode.
sealed class PushButton : Button {
    private readonly bool small;

    /// A primary button also answers to Return.
    public PushButton(string title, Action action, bool primary = false, bool small = false) {
        this.small = small;
        Content = title;
        IsDefault = primary;
        Template = null;
        VerticalAlignment = VerticalAlignment.Center;
        Click += (_, _) => action();
    }

    private FormattedText Title(Color color) =>
        Look.Formatted((string)Content, small ? 12 : 13, color.Brush(), FontWeights.Normal, this);

    protected override Size MeasureOverride(Size available) {
        var title = Title(Palette.Label);
        return new Size(Math.Max(MinWidth, Math.Ceiling(title.Width) + (small ? 20 : 28)), small ? 24 : 30);
    }

    protected override void OnRender(DrawingContext context) {
        var isOver = IsMouseOver && IsEnabled;
        var fill = IsDefault ? Palette.Accent.Faded(IsPressed ? 0.75 : isOver ? 0.88 : 1) : Palette.Label.Faded(IsPressed ? 0.04 : isOver ? 0.11 : 0.07);
        var ink = IsDefault ? Palette.OnAccent : Palette.Label;
        context.PushOpacity(IsEnabled ? 1 : 0.4);
        context.DrawRoundedRectangle(fill.Brush(), new Pen(Palette.Separator.Brush(), 1), new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), 5, 5);
        var title = Title(ink);
        context.DrawText(title, new Point((ActualWidth - title.Width) / 2, (ActualHeight - title.Height) / 2));
        context.Pop();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty) InvalidateMeasure();
        if (change.Property == ContentProperty || change.Property == IsPressedProperty || change.Property == IsMouseOverProperty
            || change.Property == IsEnabledProperty || change.Property == IsDefaultProperty) InvalidateVisual();
    }
}

/// A radio button in Parra's colours. It shows the state it was given until its owner redraws.
sealed class Radio : RadioButton {
    public Radio(string title, bool isOn, Action action) {
        Content = title;
        IsChecked = isOn;
        Template = null;
        VerticalAlignment = VerticalAlignment.Center;
        // Not Click: screen readers choose a radio button without one.
        Checked += (_, _) => action();
    }

    private FormattedText Title => Look.Formatted((string)Content, 13, Palette.Label.Brush(), FontWeights.SemiBold, this);

    protected override Size MeasureOverride(Size available) => new Size(Math.Ceiling(Title.Width) + 26, 20);

    protected override void OnRender(DrawingContext context) {
        // Something to click between the dot and the title.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        context.PushOpacity(IsEnabled ? 1 : 0.45);
        var center = new Point(9, ActualHeight / 2);
        if (IsChecked == true) {
            context.DrawEllipse(Palette.Accent.Brush(), null, center, 8, 8);
            context.DrawEllipse(Palette.OnAccent.Brush(), null, center, 3.5, 3.5);
        } else {
            context.DrawEllipse(Palette.Label.Faded(IsMouseOver ? 0.1 : 0.04).Brush(), new Pen(Palette.Label.Faded(0.5).Brush(), 1), center, 7.5, 7.5);
        }
        context.DrawText(Title, new Point(26, (ActualHeight - Title.Height) / 2));
        context.Pop();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty || change.Property == IsMouseOverProperty || change.Property == IsEnabledProperty) InvalidateVisual();
    }
}

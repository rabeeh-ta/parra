using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

/// Parra's icon and menu in the taskbar corner.
sealed class TrayIcon : IDisposable {
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    private readonly NotifyIcon icon = new NotifyIcon { Text = "Parra" };
    private readonly Bitmap mic = new Bitmap(typeof(TrayIcon).Assembly.GetManifestResourceStream("MenuBarMic.png"));
    private IntPtr drawn;

    /// `fill` puts the current items in the menu each time it opens.
    public TrayIcon(Action<Menu.MenuItemCollection> fill) {
        try { SetPreferredAppMode(1); } catch (EntryPointNotFoundException) {} // Menus stay light before Windows 10 1903.
        var menu = new ContextMenu();
        menu.Popup += (_, _) => {
            menu.MenuItems.Clear();
            fill(menu.MenuItems);
        };
        icon.ContextMenu = menu;
        icon.MouseUp += (_, click) => {
            // Windows opens the menu on a right click. Parra has nothing else to do on a left one.
            if (click.Button == MouseButtons.Left) {
                typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(icon, null);
            }
        };
        Draw();
        Palette.Changed += Draw;
        icon.Visible = true;
    }

    /// Draws the microphone white on a dark taskbar and black on a light one.
    private void Draw() {
        try { FlushMenuThemes(); } catch (EntryPointNotFoundException) {}
        var size = SystemInformation.SmallIconSize;
        using var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(image)) {
            var ink = Palette.IsTaskbarDark ? 1f : 0f;
            var tint = new ImageAttributes();
            tint.SetColorMatrix(new ColorMatrix(new[] {
                new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
                new float[] { 0, 0, 0, 1, 0 }, new float[] { ink, ink, ink, 0, 1 }
            }));
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            graphics.DrawImage(mic, new Rectangle(Point.Empty, size), 0, 0, mic.Width, mic.Height, GraphicsUnit.Pixel, tint);
        }
        var previous = drawn;
        drawn = image.GetHicon();
        icon.Icon = Icon.FromHandle(drawn);
        if (previous != IntPtr.Zero) DestroyIcon(previous);
    }

    public void Dispose() {
        icon.Visible = false;
        icon.Dispose();
    }
}

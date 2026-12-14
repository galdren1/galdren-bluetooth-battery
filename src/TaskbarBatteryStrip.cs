using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

internal sealed class TaskbarBatteryStrip : NativeWindow, IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 850 };
    private BatteryReading[] readings = [];
    private Rectangle lastBounds;
    private nint lastTaskbar;
    private bool repaint;
    private bool shown;
    private bool dark;
    private bool highContrast;
    private nint foregroundHook;
    private readonly WinEvent foreground;

    internal TaskbarBatteryStrip()
    {
        // A click-through layered window moves independently of Explorer and never takes focus.
        CreateHandle(new CreateParams
        {
            Caption = TaskbarLayout.BatteryWindowTitle,
            Style = unchecked((int)0x80000000),
            ExStyle = 0x080800A8, // NoActivate, Layered, ToolWindow, Transparent, TopMost
        });
        timer.Tick += (_, _) => RefreshPosition();
        foreground = (_, _, _, _, _, _, _) => RefreshPosition();
    }

    internal void SetReadings(BatteryReading[] devices)
    {
        var sorted = devices.OrderBy(device => !device.Level.HasValue).ThenBy(device => TrayGlyph.GetKind(device.Name))
            .ThenBy(device => device.Name).ToArray();
        repaint |= !readings.SequenceEqual(sorted);
        readings = sorted;
        timer.Enabled = readings.Length > 0;
        if (timer.Enabled && foregroundHook == 0)
            foregroundHook = SetWinEventHook(3, 3, 0, foreground, 0, 0, 0x0002);
        else if (!timer.Enabled) StopHook();
        RefreshPosition();
    }

    private void RefreshPosition()
    {
        UpdatePosition();
        int interval = shown ? 1_100 : 3_000;
        if (timer.Interval != interval) timer.Interval = interval;
    }

    private void UpdatePosition()
    {
        if (readings.Length == 0) { Hide(); return; }
        if (TaskbarLayout.Read() is not { } layout || TaskbarLayout.LegacyBatteryVisible())
        {
            Hide();
            return;
        }
        int count = Math.Min(5, readings.Length);
        Rectangle bounds = layout.Battery(count);
        while (bounds.IsEmpty && count > 1) bounds = layout.Battery(--count);
        if (bounds.IsEmpty) { Hide(); return; }
        bool newDark = TaskbarLayout.Dark;
        bool newHighContrast = SystemInformation.HighContrast;
        repaint |= dark != newDark || highContrast != newHighContrast;
        bool reposition = !shown || bounds != lastBounds || layout.Handle != lastTaskbar;
        if (!reposition && !repaint)
        {
            if (TaskbarLayout.IsBehindTaskbar(Handle, layout.Handle)) Raise();
            return;
        }
        if (shown && !repaint && bounds.Size == lastBounds.Size &&
            SetWindowPos(Handle, new nint(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010))
        {
            lastBounds = bounds;
            lastTaskbar = layout.Handle;
            return;
        }
        dark = newDark;
        highContrast = newHighContrast;
        int width = bounds.Width, height = bounds.Height;
        float scale = (float)layout.Scale;
        const int deviceSpacing = 57;
        const int inset = 9;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.ScaleTransform(scale, scale);
        using var separator = new Pen(Color.FromArgb(95, 173, 175, 178));
        graphics.DrawLine(separator, 0.5f, 3, 0.5f, 21);
        Color color = highContrast ? SystemColors.MenuText : dark ? Color.WhiteSmoke : Color.FromArgb(29, 26, 34);
        using var brush = new SolidBrush(color);
        using var font = new Font("Segoe UI", 12, GraphicsUnit.Pixel);
        for (int i = 0; i < count; i++)
        {
            var reading = readings[i];
            using var glyph = TrayGlyph.Draw(TrayGlyph.GetKind(reading.Name), (int)Math.Ceiling(18 * scale));
            float left = inset + deviceSpacing * i;
            if (dark && !highContrast) graphics.DrawImage(glyph, left, 3, 18, 18);
            else
            {
                using var tint = new ImageAttributes();
                tint.SetColorMatrix(new ColorMatrix { Matrix00 = 0, Matrix11 = 0, Matrix22 = 0,
                    Matrix40 = color.R / 255f, Matrix41 = color.G / 255f, Matrix42 = color.B / 255f });
                graphics.DrawImage(glyph, new Rectangle((int)left, 3, 18, 18), 0, 0, glyph.Width, glyph.Height,
                    GraphicsUnit.Pixel, tint);
            }
            graphics.DrawString(reading.Level is int level ? $"{level}%" : "—", font, brush, left + 20, 4.5f);
        }

        if (!Present(bitmap, bounds)) { Hide(); return; }
        // A recreated Explorer taskbar can cover an existing topmost layered window.
        if (reposition && !Raise()) { Hide(); return; }
        lastBounds = bounds;
        lastTaskbar = layout.Handle;
        repaint = false;
        shown = true;
    }

    private bool Raise() => SetWindowPos(Handle, new nint(-1), 0, 0, 0, 0, 0x0053);

    private bool Present(Bitmap bitmap, Rectangle bounds)
    {
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint image = bitmap.GetHbitmap(Color.FromArgb(0));
        nint original = SelectObject(dc, image);
        try
        {
            Point location = bounds.Location;
            Size size = bounds.Size;
            Point source = Point.Empty;
            var blend = new BlendFunction { Opacity = 255, AlphaFormat = 1 };
            return UpdateLayeredWindow(Handle, 0, ref location, ref size, dc, ref source, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(dc, original);
            DeleteObject(image);
            DeleteDC(dc);
        }
    }

    private void Hide()
    {
        if (!shown) return;
        ShowWindow(Handle, 0);
        shown = false;
    }

    public void Dispose()
    {
        StopHook();
        timer.Dispose();
        DestroyHandle();
    }

    private void StopHook()
    {
        if (foregroundHook == 0) return;
        UnhookWinEvent(foregroundHook);
        foregroundHook = 0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction { public byte Operation, Flags, Opacity, AlphaFormat; }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint window, nint destination, ref Point location, ref Size size, nint source, ref Point offset, uint color, ref BlendFunction blend, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    private delegate void WinEvent(nint hook, uint type, nint hwnd, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
}

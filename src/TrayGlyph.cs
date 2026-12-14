using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal enum DeviceGlyph { Battery, Headphones, Keyboard, Mouse }

internal static class TrayGlyph
{
    internal static DeviceGlyph GetKind(string name)
    {
        if (name.Contains("mouse", StringComparison.OrdinalIgnoreCase) || name.Contains("мышь"))
            return DeviceGlyph.Mouse;
        if (name.Contains("keyboard", StringComparison.OrdinalIgnoreCase) || name.Contains("AULA", StringComparison.OrdinalIgnoreCase))
            return DeviceGlyph.Keyboard;
        if (name.Contains("buds", StringComparison.OrdinalIgnoreCase) || name.Contains("head", StringComparison.OrdinalIgnoreCase))
            return DeviceGlyph.Headphones;
        return DeviceGlyph.Battery;
    }

    internal static Icon CreateIcon(DeviceGlyph kind)
    {
        int[] sizes = [16, 20, 24, 32];
        using var ico = new MemoryStream();
        using var directory = new BinaryWriter(ico);
        directory.Write((ushort)0);
        directory.Write((ushort)1);
        directory.Write((ushort)sizes.Length);
        int offset = 6 + sizes.Length * 16;
        var frames = new List<byte[]>(sizes.Length);
        foreach (int size in sizes)
        {
            using var bitmap = Draw(kind, size);
            using var frame = new MemoryStream();
            bitmap.Save(frame, ImageFormat.Png);
            frames.Add(frame.ToArray());
            directory.Write((byte)size);
            directory.Write((byte)size);
            directory.Write((ushort)0);
            directory.Write((ushort)1);
            directory.Write((ushort)32);
            directory.Write((int)frame.Length);
            directory.Write(offset);
            offset += (int)frame.Length;
        }
        foreach (byte[] frame in frames) directory.Write(frame);
        ico.Position = 0;
        using var source = new Icon(ico, SystemInformation.SmallIconSize);
        return (Icon)source.Clone();
    }

    internal static Bitmap Draw(DeviceGlyph kind, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.ScaleTransform(size / 24f, size / 24f);
        var color = SystemInformation.HighContrast ? SystemColors.MenuText : Color.WhiteSmoke;
        using var stroke = new Pen(color, 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        switch (kind)
        {
            case DeviceGlyph.Headphones:
                graphics.DrawArc(stroke, 4.5f, 3.5f, 15, 15, 180, 180);
                graphics.DrawLine(stroke, 4.5f, 11, 4.5f, 13);
                graphics.DrawLine(stroke, 19.5f, 11, 19.5f, 13);
                graphics.DrawRoundedRectangle(stroke, new RectangleF(3, 12.5f, 4, 6), new SizeF(1.5f, 1.5f));
                graphics.DrawRoundedRectangle(stroke, new RectangleF(17, 12.5f, 4, 6), new SizeF(1.5f, 1.5f));
                break;
            case DeviceGlyph.Keyboard:
                graphics.DrawRoundedRectangle(stroke, new RectangleF(2.5f, 6, 19, 12), new SizeF(2, 2));
                foreach (float x in new[] { 6, 9.5f, 13, 16.5f, 19 })
                    graphics.DrawLine(stroke, x, 10, x + .2f, 10);
                graphics.DrawLine(stroke, 7, 14, 17, 14);
                break;
            case DeviceGlyph.Mouse:
                graphics.DrawRoundedRectangle(stroke, new RectangleF(6, 2.5f, 12, 19), new SizeF(5.5f, 5.5f));
                graphics.DrawLine(stroke, 12, 5.5f, 12, 10);
                break;
            case DeviceGlyph.Battery:
                graphics.DrawRoundedRectangle(stroke, new RectangleF(3, 7, 16.5f, 10), new SizeF(2, 2));
                graphics.DrawLine(stroke, 22, 10, 22, 14);
                graphics.DrawLine(stroke, 7, 12, 15, 12);
                break;
        }
        return bitmap;
    }
}

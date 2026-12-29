// Writes src\Assets\app.ico from the drawing in PackedBox.cs. Only needed after a change to the drawing.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;

/// The icon of the app, drawn for 16, 24, 32 and 48 pixels.
public abstract class AppIcon
{
    public abstract string Name { get; }
    public abstract void Draw(Graphics g, int size);

    // The drawn size, how often each pixel is repeated, and the size of the picture around it.
    private static readonly int[][] Sizes = { new[] { 16, 1, 16 }, new[] { 24, 1, 24 }, new[] { 32, 1, 32 }, new[] { 48, 1, 48 }, new[] { 32, 2, 64 }, new[] { 48, 2, 96 }, new[] { 32, 4, 128 }, new[] { 48, 5, 256 } };

    private static int Main(string[] args)
    {
        AppIcon icon = new PackedBox(); byte[][] data = Sizes.Select(s => icon.Png(s[0], s[1], s[2])).ToArray();
        using (BinaryWriter w = new BinaryWriter(File.Create(args[0])))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)Sizes.Length); int at = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++) { byte n = (byte)(Sizes[i][2] % 256); w.Write(n); w.Write(n); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(data[i].Length); w.Write(at); at += data[i].Length; }
            foreach (byte[] b in data) w.Write(b);
        }
        return 0;
    }
    private byte[] Png(int size, int times, int full)
    {
        using (Bitmap a = new Bitmap(size, size, PixelFormat.Format32bppArgb)) using (Bitmap b = new Bitmap(full, full, PixelFormat.Format32bppArgb)) using (MemoryStream m = new MemoryStream())
        {
            using (Graphics g = Graphics.FromImage(a)) { g.SmoothingMode = SmoothingMode.None; g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit; Draw(g, size); }
            using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; int n = size * times, x = (full - n) / 2; g.DrawImage(a, new Rectangle(x, x, n, n), new Rectangle(0, 0, size, size), GraphicsUnit.Pixel); }
            b.Save(m, ImageFormat.Png); return m.ToArray();
        }
    }
}

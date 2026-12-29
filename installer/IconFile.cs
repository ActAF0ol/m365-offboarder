// Writes the icon of a design as an .ico file. Used by the build, not a part of the setup.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;

namespace M365OffboarderSetup
{
    internal static class IconFile
    {
        private static int Main(string[] args)
        {
            Design d = (Design)Activator.CreateInstance(Assembly.GetExecutingAssembly().GetTypes().Single(t => t.BaseType == typeof(Design)));
            int[][] sizes = { new[] { 16, 1 }, new[] { 32, 1 }, new[] { 48, 1 }, new[] { 32, 2 }, new[] { 48, 2 }, new[] { 32, 4 }, new[] { 32, 8 } };      // drawn size, enlarged in whole pixels
            byte[][] data = sizes.Select(s => Png(d, s[0], s[1])).ToArray();
            using (BinaryWriter w = new BinaryWriter(File.Create(args[0])))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int at = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++) { byte n = (byte)(sizes[i][0] * sizes[i][1] % 256); w.Write(n); w.Write(n); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(data[i].Length); w.Write(at); at += data[i].Length; }
                foreach (byte[] b in data) w.Write(b);
            }
            return 0;
        }
        private static byte[] Png(Design d, int size, int times)
        {
            using (Bitmap a = d.IconPicture(size)) using (Bitmap b = new Bitmap(size * times, size * times, PixelFormat.Format32bppArgb)) using (MemoryStream m = new MemoryStream())
            {
                using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(a, new Rectangle(0, 0, b.Width, b.Height)); }
                b.Save(m, ImageFormat.Png); return m.ToArray();
            }
        }
    }
}

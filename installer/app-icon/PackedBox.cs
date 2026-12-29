// "Packed box": the moving box from the setup as the icon of the app. Badge in front on its blue cord, plant looking out, tape down the side.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public class PackedBox : AppIcon
{
    public override string Name { get { return "Packed box"; } }

    public override void Draw(Graphics g, int size)
    {
        Art a = new Art(size, size);
        if (size <= 16) Draw16(a); else if (size <= 24) Draw24(a); else if (size <= 32) Draw32(a); else Draw48(a);
        a.Show(g);
    }

    private const int White = 0xFFFFFF, None = -1;
    private const int Box0 = 0xFFE8B8, Box1 = 0xF0C890, Box2 = 0xD8A868, Box3 = 0xB88048, Box4 = 0x885828, Box5 = 0x583818, BoxLine = 0x301C08;     // cardboard, light to dark
    private const int Tape1 = 0xFFF4D0, Tape2 = 0xE8D8A0, Tape3 = 0xC0A870;
    private const int Leaf1 = 0x58D048, Leaf2 = 0x209830, Leaf3 = 0x086020, LeafLine = 0x003010;
    private const int Clay1 = 0xF08050, Clay2 = 0xC85028, Clay3 = 0x883010;

    // ---------- the four sizes ----------
    private static void Draw48(Art a)
    {
        const int ox = 24, oy = 29, w = 18, d = 18, h = 18;
        BoxBack(a, ox, oy, w, d, h, 5);
        Leaf(a, 28, 19, 33, 9, 37, 4, 7.5, 0.1, false); Leaf(a, 28, 19, 23, 9, 18, 4, 7.5, 0.1, false); Leaf(a, 28, 19, 27, 9, 28, 1, 7.5, 0.1, false);
        Leaf(a, 28, 19, 22, 11, 15, 13, 7, 0.1, false); Leaf(a, 28, 19, 34, 11, 42, 13, 7, 0.1, false);
        Pot(a, 20, 17, 16, 14);
        BoxFront(a, ox, oy, w, d, h, 5, 2);
        a.Sprite(7, 15, new[] {
            "...CBBBb...",
            "..CB...Bb..",
            ".CB.....Bb.",
            ".CB.....Bb.",
            ".CB.....Bb.",
            "..CB...Bb..",
            "...CB.Bb...",
            "....CBb....",
            "....kgk....",
            "....kgk....",
            "kkkkkgkkkkk",
            "kBBBBkBBBbk",
            "kwwwwwwwwgk",
            "kwtthhhttgk",
            "kwthhhhhtgk",
            "kwthsssStgk",
            "kwttssSttgk",
            "kwtnnwnntgk",
            "kwnnnnnnngk",
            "kwwwwwwwwgk",
            "kwddddddwgk",
            "kwggggggggk",
            "kkkkkkkkkkk" }, "kwgCBbthsSnd", new[] { 0x182028, White, 0xB8C0C8, 0x88B0FF, 0x3060E8, 0x102888, 0x90D0D8, 0x503010, 0xF8C8A0, 0xD89868, 0x283870, 0x788090 });
    }

    private static void Draw32(Art a)
    {
        const int ox = 16, oy = 19, w = 12, d = 12, h = 12;
        BoxBack(a, ox, oy, w, d, h, 3);
        Leaf(a, 19, 12, 15, 7, 12, 2, 6, 0.1, false); Leaf(a, 19, 12, 23, 6, 27, 3, 6, 0.1, false); Leaf(a, 19, 12, 19, 6, 19, 0, 6, 0.1, false);
        Pot(a, 14, 11, 10, 9);
        BoxFront(a, ox, oy, w, d, h, 3, 1);
        a.Sprite(4, 10, new[] { "..CBB..", ".C...b.", ".B...b.", "..B.b..", "kkkBkkk", "kBBBBBk", "kthhhtk", "khssstk", "ktssstk", "knnwnnk", "kwwwwwk", "kwdddwk", "kkkkkkk" }, "kwCBbdhsnt", new[] { 0x182028, White, 0x88B0FF, 0x3060E8, 0x102888, 0x788090, 0x503010, 0xF8C8A0, 0x283870, 0x90D0D8 });
    }

    private static void Draw24(Art a)
    {
        const int ox = 12, oy = 14, w = 9, d = 9, h = 10;
        BoxBack(a, ox, oy, w, d, h, 2);
        a.Sprite(7, 0, new[] {
            "......oo......",
            ".ooo.oGgo.ooo.",
            "oGGGosGgsoGggo",
            "oGGGgsGgsGGggo",
            ".oGGGsGgsGggo.",
            ".osGGgGgGggso.",
            "..osGGGgggso..",
            "...osGGggso...",
            "....ooooooo..." }, "oGgs", new[] { LeafLine, Leaf1, Leaf2, Leaf3 });
        a.Sprite(11, 8, new[] { "kkkkkkkk", "kcccCCek", "kkcCCekk", ".kkkkkk." }, "kcCe", new[] { 0x401000, Clay1, Clay2, Clay3 });
        BoxFront(a, ox, oy, w, d, h, 2, 1);
        a.Sprite(2, 8, new[] { "..CCB..", ".CxxxB.", "..BxB..", "kkkBkkk", "kBBBBBk", "kthhhtk", "ktssstk", "knnnnnk", "kwwwwwk", "kkkkkkk" }, "kwCBxhsnt", new[] { 0x182028, White, 0x88B0FF, 0x3060E8, Box5, 0x503010, 0xF8C8A0, 0x283870, 0x90D0D8 });
    }

    /// Seen from the front: in this size only the open flaps tell a cardboard box from a planter.
    private static void Draw16(Art a)
    {
        a.Sprite(0, 0, new[] {
            ".....oo..oo.....",
            "....oGGooGgo....",
            ".....oGGGgo.....",
            "......oGgo......",
            "kkkkkkkGgkkkkkkk",
            "kMMMkDDGgDDkLLLk",
            ".kMMMDDDDDDLLLk.",
            ".kLLLLLTTLLLLLk.",
            "kLLLLLLTTLLLLLLk",
            "kksssssttssssskk",
            ".kBBBbbttbbbbdk.",
            ".kwwwbbttbbbbdk.",
            ".kwnwbbttbbbbdk.",
            ".kwwwbbttbbbbdk.",
            ".kddddddddddddk.",
            ".kkkkkkkkkkkkkk." },
            "koGgDLMbsdtTBwn", new[] { BoxLine, LeafLine, Leaf1, Leaf2, Box5, Box0, Box1, Box2, Box4, Box3, Tape2, White, 0x3060E8, White, 0x283870 });
    }

    // ---------- the box ----------
    private static void BoxBack(Art a, int ox, int oy, int w, int d, int h, int flap)
    {
        int y = oy - h; Art b = new Art(a.W, a.H); double fx = Math.Round(flap * 0.7), fy = Math.Round(flap * 0.75);
        b.Quad(ox - d, y + d / 2.0, d, -d / 2.0, -fx, -fy, delegate(int u, int v, int px, int py) { return v == 0 ? Box4 : v >= fy - 1 ? Box1 : Box3; });
        b.Quad(ox, y, w, w / 2.0, fx, -fy, delegate(int u, int v, int px, int py) { return v == 0 ? Box3 : v >= fy - 1 ? Box0 : Box2; });
        b.Quad(ox, y, w, w / 2.0, -d, d / 2.0, delegate(int u, int v, int px, int py) { return BoxLine; });
        b.Quad(ox - d, y + d / 2.0, d, -d / 2.0, 0, h, delegate(int u, int v, int px, int py) { return v == 0 ? Box2 : Art.Steps(px, py, v / 24.0, Box4, Box5, BoxLine); });
        b.Quad(ox, y, w, w / 2.0, 0, h, delegate(int u, int v, int px, int py) { return v == 0 ? Box1 : Art.Steps(px, py, v / 34.0 + Math.Max(0, 8 - u) / 30.0, Box3, Box4, Box5, BoxLine); });
        b.Edge(BoxLine); a.Paste(b, 0, 0, 0);
    }

    /// The two sides in front and their flaps, folded outward. tape = half the width of the strip.
    private static void BoxFront(Art a, int ox, int oy, int w, int d, int h, int flap, int tape)
    {
        int y = oy - h; Art b = new Art(a.W, a.H); double drop = Math.Round(flap * 0.8); int mid = d / 2;
        b.Quad(ox - d, y + d / 2.0, w, w / 2.0, 0, h, delegate(int u, int v, int px, int py)
        {
            if (u == w - 1) return Box1; if (v == h - 1) return Box3;
            return v < drop + flap / 2.0 + 2 - u / 26.0 && u < w - flap + 2 ? Box3 : Box2;
        });
        b.Quad(ox + w - d, y + (w + d) / 2.0, d, -d / 2.0, 0, h, delegate(int u, int v, int px, int py)
        {
            bool shade = v < drop + flap / 2.0 + 2 && u > flap - 3;
            if (u >= mid - tape && u < mid + tape) return u == mid - tape ? (shade ? Tape3 : Tape1) : u == mid + tape - 1 && tape > 1 ? Tape3 : shade ? Tape3 : Tape2;
            if (v == h - 1) return Box4;
            return shade ? Box4 : Box3;
        });
        b.Quad(ox - d, y + d / 2.0, w, w / 2.0, -flap, drop, delegate(int u, int v, int px, int py) { return v == 0 ? Box0 : Box1; });
        b.Quad(ox - d - flap, y + d / 2.0 + drop, w, w / 2.0, 0, 1, delegate(int u, int v, int px, int py) { return Box3; });
        b.Quad(ox + w - d, y + (w + d) / 2.0, d, -d / 2.0, flap, drop, delegate(int u, int v, int px, int py)
        {
            if (u >= mid - tape && u < mid + tape) return u == mid - tape ? White : u == mid + tape - 1 && tape > 1 ? Tape3 : Tape1;
            return v == 0 ? Box1 : Box2;
        });
        b.Quad(ox + w - d + flap, y + (w + d) / 2.0 + drop, d, -d / 2.0, 0, 1, delegate(int u, int v, int px, int py) { return u >= mid - tape && u < mid + tape ? Tape3 : Box4; });
        b.Edge(BoxLine); a.Paste(b, 0, 0, 0);
    }

    // ---------- the plant ----------
    private static void Pot(Art a, int x, int y, int w, int h)
    {
        Art p = new Art(w + 2, h + 2); int rim = Math.Max(2, h / 4), e = Math.Max(1, w / 8);
        for (int j = 0; j < w; j++)
        {
            double q = (j - (w - 1) / 2.0) / (w / 2.0), bow = Math.Sqrt(Math.Max(0, 1 - q * q)) * e; double lit = j / (double)w;
            for (int i = 0; i < h; i++)
            {
                if (i < e - bow) continue;
                if (i < e + bow - 0.5) { p.Set(j + 1, i + 1, i < e - bow + 1 ? Clay1 : 0x402010); continue; }
                if (i < e + bow + rim) { p.Set(j + 1, i + 1, lit < 0.25 ? 0xFFA878 : lit < 0.65 ? 0xE06838 : 0xA84018); continue; }
                double inset = w / 12.0 + (i - rim - e) * 0.2; if (j < inset || j >= w - inset) continue;
                p.Set(j + 1, i + 1, i < e + bow + rim + 1 ? Clay3 : lit < 0.3 ? Clay1 : lit < 0.62 ? Clay2 : Clay3);
            }
        }
        p.Edge(0x401000); a.Paste(p, x, y, 0);
    }

    private static void Leaf(Art a, double x0, double y0, double x1, double y1, double x2, double y2, double width, double stalk, bool behind)
    {
        Art b = new Art(a.W, a.H); const int n = 40;
        for (int y = 0; y < a.H; y++) for (int x = 0; x < a.W; x++)
            {
                double best = 1e9, side = 0, at = 0;
                for (int i = 0; i <= n; i++)
                {
                    double t = i / (double)n, m = 1 - t, px = m * m * x0 + 2 * m * t * x1 + t * t * x2, py = m * m * y0 + 2 * m * t * y1 + t * t * y2;
                    double q = (x - px) * (x - px) + (y - py) * (y - py);
                    if (q < best) { best = q; at = t; double tx = m * (x1 - x0) + t * (x2 - x1), ty = m * (y1 - y0) + t * (y2 - y1); side = (tx * (y - py) - ty * (x - px)) / Math.Max(0.01, Math.Sqrt(tx * tx + ty * ty)); }
                }
                double q1 = Math.Max(0, (at - stalk) / (1 - stalk)), half = at < stalk ? 0.6 : width / 2 * Math.Sqrt(Math.Sin(Math.PI * Math.Pow(q1, 0.9)));
                if (Math.Sqrt(best) > Math.Max(0.6, half)) continue;
                b.Set(x, y, behind ? (side < 0 ? Leaf3 : 0x044818) : at < stalk || (Math.Abs(side) < 0.5 && at < 0.85) ? Leaf3 : side < 0 ? (width > 8 && q1 > 0.3 && q1 < 0.6 && side < -2 && side > -3.2 ? 0xB0F0A0 : Leaf1) : Leaf2);
            }
        b.Edge(LeafLine);
        for (int y = 0; y < a.H; y++) for (int x = 0; x < a.W; x++) { int c = b.Get(x, y), under = a.Get(x, y); b.Set(x, y, c == LeafLine && (under == Leaf1 || under == Leaf2) ? Leaf3 : c); }     // softer where one leaf lies on another
        a.Paste(b, 0, 0, 0);
    }

    // ---------- pixels ----------
    private sealed class Art
    {
        public delegate int Pen5(int u, int v, int x, int y);
        public delegate int Pen3(int x, int y);
        public readonly int W, H;
        private readonly int[] _p;
        public Art(int w, int h) { W = w; H = h; _p = new int[w * h]; for (int i = 0; i < _p.Length; i++) _p[i] = None; }
        public void Set(int x, int y, int c) { if (c != None && x >= 0 && y >= 0 && x < W && y < H) _p[y * W + x] = c; }
        public int Get(int x, int y) { return x >= 0 && y >= 0 && x < W && y < H ? _p[y * W + x] : None; }
        public void Fill(int x, int y, int w, int h, int c) { for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) Set(x + i, y + j, c); }

        private static readonly int[] Order = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        /// One of two colors: the larger t, the more often the second one.
        public static int Mix(int x, int y, double t, int c1, int c2) { return t * 17 > Order[(y & 3) * 4 + (x & 3)] + 1 ? c2 : c1; }

        /// The colors one after the other, each a clear step with a narrow mixed border.
        public static int Steps(int x, int y, double t, params int[] c)
        {
            double p = Math.Max(0, Math.Min(0.999, t)) * c.Length; int i = (int)p; double f = p - i;
            return i + 1 < c.Length && f > 0.6 ? Mix(x, y, (f - 0.6) / 0.4, c[i], c[i + 1]) : c[i];
        }

        /// A parallelogram: a corner and the two edges from it. The pen gets the place along the edges, in pixels.
        public void Quad(double x0, double y0, double ax, double ay, double bx, double by, Pen5 pen)
        {
            double det = ax * by - ay * bx, la = Math.Max(Math.Abs(ax), Math.Abs(ay)), lb = Math.Max(Math.Abs(bx), Math.Abs(by));
            int l = (int)Math.Floor(x0 + Math.Min(0, ax) + Math.Min(0, bx)) - 1, r = (int)Math.Ceiling(x0 + Math.Max(0, ax) + Math.Max(0, bx)) + 1;
            int t = (int)Math.Floor(y0 + Math.Min(0, ay) + Math.Min(0, by)) - 1, b = (int)Math.Ceiling(y0 + Math.Max(0, ay) + Math.Max(0, by)) + 1;
            for (int y = Math.Max(0, t); y < Math.Min(H, b); y++) for (int x = Math.Max(0, l); x < Math.Min(W, r); x++)
                {
                    double px = x + 0.5 - x0, py = y + 0.5 - y0, u = (px * by - py * bx) / det, v = (ax * py - ay * px) / det;
                    if (u < -1e-9 || v < -1e-9 || u >= 1 - 1e-9 || v >= 1 - 1e-9) continue;
                    Set(x, y, pen((int)Math.Floor(u * la + 1e-6), (int)Math.Floor(v * lb + 1e-6), x, y));
                }
        }
        public void Poly(Pen3 pen, params double[] p)
        {
            int n = p.Length / 2;
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
                {
                    bool inside = false; double px = x + 0.5, py = y + 0.5;
                    for (int i = 0, j = n - 1; i < n; j = i++)
                        if ((p[2 * i + 1] > py) != (p[2 * j + 1] > py) && px < (p[2 * j] - p[2 * i]) * (py - p[2 * i + 1]) / (p[2 * j + 1] - p[2 * i + 1]) + p[2 * i]) inside = !inside;
                    if (inside) Set(x, y, pen(x, y));
                }
        }
        /// The first pixels below the line between two corners.
        public void Line(double x0, double y0, double x1, double y1, int c)
        {
            if (x1 < x0) { double s = x0; x0 = x1; x1 = s; s = y0; y0 = y1; y1 = s; }
            if (x1 - x0 >= Math.Abs(y1 - y0)) { for (int x = (int)Math.Round(x0); x < x1 - 0.01; x++) Set(x, (int)Math.Ceiling(y0 + (x + 0.5 - x0) * (y1 - y0) / (x1 - x0) - 0.5 - 1e-6), c); return; }
            if (y1 < y0) { double s = x0; x0 = x1; x1 = s; s = y0; y0 = y1; y1 = s; }
            for (int y = (int)Math.Round(y0); y < y1 - 0.01; y++) Set((int)Math.Ceiling(x0 + (y + 0.5 - y0) * (x1 - x0) / (y1 - y0) - 0.5 - 1e-6), y, c);
        }
        public void Sprite(int x, int y, string[] rows, string keys, int[] colors)
        {
            for (int j = 0; j < rows.Length; j++) for (int i = 0; i < rows[j].Length; i++) { int k = keys.IndexOf(rows[j][i]); if (k >= 0) Set(x + i, y + j, colors[k]); }
        }
        /// lean: 0 = straight, 1 = right side goes down, -1 = right side goes up, one pixel for two.
        public void Paste(Art b, int x, int y, int lean)
        {
            for (int i = 0; i < b.W; i++) for (int j = 0; j < b.H; j++) Set(x + i, y + j + lean * ((i + 1) / 2), b.Get(i, j));
        }
        /// A dark line around everything that is there.
        public void Edge(int c)
        {
            List<int> at = new List<int>();
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (Get(x, y) == None && (Get(x - 1, y) != None || Get(x + 1, y) != None || Get(x, y - 1) != None || Get(x, y + 1) != None)) at.Add(y * W + x);
            foreach (int i in at) _p[i] = c;
        }
        public void Show(Graphics g)
        {
            using (Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            {
                int[] q = new int[_p.Length]; for (int i = 0; i < q.Length; i++) q[i] = _p[i] == None ? 0 : unchecked((int)0xFF000000) | _p[i];
                BitmapData d = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                Marshal.Copy(q, 0, d.Scan0, q.Length); b.UnlockBits(d);
                g.DrawImage(b, new Rectangle(0, 0, W, H), new Rectangle(0, 0, W, H), GraphicsUnit.Pixel);
            }
        }
    }
}

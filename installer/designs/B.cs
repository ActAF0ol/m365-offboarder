// "Moving out": the last day at the office. A box with the things from the desk, a computer that is off, a door that is open.
// Everything is placed pixel by pixel in a parallel view: x goes right and down, y goes left and down (one down for two across), z goes up.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace M365OffboarderSetup
{
    internal class DesignB : Design
    {
        public override string Name { get { return "Moving out"; } }

        public override void Icon(Graphics g, int size)
        {
            Art a = new Art(size, size);
            if (size <= 16) Small(a); else if (size <= 32) Medium(a); else Large(a);
            a.Show(g);
        }
        public override void Panel(Graphics g)
        {
            Art a = new Art(PanelWidth, PanelHeight);
            Room(a); Desk(a); Carton(a);
            a.Show(g);
        }

        // ---------- the colors ----------
        private const int Black = 0x000000, White = 0xFFFFFF, None = -1;
        private const int Box1 = 0xF0C890, Box2 = 0xD8A868, Box3 = 0xB88048, Box4 = 0x885828, Box5 = 0x583818, BoxLine = 0x301C08;     // cardboard, light to dark
        private const int Tape1 = 0xFFF4D0, Tape2 = 0xE8D8A0, Tape3 = 0xC0A870;
        private const int Leaf1 = 0x58D048, Leaf2 = 0x209830, Leaf3 = 0x086020, LeafLine = 0x003010;
        private const int Clay1 = 0xF08050, Clay2 = 0xC85028, Clay3 = 0x883010;
        private const int Pc1 = 0xF4ECD4, Pc2 = 0xDCD0B0, Pc3 = 0xB0A484, Pc4 = 0x787058, PcLine = 0x302C20;

        // ---------- the picture on the left ----------
        private const int Cx = 48, Cy = 106;             // where the two walls meet the floor
        private static Point At(int x, int y, int z) { return new Point(Cx + x - y, Cy + (x + y) / 2 - z); }

        private static void Room(Art a)
        {
            for (int px = 0; px < a.W; px++)
            {
                bool left = px < Cx; int foot = Cy + (left ? Cx - px : px - Cx + 1) / 2;
                for (int py = 0; py < a.H; py++)
                {
                    int c;
                    if (py < foot)
                    {
                        int up = foot - 1 - py;
                        c = left ? Art.Steps(px, py, up / 140.0, 0x307880, 0x286C78, 0x206070, 0x185464) : Art.Steps(px, py, up / 150.0, 0x60A4A4, 0x549898, 0x488C90, 0x3C8088);
                        if (up < 6) c = left ? 0x204858 : 0x385C70;
                        if (up == 6) c = left ? 0x5898A0 : 0x98C8C8;
                        if (up == 0) c = 0x102030;
                    }
                    else
                    {
                        int sx = px - Cx, sy = 2 * (py - Cy); int tx = (sx + sy + 960) / 2, ty = (sy - sx + 960) / 2;
                        bool odd = ((tx / 15 + ty / 15) & 1) == 0;
                        c = odd ? 0x7088A0 : 0x607890;
                    }
                    a.Set(px, py, c);
                }
            }
            for (int py = 0; py < Cy; py++) a.Set(Cx, py, 0x103848);

            // the window in the left wall: the evening outside
            Point w = At(0, 42, 100);
            Art.Pen5 sky = delegate(int u, int v, int x, int y)
            {
                if (u < 2 || v < 2 || u > 29 || v > 35) return u == 0 || v == 0 ? 0xE0ECF0 : u == 31 || v == 37 ? 0x506878 : 0xB0C4D0;
                if (u == 15 || u == 16 || v == 17 || v == 18) return u == 16 || v == 18 ? 0x708898 : 0xC8D8E0;
                int[] skyline = { 25, 25, 25, 25, 25, 19, 19, 19, 19, 19, 19, 28, 28, 28, 23, 23, 23, 23, 23, 23, 15, 15, 15, 15, 15, 27, 27, 27, 27, 27 };
                int top = skyline[Math.Min(29, u - 1)];
                if (v >= top) return ((u % 3) == 0 && (v % 3) == 1 && (u * 7 + v * 5) % 4 != 0) ? 0xF8E070 : 0x182848;
                return Art.Steps(x, y, v / 27.0, 0x2848A0, 0x5070C0, 0x9890C8, 0xE0A0A0, 0xF8B878);
            };
            a.Quad(w.X, w.Y, 32, -16, 0, 38, sky);
            a.Line(w.X, w.Y + 38, w.X + 32, w.Y + 22, 0x102838);
            a.Quad(w.X - 2, w.Y + 40, 36, -18, 0, 3, delegate(int u, int v, int x, int y) { return v == 0 ? 0xF0F8F8 : v == 1 ? 0xA8BCC8 : 0x486070; });

            // the clock: five o'clock
            Point k = At(5, 0, 92);
            Art face = new Art(17, 17);
            for (int y = 0; y < 17; y++) for (int x = 0; x < 17; x++)
                {
                    double d = Math.Sqrt((x - 8) * (x - 8) + (y - 8) * (y - 8));
                    if (d < 8.4) face.Set(x, y, d > 7.2 ? 0x182028 : d > 6.2 ? (x + y < 16 ? 0x708890 : 0xC0D0D8) : 0xF8F8F0);
                }
            face.Set(8, 3, Black); face.Set(8, 13, Black); face.Set(3, 8, Black); face.Set(13, 8, Black);
            for (int i = 0; i < 5; i++) face.Set(8, 8 - i, Black);
            face.Set(9, 9, Black); face.Set(9, 10, Black); face.Set(10, 11, Black); face.Set(10, 10, Black); face.Set(8, 8, 0xC00000);
            a.Paste(face, k.X, k.Y, 1);

            // the door in the right wall
            Point d0 = At(24, 0, 72);
            a.Quad(d0.X - 3, d0.Y - 5, 42, 21, 0, 74, delegate(int u, int v, int x, int y) { return u == 0 || v == 0 ? 0xC8E0E0 : u >= 41 || v == 4 ? 0x182838 : 0x486C80; });
            a.Quad(d0.X, d0.Y, 36, 18, 0, 72, delegate(int u, int v, int x, int y) { return Art.Steps(x, y, (35 - u) / 30.0, 0xFFFFF0, 0xFFF8B8, 0xF8E070); });
            // the light on the floor
            Point f0 = At(24, 0, 0);
            a.Poly(delegate(int x, int y) { return Art.Steps(x, y, (y - f0.Y - 10) / 40.0, 0xF8F0B0, 0xD0D0A0, 0xA8B0A0, 0x8898A0); }, f0.X + 16, f0.Y + 8, f0.X + 36, f0.Y + 18, f0.X + 48, f0.Y + 58, f0.X + 2, f0.Y + 58);
            // the door itself, half open into the room
            a.Quad(d0.X, d0.Y, 20, 20, 0, 72, delegate(int u, int v, int x, int y)
            {
                if (u == 0) return 0x102030; if (v == 0) return 0x88B0C0;
                bool frame = u >= 4 && u <= 15 && (v >= 7 && v <= 29 || v >= 38 && v <= 64);
                if (frame)
                {
                    int t = v < 34 ? 7 : 38, b = v < 34 ? 29 : 64;
                    if (u == 4 || v == t) return 0x183048; if (u == 15 || v == b) return 0x7098B0;
                    return 0x305470;
                }
                return 0x406888;
            });
            a.Quad(d0.X + 20, d0.Y + 20, 2, -1, 0, 72, delegate(int u, int v, int x, int y) { return u == 0 ? 0xFFFFFF : 0x90A8B0; });
            a.Line(d0.X, d0.Y + 72, d0.X + 20, d0.Y + 92, 0x102030);
            a.Fill(d0.X + 16, d0.Y + 52, 3, 3, 0xF0D060); a.Set(d0.X + 16, d0.Y + 52, White); a.Set(d0.X + 18, d0.Y + 54, 0x806010); a.Fill(d0.X + 16, d0.Y + 55, 3, 1, 0x102030);

            // the sign over it
            Art sign = new Art(32, 14);
            sign.Fill(0, 0, 32, 14, 0x400000); sign.Fill(1, 1, 30, 12, 0xD00000); sign.Fill(1, 1, 30, 1, 0xFF6050); sign.Fill(1, 1, 1, 12, 0xFF6050); sign.Fill(1, 12, 30, 1, 0x800000); sign.Fill(30, 1, 1, 12, 0x800000);
            sign.Sprite(4, 3, new[] { "WWWWW.WW..WW.WW.WWWWWW", "WW....WW..WW.WW.WWWWWW", "WW.....WWWW..WW...WW..", "WWWW....WW...WW...WW..", "WWWW....WW...WW...WW..", "WW.....WWWW..WW...WW..", "WW....WW..WW.WW...WW..", "WWWWW.WW..WW.WW...WW.." }, "W", new[] { White });
            Point s = At(26, 0, 93); a.Paste(sign, s.X, s.Y, 1);
        }

        private static void Desk(Art a)
        {
            const int top = 28;
            // the shadow under it, the drawers, the top
            Point p = At(0, 4, 0);
            a.Quad(p.X, p.Y, 34, 17, -60, 30, delegate(int u, int v, int x, int y) { return 0x384C60; });
            Block(a, At(0, 6, 0), 27, 18, top - 3, 0x90A8B8, 0x889CAC, 0x607488, 0x182430, None);
            Point d = At(27, 24, top - 3);
            a.Quad(d.X, d.Y, 18, -9, 0, 25, delegate(int u, int v, int x, int y)
            {
                if (u == 0 || u == 17) return 0x182430; int k = v % 12; if (v >= 24) return 0x182430;
                if (k == 11) return 0x182430; if (k == 0) return 0x90A8B8; if (k == 4 && u > 5 && u < 12) return 0xE0E8F0; if (k == 5 && u > 5 && u < 13) return 0x283848; return 0x607488;
            });
            Block(a, At(0, 5, top - 3), 30, 60, 3, 0xB8C8D4, 0x90A4B4, 0x708498, 0x182430, 0xE8F0F4);

            // the computer: the case, the foot, the screen that is off
            Block(a, At(4, 13, top), 23, 28, 8, Pc1, Pc2, Pc3, PcLine, White);
            Point c = At(27, 41, top + 8);
            a.Quad(c.X, c.Y, 28, -14, 0, 8, delegate(int u, int v, int x, int y) { return v == 3 && u > 14 && u < 25 ? PcLine : v == 4 && u > 14 && u < 25 ? Pc1 : u > 2 && u < 9 && (v == 2 || v == 4) ? Pc4 : None; });
            Block(a, At(8, 18, top + 8), 14, 16, 2, Pc4, Pc4, Pc4, PcLine, None);
            Block(a, At(5, 17, top + 11), 14, 20, 21, Pc1, Pc2, Pc3, PcLine, None);
            Point s0 = At(5, 37, top + 32);
            for (int i = 0; i < 5; i++) a.Quad(s0.X + 3, s0.Y + 5 + i * 3, 7, 3.5, 0, 1, delegate(int u, int v, int x, int y) { return Pc4; });
            Block(a, At(18, 14, top + 10), 6, 26, 25, Pc1, Pc2, Pc3, PcLine, White);
            Point m = At(24, 40, top + 35);
            a.Quad(m.X, m.Y, 26, -13, 0, 25, delegate(int u, int v, int x, int y)
            {
                if (u < 3 || u > 22 || v < 3 || v > 19) return v == 22 && u > 18 && u < 22 ? Pc4 : None;
                bool cu = u == 3 || u == 22, cv = v == 3 || v == 19; if (cu && cv) return None;
                if (u == 3 || v == 3) return PcLine; if (u == 22 || v == 19) return Pc1;
                int g = u + v; if (g >= 11 && g <= 13 && u < 11 && v < 12) return 0x78A098;
                return Art.Steps(x, y, (u + v - 6) / 34.0, 0x385858, 0x284444, 0x182C34);
            });
        }

        private static void Carton(Art a)
        {
            const int w = 50, d = 42, h = 46, flap = 13; int ox = 55, oy = 252 - (w + d) / 2;
            // the shadow on the floor
            for (int y = 190; y < a.H; y++) for (int x = 0; x < a.W; x++)
                {
                    double fx = (x - ox + 2.0 * (y - oy)) / 2, fy = (2.0 * (y - oy) - (x - ox)) / 2;
                    if (fx > 0 && fx < w + 15 && fy > -6 && fy < d + 2 && (fx < w + 10 || ((x + y) & 1) == 0)) a.Set(x, y, 0x304050);
                }
            BoxBack(a, ox, oy, w, d, h, flap);
            Photo(a, 63, 141);
            Plant(a, 37, 177);
            a.Sprite(54, 185, MugRows, "kwgiR", new[] { 0x202028, White, 0xB0B8C8, 0x504848, 0xD81818 });
            BoxFront(a, ox, oy, w, d, h, flap);
            // two arrows: this side up
            Art up = new Art(17, 14);
            up.Sprite(0, 0, new[] { "...x.......x...", "..xxx.....xxx..", ".xxxxx...xxxxx.", "xxxxxxx.xxxxxxx", "..xxx.....xxx..", "..xxx.....xxx..", "..xxx.....xxx..", "..xxx.....xxx..", "...............", "xxxxxxxxxxxxxxx", "xxxxxxxxxxxxxxx" }, "x", new[] { Box4 });
            a.Paste(up, 44, 219, 1);
            // the cord comes out of the box, lies on the flap and hangs down
            Cord(a, 43, 191, 38, 193); Cord(a, 50, 195, 45, 197);
            Cord(a, 38, 193, 25, 203); Cord(a, 45, 197, 32, 207);
            Cord(a, 25, 203, 28, 209); Cord(a, 32, 207, 29, 209);
            Badge(a, 21, 206);
        }

        private static void Cord(Art a, int x0, int y0, int x1, int y1)
        {
            int n = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            for (int i = 0; i <= n; i++) { int x = x0 + (int)Math.Round((x1 - x0) * i / (double)n), y = y0 + (int)Math.Round((y1 - y0) * i / (double)n); a.Set(x, y + 1, 0x102060); a.Set(x + 1, y, 0x2048C8); a.Set(x, y, 0x5080F8); a.Set(x + 1, y + 1, 0x102060); }
        }

        private static readonly string[] MugRows = {
            "....kkkkkkk.......", "..kkwwwwwwwkk.....", ".kwwiiiiiiiwwk....", ".kwiiiiiiiiiwk....", ".kwwwiiiiiwwwkkkk.", ".kwwwwwwwwwggkwwgk", ".kwwwwwwwwgggkkkgk", ".kwwRRwRRwgggk.kgk", ".kwRRRRRRRgggk.kgk",
            ".kwRRRRRRRgggk.kgk", ".kwwRRRRRwgggkkwgk", ".kwwwRRRwwgggkwgk.", ".kwwwwRwwwgggkkk..", ".kwwwwwwwwgggk....", ".kwwwwwwwwgggk....", "..kkwwwwwggkk.....", "....kkkkkkk......." };

        /// A block with three sides that can be seen, dark lines around it and a light one where top and front meet.
        private static void Block(Art a, Point back, int w, int d, int h, int top, int left, int right, int line, int light)
        {
            int x = back.X, y = back.Y - h;
            a.Quad(x, y, w, w / 2.0, -d, d / 2.0, delegate(int u, int v, int px, int py) { return top; });
            a.Quad(x - d, y + d / 2.0, w, w / 2.0, 0, h, delegate(int u, int v, int px, int py) { return left; });
            a.Quad(x + w - d, y + (w + d) / 2.0, d, -d / 2.0, 0, h, delegate(int u, int v, int px, int py) { return right; });
            if (light != None) { a.Line(x - d, y + d / 2.0, x + w - d, y + (w + d) / 2.0, light); a.Line(x + w - d, y + (w + d) / 2.0, x + w, y + w / 2.0, light); }
            a.Line(x, y, x + w, y + w / 2.0, line); a.Line(x - d, y + d / 2.0, x, y, line);
            a.Line(x - d, y + d / 2.0 + h, x + w - d, y + (w + d) / 2.0 + h, line); a.Line(x + w - d, y + (w + d) / 2.0 + h, x + w, y + w / 2.0 + h, line);
            a.Fill(x - d, y + d / 2, 1, h + 1, line); a.Fill(x + w - 1, y + w / 2, 1, h + 1, line);
        }

        private static void BoxBack(Art a, int ox, int oy, int w, int d, int h, int flap)
        {
            int y = oy - h; Art b = new Art(a.W, a.H); double fx = Math.Round(flap * 0.7), fy = Math.Round(flap * 0.75);
            // two flaps behind
            b.Quad(ox - d, y + d / 2.0, d, -d / 2.0, -fx, -fy, delegate(int u, int v, int px, int py) { return v == 0 ? Box4 : v >= fy - 1 ? Box1 : Box3; });
            b.Quad(ox, y, w, w / 2.0, fx, -fy, delegate(int u, int v, int px, int py) { return v == 0 ? Box3 : v >= fy - 1 ? 0xFFE8B8 : Box2; });
            // the inside
            b.Quad(ox, y, w, w / 2.0, -d, d / 2.0, delegate(int u, int v, int px, int py) { return BoxLine; });
            b.Quad(ox - d, y + d / 2.0, d, -d / 2.0, 0, h, delegate(int u, int v, int px, int py) { return v == 0 ? Box2 : Art.Steps(px, py, v / 24.0, Box4, Box5, BoxLine); });
            b.Quad(ox, y, w, w / 2.0, 0, h, delegate(int u, int v, int px, int py) { return v == 0 ? Box1 : Art.Steps(px, py, v / 34.0 + Math.Max(0, 8 - u) / 30.0, Box3, Box4, Box5, BoxLine); });
            b.Edge(BoxLine); a.Paste(b, 0, 0, 0);
        }

        private static void BoxFront(Art a, int ox, int oy, int w, int d, int h, int flap)
        {
            int y = oy - h; Art b = new Art(a.W, a.H); double drop = Math.Round(flap * 0.8); int mid = d / 2, tape = d > 30 ? 4 : d > 14 ? 2 : 1, thick = flap > 8 ? 2 : 1;
            b.Quad(ox - d, y + d / 2.0, w, w / 2.0, 0, h, delegate(int u, int v, int px, int py)
            {
                if (u == w - 1) return Box1; if (v == h - 1) return Box3;
                return v < drop + flap / 2.0 + 2 * thick - u / 26.0 && u < w - flap + 2 ? Box3 : Art.Steps(px, py, thick == 1 ? 0 : (v - h * 0.35) / (h * 0.9), Box2, 0xCC9858);
            });
            b.Quad(ox + w - d, y + (w + d) / 2.0, d, -d / 2.0, 0, h, delegate(int u, int v, int px, int py)
            {
                bool shade = v < drop + flap / 2.0 + 2 * thick && u > flap - 3;
                if (u >= mid - tape && u < mid + tape) return u == mid - tape ? (shade ? Tape3 : Tape1) : u == mid + tape - 1 ? Box4 : shade ? Tape3 : u == mid ? Tape1 : Tape2;
                if (v == h - 1) return Box5;
                return shade ? Box4 : Art.Steps(px, py, thick == 1 ? 0 : (v - h * 0.35) / (h * 0.9), Box3, 0xA87040);
            });
            // two flaps in front, with the thickness of the cardboard
            Pen flaps = delegate(Art t)
            {
                t.Quad(ox - d, y + d / 2.0, w, w / 2.0, -flap, drop, delegate(int u, int v, int px, int py) { return v == 0 ? 0xFFE8B8 : Box1; });
                t.Quad(ox - d - flap, y + d / 2.0 + drop, w, w / 2.0, 0, thick, delegate(int u, int v, int px, int py) { return v == thick - 1 ? Box5 : (px & 1) == 0 ? Box3 : Box2; });
                t.Quad(ox + w - d, y + (w + d) / 2.0, d, -d / 2.0, flap, drop, delegate(int u, int v, int px, int py)
                {
                    if (u >= mid - tape && u < mid + tape) return u == mid - tape ? White : u == mid + tape - 1 ? Tape3 : Tape1;
                    return v == 0 ? Box1 : Box2;
                });
                t.Quad(ox + w - d + flap, y + (w + d) / 2.0 + drop, d, -d / 2.0, 0, thick, delegate(int u, int v, int px, int py) { return u >= mid - tape && u < mid + tape ? Tape3 : v == thick - 1 ? BoxLine : (px & 1) == 0 ? Box4 : Box3; });
            };
            flaps(b); b.Edge(BoxLine); a.Paste(b, 0, 0, 0);
        }
        private delegate void Pen(Art a);

        /// A rubber plant: round leaves on both sides of a stem.
        private static void Plant(Art a, int x, int y)
        {
            Leaf(a, x, y - 20, x + 8, y - 30, x + 17, y - 27, 9, 0.1, true); Leaf(a, x, y - 14, x - 9, y - 26, x - 21, y - 24, 9, 0.1, true);
            a.Fill(x - 1, y - 34, 3, 34, 0x603818); a.Fill(x - 1, y - 34, 1, 34, 0x301808); a.Fill(x, y - 34, 1, 34, 0xA87038);
            Leaf(a, x, y - 6, x - 8, y - 17, x - 22, y - 11, 9, 0.12, false); Leaf(a, x, y - 4, x + 9, y - 16, x + 23, y - 10, 9, 0.12, false);
            Leaf(a, x, y - 20, x - 10, y - 32, x - 21, y - 34, 10, 0.12, false); Leaf(a, x, y - 16, x + 10, y - 26, x + 21, y - 22, 10, 0.12, false);
            Leaf(a, x, y - 28, x - 4, y - 40, x - 10, y - 50, 10, 0.12, false); Leaf(a, x, y - 26, x + 8, y - 36, x + 15, y - 44, 10, 0.12, false);
            Pot(a, x - 13, y - 4, 24, 26);
        }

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
            b.Edge(LeafLine); a.Paste(b, 0, 0, 0);
        }

        /// Two people and a child in a gold frame.
        private static void Photo(Art a, int x, int y)
        {
            Art b = new Art(30, 34);
            for (int v = 0; v < 34; v++) for (int u = 0; u < 30; u++)
                {
                    int e = Math.Min(Math.Min(u, 29 - u), Math.Min(v, 33 - v)); bool lit = u < v ? u < 33 - v : v < 29 - u;
                    b.Set(u, v, e == 0 ? 0x402000 : e == 1 ? (lit ? 0xFFF0A0 : 0x906010) : e == 2 ? 0xD8A828 : e == 3 ? (lit ? 0x906010 : 0xFFE880) : v < 20 ? (v < 9 ? 0x78B8F0 : 0xB0D8F8) : 0x70B060);
                }
            b.Sprite(4, 5, new[] {
                "..............hhhhh...", ".............hhhhhhh..", "....bbbbb....hhhhhhh..", "...bbbbbbb...hssssSh..", "..bbbsssbbb..sksskSs..", "..bbsssssbb..sssssSs..", "..bbskskSbb...sSSSs...", "..bbssssSbb...sRRSs...", "..bbsRRsSbb....sSS....",
                "..bbbsssbbb...nwSwn...", "..bb.sSs.bb.nnnwwwnnn.", "....RRsRR..nnnnnwnnnnn", "..RRRRRRRRRnnnnnwnnnnn", ".RRRRRyyyyynnnnnwnnnnn", ".RRRRyyyyyyynnnnwnnnnn", ".RRRRyssssSynnnnnnnnnn", ".RRRRskssksSnnnnnnnnnn", ".RRRRsssssSSnnnnnnnnnn",
                ".RRRRRsRRSSnnnnnnnnnnn", ".RRRRRRsSSnnnnnnnnnnnn", ".RRRRRgggggnnnnnnnnnnn", ".RRRRgggggggnnnnnnnnnn", ".RRRgggggggggnnnnnnnnn", ".RRRgggggggggnnnnnnnnn" },
                "hbsSkRnwyg", new[] { 0x503010, 0x281008, 0xF8C8A0, 0xD89868, 0x201008, 0xC83038, 0x283870, White, 0xF0D058, 0x30A0A0 });
            a.Paste(b, x, y, 1);
        }

        private static void Badge(Art a, int x, int y)
        {
            Art b = new Art(15, 22);
            b.Sprite(0, 0, new[] { "......kkk......", ".....kgxgk.....", ".....kgxgk.....", "kkkkkkgxgkkkkkk", "kCBBBBkkkBBBBBk", "kCBBBBBBBBBBBBk", "kCBBBBBBBBBBBDk", "kwwwwwwwwwwwwgk", "kwwttthhhtttwgk", "kwwtthhhhhttwgk", "kwwtthssshttwgk", "kwwttsssssttwgk", "kwwtttssstttwgk", "kwwttnnsnnttwgk", "kwwtnnnnnnntwgk",
                "kwwwwwwwwwwwwgk", "kwwddddddddwwgk", "kwwwwwwwwwwwwgk", "kwwwddddddwwwgk", "kwwwwwwwwwwwwgk", "kgggggggggggggk", "kkkkkkkkkkkkkkk" },
                "kwgxBCDthsnd", new[] { 0x182028, White, 0xB8C0C8, 0xF0F4F8, 0x2048C8, 0x5080F8, 0x102888, 0x90D0D8, 0x503010, 0xF8C8A0, 0x283870, 0x788090 });
            a.Paste(b, x, y, 1);
        }

        // ---------- the icon ----------
        private static void Small(Art a)
        {
            a.Sprite(0, 0, new[] {
                "......kk........",
                ".kkk.kGgk.kkk...",
                "kGGgkkGgkkGGgk..",
                "kGGGgkGgkGGggk..",
                ".kkGGgGgGggkk...",
                ".kkkkGGggkkkkkk.",
                "kLDDDDGgDDDDDDMk",
                "kLLLDDDDDDDDMMMk",
                "kkkLLLDDDDMMMkkk",
                "kBBBkLLLMMMddddk",
                "kwswkbbLMddtdddk",
                "kwnwkbbbdddtdddk",
                "kwwwkbbbdddtdddk",
                ".kkkkbbbdddtkkk.",
                "....kkbbddkk....",
                "......kkkk......" },
                "kGgDLMbdtwBsn", new[] { 0x181008, Leaf1, Leaf2, Box5, 0xFFE8B8, Box1, Box2, Box4, Tape1, White, 0x3060E8, 0xE09060, 0x283870 });
        }
        private static void Medium(Art a)
        {
            const int ox = 15, oy = 18, w = 14, d = 12, h = 10;
            BoxBack(a, ox, oy, w, d, h, 3);
            SmallPhoto(a, 18, 4, 9, 11);
            Leaf(a, 10, 12, 6, 7, 1, 9, 5, 0.1, false); Leaf(a, 10, 12, 14, 7, 18, 8, 5, 0.1, false);
            Leaf(a, 10, 12, 8, 6, 4, 2, 5.4, 0.1, false); Leaf(a, 10, 12, 11, 5, 14, 1, 5.4, 0.1, false);
            Pot(a, 5, 11, 10, 9);
            BoxFront(a, ox, oy, w, d, h, 2);
            a.Sprite(4, 18, new[] { "..BB...", "kkBBkkk", "kBBBBBk", "kwhhwwk", "kwssddk", "kwnnwwk", "kwwwddk", "kkkkkkk" }, "kwBdhsn", new[] { 0x182028, White, 0x2048C8, 0x788090, 0x503010, 0xF0B088, 0x283870 });
        }
        private static void Large(Art a)
        {
            const int ox = 23, oy = 27, w = 20, d = 18, h = 16;
            BoxBack(a, ox, oy, w, d, h, 5);
            SmallPhoto(a, 27, 5, 14, 17);
            Leaf(a, 16, 18, 10, 9, 2, 12, 7, 0.1, false); Leaf(a, 16, 18, 22, 10, 29, 12, 7, 0.1, false);
            Leaf(a, 16, 18, 12, 9, 6, 3, 7.5, 0.1, false); Leaf(a, 16, 18, 20, 9, 25, 4, 7.5, 0.1, false); Leaf(a, 16, 18, 15, 10, 16, 1, 7.5, 0.1, false);
            Pot(a, 9, 16, 15, 14);
            BoxFront(a, ox, oy, w, d, h, 4);
            a.Sprite(7, 25, new[] { "...B.B...", "...BBB...", "kkkkBkkkk", "kBBBBBBBk", "kwwhhhwgk", "kwhssshgk", "kwwssswgk", "kwnnnnngk", "kwwwwwwgk", "kwdddddgk", "kwwwwwwgk", "kkkkkkkkk" }, "kwgBdhsn", new[] { 0x182028, White, 0xB8C0C8, 0x2048C8, 0x788090, 0x503010, 0xF0B088, 0x283870 });
        }
        private static void SmallPhoto(Art a, int x, int y, int w, int h)
        {
            Art b = new Art(w, h); int gold = w > 10 ? 2 : 1;
            for (int v = 0; v < h; v++) for (int u = 0; u < w; u++)
                {
                    int e = Math.Min(Math.Min(u, w - 1 - u), Math.Min(v, h - 1 - v));
                    b.Set(u, v, e == 0 ? 0x402000 : e == 1 ? (u == 1 || v == 1 ? 0xFFE880 : 0xC89020) : e <= gold ? 0xC89020 : 0x90C8F0);
                }
            if (gold == 2) b.Sprite(3, 4, new[] { "..hhhh..", "..hsss..", "..ssss..", "...ss...", ".nnwwnn.", "nnnnnnnn", "nnnnnnnn", "nnnnnnnn", "nnnnnnnn", "nnnnnnnn" }, "hsnw", new[] { 0x503010, 0xF0B088, 0x283870, White });
            else b.Sprite(2, 3, new[] { ".hh..", ".ss..", "nnnn.", "nnnnn", "nnnnn", "nnnnn" }, "hsn", new[] { 0x503010, 0xF0B088, 0x283870 });
            a.Paste(b, x, y, 1);
        }

        // ---------- the background: the town at night, blue on blue ----------
        public override void Backdrop(Graphics g, Rectangle r, float scale, string title)
        {
            Bands(g, r, Color.FromArgb(0, 0, 255), Color.FromArgb(0, 0, 80), 20);
            int u = Math.Max(1, (int)Math.Round(scale));
            Houses(g, r, u, 1995, 0.12, 0.23, Color.FromArgb(0, 0, 80), Color.FromArgb(0, 0, 100), Color.FromArgb(16, 32, 144), Color.FromArgb(0, 0, 112));
            Houses(g, r, u, 365, 0.05, 0.15, Color.FromArgb(0, 0, 48), Color.FromArgb(0, 0, 72), Color.FromArgb(48, 80, 184), Color.FromArgb(0, 0, 104));
            Headline(g, r, scale, title);
        }
        private static void Houses(Graphics g, Rectangle r, int u, int seed, double low, double high, Color wall, Color dark, Color lit, Color edge)
        {
            Random random = new Random(seed); List<Rectangle> walls = new List<Rectangle>(), off = new List<Rectangle>(), on = new List<Rectangle>(), edges = new List<Rectangle>();
            for (int x = r.Left - random.Next(30) * u; x < r.Right; )
            {
                int cols = random.Next(5, 13), rows = Math.Max(2, (int)(r.Height * (low + (high - low) * random.NextDouble()) / (9 * u))), w = (cols * 7 + 5) * u, h = (rows * 9 + 5) * u, y = r.Bottom - h;
                walls.Add(new Rectangle(x, y, w, h)); edges.Add(new Rectangle(x, y, w, u)); edges.Add(new Rectangle(x, y, u, h));
                int roof = random.Next(4);
                if (roof == 0) walls.Add(new Rectangle(x + w / 4, y - 6 * u, w / 2, 6 * u)); else if (roof == 1) { walls.Add(new Rectangle(x + w / 2, y - 18 * u, u, 18 * u)); walls.Add(new Rectangle(x + w / 2 - 3 * u, y - 4 * u, 7 * u, 4 * u)); }
                for (int j = 0; j < rows; j++) for (int i = 0; i < cols; i++) (random.Next(100) < 22 ? on : off).Add(new Rectangle(x + (4 + i * 7) * u, y + (4 + j * 9) * u, 4 * u, 5 * u));
                x += w + (random.Next(3) == 0 ? random.Next(4, 20) * u : 0);
            }
            using (Brush b = new SolidBrush(wall)) g.FillRectangles(b, walls.ToArray());
            using (Brush b = new SolidBrush(edge)) g.FillRectangles(b, edges.ToArray());
            using (Brush b = new SolidBrush(dark)) g.FillRectangles(b, off.ToArray());
            using (Brush b = new SolidBrush(lit)) g.FillRectangles(b, on.ToArray());
        }

        public override void Bar(Graphics g, Rectangle r)
        {
            using (Brush b = new SolidBrush(Ui.Navy)) g.FillRectangle(b, r);
            int u = Math.Max(1, (int)Ui.Scale), from = r.Left + r.Width * 6 / 10;
            using (Brush b = new SolidBrush(Color.FromArgb(0, 64, 160)))
            {
                int x = 0; for (; x < 48 && from + x * u < r.Right; x++) for (int y = 0; y * u < r.Height; y++) if (Art.Mix(x, y, x / 48.0, 0, 1) == 1) g.FillRectangle(b, from + x * u, r.Top + y * u, u, Math.Min(u, r.Height - y * u));
                if (from + x * u < r.Right) g.FillRectangle(b, from + x * u, r.Top, r.Right - from - x * u, r.Height);
            }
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
}

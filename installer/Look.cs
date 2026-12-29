// The Windows 95 look: colors, letters and controls. Everything is drawn here, so it looks the same on every Windows.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace M365OffboarderSetup
{
    /// One look: the icon, the picture on the left and the background. Everything else is the same in all of them.
    internal abstract class Design
    {
        public const int PanelWidth = 120, PanelHeight = 258;
        public static Design Current;

        public abstract string Name { get; }
        /// Draws the icon. size is 16, 32 or 48; the ground is transparent. One unit is one pixel.
        public abstract void Icon(Graphics g, int size);
        /// Draws the picture on the left, 120 x 258. One unit is one pixel.
        public abstract void Panel(Graphics g);
        /// Draws the background behind the windows. scale = 1 at 100 percent.
        public virtual void Backdrop(Graphics g, Rectangle r, float scale, string title)
        {
            Bands(g, r, Color.FromArgb(0, 0, 255), Color.Black, 64);
            Headline(g, r, scale, title);
        }
        /// The bar at the top of a window, without its text and button.
        public virtual void Bar(Graphics g, Rectangle r) { using (Brush b = new SolidBrush(Ui.Navy)) g.FillRectangle(b, r); }

        /// From one color to the other in steps that can be seen, as on a screen with few colors.
        protected static void Bands(Graphics g, Rectangle r, Color top, Color bottom, int count)
        {
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)(count - 1);
                Color c = Color.FromArgb((int)(top.R + (bottom.R - top.R) * t), (int)(top.G + (bottom.G - top.G) * t), (int)(top.B + (bottom.B - top.B) * t));
                int y = r.Top + r.Height * i / count, next = r.Top + r.Height * (i + 1) / count;
                using (Brush b = new SolidBrush(c)) g.FillRectangle(b, r.Left, y, r.Width, next - y);
            }
        }
        protected static void Headline(Graphics g, Rectangle r, float scale, string title)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (Font f = new Font("Times New Roman", 38 * scale, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
            {
                g.DrawString(title, f, Brushes.Black, r.Left + 17 * scale, r.Top + 15 * scale);
                g.DrawString(title, f, Brushes.White, r.Left + 14 * scale, r.Top + 12 * scale);
            }
        }

        public Bitmap IconPicture(int size)
        {
            Bitmap b = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(b)) { Plain(g); Icon(g, size); }
            return b;
        }
        public Bitmap PanelPicture()
        {
            Bitmap b = new Bitmap(PanelWidth, PanelHeight);
            using (Graphics g = Graphics.FromImage(b)) { Plain(g); g.Clear(Ui.Teal); Panel(g); }
            return b;
        }
        /// Whole pixels, no soft edges.
        private static void Plain(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.None; g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
        }
    }

    internal static class Ui
    {
        public static float Scale = 1f;
        /// Another size, with new letters. Only the tests change it while the program runs.
        public static void Reset(float scale) { Scale = scale; _plain = _bold = IntPtr.Zero; }
        public static readonly Color Face = Color.FromArgb(192, 192, 192), Light = Color.FromArgb(223, 223, 223), Shade = Color.FromArgb(128, 128, 128);
        public static readonly Color Navy = Color.FromArgb(0, 0, 128), Teal = Color.FromArgb(0, 128, 128);
        public const uint Wrap = 0x2810, One = 0x824, OneMid = 0x825, Mid = 0x25;       // DrawText: words wrap, also inside a long path | one line, middle of the height | the same, centered | the same with an underlined key

        private static IntPtr _plain, _bold;
        public static IntPtr Letters { get { if (_plain == IntPtr.Zero) _plain = Make(400); return _plain; } }
        public static IntPtr Heavy { get { if (_bold == IntPtr.Zero) _bold = Make(700); return _bold; } }
        private static IntPtr Make(int weight) { return CreateFontW(-Px(11), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 3, 0, "Microsoft Sans Serif"); }      // 3 = without soft edges

        public static int Px(int n) { return (int)Math.Round(n * Scale, MidpointRounding.AwayFromZero); }
        public static Rectangle Box(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }

        public static void Text(Graphics g, string text, Rectangle r, Color color, IntPtr font, uint how)
        {
            IntPtr dc = g.GetHdc();
            try
            {
                IntPtr old = SelectObject(dc, font);
                SetTextColor(dc, ColorTranslator.ToWin32(color)); SetBkMode(dc, 1);
                RECT a = new RECT { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom };
                DrawTextW(dc, text, -1, ref a, how);
                SelectObject(dc, old);
            }
            finally { g.ReleaseHdc(dc); }
        }
        public static Size Measure(string text, int width, IntPtr font, uint how)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                IntPtr dc = g.GetHdc();
                try
                {
                    IntPtr old = SelectObject(dc, font);
                    RECT a = new RECT { R = width };
                    DrawTextW(dc, text, -1, ref a, how | 0x400);
                    SelectObject(dc, old);
                    return new Size(a.R, a.B);
                }
                finally { g.ReleaseHdc(dc); }
            }
        }

        /// Two lines around a box: outer and inner, each with its color at the top left and at the bottom right.
        private static void Edge(Graphics g, Rectangle r, Color a1, Color b1, Color a2, Color b2)
        {
            int t = Math.Max(1, (int)Scale);
            Ring(g, r, a1, b1, t); r.Inflate(-t, -t); Ring(g, r, a2, b2, t);
        }
        private static void Ring(Graphics g, Rectangle r, Color a, Color b, int t)
        {
            using (Brush p = new SolidBrush(a)) { g.FillRectangle(p, r.Left, r.Top, r.Width - t, t); g.FillRectangle(p, r.Left, r.Top, t, r.Height - t); }
            using (Brush p = new SolidBrush(b)) { g.FillRectangle(p, r.Left, r.Bottom - t, r.Width, t); g.FillRectangle(p, r.Right - t, r.Top, t, r.Height); }
        }
        public static void Window(Graphics g, Rectangle r) { Edge(g, r, Light, Color.Black, Color.White, Shade); }
        public static void Raised(Graphics g, Rectangle r) { Edge(g, r, Color.White, Color.Black, Light, Shade); }
        public static void Pressed(Graphics g, Rectangle r) { Edge(g, r, Color.Black, Color.Black, Shade, Face); }
        public static void Sunken(Graphics g, Rectangle r) { Edge(g, r, Shade, Color.White, Color.Black, Light); }
        public static void Line(Graphics g, int x, int y, int width)
        {
            int t = Math.Max(1, (int)Scale);
            using (Brush b = new SolidBrush(Shade)) g.FillRectangle(b, x, y, width, t);
            g.FillRectangle(Brushes.White, x, y + t, width, t);
        }
        public static void Dots(Graphics g, Rectangle r) { using (Pen p = new Pen(Color.Black) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, r.Left, r.Top, r.Width - 1, r.Height - 1); }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int h, int w, int e, int o, int weight, uint i, uint u, uint s, uint set, uint op, uint cp, uint quality, uint pf, string face);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern int SetTextColor(IntPtr dc, int c);
        [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr dc, string s, int n, ref RECT r, uint f);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
    }

    internal class Btn : Button
    {
        private bool _down;
        public Btn(string text, int x, int y, int w = 75)
        {
            Text = text; Bounds = Ui.Box(x, y, w, 23); BackColor = Ui.Face;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnMouseDown(MouseEventArgs e) { _down = e.Button == MouseButtons.Left; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) { bool on = e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location); if (on != _down) { _down = on; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; base.OnMouseUp(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { _down = true; Invalidate(); } base.OnKeyDown(e); }
        protected override void OnKeyUp(KeyEventArgs e) { _down = false; base.OnKeyUp(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { _down = false; base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Rectangle r = ClientRectangle; g.Clear(Ui.Face);
            if (IsDefault && Enabled) { int t = Math.Max(1, (int)Ui.Scale); g.FillRectangle(Brushes.Black, r); r.Inflate(-t, -t); using (Brush b = new SolidBrush(Ui.Face)) g.FillRectangle(b, r); }
            if (_down) Ui.Pressed(g, r); else Ui.Raised(g, r);
            Rectangle t1 = ClientRectangle; if (_down) t1.Offset(1, 1);
            if (!Enabled) { Rectangle t2 = t1; t2.Offset(1, 1); Ui.Text(g, Text, t2, Color.White, Ui.Letters, Ui.Mid); }
            Ui.Text(g, Text, t1, Enabled ? Color.Black : Ui.Shade, Ui.Letters, Ui.Mid);
            if (Focused) { Rectangle f = ClientRectangle; f.Inflate(-Ui.Px(4), -Ui.Px(4)); Ui.Dots(g, f); }
        }
    }

    internal class Words : Label
    {
        public Words(string text, int x, int y, int w, int h) { Text = text; UseMnemonic = false; AutoSize = false; Bounds = Ui.Box(x, y, w, h); BackColor = Ui.Face; }
        /// One line that shows where a long path is cut.
        public bool Path;
        protected override void OnPaint(PaintEventArgs e) { Ui.Text(e.Graphics, Text, ClientRectangle, Color.Black, Ui.Letters, Path ? 0x4000u | 0x820u : Ui.Wrap); }
    }

    internal class Tick : CheckBox
    {
        public Tick(string text, int x, int y, int w, bool on) { Text = text; Checked = on; AutoSize = false; Bounds = Ui.Box(x, y, w, 17); BackColor = Ui.Face; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.Clear(Ui.Face); int n = Ui.Px(13); Rectangle box = new Rectangle(0, (Height - n) / 2, n, n);
            g.FillRectangle(Brushes.White, box); Ui.Sunken(g, box);
            if (Checked) for (int i = 0; i < 7; i++) { int y = i < 3 ? 5 + i : 9 - i; g.FillRectangle(Brushes.Black, box.Left + Ui.Px(3 + i), box.Top + Ui.Px(y), Math.Max(1, Ui.Px(4 + i) - Ui.Px(3 + i)), Ui.Px(3)); }
            Rectangle t = new Rectangle(n + Ui.Px(5), 0, Width - n - Ui.Px(5), Height); Ui.Text(g, Text, t, Color.Black, Ui.Letters, 0x24);
            if (Focused) { Size s = Ui.Measure(Text, 9999, Ui.Letters, 0x24); Ui.Dots(g, new Rectangle(t.Left - Ui.Px(2), (Height - s.Height) / 2 - 1, s.Width + Ui.Px(4), s.Height + 2)); }
        }
    }

    /// Text in a sunken white box: one line to type in, or a long text with a scroll bar.
    internal class Field : Panel
    {
        public readonly TextBox Text1;
        private readonly Slider _slider;
        public Field(string name, string text, int x, int y, int w, int h, bool many)
        {
            Bounds = Ui.Box(x, y, w, h); BackColor = Color.White;
            int bar = many ? Ui.Px(16) : 0, e = Ui.Px(2);
            Text1 = new Letter { AccessibleName = name, Multiline = many, ReadOnly = many, BackColor = Color.White, ForeColor = Color.Black, BorderStyle = BorderStyle.None, WordWrap = true, Text = text };
            Text1.Bounds = many ? new Rectangle(e + Ui.Px(3), e + Ui.Px(2), Width - 2 * e - bar - Ui.Px(5), Height - 2 * e - Ui.Px(3)) : new Rectangle(e + Ui.Px(2), (Height - Ui.Px(13)) / 2, Width - 2 * e - Ui.Px(4), Ui.Px(14));
            Controls.Add(Text1);
            if (many) { _slider = new Slider(Text1) { Bounds = new Rectangle(Width - e - bar, e, bar, Height - 2 * e) }; Controls.Add(_slider); }
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Ui.Sunken(e.Graphics, ClientRectangle); }

        private class Letter : TextBox
        {
            protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.SendMessageW(Handle, 0x30, Ui.Letters, (IntPtr)1); }
            protected override void OnMouseWheel(MouseEventArgs e) { if (Multiline) Ui.SendMessageW(Handle, 0xB6, IntPtr.Zero, (IntPtr)(-e.Delta / 40)); base.OnMouseWheel(e); }
        }
    }

    /// The scroll bar of a long text.
    internal class Slider : Control
    {
        private readonly TextBox _box;
        private readonly Timer _look = new Timer { Interval = 60 }, _hold = new Timer { Interval = 60 };
        private int _first, _all = 1, _drag = -1, _part;
        public Slider(TextBox box)
        {
            _box = box; TabStop = false; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); SetStyle(ControlStyles.Selectable, false);
            _look.Tick += delegate { Look(); }; _look.Start(); _hold.Tick += delegate { Go(_part); };
        }
        protected override void Dispose(bool on) { if (on) { _look.Dispose(); _hold.Dispose(); } base.Dispose(on); }
        private int Line { get { return Math.Max(1, Ui.Measure("X", 99, Ui.Letters, 0x20).Height); } }
        private int Shown { get { return Math.Max(1, _box.ClientSize.Height / Line); } }
        public void Look()
        {
            if (!_box.IsHandleCreated) return;
            int first = (int)Ui.SendMessageW(_box.Handle, 0xCE, IntPtr.Zero, IntPtr.Zero), all = (int)Ui.SendMessageW(_box.Handle, 0xBA, IntPtr.Zero, IntPtr.Zero);
            if (first != _first || all != _all) { _first = first; _all = all; Invalidate(); }
        }
        private void Go(int lines) { if (lines != 0) { Ui.SendMessageW(_box.Handle, 0xB6, IntPtr.Zero, (IntPtr)lines); Look(); } }
        private int End { get { return Math.Max(0, _all - Shown); } }
        private Rectangle Thumb
        {
            get
            {
                int w = Width, room = Height - 2 * w, size = Math.Max(Ui.Px(8), room * Shown / Math.Max(Shown, _all));
                return new Rectangle(0, w + (End == 0 ? 0 : (room - size) * Math.Min(_first, End) / End), w, size);
            }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Rectangle t = Thumb;
            if (e.Y >= t.Top && e.Y < t.Bottom) { _drag = e.Y - t.Top; return; }
            _part = e.Y < Width ? -1 : e.Y >= Height - Width ? 1 : e.Y < t.Top ? -Shown + 1 : Shown - 1;
            Go(_part); if (Math.Abs(_part) == 1) _hold.Start(); Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag < 0) return;
            int room = Height - 2 * Width - Thumb.Height;
            if (room > 0) Go(Math.Max(0, Math.Min(End, (int)Math.Round((e.Y - _drag - Width) * (double)End / room))) - _first);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _drag = -1; _part = 0; _hold.Stop(); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = Width;
            using (Brush b = new HatchBrush(HatchStyle.Percent50, Color.White, Ui.Face)) g.FillRectangle(b, ClientRectangle);
            Arrow(g, new Rectangle(0, 0, w, w), true, _part == -1); Arrow(g, new Rectangle(0, Height - w, w, w), false, _part == 1);
            if (End == 0) return;
            Rectangle t = Thumb; using (Brush b = new SolidBrush(Ui.Face)) g.FillRectangle(b, t); Ui.Window(g, t);
        }
        private static void Arrow(Graphics g, Rectangle r, bool up, bool down)
        {
            using (Brush b = new SolidBrush(Ui.Face)) g.FillRectangle(b, r);
            if (down) Ui.Pressed(g, r); else Ui.Window(g, r);
            int u = Math.Max(1, (int)Ui.Scale), x = r.Left + r.Width / 2 - (down ? 0 : u), y = r.Top + r.Height / 2 - 2 * u + (down ? u : 0);
            for (int i = 0; i < 4; i++) { int n = up ? i : 3 - i; g.FillRectangle(Brushes.Black, x - n * u, y + i * u, (2 * n + 1) * u, u); }
        }
    }

    /// The blue bar with the percentage in the middle.
    internal class Gauge : Control
    {
        private int _value;
        public Gauge(int x, int y, int w, int h) { Bounds = Ui.Box(x, y, w, h); TabStop = false; AccessibleName = "0 percent"; AccessibleRole = AccessibleRole.ProgressBar; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        public int Value { get { return _value; } set { _value = Math.Max(0, Math.Min(100, value)); AccessibleName = _value + " percent"; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            int cut = Width * _value / 100;
            foreach (bool full in new[] { true, false })
                using (Bitmap b = new Bitmap(Width, Height))
                {
                    using (Graphics g = Graphics.FromImage(b)) { g.Clear(full ? Color.FromArgb(0, 0, 255) : Color.White); Ui.Text(g, _value + " %", new Rectangle(0, 0, Width, Height), full ? Color.White : Color.FromArgb(0, 0, 255), Ui.Letters, Ui.OneMid); }
                    Rectangle part = full ? new Rectangle(0, 0, cut, Height) : new Rectangle(cut, 0, Width - cut, Height);
                    if (part.Width > 0) e.Graphics.DrawImage(b, part, part, GraphicsUnit.Pixel);
                }
            Ui.Sunken(e.Graphics, ClientRectangle);
        }
    }

    /// A line around a group, with its name.
    internal class Frame : Panel
    {
        public Frame(string text, int x, int y, int w, int h) { Text = text; Bounds = Ui.Box(x, y, w, h); BackColor = Ui.Face; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; int t = Math.Max(1, (int)Ui.Scale), top = Ui.Px(6);
            using (Pen a = new Pen(Color.White, t)) g.DrawRectangle(a, t, top + t, Width - 2 * t, Height - top - 2 * t);
            using (Pen a = new Pen(Ui.Shade, t)) g.DrawRectangle(a, 0, top, Width - 2 * t, Height - top - 2 * t);
            Size s = Ui.Measure(Text, 999, Ui.Letters, 0x20);
            using (Brush b = new SolidBrush(Ui.Face)) g.FillRectangle(b, Ui.Px(8), 0, s.Width + Ui.Px(5), s.Height);
            Ui.Text(g, Text, new Rectangle(Ui.Px(10), 0, s.Width + 2, s.Height), Color.Black, Ui.Letters, 0x820);
        }
    }

    internal class Picture : Control
    {
        private readonly Bitmap _b;
        private readonly bool _edge;
        public Picture(Bitmap b, int x, int y, bool edge) { _b = b; _edge = edge; Bounds = Ui.Box(x, y, b.Width, b.Height); TabStop = false; BackColor = Ui.Face; AccessibleRole = AccessibleRole.Graphic; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); SetStyle(ControlStyles.Selectable, false); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.Clear(Ui.Face); g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_b, new Rectangle(0, 0, Width, Height), new Rectangle(0, 0, _b.Width, _b.Height), GraphicsUnit.Pixel);
            if (!_edge) return;
            int t = Math.Max(1, (int)Ui.Scale);
            using (Brush d = new SolidBrush(Ui.Shade)) { g.FillRectangle(d, 0, 0, Width, t); g.FillRectangle(d, 0, 0, t, Height); }
            g.FillRectangle(Brushes.White, 0, Height - t, Width, t); g.FillRectangle(Brushes.White, Width - t, 0, t, Height);
        }
    }

    /// A gray window with a blue bar and an X. Every window of the setup is one.
    internal class Old : Form
    {
        protected const int BarHeight = 18;
        private readonly Cross _x;
        private bool _active = true;
        public Old(string title, int w, int h)
        {
            AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; KeyPreview = true;
            BackColor = Ui.Face; ClientSize = new Size(Ui.Px(w), Ui.Px(h)); Text = title; DoubleBuffered = true;
            _x = new Cross(); _x.Bounds = new Rectangle(Width - Ui.Px(4) - Ui.Px(16), Ui.Px(5), Ui.Px(16), Ui.Px(14)); _x.Click += delegate { Close(); }; Controls.Add(_x);
        }
        protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.Style |= 0x80000; return p; } }       // the system menu, for Alt+F4 and the taskbar
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnActivated(EventArgs e) { _active = true; Invalidate(); base.OnActivated(e); }
        protected override void OnDeactivate(EventArgs e) { _active = false; Invalidate(); base.OnDeactivate(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Ui.Window(g, ClientRectangle);
            Rectangle bar = new Rectangle(Ui.Px(3), Ui.Px(3), Width - 2 * Ui.Px(3), Ui.Px(BarHeight));
            if (_active) Design.Current.Bar(g, bar); else using (Brush b = new SolidBrush(Ui.Shade)) g.FillRectangle(b, bar);
            Ui.Text(g, Text, new Rectangle(bar.Left + Ui.Px(3), bar.Top, bar.Width - Ui.Px(24), bar.Height), _active ? Color.White : Ui.Face, Ui.Heavy, Ui.One);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || (int)m.Result != 1) return;                        // the blue bar moves the window
            Point p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
            if (p.Y < Ui.Px(3 + BarHeight)) m.Result = (IntPtr)2;
        }
        private class Cross : Control
        {
            private bool _down;
            public Cross() { TabStop = false; AccessibleName = "Close"; AccessibleRole = AccessibleRole.PushButton; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); SetStyle(ControlStyles.Selectable, false); }
            protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics; g.Clear(Ui.Face); if (_down) Ui.Pressed(g, ClientRectangle); else Ui.Raised(g, ClientRectangle);
                int u = Math.Max(1, (int)Ui.Scale), x = (Width - 8 * u) / 2 + (_down ? u : 0), y = (Height - 7 * u) / 2 + (_down ? u : 0);
                for (int i = 0; i < 7; i++) { g.FillRectangle(Brushes.Black, x + i * u, y + i * u, 2 * u, u); g.FillRectangle(Brushes.Black, x + (6 - i) * u, y + i * u, 2 * u, u); }
            }
        }
    }

    /// A question or a message.
    internal class Say : Old
    {
        private Say(string title, string text, string[] buttons, char sign) : base(title, 380, 10)
        {
            Size s = Ui.Measure(text, Ui.Px(300), Ui.Letters, Ui.Wrap); int h = Math.Max(34, (int)Math.Ceiling(s.Height / Ui.Scale));
            ClientSize = new Size(Ui.Px(380), Ui.Px(h + 84));
            Controls.Add(new Picture(Sign(sign), 14, 36, false)); Controls.Add(new Words(text, 62, 36, 304, h + 4));
            int w = 90, x = (380 - buttons.Length * w - (buttons.Length - 1) * 8) / 2;
            for (int i = 0; i < buttons.Length; i++)
            {
                Btn b = new Btn(buttons[i], x + i * (w + 8), h + 49, w) { DialogResult = i == 0 ? DialogResult.OK : DialogResult.Cancel }; Controls.Add(b);
                if (i == 0) { AcceptButton = b; ActiveControl = b; } if (i == buttons.Length - 1) CancelButton = b;
            }
            AccessibleDescription = text;
        }
        public static Func<string, string, bool> Answer;        // tests answer here instead of a window
        /// true = the first button.
        public static bool Ask(IWin32Window owner, string title, string text, char sign, params string[] buttons)
        {
            if (Answer != null) return Answer(title, text);
            using (Say s = new Say(title, text, buttons, sign))
            {
                if (owner == null) { s.StartPosition = FormStartPosition.CenterScreen; s.ShowInTaskbar = true; s.Shown += delegate { s.Activate(); }; }
                return s.ShowDialog(owner) == DialogResult.OK;
            }
        }
        public static Old Show(string title, string text, char sign, params string[] buttons) { return new Say(title, text, buttons, sign); }
        private static Bitmap Sign(char sign)
        {
            Bitmap b = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                if (sign == '!') { Point[] p = { new Point(15, 1), new Point(16, 1), new Point(31, 29), new Point(29, 31), new Point(2, 31), new Point(0, 29) }; g.FillPolygon(Brushes.Yellow, p); g.DrawPolygon(Pens.Black, p); g.FillRectangle(Brushes.Black, 14, 10, 4, 11); g.FillRectangle(Brushes.Black, 14, 24, 4, 4); }
                else if (sign == 'x') { g.FillEllipse(Brushes.Red, 0, 0, 31, 31); g.DrawEllipse(Pens.Maroon, 0, 0, 31, 31); for (int i = 0; i < 13; i++) { g.FillRectangle(Brushes.White, 8 + i, 9 + i, 4, 2); g.FillRectangle(Brushes.White, 20 - i, 9 + i, 4, 2); } }
                else { g.FillEllipse(Brushes.White, 0, 0, 29, 27); g.DrawEllipse(Pens.Black, 0, 0, 29, 27); using (Font f = new Font("Times New Roman", 24, FontStyle.Bold, GraphicsUnit.Pixel)) g.DrawString(sign == '?' ? "?" : "i", f, Brushes.Blue, sign == '?' ? 7 : 10, 0); }
            }
            return b;
        }
    }
}

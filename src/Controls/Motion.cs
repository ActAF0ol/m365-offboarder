using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using M365Offboarder.Core;

namespace M365Offboarder.Controls
{
    /// Small, consistent motion. Everything becomes instant when Windows animations are turned off.
    public static class Motion
    {
        public static bool Enabled { get { return SystemParameters.ClientAreaAnimation; } }

        private static DoubleAnimation Anim(double from, double to, int ms, int delay)
        {
            DoubleAnimation a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms));
            a.BeginTime = TimeSpan.FromMilliseconds(delay);
            CubicEase e = new CubicEase(); e.EasingMode = EasingMode.EaseOut;
            a.EasingFunction = e;
            return a;
        }

        /// Fade in while sliding from (dx, dy) to rest. Use a 20-40 ms delay step to stagger lists.
        public static void Enter(FrameworkElement el, double dx = 0, double dy = 14, int ms = 220, int delay = 0)
        {
            if (el == null) return;
            if (!Enabled) { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = 1; el.RenderTransform = Transform.Identity; return; }
            TranslateTransform t = new TranslateTransform(dx, dy);
            el.RenderTransform = t;
            el.Opacity = 0;
            el.BeginAnimation(UIElement.OpacityProperty, Anim(0, 1, ms, delay));
            if (dx != 0) t.BeginAnimation(TranslateTransform.XProperty, Anim(dx, 0, ms, delay));
            if (dy != 0) t.BeginAnimation(TranslateTransform.YProperty, Anim(dy, 0, ms, delay));
        }

        public static void Exit(FrameworkElement el, Action done, double dx = 0, double dy = -8, int ms = 140)
        {
            if (el == null || !Enabled) { if (done != null) done(); return; }
            TranslateTransform t = new TranslateTransform();
            el.RenderTransform = t;
            DoubleAnimation fade = Anim(el.Opacity, 0, ms, 0);
            fade.Completed += delegate { if (done != null) done(); };
            if (dx != 0) t.BeginAnimation(TranslateTransform.XProperty, Anim(0, dx, ms, 0));
            if (dy != 0) t.BeginAnimation(TranslateTransform.YProperty, Anim(0, dy, ms, 0));
            el.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public static void To(UIElement el, DependencyProperty p, double to, int ms = 200)
        {
            if (!Enabled) { el.BeginAnimation(p, null); el.SetValue(p, to); return; }
            double from = (double)el.GetValue(p);
            el.BeginAnimation(p, Anim(double.IsNaN(from) ? 0 : from, to, ms, 0));
        }

        /// One soft pulse, for "this just finished".
        public static void Pop(FrameworkElement el)
        {
            if (el == null || !Enabled) return;
            ScaleTransform s = new ScaleTransform(1, 1);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            el.RenderTransform = s;
            s.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(0.6, 1, 240, 0));
            s.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(0.6, 1, 240, 0));
        }
    }

    /// What a button (Btn.Base) lays over itself under the mouse and while it is pressed.
    public static class Wash
    {
        public static readonly DependencyProperty OverProperty = DependencyProperty.RegisterAttached("Over", typeof(Brush), typeof(Wash));
        public static readonly DependencyProperty DownProperty = DependencyProperty.RegisterAttached("Down", typeof(Brush), typeof(Wash));
        public static Brush GetOver(DependencyObject o) { return (Brush)o.GetValue(OverProperty); }
        public static void SetOver(DependencyObject o, Brush value) { o.SetValue(OverProperty, value); }
        public static Brush GetDown(DependencyObject o) { return (Brush)o.GetValue(DownProperty); }
        public static void SetDown(DependencyObject o, Brush value) { o.SetValue(DownProperty, value); }
    }

    /// Loads light/dark colours and derives the accent family from the active client's colour, keeping text contrast readable.
    public static class ThemeManager
    {
        public static bool IsDark { get; private set; }
        public static event Action Changed;

        public static void Apply()
        {
            Application app = Application.Current;
            if (app == null || AppState.Current == null) return;
            string mode = AppState.Current.Settings.Theme ?? "system";
            IsDark = mode == "dark" || (mode != "light" && SystemIsDark());

            ResourceDictionary colours = new ResourceDictionary();
            colours.Source = new Uri("/M365Offboarder;component/Themes/" + (IsDark ? "Dark" : "Light") + ".xaml", UriKind.Relative);
            app.Resources.MergedDictionaries[0] = colours;

            SetAccent(app.Resources, Parse(AppState.Current.ActiveClient == null ? null : AppState.Current.ActiveClient.Accent));
            Action h = Changed; if (h != null) h();
        }

        /// The accent colours, for the app or for a part of it that has its own. A part calls this again after Changed.
        public static void SetAccent(ResourceDictionary to, Color accent)
        {
            Color surface = App("Surface"), ink = App("Ink");
            Color fill = Fill(accent), on = InkOn(accent), away = Away(on);
            Put(to, "Accent", fill);
            Put(to, "AccentHover", Mix(fill, away, 0.08));     // away from the ink, so that the label only gets clearer
            Put(to, "AccentPressed", Mix(fill, away, 0.14));
            Put(to, "AccentLine", Mix(surface, accent, 0.45));
            Put(to, "AccentInk", on);
            // The plate under pills and chosen rows. A very light or very dark colour gets less of it, so that the muted text on it stays readable.
            double part = IsDark ? 0.24 : 0.12;
            Color soft = Mix(surface, accent, part);
            while (part > 0.02 && Math.Min(Contrast(App("Ink3"), soft), Contrast(App("Ink2"), soft)) < Readable) { part -= 0.02; soft = Mix(surface, accent, part); }
            Put(to, "AccentSoft", soft);
            // Accent-coloured text and focus rings, pushed until they are readable on everything they stand on
            Color[] grounds = { surface, soft, App("Raised"), App("Bg"), App("Rail"), App("Sunken") };
            Color text = accent;
            for (int i = 0; i < 80 && grounds.Min(g => Contrast(text, g)) < 4.6; i++) text = Mix(text, ink, 0.04);
            Put(to, "AccentText", text);
        }

        private const double Readable = 4.5;                   // WCAG AA for text
        private static Color App(string key) { return ((SolidColorBrush)Application.Current.Resources[key]).Color; }
        private static Color Away(Color ink) { return ink == Colors.White ? Colors.Black : Colors.White; }
        /// White or near-black, whichever reads better on the given colour. White as long as Fill gets it there in small steps.
        private static Color InkOn(Color c) { return Contrast(c, Colors.White) >= 4.0 ? Colors.White : Color.FromRgb(0x10, 0x18, 0x20); }
        /// The colour as a background: the client's own, or a touch away from its ink if a label on it would be hard to read.
        private static Color Fill(Color c)
        {
            Color ink = InkOn(c), fill = c;
            for (int i = 0; i < 60 && Contrast(fill, ink) < Readable; i++) fill = Mix(fill, Away(ink), 0.02);
            return fill;
        }

        public static Color Parse(string hex)
        {
            try { if (!string.IsNullOrEmpty(hex)) return (Color)ColorConverter.ConvertFromString(hex); } catch (FormatException) { }
            return Color.FromRgb(0x0F, 0x7C, 0x8A);
        }

        /// A client's colour as a background, and the ink for it (avatars, colour samples).
        public static SolidColorBrush BrushFor(string hex) { SolidColorBrush b = new SolidColorBrush(Fill(Parse(hex))); b.Freeze(); return b; }
        public static SolidColorBrush InkFor(string hex) { SolidColorBrush b = new SolidColorBrush(InkOn(Parse(hex))); b.Freeze(); return b; }

        private static void Put(ResourceDictionary to, string key, Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c); b.Freeze();
            to[key] = b;
        }

        private static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        private static double Lum(Color c)
        {
            Func<byte, double> f = delegate(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
            return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
        }

        private static double Contrast(Color a, Color b)
        {
            double x = Lum(a), y = Lum(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        private static bool SystemIsDark()
        {
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch (Exception) { return false; }
        }
    }
}

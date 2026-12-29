using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace M365Offboarder.Controls
{
    /// Initials badge. Accent set (hex) = a client (rounded square in its colour). Accent empty = a person (neutral circle).
    public class Avatar : Border
    {
        public static readonly DependencyProperty InitialsProperty = DependencyProperty.Register("Initials", typeof(string), typeof(Avatar), new PropertyMetadata("", Changed));
        public static readonly DependencyProperty AccentProperty = DependencyProperty.Register("Accent", typeof(string), typeof(Avatar), new PropertyMetadata(null, Changed));
        public static readonly DependencyProperty SizeProperty = DependencyProperty.Register("Size", typeof(double), typeof(Avatar), new PropertyMetadata(36.0, Changed));
        public string Initials { get { return (string)GetValue(InitialsProperty); } set { SetValue(InitialsProperty, value); } }
        public string Accent { get { return (string)GetValue(AccentProperty); } set { SetValue(AccentProperty, value); } }
        public double Size { get { return (double)GetValue(SizeProperty); } set { SetValue(SizeProperty, value); } }
        private readonly TextBlock _t = new TextBlock { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        public Avatar() { Child = _t; _t.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont"); Update(); }
        private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((Avatar)d).Update(); }
        private void Update()
        {
            Width = Height = Size;
            _t.Text = Initials;
            _t.FontSize = Size * 0.38;
            if (string.IsNullOrEmpty(Accent))
            {
                CornerRadius = new CornerRadius(Size / 2);
                SetResourceReference(BackgroundProperty, "AccentSoft");
                _t.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            }
            else
            {
                CornerRadius = new CornerRadius(Size * 0.24);
                Background = ThemeManager.BrushFor(Accent);
                _t.Foreground = ThemeManager.InkFor(Accent);
            }
        }
    }

    /// One mapping from engine states to words, icons and colours, used on every screen.
    public static class StateUi
    {
        public static string Label(string s) { return s == "success" ? "Done" : s == "failed" ? "Failed" : s == "skipped" ? "Skipped" : s == "nothing" ? "Nothing to do" : s == "warning" ? "Partly done" : s == "running" ? "Working" : "Waiting"; }
        public static string Glyph(string s) { return s == "success" ? "\uE73E" : s == "failed" ? "\uE711" : s == "skipped" ? "\uE72A" : s == "nothing" ? "\uE738" : s == "warning" ? "\uE7BA" : s == "running" ? "\uE895" : "\uE915"; }
        public static string BrushKey(string s) { return s == "success" ? "Success" : s == "failed" ? "Danger" : s == "warning" ? "Warning" : s == "running" ? "AccentText" : "Ink3"; }
        public static string SoftBrushKey(string s) { return s == "success" ? "SuccessSoft" : s == "failed" ? "DangerSoft" : s == "warning" ? "WarningSoft" : s == "running" ? "AccentSoft" : "Sunken"; }
    }
}

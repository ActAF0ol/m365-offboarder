using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using M365Offboarder.Core;

namespace M365Offboarder.Controls
{
    /// Everything a dialog can show. ConfirmAsync and AlertAsync cover the normal cases.
    public class DialogSpec
    {
        public string Title { get; set; }
        public string Body { get; set; }
        public List<KeyValuePair<string, string>> Facts { get; set; }   // label, value: shown as a small table under the body
        public string Footer { get; set; }                              // a last paragraph under the facts
        public string ConfirmText { get; set; }
        public string CancelText { get; set; }                          // null = one button only
        public bool Danger { get; set; }                                // red confirm button, and Enter does the safe thing
        public bool Problem { get; set; }                               // shows the problem icon with a normal button
    }

    /// Some things for screen readers came with .NET Framework 4.8.1. Setting them by name keeps the app building and running on 4.8, where they do nothing.
    internal static class NewerAutomation
    {
        public static void Set(DependencyObject element, string property, object value)
        {
            System.Reflection.FieldInfo f = typeof(AutomationProperties).GetField(property + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            DependencyProperty p = f == null ? null : f.GetValue(null) as DependencyProperty;
            if (p == null) return;
            element.SetValue(p, p.PropertyType.IsEnum ? Enum.Parse(p.PropertyType, value.ToString()) : value);
        }
    }

    /// Announced to screen readers as a dialog with the title as its name.
    public class DialogFrame : ContentControl
    {
        public DialogFrame() { NewerAutomation.Set(this, "IsDialog", true); }
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        private class Peer : FrameworkElementAutomationPeer
        {
            public Peer(DialogFrame owner) : base(owner) { }
            protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Window; }
            protected override string GetClassNameCore() { return "Dialog"; }
        }
    }

    /// The in-window modal layer and the toasts. MainWindow owns the only instance; everyone else uses AppState.Current.Dialogs and AppState.Current.Toast.
    public partial class Dialogs : UserControl, IDialogs
    {
        private class Pending { public DialogSpec Spec; public TaskCompletionSource<bool> Done; }

        private readonly Queue<Pending> _queue = new Queue<Pending>();
        private Pending _current;
        private IInputElement _returnTo;
        private Window _window;
        private UIElement _beforeNotes;             // had the focus before it went to the notes in the corner
        private bool _movedOn;                      // a note was closed with a key and the focus went on

        public Dialogs()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Toasts.GotKeyboardFocus += delegate(object sender, KeyboardFocusChangedEventArgs e) { DependencyObject old = e.OldFocus as DependencyObject; if (old != null && !IsInside(old, Toasts)) _beforeNotes = old as UIElement; };
        }

        public bool IsOpen { get { return _current != null; } }

        /// The last open dialog was answered or withdrawn.
        public event Action AllClosed;

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_window != null) return;
            _window = Window.GetWindow(this);
            if (_window == null) return;
            _window.PreviewGotKeyboardFocus += KeepFocusInside;
            _window.PreviewKeyDown += OnWindowKey;
            // A dialog can open while the technician is in the sign-in window: coming back must land in it
            _window.Activated += delegate { Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (_current != null && !Card.IsKeyboardFocusWithin) FocusFirst(); })); };
        }

        // ------------------------------------------------------------ modal

        public Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger)
        {
            return ShowAsync(new DialogSpec { Title = title, Body = body, ConfirmText = confirmText, CancelText = "Cancel", Danger = danger });
        }

        public Task AlertAsync(string title, string body)
        {
            return ShowAsync(new DialogSpec { Title = title, Body = body, ConfirmText = "OK" });
        }

        public Task<bool> ShowAsync(DialogSpec spec)
        {
            Pending p = new Pending { Spec = spec, Done = new TaskCompletionSource<bool>() };
            Action add = delegate { _queue.Enqueue(p); if (_current == null) Next(); };
            if (Dispatcher.CheckAccess()) add(); else Dispatcher.BeginInvoke(add);
            return p.Done.Task;
        }

        private void Next()
        {
            bool wasHidden = Modal.Visibility != Visibility.Visible || _current == null;
            _current = _queue.Dequeue();
            DialogSpec s = _current.Spec;
            bool alert = s.CancelText == null;

            TitleText.Text = s.Title;
            BodyText.Text = s.Body;
            BodyText.Visibility = string.IsNullOrEmpty(s.Body) ? Visibility.Collapsed : Visibility.Visible;
            FooterText.Text = s.Footer;
            FooterText.Visibility = string.IsNullOrEmpty(s.Footer) ? Visibility.Collapsed : Visibility.Visible;
            IconPlate.Visibility = s.Danger || s.Problem ? Visibility.Visible : Visibility.Collapsed;
            IconText.Text = s.Danger ? "\uE7BA" : "\uE783";
            FillFacts(s.Facts);

            ConfirmButton.Content = s.ConfirmText;
            ConfirmButton.SetResourceReference(StyleProperty, s.Danger ? "Btn.Danger" : "Btn.Primary");
            ConfirmButton.SetResourceReference(BorderBrushProperty, s.Danger ? "Danger" : "Accent");
            ConfirmButton.IsDefault = !s.Danger;
            CancelButton.Content = s.CancelText;
            CancelButton.Visibility = alert ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(Card, s.Title);
            AutomationProperties.SetHelpText(Card, s.Body ?? "");

            if (wasHidden)
            {
                IInputElement had = Keyboard.FocusedElement;
                _returnTo = had is Window ? null : had;
                Modal.Visibility = Visibility.Visible;
                Scrim.Opacity = 0;
                Motion.To(Scrim, OpacityProperty, 1, 160);
            }
            Modal.IsHitTestVisible = true;
            Motion.Enter(Card, 0, 12, 200);
            Modal.UpdateLayout();
            FocusFirst();
            // The focus ring is drawn where the card is now, 12 px too low. Place it again when the card has arrived.
            DispatcherTimer settled = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            settled.Tick += delegate
            {
                settled.Stop();
                System.Windows.Documents.AdornerLayer layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(Card);
                if (layer != null) layer.Update();
            };
            settled.Start();
        }

        /// A dangerous choice never starts under the Enter key.
        private void FocusFirst()
        {
            (_current.Spec.Danger && _current.Spec.CancelText != null ? CancelButton : ConfirmButton).Focus();
        }

        private void FillFacts(List<KeyValuePair<string, string>> facts)
        {
            FactsList.Children.Clear();
            FactsPlate.Visibility = facts == null || facts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (facts == null) return;
            foreach (KeyValuePair<string, string> f in facts)
            {
                TextBlock label = new TextBlock { Text = f.Key };
                label.SetResourceReference(StyleProperty, "T.Caption");
                TextBlock value = new TextBlock { Text = f.Value, Margin = new Thickness(0, 2, 0, 0) };
                value.SetResourceReference(StyleProperty, "T.Body");
                StackPanel row = new StackPanel { Margin = new Thickness(0, 10, 0, 10) };
                row.Children.Add(label);
                row.Children.Add(value);
                FactsList.Children.Add(row);
            }
        }

        private void OnConfirm(object sender, RoutedEventArgs e) { Finish(true); }
        private void OnCancel(object sender, RoutedEventArgs e) { Finish(false); }

        private void Finish(bool result)
        {
            Pending done = _current;
            if (done == null) return;
            if (_queue.Count > 0) Next();
            else
            {
                _current = null;
                Modal.IsHitTestVisible = false;
                GiveFocusBack();
                Motion.To(Scrim, OpacityProperty, 0, 140);
                Motion.Exit(Card, delegate { if (_current == null) Modal.Visibility = Visibility.Collapsed; }, 0, 6, 140);
            }
            done.Done.TrySetResult(result);
            Action h = AllClosed;
            if (_current == null && h != null) h();
        }

        /// Takes back a question that no longer applies, as if it was cancelled.
        public void Withdraw(DialogSpec spec)
        {
            if (_current != null && _current.Spec == spec) { Finish(false); return; }
            List<Pending> all = _queue.ToList();
            _queue.Clear();
            foreach (Pending p in all) { if (p.Spec == spec) p.Done.TrySetResult(false); else _queue.Enqueue(p); }
        }

        private void GiveFocusBack()
        {
            UIElement el = _returnTo as UIElement;
            _returnTo = null;
            if (el != null && el.IsVisible && el.IsEnabled && el.Focus()) return;
            if (_window != null) _window.Focus();
        }

        private void KeepFocusInside(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_current == null) return;
            DependencyObject to = e.NewFocus as DependencyObject;
            if (to == null || to == _window || IsInside(to, Card)) return;
            e.Handled = true;
        }

        private static bool IsInside(DependencyObject el, DependencyObject root)
        {
            while (el != null)
            {
                if (el == root) return true;
                el = (el is Visual ? VisualTreeHelper.GetParent(el) : null) ?? LogicalTreeHelper.GetParent(el);
            }
            return false;
        }

        private void OnWindowKey(object sender, KeyEventArgs e)
        {
            // The key that closed a note is still down: it must not press what has the focus now.
            if (!e.IsRepeat) _movedOn = false;
            else if (_movedOn && (e.Key == Key.Enter || e.Key == Key.Space)) { e.Handled = true; return; }
            if (_current == null) return;
            // The key that opened this question is still down, or the one that answered the last. Only a new key press is an answer.
            if (e.IsRepeat && (e.Key == Key.Enter || e.Key == Key.Space || e.Key == Key.Escape)) { e.Handled = true; return; }
            if (e.Key == Key.Escape) { e.Handled = true; Finish(false); return; }
            // Focus can sit on the window itself after Alt+Tab. Pull it back so Tab and Enter work.
            DependencyObject f = Keyboard.FocusedElement as DependencyObject;
            if (f == null || f == _window)
            {
                FocusFirst();
                if (e.Key == Key.Tab || e.Key == Key.Enter) e.Handled = true;
            }
        }

        // ------------------------------------------------------------ toasts

        private const int MaxToasts = 4;

        private class ToastInfo
        {
            public ToastKind Kind;
            public string Text;
            public FrameworkElement Icon;
            public DispatcherTimer Timer;
            public bool Closing;
        }

        public void Toast(ToastKind kind, string text)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action<ToastKind, string>(Toast), kind, text); return; }
            if (string.IsNullOrEmpty(text)) return;

            // The same message again: draw attention to the one already there
            foreach (FrameworkElement old in Toasts.Children)
            {
                ToastInfo o = (ToastInfo)old.Tag;
                if (o.Closing || o.Kind != kind || o.Text != text) continue;
                Motion.Pop(o.Icon);
                if (o.Timer != null) { o.Timer.Stop(); o.Timer.Start(); }
                return;
            }

            string key = kind == ToastKind.Success ? "Success" : kind == ToastKind.Warning ? "Warning" : kind == ToastKind.Error ? "Danger" : "Ink2";      // a note stays neutral: the client colour could be red or orange
            string soft = kind == ToastKind.Success ? "SuccessSoft" : kind == ToastKind.Warning ? "WarningSoft" : kind == ToastKind.Error ? "DangerSoft" : "Hover";
            string glyph = kind == ToastKind.Success ? "\uE73E" : kind == ToastKind.Warning ? "\uE7BA" : kind == ToastKind.Error ? "\uE783" : "\uE946";
            string word = kind == ToastKind.Success ? "Done" : kind == ToastKind.Warning ? "Warning" : kind == ToastKind.Error ? "Error" : "Note";

            TextBlock icon = new TextBlock { Text = glyph, FontSize = 14 };
            icon.SetResourceReference(StyleProperty, "T.Icon");
            icon.SetResourceReference(TextBlock.ForegroundProperty, key);
            Border plate = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, Child = icon };
            plate.SetResourceReference(Border.BackgroundProperty, soft);

            TextBlock message = new TextBlock { Text = text, LineHeight = 20, MaxHeight = 160, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            message.SetResourceReference(StyleProperty, "T.Body");
            AutomationProperties.SetName(message, word + ": " + text);
            AutomationProperties.SetLiveSetting(message, kind == ToastKind.Error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);

            Button close = new Button { Content = "\uE711", FontSize = 11, Width = 28, MinHeight = 28, VerticalAlignment = VerticalAlignment.Top };
            close.SetResourceReference(StyleProperty, "Btn.Icon");
            AutomationProperties.SetName(close, "Dismiss: " + text);

            Grid row = new Grid { Margin = new Thickness(14, 12, 10, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(message, 1);
            Grid.SetColumn(close, 2);
            row.Children.Add(plate);
            row.Children.Add(message);
            row.Children.Add(close);

            Border shadow = new Border { CornerRadius = new CornerRadius(8) };
            shadow.SetResourceReference(Border.BackgroundProperty, "Raised");
            System.Windows.Media.Effects.DropShadowEffect fx = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.2 };
            fx.Color = (Color)FindResource("ShadowColor");
            shadow.Effect = fx;
            Border face = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = row };
            face.SetResourceReference(Border.BackgroundProperty, "Raised");
            face.SetResourceReference(Border.BorderBrushProperty, "Line");

            ToastInfo info = new ToastInfo { Kind = kind, Text = text, Icon = plate };
            Grid toast = new Grid { Margin = new Thickness(0, 8, 0, 4), Tag = info };
            toast.Children.Add(shadow);
            toast.Children.Add(face);
            close.Click += delegate { Dismiss(toast); };

            if (kind != ToastKind.Error)
            {
                // Longer text gets longer to read; resting the pointer or the keyboard on it pauses the clock
                double seconds = (kind == ToastKind.Warning ? 7 : 4) + Math.Min(6, text.Length / 40.0);
                info.Timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
                info.Timer.Tick += delegate { if (!IsOpen) Dismiss(toast); };
                toast.MouseEnter += delegate { info.Timer.Stop(); };
                toast.MouseLeave += delegate { if (!info.Closing && !toast.IsKeyboardFocusWithin) info.Timer.Start(); };
                toast.IsKeyboardFocusWithinChanged += delegate { if (toast.IsKeyboardFocusWithin) info.Timer.Stop(); else if (!info.Closing && !toast.IsMouseOver) info.Timer.Start(); };
                info.Timer.Start();
            }

            Toasts.Children.Add(toast);
            List<FrameworkElement> open = Toasts.Children.Cast<FrameworkElement>().Where(t => !((ToastInfo)t.Tag).Closing).ToList();
            if (open.Count > MaxToasts) Dismiss(open.FirstOrDefault(t => ((ToastInfo)t.Tag).Kind != ToastKind.Error && t != toast));
            Motion.Enter(toast, 0, 16, 220);

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(message);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }));
        }

        /// Takes away the plain notes; warnings and errors stay.
        public void DismissNotes()
        {
            foreach (FrameworkElement t in Toasts.Children.Cast<FrameworkElement>().Where(x => ((ToastInfo)x.Tag).Kind == ToastKind.Info).ToList()) Dismiss(t);
        }

        /// Takes away the message with this text, if it is still there.
        public void Dismiss(string text)
        {
            foreach (FrameworkElement t in Toasts.Children.Cast<FrameworkElement>().Where(x => ((ToastInfo)x.Tag).Text == text).ToList()) Dismiss(t);
        }

        private void Dismiss(FrameworkElement toast)
        {
            if (toast == null) return;
            ToastInfo info = (ToastInfo)toast.Tag;
            if (info.Closing) return;
            info.Closing = true;
            if (info.Timer != null) info.Timer.Stop();
            bool hadFocus = toast.IsKeyboardFocusWithin;
            toast.IsHitTestVisible = false;
            Motion.Exit(toast, delegate
            {
                if (!Motion.Enabled) { Toasts.Children.Remove(toast); return; }
                // Close the gap so the toasts above settle down instead of jumping
                DoubleAnimation shrink = new DoubleAnimation(toast.ActualHeight, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                shrink.Completed += delegate { Toasts.Children.Remove(toast); };
                toast.Margin = new Thickness(0);
                toast.BeginAnimation(HeightProperty, shrink);
            }, 24, 0, 140);
            if (!hadFocus) return;
            _movedOn = true;
            // On to the next note, then back to where the focus was before the notes
            int at = Toasts.Children.IndexOf(toast);
            FrameworkElement next = Toasts.Children.Cast<FrameworkElement>().Where(t => !((ToastInfo)t.Tag).Closing).OrderBy(t => Math.Abs(Toasts.Children.IndexOf(t) - at)).FirstOrDefault();
            if (next != null && next.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) return;
            if ((_beforeNotes == null || !_beforeNotes.IsVisible || !_beforeNotes.IsEnabled || !_beforeNotes.Focus()) && _window != null) _window.Focus();
        }
    }
}

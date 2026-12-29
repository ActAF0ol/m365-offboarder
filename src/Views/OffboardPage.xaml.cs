using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;
using M365Offboarder.Views.Steps;

namespace M365Offboarder.Views.Steps
{
    /// Optional: a step can put one short line next to Back (what is selected, or why the primary button is off).
    public interface IFooterNote { string FooterNote { get; } }

    /// Text that a screen reader should speak when it changes.
    public static class Live
    {
        /// news = say it although the same text is there already, because it happened again.
        public static void Say(TextBlock target, string text, bool news = false)
        {
            text = text ?? "";
            if (target.Text == text && !news) return;
            target.Text = text;
            if (text.Length == 0 || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(target);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}

namespace M365Offboarder.Views
{
    public class WizardStep : ObservableObject
    {
        private string _state = "todo";
        private bool _canJump, _showLabel = true;

        public int Index { get; private set; }
        public string Label { get; private set; }
        public string Number { get { return (Index + 1).ToString(); } }
        public bool HasLine { get { return Index > 0; } }
        public bool IsReached { get { return _state != "todo"; } }
        public string State { get { return _state; } set { if (Set(ref _state, value)) { Raise("IsReached"); Raise("Spoken"); } } }
        public bool CanJump { get { return _canJump; } set { if (Set(ref _canJump, value)) Raise("Tip"); } }
        public bool ShowLabel { get { return _showLabel; } set { Set(ref _showLabel, value); } }
        public string Tip { get { return _canJump ? "Go back to " + Label : Label; } }
        public string Spoken { get { return "Step " + Number + " of 4, " + Label + ", " + (_state == "done" ? "finished" : _state == "current" ? "current step" : "not started"); } }

        public WizardStep(int index, string label) { Index = index; Label = label; }
    }

    /// The offboarding wizard. It follows Draft.Step; the steps themselves live as long as this page.
    public partial class OffboardPage : UserControl
    {
        private const int RunIndex = 3;
        private readonly IStep[] _steps;
        private readonly List<WizardStep> _items;
        private int _shown = -1;
        private int _generation;
        private bool _switching, _busy, _attached;
        private string _clientId;
        private Action _arrive;                     // the second half of a transition, until it has happened

        public OffboardPage()
        {
            InitializeComponent();
            _items = new List<WizardStep> { new WizardStep(0, "People"), new WizardStep(1, "Steps"), new WizardStep(2, "Review"), new WizardStep(3, "Run") };
            Stepper.ItemsSource = _items;
            _steps = new IStep[] { new PeopleStep(), new ActionsStep(), new ReviewStep(), new RunStep() };
            for (int i = 0; i < _steps.Length; i++)
            {
                UserControl view = (UserControl)_steps[i];
                view.Focusable = true;              // takes focus after a transition, so Tab and Enter keep working
                view.FocusVisualStyle = null;
                AutomationProperties.SetName(view, _items[i].Label);
                _steps[i].StateChanged += OnStepStateChanged;
            }
            Loaded += delegate { Attach(); };
            Unloaded += delegate { Detach(); };
            SizeChanged += delegate { RefreshStepper(); };
        }

        // ---------------------------------------------------------------- following the app state

        private void Attach()
        {
            if (_attached) return;
            _attached = true;
            AppState s = AppState.Current;
            s.PropertyChanged += OnAppChanged;
            s.Draft.PropertyChanged += OnDraftChanged;
            _clientId = ActiveId();
            RefreshHeader();
            FinishTransition();                     // the page may have been left while a step was sliding out
            if (_shown == s.Draft.Step) { RefreshStepper(); RefreshFooter(); if (_shown == 0) _steps[0].OnEnter(); }
            else ShowStep(s.Draft.Step, false);
        }

        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            AppState.Current.PropertyChanged -= OnAppChanged;
            AppState.Current.Draft.PropertyChanged -= OnDraftChanged;
        }

        private static string ActiveId() { return AppState.Current.ActiveClient == null ? null : AppState.Current.ActiveClient.Id; }

        private void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(delegate { OnAppChanged(sender, e); })); return; }
            AppState s = AppState.Current;
            if (e.PropertyName == "ActiveClient" && ActiveId() != _clientId)
            {
                _clientId = ActiveId();
                s.Draft.Reset(s.ActiveClient);      // people picked in one tenant must never follow into another
            }
            RefreshHeader();
            RefreshStepper();
            RefreshFooter();
        }

        private void OnDraftChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(delegate { OnDraftChanged(sender, e); })); return; }
            if (e.PropertyName == "Step") ShowStep(AppState.Current.Draft.Step, true);
        }

        private void OnStepStateChanged()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnStepStateChanged)); return; }
            RefreshStepper();
            RefreshFooter();
        }

        // ---------------------------------------------------------------- transitions

        private void ShowStep(int index, bool animate)
        {
            index = Math.Max(0, Math.Min(RunIndex, index));
            if (index == _shown) return;
            bool first = _shown < 0, forward = index > _shown;
            int mine = ++_generation;
            _shown = index;
            _arrive = delegate { Arrive(index, animate && !first, forward); };
            RefreshStepper();
            RefreshFooter();
            if (first || !animate) { FinishTransition(); return; }
            _switching = true;
            Host.IsHitTestVisible = false;
            Motion.Exit(Host, delegate { if (mine == _generation) FinishTransition(); }, forward ? -28 : 28, 0, 130);
        }

        /// Runs the second half of a transition exactly once. Entering the Run step starts the run, so this must neither be lost nor repeated.
        private void FinishTransition()
        {
            Action arrive = _arrive;
            if (arrive == null) return;
            _arrive = null;
            _switching = false;
            Host.IsHitTestVisible = true;
            arrive();
        }

        private void Arrive(int index, bool animate, bool forward)
        {
            int mine = _generation;
            UserControl view = (UserControl)_steps[index];
            Host.Content = view;
            if (animate) Motion.Enter(Host, forward ? 40 : -40, 0, 230);
            else { Host.BeginAnimation(OpacityProperty, null); Host.Opacity = 1; }
            _steps[index].OnEnter();
            RefreshFooter();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (mine == _generation && view.IsLoaded && !view.IsKeyboardFocusWithin) view.Focus(); }));
        }
        private bool CanLeaveBackwards { get { return _shown > 0 && !_busy && !AppState.Current.IsRunning && _steps[_shown].CanGoBack; } }

        private void Back_Click(object sender, RoutedEventArgs e) { if (CanLeaveBackwards && !_switching) AppState.Current.Draft.Step = _shown - 1; }

        private void Step_Click(object sender, RoutedEventArgs e)
        {
            WizardStep item = (WizardStep)((FrameworkElement)sender).DataContext;
            if (item.Index < _shown && CanLeaveBackwards && !_switching) AppState.Current.Draft.Step = item.Index;
        }

        private void Primary_Click(object sender, RoutedEventArgs e) { RunPrimary(); }

        private void ChooseClient_Click(object sender, RoutedEventArgs e) { AppState.Current.Navigate("clients"); }

        /// Enter = primary button, unless the focused control used the key or the button is the dangerous one.
        /// Never on the Run step: a stray Enter must not clear the results. The button itself still takes Enter when it has the focus.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.Key != Key.Enter || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None || _shown < 0 || _shown == RunIndex) return;
            if (_steps[_shown].PrimaryText == null || _steps[_shown].PrimaryIsDanger) return;
            e.Handled = true;
            RunPrimary();
        }

        private async void RunPrimary()
        {
            if (_busy || _switching || _shown < 0) return;
            int at = _shown;
            IStep step = _steps[at];
            if (step.PrimaryText == null || !step.CanContinue) return;
            AppState s = AppState.Current;
            bool next = false;
            _busy = true;
            RefreshStepper();
            RefreshFooter();
            try { next = await step.OnPrimaryAsync(); }
            catch (Exception ex) { s.Toast(ToastKind.Error, ex.Message); }
            finally { _busy = false; }
            if (next && s.Draft.Step == at)
            {
                if (at < RunIndex) s.Draft.Step = at + 1;
                else s.Draft.Reset(s.ActiveClient);         // finished: start the next offboarding for the same client
            }
            RefreshStepper();
            RefreshFooter();
        }

        // ---------------------------------------------------------------- header, stepper, footer

        private void RefreshHeader()
        {
            AppState s = AppState.Current;
            ClientProfile p = s.ActiveClient;
            Main.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
            NoClient.Visibility = p == null ? Visibility.Visible : Visibility.Collapsed;
            if (p == null) return;
            ClientAvatar.Accent = p.Accent;
            ClientAvatar.Initials = p.Initials;
            ClientName.Text = p.Name;
            ClientName.ToolTip = p.Name;
            ClientDomain.Text = p.TenantDomain;
            string account = s.Tenant == null ? null : s.Tenant.Account;
            StatusText.Text = s.Connection == ConnectionState.Connecting ? "Connecting" : !s.IsConnected ? "Not connected"
                : string.IsNullOrEmpty(account) ? "Connected" : "Connected as " + account;
            StatusText.ToolTip = StatusText.Text;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, s.IsConnected ? "Success" : s.Connection == ConnectionState.Connecting ? "Warning" : "LineStrong");
        }

        private void RefreshStepper()
        {
            if (_shown < 0) return;
            bool back = CanLeaveBackwards, roomy = ActualWidth == 0 || ActualWidth >= 880;
            foreach (WizardStep i in _items)
            {
                i.State = i.Index < _shown ? "done" : i.Index == _shown ? "current" : "todo";
                i.CanJump = back && i.Index < _shown;
                i.ShowLabel = roomy || i.Index == _shown;       // narrow window: the client's name gets the space
            }
        }

        private void RefreshFooter()
        {
            if (_shown < 0) return;
            IStep step = _steps[_shown];
            IFooterNote noted = step as IFooterNote;
            string text = step.PrimaryText, note = noted == null || _arrive != null ? null : noted.FooterNote;
            bool back = _shown > 0 && step.CanGoBack && !AppState.Current.IsRunning;
            Footer.Visibility = text == null && !back && string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
            BackButton.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
            BackButton.IsEnabled = !_busy;
            PrimaryButton.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            if (text != null) PrimaryLabel.Text = text;
            AutomationProperties.SetName(PrimaryButton, text ?? "");
            PrimaryButton.SetResourceReference(StyleProperty, step.PrimaryIsDanger ? "Btn.Danger" : "Btn.Primary");
            PrimaryButton.IsEnabled = step.CanContinue && !_busy;
            Live.Say(Note, note);
        }
    }
}

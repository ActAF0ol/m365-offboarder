using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;
using M365Offboarder.Views.Steps;

namespace M365Offboarder
{
    /// The shell: rail, client switcher, pages, dialogs and window behaviour. The Win32 part is in MainWindow.Frame.cs.
    public partial class MainWindow : Window
    {
        private const double NavStep = 44;      // NavItem height + gap
        private static readonly string[] PageIds = { "offboard", "clients", "history", "settings" };

        internal static TimeSpan EndAfter = TimeSpan.FromMinutes(2);        // how long a stop may take before closing the window offers "End now"; shorter in tests
        internal static Action<Window> BringForward = delegate(Window w)    // replaced in tests: never take the user's focus there
        {
            if (w.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(w);
            w.Activate();
        };

        private readonly AppState _s = AppState.Current;
        private readonly Dictionary<string, FrameworkElement> _pages = new Dictionary<string, FrameworkElement>();
        private string _page;
        private string _shownClientId;
        private bool _refreshQueued;
        private bool _syncingNav;
        private bool _asking;                   // one of the questions about closing is on screen
        private bool _leave;                    // "Close anyway" was the answer
        private bool _stopToClose;              // the run was stopped or ended from here
        private Stopwatch _sinceStop;           // runs from the moment a stop was asked for, here or on the run screen
        private DialogSpec _runQuestion;
        private DialogSpec _clipboardQuestion;
        private Action _whenFree;               // waits until another dialog is answered
        private string _endNote;                // what was said about a run that ended
        private bool _copiesTold;               // the note about OneDrive copies was answered, or a run began: not again before the next start
        private readonly HashSet<string> _shownRuns = new HashSet<string>();      // interrupted runs the technician opened from their note: their copies are on screen there
        private Action _whenBack;               // says it again when the window comes back to the front: it may have gone unread

        /// One row in the client flyout.
        public class ClientRow
        {
            public ClientProfile Profile { get; set; }
            public bool IsActive { get; set; }
            public string Spoken { get { return Profile.Name + ", " + Profile.TenantDomain + (IsActive ? ", active client" : ""); } }
            public override string ToString() { return Spoken; }
        }

        public MainWindow()
        {
            InitializeComponent();
            Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 16));
            Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 16));
            // On a small or strongly scaled screen every line counts, and a window as high as the screen would hide its own title bar.
            if (SystemParameters.WorkArea.Height < 656 || SystemParameters.WorkArea.Width < MinWidth + 16) WindowState = WindowState.Maximized;
            Loaded += delegate { ShowRunNote(); };
            Loaded += delegate { string damaged = StoreFiles.DamagedNote(); if (damaged != null) _s.Toast(ToastKind.Warning, damaged); };

            _s.Dialogs = DialogLayer;
            _s.SwitchClient = SwitchClientAsync;
            _s.NavigateRequested += delegate(string page) { OnUi(delegate { Go(page); }); };
            _s.ToastRequested += delegate(ToastKind kind, string text) { DialogLayer.Toast(kind, text); };
            _s.HistoryChanged += delegate { OnUi(ShowCopyNote); };
            _s.PropertyChanged += OnStateChanged;
            _s.Clients.CollectionChanged += delegate { QueueRefresh(); };
            ThemeManager.Changed += delegate { ApplyFrameColours(); };
            Deactivated += delegate { CloseFlyout(false); };
            Activated += delegate { Action again = _whenBack; _whenBack = null; if (again != null) again(); };
            _s.Draft.PropertyChanged += delegate(object sender, PropertyChangedEventArgs e) { if (e.PropertyName == "Step" && _s.Draft.Step != 3) DropEndNote(); };       // the results are cleared, also when the client changes
            DialogLayer.AllClosed += delegate
            {
                Action next = _whenFree;
                _whenFree = null;
                if (next != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, next);      // after the code that acts on the answer
            };
            SecretClipboard.Expired += OnClipboardCleared;

            RefreshShell();
            Go("clients");          // this app is for many clients, so the technician chooses one first
            Loaded += delegate { Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusStart)); };
        }

        /// The page itself gets the focus: Tab goes to its first control, a screen reader says where you are, and a stray Enter doesn't choose a client.
        private void FocusStart()
        {
            if (DialogLayer.IsOpen || Host.IsKeyboardFocusWithin) return;
            FrameworkElement page = Page(_page);
            page.Focusable = true;
            page.FocusVisualStyle = null;
            if (AutomationProperties.GetName(page) == "") AutomationProperties.SetName(page, AutomationProperties.GetName((ListBoxItem)Nav.SelectedItem));
            page.Focus();
        }

        private void OnUi(Action a) { if (Dispatcher.CheckAccess()) a(); else Dispatcher.BeginInvoke(a); }

        // ------------------------------------------------------------ state -> shell

        private void OnStateChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsRunning") OnUi(delegate { KeepAwake(_s.IsRunning); });
            if (e.PropertyName == "IsRunning" && _s.IsRunning) OnUi(RunStarted);
            if (e.PropertyName == "Connection" && _s.IsConnected) OnUi(WarnAboutPermissions);
            QueueRefresh();
        }

        /// AppState changes several properties at once (and clears the client list while reloading), so redraw once afterwards.
        private void QueueRefresh()
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(delegate { _refreshQueued = false; RefreshShell(); }));
        }

        private void RefreshShell()
        {
            ClientProfile c = _s.ActiveClient;
            bool any = c != null, choose = !any && _s.Clients.Count > 0;
            bool switched = _shownClientId != (any ? c.Id : null);     // ActiveClient is also raised for changes to the same client

            ClientAvatar.Visibility = AccentEdge.Visibility = Show(any);
            NoClientPlate.Visibility = Show(choose);
            ConnectionPanel.Visibility = Show(any || choose);
            ClientText.Margin = new Thickness(any || choose ? 12 : 0, 0, 0, 0);
            // Colour always means a client, so without one the card is plain
            Switcher.SetResourceReference(BackgroundProperty, any ? "AccentSoft" : "Surface");
            Switcher.SetResourceReference(BorderBrushProperty, any ? "AccentLine" : "Line");
            if (any)
            {
                ClientAvatar.Initials = c.Initials;
                ClientAvatar.Accent = c.Accent;
                ClientName.Text = c.Name;
                ClientDomain.Text = Breakable(c.TenantDomain);
                Switcher.ToolTip = c.Name + "\n" + c.TenantDomain + "\n\nSwitch client (Ctrl+K)";
                AutomationProperties.SetName(Switcher, "Active client: " + c.Name + ", " + c.TenantDomain + ". Switch client");
            }
            else if (choose)
            {
                ClientName.Text = "No client selected";
                ClientDomain.Text = "Choose one from the list";
                Switcher.ToolTip = "Choose a client (Ctrl+K)";
                AutomationProperties.SetName(Switcher, "No client selected. Choose a client");
            }
            else
            {
                ClientName.Text = "No clients yet";
                ClientDomain.Text = "Add one to get started";
                Switcher.ToolTip = null;
                AutomationProperties.SetName(Switcher, "No clients yet. Add client");
            }

            bool running = _s.IsRunning;
            SwitcherGlyph.Text = running ? "\uE72E" : any || choose ? "\uE70D" : "\uE710";
            LockNote.Text = _sinceStop != null ? "Stopping after the current step" : "Locked until the run finishes";
            LockNote.Visibility = RunningNote.Visibility = Show(running);
            AutomationProperties.SetHelpText(Switcher, running ? LockNote.Text : "");
            DemoBadge.Visibility = Show(_s.IsDemo);

            RefreshConnection();

            Title = any ? c.Name + " - M365 Offboarder" : "M365 Offboarder";
            ShowFirstStart();

            if (switched)
            {
                _shownClientId = any ? c.Id : null;
                if (any)
                {
                    // A new client: its card and page arrive together and its colour runs down the window edge
                    Motion.Enter(SwitcherContent, 0, 8, 240);
                    Motion.Enter(Host, 0, 8, 240);
                    if (Motion.Enabled)
                        ((ScaleTransform)AccentEdge.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty,
                            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }
        }

        private void RefreshConnection()
        {
            bool any = _s.ActiveClient != null;
            ConnectionState st = _s.Connection;
            bool on = st == ConnectionState.Connected, busy = st == ConnectionState.Connecting;
            TenantInfo t = _s.Tenant;

            Say(StateTitle, on ? "Connected" : busy ? "Connecting" : "Not connected");
            StateTenant.Text = on && t != null ? t.TenantName ?? "" : "";
            StateTenant.Visibility = Show(StateTenant.Text != "");
            Say(StateDetail, !any ? "" : on && t != null ? Breakable(t.Account) : busy ? _s.ConnectionStatus : _s.IsDemo ? "Connects to a made-up tenant, no sign-in needed." : "Sign in with an admin account for this client.");
            StateDetail.Visibility = Show(any);
            StateDetail.ToolTip = on && t != null ? t.Account : null;

            StateDot.SetResourceReference(Shape.StrokeProperty, on ? "Success" : busy ? "AccentText" : "Ink3");
            if (on) StateDot.SetResourceReference(Shape.FillProperty, "Success"); else StateDot.Fill = Brushes.Transparent;
            StateProgress.IsIndeterminate = busy && Motion.Enabled;
            StateProgress.Visibility = Show(busy && Motion.Enabled);

            ConnectButton.Visibility = Show(any);           // without a client there is nothing to connect to
            ConnectButton.SetResourceReference(StyleProperty, on || busy ? "Btn.Secondary" : "Btn.Primary");
            string to = any && !on && !busy ? "Connect to " + _s.ActiveClient.Name : null;      // most names are too long for the button itself; the card above has it
            ConnectButton.Content = on ? "Disconnect" : busy ? "Cancel" : "Connect";
            AutomationProperties.SetName(ConnectButton, to ?? (string)ConnectButton.Content);
            ConnectButton.IsEnabled = !_s.IsRunning;
            ConnectButton.ToolTip = _s.IsRunning ? "Available when the run finishes" : to;
            Motion.To(AccentEdge, OpacityProperty, on ? 1 : 0.4, 240);
        }

        private void WarnAboutPermissions()
        {
            if (_page == "offboard" && (_s.Draft.Step == 0 || _s.Draft.Step == 2)) return;      // People and Review show this themselves
            TenantInfo t = _s.Tenant;
            if (t == null || t.MissingPermissions == null || t.MissingPermissions.Count == 0) return;
            _s.Toast(ToastKind.Warning, "Connected, but this account is missing " + string.Join(", ", t.MissingPermissions) + ". Steps that need it will fail.");
        }

        private static Visibility Show(bool yes) { return yes ? Visibility.Visible : Visibility.Collapsed; }

        /// Lets a long domain or address wrap at its dots instead of being cut off: which tenant this is must always be readable.
        private static string Breakable(string s) { return (s ?? "").Replace(".", "\u200B.").Replace("@", "\u200B@"); }

        /// Sets the text and tells screen readers if it changed.
        private static void Say(TextBlock el, string text)
        {
            text = text ?? "";
            if (el.Text == text) return;
            el.Text = text;
            AutomationProperties.SetName(el, text.Replace("\u200B", ""));
            AutomationPeer peer = UIElementAutomationPeer.FromElement(el);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        // ------------------------------------------------------------ pages

        private FrameworkElement Page(string id)
        {
            FrameworkElement p;
            if (_pages.TryGetValue(id, out p)) return p;
            if (id == "clients") p = new Views.ClientsPage();
            else if (id == "history") p = new Views.HistoryPage();
            else if (id == "settings") p = new Views.SettingsPage();
            else p = new Views.OffboardPage();
            _pages[id] = p;
            return p;
        }

        private void Go(string id)
        {
            int to = Array.IndexOf(PageIds, id);
            if (to < 0) return;
            CloseFlyout(false);
            if (id == "offboard") DropEndNote();        // it would cover the results it points to
            int from = _page == null ? -1 : Array.IndexOf(PageIds, _page);
            _syncingNav = true;
            Nav.SelectedIndex = to;
            _syncingNav = false;
            if (from == to) return;

            _page = id;
            MoveIndicator(from, to);
            bool focusWasInPage = Host.IsKeyboardFocusWithin;
            Host.Content = Page(id);
            ShowFirstStart();
            // Pages arrive from the direction the selection moved
            if (from >= 0) Motion.Enter(Host, 0, to > from ? 14 : -14, 200);
            if (focusWasInPage) ((ListBoxItem)Nav.Items[to]).Focus();
        }

        private void ShowFirstStart()
        {
            bool show = _s.ActiveClient == null && _s.Clients.Count == 0 && _page == "offboard";
            if (show == (FirstStart.Visibility == Visibility.Visible)) return;
            FirstStart.Visibility = Show(show);
            Host.Visibility = Show(!show);
            if (show) Motion.Enter(FirstStart, 0, 14, 240);
        }

        /// Pages may paint edge to edge, so cut them to the rounded top left corner (the other corners fall outside).
        private void OnPageAreaSized(object sender, SizeChangedEventArgs e)
        {
            RectangleGeometry g = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width + 20, e.NewSize.Height + 20), 9, 9);
            PageArea.Clip = new CombinedGeometry(GeometryCombineMode.Intersect, g, new RectangleGeometry(new Rect(e.NewSize)));
        }

        private void OnNavChanged(object sender, SelectionChangedEventArgs e)
        {
            ListBoxItem item = Nav.SelectedItem as ListBoxItem;
            if (_syncingNav || item == null) return;
            Go((string)item.Tag);
        }

        private void MoveIndicator(int from, int to)
        {
            TranslateTransform plate = (TranslateTransform)NavPlate.RenderTransform;
            TransformGroup pill = (TransformGroup)NavPill.RenderTransform;
            ScaleTransform stretch = (ScaleTransform)pill.Children[0];
            TranslateTransform slide = (TranslateTransform)pill.Children[1];
            double y = to * NavStep;
            if (from < 0 || !Motion.Enabled)
            {
                plate.BeginAnimation(TranslateTransform.YProperty, null); plate.Y = y;
                slide.BeginAnimation(TranslateTransform.YProperty, null); slide.Y = y;
                return;
            }
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation move = new DoubleAnimation(y, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            plate.BeginAnimation(TranslateTransform.YProperty, move);
            slide.BeginAnimation(TranslateTransform.YProperty, move);
            DoubleAnimationUsingKeyFrames s = new DoubleAnimationUsingKeyFrames();
            s.KeyFrames.Add(new EasingDoubleKeyFrame(1.7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80)), ease));
            s.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)), ease));
            stretch.BeginAnimation(ScaleTransform.ScaleYProperty, s);
        }

        // ------------------------------------------------------------ runs that didn't finish

        /// One at a time, the newest first. It stays until the technician opens the record or closes the note.
        private void ShowRunNote()
        {
            HistoryEntry run = _s.Unfinished.FirstOrDefault();
            RunNote.Visibility = Show(run != null);
            ShowCopyNote();
            if (run == null) return;
            RunNoteText.Text = "It started " + Views.HistoryText.When(Views.HistoryText.Local(run.StartedUtc)) + " and was cut off when the app closed. History shows what was done, what is unknown and what never ran.";
            Live.Say(RunNoteTitle, "The " + (run.Demo ? "demo run" : "run") + " for " + Views.HistoryText.ClientName(run) + " didn't finish");
        }

        private void OnRunNoteOpen(object sender, RoutedEventArgs e)
        {
            string id = _s.Unfinished[0].RunId;
            _shownRuns.Add(id);
            NextRunNote();
            Go("history");
            ((Views.HistoryPage)Page("history")).Open(id);
        }

        private void OnRunNoteClose(object sender, RoutedEventArgs e)
        {
            NextRunNote();
            if (RunNote.Visibility != Visibility.Visible) FocusStart();
        }

        private void NextRunNote() { _s.Unfinished.RemoveAt(0); ShowRunNote(); }

        // ------------------------------------------------------------ OneDrive copies that still have to be checked

        /// One note for all of them, after the ones about interrupted runs. Once it is gone it stays away until the next start. It only leads to History:
        /// the app never opens a client or signs in by itself.
        private void ShowCopyNote()
        {
            if (_s.Unfinished.Count > 0) return;
            List<OpenCopy> open = _copiesTold ? new List<OpenCopy>() : CopiesToTell();
            CopyNote.Visibility = Show(open.Count > 0);
            _copiesTold = open.Count == 0;
            if (_copiesTold) return;

            OpenCopy c = open[0];
            string title, text;
            if (open.Count == 1)
            {
                title = "The " + (c.Entry.Demo ? "demo " : "") + "OneDrive copy of " + Views.HistoryText.PersonName(c.User) + " (" + Views.HistoryText.ClientName(c.Entry) + ") still has to be checked";
                text = "It was started " + Views.HistoryText.On(c.Copy.StartedUtc ?? c.Entry.StartedUtc) + "." + (Views.HistoryCopies.LicensesWait(c.User) ? " The licenses stay until every file is in the archive." : "");
            }
            else
            {
                title = open.Count + " OneDrive copies at " + Views.Steps.ReviewText.Some(open.Select(o => Views.HistoryText.ClientName(o.Entry)).Distinct().ToList(), 3) + " still need you";
                text = "They were started and have to be checked.";
            }
            CopyNoteText.Text = text;
            Live.Say(CopyNoteTitle, title);
        }

        private List<OpenCopy> CopiesToTell() { return _s.OpenCopies.Where(c => !_shownRuns.Contains(c.Entry.RunId)).ToList(); }

        private void OnCopyNoteOpen(object sender, RoutedEventArgs e)
        {
            List<OpenCopy> open = CopiesToTell();
            EndCopyNote();
            Go("history");
            Views.HistoryPage page = (Views.HistoryPage)Page("history");
            if (open.Count == 1) page.Open(open[0].Entry.RunId, open[0].Copy.Key); else page.OpenCopies();
        }

        private void OnCopyNoteClose(object sender, RoutedEventArgs e)
        {
            EndCopyNote();
            FocusStart();
        }

        private void EndCopyNote() { _copiesTold = true; CopyNote.Visibility = Visibility.Collapsed; }

        // ------------------------------------------------------------ clients

        private void OnSwitcherClick(object sender, RoutedEventArgs e)
        {
            if (_s.IsRunning) { _s.Toast(ToastKind.Info, "You can switch client when this run finishes."); return; }
            if (_s.Clients.Count == 0) { AddClient(); return; }
            if (FlyoutLayer.Visibility == Visibility.Visible) CloseFlyout(true); else OpenFlyout();
        }

        public void OpenFlyout()
        {
            if (_s.IsRunning || _s.Clients.Count == 0 || DialogLayer.IsOpen) return;
            Point below = Switcher.TranslatePoint(new Point(0, Switcher.ActualHeight + 6), Root);
            Flyout.Margin = new Thickness(below.X, below.Y, 0, 24);
            ClientSearch.Tag = _s.Clients.Count == 1 ? "Search clients" : "Search " + _s.Clients.Count + " clients";
            ClientSearch.Text = "";
            FillClients();
            FlyoutLayer.Visibility = Visibility.Visible;
            Motion.Enter(Flyout, 0, -8, 160);
            FlyoutLayer.UpdateLayout();
            ClientSearch.Focus();
            if (ClientList.SelectedItem != null) ClientList.ScrollIntoView(ClientList.SelectedItem);
        }

        private void CloseFlyout(bool returnFocus)
        {
            if (FlyoutLayer.Visibility != Visibility.Visible) return;
            FlyoutLayer.Visibility = Visibility.Collapsed;
            if (returnFocus) Switcher.Focus();
        }

        private void FillClients()
        {
            string q = ClientSearch.Text.Trim();
            string activeId = _s.ActiveClient == null ? null : _s.ActiveClient.Id;
            List<ClientRow> rows = LastConnected.Sort(_s.Clients)       // the order of the Clients page
                .Where(c => q == "" || Has(c.Name, q) || Has(c.TenantDomain, q) || Has(c.TenantName, q))
                .Select(c => new ClientRow { Profile = c, IsActive = c.Id == activeId }).ToList();
            ClientList.ItemsSource = rows;
            ClientList.SelectedIndex = q == "" ? rows.FindIndex(r => r.IsActive) : rows.Count > 0 ? 0 : -1;     // no active client: nothing is chosen in advance
            ClientList.Visibility = Show(rows.Count > 0);
            NoClientMatch.Visibility = Show(rows.Count == 0);
            NoClientMatch.Text = "No client matches \u201C" + q + "\u201D.";
        }

        /// The client that Enter takes is only chosen, the focus stays in the search field. So a screen reader has to be told.
        private void SayClient()
        {
            ClientRow row = ClientList.SelectedItem as ClientRow;
            ReviewText.Announce(ClientSaid, row != null ? row.Spoken : NoClientMatch.IsVisible ? NoClientMatch.Text : "");
        }

        private static bool Has(string text, string q) { return text != null && text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0; }

        private void OnClientSearch(object sender, TextChangedEventArgs e) { if (FlyoutLayer.Visibility == Visibility.Visible) { FillClients(); SayClient(); } }

        private void OnFlyoutOutside(object sender, MouseButtonEventArgs e) { e.Handled = true; CloseFlyout(true); }
        private void OnFlyoutInside(object sender, MouseButtonEventArgs e) { e.Handled = true; }

        private void OnFlyoutKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseFlyout(true); return; }
            if (!ClientSearch.IsKeyboardFocused || ClientList.Items.Count == 0) return;
            int i = ClientList.SelectedIndex, last = ClientList.Items.Count - 1;
            if (e.Key == Key.Down) i = Math.Min(last, i + 1);
            else if (e.Key == Key.Up) i = Math.Max(0, i - 1);
            else if (e.Key == Key.PageDown) i = Math.Min(last, i + 7);
            else if (e.Key == Key.PageUp) i = Math.Max(0, i - 7);
            else if (e.Key == Key.Enter) { e.Handled = true; if (i >= 0) Pick(ClientList.SelectedItem as ClientRow); return; }
            else return;
            e.Handled = true;
            ClientList.SelectedIndex = i;
            ClientList.ScrollIntoView(ClientList.SelectedItem);
            SayClient();
        }

        private void OnClientClick(object sender, MouseButtonEventArgs e)
        {
            DependencyObject el = e.OriginalSource as DependencyObject;
            while (el != null && !(el is ListBoxItem)) el = el is Visual ? VisualTreeHelper.GetParent(el) : LogicalTreeHelper.GetParent(el);
            ListBoxItem item = el as ListBoxItem;
            if (item != null) { e.Handled = true; Pick(item.DataContext as ClientRow); }
        }

        private async void Pick(ClientRow row)
        {
            CloseFlyout(true);
            if (row != null) await SwitchClientAsync(row.Profile);
        }

        /// Makes a client active, asking first if that would lose something. Returns true if it is now active.
        public async Task<bool> SwitchClientAsync(ClientProfile p)
        {
            if (p == null) return false;
            if (_s.ActiveClient != null && _s.ActiveClient.Id == p.Id) return true;
            if (_s.Connection == ConnectionState.Connecting)          // no question: Microsoft's window can lie right on top of it
            {
                _s.Toast(ToastKind.Info, "The sign-in to " + _s.ActiveClient.Name + " is still open. Finish or cancel it, then choose " + p.Name + ".");
                return false;
            }
            if (!_s.IsRunning)
            {
                List<string> asked;
                do
                {
                    asked = Uncopied();
                    string loses = WhatSwitchingLoses(asked.Count > 0);
                    if (asked.Count > 0) { if (!await LeavePasswordsAsync("Switch to " + p.Name + "?", loses, "Switch anyway")) return false; }
                    else if (loses != null && !await DialogLayer.ConfirmAsync("Switch to " + p.Name + "?", loses, "Switch client", false)) return false;
                }
                while (!_s.IsRunning && Uncopied().Except(asked).Any());     // a run ended behind the question: its new passwords need a question of their own
                ClientProfile now = _s.Clients.FirstOrDefault(c => c.Id == p.Id);       // the list may have been reloaded meanwhile
                if (now == null) { _s.Toast(ToastKind.Warning, p.Name + " is no longer in the client list."); return false; }
                if (_s.SetActiveClient(now)) return true;
            }
            _s.Toast(ToastKind.Info, "You can switch client when this run finishes.");
            return false;
        }

        /// Null = nothing worth a question: a finished run is in History, and signing in again is quick. "passwords" = there is a question anyway, about those.
        private string WhatSwitchingLoses(bool passwords)
        {
            if (_s.ActiveClient == null) return null;
            RunSession run = RunSession.Current;
            bool ran = _s.Draft.Step == 3 && run != null && (run.Stage == RunSession.Phase.Finished || run.Stage == RunSession.Phase.Interrupted);
            int people = ran ? 0 : _s.Draft.Users.Count;
            bool list = !ran && _s.Draft.HasList;
            if (!passwords && people == 0 && !list) return null;

            List<string> parts = new List<string>();
            string name = _s.ActiveClient.Name;
            if (_s.IsConnected) parts.Add("You're connected to " + name + (_s.Tenant != null && !string.IsNullOrEmpty(_s.Tenant.Account) ? " as " + _s.Tenant.Account : "") + ". Switching ends that connection.");
            if (ran) parts.Add("The results on screen are cleared. The run stays in History.");
            else if (people > 0) parts.Add(people == 1 ? "The person you selected is cleared." : "The " + people + " people you selected are cleared.");
            if (list) parts.Add("The pasted list that isn't added yet is cleared.");
            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }

        private void OnAddClient(object sender, RoutedEventArgs e) { AddClient(); }

        /// Opens the Clients page with a blank client in its editor.
        public void AddClient()
        {
            Go("clients");
            Views.ClientsPage page = (Views.ClientsPage)Page("clients");
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(page.AddClient));      // once it is on screen, so focus lands in the first field
        }

        // ------------------------------------------------------------ connection

        private async void OnConnectClick(object sender, RoutedEventArgs e)
        {
            if (_s.Connection == ConnectionState.Disconnected) await ConnectFlow.RunAsync();
            else ConnectFlow.Cancel();              // the results and their new passwords stay on screen
        }

        // ------------------------------------------------------------ new passwords

        /// Names of the people whose new password was neither copied nor saved to a file. The run step keeps count.
        private static List<string> Uncopied()
        {
            RunSession run = RunSession.Current;
            return run == null ? new List<string>() : run.Uncopied.Select(p => p.Name).ToList();
        }

        /// Names of the people whose new password was copied, but is in no file and no longer on the clipboard. Only the technician knows whether it was pasted.
        private static List<string> CopiedOnly()
        {
            RunSession run = RunSession.Current;
            return run == null ? new List<string>() : run.People.Where(p => p.HasPassword && p.IsCopied && !p.InFile).Select(p => p.Name).ToList();
        }

        /// The app can't show a new password again, so going back to copy it is always the default. Returns true to go on without it.
        private async Task<bool> LeavePasswordsAsync(string title, string more, string leaveText)
        {
            List<string> who = Uncopied();
            bool one = who.Count == 1;
            bool leave = await DialogLayer.ShowAsync(new DialogSpec
            {
                Title = title,
                Body = "You haven't copied the new " + (one ? "password for " : "passwords for ") + ReviewText.Join(who) + " yet. Once you leave the results, the app can't show "
                     + (one ? "it" : "them") + " again and you would have to reset " + (one ? "it" : "them") + " once more." + (more == null ? "" : "\n\n" + more),
                ConfirmText = leaveText, CancelText = "Go back and copy", Danger = true
            });
            if (!leave) Go("offboard");
            return leave;
        }

        // ------------------------------------------------------------ keyboard, closing

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || DialogLayer.IsOpen || Keyboard.Modifiers != ModifierKeys.Control) return;
            int n = e.Key >= Key.D1 && e.Key <= Key.D4 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad4 ? e.Key - Key.NumPad1 : -1;
            if (n >= 0) { e.Handled = true; Go(PageIds[n]); }
            else if (e.Key == Key.K) { e.Handled = true; OnSwitcherClick(this, null); }
        }

        /// True until the results are on screen, a moment longer than AppState.IsRunning.
        private static bool Running { get { return RunSession.Current != null && RunSession.Current.Stage == RunSession.Phase.Running; } }

        protected override void OnClosing(CancelEventArgs e)
        {
            // One question at a time. A run is decided before the pages' own Closing handlers (they skip a cancelled close);
            // everything else after them, so unsaved client edits are asked about first.
            bool running = Running;
            if (running) e.Cancel = true;
            base.OnClosing(e);
            if (!running)
            {
                if (e.Cancel) { _leave = false; return; }
                if (_leave || Uncopied().Count == 0 && CopiedOnly().Count == 0 && !SecretClipboard.Holds) return;
                e.Cancel = true;
            }
            AskBeforeClosing(false);
        }

        /// App.OnSessionEnding calls this after it refused a Windows sign-out or restart: brings the window forward and asks about what kept
        /// the app open. Windows is waiting for the app's answer at that moment, so nothing is shown inside the call itself.
        public void ExplainStay()
        {
            Dispatcher.BeginInvoke(new Action(delegate { BringForward(this); AskBeforeClosing(true); }));
        }

        /// Asks about the first thing that closing now would lose, if there still is one.
        private void AskBeforeClosing(bool signOut)
        {
            if (_asking) return;
            if (DialogLayer.IsOpen) { _whenFree = delegate { AskBeforeClosing(signOut); }; return; }      // that answer can change what there is to ask
            CloseFlyout(false);
            if (Running) AskAboutRun(signOut);
            else if (Uncopied().Count > 0) AskAboutPasswords(signOut);
            else if (SecretClipboard.Holds) AskAboutClipboard(signOut);
            else if (signOut && Views.ClientsPage.HasUnsavedEdits)
            {
                Go("clients");
                _s.Toast(ToastKind.Info, "Your changes to a client aren't saved yet. Save or discard them. " + SignOutNote(true));
            }
            else if (!signOut && CopiedOnly().Count > 0) AskAboutCopied();
        }

        private static string Paragraphs(params string[] parts) { return string.Join("\n\n", parts.Where(p => p != null)); }
        private static string SignOutNote(bool signOut) { return signOut ? "Windows wanted to sign out or restart, and the app stopped it. Try that again once the window is closed." : null; }

        /// The window never closes by itself after stopping: new passwords exist only on the results screen.
        private async void AskAboutRun(bool signOut)
        {
            RunSession run = RunSession.Current;
            bool stopping = _sinceStop != null, stuck = stopping && _sinceStop.Elapsed >= EndAfter;
            if (stopping && !stuck && !signOut)
            {
                _s.Toast(ToastKind.Info, "Stopping after the current step. You can close the window when it's done. If that takes longer than 2 minutes, close it again to end the run.");
                return;
            }
            DialogSpec q;
            if (stuck) q = new DialogSpec
            {
                Title = "End the run for " + run.Client + " now?",
                Body = Paragraphs("You asked the run to stop, but the current step is still going. It may be stuck.",
                    "If you end the run now, that step may or may not finish, and the rest is left undone." + (!_s.Draft.Actions.Contains(2) ? ""
                        : _s.Draft.Options.SavePasswordFile ? " Any new passwords are then only in the password file in the run folder."
                        : " Any new passwords from this run are lost, and you would have to reset them once more.") + " The results and History keep what is known.", SignOutNote(signOut)),
                ConfirmText = "End now", CancelText = "Keep waiting", Danger = true
            };
            else if (stopping) q = new DialogSpec
            {
                Title = "The run for " + run.Client + " is still stopping",
                Body = Paragraphs("The current step has to finish first. The results then show what was done: copy any new passwords, and close the window.",
                    "If that takes longer than 2 minutes, close the window to end the run.", SignOutNote(true)),
                ConfirmText = "OK"
            };
            else q = new DialogSpec
            {
                Title = "Stop the run for " + run.Client + "?",
                Body = Paragraphs("The run is still going, so the window can't close yet. If it closed now, new passwords you haven't seen yet would be lost.",
                    "If you stop, the current step finishes and the rest is left undone. The results then show what was done: copy any new passwords, and close the window.", SignOutNote(signOut)),
                ConfirmText = "Stop after the current step", CancelText = "Keep running", Danger = true
            };

            _asking = true;
            _runQuestion = q;
            bool yes = await DialogLayer.ShowAsync(q);
            _runQuestion = null;
            _asking = false;
            if (!yes || !Running || stopping && !stuck) return;
            _stopToClose = true;
            Go("offboard");
            if (stuck) _s.AbortRun(); else run.Stop();
        }

        private async void AskAboutPasswords(bool signOut)
        {
            _asking = true;
            string more = Paragraphs(SecretClipboard.Holds ? "Closing also takes the password you did copy off the clipboard, so paste that first." : null, SignOutNote(signOut));
            bool leave = await LeavePasswordsAsync("Close the app?", more == "" ? null : more, "Close anyway");
            _asking = false;
            if (leave) CloseAnyway();
        }

        /// The results promise a minute to paste a copied password, but the app can only clear the clipboard while it is open.
        private async void AskAboutClipboard(bool signOut)
        {
            List<string> copied = RunSession.Current == null ? new List<string>() : RunSession.Current.People.Where(p => p.IsCopied).Select(p => p.Name).ToList();
            bool many = copied.Count > 1;
            _asking = true;
            _clipboardQuestion = new DialogSpec
            {
                Title = "Close the app?",
                Body = Paragraphs((many ? "Your last copy of the new passwords" : copied.Count == 1 ? "The new password for " + copied[0] : "A new password") + " is still on the clipboard. Closing the app takes it off, and the app can't show "
                    + (many ? "them" : "it") + " again. Paste it where you need it first, then close the window.", SignOutNote(signOut)),
                ConfirmText = "Close anyway", CancelText = "Keep the app open", Danger = true
            };
            bool leave = await DialogLayer.ShowAsync(_clipboardQuestion);
            _clipboardQuestion = null;
            _asking = false;
            if (leave) CloseAnyway();
        }

        private async void AskAboutCopied()
        {
            List<string> who = CopiedOnly();
            bool one = who.Count == 1;
            _asking = true;
            bool leave = await DialogLayer.ShowAsync(new DialogSpec
            {
                Title = "Did you put the new " + (one ? "password" : "passwords") + " somewhere safe?",
                Body = "You copied the new " + (one ? "password for " : "passwords for ") + ReviewText.Join(who) + ". " + (one ? "It is" : "They are") + " no longer on the clipboard, and once the app is closed it can't show " + (one ? "it" : "them") + " again.",
                ConfirmText = "Yes, close the app", CancelText = "Go back", Danger = true
            });
            _asking = false;
            if (leave) CloseAnyway(); else Go("offboard");
        }

        private void CloseAnyway() { _leave = true; Close(); }

        private void OnClipboardCleared()
        {
            if (_clipboardQuestion == null) return;
            DialogLayer.Withdraw(_clipboardQuestion);
            _s.Toast(ToastKind.Info, "The password is no longer on the clipboard. Copy it again if you still need it, or close the window.");
        }

        private void RunStarted()
        {
            EndCopyNote();
            RunSession run = RunSession.Current;
            if (run == null) return;
            run.Updated += delegate { if (run.Stopping && _sinceStop == null && Running) { _sinceStop = Stopwatch.StartNew(); QueueRefresh(); } };
            run.Ended += delegate { RunEnded(run); };
        }

        private void RunEnded(RunSession run)
        {
            bool stopped = _sinceStop != null, wantedToClose = _stopToClose || _runQuestion != null;
            _sinceStop = null;
            _stopToClose = false;
            if (_runQuestion != null) DialogLayer.Withdraw(_runQuestion);       // it ended while the question was open
            DialogLayer.DismissNotes();                                         // "Stopping after the current step" would cover the Copy buttons
            if (!IsActive) Flash(this);
            if (!wantedToClose)
            {
                if (_page == "offboard") return;                                // the results are on screen
                ToastKind kind = run.HeadState == "success" || run.HeadState == "nothing" ? ToastKind.Success : ToastKind.Warning;
                string text = "The run for " + run.Client + " has ended. " + run.Headline + ". Look under Offboard for the results.";
                TellAboutEnd(kind, text);
                if (!IsActive) _whenBack = delegate { TellAboutEnd(kind, text); };
            }
            else if (run.Stage == RunSession.Phase.Interrupted) TellAboutEnd(ToastKind.Warning, "The run was cut off. Check the results before you close the window.");
            else if (stopped) TellAboutEnd(ToastKind.Info, "The run has stopped. Copy any new passwords before you close the window.");
            else TellAboutEnd(ToastKind.Info, "The run finished by itself. Check the results, then close the window.");
        }

        private void TellAboutEnd(ToastKind kind, string text) { _endNote = text; _s.Toast(kind, text); }

        /// The results are opened or gone, so the note about them has to go too.
        private void DropEndNote()
        {
            if (_endNote != null) DialogLayer.Dismiss(_endNote);
            _endNote = null;
            _whenBack = null;
        }
    }
}

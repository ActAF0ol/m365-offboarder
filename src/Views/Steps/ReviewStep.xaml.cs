using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views.Steps
{
    public class ReviewFact
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public string Tone { get; set; }         // "" | "none" (nothing there) | "danger"
    }

    public class ReviewWarning
    {
        public string Level { get; set; }
        public string Message { get; set; }
        public string Word { get { return ReviewText.Word(Level) + ": "; } }

        // Warnings of one level share one box, so a person with many of them still reads well.
        public bool First { get; set; }
        public bool Last { get; set; }
        public Thickness Gap { get { return new Thickness(0, First ? 8 : 0, 0, 0); } }
        public Thickness Pad { get { return new Thickness(12, First ? 9 : 4, 12, Last ? 9 : 4); } }
        public CornerRadius Corners { get { return new CornerRadius(First ? 6 : 0, First ? 6 : 0, Last ? 6 : 0, Last ? 6 : 0); } }
    }

    public class ReviewPerson
    {
        public DirectoryUser User { get; set; }
        public string Name { get; set; }
        public string Upn { get; set; }          // may break after "@" and "." so it is never cut off
        public string Job { get; set; }
        public string Initials { get; set; }
        public string Level { get; set; }        // worst warning, "" = ready
        public string LevelWord { get { return ReviewText.Word(Level); } }
        public List<ReviewWarning> Warnings { get; set; }
        public ReviewFact Mailbox { get; set; }
        public ReviewFact Groups { get; set; }
        public ReviewFact Licenses { get; set; }
        public ReviewFact Roles { get; set; }
        public ReviewFact Devices { get; set; }
        public List<List<ReviewFact>> Facts { get; set; }     // rows of four
        public List<int> BlockedSteps { get; set; }     // blocked only by these steps: changing them helps, removing the person is not needed
        public bool CanRemove { get; set; }      // not for the only person: Back does that
        public string RemoveText { get { return "Remove " + Name + " from this run"; } }
    }

    public class ReviewAction
    {
        public string Glyph { get; set; }        // no numbers: script v3 numbered the steps differently
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Quote { get; set; }
        public string Flag { get; set; }
        public bool Destructive { get; set; }
        public bool Strong { get; set; }
        public bool IsFirst { get; set; }
        public bool HasQuote { get { return !string.IsNullOrEmpty(Quote); } }
        public bool HasFlag { get { return !string.IsNullOrEmpty(Flag); } }
    }

    /// Exactly what one check was about: which people, steps and options, at which client, over which sign-in.
    /// Checking the box confirms one plan. The run compares it with the plan of that moment and starts only if nothing differs.
    internal sealed class RunPlan
    {
        private readonly object _session;        // every sign-in has its own engine, so signing out and in again makes a different plan
        private readonly string _what, _copies;

        private RunPlan(object session, string what, string copies) { _session = session; _what = what; _copies = copies; }

        public static RunPlan Now()
        {
            AppState s = AppState.Current;
            OffboardDraft d = s.Draft;
            List<string> what = new List<string> { s.ActiveClient == null ? "" : s.ActiveClient.Id, s.Tenant == null ? "" : s.Tenant.TenantId };
            what.AddRange(d.Users.Select(u => "person " + u.Id + " " + u.Upn));
            what.Add("steps " + string.Join(",", ActionCatalog.OrderFor(d.Actions)));
            what.Add(JsonUtil.Fingerprint(d.Options));
            string copies = d.Actions.Contains(Copies.Step) ? string.Join("\n", d.Users.Select(u => Decided(d, u))) : "";
            return new RunPlan(s.IsConnected ? s.Engine : null, string.Join("\n", what), copies);
        }

        private static string Decided(OffboardDraft d, DirectoryUser u)
        {
            CopyPlan c;
            return d.Copies.TryGetValue(u.Id, out c) ? JsonUtil.Fingerprint(c) : "";
        }

        /// Without a sign-in nothing is the same as anything.
        public bool Same(RunPlan other) { return SameCheck(other) && _copies == other._copies; }

        /// The same for the check of the people. What is decided about their OneDrives on the page itself doesn't make that one old.
        public bool SameCheck(RunPlan other) { return other != null && _session != null && ReferenceEquals(_session, other._session) && _what == other._what; }
    }

    /// Words shared by the review and run screens.
    internal static class ReviewText
    {
        public static string Word(string level) { return level == "block" ? "Blocked" : level == "danger" ? "Danger" : level == "warning" ? "Warning" : level == "info" ? "Note" : "Ready"; }
        public static int Rank(string level) { return level == "block" ? 0 : level == "danger" ? 1 : level == "warning" ? 2 : level == "info" ? 3 : 4; }
        public static string N(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }
        public static string People(int n) { return N(n, "person", "people"); }
        public static string Name(DirectoryUser u) { return string.IsNullOrEmpty(u.DisplayName) ? u.Upn : u.DisplayName; }

        /// The first few of a list that can be long: "a, b and 12 more".
        public static string Some(IList<string> names, int most)
        {
            return names.Count <= most ? Join(names) : string.Join(", ", names.Take(most)) + " and " + (names.Count - most) + " more";
        }

        /// "Priya Raman" for one, "2 people" for more.
        public static string Who(IList<DirectoryUser> users) { return users.Count == 1 ? Name(users[0]) : People(users.Count); }

        public static string Join(IList<string> names)
        {
            if (names.Count == 0) return "";
            if (names.Count == 1) return names[0];
            return string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        /// The engine reports Microsoft's part numbers. The common ones get the name the admin center uses; anything else stays as it is.
        private static readonly Dictionary<string, string> Products = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "SPB", "Microsoft 365 Business Premium" }, { "O365_BUSINESS_PREMIUM", "Microsoft 365 Business Standard" }, { "O365_BUSINESS_ESSENTIALS", "Microsoft 365 Business Basic" }, { "O365_BUSINESS", "Microsoft 365 Apps for business" },
            { "SPE_E3", "Microsoft 365 E3" }, { "SPE_E5", "Microsoft 365 E5" }, { "SPE_F1", "Microsoft 365 F3" }, { "STANDARDPACK", "Office 365 E1" }, { "ENTERPRISEPACK", "Office 365 E3" }, { "ENTERPRISEPREMIUM", "Office 365 E5" },
            { "EXCHANGESTANDARD", "Exchange Online (Plan 1)" }, { "EXCHANGEENTERPRISE", "Exchange Online (Plan 2)" }, { "AAD_PREMIUM", "Microsoft Entra ID P1" }, { "AAD_PREMIUM_P2", "Microsoft Entra ID P2" },
            { "INTUNE_A", "Microsoft Intune Plan 1" }, { "EMS", "Enterprise Mobility + Security E3" }, { "EMSPREMIUM", "Enterprise Mobility + Security E5" }, { "POWER_BI_PRO", "Power BI Pro" }, { "VISIOCLIENT", "Visio Plan 2" }, { "PROJECTPROFESSIONAL", "Project Plan 3" }
        };
        public static string License(string code) { string name; return code != null && Products.TryGetValue(code, out name) ? name : code; }

        public static string Breakable(string upn) { return (upn ?? "").Replace("@", "@\u200B").Replace(".", ".\u200B"); }

        public static void Announce(TextBlock region, string text)
        {
            region.Text = text;
            AutomationPeer peer = UIElementAutomationPeer.FromElement(region) ?? UIElementAutomationPeer.CreatePeerForElement(region);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    public partial class ReviewStep : UserControl, IStep, IFooterNote
    {
        private enum Mode { Loading, Failed, Offline, Empty, Ready }

        // The check stays good while it is about the same plan and recent. Static: the page may recreate this control.
        private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(60);        // the run reads everyone again anyway, and checking 150 people takes a while
        private static List<PreflightResult> _checked;
        private static RunPlan _checkedFor;
        private static DateTime _checkedAt;

        private const string AutoNote = "The check starts by itself once you're connected.";

        private Mode _mode = Mode.Loading;
        private int _ticket;                     // only the newest check may update the screen
        private RunPlan _asking;                 // what the check in progress is about
        private RunPlan _failedFor;              // what the last failed check was about
        private RunPlan _agreed;                 // what the box was checked for
        private bool _blocked, _fixSteps;
        private bool _listening, _queued;
        private string _status;                  // the sign-in progress shown last
        private ReviewPerson _firstRisk;
        private List<ReviewPerson> _people = new List<ReviewPerson>();
        private string _stepsShown;
        private bool _fixCopies;                 // the bar is about the OneDrive copy
        private bool _fixClient;                 // the archive of an earlier copy is gone from the client's settings
        private bool _finishing;                 // what this run was when it was last on screen: without people there is nothing to tell
        private FrameworkElement _held;          // stays where it is while the OneDrive section changes its height
        private double _heldAt;

        public event Action StateChanged;

        public ReviewStep()
        {
            InitializeComponent();
            Loaded += delegate { Listen(true); Changed(); };         // anything may have happened while another page was open
            Unloaded += delegate { Listen(false); };
            // Removing somebody moves the focus to the next Remove button: a key that is held down must not go through the whole list.
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.IsRepeat && (e.Key == Key.Enter || e.Key == Key.Space) && !(e.OriginalSource is TextBox)) e.Handled = true; };
            CopyCard.Changed += CopyChanged;
            CopyCard.Changing += Hold;
            CopyCard.SizeChanged += delegate { KeepHeld(); };
            Scroller.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e) { if (_held != null && e.ExtentHeightChange == 0 && e.VerticalChange != 0) Hold(); };
        }

        private void Listen(bool on)
        {
            if (on == _listening) return;
            _listening = on;
            AppState.Current.PropertyChanged -= App_PropertyChanged;
            Draft.PropertyChanged -= Draft_PropertyChanged;
            Draft.Users.CollectionChanged -= Draft_ListChanged;
            Draft.Actions.CollectionChanged -= Draft_ListChanged;
            if (!on) return;
            AppState.Current.PropertyChanged += App_PropertyChanged;
            Draft.PropertyChanged += Draft_PropertyChanged;
            Draft.Users.CollectionChanged += Draft_ListChanged;
            Draft.Actions.CollectionChanged += Draft_ListChanged;
        }

        private static OffboardDraft Draft { get { return AppState.Current.Draft; } }
        private static string ClientName { get { return AppState.Current.ActiveClient == null ? "this client" : AppState.Current.ActiveClient.Name; } }

        // ---------------------------------------------------------------- IStep

        public string PrimaryText { get { return Draft.Users.Count == 0 ? null : !Finishing ? "Offboard " + ReviewText.Who(Draft.Users) : Draft.Users.Count == 1 ? "Check the copy and finish" : "Check " + Draft.Users.Count + " copies and finish"; } }
        public bool PrimaryIsDanger { get { return true; } }
        public bool CanContinue { get { return _mode == Mode.Ready && !_blocked && Confirm.IsChecked == true && _agreed != null && AppState.Current.IsConnected; } }
        public bool CanGoBack { get { return true; } }
        public string FooterNote
        {
            get
            {
                if (_mode == Mode.Loading) return "You can confirm when the check is done.";
                if (_mode != Mode.Ready || _blocked) return null;              // the bar above says what to do
                if (Confirm.IsChecked == true && Finishing) return "This checks and finishes " + TheCopies(ReviewText.Who(Draft.Users)) + " at " + ClientName + ".";
                return Confirm.IsChecked == true ? "This changes " + ReviewText.Who(Draft.Users) + " at " + ClientName + "." : "Check the box above to continue.";
            }
        }

        public void OnEnter()
        {
            RunSession.Confirm(null);
            Confirm.IsChecked = false;           // coming back here means looking again, so it is confirmed again every time
            Scroller.ScrollToTop();
            if (Draft.Users.Count == 0) ShowEmpty();
            else if (!AppState.Current.IsConnected) ShowOffline();
            else if (Holds() && DateTime.UtcNow - _checkedAt < MaxAge) ShowReady(false);
            else Check();
        }

        public Task<bool> OnPrimaryAsync()
        {
            if (!CanContinue) return Task.FromResult(false);
            bool same = Holds() && _agreed.Same(RunPlan.Now());
            if (same && CopyCard.Problem != null) { ShowBar(); return Task.FromResult(false); }
            if (!same || DateTime.UtcNow - _checkedAt >= MaxAge)
            {
                AppState.Current.Toast(ToastKind.Info, (same ? "This check is more than an hour old" : "Something changed since this check") + ", so it is running again. Look it over once more.");
                Check();
                return Task.FromResult(false);
            }
            CopyCard.Stop();                     // now: a stop on the way to the next page could reach the run
            RunSession.Confirm(_agreed);         // the run step starts exactly one run, and only if this is still the plan at that moment
            return Task.FromResult(true);
        }

        private void Notify() { Action h = StateChanged; if (h != null) h(); }

        // ---------------------------------------------------------------- the check

        /// True while the last check is about exactly what would run now.
        private static bool Holds()
        {
            return Draft.Preflight != null && ReferenceEquals(Draft.Preflight, _checked) && _checkedFor != null && _checkedFor.SameCheck(RunPlan.Now());
        }

        private static void Remember(List<PreflightResult> list, RunPlan plan, DateTime at) { _checked = list; _checkedFor = plan; _checkedAt = at; Draft.Preflight = list; }

        /// Whatever a check in progress still brings is no longer wanted. The engine does one thing at a time, so it has to stop, or the next search waits for it.
        private void DropCheck()
        {
            _ticket++;
            if (_asking == null) return;
            _asking = null;
            IEngineClient engine = AppState.Current.Engine;
            try { if (engine != null) engine.Cancel(); } catch (Exception) { }      // the connection is gone: nothing left to stop
        }

        private async void Check()
        {
            RunPlan plan = RunPlan.Now();
            Confirm.IsChecked = false;
            if (_asking != null && _asking.SameCheck(plan)) { Show(Mode.Loading); return; }     // that check is still going
            CopyCard.Stop();
            if (!plan.SameCheck(_checkedFor) || DateTime.UtcNow - _checkedAt >= MaxAge) Draft.CopyChecks.Clear();      // what was found out about the OneDrives is as old
            DropCheck();
            int ticket = ++_ticket;
            _finishing = Finishing;
            _asking = plan;
            List<DirectoryUser> users = Draft.Users.ToList();
            ShowLoading(users);
            string error = null;
            List<PreflightResult> result = null;
            try
            {
                Action<StatusEvent> progress = delegate(StatusEvent e)
                {
                    if (ticket != _ticket || e == null) return;
                    if (!string.IsNullOrEmpty(e.Message)) LoadingStatus.Text = e.Message;
                    if (e.Percent > 0) { LoadingBar.IsIndeterminate = false; Motion.To(LoadingBar, ProgressBar.ValueProperty, Math.Min(100, e.Percent)); }
                };
                result = await AppState.Current.Engine.PreflightAsync(users, ActionCatalog.OrderFor(Draft.Actions), Draft.Options, progress);
                if (result == null) error = "The check came back empty.";
            }
            catch (Exception ex) { error = ex.Message; }

            if (ticket != _ticket) return;
            _asking = null;
            if (!plan.SameCheck(RunPlan.Now())) { Follow(); return; }            // what came back is about something else by now
            if (error != null) { _failedFor = plan; ShowFailed(error); return; }
            Remember(result, plan, DateTime.UtcNow);
            ShowReady(true);
        }

        // ---------------------------------------------------------------- following what happens elsewhere

        private void App_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(delegate { App_PropertyChanged(sender, e); })); return; }
            if (e.PropertyName == "ConnectionStatus" && _mode == Mode.Offline && AppState.Current.Connection == ConnectionState.Connecting) MessageNote.Text = _status = AppState.Current.ConnectionStatus;
            if (e.PropertyName == "Connection" || e.PropertyName == "Tenant" || e.PropertyName == "ActiveClient") Changed();
        }

        private void Draft_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Step" && Draft.Step != 2) { DropCheck(); CopyCard.Stop(); }
            if (e.PropertyName == "Options" || e.PropertyName == "Preflight") Changed();
        }
        private void Draft_ListChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { Changed(); }

        /// Takes back a confirmation that no longer fits, at once. The screen follows when the change is complete: a reset, for example, is many small ones.
        private void Changed()
        {
            if (Confirm.IsChecked == true && (_agreed == null || !_agreed.Same(RunPlan.Now()))) Confirm.IsChecked = false;
            if (_queued) return;
            _queued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { _queued = false; if (IsLoaded) Follow(); }));
        }

        /// Makes this screen fit the state of the app. Does nothing if it already does.
        private void Follow()
        {
            if (Draft.Step != 2) return;                                    // OnEnter looks again
            RunPlan now = RunPlan.Now();
            ConnectionState link = AppState.Current.Connection;
            if (Draft.Users.Count == 0) { if (_mode != Mode.Empty) ShowEmpty(); }
            else if (link != ConnectionState.Connected)
            {
                if (_mode != Mode.Offline) { ShowOffline(); return; }
                MessageButton.IsEnabled = link == ConnectionState.Disconnected;
                if (link == ConnectionState.Disconnected && MessageNote.Text == _status) MessageNote.Text = AutoNote;     // the sign-in was cancelled
            }
            else if (_asking != null && _asking.SameCheck(now)) return;
            else if (_mode == Mode.Ready && Holds()) ShowBar();             // an earlier copy can have been checked or removed in History
            else if (_mode == Mode.Failed && now.SameCheck(_failedFor)) return;
            else Check();
        }

        // ---------------------------------------------------------------- screens

        private void Show(Mode mode)
        {
            _mode = mode;
            LoadingView.Visibility = mode == Mode.Loading ? Visibility.Visible : Visibility.Collapsed;
            ReadyView.Visibility = mode == Mode.Ready ? Visibility.Visible : Visibility.Collapsed;
            ConfirmBar.Visibility = ReadyView.Visibility;
            MessageView.Visibility = mode == Mode.Failed || mode == Mode.Offline || mode == Mode.Empty ? Visibility.Visible : Visibility.Collapsed;
            LoadingBar.IsIndeterminate = mode == Mode.Loading;
            Notify();
        }

        private void ShowLoading(List<DirectoryUser> users)
        {
            LoadingTitle.Text = "Checking " + ReviewText.Who(users);
            LoadingStatus.Text = "Reading mailboxes, groups, licenses and roles at " + ClientName;
            LoadingBar.BeginAnimation(ProgressBar.ValueProperty, null);
            LoadingBar.Value = 0;
            LoadingPeople.ItemsSource = users.Take(4).ToList();
            Show(Mode.Loading);
            ReviewText.Announce(Announcer, LoadingTitle.Text);
        }

        private void ShowMessage(Mode mode, string title, string body, string note, string button)
        {
            DropCheck();
            CopyCard.Stop();
            Confirm.IsChecked = false;
            MessageTitle.Text = title;
            MessageBody.Text = body;
            MessageNote.Text = note;
            MessageButton.Content = button;
            MessageButton.IsEnabled = true;
            Show(mode);
            Motion.Enter(MessageView);
            ReviewText.Announce(Announcer, title + ". " + body);
        }

        private void ShowFailed(string error)
        {
            string who = Draft.Users.Count == 1 ? ReviewText.Name(Draft.Users[0]) : "these people";
            ShowMessage(Mode.Failed, "Couldn't check " + who, error, _finishing ? "This check changed nothing. Try again." : "Nothing has been changed. Try again, or go back and look at the people you picked.", "Try again");
        }

        private void ShowOffline()
        {
            ShowMessage(Mode.Offline, "Connect to " + ClientName, "The app isn't connected to this client's Microsoft 365, so it can't check anything yet.",
                AutoNote, "Connect");
            MessageButton.IsEnabled = AppState.Current.Connection == ConnectionState.Disconnected;
        }

        private void ShowEmpty()
        {
            if (_finishing) { ShowMessage(Mode.Empty, "No copy left to finish", "Everyone has been removed from this run, and it changed nothing.", "", "Choose people"); return; }
            ShowMessage(Mode.Empty, "Nobody left to offboard", "Everyone has been removed from this run. Nothing has been changed.", "", "Choose people");
        }

        private async void Message_Click(object sender, RoutedEventArgs e)
        {
            if (_mode == Mode.Failed) Check();
            else if (_mode == Mode.Empty) Draft.Step = 0;
            else if (_mode == Mode.Offline)
            {
                MessageButton.IsEnabled = false;
                string error = null;
                try { await AppState.Current.ConnectAsync(); }
                catch (Exception ex) { error = ex.Message; }
                if (_mode != Mode.Offline || AppState.Current.IsConnected) return;
                MessageButton.IsEnabled = AppState.Current.Connection == ConnectionState.Disconnected;
                MessageNote.Text = error ?? AutoNote;
                if (error != null) ReviewText.Announce(Announcer, error);
            }
        }

        private void ShowReady(bool animate)
        {
            DropCheck();
            List<DirectoryUser> users = Draft.Users.ToList();
            List<PreflightResult> facts = users.Select(FindResult).ToList();
            List<ReviewPerson> people = users.Select((u, i) => BuildPerson(u, facts[i])).OrderBy(p => ReviewText.Rank(p.Level)).ToList();
            foreach (ReviewPerson p in people) p.CanRemove = people.Count > 1;
            bool table = people.Count > 3;
            _people = people;
            _finishing = Finishing;

            string who = ReviewText.Who(users);
            ReadyTitle.Text = !Finishing ? "Check this before anything changes" : users.Count == 1 ? "Finish the OneDrive copy" : "Finish the OneDrive copies";
            ReadySummary.Text = who + " at " + ClientName + ". " + Summary(people) + (Copying && !Finishing ? " The OneDrive copy has its own check below." : "");
            Cards.ItemsSource = table ? null : people;
            Rows.ItemsSource = table ? people : null;
            Table.Visibility = table ? Visibility.Visible : Visibility.Collapsed;

            CopyCard.Show(Copying ? users : null, animate);
            _stepsShown = null;
            List<ReviewAction> steps = ShowSteps();
            RecordsNote.Text = "Before anyone is changed, their groups, roles, licenses, addresses and forwarding are saved to a snapshot file on this computer." + SharePointNote();
            ShowBar();
            ShowConfirm();
            ShowRisk(people, steps);
            ShowPermissions();
            ShowNotFound();

            Show(Mode.Ready);
            if (animate) Motion.Enter(ReadyView);
            ReviewText.Announce(Announcer, "Check finished. " + ReadySummary.Text + (_blocked ? " " + BlockedText.Text : ""));
        }

        private void ShowConfirm()
        {
            List<DirectoryUser> users = Draft.Users.ToList(), without = users.Where(u => Behind(u) > 0).ToList();
            string who = ReviewText.Who(users);
            ConfirmText.Text = (Finishing ? "I've checked that " + TheCopies(users.Count == 1 ? who : "these " + who) + " at " + ClientName + " should be finished now" : RunWords.Confirm(who, users.Count > 1, ClientName, Draft.Actions.Contains(1)))
                + (without.Count == 0 ? "" : users.Count == 1 ? (Finishing ? ", " : ", and that the OneDrive copy is finished ") + "without " + CopyRow.TheMissing(Behind(users[0]))
                    : ", and that " + (without.Count > 3 ? without.Count + " of the copies are finished without the files that are missing" : ReviewText.Join(without.Select(u => ReviewText.Name(u) + "'s copy is finished without " + RunWords.Left(Behind(u))).ToList())));
            AutomationProperties.SetName(Confirm, ConfirmText.Text);
        }

        private List<ReviewAction> ShowSteps()
        {
            List<DirectoryUser> users = Draft.Users.ToList();
            List<ReviewAction> steps = BuildActions(users, users.Select(FindResult).Where(f => f != null).ToList(), _people);
            string shown = string.Join("\n", steps.Select(s => s.Title + s.Detail + s.Quote + s.Flag));
            if (shown == _stepsShown) return steps;
            _stepsShown = shown;
            StepsTitle.Text = steps.Count == 0 ? "No steps chosen" : "What will happen";
            StepsNote.Text = steps.Count == 0 ? "Go back and choose at least one step."
                : ReviewText.N(steps.Count, "step", "steps") + ", in this order" + (users.Count == 1 ? "." : !Copying || ActionCatalog.OrderFor(Draft.Actions).First() == Copies.Step ? ", for one person after the other."
                    : ". Everybody goes through the steps before the OneDrive copy first. Then the copies follow, one person after the other.");
            Steps.ItemsSource = steps;
            return steps;
        }

        /// The box to confirm, or what has to be done first.
        private void ShowBar()
        {
            List<ReviewPerson> blocked = _people.Where(p => p.Level == "block" && p.BlockedSteps.Count == 0).ToList();
            List<int> stuck = _people.SelectMany(p => p.BlockedSteps).Distinct().ToList();
            // Steps that can't work as they are stop the run just like a blocked person does. That is fixed on the Steps page.
            // Without its archive an earlier copy can't be checked. Leaving that step out would take the licenses all the same.
            _fixClient = blocked.Count == 0 && Draft.Actions.Contains(Copies.Step) && !Copying && Draft.Users.Any(u => CopyOf(u).Earlier != null);
            string missing = _fixClient ? ClientName + " has no archive in its settings, so " + (Draft.Users.Count == 1 ? "this copy" : "an earlier copy") + " can't be checked. Enter the library's address there to go on. The licenses stay until then."
                : Draft.Actions.Count == 0 ? "No steps are chosen." : Draft.Actions.Contains(15) && string.IsNullOrWhiteSpace(Draft.Options.ForwardTo) ? "Forward email has no address. Enter one, or leave that step out."
                : Draft.Actions.Contains(Copies.Step) && !Copying ? ActionCatalog.Get(Copies.Step).Title + " needs an archive, and " + ClientName + " has none. Leave that step out."
                : stuck.Count == 0 ? AppState.Current.LicensesWait : ReviewText.Join(stuck.Select(a => ActionCatalog.Get(a).Title).ToList()) + " can't run with these settings. Change them, or leave " + (stuck.Count == 1 ? "that step" : "those steps") + " out.";
            string copy = blocked.Count > 0 || missing != null ? null : CopyCard.Problem;
            _blocked = blocked.Count > 0 || missing != null || copy != null;
            _fixSteps = blocked.Count == 0;
            _fixCopies = copy != null;
            if (_blocked) Confirm.IsChecked = false;
            ConfirmPanel.Visibility = _blocked ? Visibility.Collapsed : Visibility.Visible;
            BlockedPanel.Visibility = _blocked ? Visibility.Visible : Visibility.Collapsed;
            bool waits = _fixCopies && CopyCard.IsWaiting;                 // nothing is wrong yet
            BlockedIcon.Text = waits ? "\uE946" : "\uE733";
            BlockedIcon.SetResourceReference(TextBlock.ForegroundProperty, waits ? "Ink3" : "Danger");
            BlockedButton.Content = _fixCopies ? "Show it" : _fixClient ? "Go to Clients" : _fixSteps ? "Change the steps" : "Remove " + (blocked.Count == 1 ? blocked[0].Name : blocked.Count + " blocked people");
            AutomationProperties.SetName(BlockedButton, _fixCopies ? "Show it in the OneDrive copy section" : (string)BlockedButton.Content);
            string names = blocked.Count == 1 ? blocked[0].Name : blocked.Count < 4 ? ReviewText.Join(blocked.Select(b => b.Name).ToList()) : blocked.Count + " people";
            BlockedText.Text = blocked.Count == 0 ? copy ?? missing
                : (Finishing ? "The " + (blocked.Count == 1 ? "copy" : "copies") + " of " + names + " can't be finished." : names + " can't be offboarded.") + " Remove " + (blocked.Count == 1 ? "this person" : "them") + " to continue.";
            Notify();
        }

        // ---------------------------------------------------------------- the OneDrive copy (Controls/CopyPanel)

        /// The step is chosen, and the client has an archive for it.
        private static bool Copying { get { return Draft.Actions.Contains(Copies.Step) && Copies.Has(AppState.Current.ActiveClient); } }

        /// This run only checks and finishes copies that an earlier run started. Nobody is offboarded again, and a lot has changed already.
        private static bool Finishing { get { return Draft.Actions.Contains(Copies.Step) && Draft.Users.Count > 0 && Draft.Users.All(u => CopyOf(u).Earlier != null) && Draft.Actions.All(a => a == 5 || a == 12 || a == 13 || a == Copies.Step); } }
        private static string TheCopies(string of) { return (Draft.Users.Count == 1 ? "the copy of " : "the copies of ") + of; }

        private static CopyPlan CopyOf(DirectoryUser u) { CopyPlan c; return Draft.Copies.TryGetValue(u.Id, out c) && c != null ? c : new CopyPlan(); }
        /// How many missing files and folders the technician finishes without.
        private static int Behind(DirectoryUser u) { return Copied(u) && CopyOf(u).Earlier != null ? CopyOf(u).LeaveBehind : 0; }
        private static bool Copied(DirectoryUser u) { return Draft.Actions.Contains(Copies.Step) && (CopyOf(u).Earlier != null || Copying && !CopyOf(u).LeaveOut); }

        private void CopyChanged()
        {
            if (_mode != Mode.Ready) return;
            if (Confirm.IsChecked == true && (_agreed == null || !_agreed.Same(RunPlan.Now()))) Confirm.IsChecked = false;
            if (!Holds()) { Changed(); return; }
            ShowConfirm();
            ShowSteps();
            ShowBar();
        }

        private double Top(FrameworkElement e) { return e.TransformToAncestor(Scroller).Transform(new Point(0, 0)).Y; }

        /// An answer can make rows higher that are above what the technician looks at or types in. This remembers where that is, right before it happens.
        private void Hold()
        {
            _held = null;
            if (!IsVisible || _mode != Mode.Ready) return;
            FrameworkElement on = Keyboard.FocusedElement as FrameworkElement;
            if (on != null && CopyCard.IsAncestorOf(on) && Top(on) >= 0 && Top(on) < Scroller.ViewportHeight) _held = on;
            else if (Top(CopyCard) < 0) _held = CopyCard.Lines.FirstOrDefault(r => Top(r) >= 0) ?? StepsTitle;
            if (_held != null) _heldAt = Top(_held);
        }

        private void KeepHeld()
        {
            if (_held == null || !Scroller.IsAncestorOf(_held)) return;
            double moved = Top(_held) - _heldAt;
            if (Math.Abs(moved) > 0.5) Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + moved);
        }

        /// Right above the box, so that nobody can confirm without having had the worst in view.
        private void ShowRisk(List<ReviewPerson> people, List<ReviewAction> steps)
        {
            bool danger = people.Any(p => p.Level == "danger");
            string level = danger ? "danger" : "warning", word = danger ? "danger warning" : "warning";
            List<ReviewPerson> hit = people.Where(p => p.Level == level).ToList();
            int own = hit.Count == 1 ? hit[0].Warnings.Count(w => w.Level == level) : 0, final = steps.Count(a => a.Destructive);
            List<string> parts = new List<string>();
            if (hit.Count == 1) parts.Add(hit[0].Name + " has " + (own == 1 ? "a " + word : own + " " + word + "s") + ".");
            else if (hit.Count > 1) parts.Add(hit.Count + " people have a " + word + ".");
            if (final > 0) parts.Add(ReviewText.N(final, "step", "steps") + " can't be undone.");

            _firstRisk = hit.FirstOrDefault();
            RiskText.Text = string.Join(" ", parts);
            RiskIcon.Text = hit.Count > 0 ? "\uE7BA" : "\uE946";
            RiskIcon.SetResourceReference(TextBlock.ForegroundProperty, hit.Count == 0 ? "Ink3" : danger ? "Danger" : "Warning");
            RiskLink.Content = hit.Count > 1 ? "Show the first one" : own > 1 ? "Show them" : "Show it";
            AutomationProperties.SetName(RiskLink, "Show the first " + word);
            RiskLink.Visibility = hit.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            RiskRow.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetHelpText(Confirm, RiskText.Text);
        }

        private void Risk_Click(object sender, RoutedEventArgs e)
        {
            ItemsControl list = Table.Visibility == Visibility.Visible ? Rows : Cards;
            FrameworkElement row = _firstRisk == null ? null : list.ItemContainerGenerator.ContainerFromItem(_firstRisk) as FrameworkElement;
            if (row == null) return;
            Scroller.ScrollToVerticalOffset(Math.Max(0, Scroller.VerticalOffset + row.TransformToAncestor(Scroller).Transform(new Point(0, 0)).Y - 12));
            ReviewWarning first = _firstRisk.Warnings[0];
            ReviewText.Announce(Announcer, _firstRisk.Name + ". " + first.Word + first.Message);
        }

        /// The same words as the note on the People step.
        private void ShowPermissions()
        {
            TenantInfo t = AppState.Current.Tenant;
            bool missing = t != null && t.MissingPermissions != null && t.MissingPermissions.Count > 0;
            PermissionNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
            if (missing) PermissionText.Text = PeopleStep.Missing(AppState.Current.ActiveClient, t);
        }

        /// Somebody on the technician's list whom the tenant doesn't know is not in this run, and that is easy to forget.
        private void ShowNotFound()
        {
            List<string> lost = Draft.NotFound.ToList();
            NotFoundNote.Visibility = lost.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (lost.Count == 0) return;
            NotFoundTitle.Text = ReviewText.N(lost.Count, "address", "addresses") + " from your list " + (lost.Count == 1 ? "isn't" : "aren't") + " in this run";
            NotFoundText.Text = "Nobody at " + ClientName + " has " + ReviewText.Breakable(ReviewText.Some(lost, 8)) + ". If someone there is leaving too, go back to People and add them.";
        }

        private void NotFound_Click(object sender, RoutedEventArgs e) { Draft.NotFound.Clear(); ShowNotFound(); }

        private static string Summary(List<ReviewPerson> people)
        {
            string yet = Finishing ? " Nothing is changed before you start." : " Nothing has changed yet.", not = Finishing ? "can't be finished" : "can't be offboarded";
            int block = people.Count(p => p.Level == "block"), danger = people.Count(p => p.Level == "danger"), warn = people.Count(p => p.Level == "warning");
            if (block + danger + warn == 0) return "No problems found." + yet;
            if (block > 0 && people.All(p => p.Level != "block" || p.BlockedSteps.Count > 0)) return "A step needs changing first." + yet;
            if (people.Count == 1) return block > 0 ? (Finishing ? "This copy " : "This person ") + not + "." : "Read the " + (people[0].Warnings.Count == 1 ? "warning" : "warnings") + " below." + yet;
            List<string> parts = new List<string>();
            if (block > 0) parts.Add(block + " " + not);
            if (danger > 0) parts.Add(danger + (danger == 1 ? " has" : " have") + " a danger warning");
            if (warn > 0) parts.Add(warn + (warn == 1 ? " has" : " have") + " a warning");
            int ready = people.Count - block - danger - warn;
            if (ready > 0) parts.Add(ready + (ready == 1 ? " is" : " are") + " ready");
            return ReviewText.Join(parts) + "." + yet;
        }

        private static string SharePointNote()
        {
            SharePointSettings sp = Draft.Options.SharePoint;
            return sp != null && sp.Enabled ? " When the run is done, each person's status file is also uploaded to SharePoint" + (string.IsNullOrEmpty(sp.Library) ? "." : " (" + sp.Library + ").") : "";
        }

        // ---------------------------------------------------------------- people

        private static PreflightResult FindResult(DirectoryUser u)
        {
            return Draft.Preflight.FirstOrDefault(p => p != null && p.UserId == u.Id) ?? Draft.Preflight.FirstOrDefault(p => p != null && string.Equals(p.Upn, u.Upn, StringComparison.OrdinalIgnoreCase));
        }

        private static ReviewFact Fact(string label, string value, bool some, bool danger = false) { return new ReviewFact { Label = label, Value = value, Tone = danger ? "danger" : some ? "" : "none" }; }
        private static ReviewFact Count(string label, int n, bool unread) { return Fact(label, n == 0 ? None(unread) : n.ToString(), n > 0); }
        private static string None(bool unread) { return unread ? "Not read" : "None"; }

        /// The engine reports 0 with a warning about the step when it could not read something. Then "None" would be a claim nobody checked.
        private static bool Unread(PreflightResult r, int action)
        {
            return r.Warnings != null && r.Warnings.Any(w => w != null && w.ActionId == action && ReviewText.Rank(w.Level) <= 2
                && !(action == 6 && (w.Message ?? "").Contains("eligible")));       // that one is about roles the person could activate; the active ones were read
        }

        /// The engine's check doesn't know what is decided about the copy, so it also says what happens when it is left out. An earlier copy can't be left out.
        private static string Fitting(DirectoryUser u, string message)
        {
            if (CopyOf(u).Earlier == null) return message;
            message = Regex.Replace(message ?? "", " If you leave the OneDrive out,[^.]*\\.", "");
            CopyCheck looked;
            return CopyRow.Missing(CopyOf(u), Draft.CopyChecks.TryGetValue(u.Id, out looked) ? looked : null) > 0 ? message.Replace("every file of the OneDrive is in the archive", "the OneDrive copy is finished") : message;
        }

        /// A synced person's mailbox must keep its license. The engine says so in its warning about step 13.
        private static bool KeepsLicenses(PreflightResult r) { return r.Warnings != null && r.Warnings.Any(w => w != null && w.ActionId == 13 && (w.Message ?? "").Contains("keeps the licenses")); }

        private static ReviewPerson BuildPerson(DirectoryUser u, PreflightResult r)
        {
            List<PreflightWarning> found = r == null
                ? new List<PreflightWarning> { new PreflightWarning { Level = "block", Message = "The check returned nothing for this person, so it isn't safe to change the account." } }
                : r.Warnings ?? new List<PreflightWarning>();
            if (r == null) r = new PreflightResult();
            bool blank = found.Any(w => w != null && w.Level == "block" && w.ActionId == 0) && (string.IsNullOrEmpty(r.MailboxType) || r.MailboxType == "None") && r.GroupCount + r.AppCount + r.AliasCount == 0 && (r.Licenses == null || r.Licenses.Count == 0);
            List<string> licenses = (r.Licenses ?? new List<string>()).Select(ReviewText.License).ToList(), roles = r.AdminRoles ?? new List<string>();

            ReviewPerson p = new ReviewPerson
            {
                User = u, Name = ReviewText.Name(u), Upn = ReviewText.Breakable(u.Upn), Initials = u.Initials, Job = string.IsNullOrEmpty(u.Subtitle) ? "" : "   " + u.Subtitle,
                Warnings = found.Where(w => w != null).OrderBy(w => ReviewText.Rank(w.Level)).Select(w => new ReviewWarning { Level = w.Level, Message = Fitting(u, w.Message) }).ToList(),
                Mailbox = Fact("Mailbox", blank ? None(true) : MailboxText(r), !string.IsNullOrEmpty(r.MailboxType) && r.MailboxType != "None"),
                Groups = Fact("Groups", r.GroupCount + r.OwnedGroupCount == 0 ? None(blank || Unread(r, 5)) : r.GroupCount + (r.OwnedGroupCount > 0 ? ", owns " + r.OwnedGroupCount : ""), r.GroupCount + r.OwnedGroupCount > 0),
                Licenses = Fact("Licenses", licenses.Count == 0 ? None(blank || Unread(r, 13)) : string.Join(", ", licenses), licenses.Count > 0),
                Roles = Fact("Admin roles", roles.Count > 0 ? string.Join(", ", roles) : blank || Unread(r, 6) ? None(true) : "None found", roles.Count > 0, roles.Count > 0),     // roles held through a group can't be seen
                Devices = Count("Mobile devices", r.DeviceCount, blank || Unread(r, 10)),
                BlockedSteps = found.Any(w => w != null && w.Level == "block" && w.ActionId == 0) ? new List<int>() : found.Where(w => w != null && w.Level == "block").Select(w => w.ActionId).Distinct().ToList()
            };
            for (int i = 0; i < p.Warnings.Count; i++)
            {
                p.Warnings[i].First = i == 0 || p.Warnings[i - 1].Level != p.Warnings[i].Level;
                p.Warnings[i].Last = i == p.Warnings.Count - 1 || p.Warnings[i + 1].Level != p.Warnings[i].Level;
            }
            p.Level = p.Warnings.Count == 0 || p.Warnings[0].Level == "info" ? "" : p.Warnings[0].Level;
            p.Facts = new List<List<ReviewFact>> { new List<ReviewFact> { p.Mailbox, p.Licenses, p.Roles, p.Groups }, new List<ReviewFact> { p.Devices, Count("Email aliases", r.AliasCount, blank), Count("Inbox rules", r.InboxRuleCount, blank || Unread(r, 11)), Count("App assignments", r.AppCount, blank || Unread(r, 7)) } };
            return p;
        }

        private static string MailboxText(PreflightResult r)
        {
            if (string.IsNullOrEmpty(r.MailboxType) || r.MailboxType == "None") return "None";
            string type = r.MailboxType == "UserMailbox" ? "User" : r.MailboxType == "SharedMailbox" ? "Shared" : Regex.Replace(r.MailboxType, "Mailbox$", "");
            return type + (r.MailboxSizeGb > 0 ? ", " + (r.MailboxSizeGb < 0.1 ? "under 0.1" : r.MailboxSizeGb.ToString("0.#")) + " GB" : "");
        }

        // ---------------------------------------------------------------- steps, with this run's values

        private static List<ReviewAction> BuildActions(List<DirectoryUser> users, List<PreflightResult> facts, List<ReviewPerson> people)
        {
            List<ReviewAction> list = new List<ReviewAction>();
            RunOptions o = Draft.Options;
            bool one = users.Count == 1;
            foreach (int id in ActionCatalog.OrderFor(Draft.Actions))
            {
                ActionDef def = ActionCatalog.Get(id);
                ReviewAction a = new ReviewAction { Glyph = def.Glyph, Title = def.Title, Detail = def.Description, Destructive = def.Destructive, IsFirst = list.Count == 0 };
                int n;
                switch (id)
                {
                    case 2:
                        a.Detail = "A random 16-character password replaces the current one. You see it on the next screen" + (o.SavePasswordFile ? ", and it is saved to a password file in the run folder." : ". It isn't stored anywhere.");
                        break;
                    case 3:
                        a.Detail = string.IsNullOrWhiteSpace(o.OfficeValue) ? "The office field is cleared." : "The office field becomes \"" + o.OfficeValue + "\".";
                        break;
                    case 5:
                        a.Detail = RunWords.Groups(facts.Sum(f => f.GroupCount), facts.Sum(f => f.OwnedGroupCount));
                        break;
                    case 6:
                        List<string> admins = users.Select(u => new { User = u, Fact = facts.FirstOrDefault(f => f.UserId == u.Id) }).Where(x => x.Fact != null && x.Fact.AdminRoles != null && x.Fact.AdminRoles.Count > 0)
                            .Select(x => one ? string.Join(", ", x.Fact.AdminRoles) : ReviewText.Name(x.User) + " (" + string.Join(", ", x.Fact.AdminRoles) + ")").ToList();
                        a.Detail = admins.Count == 0 ? "No active admin roles found, so there is nothing to do." : "Taken away: " + string.Join("; ", admins) + ".";
                        break;
                    case 7:
                        n = facts.Sum(f => f.AppCount);
                        a.Detail = n == 0 ? "No apps are assigned directly, so there is nothing to do." : ReviewText.N(n, "enterprise app assignment is", "enterprise app assignments are") + " removed.";
                        break;
                    case 9:
                        n = facts.Sum(f => f.AliasCount);
                        a.Detail = n == 0 ? "No extra addresses found, so there is nothing to do." : "Mail to " + ReviewText.N(n, "extra address", "extra addresses") + " will bounce. The main address stays, and Microsoft 365 usually keeps the onmicrosoft.com one.";
                        break;
                    case 10:
                        n = facts.Sum(f => f.DeviceCount);
                        int outlook = facts.Sum(f => f.OutlookDeviceCount), erased = n - outlook;       // Outlook can't reset the phone it runs on
                        bool full = o.MobileWipeMode == "full";
                        a.Strong = full && erased > 0;
                        a.Detail = n == 0 ? "No phones or tablets are connected, so there is nothing to do."
                            : !full ? "Company data only, on " + ReviewText.N(n, "device", "devices") + ". Personal content stays. A phone only gets the request when it connects."
                            : erased == 0 ? "Only Outlook data is erased, on " + ReviewText.N(outlook, "device", "devices") + ". Outlook can't reset the whole device."
                            : "Full wipe: everything on " + ReviewText.N(erased, "device", "devices") + " is erased, including personal photos and apps." + (outlook == 0 ? "" : " " + ReviewText.N(outlook, "device with Outlook loses", "devices with Outlook lose") + " only the Outlook data.");
                        break;
                    case 11:
                        n = facts.Sum(f => f.InboxRuleCount);
                        a.Detail = n == 0 ? "No inbox rules found, so there is nothing to do." : ReviewText.N(n, "rule is", "rules are") + " deleted, including hidden ones.";
                        break;
                    case 12:
                        n = facts.Count(f => f.MailboxType == "SharedMailbox");
                        a.Detail = "The mail is kept without needing a license, up to 50 GB." + (n == 0 ? "" : n == facts.Count ? (one ? " It is shared already." : " All of them are shared already.") : " " + n + " already " + (n == 1 ? "is" : "are") + " shared.");
                        break;
                    case 15:
                        a.Detail = string.IsNullOrWhiteSpace(o.ForwardTo) ? "No address is set." : "New mail goes to " + o.ForwardTo + ". " + (o.KeepCopyWhenForwarding ? "A copy stays in the mailbox." : "No copy is kept in the mailbox.");
                        a.Strong = string.IsNullOrWhiteSpace(o.ForwardTo);
                        break;
                    case 16:
                        a.Detail = "People inside and outside the company get this reply:";
                        a.Quote = ReplyText.Fill(o.AutoReplyMessage, one ? ReviewText.Name(users[0]) : "(their name)", o.CompanyName, string.IsNullOrWhiteSpace(o.ForwardTo) ? "(no address)" : o.ForwardTo);
                        if (a.Quote.Length == 0) { a.Detail = "The reply text is empty."; a.Strong = true; }
                        break;
                    case Copies.Step:
                        a.Detail = CopyDetail(users);
                        break;
                    case 13:
                        List<PreflightResult> keep = facts.Where(f => f.Licenses != null && f.Licenses.Count > 0 && KeepsLicenses(f)).ToList();
                        string kept = keep.Count == 0 ? "" : one ? "The licenses stay." : ReviewText.Join(users.Where(u => keep.Any(f => f.UserId == u.Id)).Select(ReviewText.Name).ToList()) + (keep.Count == 1 ? " keeps" : " keep") + " the licenses.";
                        List<string> names = facts.Where(f => f.Licenses != null && !keep.Contains(f)).SelectMany(f => f.Licenses).Select(ReviewText.License).GroupBy(l => l).OrderByDescending(g => g.Count()).Select(g => g.Key + (one ? "" : " (" + g.Count() + ")")).ToList();
                        n = users.Count(Copied);             // theirs wait for the copy. The check says the rest about it, next to the person
                        a.Detail = names.Count > 0 ? ("Freed for someone else" + (n > 0 && n == users.Count ? (users.Any(u => Behind(u) > 0) ? " once " + (one ? "the" : "their") + " OneDrive copy is finished: " : " once every file of " + (one ? "the" : "their") + " OneDrive has arrived in the archive: ") : ": ") + string.Join(", ", names) + ". "
                            + (n > 0 && n < users.Count ? "Where a OneDrive is copied, only once " + (users.Any(u => Behind(u) > 0) ? "the copy is finished. " : "every file has arrived in the archive. ") : "") + kept).Trim() : kept != "" ? kept : "No licenses found, so there is nothing to do.";
                        break;
                }
                List<string> flagged = people.Where(p => { PreflightResult f = facts.FirstOrDefault(x => x.UserId == p.User.Id); return f != null && f.Warnings != null && f.Warnings.Any(w => w != null && w.ActionId == id && ReviewText.Rank(w.Level) < 3); }).Select(p => p.Name).ToList();
                if (flagged.Count > 0 && a.Detail.EndsWith("nothing to do.")) a.Detail = def.Description;       // could not be read for someone, so don't claim that
                if (flagged.Count > 0) a.Flag = one ? "Read the warning about this step above." : "Read the warning above for " + (flagged.Count > 3 ? flagged.Count + " people" : ReviewText.Join(flagged)) + ".";
                list.Add(a);
            }
            return list;
        }

        private static string CopyDetail(List<DirectoryUser> users)
        {
            bool one = users.Count == 1;
            List<string> left = users.Where(u => !Copied(u)).Select(ReviewText.Name).ToList(), again = users.Where(u => CopyOf(u).Earlier != null).Select(ReviewText.Name).ToList();
            if (left.Count == users.Count) return (one ? "Left out" : "Everybody is left out") + ", so nothing is copied.";
            List<string> parts = new List<string>();
            if (left.Count + again.Count < users.Count) parts.Add((one ? "Everything in it goes" : "Each person's files go") + " to a new folder in the archive. Microsoft does the copying, and that can take longer than this run.");
            if (again.Count > 0) parts.Add((again.Count == users.Count ? "The earlier copy is checked" : "For " + ReviewText.Join(again) + ", the earlier copy is checked") + ", and what is missing is copied.");
            if (left.Count > 0) parts.Add("Left out: " + ReviewText.Join(left) + ".");
            return string.Join(" ", parts);
        }

        // ---------------------------------------------------------------- clicks

        private void Confirm_Changed(object sender, RoutedEventArgs e)
        {
            bool on = Confirm.IsChecked == true;
            _agreed = on && Holds() ? RunPlan.Now() : null;
            if (on && _agreed == null) { Confirm.IsChecked = false; Changed(); }      // what is on screen is about something else by now: check again
            else Notify();
        }

        private void Recheck_Click(object sender, RoutedEventArgs e) { Confirm.IsChecked = false; Check(); }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            ReviewPerson p = ((FrameworkElement)sender).DataContext as ReviewPerson;
            if (p == null) return;
            ItemsControl list = Table.Visibility == Visibility.Visible ? Rows : Cards;
            int at = list.Items.IndexOf(p);
            Remove(new List<DirectoryUser> { p.User });
            // The button is gone with its person: on to the neighbour's, or to the page when the last one has none
            if (_mode != Mode.Ready) { Focus(); return; }
            list = Table.Visibility == Visibility.Visible ? Rows : Cards;
            list.UpdateLayout();
            FrameworkElement next = list.ItemContainerGenerator.ContainerFromIndex(Math.Min(at, list.Items.Count - 1)) as FrameworkElement;
            if (list.Items.Count < 2 || next == null || !next.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) Focus();
        }

        private void RemoveBlocked_Click(object sender, RoutedEventArgs e)
        {
            if (_fixCopies) { CopyCard.ShowProblem(); return; }
            if (_fixClient) { AppState.Current.Navigate("clients"); return; }
            if (_fixSteps) { Draft.Step = 1; return; }
            Remove(Draft.Users.Where(u => { ReviewPerson p = BuildPerson(u, FindResult(u)); return p.Level == "block" && p.BlockedSteps.Count == 0; }).ToList());
            if (_mode != Mode.Ready || !(Confirm.IsVisible ? Confirm.Focus() : BlockedButton.Focus())) Focus();
        }

        /// The other people's facts still hold, so nobody is checked twice.
        private void Remove(List<DirectoryUser> gone)
        {
            if (Draft.Preflight == null || gone.Count == 0) return;
            bool holds = Holds();
            List<PreflightResult> keep = Draft.Preflight.Where(r => r != null && !gone.Any(u => ReferenceEquals(FindResult(u), r))).ToList();
            foreach (DirectoryUser u in gone) Draft.Users.Remove(u);
            Confirm.IsChecked = false;
            if (Draft.Users.Count == 0) { Draft.Preflight = null; ShowEmpty(); return; }
            if (holds) { Remember(keep, RunPlan.Now(), _checkedAt); ShowReady(false); }
            else Check();
            AppState.Current.Toast(ToastKind.Info, (gone.Count == 1 ? ReviewText.Name(gone[0]) : ReviewText.People(gone.Count)) + " removed from this run.");
        }
    }
}

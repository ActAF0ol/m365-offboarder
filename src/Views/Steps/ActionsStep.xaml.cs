using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views.Steps
{
    /// Shows or hides its child by growing and shrinking, so the rows below glide instead of jumping.
    public class Reveal : Decorator
    {
        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register("IsOpen", typeof(bool), typeof(Reveal), new PropertyMetadata(false, OnIsOpenChanged));
        private static readonly DependencyProperty AmountProperty = DependencyProperty.Register("Amount", typeof(double), typeof(Reveal), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure, OnAmountChanged));
        public bool IsOpen { get { return (bool)GetValue(IsOpenProperty); } set { SetValue(IsOpenProperty, value); } }

        public Reveal() { ClipToBounds = true; Loaded += delegate { ApplyAmount(); }; }

        private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            Reveal r = (Reveal)d;
            double to = (bool)e.NewValue ? 1 : 0;
            if (r.IsLoaded && r.IsVisible) Motion.To(r, AmountProperty, to, 200);
            else { r.BeginAnimation(AmountProperty, null); r.SetValue(AmountProperty, to); }
        }

        private static void OnAmountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((Reveal)d).ApplyAmount(); }

        private void ApplyAmount()
        {
            if (Child == null) return;
            double a = (double)GetValue(AmountProperty);
            Child.Opacity = a;
            Child.Visibility = a <= 0 ? Visibility.Collapsed : Visibility.Visible;      // closed settings are not in the Tab order
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Child == null) return new Size();
            Child.Measure(new Size(constraint.Width, double.PositiveInfinity));
            return new Size(Child.DesiredSize.Width, Child.DesiredSize.Height * (double)GetValue(AmountProperty));
        }

        protected override Size ArrangeOverride(Size size)
        {
            if (Child != null) Child.Arrange(new Rect(0, 0, size.Width, Math.Max(size.Height, Child.DesiredSize.Height)));
            return size;
        }
    }

    /// The settings of forward, auto-reply, office and wipe. They edit Draft.Options, so they count for this run only.
    public class RunSettings : ObservableObject
    {
        private static readonly Regex Address = new Regex(@"^[^\s@<>(),;:""\[\]\\]+@([\w]([\w-]*[\w])?\.)+[\w][\w-]*[\w]$", RegexOptions.CultureInvariant);

        private readonly DispatcherTimer _patience = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        private string _forwardShown = "", _forwardText = "", _message = "";     // the texts exactly as typed: normalising them in the getter would move the caret
        private bool _contact;
        private string _clientId, _template = "";                                // the chosen template's text when it was last seen
        private List<string> _known = new List<string>();                        // the ids of the client's templates at that moment
        private string _kept, _keptId, _note = "", _noteFix = "";                // typed text that a template replaced, until it is brought back
        private string _saidNote;
        private RunOptions _for;

        public event Action Edited;
        public event Action<string> ReplyNoteCame;                               // to be spoken: it appears next to the field, not in it

        public RunSettings() { _patience.Tick += delegate { _patience.Stop(); ShowForwardError(); }; }

        private static OffboardDraft Draft { get { return AppState.Current.Draft; } }
        private static RunOptions O { get { return AppState.Current.Draft.Options; } }
        private static string Domain { get { return AppState.Current.ActiveClient == null ? "example.com" : AppState.Current.ActiveClient.TenantDomain; } }

        private void Edit(params string[] names)
        {
            Draft.Preflight = null;                 // the checks were for different settings
            foreach (string n in names) Raise(n);
            Action h = Edited; if (h != null) h();
        }

        // ------------------------------------------------ forward
        public string ForwardTo
        {
            get { return _forwardText; }
            set
            {
                _forwardText = value ?? "";
                string v = _forwardText.Trim();
                if (v == (O.ForwardTo ?? "")) return;
                O.ForwardTo = v;
                _patience.Stop();
                if (ForwardProblem == "") ShowForwardError(); else _patience.Start();       // don't call a half-typed address wrong
                Edit("ForwardHint", "Preview");
            }
        }
        /// "" when the address can be used. Shown next to the field after a short pause; Continue is off at once.
        public string ForwardProblem
        {
            get
            {
                string v = O.ForwardTo ?? "";
                if (v.Length == 0) return "Enter an address to continue.";
                if (!Address.IsMatch(v)) return "This isn't a complete email address. Example: " + ForwardExample;
                DirectoryUser leaver = Draft.Users.FirstOrDefault(u => string.Equals(u.Upn, v, StringComparison.OrdinalIgnoreCase));
                return leaver == null ? "" : (leaver.DisplayName ?? leaver.Upn) + " is being offboarded too. Use the address of someone who stays.";
            }
        }
        public string ForwardError { get { return _forwardShown; } }
        public bool HasForwardError { get { return _forwardShown.Length > 0; } }
        public string ForwardExample { get { return "office@" + Domain; } }
        public string ForwardHint
        {
            get
            {
                TenantInfo t = AppState.Current.Tenant;
                if (t == null || t.VerifiedDomains == null || t.VerifiedDomains.Count == 0 || ForwardProblem != "") return "";
                string d = O.ForwardTo.Substring(O.ForwardTo.LastIndexOf('@') + 1);
                if (t.VerifiedDomains.Contains(d, StringComparer.OrdinalIgnoreCase) || string.Equals(d, t.InitialDomain, StringComparison.OrdinalIgnoreCase)) return "";
                return "This address is outside " + (string.IsNullOrEmpty(t.TenantName) ? "this tenant" : t.TenantName) + ". Microsoft 365 blocks forwarding to other organizations unless the tenant allows it.";
            }
        }
        public bool KeepCopy { get { return O.KeepCopyWhenForwarding; } set { if (O.KeepCopyWhenForwarding == value) return; O.KeepCopyWhenForwarding = value; Edit("KeepCopy"); } }

        private void ShowForwardError()
        {
            string p = ForwardProblem;
            if (p == _forwardShown) return;
            _forwardShown = p;
            Raise("ForwardError");
            Raise("HasForwardError");
        }

        // ------------------------------------------------ automatic reply
        public string Message
        {
            get { return _message; }
            set
            {
                _message = value ?? "";
                string v = Lines(_message);
                if (v == Lines(O.AutoReplyMessage)) return;
                O.AutoReplyMessage = v;
                Edit("MessageError", "MessageHint", "Preview", "NeedsContact");
                ShowReplyNote();
            }
        }

        // ---- the client's templates. Draft.ReplyTemplateId says where the text came from; what is sent is always the text in the box.
        public ClientProfile Client { get { return AppState.Current.ActiveClient; } }
        private ReplyTemplate Template { get { ClientProfile p = Client; return p == null ? null : p.FindReply(Draft.ReplyTemplateId) ?? p.FindReply(p.DefaultReplyId); } }
        public string TemplateId
        {
            get { ReplyTemplate t = Template; return t == null ? null : t.Id; }
            set
            {
                ReplyTemplate t = Client == null ? null : Client.FindReply(value);
                if (t == null || t == Template) return;
                if (IsChanged && Message.Trim().Length > 0) { _kept = Message; _keptId = TemplateId; }
                Use(t.Id, t.Text);
            }
        }
        public bool IsChanged { get { return Client != null && Lines(O.AutoReplyMessage) != _template; } }
        public string TypedReply { get { return IsChanged && Message.Trim().Length > 0 ? Lines(Message) : null; } }

        /// One quiet line under the drop-down. Typed text that a template replaced can be brought back, so choosing one needs no question.
        public bool HasReplyNote { get { return IsChanged || _kept != null; } }
        public string ReplyNote { get { return _note; } }
        public string ReplyNoteFix { get { return _noteFix; } }
        public void FixReply()
        {
            if (IsChanged)
            {
                if (Message.Trim().Length > 0) { _kept = Message; _keptId = TemplateId; }
                Use(TemplateId, _template);
            }
            else if (_kept != null)
            {
                string id = Client.FindReply(_keptId) == null ? TemplateId : _keptId, text = _kept;
                _kept = null;
                Use(id, text);
            }
        }

        private void Use(string id, string text)
        {
            Draft.ReplyTemplateId = id;
            SeeTemplates();
            Message = text;
            Raise("Message");
            Raise("TemplateId");
            ShowReplyNote();
            Action h = Edited; if (h != null) h();                 // two templates can have the same text
        }

        private void SeeTemplates()
        {
            ClientProfile p = Client;
            _clientId = p == null ? null : p.Id;
            _known = p == null ? new List<string>() : p.ReplyTemplates.Select(t => t.Id).ToList();
            _template = Template == null ? "" : Lines(Template.Text);
        }

        private void ShowReplyNote()
        {
            if (HasReplyNote)                                       // keeps its words while it slides shut
            {
                Set(ref _note, IsChanged ? "Changed for this run" : "Your own text was replaced", "ReplyNote");
                Set(ref _noteFix, IsChanged ? "Use the template" : "Bring it back", "ReplyNoteFix");
            }
            Raise("HasReplyNote");
            string say = HasReplyNote ? _note : null;               // once, not on every key
            if (say == _saidNote) return;
            _saidNote = say;
            Action<string> h = ReplyNoteCame; if (h != null && say != null) h(say);
        }

        /// The active client was saved, perhaps with other templates. An edited template goes into the box, unless its text was changed by hand.
        public void ClientChanged()
        {
            ClientProfile p = Client;
            if (p == null || p.Id != _clientId) return;             // another client: a new draft follows, and with it Refresh
            bool changed = IsChanged;
            string box = Lines(O.AutoReplyMessage);
            ReplyTemplate now = p.FindReply(Draft.ReplyTemplateId), added = p.ReplyTemplates.FirstOrDefault(t => !_known.Contains(t.Id) && Lines(t.Text) == box);
            if (changed && added != null) Draft.ReplyTemplateId = added.Id;                    // the text typed for this run has just been saved as a template
            else if (now == null) Draft.ReplyTemplateId = p.DefaultReplyId;                    // deleted: its text stays in the box
            string was = _template;
            SeeTemplates();
            if (!changed && now != null && _template != was) { Message = _template; Raise("Message"); }
            Raise("Client");
            Raise("TemplateId");
            ShowReplyNote();
        }
        private static string Lines(string s) { return (s ?? "").Replace("\r\n", "\n"); }
        public bool UsesForwardAddress { get { return ReplyText.Pieces(Message).Contains(ReplyText.ForwardTo); } }
        /// The reply mentions {ForwardTo} but Forward email is off, so its field is not on screen.
        public bool NeedsContact { get { return _contact && UsesForwardAddress; } }
        public string MessageError { get { return Message.Trim().Length == 0 ? "Write a message, or turn off Set automatic reply." : ""; } }
        public string MessageHint { get { return ReplyText.Hint(Message); } }
        private static string FirstPerson { get { DirectoryUser u = Draft.Users.FirstOrDefault(); return u == null ? null : ReviewText.Name(u); } }
        public string PreviewTitle { get { return FirstPerson == null ? "Preview" : "What people who email " + FirstPerson + " get"; } }
        public string Preview { get { return ReplyText.Fill(Message, FirstPerson ?? "The person", O.CompanyName, ForwardProblem == "" ? O.ForwardTo : "(no address yet)"); } }

        // ------------------------------------------------ office and wipe
        public string Office { get { return O.OfficeValue ?? ""; } set { string v = value ?? ""; if (v == Office) return; O.OfficeValue = v; Edit("OfficeError"); } }
        public string OfficeError { get { return Office.Trim().Length == 0 ? "Enter the text for the office field, or turn off Set office name." : ""; } }
        public bool WipeFull { get { return O.MobileWipeMode == "full"; } set { if (value) SetWipe("full"); } }
        public bool WipeAccount { get { return !WipeFull; } set { if (value) SetWipe("accountOnly"); } }
        private void SetWipe(string mode) { if (O.MobileWipeMode == mode) return; O.MobileWipeMode = mode; Edit("WipeFull", "WipeAccount"); }

        /// The first thing that stops the run, as one footer line. Null when everything is filled in.
        public string Problem(ICollection<int> actions)
        {
            if (actions.Contains(15) && ForwardProblem != "") return "Forward email needs a valid address.";
            if (actions.Contains(16) && MessageError != "") return "The automatic reply has no message.";
            if (actions.Contains(16) && UsesForwardAddress && ForwardProblem != "") return "The automatic reply needs a contact address.";
            if (actions.Contains(3) && OfficeError != "") return "Set office name needs a value.";
            return null;
        }

        /// People, actions or the whole options object changed.
        public void Refresh()
        {
            _contact = Draft.Actions.Contains(16) && !Draft.Actions.Contains(15);
            if (_forwardText.Trim() != (O.ForwardTo ?? "")) _forwardText = O.ForwardTo ?? "";
            if (Lines(_message) != Lines(O.AutoReplyMessage)) _message = O.AutoReplyMessage ?? "";
            if (_for != O) { _for = O; _kept = null; }              // another draft, or back to the defaults
            SeeTemplates();
            ShowReplyNote();
            _patience.Stop();
            ShowForwardError();
            foreach (string n in new[] { "ForwardTo", "ForwardExample", "ForwardHint", "KeepCopy", "Message", "MessageError", "MessageHint", "NeedsContact", "PreviewTitle", "Preview", "Office", "OfficeError", "WipeFull", "WipeAccount", "Client", "TemplateId" }) Raise(n);
        }
    }

    public class ActionRow : ObservableObject
    {
        private bool _selected, _hasNote;
        private string _note = "", _fix = "";
        public ActionDef Def { get; private set; }
        public RunSettings Settings { get; private set; }
        public Action<ActionRow, bool> Toggled;

        public int Id { get { return Def.Id; } }
        public string Title { get { return Def.Title; } }
        public string Description { get { return Def.Description; } }
        public string Glyph { get { return Def.Glyph; } }
        public bool Destructive { get { return Def.Destructive; } }
        public bool HasSettings { get { return Id == 3 || Id == 10 || Id == 15 || Id == 16; } }

        public bool IsSelected { get { return _selected; } set { if (value != _selected && Toggled != null) Toggled(this, value); } }
        public bool SettingsOpen { get { return _selected && HasSettings; } }
        public bool HasNote { get { return _hasNote; } }
        public string NoteText { get { return _note; } }
        public string FixText { get { return _fix; } }
        /// Losing the mailbox is worth a colour. The rest is said quietly.
        public bool IsRisk { get { return Id == 13; } }
        public bool HasFix { get { return _fix.Length > 0; } }
        public int FixId { get; private set; }

        public ActionRow(ActionDef def, RunSettings settings) { Def = def; Settings = settings; }

        public void Show(bool selected) { if (Set(ref _selected, selected, "IsSelected")) Raise("SettingsOpen"); }
        public void Note(string text, string fix, int fixId)
        {
            if (text != null) { FixId = fixId; Set(ref _note, text, "NoteText"); if (Set(ref _fix, fix ?? "", "FixText")) Raise("HasFix"); }   // keeps its words while it slides shut
            Set(ref _hasNote, text != null, "HasNote");
        }
    }

    public class ActionGroup : ObservableObject
    {
        public string Name { get; private set; }
        public List<ActionRow> Rows { get; private set; }
        public int Count { get { return Rows.Count(r => r.IsSelected); } }
        public bool? Check { get { int n = Count; return n == 0 ? false : n == Rows.Count ? (bool?)true : null; } }
        public string CountText { get { return Count + " of " + Rows.Count; } }
        public string Spoken { get { return Name + ", " + CountText + " selected"; } }
        public ActionGroup(string name, List<ActionRow> rows) { Name = name; Rows = rows; }
        public void Refresh() { Raise("Check"); Raise("CountText"); Raise("Spoken"); }
    }

    /// Step 2: which of the client's steps run, and their settings for this run.
    public partial class ActionsStep : UserControl, IStep, IFooterNote
    {
        private readonly RunSettings _settings = new RunSettings();
        private List<ActionGroup> _groups;
        private List<ActionRow> _rows;                      // only the steps that this client has
        private bool _attached, _changing;
        private bool? _wide;

        public event Action StateChanged;

        public ActionsStep()
        {
            InitializeComponent();
            Fit();
            _settings.Edited += delegate { RefreshReset(); Changed(); };
            _settings.ReplyNoteCame += delegate(string note) { if (IsVisible) ReviewText.Announce(Announcer, note); };
            Loaded += delegate { Attach(); };
            Unloaded += delegate { Detach(); };
            SizeChanged += delegate { Arrange(ActualWidth >= 860); };
        }

        // ---------------------------------------------------------------- IStep

        private static AppState App { get { return AppState.Current; } }
        private static OffboardDraft Draft { get { return AppState.Current.Draft; } }
        private static string People(int n) { return n == 1 ? "1 person" : n + " people"; }

        private string Problem
        {
            get { return Draft.Users.Count == 0 ? "Add at least one person first." : Draft.Actions.Count == 0 ? "Select at least one step to continue." : _settings.Problem(Draft.Actions); }
        }
        public string PrimaryText { get { return "Review " + People(Draft.Users.Count); } }
        public bool PrimaryIsDanger { get { return false; } }
        public bool CanContinue { get { return Problem == null; } }
        public bool CanGoBack { get { return true; } }
        public string FooterNote { get { return Problem ?? (Draft.Actions.Count == 1 ? "1 step" : Draft.Actions.Count + " steps") + (Uploads ? " and the status file" : "") + " for " + People(Draft.Users.Count); } }
        public void OnEnter() { Attach(); Sync(); }
        public Task<bool> OnPrimaryAsync() { return Task.FromResult(CanContinue); }

        private void Changed() { Action h = StateChanged; if (h != null) h(); }

        // ---------------------------------------------------------------- following the draft

        private void Attach()
        {
            if (_attached) return;
            _attached = true;
            Draft.PropertyChanged += OnDraftChanged;
            App.PropertyChanged += OnAppChanged;
            Draft.Actions.CollectionChanged += OnListChanged;
            Draft.Users.CollectionChanged += OnListChanged;
            Sync();
        }

        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            Draft.PropertyChanged -= OnDraftChanged;
            App.PropertyChanged -= OnAppChanged;
            Draft.Actions.CollectionChanged -= OnListChanged;
            Draft.Users.CollectionChanged -= OnListChanged;
        }

        private void OnDraftChanged(object sender, PropertyChangedEventArgs e) { if (e.PropertyName == "Options" || e.PropertyName == "SharePoint") Sync(); }
        private void OnListChanged(object sender, NotifyCollectionChangedEventArgs e) { if (!_changing) Sync(); }
        private void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "ActiveClient") return;
            _settings.ClientChanged();
            if (Fit()) Sync(); else RefreshReset();
        }

        /// The upload of the status file: its row is there when the client has it switched on, and ticked when this run does it.
        private static readonly int Upload = ActionCatalog.Upload.Id;
        private static bool HasUpload(ClientProfile p) { return p != null && p.SharePoint != null && p.SharePoint.Enabled; }
        private static bool Uploads { get { return Draft.Options.SharePoint != null && Draft.Options.SharePoint.Enabled; } }

        private static bool Offered(int step) { return step == Upload ? HasUpload(App.ActiveClient) : step != Copies.Step || Copies.Has(App.ActiveClient); }

        /// Every ticked row: the steps, and the upload.
        private static List<int> Ticked { get { return Uploads ? Draft.Actions.Concat(new[] { Upload }).ToList() : Draft.Actions.ToList(); } }

        /// The OneDrive copy is there only for a client with an archive for it, the upload only where it is on. Without both there is no SharePoint section. True = the rows are new, or a step that this client doesn't have was taken out.
        private bool Fit()
        {
            List<ActionDef> has = Copies.Steps(App.ActiveClient).ToList();
            if (Offered(Upload)) has.Add(ActionCatalog.Upload);
            bool made = _rows == null || !new HashSet<int>(has.Select(a => a.Id)).SetEquals(_rows.Select(r => r.Id));
            if (made)
            {
                _groups = ActionCatalog.Groups.Select(g => new ActionGroup(g, has.Where(a => a.Group == g).Select(a => new ActionRow(a, _settings)).ToList())).Where(g => g.Rows.Count > 0).ToList();
                _rows = _groups.SelectMany(g => g.Rows).ToList();
                foreach (ActionRow r in _rows) r.Toggled = OnToggled;
                if (_wide != null) { bool wide = _wide.Value; _wide = null; Arrange(wide); }
            }
            if (Draft.Actions.All(Offered)) return made;
            bool was = _changing;
            _changing = true;
            try { while (Draft.Actions.Remove(Copies.Step)) { } Draft.Preflight = null; }
            finally { _changing = was; }
            return true;
        }

        private void Sync()
        {
            Fit();
            List<int> ticked = Ticked;
            foreach (ActionRow r in _rows) r.Show(ticked.Contains(r.Id));
            foreach (ActionGroup g in _groups) g.Refresh();
            _settings.Refresh();
            RefreshNotes();

            int n = _rows.Count(r => r.IsSelected);
            AllCheck.IsChecked = n == 0 ? false : n == _rows.Count ? (bool?)true : null;
            Live.Say(CountText, n + " of " + _rows.Count + " selected");
            List<string> names = Draft.Users.Select(u => string.IsNullOrEmpty(u.DisplayName) ? u.Upn : u.DisplayName).ToList();
            string who = names.Count < 2 ? string.Concat(names) : names.Count <= 3 ? string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last() : string.Join(", ", names.Take(2)) + " and " + (names.Count - 2) + " more";
            ForWhom.Text = who.Length == 0 ? "Changes here apply to this run only." : "For " + who + ". Changes here apply to this run only.";
            ForWhom.ToolTip = names.Count > 1 ? string.Join(", ", names) : null;
            RefreshReset();
            Changed();
        }

        private void RefreshNotes()
        {
            bool licenses = Draft.Actions.Contains(13), shared = Draft.Actions.Contains(12), aliases = Draft.Actions.Contains(9), forward = Draft.Actions.Contains(15);
            List<ActionRow> had = _rows.Where(r => r.HasNote).ToList();
            foreach (ActionRow r in _rows)
            {
                if (r.Id == 13) r.Note(licenses && !shared ? "Without Convert to shared mailbox, the mailbox and its mail are deleted 30 days after the license is removed." : null, "Convert to shared mailbox too", 12);
                if (r.Id == 9) r.Note(aliases && forward ? "Mail to the aliases bounces instead of being forwarded." : null, null, 0);
                if (r.Id == Copies.Step) r.Note(Draft.Actions.Contains(r.Id) ? "First get access to the files in the Microsoft 365 admin center. The next page shows how, and checks it." : null, null, 0);
            }
            List<string> news = _rows.Where(r => r.HasNote && !had.Contains(r)).Select(r => r.NoteText).ToList();
            if (news.Count > 0 && IsVisible) ReviewText.Announce(Announcer, string.Join(" ", news));
        }

        private void RefreshReset()
        {
            ClientProfile p = App.ActiveClient;
            if (p == null) return;
            ResetLabel.Text = "Reset to " + p.Name + "'s defaults";
            System.Windows.Automation.AutomationProperties.SetName(ResetButton, ResetLabel.Text);
            RunOptions d = RunOptions.FromProfile(p), o = Draft.Options;
            bool same = _settings.TemplateId == p.DefaultReplyId && new HashSet<int>(DefaultActions(p)).SetEquals(Ticked) && (o.ForwardTo ?? "") == (d.ForwardTo ?? "") && o.KeepCopyWhenForwarding == d.KeepCopyWhenForwarding
                && (o.AutoReplyMessage ?? "").Replace("\r\n", "\n") == (d.AutoReplyMessage ?? "").Replace("\r\n", "\n") && (o.OfficeValue ?? "") == (d.OfficeValue ?? "") && o.MobileWipeMode == d.MobileWipeMode;
            ResetButton.IsEnabled = !same;
        }

        private static List<int> DefaultActions(ClientProfile p) { return Copies.DefaultSteps(p).Concat(HasUpload(p) ? new[] { Upload } : new int[0]).ToList(); }

        // ---------------------------------------------------------------- changing it

        /// Every change goes through here, so the list always stays in execution order.
        private void SetActions(Func<int, bool> wanted)
        {
            List<int> next = ActionCatalog.ExecutionOrder.Where(a => Offered(a) && wanted(a)).ToList();
            _changing = true;
            try
            {
                if (!next.SequenceEqual(Draft.Actions))
                {
                    Draft.Actions.Clear();
                    foreach (int a in next) Draft.Actions.Add(a);
                    Draft.Preflight = null;             // the checks were for a different set of steps
                }
                bool upload = Offered(Upload) && wanted(Upload);
                if (Uploads != upload)
                {
                    if (Draft.Options.SharePoint == null) Draft.Options.SharePoint = new SharePointSettings();
                    Draft.Options.SharePoint.Enabled = upload;
                    Draft.Preflight = null;             // the Review page says where the file goes
                }
            }
            finally { _changing = false; }
            Sync();
        }

        private void OnToggled(ActionRow row, bool on)
        {
            List<int> now = Ticked;
            SetActions(a => a == row.Id ? on : now.Contains(a));
        }

        private async void Action_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement el = (FrameworkElement)sender;
            ActionRow row = (ActionRow)el.DataContext;
            if (!row.SettingsOpen) return;
            await Task.Delay(Motion.Enabled ? 220 : 10);        // once it has grown, make sure all of it can be seen
            FrameworkElement whole = el.Parent as FrameworkElement;
            if (whole != null && whole.IsVisible) whole.BringIntoView();
        }

        private void Group_Click(object sender, RoutedEventArgs e)
        {
            ActionGroup g = (ActionGroup)((FrameworkElement)sender).DataContext;
            bool on = g.Count < g.Rows.Count;
            List<int> now = Ticked, mine = g.Rows.Select(r => r.Id).ToList();
            SetActions(a => mine.Contains(a) ? on : now.Contains(a));
        }

        private void All_Click(object sender, RoutedEventArgs e)
        {
            bool on = Ticked.Count < _rows.Count;
            SetActions(a => on);
        }

        private void Fix_Click(object sender, RoutedEventArgs e)
        {
            int id = ((ActionRow)((FrameworkElement)sender).DataContext).FixId;
            List<int> now = Ticked;
            SetActions(a => a == id || now.Contains(a));
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            ClientProfile p = App.ActiveClient;
            if (p == null) return;
            Draft.ReplyTemplateId = p.DefaultReplyId;
            Draft.Options = RunOptions.FromProfile(p);
            Draft.Preflight = null;
            List<int> defaults = DefaultActions(p);
            SetActions(a => defaults.Contains(a));
            Motion.Pop(CountPill);
        }

        private void ReplyNote_Click(object sender, RoutedEventArgs e) { _settings.FixReply(); }

        private void EditReplies_Click(object sender, EventArgs e)
        {
            if (App.ActiveClient != null) ReplyWindow.Open(new ActiveClientReplies(), this, _settings.TemplateId, _settings.TypedReply);
        }

        /// Two columns when there is room, one below the other when there isn't.
        private void Arrange(bool wide)
        {
            if (_wide == wide) return;
            _wide = wide;
            LeftGroups.ItemsSource = null;
            RightGroups.ItemsSource = null;
            LeftGroups.ItemsSource = wide ? _groups.Take(3).ToList() : _groups;
            RightGroups.ItemsSource = wide ? _groups.Skip(3).ToList() : null;
            Gap.Width = new GridLength(wide ? 16 : 0);
            SecondColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
    }
}

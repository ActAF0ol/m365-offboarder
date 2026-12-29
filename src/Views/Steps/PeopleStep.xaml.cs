using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views.Steps
{
    /// One person, in the search results or in the selected list.
    public class PersonRow : ObservableObject
    {
        private bool _added;
        public DirectoryUser User { get; private set; }
        public bool IsSelf { get; private set; }
        public bool IsNew { get; set; }                 // slide in once
        public bool Leaving { get; set; }               // already out of the draft, still sliding out
        public bool IsAdded { get { return _added; } set { if (Set(ref _added, value)) Raise("Spoken"); } }

        public string Name { get { return string.IsNullOrEmpty(User.DisplayName) ? User.Upn : User.DisplayName; } }
        public string Upn { get { return User.Upn; } }
        public string Detail { get { return string.IsNullOrEmpty(User.Subtitle) ? null : User.Subtitle; } }
        public string Initials { get { return User.Initials; } }
        public bool IsDisabled { get { return !User.AccountEnabled; } }
        public bool IsSynced { get { return User.OnPremisesSynced; } }
        public bool HasTags { get { return IsDisabled || IsSynced || IsSelf; } }
        public string RemoveName { get { return "Remove " + Name; } }
        public string Spoken
        {
            get
            {
                return Name + ", " + Upn + (Detail == null ? "" : ", " + Detail) + (IsDisabled ? ", sign-in already blocked" : "") + (IsSynced ? ", synced from on-premises" : "")
                    + (IsSelf ? ", you are signed in as this person" : IsAdded ? ", added" : "");
            }
        }

        public PersonRow(DirectoryUser user, bool isSelf) { User = user; IsSelf = isSelf; }
    }

    /// Somebody a pasted text only mentions. The technician says whether that person is leaving.
    public class AskedPerson : ObservableObject
    {
        private bool _leaving;
        public string Address { get; private set; }
        public string Text { get; private set; }        // the sentence
        public bool IsLeaving { get { return _leaving; } set { Set(ref _leaving, value); } }
        public string Spoken { get { return Address + " is leaving. The text says: " + Text; } }
        public AskedPerson(Mention m) { Address = m.Address; Text = m.Text; }
    }

    /// Step 1: connect to the client's tenant, then pick who is leaving.
    public partial class PeopleStep : UserControl, IStep, IFooterNote
    {
        private const int MaxResults = 25;              // the engine never returns more
        private readonly ObservableCollection<PersonRow> _selected = new ObservableCollection<PersonRow>();
        private readonly DispatcherTimer _debounce = new DispatcherTimer();
        private List<PersonRow> _results = new List<PersonRow>();
        private string _resultsFor;                     // the query _results answers, null = nothing on screen
        private int _query, _resolve;                   // newest request; older answers are dropped
        private bool _attached, _searching, _resolving, _listOpen, _cancelled, _asksColumn;
        private string _leftOut = "";                // the addresses of an email's From, To and Cc lines that the note names
        private string _signIn;                         // the client and tenant that everything typed and found here belongs to
        private List<string> _lost = new List<string>();        // what the last lookup left in the list field because nobody has that address
        private List<AskedPerson> _asked = new List<AskedPerson>();     // the question on screen
        private List<AskedPerson> _kept = new List<AskedPerson>();      // the ones from a file: the list field has only the people of that file, not its sentences
        private Exception _error;
        private object _view;                           // which of the two views is showing

        public event Action StateChanged;

        public PeopleStep()
        {
            InitializeComponent();
            SelectedList.ItemsSource = _selected;
            _debounce.Interval = TimeSpan.FromMilliseconds(250);
            _debounce.Tick += delegate { _debounce.Stop(); Search(); };
            DataObject.AddPastingHandler(SearchBox, OnPasteIntoSearch);
            Loaded += delegate { Attach(); };
            Unloaded += delegate { Detach(); };
            App.PropertyChanged += OnClientChanged;     // also while this step is not on screen
            SizeChanged += delegate { SideColumn.Width = new GridLength(ActualWidth >= 1000 ? 336 : ActualWidth >= 860 ? 300 : 268); KeyHint.Visibility = ActualWidth >= 860 ? Visibility.Visible : Visibility.Collapsed; Fit(); };
            PermissionNote.SizeChanged += delegate { Fit(); };
        }

        // ---------------------------------------------------------------- IStep

        private static AppState App { get { return AppState.Current; } }
        private static string People(int n) { return n == 1 ? "1 person" : n + " people"; }

        public string PrimaryText { get { return App.IsConnected ? "Choose what to do" : null; } }
        public bool PrimaryIsDanger { get { return false; } }
        public bool CanContinue { get { return App.IsConnected && App.Draft.Users.Count > 0; } }
        public bool CanGoBack { get { return false; } }
        public string FooterNote
        {
            get { return !App.IsConnected ? null : App.Draft.Users.Count == 0 ? "Add at least one person to continue." : People(App.Draft.Users.Count) + " selected"; }
        }
        public void OnEnter() { Attach(); Sync(); FocusFirst(); }
        public Task<bool> OnPrimaryAsync() { return Task.FromResult(CanContinue); }

        private void Changed() { Action h = StateChanged; if (h != null) h(); }

        // ---------------------------------------------------------------- following the app state

        private void Attach()
        {
            if (_attached) return;
            _attached = true;
            App.PropertyChanged += OnAppChanged;
            App.Draft.Users.CollectionChanged += OnUsersChanged;
            Sync();
        }

        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _debounce.Stop();
            App.PropertyChanged -= OnAppChanged;
            App.Draft.Users.CollectionChanged -= OnUsersChanged;
        }

        private void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(delegate { OnAppChanged(sender, e); })); return; }
            if (e.PropertyName == "ConnectionStatus")
            {
                Live.Say(LiveStatus, App.ConnectionStatus);
                // A second line of text pushes Cancel out of a low window
                if (CancelButton.IsKeyboardFocused) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(CancelButton.BringIntoView));
                return;
            }
            if (e.PropertyName == "ActiveClient" || e.PropertyName == "Connection" || e.PropertyName == "Tenant") Sync();
        }

        private void OnClientChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "ActiveClient") return;
            if (Dispatcher.CheckAccess()) Forget(); else Dispatcher.BeginInvoke(new Action(Forget));
        }

        /// Everything typed, found or refused here belongs to one client in one tenant. Another client, none, or another domain or sign-in: a clean start.
        private void Forget()
        {
            ClientProfile p = App.ActiveClient;
            string signIn = p == null ? null : string.Join("\n", p.Id, p.TenantDomain, p.TenantId, p.AuthMode, p.AppClientId, p.CertificateThumbprint);
            if (signIn == _signIn) return;
            _signIn = signIn;
            _error = null;
            CloseList();
            ClearList("");
            _lost.Clear();
            ResetSearch();
        }

        /// Brings the whole step in line with the app state. Safe to call at any time.
        private void Sync()
        {
            Forget();
            ClientProfile p = App.ActiveClient;
            if (p == null) return;
            bool connected = App.IsConnected;
            if (!connected) { _query++; _resolve++; _searching = _resolving = false; }      // answers from an ended connection are never shown
            object view = connected ? (object)PickView : ConnectView;
            if (view != _view)
            {
                bool first = _view == null;
                _view = view;
                PickView.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
                ConnectView.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
                if (connected) { _error = null; ResetSearch(); }
                if (!first) Motion.Enter((FrameworkElement)view, 0, 14, 220);
                if (IsVisible) FocusFirst();
            }
            if (connected) SyncPick(); else SyncConnect(p);
            SyncSelected();
            Changed();
        }

        private void FocusFirst()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!_attached) return;
                if (_view == ConnectView) { if (App.Connection == ConnectionState.Connecting) CancelButton.Focus(); else ConnectButton.Focus(); }
                else if (_listOpen) ListBoxText.Focus();
                else SearchBox.Focus();
            }));
        }

        // ---------------------------------------------------------------- connect

        private void SyncConnect(ClientProfile p)
        {
            bool certificate = p.AuthMode == "certificate", busy = App.Connection == ConnectionState.Connecting;
            BigAvatar.Accent = p.Accent;
            BigAvatar.Initials = p.Initials;
            ConnectTitle.Text = (busy ? "Connecting to " : "Connect to ") + p.Name;
            ConnectDomain.Text = p.TenantDomain;
            ConnectLabel.Text = _error == null ? "Connect" : "Try again";
            ConnectHint.Text = App.IsDemo ? "This is a demo with made-up people. No sign-in window opens and nothing real is changed."
                : certificate ? "This client signs in with its app certificate, so no sign-in window opens."
                : "You sign in twice, because Exchange has its own sign-in: first for Microsoft 365, then for Exchange. Pick the same admin account for " + p.TenantDomain + " both times. If Windows offers to use the account in all apps, choose this app only."
                    + (string.IsNullOrEmpty(p.TenantId) ? " The first time, Microsoft also asks to approve the permissions of this app. A Global Administrator can do that." : "");
            BusyHint.Text = WhileConnecting(p, App.IsDemo);
            AutomationProperties.SetHelpText(CancelButton, BusyHint.Text);      // the keyboard is there now, so a screen reader says it
            int kept = App.Draft.Users.Count;
            KeptNote.Text = kept == 0 ? "" : "The " + People(kept) + " you selected " + (kept == 1 ? "is" : "are") + " still on the list.";
            KeptNote.Visibility = kept == 0 ? Visibility.Collapsed : Visibility.Visible;

            bool wasBusy = BusyPanel.Visibility == Visibility.Visible;
            BusyPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            IdlePanel.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            if (busy != wasBusy) { Motion.Enter(busy ? BusyPanel : IdlePanel, 0, 8, 180); if (IsVisible) FocusFirst(); }
            Live.Say(LiveStatus, App.ConnectionStatus);
            ShowError(p);
        }

        /// Connect in the client list starts the sign-in at once, so this is the only explanation somebody may see. The engine's own line above it says
        /// which of the two sign-ins it is.
        public static string WhileConnecting(ClientProfile p, bool demo)
        {
            const string quick = " This usually takes a few seconds.";
            if (demo) return "This is a demo, so no sign-in window opens." + quick;
            if (p.AuthMode == "certificate") return "This client signs in with its app certificate, so no sign-in window opens." + quick;
            return "Sign in with your admin account for " + p.TenantDomain + ". Exchange has its own sign-in, so a second window follows: pick the same account. If Windows asks, choose this app only.\nNo window? Click \u201CMicrosoft sign-in\u201D in the taskbar."
                + (LastConnected.Known(p) ? "" : "\n\nThe first time, Microsoft asks to approve \u201CMicrosoft Graph Command Line Tools\u201D. A Global Administrator can do that.");
        }

        private void ShowError(ClientProfile p)
        {
            ErrorBox.Visibility = _error == null ? Visibility.Collapsed : Visibility.Visible;
            if (_error == null) { ErrorTitle.Text = ""; return; }
            EngineException known = _error as EngineException;
            string detail = (_error.Message ?? "").Trim();
            if (known != null && known.Code == "WRONG_TENANT")
            {
                ErrorAdvice.Text = "Nothing was changed. Sign in with an account for " + p.TenantDomain + ".";
                ErrorDetail.Text = detail;
                Live.Say(ErrorTitle, "That account belongs to a different tenant");
            }
            else
            {
                ErrorAdvice.Text = detail.Length == 0 ? "No reason was given. Check the internet connection and try again." : detail;
                ErrorDetail.Text = "Nothing was changed." + ConnectFlow.WindowLeft(p, _error);
                Live.Say(ErrorTitle, "Couldn't connect to " + p.Name);
            }
            ErrorDetail.Visibility = ErrorDetail.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Connect_Click(object sender, RoutedEventArgs e)
        {
            ClientProfile client = App.ActiveClient;
            if (client == null || App.Connection != ConnectionState.Disconnected) return;
            _error = null;
            _cancelled = false;
            Exception failure = null;
            try { await App.ConnectAsync(); }
            catch (Exception ex) { failure = ex; }
            if (failure == null || _cancelled || App.ActiveClient == null || App.ActiveClient.Id != client.Id) return;
            _error = failure;
            Sync();
            FocusFirst();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) { _cancelled = true; ConnectFlow.Cancel(); }

        // ---------------------------------------------------------------- search

        private void SyncPick()
        {
            TenantInfo t = App.Tenant;
            bool missing = t != null && t.MissingPermissions != null && t.MissingPermissions.Count > 0;
            PermissionNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
            if (missing) PermissionText.Text = Missing(App.ActiveClient, t);
            Fit();
            ShowResults();
        }

        public static string Missing(ClientProfile p, TenantInfo t)
        {
            return "Some steps may fail: " + t.Account + " didn't get every permission this app asks for. Missing: " + string.Join(", ", t.MissingPermissions) + "."
                + (Copies.Has(p) && t.MissingPermissions.Contains("Sites.ReadWrite.All") ? " Without Sites.ReadWrite.All no OneDrive can be copied." : "")
                + (p != null && p.AuthMode == "certificate" ? " In Microsoft Entra, add them to the app as application permissions for Microsoft Graph and grant admin consent. Then connect again." : "");
        }

        private void ResetSearch()
        {
            _debounce.Stop();
            _query++;
            _searching = false;
            _results = new List<PersonRow>();
            _resultsFor = null;
            Empty(SearchBox);
            ShowResults();
        }

        /// Empties a field for good: Undo must not bring back what was typed for another client.
        private static void Empty(TextBox box)
        {
            box.IsUndoEnabled = false;                  // this also forgets what could be undone
            box.Text = "";
            box.IsUndoEnabled = true;
        }

        private void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            ClearSearch.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _query++;                                   // whatever is on its way answers an older question
            _debounce.Stop();
            string q = SearchBox.Text.Trim();
            if (q.Length == 0) { _searching = false; _resultsFor = null; ShowResults(); return; }
            if (q == _resultsFor) { _searching = false; ShowResults(); SayChosen(true); return; }
            _searching = true;
            ShowResults();
            _debounce.Start();
        }

        private async void Search()
        {
            string q = SearchBox.Text.Trim();
            IEngineClient engine = App.Engine;
            if (q.Length == 0 || engine == null || !App.IsConnected) return;
            int mine = ++_query;
            _searching = true;
            ShowResults();
            List<DirectoryUser> found = null;
            string failure = null;
            try { found = await engine.SearchUsersAsync(q); }
            catch (Exception ex) { failure = ex.Message; }
            if (mine != _query || App.Engine != engine) return;
            _searching = false;
            if (failure != null) { _resultsFor = null; ShowResults(); ShowMessage("\uE783", "The search didn't work", failure, true); return; }
            _results = (found ?? new List<DirectoryUser>()).Where(u => u != null && !string.IsNullOrEmpty(u.Upn)).Select(NewRow).ToList();
            _resultsFor = q;
            Results.ItemsSource = _results;
            Results.SelectedIndex = _results.Count > 0 ? 0 : -1;
            if (_results.Count > 0) Results.ScrollIntoView(_results[0]);
            ShowResults();
            SayChosen(true);
        }

        /// The person that Enter takes is only chosen, the focus stays in the search field. So a screen reader has to be told, also when it is the same one again.
        private void SayChosen(bool count)
        {
            PersonRow row = Results.SelectedItem as PersonRow;
            if (row != null && Results.Visibility == Visibility.Visible) ReviewText.Announce(Announcer, (count ? CountText.Text.TrimEnd('.') + ". " : "") + row.Spoken);
        }

        /// Decides what the space under the search field shows.
        private void ShowResults()
        {
            bool typed = SearchBox.Text.Trim().Length > 0;
            bool rows = typed && _resultsFor != null && _results.Count > 0;         // older rows stay until the new answer is in
            bool none = typed && !_searching && _resultsFor != null && _results.Count == 0;
            bool appeared = rows && Results.Visibility != Visibility.Visible;
            Results.Visibility = rows ? Visibility.Visible : Visibility.Collapsed;
            if (appeared) Motion.Enter(Results, 0, 8, 180);
            Skeleton.Visibility = typed && _searching && !rows ? Visibility.Visible : Visibility.Collapsed;
            SearchProgress.IsIndeterminate = _searching;
            Motion.To(SearchProgress, OpacityProperty, _searching ? 1 : 0, 150);
            ResultsFoot.Visibility = rows ? Visibility.Visible : Visibility.Collapsed;
            if (rows && !_searching) CountText.Text = _results.Count >= MaxResults ? "First " + MaxResults + " matches. Keep typing to narrow it down." : _results.Count == 1 ? "1 match" : _results.Count + " matches";      // spoken by SayChosen
            if (!typed) ShowMessage("\uE721", "Start typing a name", "Results from " + TenantLabel() + " appear as you type.", false);
            else if (none) ShowMessage("\uE77B", "No one found for \u201C" + _resultsFor + "\u201D", "Check the spelling, or try their email address. Guests aren't shown here: add them with \u201CPaste or import a list\u201D, using the sign-in name with #EXT# in it.", false);
            else Message.Visibility = Visibility.Collapsed;
        }

        private static string TenantLabel()
        {
            if (App.Tenant != null && !string.IsNullOrEmpty(App.Tenant.TenantName)) return App.Tenant.TenantName;
            return App.ActiveClient == null ? "the tenant" : App.ActiveClient.Name;
        }

        private void ShowMessage(string glyph, string title, string text, bool retry)
        {
            MessageIcon.Text = glyph;
            MessageIcon.SetResourceReference(ForegroundProperty, retry ? "Danger" : "Ink3");
            Live.Say(MessageTitle, title, retry);
            MessageText.Text = text;
            RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
            Message.Visibility = Visibility.Visible;
        }

        private void Retry_Click(object sender, RoutedEventArgs e) { SearchBox.Focus(); Search(); }
        private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; SearchBox.Focus(); }

        private void Search_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool rows = Results.Visibility == Visibility.Visible && _results.Count > 0;
            if ((e.Key == Key.Down || e.Key == Key.Up) && rows)
            {
                int i = Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                Results.SelectedIndex = Math.Max(0, Math.Min(_results.Count - 1, i));
                Results.ScrollIntoView(Results.SelectedItem);
                SayChosen(false);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Text = ""; e.Handled = true; }
            else if (e.Key == Key.Enter && SearchBox.Text.Trim().Length > 0)
            {
                e.Handled = true;                       // with text in the field Enter picks a person; only an empty field continues
                PersonRow row = Results.SelectedItem as PersonRow;
                if (e.IsRepeat || !rows || _searching || row == null || row.IsSelf) return;
                Toggle(row);
                SearchBox.Text = "";                    // ready for the next name
            }
        }

        private void Results_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Space) return;
            e.Handled = true;
            PersonRow row = Results.SelectedItem as PersonRow;
            if (row != null && !e.IsRepeat) Toggle(row);
        }

        private void Results_MouseUp(object sender, MouseButtonEventArgs e)
        {
            DependencyObject d = e.OriginalSource as DependencyObject;
            while (d != null && !(d is ListBoxItem) && d != Results) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            ListBoxItem item = d as ListBoxItem;
            if (item == null) return;
            Toggle((PersonRow)item.DataContext);
            SearchBox.Focus();                          // keep typing
        }

        // ---------------------------------------------------------------- selection

        private PersonRow NewRow(DirectoryUser u)
        {
            string me = App.Tenant == null ? null : App.Tenant.Account;
            PersonRow r = new PersonRow(u, string.Equals(me, u.Upn, StringComparison.OrdinalIgnoreCase));
            r.IsAdded = Find(u) != null;
            return r;
        }

        private static bool Same(DirectoryUser a, DirectoryUser b)
        {
            return (!string.IsNullOrEmpty(a.Id) && string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)) || string.Equals(a.Upn, b.Upn, StringComparison.OrdinalIgnoreCase);
        }

        private static DirectoryUser Find(DirectoryUser u) { return App.Draft.Users.FirstOrDefault(x => Same(x, u)); }

        private void Toggle(PersonRow row)
        {
            if (row.IsSelf) return;                     // the engine refuses this too: it would lock the technician out
            DirectoryUser there = Find(row.User);
            ReviewText.Announce(Announcer, row.Name + (there != null ? " removed" : " added"));       // before the footer's count
            if (there != null) App.Draft.Users.Remove(there); else App.Draft.Users.Add(row.User);
        }

        private void OnUsersChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            App.Draft.Preflight = null;                 // the checks were for a different set of people
            SyncSelected();
            if (e.Action == NotifyCollectionChangedAction.Add) Motion.Pop(CountPill);
            Changed();
        }

        /// Mirrors Draft.Users into the side list, keeping existing rows so only real changes move.
        private void SyncSelected()
        {
            ObservableCollection<DirectoryUser> users = App.Draft.Users;
            foreach (PersonRow r in _selected.Where(r => !r.Leaving && Find(r.User) == null).ToList()) SlideOut(r);
            foreach (DirectoryUser u in users)
                if (!_selected.Any(r => !r.Leaving && Same(r.User, u))) _selected.Add(new PersonRow(u, false) { IsNew = _attached && IsVisible });
            foreach (PersonRow r in _results) r.IsAdded = Find(r.User) != null;
            int n = users.Count;
            CountPillText.Text = n.ToString();
            CountPill.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
            ClearAll.Visibility = n < 2 ? Visibility.Collapsed : Visibility.Visible;
            NoneSelected.Visibility = n == 0 && _selected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SlideOut(PersonRow row)
        {
            row.Leaving = true;
            FrameworkElement el = SelectedList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;
            Action done = delegate
            {
                _selected.Remove(row);
                if (_selected.Count == 0 && NoneSelected.Visibility != Visibility.Visible) { NoneSelected.Visibility = Visibility.Visible; Motion.Enter(NoneSelected, 0, 6, 180); }
            };
            if (el == null || !IsVisible) { done(); return; }
            el.IsHitTestVisible = false;
            Motion.Exit(el, done, 24, 0, 140);
        }

        private void SelectedRow_Loaded(object sender, RoutedEventArgs e)
        {
            FrameworkElement el = (FrameworkElement)sender;
            PersonRow row = el.DataContext as PersonRow;
            if (row == null || !row.IsNew) return;
            row.IsNew = false;
            Motion.Enter(el, -16, 0, 200);
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            PersonRow row = (PersonRow)((FrameworkElement)sender).DataContext;
            DirectoryUser there = Find(row.User);
            if (there != null) { ReviewText.Announce(Announcer, row.Name + " removed"); App.Draft.Users.Remove(there); }
            FocusFirst();
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e) { App.Draft.Users.Clear(); FocusFirst(); }

        // ---------------------------------------------------------------- paste or import a list

        private void OnPasteIntoSearch(object sender, DataObjectPastingEventArgs e)
        {
            string text = e.DataObject.GetDataPresent(DataFormats.UnicodeText) ? e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
            if (text == null) return;
            string unclear;
            List<string> mail = new List<string>();
            List<Mention> unsure = new List<Mention>();
            int n = Addresses(text, out unclear, mail, unsure).Count + unsure.Count;
            bool letter = text.Trim().IndexOf('\n') >= 0 && mail.Count + unsure.Count > 0;                 // an email about one person: the search would only get its first line
            if (n < 2 && unclear == null && !letter) return;                                              // one name or address: a normal search
            e.CancelCommand();
            OpenList(text);
        }

        private void OpenList_Click(object sender, RoutedEventArgs e) { OpenList(null); }
        private void CloseList_Click(object sender, RoutedEventArgs e) { CloseList(); FocusFirst(); }

        private void OpenList(string text)
        {
            if (text != null) { ClearList(text); _lost.Clear(); }        // another list: what is still missing from the last one stays on record
            ListBoxText.Tag = "first.person@" + App.ActiveClient.TenantDomain + "\nsecond.person@" + App.ActiveClient.TenantDomain;
            NoteList(null, null, false);
            if (!_listOpen)
            {
                _listOpen = true;
                SearchCard.Visibility = Visibility.Collapsed;
                ListCard.Visibility = Visibility.Visible;
                Fit();
                Motion.Enter(ListCard, 0, 12, 200);
            }
            SyncList();
            FocusFirst();
        }

        private void CloseList()
        {
            _resolve++;
            _resolving = false;
            NoteList(null, null, false);
            if (!_listOpen) return;
            _listOpen = false;
            ListCard.Visibility = Visibility.Collapsed;
            SearchCard.Visibility = Visibility.Visible;
            Fit();
            Motion.Enter(SearchCard, 0, 12, 200);
        }

        /// With large text or in a low window the list gets the room of everything that can be missed, and what still doesn't fit scrolls with the page.
        private void Fit()
        {
            bool low = ActualHeight > 0 && ActualHeight < 440, tight = low && _listOpen;
            double edge = tight ? 12 : 20, inside = tight ? 14 : 18;
            PickNote.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
            ListButton.Visibility = !_listOpen ? Visibility.Visible : tight ? Visibility.Collapsed : Visibility.Hidden;
            PickHead.Margin = new Thickness(0, 0, 0, tight ? 10 : 16);
            PickView.Margin = new Thickness(24, edge, 24, edge);
            ListCard.Padding = new Thickness(20, inside, 20, inside);
            ListTitle.Visibility = tight && _asked.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            ListScroll.Margin = new Thickness(0, ListTitle.Visibility == Visibility.Visible ? 10 : 0, 0, 0);
            bool crowded = tight || _asked.Count > 0 || ActualHeight < 520 && ListNote.Visibility == Visibility.Visible;
            ListHelp.Visibility = crowded ? Visibility.Collapsed : Visibility.Visible;
            double note = low && PermissionNote.Visibility == Visibility.Visible ? PermissionNote.ActualHeight + PermissionNote.Margin.Bottom : 0;
            PickView.Height = Math.Max(0, ActualHeight - 2 * edge + note);
        }

        private void List_TextChanged(object sender, TextChangedEventArgs e) { SyncList(); }

        /// Another text in the field. No tick from the last one stays.
        private void ClearList(string text)
        {
            _asked = new List<AskedPerson>();
            _kept = new List<AskedPerson>();
            if (text.Length == 0) Empty(ListBoxText); else ListBoxText.Text = text;
            SyncList();
        }

        /// The people in the text. unclear is set, and nobody is returned, if it is a table and more than one column could be the right one.
        /// leftOut gets the sender and the receivers of a pasted email, unsure the ones who are only mentioned in a sentence.
        private static List<string> Addresses(string text, out string unclear, List<string> leftOut = null, List<Mention> unsure = null)
        {
            unclear = null;
            try { return UpnList.FromText(text, leftOut, unsure); }
            catch (InvalidDataException ex) { unclear = ex.Message; return new List<string>(); }
        }

        private void SyncList()
        {
            string unclear;
            List<string> mail = new List<string>();
            List<Mention> unsure = new List<Mention>();
            List<string> sure = Addresses(ListBoxText.Text, out unclear, mail, unsure);
            App.Draft.HasList = ListBoxText.Text.Trim().Length > 0;
            SyncAsked(sure, unsure);
            int n = unclear != null ? 0 : sure.Count + _asked.Count(a => a.IsLeaving), open = _asked.Count(a => !a.IsLeaving);
            string left = string.Join(", ", mail);
            if (unclear != null) NoteList("Which column has the people who are leaving?", unclear, false);
            else if (left.Length > 0 && (left != _leftOut || _asksColumn)) NoteLeftOut(mail, "Delete the line it is in to count it");
            else if (_asksColumn || (left.Length == 0 && _leftOut.Length > 0)) NoteList(null, null, false);
            _asksColumn = unclear != null;
            _leftOut = left;
            string count = n > 0 ? (n == 1 ? "1 address found" : n + " addresses found") : ListBoxText.Text.Trim().Length == 0 || unclear != null || open > 0 ? "" : "No addresses found in this text yet.";
            if (n > 0 && _asked.Count > 0) count = n + " to add" + (open > 0 ? ", " + open + " not ticked" : "");
            Live.Say(ListCount, count);
            AddListLabel.Text = _resolving ? "Looking them up" : n == 0 ? "Add people" : "Add " + People(n);
            AddListButton.IsEnabled = n > 0 && !_resolving;
            ListBoxText.IsReadOnly = _resolving;
            FileButton.IsEnabled = !_resolving;
            AskList.IsEnabled = AskAllButton.IsEnabled = !_resolving;
        }

        /// Shows who is only mentioned. A tick stays as long as that person's sentence is the same.
        private void SyncAsked(List<string> sure, List<Mention> unsure)
        {
            List<AskedPerson> now = unsure.Select(m => _asked.FirstOrDefault(a => a.Address == m.Address && a.Text == m.Text) ?? new AskedPerson(m)).ToList();
            HashSet<string> there = new HashSet<string>(sure.Concat(now.Select(a => a.Address)), StringComparer.OrdinalIgnoreCase);
            now.AddRange(_kept.Where(k => there.Add(k.Address)));
            List<AskedPerson> shown = AskList.ItemsSource as List<AskedPerson>;
            bool same = shown != null && now.SequenceEqual(shown), wasOpen = AskCard.Visibility == Visibility.Visible;
            _asked = now;
            if (!same)
            {
                AskList.ItemsSource = now;
                AskCard.Visibility = now.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Fit();
                AskAllButton.Visibility = now.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                if (now.Count > 0 && !wasOpen)
                {
                    Motion.Enter(AskCard, 0, 6, 180);
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ListScroll.ScrollToTop));      // after the field below got the focus and scrolled to itself
                }
            }
            string title = now.Count == 0 ? "" : now.Count > 1 ? "Which of these " + now.Count + " people are leaving?" : sure.Count > 0 ? "Is this person leaving too?" : "Is this person leaving?";
            if (AskTitle.Text != title) Live.Say(AskTitle, title);
            AskAllButton.Content = now.Count > 0 && now.All(a => a.IsLeaving) ? "Clear all" : "Select all";
        }

        private void Ask_Click(object sender, RoutedEventArgs e) { SyncList(); }

        private void AskAll_Click(object sender, RoutedEventArgs e)
        {
            bool all = !_asked.All(a => a.IsLeaving);
            foreach (AskedPerson a in _asked) a.IsLeaving = all;
            SyncList();
        }

        /// The sender and the receivers of a pasted email are hardly ever the ones who leave. They are named, so that nobody is forgotten.
        private void NoteLeftOut(List<string> mail, string next)
        {
            NoteList(mail.Count == 1 ? "1 address left out" : mail.Count + " addresses left out",
                "From the From, To and Cc lines of the email: " + string.Join(", ", mail) + ". Is one of them leaving? " + next + ", or add the person with the search.", false);
        }

        private void NoteList(string title, string text, bool failed)
        {
            bool news = title != null && (ListNoteTitle.Text != title || ListNoteText.Text != text);         // not on every key while the same note stays
            ListNote.Visibility = title == null ? Visibility.Collapsed : Visibility.Visible;
            ListNote.SetResourceReference(Border.BackgroundProperty, failed ? "DangerSoft" : "WarningSoft");
            ListNoteIcon.SetResourceReference(ForegroundProperty, failed ? "Danger" : "Warning");
            ListNoteIcon.Text = failed ? "\uE783" : "\uE7BA";
            ListNoteText.Text = text ?? "";
            ListNoteText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            Fit();
            ListNoteTitle.Text = title ?? "";
            if (news)
            {
                ReviewText.Announce(Announcer, title + ". " + text);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ListScroll.ScrollToTop));        // it stands above the field, which has the focus
            }
            if (title != null) Motion.Enter(ListNote, 0, 6, 180);
        }

        private async void AddList_Click(object sender, RoutedEventArgs e)
        {
            string unclear;
            List<string> addresses = Addresses(ListBoxText.Text, out unclear).Union(_asked.Where(a => a.IsLeaving).Select(a => a.Address), StringComparer.OrdinalIgnoreCase).ToList();
            List<string> open = _asked.Where(a => !a.IsLeaving).Select(a => a.Address).ToList();
            IEngineClient engine = App.Engine;
            if (unclear != null || addresses.Count == 0 || _resolving || engine == null || !App.IsConnected) return;
            int mine = ++_resolve;
            _resolving = true;
            NoteList(null, null, false);
            SyncList();
            ResolveResult answer = null;
            string failure = null;
            try { answer = await engine.ResolveUsersAsync(addresses); }
            catch (Exception ex) { failure = ex.Message; }
            if (mine != _resolve || App.Engine != engine) return;       // closed, or another tenant by now
            _resolving = false;
            if (failure != null || answer == null) { NoteList("The list couldn't be looked up", failure ?? "Try again.", true); SyncList(); return; }

            int added = 0, already = 0;
            string self = null;
            foreach (DirectoryUser u in answer.Found ?? new List<DirectoryUser>())
            {
                if (NewRow(u).IsSelf) self = u.Upn;
                else if (Find(u) != null) already++;
                else { App.Draft.Users.Add(u); added++; }
            }
            List<string> lost = answer.NotFound ?? new List<string>();
            KeepLost(addresses, lost);
            string summary = added == 0 ? "No one was added" : People(added) + " added";
            if (already > 0) summary += ", " + already + " already on the list";
            if (lost.Count == 0 && self == null)
            {
                App.Toast(added > 0 ? ToastKind.Success : ToastKind.Info, summary + "." + (open.Count == 0 ? "" : " Not ticked and not added: " + string.Join(", ", open) + "."));
                ClearList("");
                CloseList();
                FocusFirst();
                return;
            }
            // Leave only what still needs attention in the field, so a typo can be fixed and tried again.
            ClearList(string.Join(Environment.NewLine, lost));
            List<string> why = new List<string>();
            if (lost.Count > 0) why.Add("Not found in " + TenantLabel() + ": " + string.Join(", ", lost) + ". Correct " + (lost.Count == 1 ? "it" : "them") + " below and try again, or go back to search.");
            if (self != null) why.Add("You're signed in as " + self + ", so that account can't be offboarded.");
            if (open.Count > 0) why.Add("Not ticked and not added: " + string.Join(", ", open) + ".");
            NoteList(summary, string.Join(Environment.NewLine, why), false);
            SyncList();
        }

        /// The review, the results and a file in the run folder name the addresses nobody has, so that no leaver is forgotten.
        /// One that was in the field and is gone from it now was corrected or taken out by the technician.
        private void KeepLost(List<string> asked, List<string> lost)
        {
            ObservableCollection<string> kept = App.Draft.NotFound;
            foreach (string a in kept.Where(k => asked.Contains(k, StringComparer.OrdinalIgnoreCase) || _lost.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) kept.Remove(a);
            foreach (string a in lost) if (!kept.Contains(a, StringComparer.OrdinalIgnoreCase)) kept.Add(a);
            _lost = lost.ToList();
        }

        private void File_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a list of people", Filter = "Lists (*.csv;*.txt)|*.csv;*.txt", CheckFileExists = true };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) LoadFile(dialog.FileName);
        }

        private async void LoadFile(string path)
        {
            string name = Path.GetFileName(path), failure = null;
            List<string> found = null, mail = new List<string>();
            List<Mention> unsure = new List<Mention>();
            int mine = ++_resolve;
            try { found = await Task.Run(() => UpnList.FromFile(path, mail, unsure)); }
            catch (Exception ex) { failure = ex.Message; }
            if (mine != _resolve || !_listOpen) return;
            if (failure != null) { NoteList("Couldn't read " + name, failure, true); return; }
            if (found.Count == 0 && mail.Count == 0 && unsure.Count == 0) { NoteList("No addresses in " + name, "The file needs a column or lines with sign-in addresses, like name@" + App.ActiveClient.TenantDomain + ".", false); return; }
            NoteList(null, null, false);
            string unclear;
            _kept = _asked.Concat(unsure.Where(m => !_asked.Any(a => a.Address.Equals(m.Address, StringComparison.OrdinalIgnoreCase))).Select(m => new AskedPerson(m))).ToList();
            ListBoxText.Text = string.Join(Environment.NewLine, Addresses(ListBoxText.Text, out unclear).Union(found, StringComparer.OrdinalIgnoreCase));
            SyncList();
            if (mail.Count > 0) NoteLeftOut(mail, "Type the address below");
            ListBoxText.Focus();
        }

        private static string DroppedList(DragEventArgs e)
        {
            string[] files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
            return files == null ? null : files.FirstOrDefault(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        }

        private void List_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;       // dragged text: the text field handles it
            e.Effects = DroppedList(e) != null && !_resolving ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void List_Drop(object sender, DragEventArgs e)
        {
            string file = DroppedList(e);
            if (file == null || _resolving) return;
            e.Handled = true;
            LoadFile(file);
        }
    }
}

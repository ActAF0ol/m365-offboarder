using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views
{
    /// Past runs. Wide: list and detail side by side. Narrow: the detail replaces the list.
    public partial class HistoryPage : UserControl
    {
        private const double CompactBelow = 820;

        private List<HistoryEntry> _all = new List<HistoryEntry>();
        private HistoryCopies _copies = new HistoryCopies(new List<HistoryEntry>());
        private HistoryDetail _detail;
        private bool _compact, _detailOpen, _filling, _removed, _finishing;
        private int _loadNo;
        private string _wanted, _wantedCopy;                   // the run to open as soon as the list is there, and the OneDrive copy to show in it
        private bool _wantCopies;                              // the same for all runs with an open copy

        public HistoryPage()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += delegate { AppState.Current.HistoryChanged -= Reload; AppState.Current.PropertyChanged -= OnAppState; };
            SizeChanged += delegate { Arrange(); };
        }

        private void Heading_Loaded(object sender, RoutedEventArgs e) { NewerAutomation.Set((DependencyObject)sender, "HeadingLevel", "Level1"); }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AppState.Current.HistoryChanged -= Reload;
            AppState.Current.HistoryChanged += Reload;
            AppState.Current.PropertyChanged -= OnAppState;
            AppState.Current.PropertyChanged += OnAppState;
            NameStart();
            _detail = null;                                    // files and client colours may have changed since the last visit
            Arrange();
            Reload();
        }

        /// Opens one run, whatever is searched for or on screen now.
        public void Open(string runId) { Open(runId, null); }

        /// copy: the CopyRecord.Key of the OneDrive copy to bring into view.
        public void Open(string runId, string copy)
        {
            _wanted = runId;
            _wantedCopy = copy;
            _wantCopies = false;
            if (IsLoaded) Reload();
        }

        /// Lists only the runs with a OneDrive copy that still has to be checked.
        public void OpenCopies()
        {
            _wantCopies = true;
            _wanted = _wantedCopy = null;
            if (IsLoaded) Reload();
        }

        // ------------------------------------------------------------ loading and filtering

        private async void Reload()
        {
            int mine = ++_loadNo;
            IHistoryStore store = AppState.Current.HistoryStore;
            List<HistoryEntry> list = null;
            string error = null;
            try { list = await Task.Run<List<HistoryEntry>>(delegate { return store.Load(); }); }
            catch (Exception ex) { error = ex.Message; }
            if (mine != _loadNo) return;

            LoadError.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
            if (error != null)
            {
                LoadErrorText.Text = error;
                Body.Visibility = Visibility.Collapsed;
                Empty.Visibility = Visibility.Collapsed;
                return;
            }
            _all = (list ?? new List<HistoryEntry>()).Where(x => x != null).OrderByDescending(x => x.StartedUtc).ToList();
            _copies = new HistoryCopies(_all);
            Empty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Body.Visibility = _all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            FillClients();
            OpenOnly.Content = "Only open OneDrive copies (" + _copies.Open.Count.ToString("N0") + ")";
            OpenOnly.Visibility = _copies.Open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_copies.Open.Count == 0) OpenOnly.IsChecked = false;
            bool open = _wanted != null && _all.Any(x => x.RunId == _wanted), copies = _wantCopies && _copies.Open.Count > 0;
            if (open || copies) { _filling = true; ClientBox.SelectedIndex = 0; SearchBox.Text = ""; OpenOnly.IsChecked = copies; _filling = false; }
            if (copies) { _detail = null; _detailOpen = false; }
            ApplyFilter();
            string copy = open ? _wantedCopy : null;
            _wanted = _wantedCopy = null;
            _wantCopies = false;
            if (_removed)                                   // the button that was pressed went with its run
            {
                _removed = false;
                if (_all.Count == 0) Empty.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); else if (ListPane.Visibility == Visibility.Visible) FocusRun();
            }
            if (open && _compact) { if (_detailOpen) BackButton.Focus(); else OpenDetail(); }
            else if (open || copies) FocusRun();
            if (copy != null) ShowCopy(copy);
        }

        /// In a run with many people the copy can be far down, and a finished one is folded away with the person's steps.
        private void ShowCopy(string key)
        {
            HistoryPerson who = _detail == null ? null : _detail.AllPeople.FirstOrDefault(p => p.Copy != null && p.Copy.Key == key);
            if (who != null && !who.ShowCopy) who.IsOpen = true;
            UpdateLayout();
            FrameworkElement part = Find(DetailContent, delegate(FrameworkElement el) { HistoryCopy c = el.DataContext as HistoryCopy; return c != null && c.Key == key; });
            if (part != null) part.BringIntoView();
        }

        private static FrameworkElement Find(DependencyObject root, Predicate<FrameworkElement> right)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                FrameworkElement el = child as FrameworkElement;
                FrameworkElement hit = el != null && right(el) ? el : Find(child, right);
                if (hit != null) return hit;
            }
            return null;
        }

        private void FocusRun()
        {
            Runs.UpdateLayout();
            ListBoxItem item = Runs.SelectedItem == null ? null : Runs.ItemContainerGenerator.ContainerFromItem(Runs.SelectedItem) as ListBoxItem;
            if (item != null) item.Focus(); else Runs.Focus();
        }

        private void FillClients()
        {
            HistoryClient old = ClientBox.SelectedItem as HistoryClient;
            List<HistoryClient> items = _all.GroupBy(HistoryText.ClientKey)
                .Select(g => new HistoryClient { Key = g.Key, Name = HistoryText.ClientName(g.First()), Accent = HistoryText.Accent(g.First()) })
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            ClientBox.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            items.Insert(0, new HistoryClient { Name = "All clients" });
            _filling = true;
            ClientBox.ItemsSource = items;
            ClientBox.SelectedItem = (old == null ? null : items.FirstOrDefault(c => c.Key == old.Key)) ?? items[0];
            _filling = false;
        }

        private void ApplyFilter()
        {
            HistoryClient client = ClientBox.SelectedItem as HistoryClient;
            string key = client == null ? null : client.Key;
            string[] words = SearchBox.Text.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            bool openOnly = OpenOnly.IsChecked == true;
            List<HistoryEntry> hits = _all.Where(x => (key == null || HistoryText.ClientKey(x) == key) && HistoryText.Matches(x, words)
                && (!openOnly || _copies.In(x).Count > 0)).ToList();

            List<object> rows = new List<object>();
            DateTime day = DateTime.MinValue;
            foreach (HistoryEntry x in hits)
            {
                DateTime at = HistoryText.Local(x.StartedUtc);
                if (rows.Count == 0 || at.Date != day) { day = at.Date; rows.Add(new HistoryDay { Title = HistoryText.Day(day) }); }
                rows.Add(new HistoryRow(x, at, words, _copies.In(x)));
            }

            bool filtered = key != null || words.Length > 0 || openOnly;
            CountText.Text = filtered ? hits.Count.ToString("N0") + " of " + HistoryText.Count(_all.Count, "run", "runs") : HistoryText.Count(_all.Count, "run", "runs");
            NoMatch.Visibility = _all.Count > 0 && hits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearSearch.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            string wanted = _wanted ?? (_detail == null ? null : _detail.Entry.RunId);
            HistoryRow select = rows.OfType<HistoryRow>().FirstOrDefault(r => r.Entry.RunId == wanted);
            if (select == null) { _detailOpen = false; select = rows.OfType<HistoryRow>().FirstOrDefault(); }
            _filling = true;
            Runs.ItemsSource = rows;
            Runs.SelectedItem = select;
            _filling = false;
            if (select != null) Runs.ScrollIntoView(select);
            Show(select, false);
            Arrange();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded && !_filling) ApplyFilter(); }
        private void ClientBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_filling) ApplyFilter(); }
        private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; SearchBox.Focus(); }
        private void OpenOnly_Click(object sender, RoutedEventArgs e) { ApplyFilter(); }
        private void ClearFilters_Click(object sender, RoutedEventArgs e)
        {
            _filling = true; ClientBox.SelectedIndex = 0; OpenOnly.IsChecked = false; _filling = false;
            if (SearchBox.Text.Length > 0) SearchBox.Text = ""; else ApplyFilter();
        }
        private void Retry_Click(object sender, RoutedEventArgs e) { Reload(); }

        /// Without a client there is nobody to offboard yet.
        private static bool NoClient { get { return AppState.Current.ActiveClient == null; } }
        private void NameStart() { StartButton.Content = NoClient ? "Go to Clients" : "Offboard someone"; }
        private void Start_Click(object sender, RoutedEventArgs e) { AppState.Current.Navigate(NoClient ? "clients" : "offboard"); }
        private void OnAppState(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "ActiveClient") Dispatcher.BeginInvoke(new Action(NameStart));
            if (e.PropertyName == "IsRunning") Dispatcher.BeginInvoke(new Action(delegate { if (_detail != null) foreach (HistoryPerson p in _detail.AllPeople) if (p.Copy != null) p.Copy.RunChanged(); }));
        }

        // ------------------------------------------------------------ list and layout

        private void Runs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_filling || !(Runs.SelectedItem is HistoryRow)) return;
            Show((HistoryRow)Runs.SelectedItem, true);
        }

        private void Runs_MouseUp(object sender, MouseButtonEventArgs e)
        {
            DependencyObject d = e.OriginalSource as DependencyObject;
            while (d is Visual && !(d is ListBoxItem) && d != Runs) d = VisualTreeHelper.GetParent(d);
            ListBoxItem item = d as ListBoxItem;
            if (item != null && item.DataContext is HistoryRow) OpenDetail();
        }

        private void Runs_KeyDown(object sender, KeyEventArgs e)
        {
            if ((e.Key == Key.Enter || e.Key == Key.Space) && Runs.SelectedItem is HistoryRow) { OpenDetail(); e.Handled = _compact; }
        }

        private void OpenDetail()
        {
            if (!_compact || _detailOpen) return;
            _detailOpen = true;
            Arrange();
            Motion.Enter(DetailPane, 24, 0);
            UpdateLayout();                                    // the first time, its content is only made now
            BackButton.Focus();
        }

        private void Back_Click(object sender, RoutedEventArgs e) { CloseDetail(); }

        private void CloseDetail()
        {
            _detailOpen = false;
            Arrange();
            Motion.Enter(ListPane, -24, 0);
            FocusRun();
        }

        private void Page_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && Body.Visibility == Visibility.Visible)
            {
                if (_compact && _detailOpen) CloseDetail();
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _compact && _detailOpen) { CloseDetail(); e.Handled = true; }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && SearchBox.Text.Length > 0) { SearchBox.Text = ""; e.Handled = true; }
        }

        private void Arrange()
        {
            if (ActualWidth <= 0) return;
            _compact = ActualWidth < CompactBelow;
            Root.Margin = _compact ? new Thickness(20, 20, 20, 16) : new Thickness(32, 28, 32, 28);
            bool list = !_compact || !_detailOpen, detail = !_compact || _detailOpen;
            ListPane.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
            DetailPane.Visibility = detail && _detail != null ? Visibility.Visible : Visibility.Collapsed;
            BackButton.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
            GridLength none = new GridLength(0), rest = new GridLength(1, GridUnitType.Star);
            ListCol.Width = _compact ? (list ? rest : none) : new GridLength(Math.Max(330, Math.Min(420, ActualWidth * 0.37)));
            GapCol.Width = _compact ? none : new GridLength(20);
            DetailCol.Width = detail ? rest : none;
        }

        // ------------------------------------------------------------ detail

        private void Show(HistoryRow row, bool animate)
        {
            if (row == null) { _detail = null; DetailPane.DataContext = null; Arrange(); return; }
            if (_detail != null && _detail.Entry.RunId == row.Entry.RunId) { _detail.SetCopies(row.Entry, _copies); return; }       // keep what is expanded
            _detail = new HistoryDetail(row, _copies);
            DetailPane.DataContext = _detail;
            DetailScroll.ScrollToTop();
            Arrange();
            if (animate && DetailPane.IsVisible) Motion.Enter(DetailContent, 0, 8, 180);
            CheckFiles(_detail);
        }

        /// Looks at the disk in the background: an output folder on a disconnected network drive can take many seconds to answer.
        private static async void CheckFiles(HistoryDetail d)
        {
            RunResult r = d.Entry.Result ?? new RunResult();
            List<HistoryPerson> people = d.AllPeople;
            bool csv = false, log = false, folder = false;
            bool[] snaps = new bool[people.Count];
            await Task.Run(delegate
            {
                csv = RecordFiles.FileExists(r.StatusCsv);
                log = RecordFiles.FileExists(r.ErrorLog);
                folder = RecordFiles.FolderExists(d.Entry.OutputFolder);
                for (int i = 0; i < snaps.Length; i++) snaps[i] = RecordFiles.FileExists(people[i].SnapshotFile);
            });
            d.HasCsv = csv; d.HasErrorLog = log; d.HasFolder = folder;
            for (int i = 0; i < snaps.Length; i++) people[i].HasSnapshot = snaps[i];
            d.FilesNote = csv || log || folder || snaps.Any(x => x) ? null
                : string.IsNullOrEmpty(d.Entry.OutputFolder) ? "This run didn't save any files."
                : "The files from this run are no longer in " + d.Entry.OutputFolder;
        }

        private void OpenCsv_Click(object sender, RoutedEventArgs e) { if (_detail != null && _detail.Entry.Result != null) OpenFile(_detail.Entry.Result.StatusCsv); }
        private void OpenLog_Click(object sender, RoutedEventArgs e) { if (_detail != null && _detail.Entry.Result != null) OpenFile(_detail.Entry.Result.ErrorLog); }
        private void OpenFolder_Click(object sender, RoutedEventArgs e) { if (_detail != null) Report(RecordFiles.OpenFolder(_detail.Entry.OutputFolder)); }
        private void OpenSnapshot_Click(object sender, RoutedEventArgs e)
        {
            HistoryPerson p = ((FrameworkElement)sender).DataContext as HistoryPerson;
            if (p != null) OpenFile(p.SnapshotFile);
        }
        private void OpenSharePoint_Click(object sender, RoutedEventArgs e)
        {
            HistoryPerson p = ((FrameworkElement)sender).DataContext as HistoryPerson;
            if (p != null) Report(RecordFiles.OpenWeb(p.WebUrl));
        }

        // ------------------------------------------------------------ OneDrive copies

        private static HistoryCopy CopyOf(object sender) { return ((FrameworkElement)sender).DataContext as HistoryCopy; }

        private void OpenCopy_Click(object sender, RoutedEventArgs e)
        {
            HistoryCopy c = CopyOf(sender);
            if (c != null) Report(RecordFiles.OpenWeb(c.Url));
        }

        private void LaterRun_Click(object sender, RoutedEventArgs e)
        {
            HistoryCopy c = CopyOf(sender);
            if (c != null && c.Later != null) Open(c.Later.RunId, c.Key);
        }

        /// Leads to the Review page. Nothing runs before the technician starts it there.
        private async void FinishCopy_Click(object sender, RoutedEventArgs e)
        {
            HistoryCopy c = CopyOf(sender);
            if (_finishing || c == null || !c.CanFinish || !c.Idle) return;
            string error = null;
            _finishing = true;
            try { await AppState.Current.FinishCopyAsync(c.Open); }
            catch (Exception ex) { error = ex.Message; }
            _finishing = false;
            if (error != null && AppState.Current.Dialogs != null) await AppState.Current.Dialogs.AlertAsync("The copy can't be checked now", error);
        }

        private void OpenFile(string path) { Report(RecordFiles.OpenFile(path)); }
        private void Report(string error)
        {
            if (error == null) return;
            AppState.Current.Toast(ToastKind.Warning, error);
            if (_detail != null) CheckFiles(_detail);
        }

        private void Steps_VisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue && IsLoaded) Motion.Enter((FrameworkElement)sender, 0, -6, 160);
        }

        private async void Remove_Click(object sender, RoutedEventArgs e)
        {
            HistoryDetail d = _detail;
            if (d == null || AppState.Current.Dialogs == null) return;
            string where = string.IsNullOrEmpty(d.Entry.OutputFolder) ? "" : " in " + d.Entry.OutputFolder;
            string title = "Remove this run from the history?", copies = _copies.LostWith(d.Entry, ref title);
            bool ok = await AppState.Current.Dialogs.ConfirmAsync(title, copies + "This removes the " + d.ClientName + " run from " + d.WhenText + " from the list. The files it saved stay on disk" + where
                + ". Nothing changes in Microsoft 365.", "Remove from history", true);
            if (!ok) return;
            try { AppState.Current.DeleteRun(d.Entry.RunId); }
            catch (Exception ex) { AppState.Current.Toast(ToastKind.Error, "Couldn't remove the run: " + ex.Message); return; }

            List<HistoryRow> rows = Runs.Items.OfType<HistoryRow>().ToList();            // move to the neighbour, not back to the top
            int i = rows.FindIndex(r => r.Entry.RunId == d.Entry.RunId);
            HistoryRow next = i < 0 ? null : i + 1 < rows.Count ? rows[i + 1] : i > 0 ? rows[i - 1] : null;
            _detailOpen = false;
            _detail = null;
            if (next != null) Show(next, false);
            AppState.Current.Toast(ToastKind.Success, "Removed from the history. The files are still on disk.");
            _removed = true;
            Reload();
        }
    }

    // ---------------------------------------------------------------- opening files (also used by Settings)

    /// Opens only what a run can have written: plain-text files that still exist, folders, and web links. Methods return null or what went wrong.
    internal static class RecordFiles
    {
        private static readonly string[] Types = { ".csv", ".json", ".txt", ".log" };     // never something Windows would execute

        public static bool FileExists(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && Path.IsPathRooted(path)
                    && Types.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && File.Exists(path);
            }
            catch (Exception) { return false; }
        }

        public static bool FolderExists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && Path.IsPathRooted(path) && Directory.Exists(path); }
            catch (Exception) { return false; }
        }

        public static string WebUrl(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.AbsoluteUri : null;
        }

        public static string OpenFile(string path)
        {
            if (!FileExists(path)) return "That file is no longer there.";
            try { Launch(path); return null; }
            catch (Exception)
            {
                // No program is set for .json or .csv on this computer
                try { using (Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = false })) { } return null; }
                catch (Exception ex) { return "Couldn't open the file: " + ex.Message; }
            }
        }

        public static string OpenFolder(string path)
        {
            if (!FolderExists(path)) return "That folder is no longer there.";
            try { Launch(path.TrimEnd('\\', '/') + "\\"); return null; }      // the trailing \ means "the folder", never a program of the same name
            catch (Exception ex) { return "Couldn't open the folder: " + ex.Message; }
        }

        public static string OpenWeb(string url)
        {
            string safe = WebUrl(url);
            if (safe == null) return "That isn't a web address.";
            try { Launch(safe); return null; }
            catch (Exception ex) { return "Couldn't open the link: " + ex.Message; }
        }

        private static void Launch(string target) { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } }
    }

    // ---------------------------------------------------------------- words

    internal static class HistoryText
    {
        public static string ClientKey(HistoryEntry x) { return string.IsNullOrEmpty(x.ProfileId) ? "name:" + x.ClientName : x.ProfileId; }
        public static string ClientName(HistoryEntry x) { return string.IsNullOrWhiteSpace(x.ClientName) ? (string.IsNullOrWhiteSpace(x.TenantDomain) ? "Unknown client" : x.TenantDomain) : x.ClientName; }
        /// The client's colour, or null when the profile was deleted.
        public static string Accent(HistoryEntry x)
        {
            ClientProfile p = string.IsNullOrEmpty(x.ProfileId) ? null : AppState.Current.Clients.FirstOrDefault(c => c.Id == x.ProfileId);
            return p == null ? null : string.IsNullOrEmpty(p.Accent) ? "#0F7C8A" : p.Accent;
        }

        public static List<UserResult> People(HistoryEntry x)
        {
            return x.Result == null || x.Result.Users == null ? new List<UserResult>() : x.Result.Users.Where(u => u != null).ToList();
        }
        public static string PersonName(UserResult u) { return !string.IsNullOrWhiteSpace(u.DisplayName) ? u.DisplayName : string.IsNullOrWhiteSpace(u.Upn) ? "Unknown person" : u.Upn; }

        private static bool Has(string text, string word) { return text != null && CultureInfo.CurrentCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0; }
        public static bool PersonMatches(UserResult u, string[] words) { return words.Length > 0 && words.All(w => Has(u.DisplayName, w) || Has(u.Upn, w)); }
        /// Every word must be found in the client or in one person, so "contoso priya" works.
        public static bool Matches(HistoryEntry x, string[] words)
        {
            string[] rest = words.Where(w => !Has(x.ClientName, w) && !Has(x.TenantDomain, w)).ToArray();
            return rest.Length == 0 || People(x).Any(u => PersonMatches(u, rest));
        }

        public static DateTime Local(DateTime t) { return t.Kind == DateTimeKind.Local ? t : DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime(); }
        public static string Day(DateTime d)
        {
            if (d == DateTime.Today) return "Today";
            if (d == DateTime.Today.AddDays(-1)) return "Yesterday";
            return d.Year == DateTime.Today.Year ? d.ToString("dddd") + ", " + d.ToString("m") : d.ToString("D");
        }
        public static string When(DateTime at)
        {
            string day = Day(at.Date);
            return (day == "Today" || day == "Yesterday" ? day.ToLowerInvariant() : day) + " at " + at.ToString("t");
        }
        /// "today at 3:14 PM", "on Friday, December 25 at 3:14 PM"
        public static string On(DateTime utc)
        {
            DateTime at = Local(utc);
            return (at.Date == DateTime.Today || at.Date == DateTime.Today.AddDays(-1) ? "" : "on ") + When(at);
        }
        public static string Duration(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "";
            if (seconds < 1) return "under 1 s";
            TimeSpan t = TimeSpan.FromSeconds(Math.Round(Math.Min(seconds, 8640000)));
            if (t.TotalSeconds < 60) return t.Seconds + " s";
            if (t.TotalMinutes < 60) return t.Minutes + " min" + (t.Seconds > 0 ? " " + t.Seconds + " s" : "");
            return (int)t.TotalHours + " h" + (t.Minutes > 0 ? " " + t.Minutes + " min" : "");
        }
        public static string Count(int n, string one, string many) { return n.ToString("N0") + " " + (n == 1 ? one : many); }
        public static string Capital(string s) { return s.Length == 0 ? s : char.ToUpper(s[0]) + s.Substring(1); }
    }

    /// What happened, worst first. Never says "done" unless every recorded step was.
    internal class HistoryTally
    {
        public int Failed, Partly, Unfinished, Skipped, NotReached, Done, Nothing, UploadFailed;
        public int NotStarted;          // people for whom no step ran
        public int Unrecorded;          // people without any record, in a run that wasn't stopped
        public bool Cancelled;
        /// Steps that ran. A skipped step did nothing, so it never counts as one.
        public int Steps { get { return Failed + Partly + Unfinished + Done + Nothing; } }
        private readonly int _people;

        /// Did the run end before this step? The words come from Engine.Run.ps1 (OffRunStopText) and from AppState.InterruptedRun.
        /// The last one is step 18 when Stop came before the copy began (Engine.Copy.ps1).
        private static bool Stopped(ActionResult a)
        {
            return a.Message == "Stopped before this step" || a.Message == "Not run: the run was interrupted." || (a.ActionId == Copies.Step && (a.Message ?? "").StartsWith("You pressed Stop before the copy", StringComparison.Ordinal));
        }

        public HistoryTally(IEnumerable<UserResult> users, bool cancelled)
        {
            Cancelled = cancelled;
            foreach (UserResult u in users)
            {
                List<ActionResult> list = u.Actions ?? new List<ActionResult>();
                _people++;
                if (list.Count == 0 && !cancelled) Unrecorded++;
                else if (list.All(a => HistoryStep.Normal(a) == "skipped")) NotStarted++;
                if (!string.IsNullOrWhiteSpace(u.SharePointError)) UploadFailed++;
                foreach (ActionResult a in list)
                    switch (HistoryStep.Normal(a))
                    {
                        case "failed": Failed++; break;
                        case "warning": Partly++; break;
                        case "skipped": if (Stopped(a)) NotReached++; else Skipped++; break;
                        case "success": Done++; break;
                        case "nothing": Nothing++; break;
                        default: Unfinished++; break;
                    }
            }
        }

        public bool HasProblem { get { return Failed + Partly + Unfinished + UploadFailed + NotStarted + NotReached + Unrecorded > 0; } }
        public string State { get { return Failed > 0 ? "failed" : (HasProblem && (Unrecorded < _people || UploadFailed > 0)) || Cancelled ? "warning" : Steps == 0 ? "" : Skipped > 0 ? "skipped" : "success"; } }

        public string Text(int max)
        {
            List<string> p = new List<string>();
            if (Failed > 0) p.Add(HistoryText.Count(Failed, "step", "steps") + " failed");
            if (Cancelled) p.Add("stopped early");
            if (NotStarted > 0) p.Add(_people == 1 ? "not started" : HistoryText.Count(NotStarted, "person", "people") + " not started");
            if (Unfinished > 0) p.Add(HistoryText.Count(Unfinished, "step", "steps") + " didn't finish");
            if (UploadFailed > 0) p.Add(UploadFailed == 1 ? "SharePoint upload failed" : UploadFailed + " SharePoint uploads failed");
            if (Unrecorded > 0 && Unrecorded < _people) p.Add("nothing recorded for " + HistoryText.Count(Unrecorded, "person", "people"));
            if (Partly > 0) p.Add(HistoryText.Count(Partly, "step", "steps") + " partly done");
            if (p.Count == 0) p.Add(Steps == 0 ? "no steps recorded" : Skipped > 0 ? "done, " + HistoryText.Count(Skipped, "step", "steps") + " skipped" : "all " + HistoryText.Count(Steps, "step", "steps") + " done");
            if (Steps == 1 && p[0] == "all 1 step done") p[0] = "1 step done";
            return HistoryText.Capital(string.Join(", ", p.Take(max)));
        }
    }

    // ---------------------------------------------------------------- OneDrive copies

    /// The copies in the history: which run has the last word on each, and which still have to be checked.
    internal class HistoryCopies
    {
        private static readonly List<OpenCopy> None = new List<OpenCopy>();
        private readonly List<HistoryEntry> _all;
        private readonly Dictionary<string, List<HistoryEntry>> _runs = new Dictionary<string, List<HistoryEntry>>();       // by CopyRecord.Key, newest first
        private readonly Dictionary<string, List<OpenCopy>> _open = new Dictionary<string, List<OpenCopy>>();               // by run

        public List<OpenCopy> Open { get; private set; }

        public HistoryCopies(List<HistoryEntry> all)
        {
            _all = all;
            Open = Copies.Open(all);
            foreach (OpenCopy c in Open)
            {
                if (!_open.ContainsKey(c.Entry.RunId)) _open[c.Entry.RunId] = new List<OpenCopy>();
                _open[c.Entry.RunId].Add(c);
            }
            foreach (HistoryEntry x in all.OrderByDescending(x => x.StartedUtc))
                foreach (UserResult u in HistoryText.People(x).Where(IsCopy))
                {
                    if (!_runs.ContainsKey(u.Copy.Key)) _runs[u.Copy.Key] = new List<HistoryEntry>();
                    _runs[u.Copy.Key].Add(x);
                }
        }

        public static bool IsCopy(UserResult u) { return u.Copy != null && !string.IsNullOrEmpty(u.Copy.TargetFolderId); }

        public List<OpenCopy> In(HistoryEntry x) { List<OpenCopy> c; return _open.TryGetValue(x.RunId, out c) ? c : None; }
        public List<HistoryEntry> RunsOf(CopyRecord c) { return _runs[c.Key]; }

        public static ClientProfile Client(HistoryEntry x)
        {
            return Copies.ClientOf(x, AppState.Current.Clients, AppState.Current.DemoForced);
        }

        /// Did the run leave this person's licenses because of the copy? The words come from Get-OffCopyLicenseReason in Engine.Copy.ps1.
        public static bool LicensesWait(UserResult u)
        {
            return u.Copy.State != CopyRecord.Done && u.Actions != null
                && u.Actions.Any(a => a != null && a.ActionId == 13 && HistoryStep.Normal(a) == "skipped" && (a.Message ?? "").IndexOf("OneDrive copy", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// The first paragraphs of the question before a run is removed: what nobody will be reminded of any more. "" and the same title when no copy depends on it.
        public string LostWith(HistoryEntry x, ref string title)
        {
            List<OpenCopy> after = Copies.Open(_all.Where(e => e.RunId != x.RunId));
            List<OpenCopy> lost = In(x).Where(c => !after.Any(a => a.Copy.Key == c.Copy.Key)).ToList();
            // An earlier run gets the last word again, and it doesn't know how the copy went on
            List<OpenCopy> again = after.Where(a => !Open.Any(c => c.Copy.Key == a.Copy.Key)).ToList();
            if (lost.Count > 0) title = "Remove the only record of " + (lost.Count == 1 ? "this OneDrive copy?" : lost.Count.ToString("N0") + " OneDrive copies?");

            string text = "";
            if (lost.Count > 0)
                text += "The OneDrive " + (lost.Count == 1 ? "copy of " : "copies of ") + Names(lost) + (lost.Count == 1 ? " is" : " are") + " not checked yet. Without this run the app "
                    + (lost.Any(c => Copies.Has(Client(c.Entry))) ? "can't check " + (lost.Count == 1 ? "it" : "them") + " any more and " : "") + "no longer reminds anybody" + (lost.Any(c => LicensesWait(c.User)) ? ", and the licenses stay until somebody removes them" : "") + ".\n\n";
            if (again.Count > 0)
                text += "An earlier run has the OneDrive " + (again.Count == 1 ? "copy of " : "copies of ") + Names(again) + " too, but it doesn't know how that went on. Without this run the app will remind you of "
                    + (again.Count == 1 ? "it" : "them") + " again.\n\n";
            return text;
        }

        private static string Names(List<OpenCopy> copies) { return Steps.ReviewText.Some(copies.Select(c => HistoryText.PersonName(c.User)).ToList(), 5); }
    }

    /// What the details of a run say about one person's OneDrive copy. Only the newest run that knows it offers something to do.
    public class HistoryCopy : ObservableObject
    {
        private bool _notesOpen;

        public string Key { get; private set; }
        public string Person { get; private set; }
        public OpenCopy Open { get; private set; }             // null = nothing left to do here
        public HistoryEntry Later { get; private set; }        // the newest run that knows this copy, null = this one
        public string BrushKey { get; private set; }
        public string Title { get; private set; }
        public string Facts { get; private set; }
        public List<string> Details { get; private set; }
        public string Url { get; private set; }
        public bool HasUrl { get { return Url != null; } }
        public bool HasLater { get { return Later != null; } }

        public bool CanFinish { get; private set; }
        public bool Idle { get { return !AppState.Current.IsRunning; } }
        public string FinishTip { get { return Idle ? null : "Available when the run finishes"; } }
        public void RunChanged() { Raise("Idle"); Raise("FinishTip"); }

        public List<string> Notes { get; private set; }
        public bool HasNotes { get { return Notes.Count > 0; } }
        public bool NotesOpen { get { return _notesOpen; } set { if (Set(ref _notesOpen, value)) Raise("NotesButton"); } }
        public string NotesButton { get { return (NotesOpen ? "Hide " : "Show ") + HistoryText.Count(Notes.Count, "note", "notes") + " about the files"; } }

        // For screen readers: what the button says, and whom it is about
        public string FinishName { get { return "Check the copy and finish, " + Person; } }
        public string FolderName { get { return "Open the folder, " + Person; } }
        public string LaterName { get { return "Show the later run, " + Person; } }

        internal HistoryCopy(HistoryEntry run, UserResult u, HistoryCopies all)
        {
            CopyRecord c = u.Copy;
            List<HistoryEntry> runs = all.RunsOf(c);
            Key = c.Key;
            Person = HistoryText.PersonName(u);
            Open = all.In(run).FirstOrDefault(o => o.Copy.Key == Key);
            Later = runs[0].RunId == run.RunId ? null : runs[0];
            Url = RecordFiles.WebUrl(c.FolderUrl);
            Notes = (c.Notes ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

            bool done = c.State == CopyRecord.Done;
            ActionResult step = (u.Actions ?? new List<ActionResult>()).FirstOrDefault(a => a != null && a.ActionId == Copies.Step);
            bool failed = step != null && (HistoryStep.Normal(step) == "failed" || HistoryStep.Normal(step) == "");
            bool? on = failed ? false : RunWords.GoesOn(step == null ? null : step.Message);
            Title = done ? (c.Missing > 0 ? "Finished without " + RunWords.Left(c.Missing) + ", checked" : (c.Notes ?? new List<string>()).Any(n => (n ?? "").Contains("only the number was compared")) ? "Finished, only the number of files was compared" : "All files copied and checked") + (c.CheckedUtc == null ? "" : " " + HistoryText.On(c.CheckedUtc.Value))
                : c.CheckedUtc == null ? "Not finished: nobody has compared the files yet"
                : (on == true ? "Still copying when last looked at, " : "Not finished when last looked at, ") + HistoryText.When(HistoryText.Local(c.CheckedUtc.Value));
            BrushKey = Later != null ? "Ink3" : done && c.Missing == 0 ? "Success" : "Warning";
            string folder = string.Join(" / ", new[] { c.LibraryName, c.FolderName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            Facts = c.Files > 0 ? Copies.Size(c.Files, c.Bytes) + (done && c.Missing == 0 ? " in " : " to ") + folder : "To " + folder;

            List<string> lines = Details = new List<string>();
            if (!done && c.CheckedUtc != null && c.Missing > 0) lines.Add(HistoryText.Count(c.Missing, "file or folder was", "files and folders were") + " not in the archive yet.");
            if (done && c.Missing > 0) lines.Add((c.Missing == 1 ? "It is" : "They are") + " only in the OneDrive" + (HasNotes ? ", see the notes about the files" : "") + ". When the OneDrive is deleted, " + (c.Missing == 1 ? "it is" : "they are") + " gone.");
            if (c.Differs > 0) lines.Add(HistoryText.Count(c.Differs, "file has", "files have") + " another size in the archive. SharePoint changes Office files, so that can be normal. Please check " + (c.Differs == 1 ? "it." : "them."));
            if (Later != null) lines.Add("A later run took over this copy " + HistoryText.On(Later.StartedUtc) + ".");
            else if (!done && Open == null) lines.Add("A newer copy of this OneDrive has every file, so nothing is left to do here.");
            else if (!done) CanFinish = AddNext(lines, run, u, on);
        }

        /// What to do about a copy that isn't checked. Returns whether the app can check it.
        /// on = whether Microsoft goes on with it, see RunWords.GoesOn.
        private static bool AddNext(List<string> lines, HistoryEntry run, UserResult u, bool? on)
        {
            ClientProfile p = HistoryCopies.Client(run);
            bool can = Copies.Has(p), wait = HistoryCopies.LicensesWait(u);
            string client = HistoryText.ClientName(run), byHand = "compare the folder with the OneDrive yourself, " + (wait ? "remove the licenses by hand in the Microsoft 365 admin center, " : "") + "and then remove this run from the history";
            if (can) lines.Add(on == false ? "The check compares all files and copies what is still missing."
                : (on == true ? "Microsoft goes on by itself, also while this app is closed. " : "") + "The check compares all files and, when Microsoft is done, copies what is still missing.");
            if (wait) lines.Add("The run left the licenses in place, because they have to stay until every file is in the archive." + (can ? " The check removes them then." : ""));
            if (p == null) lines.Add(client + " is no longer in your client list, so the app can't check this copy. " + HistoryText.Capital(byHand) + ".");
            else if (!can) lines.Add(client + " has no library address for OneDrive copies any more, so the app can't check this one. Add the address again under Clients, or " + byHand + ".");
            return can;
        }
    }

    // ---------------------------------------------------------------- rows

    public class HistoryClient
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Accent { get; set; }
        public Brush Dot { get { return string.IsNullOrEmpty(Accent) ? null : ThemeManager.BrushFor(Accent); } }
        public Visibility DotVisibility { get { return Key == null ? Visibility.Collapsed : Visibility.Visible; } }
        public override string ToString() { return Name; }
    }

    public class HistoryDay
    {
        public string Title { get; set; }
        public bool IsRun { get { return false; } }
        public string SpokenName { get { return Title; } }
        public override string ToString() { return Title; }
    }

    public class HistoryRow
    {
        public HistoryEntry Entry { get; private set; }
        public DateTime At { get; private set; }
        public bool IsRun { get { return true; } }
        public string ClientName { get; private set; }
        public string Accent { get; private set; }
        public string Initials { get; private set; }
        public bool HasColour { get { return Accent != null; } }
        public bool NoColour { get { return Accent == null; } }
        public bool IsDemo { get { return Entry.Demo; } }
        public string Time { get { return At.ToString("t"); } }
        public string People { get; private set; }
        public string Meta { get; private set; }
        public string Outcome { get; private set; }
        public string State { get; private set; }
        public string Glyph { get { return StateUi.Glyph(State == "" ? "nothing" : State); } }
        public string BrushKey { get { return StateUi.BrushKey(State); } }
        public string SpokenName { get; private set; }
        public string OpenCopy { get; private set; }           // what a OneDrive copy in this run still needs, or null
        public bool HasOpenCopy { get { return OpenCopy != null; } }

        public HistoryRow(HistoryEntry x, DateTime at, string[] words, List<OpenCopy> open)
        {
            Entry = x;
            At = at;
            ClientName = HistoryText.ClientName(x);
            Accent = HistoryText.Accent(x);
            Initials = new ClientProfile { Name = ClientName }.Initials;
            List<UserResult> users = HistoryText.People(x);
            List<string> names = users.OrderBy(u => HistoryText.PersonMatches(u, words) ? 0 : 1).Select(u => HistoryText.PersonName(u)).ToList();
            People = names.Count == 0 ? "Nobody" : (names.Count > 2 ? names.Count.ToString("N0") + " people: " : "") + string.Join(", ", names);
            Meta = string.Join(", ", new[] { x.Operator, HistoryText.Duration(x.DurationSeconds) }.Where(s => !string.IsNullOrEmpty(s)));
            HistoryTally t = new HistoryTally(users, x.Result != null && x.Result.Cancelled);
            State = t.State;
            Outcome = t.Text(2);
            if (open.Count > 0) OpenCopy = (open.Count == 1 ? "OneDrive copy" : open.Count.ToString("N0") + " OneDrive copies") + " to check";
            SpokenName = ClientName + (x.Demo ? ", demo run" : "") + ", " + HistoryText.When(at) + ". " + Outcome + ". " + (HasOpenCopy ? OpenCopy + ". " : "") + People + ". " + Meta;
        }
        public override string ToString() { return SpokenName; }
    }

    public class HistoryStep
    {
        public string Title { get; set; }
        public string Message { get; set; }
        public string State { get; set; }
        public string Covers { get; set; }           // the step names, when one row stands for several
        public bool HasCovers { get { return Covers != null; } }
        public bool HasMessage { get { return !string.IsNullOrWhiteSpace(Message); } }
        public string Label { get { return State == "" ? "Didn't finish" : StateUi.Label(State); } }
        public string Glyph { get { return StateUi.Glyph(State == "" ? "warning" : State); } }
        public string BrushKey { get { return StateUi.BrushKey(State == "" ? "warning" : State); } }
        public string SoftKey { get { return StateUi.SoftBrushKey(State == "" ? "warning" : State); } }

        /// A finished run can't hold a step that is still "running": show that as unfinished ("").
        public static string Normal(ActionResult a)
        {
            string s = a == null ? "" : (a.State ?? "").ToLowerInvariant();
            return s == "success" || s == "failed" || s == "warning" || s == "skipped" || s == "nothing" ? s : "";
        }
        public static HistoryStep From(ActionResult a)
        {
            ActionDef def = ActionCatalog.All.FirstOrDefault(x => x.Id == a.ActionId);
            return new HistoryStep { Title = def == null ? "Step " + a.ActionId : def.Title, State = Normal(a), Message = a.Message };
        }
    }

    public class HistoryPerson : ObservableObject
    {
        private const int MaxShown = 5;
        private bool _open, _hasSnapshot, _copyShown;
        private HistoryCopy _copy;

        public string Name { get; private set; }
        public string Upn { get; private set; }
        public string State { get; private set; }
        public string Summary { get; private set; }
        public bool HasProblem { get; private set; }
        public string Glyph { get { return StateUi.Glyph(State == "" ? "nothing" : State); } }
        public string BrushKey { get { return StateUi.BrushKey(State); } }
        public string SoftKey { get { return StateUi.SoftBrushKey(State); } }
        public List<HistoryStep> Shown { get; private set; }
        public List<HistoryStep> Others { get; private set; }
        public bool HasOthers { get { return Others.Count > 0; } }
        public string OthersText { get; private set; }
        public string OthersButton { get { return (IsOpen ? "Hide " : "Show ") + OthersText; } }
        public string SpokenName { get { return Name + ", " + Summary + ". " + (IsOpen ? "Hide steps" : "Show steps"); } }
        public string SnapshotFile { get; private set; }
        public string WebUrl { get; private set; }
        public bool HasWeb { get { return WebUrl != null; } }
        public bool HasSnapshot { get { return _hasSnapshot; } set { if (Set(ref _hasSnapshot, value)) Raise("HasLinks"); } }
        public bool HasLinks { get { return HasWeb || HasSnapshot; } }
        public bool IsOpen { get { return _open; } set { if (Set(ref _open, value)) { Raise("OthersButton"); Raise("SpokenName"); Raise("ShowCopy"); } } }

        public HistoryCopy Copy { get { return _copy; } }      // null = no OneDrive copy was started for this person
        /// With something left to do it is always visible, and it stays when another run finishes the copy meanwhile.
        public bool ShowCopy { get { return _copy != null && (HasProblem || IsOpen || _copyShown); } }
        internal void SetCopy(HistoryCopy copy)
        {
            if (copy != null && _copy != null) copy.NotesOpen = _copy.NotesOpen;
            _copyShown |= copy != null && copy.Open != null;
            _copy = copy;
            Raise("Copy");
            Raise("ShowCopy");
        }

        /// stoppedHere: the run was stopped while this person was being processed.
        public HistoryPerson(UserResult u, bool cancelled, bool stoppedHere)
        {
            Name = HistoryText.PersonName(u);
            Upn = u.Upn;
            SnapshotFile = u.SnapshotFile;
            WebUrl = RecordFiles.WebUrl(u.SharePointUrl);
            HistoryTally t = new HistoryTally(new[] { u }, false);
            bool notReached = cancelled && t.Steps == 0 && t.Skipped == 0;
            HasProblem = notReached || t.HasProblem || stoppedHere;
            State = HasProblem && t.Failed == 0 ? "warning" : t.State;
            Summary = notReached ? "Not started, the run was stopped first"
                : stoppedHere ? "Stopped after " + HistoryText.Count(t.Steps, "step", "steps") + (t.Failed + t.Partly + t.Unfinished + t.UploadFailed > 0 ? ", " + t.Text(1).ToLower() : "")
                : t.Text(2);

            List<HistoryStep> all = (u.Actions ?? new List<ActionResult>()).Where(a => a != null).Select(HistoryStep.From).ToList();
            Shown = new List<HistoryStep>();
            Others = all;
            if (HasProblem)
            {
                List<HistoryStep> bad = Merge(all.Where(s => s.State == "failed"));
                bad.AddRange(Merge(all.Where(s => s.State == "")));
                if (!string.IsNullOrWhiteSpace(u.SharePointError)) bad.Add(new HistoryStep { Title = "Upload to SharePoint", State = "failed", Message = u.SharePointError });
                bad.AddRange(Merge(all.Where(s => s.State == "warning")));
                bad.AddRange(Merge(all.Where(s => s.State == "skipped")));
                List<HistoryStep> rest = all.Where(s => s.State == "success" || s.State == "nothing").ToList();
                Shown = bad.Count > MaxShown + 1 ? bad.Take(MaxShown).ToList() : bad;
                int more = bad.Count - Shown.Count;
                Others = bad.Skip(Shown.Count).Concat(rest).ToList();
                OthersText = more > 0 ? HistoryText.Count(more, "more problem", "more problems") + (rest.Count > 0 ? " and " + HistoryText.Count(rest.Count, "finished step", "finished steps") : "")
                                      : HistoryText.Count(rest.Count, "finished step", "finished steps");
            }
        }

        /// Three or more steps with one and the same message (for example "not connected") become one row.
        private static List<HistoryStep> Merge(IEnumerable<HistoryStep> steps)
        {
            List<HistoryStep> result = new List<HistoryStep>();
            foreach (IGrouping<string, HistoryStep> g in steps.GroupBy(s => (s.Message ?? "").Trim()))
            {
                List<HistoryStep> same = g.ToList();
                if (g.Key.Length == 0 || same.Count < 3) { result.AddRange(same); continue; }
                string titles = string.Join(", ", same.Select((s, i) => i == 0 ? s.Title : s.Title.Substring(0, 1).ToLower() + s.Title.Substring(1)));
                string verb = same[0].State == "failed" ? " steps failed for the same reason" : same[0].State == "skipped" ? " steps skipped for the same reason" : " steps with the same result";
                result.Add(new HistoryStep { Title = same.Count + verb, State = same[0].State, Message = g.Key, Covers = titles });
            }
            return result;
        }
    }

    public class HistoryCount { public string Text { get; set; } public string Glyph { get; set; } public string BrushKey { get; set; } public string SoftKey { get; set; } }

    public class HistoryDetail : ObservableObject
    {
        private bool _csv, _log, _folder;
        private string _filesNote;

        public HistoryEntry Entry { get; private set; }
        public HistoryRow Row { get; private set; }
        public string ClientName { get { return Row.ClientName; } }
        public string WhenText { get; private set; }
        public string Domain { get { return Entry.TenantDomain; } }
        public string Headline { get; private set; }
        public string Facts { get; private set; }
        public string StoppedNote { get; private set; }
        public bool WasStopped { get { return StoppedNote != null; } }
        public string NotFoundNote { get; private set; }
        public bool HasNotFound { get { return NotFoundNote != null; } }
        public List<HistoryCount> Counts { get; private set; }
        public List<HistoryPerson> AllPeople { get; private set; }
        public List<HistoryPerson> Problems { get; private set; }
        public List<HistoryPerson> Fine { get; private set; }
        public bool HasFine { get { return Fine.Count > 0; } }
        public string FineTitle { get; private set; }
        public bool NoPeople { get { return AllPeople.Count == 0; } }

        public bool HasCsv { get { return _csv; } set { Set(ref _csv, value); } }
        public bool HasErrorLog { get { return _log; } set { Set(ref _log, value); } }
        public bool HasFolder { get { return _folder; } set { Set(ref _folder, value); } }
        public string FilesNote { get { return _filesNote; } set { if (Set(ref _filesNote, value)) Raise("HasFilesNote"); } }
        public bool HasFilesNote { get { return !string.IsNullOrEmpty(_filesNote); } }

        internal HistoryDetail(HistoryRow row, HistoryCopies copies)
        {
            Row = row;
            Entry = row.Entry;
            List<UserResult> users = HistoryText.People(Entry);
            bool cancelled = Entry.Result != null && Entry.Result.Cancelled;
            HistoryTally t = new HistoryTally(users, cancelled);
            WhenText = HistoryText.When(row.At);
            Headline = t.Text(2);
            string took = HistoryText.Duration(Entry.DurationSeconds);
            Facts = HistoryText.Capital(WhenText) + (took == "" ? "" : ", took " + took) + ("\n" + RunWords.RunBy(Entry.Operator, Entry.Technician)).TrimEnd();
            StoppedNote = cancelled ? "This run was stopped before it finished. Steps that aren't listed here were not done." : null;

            List<string> lost = Entry.Result == null ? null : Entry.Result.NotFound;
            if (lost != null && lost.Count > 0)
                NotFoundNote = HistoryText.Count(lost.Count, "address", "addresses") + " from the list belonged to nobody, so nothing was done for " + (lost.Count == 1 ? "it: " : "them: ") + Steps.ReviewText.Breakable(Steps.ReviewText.Some(lost, 20)) + ".";

            Counts = new List<HistoryCount>();
            Add("failed", t.Failed, "failed", "failed");
            Add("warning", t.Unfinished, "didn't finish", "didn't finish");
            Add("warning", t.Partly, "partly done", "partly done");
            Add("skipped", t.Skipped, "skipped", "skipped");
            Add("skipped", t.NotReached, "not reached", "not reached");
            Add("success", t.Done, "done", "done");
            Add("nothing", t.Nothing, "had nothing to do", "had nothing to do");

            AllPeople = users.Select(u => new HistoryPerson(u, cancelled, cancelled && StoppedHere(u, users))).ToList();
            SetCopies(Entry, copies);
            Problems = AllPeople.Where(p => p.HasProblem).OrderBy(p => p.State == "failed" ? 0 : 1).ToList();
            Fine = AllPeople.Where(p => !p.HasProblem).OrderBy(p => p.Copy != null && p.Copy.Open != null ? 0 : p.State == "skipped" ? 1 : 2).ToList();
            FineTitle = Problems.Count == 0 ? HistoryText.Count(Fine.Count, "person", "people") : "No problems for " + HistoryText.Count(Fine.Count, "person", "people");
            if (AllPeople.Count == 1 && Problems.Count == 0) AllPeople[0].IsOpen = true;
        }

        /// Another run can have changed how a copy stands. now: the same run as it was just read.
        internal void SetCopies(HistoryEntry now, HistoryCopies copies)
        {
            List<UserResult> users = HistoryText.People(now);
            for (int i = 0; i < AllPeople.Count && i < users.Count; i++)
                AllPeople[i].SetCopy(HistoryCopies.IsCopy(users[i]) ? new HistoryCopy(now, users[i], copies) : null);
        }

        /// Was the run stopped while this person was being processed? The run lists the steps it no longer got to.
        /// A list without them only tells it by its length: the last person, with fewer steps than the others.
        internal static bool StoppedHere(UserResult u, List<UserResult> users)
        {
            HistoryTally t = new HistoryTally(new[] { u }, true);
            if (t.Steps == 0) return false;
            if (t.NotReached > 0) return true;
            return users.All(x => new HistoryTally(new[] { x }, true).NotReached == 0) && u == users.LastOrDefault(x => StepCount(x) > 0)
                && (users.Count(x => StepCount(x) > 0) == 1 || StepCount(u) < users.Max(x => StepCount(x)));
        }
        private static int StepCount(UserResult u) { return u.Actions == null ? 0 : u.Actions.Count; }

        private void Add(string state, int n, string one, string many)
        {
            if (n > 0) Counts.Add(new HistoryCount { Text = n.ToString("N0") + " " + (n == 1 ? one : many), Glyph = StateUi.Glyph(state), BrushKey = StateUi.BrushKey(state), SoftKey = StateUi.SoftBrushKey(state) });
        }
    }

    /// Theme brush by key from a binding: v:HistoryTone.Ink="{Binding BrushKey}" follows light/dark like DynamicResource does.
    public static class HistoryTone
    {
        public static readonly DependencyProperty InkProperty = DependencyProperty.RegisterAttached("Ink", typeof(string), typeof(HistoryTone), new PropertyMetadata(null, OnInk));
        public static string GetInk(DependencyObject d) { return (string)d.GetValue(InkProperty); }
        public static void SetInk(DependencyObject d, string v) { d.SetValue(InkProperty, v); }
        public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached("Fill", typeof(string), typeof(HistoryTone), new PropertyMetadata(null, OnFill));
        public static string GetFill(DependencyObject d) { return (string)d.GetValue(FillProperty); }
        public static void SetFill(DependencyObject d, string v) { d.SetValue(FillProperty, v); }

        private static void OnInk(DependencyObject d, DependencyPropertyChangedEventArgs e) { Apply(d as TextBlock, TextBlock.ForegroundProperty, e.NewValue as string); }
        private static void OnFill(DependencyObject d, DependencyPropertyChangedEventArgs e) { Apply(d as Border, Border.BackgroundProperty, e.NewValue as string); }
        private static void Apply(FrameworkElement el, DependencyProperty p, string key)
        {
            if (el == null) return;
            if (string.IsNullOrEmpty(key)) el.ClearValue(p); else el.SetResourceReference(p, key);
        }
    }
}

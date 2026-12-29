using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using M365Offboarder.Controls;
using M365Offboarder.Core;
using M365Offboarder.Views.Steps;

namespace M365Offboarder.Views
{
    /// One company in the list. The same object stays while its client changes, so its row keeps the focus and doesn't flicker.
    public class ClientRow : ObservableObject
    {
        public ClientProfile Profile { get; private set; }
        public bool IsActive { get; private set; }
        public string State { get; private set; }               // "now" (signed in), "busy" (signing in), "known" (was connected before), "never"
        public string StatusText { get; private set; }
        public string Detail { get; private set; }              // the second line
        public string GoText { get; private set; }
        public bool CanGo { get; private set; }
        public bool CanEdit { get; private set; }
        public bool CanDelete { get; private set; }

        public ClientRow(ClientProfile p, AppState s) { Refresh(p, s, ""); }

        public void Refresh(ClientProfile p, AppState s, string query)
        {
            Profile = p;
            IsActive = s.ActiveClient != null && s.ActiveClient.Id == p.Id;
            State = IsActive && s.IsConnected ? "now" : IsActive && s.Connection == ConnectionState.Connecting ? "busy" : LastConnected.Known(p) ? "known" : "never";
            StatusText = State == "now" ? "Connected now" : State == "busy" ? "Connecting" : LastConnected.Text(p, DateTime.Now);
            GoText = s.IsRunning && IsActive ? "View run" : State == "now" || State == "busy" ? "Open" : "Connect";
            CanGo = !s.IsRunning || IsActive;                   // the active client's button leads back to the run
            CanEdit = !(s.IsRunning && IsActive);
            CanDelete = !s.IsRunning;
            string why = WhyFound(query);
            Detail = p.TenantDomain + (why == null ? "" : " \u00B7 " + why);
            Raise("");                                          // all of them
        }

        public string Accent { get { return string.IsNullOrEmpty(Profile.Accent) ? ClientRules.Swatches[0][1] : Profile.Accent; } }
        /// Lets a long domain wrap at its dots instead of being cut off.
        public string DetailShown { get { return (Detail ?? "").Replace(".", "\u200B.").Replace("@", "\u200B@"); } }
        public string GoName { get { return GoText == "Connect" ? "Connect to " + Profile.Name : GoText == "Open" ? "Open " + Profile.Name : "View the run for " + Profile.Name; } }
        public string GoTip { get { return CanGo ? null : "Wait until the current run has finished"; } }
        public string Spoken { get { return Profile.TenantDomain + ". " + StatusText + "."; } }
        public string EditTip { get { return CanEdit ? null : "You can edit this client when its run has finished"; } }
        public string DeleteTip { get { return CanDelete ? null : "You can delete clients when the run has finished"; } }
        public string MoreName { get { return "More for " + Profile.Name; } }

        /// What the row has no room for, for telling two similar companies apart.
        public string Tip
        {
            get
            {
                bool pinned = !string.IsNullOrEmpty(Profile.TenantId);
                return Profile.Name + "\n" + Profile.TenantDomain + "\n\n"
                    + (pinned ? "Linked to " + (string.IsNullOrEmpty(Profile.TenantName) ? "tenant" : Profile.TenantName + ", tenant") + " ID " + Profile.TenantId + ". A sign-in to any other tenant is refused."
                              : "The first sign-in checks that the tenant owns " + Profile.TenantDomain + ", then links it to this client.") + "\n\n"
                    + (string.IsNullOrEmpty(Profile.ForwardTo) ? "No forward address." : "Mail is forwarded to " + Profile.ForwardTo + ".");
            }
        }

        private static string WithoutEnding(string address)
        {
            int dot = (address ?? "").LastIndexOf('.');
            return dot < 0 ? address : address.Substring(0, dot);
        }

        private static string[] Words(string query) { return (query ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); }
        private static bool Has(string text, string word) { return (text ?? "").IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0; }
        private static string Searched(string address, string word) { return word.IndexOf('.') >= 0 || word.IndexOf('@') >= 0 ? address : WithoutEnding(address); }     // "co" should not match every .com

        public bool Matches(string query)
        {
            return Words(query).All(w => Has(Profile.Name, w) || Has(Profile.TenantName, w) || Has(Searched(Profile.TenantDomain, w), w) || Has(Searched(Profile.ForwardTo, w), w));
        }

        /// The tenant name and the forward address aren't in the row. If the search found the company by one of them, the row says so.
        private string WhyFound(string query)
        {
            string hidden = Words(query).FirstOrDefault(w => !Has(Profile.Name, w) && !Has(Searched(Profile.TenantDomain, w), w));
            return hidden == null ? null : Has(Profile.TenantName, hidden) ? "tenant " + Profile.TenantName : Has(Searched(Profile.ForwardTo, hidden), hidden) ? "forwards to " + Profile.ForwardTo : null;
        }
    }

    /// The last line of the list: the button for a new company.
    public class AddRow : ObservableObject
    {
        private bool _first;
        public bool IsFirst { get { return _first; } set { Set(ref _first, value); } }      // no companies yet: the button also says what is needed
    }

    /// Stands where the rows were when a search finds nothing.
    public class NoMatchRow : ObservableObject
    {
        private string _text;
        public string Text { get { return _text; } set { Set(ref _text, value); } }
    }

    public partial class ClientsPage : UserControl
    {
        private const int SearchFrom = 7;                           // the search box appears at this many clients

        // An editor with unsaved edits outlives the page: go to another page and back, or let the shell create a new page, and it is still there.
        private static ClientEditor _open;
        private static bool _closeHooked;
        public static bool HasUnsavedEdits { get { return _open != null && _open.IsDirty; } }

        private static string _backTo;                              // the Id of the client whose row gets the focus when the editor closes, null = "Add a client"

        internal static Func<FileDialog, Window, bool> PickFile = delegate(FileDialog d, Window w) { return d.ShowDialog(w) == true; };     // replaced in tests: no windows on the desktop there

        private readonly NotifyCollectionChangedEventHandler _onClients;
        private readonly Dictionary<string, ClientRow> _rows = new Dictionary<string, ClientRow>();
        private readonly ObservableCollection<object> _items = new ObservableCollection<object>();      // what the list shows: ClientRow, NoMatchRow, AddRow
        private readonly AddRow _add = new AddRow();
        private readonly NoMatchRow _none = new NoMatchRow();
        private List<string> _order = new List<string>();           // the clients' Ids as they were last sorted
        private bool _refreshQueued, _sortQueued, _arrived;
        private bool _ranked;                                       // somebody was connected before, so the order means something
        private FrameworkElement _menuCard;                         // the row whose menu is open

        public ClientsPage()
        {
            InitializeComponent();
            _onClients = delegate { QueueRefresh(true); };
            ((ContextMenu)Resources["RowMenu"]).CustomPopupPlacementCallback = UnderTheButton;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            RefreshList(true);
            Rows.ItemsSource = _items;
        }

        // ---------------------------------------------------------------- page life

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AppState s = AppState.Current;
            s.Clients.CollectionChanged -= _onClients; s.Clients.CollectionChanged += _onClients;
            s.PropertyChanged -= OnAppState; s.PropertyChanged += OnAppState;
            ThemeManager.Changed -= OnTheme; ThemeManager.Changed += OnTheme;
            OnTheme();
            HookClose();
            RefreshList(true);
            if (HasUnsavedEdits && EditorHost.Content != _open) ShowEditor(_open, false);
            if (!_arrived) Arrive();
            _arrived = true;
        }

        /// This is the first screen of the app: its rows come in one after the other, once.
        private void Arrive()
        {
            Rows.UpdateLayout();
            for (int i = 0; i < _items.Count && i < 12; i++) Motion.Enter(Rows.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement, 0, 12, 240, i * 28);
        }

        /// Many companies stand here side by side. In the color of the active one, the buttons of the others would look like its own.
        private void OnTheme() { ThemeManager.SetAccent(ListView.Resources, ThemeManager.Parse(null)); }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            AppState s = AppState.Current;
            s.Clients.CollectionChanged -= _onClients;
            s.PropertyChanged -= OnAppState;
            ThemeManager.Changed -= OnTheme;
            if (_open == null || EditorHost.Content != _open) return;
            if (!_open.IsDirty) CloseEditor(false);
            else if (Window.GetWindow(this) != null || (Application.Current.MainWindow != null && Application.Current.MainWindow.IsVisible))
                s.Toast(ToastKind.Info, "Your changes to " + _open.DisplayName + " aren't saved yet. They are waiting under Clients.");
        }

        private void OnAppState(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "ActiveClient" || e.PropertyName == "IsRunning" || e.PropertyName == "Tenant" || e.PropertyName == "Connection") QueueRefresh(false);
        }

        /// Reloading the clients raises many events in a row: one refresh is enough.
        private void QueueRefresh(bool sort)
        {
            _sortQueued |= sort;
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.BeginInvoke(new Action(delegate { bool again = _sortQueued; _refreshQueued = _sortQueued = false; RefreshList(again); }));
        }

        /// Closing the app with unsaved edits asks first.
        private static void HookClose()
        {
            Window w = Application.Current == null ? null : Application.Current.MainWindow;
            if (_closeHooked || w == null) return;
            _closeHooked = true;
            w.Closing += async delegate(object sender, CancelEventArgs e)
            {
                if (e.Cancel || !HasUnsavedEdits || AppState.Current.Dialogs == null) return;
                e.Cancel = true;
                if (_open.IsAsking) return;                         // the question is already on screen
                AppState.Current.Navigate("clients");               // show what is about to be lost
                if (!await _open.ConfirmDiscardAsync()) return;
                Leave(_open);                                       // off the screen too: the window may stay open for another reason
                Action close = w.Close;
                DispatcherOperation later = w.Dispatcher.BeginInvoke(close);                    // queued, because a window can't be closed from inside its own Closing event
            };
        }

        // ---------------------------------------------------------------- list

        /// Without sort the rows keep their places. A sign-in that finishes while the technician is on this page would otherwise
        /// move its client to the top, and the click that was on its way would connect to another company.
        private void RefreshList(bool sort)
        {
            AppState s = AppState.Current;
            int n = s.Clients.Count;
            bool search = n >= SearchFrom || SearchBox.Text.Length > 0 && n > 0;
            if (!search && SearchBox.Text.Length > 0) SearchBox.Text = "";
            string q = SearchBox.Text.Trim();

            List<ClientProfile> clients = LastConnected.Sort(s.Clients);
            if (sort) { _order = clients.Select(p => p.Id).ToList(); _ranked = n > 0 && LastConnected.Known(clients[0]); }
            else clients = clients.OrderBy(p => _order.Contains(p.Id) ? _order.IndexOf(p.Id) : int.MaxValue).ToList();
            foreach (string gone in _rows.Keys.Where(id => !clients.Any(p => p.Id == id)).ToList()) _rows.Remove(gone);

            List<object> shown = new List<object>();
            foreach (ClientProfile p in clients)
            {
                ClientRow row;
                if (!_rows.TryGetValue(p.Id, out row)) _rows[p.Id] = row = new ClientRow(p, s);
                row.Refresh(p, s, q);
                if (row.Matches(q)) shown.Add(row);
            }
            int found = shown.Count;
            if (n > 0 && found == 0) { _none.Text = "No client matches \"" + q + "\"."; shown.Add(_none); }
            _add.IsFirst = n == 0;
            shown.Add(_add);
            Show(shown);

            SearchRow.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
            ClearSearch.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Live.Say(CountText, q.Length > 0 ? found + " of " + n + " clients" : n > 1 && _ranked ? "Last connected first" : "The companies you look after");
            RunningCallout.Text = s.IsRunning && s.ActiveClient != null
                ? "An offboarding is running for " + s.ActiveClient.Name + ". Until it finishes you can't edit this client, delete clients or switch to another one." : null;
        }

        /// Changes the list on screen into this one and leaves alone what stays, so nothing flickers.
        private void Show(List<object> wanted)
        {
            for (int i = _items.Count - 1; i >= 0; i--) if (!wanted.Contains(_items[i])) _items.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++)
            {
                int at = _items.IndexOf(wanted[i]);
                if (at < 0) _items.Insert(i, wanted[i]);
                else if (at != i) _items.Move(at, i);
            }
        }

        private int IndexOf(string id) { return _items.IndexOf(_items.OfType<ClientRow>().FirstOrDefault(r => r.Profile.Id == id)); }

        private ScrollViewer Scroller { get { return Rows.Template == null ? null : Rows.Template.FindName("ListScroll", Rows) as ScrollViewer; } }

        private void OnListScrolled(object sender, ScrollChangedEventArgs e)
        {
            double line = e.VerticalOffset > 1 ? 1 : 0;             // shows that there is more above
            if (Equals(ScrollLine.Tag ?? 0.0, line)) return;
            ScrollLine.Tag = line;
            Motion.To(ScrollLine, OpacityProperty, line, 120);
        }

        private void OnSearch(object sender, TextChangedEventArgs e)
        {
            if (!IsInitialized) return;
            RefreshList(false);
            if (Scroller != null) Scroller.ScrollToTop();
        }
        private void OnClearSearch(object sender, RoutedEventArgs e) { SearchBox.Text = ""; SearchBox.Focus(); }

        // ---------------------------------------------------------------- keyboard

        private void OnSearchKey(object sender, KeyEventArgs e)
        {
            // Tab too: WPF would go to the first row that is built, which is somewhere in the middle of a list that was scrolled down.
            bool tab = e.Key == Key.Tab && (ClearSearch.IsVisible ? ClearSearch : (Control)SearchBox).IsKeyboardFocused;
            bool enter = (e.Key == Key.Down || e.Key == Key.Enter) && SearchBox.IsKeyboardFocused;
            if (!tab && !enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            FocusFrom(0, 1, "Go");
        }

        /// Up and Down go from company to company, Home and End to the first and the last. Tab still visits every button.
        private void OnListKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.IsRepeat) { e.Handled = true; return; }       // Enter saved the editor and is still down: it must not connect as well
            Button b = Keyboard.FocusedElement as Button;
            int at = b == null ? -1 : _items.IndexOf(b.DataContext);
            if (at >= 0 && e.Key == Key.Tab)                        // WPF moves the focus, but only to a line that is built already. If there is none it would leave the list.
            {
                int next = Keyboard.Modifiers == ModifierKeys.Shift ? at - 1 : at + 1;
                if (next >= 0 && next < _items.Count) Line(next);
                return;
            }
            if (at < 0 || Keyboard.Modifiers != ModifierKeys.None || e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.Home && e.Key != Key.End) return;
            e.Handled = true;
            string name = b.Name == "More" ? "More" : "Go";
            if (e.Key == Key.Down) FocusFrom(at + 1, 1, name);
            else if (e.Key == Key.Home) FocusFrom(0, 1, name);
            else if (e.Key == Key.End) FocusFrom(_items.Count - 1, -1, name);
            else if (!FocusFrom(at - 1, -1, name) && SearchRow.Visibility == Visibility.Visible) SearchBox.Focus();
        }

        /// Focuses the first line from here on that has a button to focus.
        private bool FocusFrom(int index, int step, string name)
        {
            for (int i = index; i >= 0 && i < _items.Count; i += step) if (FocusLine(i, name)) return true;
            return false;
        }

        private bool FocusLine(int index, string name)
        {
            FrameworkElement line = Line(index);
            Button b = Find<Button>(line, name);
            if (b == null || !b.IsEnabled) b = Find<Button>(line, "More") ?? Find<Button>(line, "AddButton");
            return b != null && b.Focus();
        }

        /// A line that is scrolled out of sight isn't built yet, so it is brought into view first.
        private FrameworkElement Line(int index)
        {
            Rows.UpdateLayout();
            FrameworkElement line = Rows.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            if (line != null) return line;
            VirtualizingPanel panel = Find<VirtualizingPanel>(Rows, null);
            if (panel == null) return null;
            panel.BringIndexIntoViewPublic(index);
            Rows.UpdateLayout();
            return Rows.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        }

        private static T Find<T>(DependencyObject d, string name) where T : FrameworkElement
        {
            if (d == null) return null;
            T found = d as T;
            if (found != null && (name == null || found.Name == name)) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                found = Find<T>(VisualTreeHelper.GetChild(d, i), name);
                if (found != null) return found;
            }
            return null;
        }

        /// Focusing a button scrolls only the button into view, which cuts its row. Ask for the whole row.
        private void OnRowIntoView(object sender, RequestBringIntoViewEventArgs e)
        {
            FrameworkElement line = (FrameworkElement)sender;
            if (e.TargetObject == line) return;
            e.Handled = true;
            line.BringIntoView(new Rect(0, -8, line.ActualWidth, line.ActualHeight + 16));
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (EditorHost.Visibility == Visibility.Visible) return;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && SearchRow.Visibility == Visibility.Visible) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Text = ""; e.Handled = true; }
        }

        private static ClientRow RowOf(object sender) { return (ClientRow)((FrameworkElement)sender).DataContext; }

        /// The client as it is now. The row's copy can be older when something was saved in between.
        private static ClientProfile Current(object sender)
        {
            string id = RowOf(sender).Profile.Id;
            return AppState.Current.Clients.FirstOrDefault(c => c.Id == id);
        }

        // ---------------------------------------------------------------- a row's menu

        private void OnMore(object sender, RoutedEventArgs e) { OpenMenu((FrameworkElement)sender, PlacementMode.Custom); }

        /// Right click, the menu key or Shift+F10 anywhere on a row.
        private void OnRowMenu(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            bool byKey = e.CursorLeft < 0 && e.CursorTop < 0;
            FrameworkElement card = (FrameworkElement)sender;
            OpenMenu(byKey ? Find<Button>(card, "More") : card, byKey ? PlacementMode.Custom : PlacementMode.MousePoint);
        }

        private void OpenMenu(FrameworkElement at, PlacementMode where)
        {
            ContextMenu m = (ContextMenu)Resources["RowMenu"];
            DependencyObject card = at;
            while (card != null && !(card is Border && ((Border)card).Name == "Card")) card = VisualTreeHelper.GetParent(card);
            _menuCard = card as FrameworkElement;
            m.DataContext = at.DataContext;
            m.PlacementTarget = at;
            m.Placement = where;
            AutomationProperties.SetName(m, ((ClientRow)at.DataContext).MoreName);
            m.IsOpen = true;
        }

        /// Under the button with the right edges in line, or above it at the bottom of the screen. The menu has a margin for its shadow: 8 at the right, 4 above, 12 below.
        private CustomPopupPlacement[] UnderTheButton(Size menu, Size button, Point offset)
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX, x = button.Width - menu.Width + 8 * dpi;
            return new[] { new CustomPopupPlacement(new Point(x, button.Height), PopupPrimaryAxis.Horizontal), new CustomPopupPlacement(new Point(x, 8 * dpi - menu.Height), PopupPrimaryAxis.Horizontal) };
        }

        private void OnMenuOpened(object sender, RoutedEventArgs e)
        {
            ContextMenu m = (ContextMenu)sender;
            Motion.Enter(m.Template.FindName("Plate", m) as FrameworkElement, 0, -6, 140);
            Light(_menuCard);
            if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) m.Items.OfType<MenuItem>().First(i => i.IsEnabled).Focus();
        }

        private void OnMenuClosed(object sender, RoutedEventArgs e)
        {
            FrameworkElement card = _menuCard;
            _menuCard = null;
            Light(card);
        }

        private void OnRowPointer(object sender, MouseEventArgs e) { Light((FrameworkElement)sender); }

        /// Tints the row under the pointer, and the one whose menu is open: the button is far from the name it belongs to.
        private void Light(FrameworkElement card)
        {
            Border wash = Find<Border>(card, "Wash");
            if (wash != null) Motion.To(wash, OpacityProperty, card.IsMouseOver || card == _menuCard ? 1 : 0, 130);
        }

        // ---------------------------------------------------------------- actions

        /// "Connect" also signs in; "Open" and "View run" only lead to the Offboard page.
        private async void OnGo(object sender, RoutedEventArgs e)
        {
            ClientProfile p = Current(sender);
            if (p != null) await AppState.Current.OpenClient(p, RowOf(sender).GoText == "Connect");
        }

        private void OnAdd(object sender, RoutedEventArgs e) { AddClient(); }

        /// Opens the blank editor. Also called by the main window, possibly before this page is loaded.
        /// Unsaved edits come on screen first and are only dropped if the technician agrees.
        public async void AddClient()
        {
            ClientEditor before = _open;
            if (before != null)
            {
                if (EditorHost.Content != before) ShowEditor(before, false);
                bool blank = before.IsNew && !before.IsDirty;
                string name = before.DisplayName;
                if (before.IsAsking) { AppState.Current.Toast(ToastKind.Info, "Answer the question about " + name + " first, then add the client."); return; }
                if (!await before.ConfirmDiscardAsync())
                {
                    AppState.Current.Toast(ToastKind.Info, "Save or cancel your changes to " + name + " first, then add the client.");
                    return;
                }
                if (blank && _open == before) return;                // it is already the blank editor
            }
            _backTo = null;
            OpenEditor(ClientRules.Fresh(AppState.Current.Clients), true, null);
        }

        private void OnEdit(object sender, RoutedEventArgs e)
        {
            ClientProfile p = Current(sender);
            if (p == null) return;
            _backTo = p.Id;
            OpenEditor(p, false, null);
        }

        private void OnDuplicate(object sender, RoutedEventArgs e)
        {
            ClientProfile p = Current(sender);
            if (p == null) return;
            string origin = "Copied from " + p.Name + ": steps, automatic replies and details. Its tenant, forward address" + (ClientRules.UsesSharePoint(p) ? ", SharePoint addresses" : "") + " and app sign-in are left out on purpose, so this client's mail and files can't go to " + p.Name + ".";
            string traces = ClientRules.RepliesThatMention(p);
            if (traces != null) origin += " " + traces;
            _backTo = p.Id;
            OpenEditor(ClientRules.Duplicate(p, AppState.Current.Clients), true, origin);
        }

        private async void OnExport(object sender, RoutedEventArgs e)
        {
            ClientProfile p = Current(sender);
            if (p == null) return;
            SaveFileDialog d = new SaveFileDialog { Title = "Export " + p.Name, Filter = "Client file (*.json)|*.json", DefaultExt = ".json", AddExtension = true, OverwritePrompt = true,
                FileName = string.Join("_", p.Name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.') };
            if (!PickFile(d, Window.GetWindow(this))) return;
            string problem = null;
            try { AppState.Current.ProfileStore.Export(p, d.FileName); } catch (Exception ex) { problem = ex.Message; }
            if (problem == null) AppState.Current.Toast(ToastKind.Success, p.Name + " exported to " + Path.GetFileName(d.FileName));
            else if (AppState.Current.Dialogs != null) await AppState.Current.Dialogs.AlertAsync("Couldn't export " + p.Name, problem + "\n\nTry another folder.");
        }

        private async void OnImport(object sender, RoutedEventArgs e)
        {
            OpenFileDialog d = new OpenFileDialog { Title = "Import a client", Filter = "Client file (*.json)|*.json|All files (*.*)|*.*", CheckFileExists = true };
            if (!PickFile(d, Window.GetWindow(this))) return;
            ClientProfile p = null;
            string problem = null;
            try { p = AppState.Current.ProfileStore.Import(d.FileName); } catch (Exception ex) { problem = ex.Message; }
            _backTo = null;
            if (p != null) OpenEditor(p, true, "Read from " + Path.GetFileName(d.FileName) + ". Check the domain" + (ClientRules.UsesSharePoint(p) ? ", the forward address and the SharePoint addresses" : " and the forward address") + ", then add the client.");
            else if (AppState.Current.Dialogs != null) await AppState.Current.Dialogs.AlertAsync("Couldn't import this file", problem ?? "The file has no client in it.");
        }

        private async void OnDelete(object sender, RoutedEventArgs e)
        {
            AppState s = AppState.Current;
            ClientProfile p = Current(sender);
            if (p == null || s.IsRunning) return;
            bool active = s.ActiveClient != null && s.ActiveClient.Id == p.Id;
            string title = "Delete " + p.Name + "?", body = "This removes " + p.Name + " and its settings from this app. Nothing changes in their Microsoft 365, and past runs stay in History."
                + (active && s.IsConnected ? " You are signed out of this client." : "");
            string copies = ClientRules.CopiesLeft(s, p.Id);
            if (copies != null) body += "\n\n" + copies;
            bool warned = active && RunStep.UncopiedPasswords > 0;
            if (warned) { if (!await ClientEditor.AskAboutPasswordsAsync(title, "Deleting this client", body, "Delete anyway")) return; }
            else
            {
                string loss = active ? ClientRules.DraftLoss(s, false) : null;
                if (!await ClientEditor.Ask(title, body + (loss == null ? "" : "\n\n" + loss), "Delete client", true)) return;
            }
            if (s.IsRunning) return;                                // DeleteClient refuses during a run: don't claim it worked
            // A run can have ended while the question was open. Its passwords are nowhere else.
            active = s.ActiveClient != null && s.ActiveClient.Id == p.Id;
            if (!warned && active && RunStep.UncopiedPasswords > 0 && !await ClientEditor.AskAboutPasswordsAsync(title, "Deleting this client", body, "Delete anyway")) return;
            if (s.IsRunning) return;
            string problem = null;
            int at = IndexOf(p.Id);
            try { s.DeleteClient(p.Id); } catch (Exception ex) { problem = ex.Message; }
            if (problem == null)
            {
                s.Toast(ToastKind.Success, p.Name + " deleted");
                RefreshList(true);
                if (at >= 0 && IsVisible) FocusLine(Math.Min(at, _items.Count - 1), "More");      // its button is gone: go on with the next company
            }
            else await s.Dialogs.AlertAsync("Couldn't delete " + p.Name, problem);
        }

        // ---------------------------------------------------------------- editor

        public ClientEditor OpenEditor(ClientProfile p, bool isNew, string origin)
        {
            // An imported file can carry the Id of a client here whose own file couldn't be read just then. It must not take that client's place.
            if (isNew && AppState.Current.Clients.Any(c => string.Equals(c.Id, p.Id, StringComparison.OrdinalIgnoreCase))) { p.Id = Guid.NewGuid().ToString("N"); ReplyTemplates.MakeOwn(p); }
            ClientEditor ed = new ClientEditor(p, isNew, origin);
            ed.Closed += delegate { Leave(ed); };
            ed.Saved += delegate(ClientProfile saved)
            {
                AppState.Current.Toast(ToastKind.Success, isNew ? saved.Name + " added" : saved.Name + " saved");
                _backTo = saved.Id;
                ClientsPage page = Leave(ed);
                if (isNew && page != null) page.Welcome();
            };
            ShowEditor(ed, true);
            return ed;
        }

        /// The page that shows the editor now can be a newer one than the page that opened it.
        private static ClientsPage Leave(ClientEditor ed)
        {
            FrameworkElement host = ed.Parent as FrameworkElement;
            while (host != null && !(host is ClientsPage)) host = host.Parent as FrameworkElement;
            if (host != null) ((ClientsPage)host).CloseEditor(true);
            else if (_open == ed) _open = null;
            return (ClientsPage)host;
        }

        private void ShowEditor(ClientEditor ed, bool animate)
        {
            ContentControl old = ed.Parent as ContentControl;
            if (old != null) old.Content = null;
            _open = ed;
            EditorHost.Content = ed;
            EditorHost.Visibility = Visibility.Visible;
            ListView.Visibility = Visibility.Collapsed;
            if (animate) Motion.Enter(EditorHost, 28, 0);
        }

        private void CloseEditor(bool animate)
        {
            _open = null;
            EditorHost.Content = null;
            EditorHost.Visibility = Visibility.Collapsed;
            ListView.Visibility = Visibility.Visible;
            RefreshList(true);
            if (!animate) return;
            Motion.Enter(ListView, -20, 0);
            int back = IndexOf(_backTo);
            if (IsVisible) FocusLine(back < 0 ? _items.Count - 1 : back, "More");
        }

        /// The new company can be far down in the list: go to it, with Connect as the next thing to press.
        private void Welcome()
        {
            int at = IndexOf(_backTo);
            if (at < 0 || !IsVisible) return;
            FocusLine(at, "Go");
            Motion.Pop(Find<Avatar>(Line(at), null));
        }
    }
}

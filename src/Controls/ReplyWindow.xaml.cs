using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using M365Offboarder.Core;
using M365Offboarder.Views;
using M365Offboarder.Views.Steps;

namespace M365Offboarder.Controls
{
    /// Where the window reads and saves templates. Save, Delete and SetDefault refuse with an InvalidOperationException that has a sentence for the screen.
    public interface IReplySource
    {
        ClientProfile Client { get; }           // null = this client is no longer there
        string ClientName { get; }
        string Accent { get; }
        string About { get; }                   // the line under the title: who can use these templates
        string SavedText { get; }               // the word after a save
        string Locked { get; }                  // why nothing can be saved now, or null
        ReplyTemplate Save(string id, string name, string text);
        void Delete(string id);
        void SetDefault(string id);
    }

    /// The saved templates of the client that was active when the window opened.
    public class ActiveClientReplies : IReplySource
    {
        private readonly string _id, _name;
        public ActiveClientReplies() { ClientProfile p = AppState.Current.ActiveClient; _id = p.Id; _name = p.Name; Accent = p.Accent; }

        public ClientProfile Client { get { ClientProfile p = AppState.Current.ActiveClient; return p != null && p.Id == _id ? p : null; } }
        public string ClientName { get { return _name; } }
        public string Accent { get; private set; }
        public string About { get { return "Only this client uses them. Every other client has its own."; } }
        public string SavedText { get { return "Saved"; } }
        public string Locked { get { return AppState.Current.IsRunning ? "An offboarding is running for " + _name + ". You can save again when it has finished. What you typed here stays." : null; } }

        public ReplyTemplate Save(string id, string name, string text) { Check(); return AppState.Current.SaveReplyTemplate(id, name, text); }
        public void Delete(string id) { Check(); AppState.Current.DeleteReplyTemplate(id); }
        public void SetDefault(string id) { Check(); AppState.Current.SetDefaultReplyTemplate(id); }

        /// AppState writes to whatever client is active, so make sure that is still this one.
        private void Check() { if (Client == null) throw new InvalidOperationException(_name + " is no longer the active client, so nothing was saved."); }
    }

    /// One line in the list on the left.
    public class ReplyRow
    {
        public string Id { get; set; }          // null = new, not saved yet
        public string Name { get; set; }
        public string Note { get; set; }
        public override string ToString() { return Name + (Note.Length == 0 ? "" : ", " + Note.ToLowerInvariant()); }
    }

    /// "Reply templates for Contoso": one client's automatic replies, over the page. It sits right under the dialogs, so their questions come on top.
    public partial class ReplyWindow : UserControl
    {
        private static readonly string[] AccentKeys = { "Accent", "AccentHover", "AccentPressed", "AccentSoft", "AccentLine", "AccentText", "AccentInk" };
        private static ReplyWindow _open;

        private readonly IReplySource _source;
        private readonly FrameworkElement _owner;
        private readonly Dialogs _dialogs;
        private readonly Panel _layer;
        private readonly Window _window;
        private readonly IInputElement _returnTo;
        private string _typed;                      // changed by hand for this run: what New template starts with, until it is saved
        private string _id, _name = "", _text = "";  // the template on the right as it was saved; id null = a new one
        private bool _filling, _asking, _closing, _justSaved;

        /// The page's shortcuts must not work behind the window. A class handler, because the main window handles them before any other handler runs.
        static ReplyWindow() { EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnAnyWindowKey)); }

        /// Shows the window over the page. chosenId is the template to start with, typed the text a new template starts with, or null.
        public static ReplyWindow Open(IReplySource source, FrameworkElement owner, string chosenId, string typed)
        {
            Dialogs dialogs = AppState.Current.Dialogs as Dialogs;
            Panel layer = dialogs == null ? null : dialogs.Parent as Panel;
            if (_open != null || layer == null || source.Client == null) return _open;
            ReplyWindow w = new ReplyWindow(source, owner, dialogs, layer, typed);
            layer.Children.Insert(layer.Children.IndexOf(dialogs), w);
            _open = w;
            w.Show(chosenId);
            return w;
        }

        private ReplyWindow(IReplySource source, FrameworkElement owner, Dialogs dialogs, Panel layer, string typed)
        {
            InitializeComponent();
            _source = source; _owner = owner; _dialogs = dialogs; _layer = layer; _typed = typed;
            _window = Window.GetWindow(layer);
            IInputElement had = Keyboard.FocusedElement;
            _returnTo = had is Window ? null : had;

            TitleText.Text = "Reply templates for " + source.ClientName;
            TitleText.ToolTip = TitleText.Text.Length > 60 ? TitleText.Text : null;
            AboutText.Text = source.About;
            ClientAvatar.Initials = new ClientProfile { Name = source.ClientName }.Initials;
            ClientAvatar.Accent = source.Accent;
            AutomationProperties.SetName(Card, TitleText.Text);
            AutomationProperties.SetHelpText(Card, source.About);
            Tint();

            ThemeManager.Changed += Tint;
            AppState.Current.PropertyChanged += OnAppState;
            _owner.Unloaded += OnOwnerGone;
            if (_window != null) { _window.PreviewGotKeyboardFocus += KeepFocusInside; _window.Closing += OnAppClosing; }
        }

        private void Show(string chosenId)
        {
            ClientProfile p = _source.Client;
            Load(p.FindReply(chosenId) ?? p.FindReply(p.DefaultReplyId) ?? p.ReplyTemplates[0]);
            Scrim.Opacity = 0;
            Motion.To(Scrim, OpacityProperty, 1, 160);
            Motion.Enter(Card, 0, 12, 200);
            UpdateLayout();
            TextField.Focus();
        }

        /// The client editor wears the edited client's colour, and so does the window it opens.
        private void Tint()
        {
            foreach (string k in AccentKeys) if (_owner.Resources.Contains(k)) Resources[k] = _owner.Resources[k];
        }

        // ---------------------------------------------------------------- what is on the right

        private static string Lines(string s) { return (s ?? "").Replace("\r\n", "\n"); }
        private bool IsNew { get { return _id == null; } }
        private bool IsDirty { get { return ReplyTemplates.CleanName(NameField.Text) != _name || Lines(TextField.Text) != _text; } }

        private void Load(ReplyTemplate t)
        {
            string was = _id;
            _id = t == null ? null : t.Id;
            _name = t == null ? "" : t.Name;
            _text = Lines(t == null ? _typed : t.Text);
            _justSaved = false;
            _filling = true;
            if (NameField.Text != _name) NameField.Text = _name;
            if (Lines(TextField.Text) != _text)                     // after a save it is the same, and the caret stays where it was
            {
                TextField.Text = _text;
                TextField.CaretIndex = 0;                           // a long text shows its beginning
                TextField.ScrollToHome();
            }
            if (_id != was) foreach (TextBox b in new[] { NameField, TextField }) { b.IsUndoEnabled = false; b.IsUndoEnabled = true; }        // Ctrl+Z must not bring in another template
            _filling = false;
            ShowErrors(null, null);
            FillList();
            Follow();
        }

        private void FillList()
        {
            ClientProfile p = _source.Client;
            if (p == null) return;
            bool hadFocus = List.IsKeyboardFocusWithin;
            List<ReplyRow> rows = p.ReplyTemplates.Select(t => new ReplyRow { Id = t.Id, Name = t.Name, Note = t.Id == p.DefaultReplyId ? "Default" : "" }).ToList();
            if (IsNew) rows.Add(new ReplyRow { Name = "New template", Note = "Not saved yet" });
            _filling = true;
            List.ItemsSource = rows;
            List.SelectedItem = rows.FirstOrDefault(r => r.Id == _id);
            _filling = false;
            if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem);
            if (hadFocus) FocusRow();
        }

        /// Everything that depends on what is typed, saved or running.
        private void Follow()
        {
            ClientProfile p = _source.Client;
            string locked = _source.Locked;
            bool can = locked == null && p != null, isDefault = p != null && _id == p.DefaultReplyId;
            LockedNote.Text = locked;
            NameField.IsReadOnly = TextField.IsReadOnly = !can;
            Chips.IsEnabled = can;
            NewButton.Visibility = IsNew ? Visibility.Collapsed : Visibility.Visible;          // its line in the list has taken its place
            NewButton.IsEnabled = SaveButton.IsEnabled = DeleteButton.IsEnabled = DefaultButton.IsEnabled = can;
            DeleteButton.Visibility = IsNew ? Visibility.Collapsed : Visibility.Visible;
            DefaultButton.Visibility = IsNew || isDefault ? Visibility.Collapsed : Visibility.Visible;
            DefaultNote.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;

            string text = Lines(TextField.Text);
            StandardButton.Visibility = can && text.Trim().Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            TypedNote.Visibility = IsNew && !string.IsNullOrEmpty(_typed) && text == Lines(_typed) ? Visibility.Visible : Visibility.Collapsed;
            HintText.Text = ReplyText.Hint(text);

            bool dirty = IsDirty;
            if (dirty) _justSaved = false;
            Live.Say(StatusText, locked != null ? "Waiting for the run to finish" : dirty ? "Unsaved changes" : _justSaved ? _source.SavedText : "");
            StatusIcon.Text = locked != null ? "\uE823" : dirty ? "\uE70F" : "\uE73E";
            StatusIcon.SetResourceReference(TextBlock.ForegroundProperty, locked == null && !dirty ? "Success" : "Ink2");
            StatusIcon.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowErrors(string name, string text)
        {
            ShowError(NameField, NameErrorLine, NameError, name);
            ShowError(TextField, TextErrorLine, TextError, text);
        }

        private static void ShowError(TextBox field, FrameworkElement line, TextBlock words, string error)
        {
            bool appears = error != null && line.Visibility != Visibility.Visible;
            line.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            Live.Say(words, error);
            AutomationProperties.SetHelpText(field, error ?? "");
            if (error != null) field.SetResourceReference(BorderBrushProperty, "Danger"); else field.ClearValue(BorderBrushProperty);
            if (appears) Motion.Enter(line, 0, -4, 180);
        }

        private void OnTyped(object sender, TextChangedEventArgs e)
        {
            if (_filling) return;
            if (sender == NameField) ShowError(NameField, NameErrorLine, NameError, null); else ShowError(TextField, TextErrorLine, TextError, null);
            Follow();
        }

        private void OnChip(object sender, RoutedEventArgs e)
        {
            TextField.SelectedText = (string)((Button)sender).Tag;
            TextField.CaretIndex = TextField.SelectionStart + TextField.SelectionLength;
            TextField.Focus();
        }

        private void OnStandard(object sender, RoutedEventArgs e)
        {
            TextField.Text = new ClientProfile().AutoReplyMessage;
            TextField.Focus();
            TextField.CaretIndex = TextField.Text.Length;
        }

        // ---------------------------------------------------------------- another template

        private async void OnPick(object sender, SelectionChangedEventArgs e)
        {
            ReplyRow to = List.SelectedItem as ReplyRow;
            if (_filling || to == null || to.Id == _id) return;
            if (IsDirty)
            {
                _filling = true;                                    // stays on the edited one until the question is answered
                List.SelectedItem = List.Items.Cast<ReplyRow>().FirstOrDefault(r => r.Id == _id);
                _filling = false;
                if (!await MayDiscard()) return;
            }
            ClientProfile p = _source.Client;
            ReplyTemplate t = p == null ? null : p.FindReply(to.Id);
            if (t == null) return;
            Load(t);
            Motion.Enter(Fields, 0, 6, 160);
        }

        private async void OnNew(object sender, RoutedEventArgs e)
        {
            if (!await MayDiscard()) return;
            Load(null);
            Motion.Enter(Fields, 0, 6, 160);
            NameField.Focus();
        }

        /// True when there is nothing to lose or the technician agreed to lose it.
        private async Task<bool> MayDiscard()
        {
            if (!IsDirty) return true;
            if (_asking) return false;
            _asking = true;
            try
            {
                return await _dialogs.ShowAsync(new DialogSpec
                {
                    Title = "Discard your changes?", ConfirmText = "Discard", CancelText = "Keep editing", Danger = true,
                    Body = IsNew ? "The new template hasn't been saved yet." : "Your changes to \u201C" + _name + "\u201D haven't been saved."
                });
            }
            finally { _asking = false; }
        }

        // ---------------------------------------------------------------- save, default, delete

        private void OnSave(object sender, RoutedEventArgs e) { Save(); }

        private async void Save()
        {
            if (_asking || _source.Locked != null) { Follow(); return; }
            string problem = null;
            try
            {
                ReplyTemplate t = _source.Save(_id, NameField.Text, TextField.Text);
                if (IsNew && Lines(t.Text) == Lines(_typed)) _typed = null;
                Load(t);
                _justSaved = true;
                Follow();
                Motion.Pop(StatusIcon);
            }
            catch (InvalidOperationException ex) { problem = ex.Message; }
            if (problem == null) return;

            string name = ReplyTemplates.CleanName(NameField.Text);
            ClientProfile p = _source.Client;
            bool badName = name.Length == 0 || name.Length > ReplyTemplate.MaxName
                || p != null && p.ReplyTemplates.Any(t => t.Id != _id && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (badName) { ShowErrors(problem, null); NameField.Focus(); NameField.SelectAll(); return; }
            if (string.IsNullOrWhiteSpace(TextField.Text)) { ShowErrors(null, problem); TextField.Focus(); return; }
            await Tell("Couldn't save the template", problem + "\n\nWhat you typed is still here.");
            if (p != null && !IsNew && p.FindReply(_id) == null) { _id = null; _name = _text = ""; FillList(); Follow(); }        // deleted meanwhile: Save makes a new one
        }

        private async void OnMakeDefault(object sender, RoutedEventArgs e)
        {
            string problem = Try(delegate { _source.SetDefault(_id); });
            if (problem != null) { await Tell("Couldn't change the default", problem); return; }
            FillList();                                             // not Load: unsaved typing stays
            Follow();
            if (DefaultButton.Visibility != Visibility.Visible) CloseButton.Focus();       // the button that had the focus is gone
        }

        private async void OnDelete(object sender, RoutedEventArgs e)
        {
            ClientProfile p = _source.Client;
            if (IsNew || p == null || _asking) return;
            if (p.ReplyTemplates.Count == 1)
            {
                await Tell("This is the only template", p.ReplyTemplates[0].Name + " can't be deleted, because every client needs at least one automatic reply. You can change it, or add another one first.");
                return;
            }
            ReplyTemplate next = p.ReplyTemplates.First(t => t.Id != _id);
            string body = "Only " + _source.ClientName + " has this template." + (_id == p.DefaultReplyId ? " \u201C" + next.Name + "\u201D becomes the default." : "") + (IsDirty ? " Your unsaved changes go too." : "");
            _asking = true;
            bool yes;
            try { yes = await _dialogs.ShowAsync(new DialogSpec { Title = "Delete \u201C" + _name + "\u201D?", Body = body, ConfirmText = "Delete", CancelText = "Cancel", Danger = true }); }
            finally { _asking = false; }
            if (!yes) return;
            string problem = Try(delegate { _source.Delete(_id); });
            if (problem != null) { await Tell("Couldn't delete the template", problem); return; }
            p = _source.Client;
            Load(p.FindReply(p.DefaultReplyId));
            Motion.Enter(Fields, 0, 6, 160);
            FocusRow();
        }

        private static string Try(Action change)
        {
            try { change(); return null; }
            catch (InvalidOperationException ex) { return ex.Message; }
        }

        private async Task Tell(string title, string body)
        {
            _asking = true;
            try { await _dialogs.AlertAsync(title, body); }
            finally { _asking = false; }
        }

        // ---------------------------------------------------------------- closing

        private void OnClose(object sender, RoutedEventArgs e) { CloseAsync(); }
        private async void CloseAsync() { if (!_asking && await MayDiscard()) Leave(); }

        private static UIElement EditButton(DependencyObject under)
        {
            ReplyPicker picker = under as ReplyPicker;
            if (picker != null && picker.IsVisible) return picker.EditButton;
            UIElement found = null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(under) && found == null; i++) found = EditButton(VisualTreeHelper.GetChild(under, i));
            return found;
        }

        private void Leave()
        {
            if (_closing) return;
            _closing = true;
            _open = null;
            ThemeManager.Changed -= Tint;
            AppState.Current.PropertyChanged -= OnAppState;
            _owner.Unloaded -= OnOwnerGone;
            if (_window != null) { _window.PreviewGotKeyboardFocus -= KeepFocusInside; _window.Closing -= OnAppClosing; }
            IsHitTestVisible = false;
            UIElement back = _returnTo as UIElement;
            if (back == null || !back.IsVisible) back = EditButton(_owner);          // the page was built again behind the window, for another width
            if ((back == null || !back.IsVisible || !back.IsEnabled || !back.Focus()) && _window != null) _window.Focus();
            Motion.To(Scrim, OpacityProperty, 0, 140);
            Motion.Exit(Card, delegate { _layer.Children.Remove(this); }, 0, 6, 140);
        }

        /// The page underneath went away, and with it what this window belongs to.
        private void OnOwnerGone(object sender, RoutedEventArgs e) { Leave(); }

        /// Closing the app asks about unsaved templates too. The window is closed again afterwards, because it can't be closed inside its own Closing event.
        private async void OnAppClosing(object sender, CancelEventArgs e)
        {
            if (e.Cancel || !IsDirty) return;
            e.Cancel = true;
            if (_asking || !await MayDiscard()) return;
            Leave();
            Action close = _window.Close;
            DispatcherOperation later = _window.Dispatcher.BeginInvoke(close);
        }

        // ---------------------------------------------------------------- keyboard and focus


        private void FocusRow()
        {
            List.UpdateLayout();
            ListBoxItem row = List.SelectedItem == null ? null : List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) as ListBoxItem;
            if (row == null || !row.Focus()) List.Focus();
        }

        /// After the dialogs, which take Esc for themselves while one is open.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || _dialogs.IsOpen) return;
            if (e.Key == Key.Escape) { e.Handled = true; CloseAsync(); }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Enter && e.OriginalSource == NameField) { e.Handled = true; Save(); }
        }

        private static void OnAnyWindowKey(object sender, KeyEventArgs e)
        {
            ReplyWindow w = _open;
            if (w == null || sender != w._window || w._dialogs.IsOpen) return;
            bool page = e.Key == Key.K || e.Key >= Key.D1 && e.Key <= Key.D4 || e.Key >= Key.NumPad1 && e.Key <= Key.NumPad4;
            if (page && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; return; }
            // After Alt+Tab the focus can be on the window itself. Tab must not walk through the page behind.
            if (Keyboard.FocusedElement == null || Keyboard.FocusedElement == w._window) { w.TextField.Focus(); if (e.Key == Key.Tab || e.Key == Key.Enter) e.Handled = true; }
        }

        private void KeepFocusInside(object sender, KeyboardFocusChangedEventArgs e)
        {
            Visual to = e.NewFocus as Visual;
            if (_dialogs.IsOpen || to == null || to == _window || Card.IsAncestorOf(to)) return;
            if (PresentationSource.FromVisual(to) != PresentationSource.FromVisual(this)) return;       // a text field's own right-click menu
            e.Handled = true;
        }

        private void OnAppState(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "IsRunning" && e.PropertyName != "ActiveClient") return;
            if (Dispatcher.CheckAccess()) Follow(); else Dispatcher.BeginInvoke(new Action(Follow));
        }

        /// The list takes the room that is left above the button.
        private void OnListPaneSized(object sender, SizeChangedEventArgs e) { List.MaxHeight = Math.Max(80, e.NewSize.Height - NewButton.MinHeight - 6); }
    }
}

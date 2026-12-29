using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views.Steps
{
    /// Engine states plus three the app adds: "waiting", "unknown" (was in progress when contact was lost) and "notrun".
    internal static class RunStates
    {
        public static bool IsFinal(string s) { return s == "success" || s == "failed" || s == "skipped" || s == "nothing" || s == "warning"; }
        public static string Label(string s) { return s == "unknown" ? "Unknown" : s == "notrun" ? "Not run" : StateUi.Label(s); }
        public static string Glyph(string s) { return s == "unknown" ? "\uE897" : s == "notrun" ? "\uE738" : StateUi.Glyph(s); }
        public static string BrushKey(string s) { return s == "unknown" ? "Danger" : StateUi.BrushKey(s); }
        public static string SoftBrushKey(string s) { return s == "unknown" ? "DangerSoft" : StateUi.SoftBrushKey(s); }
        public static int Rank(string s) { return s == "unknown" ? 0 : s == "failed" ? 1 : s == "warning" ? 2 : s == "skipped" ? 3 : 4; }

        /// "14 done, 1 failed, 2 not run"
        public static string Counts(IEnumerable<RunItem> items)
        {
            List<RunItem> all = items.ToList();
            List<string> parts = new List<string>();
            Action<string, string> add = delegate(string state, string word) { int n = all.Count(i => i.State == state); if (n > 0) parts.Add(n + " " + word); };
            add("success", "done"); add("failed", "failed"); add("unknown", "unknown"); add("warning", "partly done"); add("skipped", "skipped"); add("nothing", "with nothing to do"); add("notrun", "not run");
            return string.Join(", ", parts);
        }
    }

    /// Round state badge. Spins while running and settles with one soft pulse.
    public class StateMark : Grid
    {
        public static readonly DependencyProperty StateProperty = DependencyProperty.Register("State", typeof(string), typeof(StateMark), new PropertyMetadata("waiting", delegate(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((StateMark)d).Update((string)e.OldValue); }));
        public static readonly DependencyProperty SizeProperty = DependencyProperty.Register("Size", typeof(double), typeof(StateMark), new PropertyMetadata(20.0, delegate(DependencyObject d, DependencyPropertyChangedEventArgs e) { ((StateMark)d).Update(null); }));
        public string State { get { return (string)GetValue(StateProperty); } set { SetValue(StateProperty, value); } }
        public double Size { get { return (double)GetValue(SizeProperty); } set { SetValue(SizeProperty, value); } }

        private readonly Grid _badge = new Grid();
        private readonly Ellipse _disc = new Ellipse();
        private readonly TextBlock _glyph = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Ellipse _arc = new Ellipse { StrokeThickness = 2, StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5), Visibility = Visibility.Collapsed };
        private readonly RotateTransform _spin = new RotateTransform();

        public StateMark()
        {
            _glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            _arc.RenderTransform = _spin;
            _badge.Children.Add(_disc); _badge.Children.Add(_glyph); _badge.Children.Add(_arc);
            Children.Add(_badge);
            Update(null);
        }

        private void Update(string old)
        {
            string s = string.IsNullOrEmpty(State) ? "waiting" : State;
            bool idle = s == "waiting", busy = s == "running";
            Width = Height = Size;
            _disc.StrokeThickness = 1.5;
            if (idle) { _disc.Fill = Brushes.Transparent; _disc.SetResourceReference(Shape.StrokeProperty, "Line"); }
            else { _disc.SetResourceReference(Shape.FillProperty, RunStates.SoftBrushKey(s)); _disc.Stroke = null; }
            _glyph.Text = idle || busy ? "" : RunStates.Glyph(s);
            _glyph.FontSize = Size * 0.52;
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, RunStates.BrushKey(s));

            _arc.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (busy)
            {
                double around = Math.PI * (Size - 2) / 2;               // dash lengths are in stroke widths
                _arc.StrokeDashArray = new DoubleCollection { around * 0.3, around };
                _arc.SetResourceReference(Shape.StrokeProperty, "AccentText");
                if (Motion.Enabled) _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            else
            {
                _spin.BeginAnimation(RotateTransform.AngleProperty, null);
                if (IsLoaded && (old == "running" || old == "waiting") && !idle) Motion.Pop(_badge);
            }
        }
    }

    public class RunItem : ObservableObject
    {
        private string _state = "waiting", _message = "";
        public int ActionId { get; set; }
        public string Title { get; set; }
        public bool Tried { get; set; }                  // the engine said it started this step
        public bool Late { get; set; }                   // the OneDrive copy and what waits for it: comes when everybody has been through the other steps
        public string State { get { return _state; } set { if (Set(ref _state, value)) { Raise("Lead"); Raise("Detail"); } } }
        public string Message { get { return _message; } set { if (Set(ref _message, value ?? "")) { Raise("Lead"); Raise("Detail"); } } }

        private bool Plain { get { return _state == "success" || _state == "nothing" || _state == "notrun" || _state == "waiting"; } }

        /// Every state is said in words. Only the ones worth a look are emphasised.
        public string Lead { get { return Plain ? "" : RunStates.Label(_state) + (_message == "" ? "" : ". "); } }
        public string Detail { get { return !Plain ? _message : _state == "waiting" ? "" : _message == "" ? RunStates.Label(_state) : _state == "success" ? _message : RunStates.Label(_state) + ". " + _message; } }
    }

    public class RunPerson : ObservableObject
    {
        private string _state = "waiting", _summary = "Waiting";
        private bool _expanded, _shown, _copied;

        public string UserId { get; set; }
        public string RawUpn { get; set; }
        public string Upn { get; set; }
        public string Name { get; set; }
        public string Initials { get; set; }
        public List<RunItem> Steps { get; set; }
        public bool Started { get; set; }
        public bool Done { get; set; }
        public bool Now { get; set; }                    // the engine is at this person
        public bool Touched { get; set; }                // the technician opened or closed it, so leave it alone

        public string State { get { return _state; } set { if (Set(ref _state, value)) Raise("Spoken"); } }
        public string Summary { get { return _summary; } set { if (Set(ref _summary, value)) Raise("Spoken"); } }
        public bool IsExpanded { get { return _expanded; } set { Set(ref _expanded, value); } }
        public string Spoken { get { return Name + ", " + Summary; } }

        public List<string> Notes = new List<string>();  // warnings that belong to no step

        public CopyPlan Plan { get; set; }               // what the review says about the OneDrive, null without step 18
        public CopyRecord Copy { get; set; }             // the latest that is known about the copy: from this run, or from the one it finishes
        public CopyBlock Block { get; set; }             // what the results say about it, null without step 18
        public int CopyTotal { get; set; }               // files and folders to copy, 0 until Microsoft was asked, and again when the OneDrive was emptied meanwhile
        public int CopyDone { get; set; }                // how many of them are in the archive
        public TimeSpan? CopyFrom { get; set; }          // when the run first heard that Microsoft is at it
        public bool CopyLooked { get; set; }             // this run has seen the archive: there is a record from it
        public bool IsCopying { get { return CopyFrom != null && Steps.Any(i => i.ActionId == Copies.Step && i.State == "running"); } }
        public bool LeftOut { get { return Plan != null && Plan.LeaveOut; } }
        public bool Finishing { get { return Plan != null && Plan.Earlier != null; } }

        public string Password { get; set; }             // memory only
        public bool InFile { get; set; }                 // also in the run's password file
        public bool HasPassword { get { return !string.IsNullOrEmpty(Password); } }
        public bool IsShown { get { return _shown; } set { if (Set(ref _shown, value)) { Raise("PasswordText"); Raise("PasswordSpoken"); Raise("ShowText"); Raise("ShowSpoken"); } } }
        public bool IsCopied { get { return _copied; } set { if (Set(ref _copied, value)) { Raise("CopyText"); Raise("CopySpoken"); } } }
        public string PasswordText { get { return _shown ? Password : new string('\u2022', 16); } }
        public string PasswordSpoken { get { return _shown ? Password : "Hidden password"; } }
        public string ShowText { get { return _shown ? "Hide" : "Show"; } }
        public string ShowSpoken { get { return ShowText + " the new password for " + Name; } }
        public string CopyText { get { return _copied ? "Copied" : "Copy"; } }
        public string CopySpoken { get { return (_copied ? "Copied. Copy again: " : "Copy ") + "the new password for " + Name; } }

        public string Link { get; set; }                 // http(s) only
        public string UploadError { get; set; }
        public bool HasLink { get { return Link != null; } }
        public string LinkSpoken { get { return "Open the status file for " + Name + " in SharePoint"; } }

        /// The engine refused this person (no snapshot, account gone or renamed), so it skipped everything.
        public bool Untouched { get { return Steps.Count > 0 && Steps.All(i => i.State == "skipped") && !Steps.All(AsChosen); } }

        /// Skipped because the technician left this OneDrive out on the review: nothing to look at.
        public bool AsChosen(RunItem i) { return LeftOut && i.ActionId == Copies.Step && i.State == "skipped"; }

        public void Refresh(bool over)
        {
            int final = Steps.Count(i => RunStates.IsFinal(i.State));
            if (!over && !Started) return;
            if (!over && !Done && !Now && Steps.Any(i => i.Late && !RunStates.IsFinal(i.State)))
            {
                // Everybody goes through the other steps before the first OneDrive is copied. Until then nothing happens here. Microsoft copies them all at the same time.
                int failed = Steps.Count(i => i.State == "failed");
                bool skipped = final > 0 && Steps.All(i => i.State == "skipped" || i.State == "waiting");           // refused: there may be nothing to come
                bool copied = LeftOut || Steps.Any(i => i.ActionId == Copies.Step && RunStates.IsFinal(i.State));
                State = failed > 0 ? "failed" : skipped ? "skipped" : IsCopying ? "running" : "waiting";
                Summary = final + " of " + Steps.Count + (failed > 0 ? ", " + failed + " failed" : "")
                    + (skipped ? " skipped" : copied ? Steps.Any(i => i.ActionId == 13) ? ", the licenses follow" : "" : IsCopying ? ", the OneDrive is being copied" : ", the OneDrive follows");
                return;
            }
            if (!over && !Done) { State = "running"; Summary = final + " of " + Steps.Count; return; }
            if (Untouched) { State = "failed"; Summary = Finishing ? "Not checked" : "Not offboarded"; return; }
            foreach (string s in new[] { "unknown", "failed", "notrun", "warning", "skipped" })
                if (Steps.Any(i => i.State == s && !AsChosen(i))) { State = s; Summary = Steps.All(i => i.State == "notrun") ? "Not started" : RunStates.Counts(Steps.Where(i => i.State != "nothing")); return; }
            State = "success";
            Summary = "Done";
        }
    }

    public class RunIssue
    {
        public int Step { get; set; }                    // 0: about several steps, or none
        public string State { get; set; }
        public string Person { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public List<RunIssuePart> Parts { get; set; }    // several people: what is different for each of them. Message then holds for all.
        public string Check { get; set; }                // where to look it up, on a quieter line of its own
        public bool ShowPerson { get; set; }
        public bool IsFirst { get; set; }
        public string Word { get; set; }                 // instead of the state's own word
        public string Lead { get { return State == "notrun" ? "" : (Word ?? RunStates.Label(State)) + ". "; } }
        public bool HasParts { get { return Parts != null; } }
        public bool HasCheck { get { return !string.IsNullOrEmpty(Check); } }

        private const int WipeStep = 10;
        private const string WipeForAll = " Nothing is confirmed as wiped yet.";
        private static readonly Regex WipeCheck = new Regex(@" (To check: [^.]*> Manage mobile devices\.(?: 'Wipe Successful' [^.]*\.)?)", RegexOptions.CultureInvariant);

        /// The same thing for several people is one row with their names. A phone wipe names the devices of each person, so the engine words it in
        /// three parts (Invoke-OffActWipe): the devices, what holds for everybody, and where to look. What doesn't fit that stays in the message.
        public static List<RunIssue> Together(IEnumerable<RunIssue> rows)
        {
            List<RunIssue> result = new List<RunIssue>();
            Dictionary<string, RunIssue> wipes = new Dictionary<string, RunIssue>();
            Dictionary<RunIssue, int> people = new Dictionary<RunIssue, int>();
            foreach (List<RunIssue> same in rows.GroupBy(x => x.State + "|" + x.Title + "|" + x.Word + "|" + x.Message).Select(g => g.ToList()))
            {
                RunIssue row = same[0], first;
                row.Person = string.Join(", ", same.Select(x => x.Person));
                Match look = row.Step == WipeStep ? WipeCheck.Match(row.Message) : Match.Empty;
                if (look.Success) { row.Check = look.Groups[1].Value; row.Message = row.Message.Remove(look.Index, look.Length); }
                int at = look.Success && row.ShowPerson ? row.Message.IndexOf(WipeForAll, StringComparison.Ordinal) : -1;
                if (at <= 0) { result.Add(row); continue; }

                RunIssuePart own = new RunIssuePart { Who = row.Person, What = row.Message.Substring(0, at) };
                string key = row.State + "|" + row.Check + "|" + row.Message.Substring(at);
                if (!wipes.TryGetValue(key, out first)) { row._own = own; people[row] = same.Count; wipes[key] = row; result.Add(row); continue; }
                if (first.Parts == null) { first.Parts = new List<RunIssuePart> { first._own }; first.Message = first.Message.Substring(first._own.What.Length + 1); }
                first.Parts.Add(own);
                people[first] += same.Count;
                first.Person = people[first] + " people";
            }
            return result;
        }

        private RunIssuePart _own;
    }

    public class RunIssuePart
    {
        public string Who { get; set; }
        public string What { get; set; }
    }

    /// What the results say about one person's OneDrive.
    public class CopyBlock : ObservableObject
    {
        public enum Kinds { NotCopied, Open, Done, Quiet }

        private bool _busy, _unfolded;
        public RunPerson Owner { get; set; }
        public Kinds Kind { get; set; }
        public string State { get; set; }
        public bool ShowPerson { get; set; }
        public bool IsFirst { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }                 // what is known: numbers, or what went wrong
        public string Note { get; set; }                 // what that means for the licenses and the app
        public string When { get; set; }                 // when it makes sense to press the button
        public bool Repeats { get; set; }                // never begun: the list of what is left says so too
        public bool Over { get; set; }                   // not finished, and Microsoft isn't at work on it: no reason to wait

        public string Person { get { return Owner.Name; } }
        public bool IsOpen { get { return Kind == Kinds.Open; } }
        public bool IsQuiet { get { return Kind == Kinds.Quiet; } }
        public bool HasText { get { return !string.IsNullOrEmpty(Text); } }
        public bool HasNote { get { return !string.IsNullOrEmpty(Note); } }
        public bool HasWhen { get { return !string.IsNullOrEmpty(When); } }
        public string FinishSpoken { get { return FinishText + ", " + Person; } }
        public string FinishText { get { return _busy ? "Opening the review" : "Check the copy and finish"; } }
        public bool Busy { get { return _busy; } set { if (Set(ref _busy, value)) { Raise("CanPress"); Raise("FinishText"); Raise("FinishSpoken"); } } }
        public bool CanPress { get { return !_busy; } }

        public string Folder { get { return Owner.Copy == null ? null : RunSession.WebLink(Owner.Copy.FolderUrl); } }
        public bool HasFolder { get { return Folder != null; } }
        public string FolderSpoken { get { return "Open the folder with the files of " + Person; } }

        public List<string> Lines { get { return Owner.Copy == null || Owner.Copy.Notes == null ? new List<string>() : Owner.Copy.Notes.Where(n => !string.IsNullOrWhiteSpace(n)).ToList(); } }
        public bool HasLines { get { return Lines.Count > 0; } }
        public string LinesText { get { return "What wasn't copied or is different (" + (Lines.Count >= 50 ? "first 50" : Lines.Count.ToString()) + ")"; } }
        public string LinesSpoken { get { return LinesText + ", " + Person; } }
        public bool Unfolded { get { return _unfolded; } set { Set(ref _unfolded, value); } }

        public int Rank { get { return Kind == Kinds.NotCopied ? 0 : Kind == Kinds.Open ? (State == "warning" ? 2 : 1) : Kind == Kinds.Done ? 3 : 4; } }
    }

    public class CommandEntry
    {
        public int Number { get; set; }
        public string At { get; set; }
        public string Command { get; set; }
        public string Answer { get; set; }
    }

    /// The commands of the OneDrive copies, for "Show commands". Only in memory: they never go into a file or into History.
    public class CommandLog : ObservableObject
    {
        public const int Most = 500;
        public const double Height = 200;
        private const string Gap = "  ";
        private readonly List<CommandEntry> _entries = new List<CommandEntry>();
        private int _count;
        private bool _open, _copied;
        private double _room = Height;

        public event Action Changed;
        public List<CommandEntry> Entries { get { return _entries; } }
        public bool HasAny { get { return _entries.Count > 0; } }
        public bool IsOpen { get { return _open; } set { Set(ref _open, value); } }
        public double Room { get { return _room; } set { Set(ref _room, value); } }              // how high the list may be
        public bool IsCopied { get { return _copied; } set { if (Set(ref _copied, value)) { Raise("CopyText"); Raise("CopySpoken"); } } }       // everything that is in the list
        public string CopyText { get { return _copied ? "Copied" : "Copy"; } }
        public string CopySpoken { get { return _copied ? "Copied. Copy all commands again" : "Copy all commands"; } }

        /// Tell() comes after the last of them.
        public void Add(DateTime at, string command, string answer)
        {
            _entries.Add(new CommandEntry { Number = ++_count, At = at.ToString("h:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture).PadLeft(11) + Gap, Command = Tidy(command), Answer = Tidy(answer) });
            // A copy can take hours, with several looks a minute. The requests to copy stay in the list, the oldest looks go.
            if (_entries.Count > Most) _entries.RemoveAt(Math.Max(0, _entries.FindIndex(e => !e.Command.Contains("-Method POST"))));
            IsCopied = false;
        }
        public void Clear() { _entries.Clear(); IsOpen = false; Tell(); }
        public void Tell() { Raise("HasAny"); Action h = Changed; if (h != null) h(); }

        /// The lines of one entry, without the time.
        public static IEnumerable<string> Lines(CommandEntry e) { return e.Command.Split('\n').Concat(e.Answer == "" ? new string[0] : ("Answer: " + e.Answer).Split('\n')); }
        public string Text { get { return string.Join(Environment.NewLine, _entries.Select(e => e.At + string.Join(Environment.NewLine + new string(' ', e.At.Length), Lines(e)))); } }
        private static string Tidy(string s) { return (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' '); }
    }

    /// Shows a CommandLog, its DataContext: text that can be selected, the newest at the bottom. It stays there until somebody scrolls up.
    public class CommandView : RichTextBox
    {
        private CommandLog _log;
        private bool _follow = true;

        public CommandView()
        {
            IsReadOnly = true; IsReadOnlyCaretVisible = true; IsUndoEnabled = false;
            Document = new FlowDocument { PagePadding = new Thickness(0) };
            DataContextChanged += delegate { Listen(IsVisible); };
            IsVisibleChanged += delegate { Listen(IsVisible); };
            AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrolled));
        }

        private void Listen(bool on)
        {
            if (_log != null) _log.Changed -= Sync;
            _log = on ? DataContext as CommandLog : null;
            if (_log == null) return;
            _log.Changed += Sync;
            _follow = true;
            Document.Blocks.Clear();
            Sync();
            CaretPosition = Document.ContentEnd;
        }

        private void Sync()
        {
            int last = Document.Blocks.LastBlock == null ? 0 : (int)Document.Blocks.LastBlock.Tag;
            HashSet<int> there = new HashSet<int>(_log.Entries.Select(e => e.Number));
            List<Block> gone = Document.Blocks.Where(b => !there.Contains((int)b.Tag)).ToList();
            if (gone.Count > 0)
            {
                TextPointer read = _follow ? null : GetPositionFromPoint(new Point(ActualWidth / 2, 12), true);
                double at = read == null ? 0 : read.GetCharacterRect(LogicalDirection.Forward).Top;
                foreach (Block b in gone) Document.Blocks.Remove(b);
                if (read != null) { UpdateLayout(); ScrollToVerticalOffset(Math.Max(0, VerticalOffset + read.GetCharacterRect(LogicalDirection.Forward).Top - at)); UpdateLayout(); }        // what is being read stays where it is
            }
            foreach (CommandEntry e in _log.Entries.Where(e => e.Number > last)) Document.Blocks.Add(Row(e));
            if (_follow && Selection.IsEmpty) ScrollToEnd();
        }

        private Paragraph Row(CommandEntry e)
        {
            double indent = new FormattedText(e.At, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
            Paragraph p = new Paragraph { FontFamily = FontFamily, FontSize = FontSize, Tag = e.Number, Margin = new Thickness(indent, 0, 0, 6), TextIndent = -indent, TextAlignment = TextAlignment.Left };
            p.Inlines.Add(Part(e.At, "Ink3"));
            int command = e.Command.Split('\n').Length, n = 0;
            foreach (string line in CommandLog.Lines(e))
            {
                if (n > 0) p.Inlines.Add(new LineBreak());
                p.Inlines.Add(Part(line, n++ < command ? "Ink" : "Ink2"));
            }
            return p;
        }
        private static Run Part(string text, string brush) { Run r = new Run(text); r.SetResourceReference(TextElement.ForegroundProperty, brush); return r; }

        private void OnScrolled(object sender, ScrollChangedEventArgs e)
        {
            bool grown = e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0;
            if (!grown) _follow = VerticalOffset >= ExtentHeight - ViewportHeight - 4;
            else if (e.VerticalChange < 0 && e.ExtentHeightChange >= 0 && e.ViewportHeightChange == 0) _follow = false;
            else if (_follow && Selection.IsEmpty) ScrollToEnd();
        }

        /// At its end the wheel moves the page.
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            UIElement page = VisualParent as UIElement;
            if (e.Handled || page == null || (e.Delta > 0 ? VerticalOffset > 0 : VerticalOffset < ExtentHeight - ViewportHeight - 1)) return;
            e.Handled = true;
            page.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = this });
        }
    }

    /// One confirmed run. Lives apart from the screen, so leaving the page and coming back never starts it twice and never loses the results.
    public class RunSession
    {
        public enum Phase { Running, Finished, Interrupted, NotStarted }

        public static RunSession Current { get; private set; }
        private static RunPlan _confirmed;

        /// Called by the review step when the technician presses the confirmed button. Good for one start, of exactly this plan.
        internal static void Confirm(RunPlan plan) { _confirmed = plan; }
        public static bool Pending { get { return _confirmed != null; } }

        /// The session to show: a new run if one was just confirmed, otherwise the one that is running or finished. Null if there is none.
        public static RunSession Enter()
        {
            RunPlan plan = _confirmed;
            _confirmed = null;
            if (plan == null || AppState.Current.IsRunning || (Current != null && Current.Stage == Phase.Running)) return Current;
            if (Current != null) Current.Forget();
            Current = new RunSession();
            // The last look before anything changes. Nothing can come between this and the request: both happen in one go on the UI thread.
            if (plan.Same(RunPlan.Now())) Current.Run();
            else Current.Refuse();
            return Current;
        }

        /// The people, steps, options or sign-in are no longer what the technician looked at and confirmed.
        private void Refuse()
        {
            Stage = Phase.NotStarted;
            Headline = "The run didn't start";
            HeadState = "failed";
            SubLine = AppState.Current.IsConnected ? "Something changed after you checked the box, so nothing was done. Go back to the review and look it over again."
                : "You were signed out before the run started, so nothing was done. Go back to the review and connect again.";
            foreach (RunItem i in People.SelectMany(p => p.Steps)) i.State = "notrun";
        }

        public Phase Stage { get; private set; }
        public string Client { get; private set; }
        public List<RunPerson> People { get; private set; }
        public int Total { get; private set; }
        public int Finished { get; private set; }
        public RunPerson NowPerson { get; private set; }
        public RunItem NowItem { get; private set; }
        public string Activity { get; private set; }     // what the engine does outside the listed steps
        public bool Stopping { get; private set; }
        public RunPerson Copying { get; private set; }   // whose OneDrive copy the page shows now, null while none is going on
        public int OtherCopies { get; private set; }     // more copies that Microsoft is working on
        public bool Later { get; private set; }          // the technician pressed "Finish later"
        public CommandLog Commands { get; private set; }
        /// Why nothing happens at the moment, or null.
        public string Hint { get { return RunWords.Hint(_waiting, Elapsed - _lastNews, AppState.Current.IsDemo); } }
        public TimeSpan Elapsed { get { return _clock.Elapsed; } }
        public RunResult Result { get; private set; }
        public string Error { get; private set; }
        public string Folder { get; private set; }
        public string HeadState { get; private set; }
        public string Headline { get; private set; }
        public string SubLine { get; private set; }
        public string Todo { get; private set; }         // what is left to do about OneDrives, in one line. Null if nothing is
        public List<RunIssue> Issues { get; private set; }
        public List<CopyBlock> Blocks { get; private set; }

        public event Action Updated;                     // at most ten times a second, however many events arrive
        public event Action Ended;
        public event Action<string, bool> Say;           // text, urgent

        private readonly ConcurrentQueue<RunEvent> _queue = new ConcurrentQueue<RunEvent>();
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        private readonly TaskCompletionSource<bool> _lost = new TaskCompletionSource<bool>();
        private readonly Dictionary<string, string> _passwords = new Dictionary<string, string>();
        private readonly List<RunIssue> _notes = new List<RunIssue>();      // problems that belong to the run, not to a person
        private readonly bool _passwordFile;
        private readonly string _account;                // who is signed in
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly List<string> _notFound;         // addresses from the technician's list that nobody has
        private RunResult _early;                       // the engine's result, even if saving the history fails afterwards
        private string _toSay = "";
        private TimeSpan _lastSaid, _lastNews;
        private string _saidCopy;                       // the last thing said about a copy, without the time
        private string _waiting;                        // the engine waits for the connection
        private bool _hinted;
        private readonly bool _access;                  // a person signed in, so they gave themselves access to the OneDrives
        private bool _told;                             // the technician knows that unfinished copies are kept
        private RunPerson _finishing;                   // "Check the copy and finish" is on its way for this one

        private RunSession()
        {
            AppState app = AppState.Current;
            Stage = Phase.Running;
            Client = app.ActiveClient == null ? "" : app.ActiveClient.Name;
            _passwordFile = app.Draft.Options.SavePasswordFile;
            _notFound = app.Draft.NotFound.ToList();
            _account = app.Tenant == null ? null : app.Tenant.Account;
            _access = app.ActiveClient == null || app.ActiveClient.AuthMode != "certificate";
            List<int> actions = ActionCatalog.OrderFor(app.Draft.Actions);
            int late = actions.IndexOf(Copies.Step);
            People = app.Draft.Users.Select(u => new RunPerson
            {
                UserId = u.Id, RawUpn = u.Upn ?? "", Upn = ReviewText.Breakable(u.Upn), Name = ReviewText.Name(u), Initials = u.Initials,
                Steps = actions.Select((a, n) => new RunItem { ActionId = a, Title = ActionCatalog.Get(a).Title, Late = late >= 0 && n >= late }).ToList(),
                Plan = actions.Contains(Copies.Step) && app.Draft.Copies.ContainsKey(u.Id) ? app.Draft.Copies[u.Id] : null
            }).ToList();
            foreach (RunPerson p in People.Where(p => p.Finishing)) p.Copy = p.Plan.Earlier;
            Total = People.Count * actions.Count;
            if (People.Count > 0) People[0].IsExpanded = true;
            Issues = new List<RunIssue>();
            Blocks = new List<CopyBlock>();
            Commands = new CommandLog();
            app.PropertyChanged += App_PropertyChanged;
            app.Draft.PropertyChanged += Draft_PropertyChanged;
            _timer.Tick += delegate { Pump(); };
        }

        /// This run only checks and finishes copies that earlier runs started.
        public bool Finishing { get { return People.Count > 0 && People.All(p => p.Finishing); } }
        public string Who { get { return People.Count == 1 ? People[0].Name : ReviewText.People(People.Count); } }
        public List<RunPerson> WithPassword { get { return People.Where(p => p.HasPassword).ToList(); } }
        public List<RunPerson> Uncopied { get { return People.Where(p => p.HasPassword && !p.IsCopied && !p.InFile).ToList(); } }

        public void Stop()
        {
            if (Stage != Phase.Running || Stopping) return;
            Stopping = true;
            try { AppState.Current.Engine.Cancel(); }
            catch (Exception ex) { Stopping = false; AppState.Current.Toast(ToastKind.Error, "Couldn't ask the run to stop: " + ex.Message); }
            Raise(Updated);
            if (Stopping) Speak("Stopping after the current step.", true);
        }

        /// Stops waiting for Microsoft, for all copies of the run. The other steps go on.
        public void FinishLater()
        {
            if (Stage != Phase.Running || Later || Stopping) return;
            Later = true;
            try { AppState.Current.Engine.FinishLater(); }
            catch (Exception ex) { Later = false; AppState.Current.Toast(ToastKind.Error, "Couldn't tell the run to finish later: " + ex.Message); }
            Raise(Updated);
        }

        // ---------------------------------------------------------------- running

        private async void Run()
        {
            _clock.Start();
            _timer.Start();
            Exception error = null;
            RunResult result = null;
            try
            {
                Task<RunResult> run = AppState.Current.RunDraftAsync(delegate(RunEvent e) { if (e != null) _queue.Enqueue(e); });
                await Task.WhenAny(run, _lost.Task);
                if (!run.IsCompleted) { Task seen = run.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); error = new EngineException("ENGINE_LOST", "The connection to Microsoft 365 closed."); }
                else result = await run;
            }
            catch (Exception ex) { error = ex; }

            Drain();
            _timer.Stop();
            _clock.Stop();
            if (result == null) result = _early;
            if (result != null) Finish(result, error);
            else Fail(error ?? new EngineException("NO_RESULT", "The run ended without a result."));
            Copying = null;
            Commands.IsOpen = false;
            Commands.Room = CommandLog.Height;
            foreach (RunPerson p in People) { p.Refresh(true); p.IsExpanded = People.Count == 1; }
            Raise(Ended);
            Speak(Headline + ". " + SubLine + (Todo == null ? "" : " " + Todo), true);
        }

        private void App_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "Connection" || AppState.Current.IsConnected || Stage != Phase.Running) return;
            // The run normally fails by itself when the engine goes away. This is only for the case where nothing answers any more.
            DispatcherTimer wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            wait.Tick += delegate { wait.Stop(); _lost.TrySetResult(true); };
            wait.Start();
        }

        private void Draft_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            OffboardDraft d = AppState.Current.Draft;
            if (e.PropertyName == "Result" && d.Result != null && Stage == Phase.Running)
            {
                _early = d.Result;
                foreach (UserResult u in d.Result.Users ?? new List<UserResult>()) if (u != null && u.NewPassword != null) _passwords[Key(u.UserId, u.Upn)] = u.NewPassword;
            }
            if (Stage != Phase.Running && d.Users.Count == 0) Forget();        // the draft was reset
        }

        private void Forget()
        {
            TellAboutCopies();
            AppState.Current.PropertyChanged -= App_PropertyChanged;
            AppState.Current.Draft.PropertyChanged -= Draft_PropertyChanged;
            foreach (RunPerson p in People) { p.IsShown = false; p.Password = null; }
            _passwords.Clear();
            Commands.Clear();
            if (Current == this) Current = null;
        }

        private static string Key(string id, string upn) { return string.IsNullOrEmpty(id) ? (upn ?? "").ToLowerInvariant() : id; }
        private RunPerson Find(string id, string upn)
        {
            return (string.IsNullOrEmpty(id) ? null : People.FirstOrDefault(p => p.UserId == id)) ?? People.FirstOrDefault(p => string.Equals(p.RawUpn, upn, StringComparison.OrdinalIgnoreCase));
        }

        private void Pump()
        {
            Drain();
            FindCopying();
            Raise(Updated);
            string hint = Hint;
            if (hint != null && !_hinted) Speak(hint, true);
            _hinted = hint != null;
            if (Copying != null && _toSay == "") SayCopy();
            else if (Elapsed - _lastSaid > TimeSpan.FromSeconds(30) && _toSay == "" && NowItem != null) _toSay = "Step " + Math.Min(Total, Finished + 1) + " of " + Total + ". " + NowPerson.Name + ", " + NowItem.Title + ".";
            if (_toSay != "" && Elapsed - _lastSaid > TimeSpan.FromSeconds(6)) Speak(_toSay, false);
        }

        /// The copy the engine is looking at. While it does something else, for example the licenses of somebody whose copy is complete, the last one stays.
        private void FindCopying()
        {
            List<RunPerson> going = People.Where(p => p.IsCopying).ToList();
            Copying = going.Contains(NowPerson) ? NowPerson : going.Contains(Copying) ? Copying : going.FirstOrDefault();
            OtherCopies = Math.Max(0, going.Count - 1);
        }

        /// News of the copy twice a minute at most, and without news every five minutes that it is still going on.
        private void SayCopy()
        {
            string now = Copying.CopyDone + " of " + Copying.CopyTotal + " " + Copying.Name;
            if (Elapsed - _lastSaid < (now == _saidCopy ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30))) return;
            _saidCopy = now;
            _toSay = "OneDrive of " + Copying.Name + ": " + RunWords.Progress(Copying.CopyDone, Copying.CopyTotal, Elapsed - Copying.CopyFrom.Value, Copying.Finishing) + ".";
        }

        private void Drain()
        {
            HashSet<RunPerson> changed = new HashSet<RunPerson>();
            bool commands = false;
            RunEvent e;
            while (_queue.TryDequeue(out e))
            {
                _lastNews = Elapsed;
                if (e.Kind == "wait") { _waiting = e.Message; continue; }
                if (e.Kind == "command") { if (!string.IsNullOrWhiteSpace(e.Message)) { Commands.Add(DateTime.Now, e.Message, e.Answer); commands = true; } continue; }
                RunPerson p = Find(e.UserId, e.Upn), before = NowPerson;
                if (e.Kind == "userStart" && p != null)
                {
                    p.Started = true;
                    MoveTo(p);
                    Activity = null;
                }
                else if (e.Kind == "action" && p != null)
                {
                    RunItem item = p.Steps.FirstOrDefault(i => i.ActionId == e.ActionId);
                    if (item == null) continue;
                    if (Stopping && e.State == "skipped" && !item.Tried) continue;         // what it no longer gets to; the result sorts that out
                    if (e.State == "running") item.Tried = true;
                    p.Started = true;
                    if (NowPerson != p) MoveTo(p);
                    if (e.State != "running" || item.State != "running" || !string.IsNullOrEmpty(e.Message)) item.Message = e.Message;       // a copy starts twice: first to ask, then to wait
                    item.State = e.State == "running" || RunStates.IsFinal(e.State) ? e.State : "unknown";
                    if (item.State == "running" || (NowItem == null && item.Late)) { NowItem = item; Activity = null; }       // back for the last steps, there is no snapshot now
                    if (item.State == "failed") Queue(p.Name + ": " + item.Title + " failed.");
                }
                else if (e.Kind == "copy" && p != null)
                {
                    if (e.Copy != null) { p.Copy = e.Copy; p.CopyLooked = true; continue; }                     // data for the results and History, not a text
                    RunItem item = p.Steps.FirstOrDefault(i => i.ActionId == Copies.Step);
                    if (item == null || RunStates.IsFinal(item.State)) continue;
                    // Before the request there are texts without a number. After it, no number means that the OneDrive was emptied. A copy to finish was asked for long ago.
                    if (p.CopyFrom == null && (e.Total > 0 || (p.Finishing && p.CopyLooked && p.Copy.State == CopyRecord.Started))) p.CopyFrom = Elapsed;
                    if (p.CopyFrom != null) { p.CopyTotal = Math.Max(0, e.Total); p.CopyDone = Math.Max(0, Math.Min(p.CopyTotal, e.Done)); }
                    if (string.IsNullOrEmpty(e.Message)) continue;
                    p.Started = item.Tried = true;
                    if (NowPerson != p) MoveTo(p);
                    item.Message = e.Message;
                    item.State = "running";
                    NowItem = item;
                    Activity = null;
                }
                else if (e.Kind == "userDone" && p != null)
                {
                    p.Done = true;
                    if (!p.Touched && People.Count > 1) p.IsExpanded = false;
                    if (People.Count > 1) Queue(p.Name + " finished, " + People.Count(x => x.Done) + " of " + People.Count + ".");
                }
                else if (e.Kind == "upload" && e.State == "running") Activity = e.Message;
                else if (e.Kind == "log" && !string.IsNullOrEmpty(e.Message) && (e.State == "warning" || e.State == "failed"))
                {
                    if (p != null) p.Notes.Add(e.Message);
                    else _notes.Add(new RunIssue { State = "warning", Word = e.State == "failed" ? "Not saved" : "Note", Title = About(e.Message), Message = Sentence(e.Message) });
                }
                if (p != null) changed.Add(p);
                if (before != null && before != NowPerson) changed.Add(before);
            }
            if (commands) Commands.Tell();
            if (changed.Count == 0) return;
            foreach (RunPerson p in changed) p.Refresh(false);
            Finished = People.Sum(p => p.Steps.Count(i => RunStates.IsFinal(i.State)));
        }

        private void MoveTo(RunPerson p)
        {
            if (NowPerson != null && NowPerson != p && !NowPerson.Touched) NowPerson.IsExpanded = false;
            foreach (RunPerson other in People) if (other != p && !other.Started && !other.Touched) other.IsExpanded = false;
            if (NowPerson != null) NowPerson.Now = false;
            NowPerson = p;
            p.Now = true;
            NowItem = null;
            if (!p.Touched) p.IsExpanded = true;
        }

        private void Queue(string text) { _toSay = _toSay.Length > 160 ? Finished + " of " + Total + " steps finished, " + People.Sum(p => p.Steps.Count(i => i.State == "failed")) + " failed so far." : (_toSay + " " + text).Trim(); }
        private void Speak(string text, bool urgent) { _toSay = ""; _lastSaid = Elapsed; Action<string, bool> h = Say; if (h != null) h(text, urgent); }
        private static void Raise(Action a) { if (a != null) a(); }

        // ---------------------------------------------------------------- the truth afterwards

        private void Finish(RunResult result, Exception afterwards)
        {
            Stage = Phase.Finished;
            Result = result;
            Folder = FolderOf(result.StatusCsv) ?? FolderOf(result.ErrorLog) ?? GuessFolder();
            List<UserResult> users = (result.Users ?? new List<UserResult>()).Where(u => u != null).ToList();

            // After a stop the engine reports everything it did not get to as skipped, all with one text; the very last step of the run is always one of them.
            string stopText = null;
            if (result.Cancelled && users.Count > 0 && users[users.Count - 1].Actions != null)
            {
                ActionResult last = users[users.Count - 1].Actions.LastOrDefault();
                if (last != null && last.State == "skipped") stopText = last.Message ?? "";
            }
            foreach (RunPerson p in People)
            {
                UserResult u = users.FirstOrDefault(x => x.UserId == p.UserId) ?? users.FirstOrDefault(x => string.Equals(x.Upn, p.RawUpn, StringComparison.OrdinalIgnoreCase));
                foreach (RunItem i in p.Steps)
                {
                    ActionResult a = u == null || u.Actions == null ? null : u.Actions.FirstOrDefault(x => x != null && x.ActionId == i.ActionId);
                    if (a != null && stopText != null && !i.Tried && a.State == "skipped" && (a.Message ?? "") == stopText) { i.Message = ""; i.State = "notrun"; }
                    // Stop came while the OneDrive was still being read: nothing was created, so a new run has to do this step too
                    else if (a != null && result.Cancelled && i.Tried && i.ActionId == Copies.Step && a.State == "skipped" && !p.LeftOut && u.Copy == null) { i.Message = a.Message; i.State = "notrun"; }
                    else if (a != null) { i.Message = a.Message; i.State = RunStates.IsFinal(a.State) ? a.State : "unknown"; }
                    else if (i.State == "running" || (i.State == "waiting" && !result.Cancelled)) { i.Message = "The app got no result for this step."; i.State = "unknown"; }
                    else if (i.State == "waiting") i.State = "notrun";
                }
                string kept;
                p.Password = u != null && !string.IsNullOrEmpty(u.NewPassword) ? u.NewPassword : _passwords.TryGetValue(Key(p.UserId, p.RawUpn), out kept) ? kept : null;
                p.InFile = !string.IsNullOrEmpty(result.PasswordFile) && p.Steps.Any(i => i.ActionId == 2 && i.State == "success");      // "warning" = the file could not be written for this person
                p.Link = u == null ? null : WebLink(u.SharePointUrl);
                p.UploadError = u == null ? null : u.SharePointError;
                if (u != null && u.Copy != null) p.Copy = u.Copy;
            }
            _passwords.Clear();
            Finished = People.Sum(p => p.Steps.Count(i => RunStates.IsFinal(i.State)));

            // The engine tries again when the status file is locked. By now that has worked, or a second message says that it has not.
            _notes.RemoveAll(n => n.Message.Contains("trying again later"));
            if (string.IsNullOrEmpty(result.StatusCsv) && !_notes.Any(n => n.Title == "Status file"))
                _notes.Add(new RunIssue { State = "warning", Word = "Not saved", Title = "Status file", Message = "The engine didn't write a status file for this run." });
            foreach (RunIssue n in _notes.Where(x => x.Title == "Status file")) n.Message += " What was done is listed below.";
            LookAtCopies();
            Collect(false);
            if (afterwards != null) Issues.Add(new RunIssue { State = "warning", Word = "Not saved", Title = "History", Message = "The run finished, but it couldn't be added to the history: " + afterwards.Message, ShowPerson = false });
            Number();
            Summarize();
        }

        /// The first lines of the results.
        private void Summarize()
        {
            LeftToDo();
            if (Stage != Phase.Finished) return;
            int failed = Count("failed"), unknown = Count("unknown"), partly = Count("warning"), left = Count("notrun");
            int skipped = People.Sum(p => p.Steps.Count(i => i.State == "skipped" && !p.AsChosen(i)));
            int whole = People.Count(p => p.Steps.All(i => RunStates.IsFinal(i.State)));
            List<RunPerson> refused = People.Where(p => p.Untouched).ToList();
            List<string> open = Named(b => b.IsOpen), notCopied = Named(b => b.Kind == CopyBlock.Kinds.NotCopied && b.State == "failed");
            bool losesAccess = People.Any(p => p.Steps.Any(i => i.ActionId == 1));
            bool gaps = _notes.Count > 0 || People.Any(p => p.Notes.Count > 0 || !string.IsNullOrEmpty(p.UploadError));
            string took = " Took " + Duration(Elapsed) + ".";
            if (left > 0) { Headline = "Stopped early"; HeadState = failed + unknown > 0 ? "failed" : "warning"; }
            else if (refused.Count > 0 && refused.All(p => p.Finishing) && open.Count > 0) { Headline = RunWords.CopyOpen(open); HeadState = "failed"; }
            else if (refused.Count > 0)
            {
                Headline = refused.Count == People.Count ? (People.Count == 1 ? People[0].Name + " wasn't offboarded" : "Nobody was offboarded")
                    : "Finished, but " + (refused.Count == 1 ? refused[0].Name + " wasn't offboarded" : refused.Count + " people weren't offboarded");
                HeadState = "failed";
            }
            else if (failed > People.Count(p => p.Steps.Any(i => i.State == "failed" && i.ActionId == Copies.Step && InBlock(p, i)))) { Headline = "Finished with " + ReviewText.N(failed, "failed step", "failed steps"); HeadState = "failed"; }
            else if (failed > 0) { Headline = notCopied.Count > 0 ? RunWords.NotCopied(notCopied) : RunWords.CopyOpen(open); HeadState = "failed"; }
            else if (unknown > 0) { Headline = "Finished, but " + ReviewText.N(unknown, "step has", "steps have") + " no result"; HeadState = "unknown"; }
            else if (open.Count > 0) { Headline = RunWords.CopyOpen(open); HeadState = "warning"; }
            else if (partly > 0) { Headline = "Finished with " + ReviewText.N(partly, "step", "steps") + " partly done"; HeadState = "warning"; }
            else if (skipped > 0) { Headline = "Finished with " + ReviewText.N(skipped, "skipped step", "skipped steps"); HeadState = "warning"; }
            else if (Count("success") == 0) { Headline = "Nothing needed changing"; HeadState = "nothing"; }
            else { Headline = RunWords.Done(Who, losesAccess); HeadState = "success"; }
            if (gaps && (HeadState == "success" || HeadState == "nothing")) { Headline += ", but not all records were saved"; HeadState = "warning"; }
            SubLine = "At " + Client + ": " + RunStates.Counts(People.SelectMany(p => p.Steps)) + "." + (left > 0 && People.Count > 1 ? " " + whole + " of " + People.Count + " people finished." : "") + took;
        }

        private List<string> Named(Func<CopyBlock, bool> which) { return Blocks.Where(which).Select(b => b.Person).ToList(); }

        private void LeftToDo()
        {
            List<CopyBlock> waiting = Blocks.Where(b => b.IsOpen || b.Kind == CopyBlock.Kinds.NotCopied).ToList();
            Todo = RunWords.StillToDo(Named(b => b.IsOpen && !b.Over), Named(b => b.Kind == CopyBlock.Kinds.NotCopied), People.Count == 1, waiting.Any(b => LicensesLeft(b.Owner)), Named(b => b.IsOpen && b.Over));
            if (Todo != null && Issues.Count > 0) Todo += " There is more in the list below.";
        }

        private void Fail(Exception error)
        {
            Error = Sentence(error.Message);
            Folder = GuessFolder();
            AppState app = AppState.Current;
            if (app.IsRunning) Error += " Close the app and open it again before the next run.";      // nothing answered at all
            bool reported = People.Any(p => p.Started || p.Steps.Any(i => i.State != "waiting"));
            bool orderly = error is InvalidOperationException || (app.IsConnected && app.Engine != null && app.Engine.IsAlive);     // refused before starting, engine still there
            if (!reported && orderly)
            {
                Stage = Phase.NotStarted;
                Headline = "The run didn't start";
                HeadState = "failed";
                SubLine = Error + " Nothing was changed. Go back to the review to try again.";
                foreach (RunItem i in People.SelectMany(p => p.Steps)) i.State = "notrun";
                return;
            }

            Stage = Phase.Interrupted;
            foreach (RunItem i in People.SelectMany(p => p.Steps)) i.Message = i.Message.Replace("Copy the password from the results screen.", "").Trim();     // it never got here
            // In the order of the engine: with the OneDrive copy everybody's other steps come first.
            RunItem next = People.Where(p => !p.Done).SelectMany(p => p.Steps.Where(i => i.State == "waiting" && !i.Late)).FirstOrDefault()
                ?? People.Where(p => !p.Done).SelectMany(p => p.Steps.Where(i => i.State == "waiting")).FirstOrDefault();
            if (People.Any(p => p.Steps.Any(i => i.State == "running")) || (reported && !People.Any(p => p.Started && p.Steps.Contains(next)))) next = null;
            foreach (RunPerson p in People)
            {
                // The step in progress, or the one that was about to start, may or may not have happened.
                RunItem doubt = p.Steps.FirstOrDefault(i => i.State == "running" || i == next);
                foreach (RunItem i in p.Steps)
                {
                    if (i == doubt) { i.Message = "It was in progress when the run was cut off, so it may or may not have happened."; i.State = "unknown"; }
                    else if (i.State == "waiting") i.State = "notrun";
                }
            }
            int whole = People.Count(p => p.Steps.All(i => RunStates.IsFinal(i.State)));
            Headline = "The run was interrupted";
            HeadState = "unknown";
            SubLine = Error + " At " + Client + ": " + RunStates.Counts(People.SelectMany(p => p.Steps)) + "." + (People.Count > 1 ? " " + whole + " of " + People.Count + " people finished." : "");
            LookAtCopies();
            Collect(true);
            Number();
            Summarize();
        }

        // ---------------------------------------------------------------- OneDrive copies

        private void LookAtCopies()
        {
            foreach (RunPerson p in People) p.Block = Look(p);
            Blocks = People.Where(p => p.Block != null).Select(p => p.Block).OrderBy(b => b.Rank).ToList();
            if (Blocks.All(b => b.Repeats)) Blocks.Clear();
            for (int i = 0; i < Blocks.Count; i++) { Blocks[i].IsFirst = i == 0; Blocks[i].ShowPerson = People.Count > 1; }
        }

        /// This run was meant to remove the licenses, and didn't.
        private static bool LicensesLeft(RunPerson p) { return p.Steps.Any(i => i.ActionId == 13 && (i.State == "skipped" || i.State == "notrun")); }

        private static string Sentences(params string[] s) { return string.Join(" ", s.Where(x => !string.IsNullOrEmpty(x)).Select(Sentence)); }

        /// The record counts. The state of the step only says how this run went.
        private CopyBlock Look(RunPerson p)
        {
            RunItem step = p.Steps.FirstOrDefault(i => i.ActionId == Copies.Step);
            if (step == null) return null;
            CopyRecord c = p.Copy;
            CopyBlock b = new CopyBlock { Owner = p, Kind = CopyBlock.Kinds.Quiet, State = step.State };
            bool taken = p.Steps.Any(i => i.ActionId == 13);
            string licenses = LicensesLeft(p) || !taken ? RunWords.LicensesWait(taken) : null;
            if (c != null && c.State == CopyRecord.Done)
            {
                b.Kind = CopyBlock.Kinds.Done;
                b.State = c.Missing > 0 ? "warning" : "success";
                b.Title = RunWords.Copied(c);
                b.Text = Sentences(c.Missing > 0 ? "You chose to finish without " + (c.Missing == 1 ? "it" : "them") + ". History lists what is missing. When the OneDrive is deleted, " + (c.Missing == 1 ? "it is" : "they are") + " gone." : null,
                    c.Differs > 0 ? ReviewText.N(c.Differs, "file has", "files have") + " another size there. SharePoint changes Office files a little, so open one or two to make sure." : null);
            }
            else if (c != null)
            {
                bool? on = step.State == "warning" ? RunWords.GoesOn(step.Message) : step.State == "unknown" && !p.Finishing && c.StartedUtc != null ? true : (bool?)null;
                bool usual = step.State == "warning" && on == true;
                // A finishing run that ends in "failed" has still compared both sides when the record is newer than the one it began with
                bool compared = p.Finishing && c.Missing > 0 && c.CheckedUtc != null && (p.Plan.Earlier.CheckedUtc == null || (c.CheckedUtc.Value - p.Plan.Earlier.CheckedUtc.Value).Duration() > TimeSpan.FromSeconds(1));
                b.Kind = CopyBlock.Kinds.Open;
                b.Over = on == false || (step.State == "failed" && (compared || !p.Finishing));
                b.State = step.State == "failed" || step.State == "unknown" ? step.State : "warning";
                b.Title = usual ? "Microsoft is still copying"
                    : on == false ? "Some files are still missing in the archive"
                    : step.State == "failed" ? (compared ? "Some files are still missing in the archive" : p.Finishing ? "The copy couldn't be checked" : "The OneDrive isn't copied yet")
                    : step.State == "unknown" ? "The run was cut off during the copy"
                    : step.State == "skipped" || step.State == "notrun" ? "The copy wasn't checked" : "The copy isn't confirmed yet";
                b.Text = Sentences((usual && !Has(step.Message, "Rename that there")) || step.State == "unknown" || step.State == "skipped" ? null : step.Message, RunWords.Known(c, c.CheckedUtc == null ? null : HistoryText.When(HistoryText.Local(c.CheckedUtc.Value))));
                b.Note = Sentences(b.Over || step.State == "failed" ? null : on == true ? "You can close this app: Microsoft goes on by itself." : "You can close this app: a copy that Microsoft has started goes on by itself.", licenses, _access ? "Keep your access to this OneDrive until the copy is checked." : null);
                b.When = step.State == "failed" ? "Press the button when that is solved." : b.Over ? "Press the button to copy what is missing. If that isn't possible, the review lets you finish without it." : RunWords.CheckWhen;
            }
            else if (step.State == "warning")
            {
                // Every copy that was started has a record. Without one there was nothing in the OneDrive that can be copied, and nothing waits for it.
                b.Kind = CopyBlock.Kinds.Done;
                b.Title = "Nothing was copied";
                b.Text = Sentence(step.Message);
            }
            else if ((step.State == "failed" || step.State == "unknown") && !p.LeftOut)
            {
                b.Kind = CopyBlock.Kinds.NotCopied;
                b.Title = step.State == "failed" ? "The OneDrive wasn't copied" : "It isn't known whether the copy started";
                b.Text = step.State != "unknown" ? Sentence(step.Message)
                    : "Look in the archive" + (p.Plan == null || string.IsNullOrEmpty(p.Plan.FolderName) ? "" : " for a folder called " + p.Plan.FolderName) + ". If it is there, Microsoft may be copying into it.";
                b.Note = Sentences(licenses, step.State != "failed" ? null : "When that is solved, offboard this person again with these steps: " + string.Join(", ", Copies.FinishSteps(Known(p)).Select(id => ActionCatalog.Get(id).Title)) + ".");
            }
            else if (step.State == "success") { b.Kind = CopyBlock.Kinds.Done; b.Title = "The OneDrive was copied"; b.Text = Sentence(step.Message); }
            else if (step.State == "nothing") b.Title = "The OneDrive is empty, so nothing was copied.";
            else if (step.State == "notrun") { b.Repeats = true; b.Title = "Not copied, because the run ended before this step."; }
            else if (p.Untouched) { b.Repeats = true; b.Title = "Not copied, because nothing was done for this person."; }
            else b.Title = p.LeftOut ? "Left out, as you chose on the review. Nothing was copied." : Sentences("Not copied", step.Message);
            if (p.LeftOut && !b.Repeats) b.State = "skipped";                  // also when the step has an error, which is in the list then
            return b;
        }

        /// The block says it already, so the list below doesn't repeat it.
        private static bool InBlock(RunPerson p, RunItem i)
        {
            bool license = i.ActionId == 13, copy = i.ActionId == Copies.Step;
            if (p.Block == null || p.Untouched || (!license && !copy)) return false;
            if (i.State == "notrun") return p.Block.IsOpen;             // "Check the copy and finish" does both
            if (copy && (i.State == "failed" || i.State == "unknown") && !p.Block.IsOpen && p.Block.Kind != CopyBlock.Kinds.NotCopied) return false;        // left out or done, and an error all the same
            return copy || (i.State == "skipped" && (p.Block.IsOpen || p.Block.Kind == CopyBlock.Kinds.NotCopied)
                && Has(i.Message, "OneDrive") && !Has(i.Message, "mailbox"));          // any other reason to keep the licenses has to be read
        }

        /// This person in the shape of History, with what the page knows now.
        private static UserResult Known(RunPerson p)
        {
            return new UserResult
            {
                UserId = p.UserId, Upn = p.RawUpn, DisplayName = p.Name, Copy = p.Copy,
                Actions = p.Steps.Select(i => new ActionResult { ActionId = i.ActionId, State = i.State == "notrun" ? "skipped" : i.State == "unknown" ? "failed" : i.State, Message = i.Message }).ToList()
            };
        }

        private static OpenCopy Listed(RunPerson p)
        {
            return p.Copy == null || AppState.Current.OpenCopies == null ? null : AppState.Current.OpenCopies.FirstOrDefault(c => c.Copy.Key == p.Copy.Key);
        }

        /// What AppState needs to go on with this copy. A run that could not be saved in History is not in its list, then this makes the entry.
        public OpenCopy ForApp(RunPerson p)
        {
            OpenCopy known = Listed(p);
            if (known != null) return known;
            UserResult u = Known(p);
            AppState app = AppState.Current;
            ClientProfile client = app.ActiveClient;
            return new OpenCopy
            {
                User = u,
                Entry = new HistoryEntry
                {
                    RunId = Result == null ? null : Result.RunId, StartedUtc = _startedUtc, DurationSeconds = Elapsed.TotalSeconds, ProfileId = client == null ? null : client.Id, ClientName = Client,
                    TenantDomain = client == null ? null : client.TenantDomain, TenantId = client == null ? null : client.TenantId, Operator = _account, Demo = app.IsDemo, OutputFolder = Folder,
                    Result = new RunResult { RunId = Result == null ? null : Result.RunId, Users = new List<UserResult> { u } }
                }
            };
        }

        /// "Check the copy and finish" clears these results; the copy it is about needs no reminder.
        public void Finishes(RunPerson p) { _finishing = p; }

        /// Said once for each run, when the technician turns away from the results.
        public void TellAboutCopies()
        {
            if (_told || Stage == Phase.Running) return;
            List<RunPerson> open = Blocks.Where(b => b.IsOpen && b.Owner != _finishing).Select(b => b.Owner).ToList();
            if (open.Count == 0) return;
            _told = true;
            AppState.Current.Toast(ToastKind.Info, RunWords.Leaving(open.Select(p => p.Name).ToList(), open.All(p => Listed(p) != null), ReviewText.Join(open.Select(p => RunWords.Place(p.Copy)).ToList())));
        }

        private int Count(string state) { return People.Sum(p => p.Steps.Count(i => i.State == state)); }

        private void Collect(bool interrupted)
        {
            bool many = People.Count > 1;
            List<RunIssue> list = new List<RunIssue>(_notes);
            if (_notFound.Count > 0)
            {
                string file = Result == null || string.IsNullOrEmpty(Result.InvalidUsersFile) ? null : System.IO.Path.GetFileName(Result.InvalidUsersFile);
                list.Add(new RunIssue
                {
                    State = "warning", Word = "Not found", Title = ReviewText.N(_notFound.Count, "address", "addresses") + " from your list",
                    Message = "Nobody has " + ReviewText.Breakable(ReviewText.Some(_notFound, 8)) + ", so nothing was done for " + (_notFound.Count == 1 ? "it." : "them.") + (file == null ? "" : " The run folder has the list, in " + file + ".")
                });
            }
            foreach (RunPerson p in People)
            {
                // One cause that hit several steps (no snapshot, mailbox not readable) is one row, not sixteen.
                foreach (List<RunItem> same in p.Steps.Where(x => (x.State == "failed" || x.State == "unknown" || x.State == "warning" || x.State == "skipped") && !InBlock(p, x)).GroupBy(x => x.State + "|" + (x.Message == "" ? x.Title : x.Message)).Select(g => g.ToList()))
                {
                    bool all = same.Count > 1 && same.Count == p.Steps.Count;
                    RunIssue row = new RunIssue { Step = same.Count == 1 ? same[0].ActionId : 0, State = same[0].State, Person = p.Name, Title = same.Count == 1 ? same[0].Title : same.Count + " steps", Message = same[0].Message, ShowPerson = many };
                    if (p.Untouched) { row.State = "failed"; row.Title = p.Finishing ? "Not checked" : "Not offboarded"; row.Word = "Not started"; }
                    else if (all) row.Title = "All " + same.Count + " steps";
                    else if (same.Count > 1) row.Message = Sentence(row.Message) + " Steps: " + string.Join(", ", same.Select(i => i.Title)) + ".";
                    list.Add(row);
                }
                foreach (string note in p.Notes) list.Add(new RunIssue { State = "warning", Word = "Note", Person = p.Name, Title = "Records", Message = Sentence(note), ShowPerson = many });
                RunItem reset = p.Steps.FirstOrDefault(i => i.ActionId == 2);
                if (interrupted && reset != null && (reset.State == "success" || reset.State == "warning"))
                {
                    // The same words as in History (AppState.InterruptedRun). The engine writes the password file before it reports the step.
                    bool kept = _passwordFile && reset.Message.IndexOf("password file could not be written", StringComparison.OrdinalIgnoreCase) < 0;
                    list.Add(new RunIssue
                    {
                        State = "warning", Word = kept ? "Not shown here" : "Lost", Person = p.Name, Title = "New password", ShowPerson = many,
                        Message = kept ? "The password was changed. The new one is only in the password file in the output folder."
                                       : "The password was changed, but the new one was lost when the run was interrupted. Reset it again if you need it."
                    });
                }
                if (!string.IsNullOrEmpty(p.UploadError))
                    list.Add(new RunIssue { State = "warning", Word = "Not uploaded", Person = p.Name, Title = "SharePoint upload", ShowPerson = many,
                        Message = Sentence(p.UploadError) + (Result == null || string.IsNullOrEmpty(Result.StatusCsv) ? "" : " The status file is still saved on this computer.") });
            }
            List<RunIssue> sorted = list.OrderBy(x => RunStates.Rank(x.State)).ToList();
            foreach (RunPerson p in People)
            {
                List<RunItem> left = LeftUndone(p);
                if (left.Count == 0) continue;
                sorted.Add(new RunIssue
                {
                    State = "notrun", Person = p.Name, ShowPerson = many, Title = left.Count == p.Steps.Count ? "Not started" : ReviewText.N(left.Count, "step", "steps") + " not run",
                    Message = left.Count == p.Steps.Count ? (interrupted ? "Nothing was changed, as far as the app knows." : "Nothing was changed.") : string.Join(", ", left.Select(i => i.Title)) + "."
                });
            }
            Issues = RunIssue.Together(sorted);
        }

        /// Steps that a new run has to do. What "Check the copy and finish" does is not among them.
        private static List<RunItem> LeftUndone(RunPerson p) { return p.Steps.Where(i => i.State == "notrun" && !InBlock(p, i)).ToList(); }
        public List<string> StoppedBefore { get { return People.Where(p => LeftUndone(p).Count > 0).Select(p => p.Name).ToList(); } }

        private void Number() { for (int i = 0; i < Issues.Count; i++) Issues[i].IsFirst = i == 0; }

        // ---------------------------------------------------------------- small things

        private static string Sentence(string s) { s = (s ?? "").Trim(); return s.Length == 0 || ".!?".IndexOf(s[s.Length - 1]) >= 0 ? s : s + "."; }
        private static bool Has(string text, string part) { return text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }
        private static string About(string message) { return Has(message, "status file") ? "Status file" : Has(message, "error log") ? "Error log" : "Records"; }
        public static string Duration(TimeSpan t) { return t.TotalMinutes < 1 ? Math.Max(1, (int)t.TotalSeconds) + " s" : (int)t.TotalMinutes + " min " + t.Seconds + " s"; }

        public static string WebLink(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.AbsoluteUri : null;
        }

        private static string FolderOf(string file)
        {
            try { return string.IsNullOrEmpty(file) ? null : System.IO.Path.GetDirectoryName(file); } catch (Exception) { return null; }
        }

        /// Same folder as AppState.RunDraftAsync uses; only needed when there is no result to read it from.
        private string GuessFolder()
        {
            try
            {
                AppState app = AppState.Current;
                string dir = RunWords.Folder(app.Settings.OutputRoot, app.IsDemo, Client, DateTime.Now - Elapsed);
                return Directory.Exists(dir) ? dir : null;
            }
            catch (Exception) { return null; }
        }
    }

    /// Puts a password on the clipboard, asks Windows not to keep it in clipboard history, and takes it off again after a minute.
    internal static class SecretClipboard
    {
        internal static TimeSpan Keep = TimeSpan.FromSeconds(60);
        internal static Action<string> Write = WriteReal;                                       // replaced in tests: never touch the user's clipboard there
        internal static Func<string> Read = delegate { return Clipboard.ContainsText() ? Clipboard.GetText() : null; };
        internal static Action Clear = delegate { Clipboard.Clear(); };
        public static event Action Expired;

        /// True while a password this app copied may still be on the clipboard. Closing the app takes it off at once.
        public static bool Holds { get { return _held != null; } }

        private static string _held;
        private static int _tries;
        private static DispatcherTimer _timer;

        /// Throws if another program is blocking the clipboard.
        public static void Copy(string secret)
        {
            Write(secret);
            _held = secret;
            _tries = 0;
            if (_timer == null)
            {
                _timer = new DispatcherTimer();
                _timer.Tick += delegate { Expire(); };
                if (Application.Current != null) Application.Current.Exit += delegate { Expire(); };
            }
            _timer.Stop();
            _timer.Interval = Keep;
            _timer.Start();
        }

        private static void Expire()
        {
            _timer.Stop();
            if (_held == null) return;
            try { if (Read() == _held) Clear(); }
            catch (Exception) { if (++_tries < 10) { _timer.Interval = TimeSpan.FromSeconds(1); _timer.Start(); return; } }
            _held = null;
            Action h = Expired; if (h != null) h();
        }

        private static void WriteReal(string text)
        {
            DataObject d = new DataObject();
            d.SetData(DataFormats.UnicodeText, text);
            foreach (string f in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }) d.SetData(f, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(d, true);
        }
    }

    public partial class RunStep : UserControl, IStep, IFooterNote
    {
        private RunSession _session;
        private bool _wired;
        private RunItem _followed;
        private RunPerson _followedPerson;
        private DateTime _userMoved = DateTime.MinValue;
        private RunPerson _copying;              // whose copy the panel shows

        // Replaced in tests: nothing may open on the user's desktop there
        internal static Action<string> Launch = delegate(string target) { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); };
        internal static Action<string> CopyText = delegate(string text) { Clipboard.SetDataObject(text, true); };
        internal static Func<OpenCopy, Task<bool>> FinishCopy = delegate(OpenCopy c) { return AppState.Current.FinishCopyAsync(c); };

        public event Action StateChanged;

        public RunStep()
        {
            InitializeComponent();
            SizeChanged += delegate { Fit(); Refollow(); };
            LiveView.SizeChanged += delegate { Fit(); };
            CopyStack.SizeChanged += delegate { Fit(); };
            Loaded += delegate
            {
                if (_session != null && _session != RunSession.Current) _session = null;       // it was reset while this page was away
                Wire(true);
                if (_session == null) return;
                Render(false);
            };
            Unloaded += delegate
            {
                Wire(false);
                if (_session == null) return;
                foreach (RunPerson p in _session.People) p.IsShown = false;
                _session.TellAboutCopies();
            };
        }

        /// People whose new password would be lost by closing the app or switching client now. The shell can ask before it does either.
        public static int UncopiedPasswords { get { return RunSession.Current == null ? 0 : RunSession.Current.Uncopied.Count; } }

        // ---------------------------------------------------------------- IStep

        private bool Over { get { return _session != null && _session == RunSession.Current && _session.Stage != RunSession.Phase.Running; } }
        public string PrimaryText { get { return Over && _session.Stage != RunSession.Phase.NotStarted ? "Start another offboarding" : null; } }
        public bool PrimaryIsDanger { get { return false; } }
        public bool CanContinue { get { return Over; } }
        public bool CanGoBack { get { return !RunSession.Pending && (_session == null || _session.Stage == RunSession.Phase.NotStarted); } }
        public string FooterNote
        {
            get
            {
                if (_session != null && !Over && _session == RunSession.Current) return "Keep the app open until this finishes.";
                int left = Over ? _session.Uncopied.Count : 0, open = Over ? _session.Blocks.Count(b => b.IsOpen) : 0;
                string note = (left == 0 ? "" : left == 1 ? "1 new password isn't copied yet. " : left + " new passwords aren't copied yet. ")
                    + (open == 0 ? "" : open == 1 ? "1 OneDrive copy isn't finished." : open + " OneDrive copies aren't finished.");
                return note == "" ? null : note.Trim();
            }
        }

        public void OnEnter()
        {
            Wire(false);
            _session = RunSession.Enter();
            _followed = null;
            ClipboardRow.Visibility = Visibility.Collapsed;
            Wire(true);
            Render(true);
            if (_session != null && !Over) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { ReviewText.Announce(Announcer, LiveTitle.Text); }));     // once the page is there: nobody hears it before
        }

        public async Task<bool> OnPrimaryAsync()
        {
            if (!Over) return false;
            List<RunPerson> lost = _session.Uncopied;
            IDialogs dialogs = AppState.Current.Dialogs;
            if (lost.Count > 0 && dialogs != null)
            {
                string who = lost.Count == 1 ? "the new password for " + lost[0].Name : "the new passwords for " + ReviewText.People(lost.Count);
                bool leave = await dialogs.ConfirmAsync(lost.Count == 1 ? "Leave without the new password?" : "Leave without the new passwords?",
                    "You haven't copied " + who + ". " + (lost.Count == 1 ? "It isn't" : "They aren't") + " stored anywhere, so you would have to reset " + (lost.Count == 1 ? "it" : "them") + " again.", "Leave without " + (lost.Count == 1 ? "it" : "them"), true);
                if (!leave) return false;
            }
            Wire(false);
            _session = null;
            AppState.Current.Draft.Reset(AppState.Current.ActiveClient);        // step 0; the session forgets its passwords
            Notify();                            // the old results stay on screen while the page slides away
            return false;
        }

        private void Notify() { Action h = StateChanged; if (h != null) h(); }

        // ---------------------------------------------------------------- session <-> screen

        private void Wire(bool on)
        {
            if (_session == null || on == _wired) return;
            _wired = on;
            if (on) { _session.Updated += Tick; _session.Ended += OnEnded; _session.Say += OnSay; SecretClipboard.Expired += OnExpired; }
            else { _session.Updated -= Tick; _session.Ended -= OnEnded; _session.Say -= OnSay; SecretClipboard.Expired -= OnExpired; }
        }

        private void OnSay(string text, bool urgent) { ReviewText.Announce(Announcer, text); }
        private void OnEnded() { bool hadFocus = LiveView.IsKeyboardFocusWithin; Render(true); if (hadFocus) Headline.Focus(); }

        private void Render(bool animate)
        {
            People.ItemsSource = _session == null ? null : _session.People;
            CopyNow.DataContext = ResultCommands.DataContext = _session == null ? null : _session.Commands;
            LiveView.Visibility = _session != null && !Over ? Visibility.Visible : Visibility.Collapsed;
            ResultView.Visibility = _session == null || Over ? Visibility.Visible : Visibility.Collapsed;
            if (_session == null) ShowNothing();
            else if (Over) ShowResult(animate);
            else
            {
                LiveTitle.Text = (_session.Finishing ? "Finishing the OneDrive copy for " : "Offboarding ") + _session.Who + " at " + _session.Client;
                Bar.BeginAnimation(RangeBase.ValueProperty, null);
                Tick();
            }
            Notify();
        }

        private void Tick()
        {
            RunSession s = _session;
            if (s == null || Over) return;
            string now;
            if (s.NowPerson == null) now = "Starting";
            else if (s.Finished >= s.Total || (s.Activity != null && (s.NowItem == null || s.NowItem.State != "running"))) now = s.Activity ?? "Saving the records";
            else
            {
                now = s.NowItem == null ? "Saving a snapshot first" : s.NowItem.Title;
                if (s.People.Count > 1) now = s.NowPerson.Name + " (" + (s.People.IndexOf(s.NowPerson) + 1) + " of " + s.People.Count + "): " + now;
            }
            Set(LiveNow, s.Stopping ? "Stopping when this finishes. " + now : now);
            string hint = s.Hint;
            Set(LiveHint, hint ?? "");
            LiveHint.Visibility = When(hint != null);
            ShowCopy(s);
            Set(LiveCount, (s.Copying == null ? "" : "Whole run: ") + s.Finished + " of " + ReviewText.N(s.Total, "step", "steps"));
            Set(LiveClock, ((int)s.Elapsed.TotalMinutes) + ":" + s.Elapsed.Seconds.ToString("00") + " elapsed");
            double to = s.Total == 0 ? 0 : (double)s.Finished / s.Total;
            if (Bar.Tag == null || (double)Bar.Tag != to) { Bar.Tag = to; Motion.To(Bar, RangeBase.ValueProperty, to, 240); }
            if (StopButton.IsEnabled == s.Stopping) { StopButton.IsEnabled = !s.Stopping; StopButton.Content = s.Stopping ? "Stopping" : "Stop after this step"; }
            if (s.NowItem != null && s.NowItem != _followed) { _followed = s.NowItem; Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Follow)); }
        }

        private static void Set(TextBlock t, string text) { if (t.Text != text) t.Text = text; }

        /// The copy that Microsoft is working on, with a bar of its own.
        private void ShowCopy(RunSession s)
        {
            RunPerson p = s.Copying;
            if (p == null)
            {
                if (CopyNow.Visibility != Visibility.Visible) return;
                if (CopyNow.IsKeyboardFocusWithin) LiveTitle.Focus();         // not a button: the next key would press it
                CopyNow.Visibility = Visibility.Collapsed;
                _copying = null;
                Fit(); Refollow();
                return;
            }
            string news = RunWords.CopyNews(p.CopyDone, p.CopyTotal, s.OtherCopies, s.Later, p.Steps.First(i => i.ActionId == Copies.Step).Message);
            string count = p.CopyTotal > 0 ? RunWords.Arrived(p.CopyDone, p.CopyTotal) : "The number of files is not known";
            bool waiting = p.CopyDone == 0 && Motion.Enabled;                 // standing still it would look like a part that is done
            Set(CopyTitle, RunWords.Copying(p.Name, RunWords.Place(p.Copy ?? new CopyRecord { FolderName = p.Plan == null ? null : p.Plan.FolderName })));
            Set(CopyCount, RunWords.Progress(p.CopyDone, p.CopyTotal, s.Elapsed - p.CopyFrom.Value, p.Finishing));
            Set(CopyNews, news);
            CopyNews.Visibility = When(news != "");
            Set(LaterNote, RunWords.FinishLater(s.Later, s.Stopping));
            if (LaterButton.IsEnabled == (s.Later || s.Stopping)) LaterButton.IsEnabled = !s.Later && !s.Stopping;
            string later = s.Later ? "Finishing" : "Finish later";
            if ((string)LaterButton.Content != later) LaterButton.Content = later;

            if (CopyBar.IsIndeterminate != waiting) CopyBar.IsIndeterminate = waiting;
            int most = Math.Max(1, p.CopyTotal);                              // a bar from 0 to 0 is full
            if (_copying != p || CopyBar.Maximum != most)
            {
                _copying = p;
                CopyBar.BeginAnimation(RangeBase.ValueProperty, null);
                CopyBar.Maximum = most;
                CopyBar.Value = p.CopyDone;
                CopyBar.Tag = p.CopyDone;
                AutomationProperties.SetName(CopyBar, "OneDrive copy for " + p.Name);
            }
            else if ((int)CopyBar.Tag != p.CopyDone) { CopyBar.Tag = p.CopyDone; Motion.To(CopyBar, RangeBase.ValueProperty, p.CopyDone, 240); }
            if (AutomationProperties.GetHelpText(CopyBar) != count) AutomationProperties.SetHelpText(CopyBar, count);          // a bar that only moves has no value

            if (CopyNow.Visibility == Visibility.Visible) return;
            CopyNow.Visibility = Visibility.Visible;
            CopyScroller.ScrollToTop();
            Fit(); Refollow();
            Motion.Enter(CopyNow, 0, 8, 200);
        }

        /// The steps stay in view, however small the window is: the list of commands gets what is left, and in the end the copy scrolls in itself.
        private void Fit()
        {
            bool on = CopyNow.Visibility == Visibility.Visible, tight = on && ActualHeight < 420;
            LiveView.Padding = tight ? new Thickness(24, 10, 24, 4) : new Thickness(24, 20, 24, 16);
            Bar.Margin = tight ? new Thickness(0, 8, 0, 4) : new Thickness(0, 16, 0, 8);
            CopyNow.Margin = new Thickness(0, tight ? 8 : 14, 0, 0);
            if (!on || _session == null || LiveView.ActualHeight == 0) return;
            const double steps = 60, stepsWithCommands = 88;
            double left = ActualHeight - (LiveView.ActualHeight - CopyScroller.ActualHeight);        // for the copy and the steps
            CopyScroller.MaxHeight = Settled(CopyScroller.MaxHeight, Math.Max(92, left - steps));
            CommandLog log = _session.Commands;
            if (!log.IsOpen || LiveCommands.ActualHeight == 0) return;
            double rest = CopyStack.ActualHeight + CopyStack.Margin.Top + CopyStack.Margin.Bottom - log.Room;
            log.Room = Settled(log.Room, Math.Max(72, Math.Min(CommandLog.Height, left - stepsWithCommands - rest)));
        }

        /// Heights that are measured from each other never come to rest when each round moves them by a part of a pixel. So: whole pixels at every scaling
        /// (multiples of 4), and no change for less than that.
        private static double Settled(double now, double want) { return want >= now - 1 && want < now + 6 ? now : Math.Floor(want / 4) * 4; }

        /// The list of steps has another height now. While the bar moves the layout can be later than this, so it is asked for.
        private void Refollow() { if (_session != null && !Over) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { UpdateLayout(); Follow(); })); }

        /// Keeps the current step in view, unless the technician scrolled in the last few seconds.
        private void Follow()
        {
            if (_session == null || Over || _session.NowItem == null || DateTime.UtcNow - _userMoved < TimeSpan.FromSeconds(10)) return;
            DependencyObject card = People.ItemContainerGenerator.ContainerFromItem(_session.NowPerson);
            if (card is FrameworkElement && _session.NowPerson != _followedPerson)      // a new person starts at the top
            {
                _followedPerson = _session.NowPerson;
                ((FrameworkElement)card).BringIntoView(new Rect(0, -4, 1, Math.Max(1, Scroller.ViewportHeight - 1)));
                if (_session.NowItem == _session.NowPerson.Steps[0]) return;
                Scroller.UpdateLayout();                        // back for the last steps: they can be further down than the window shows
            }
            ItemsControl steps = card == null ? null : FindSteps(card);
            FrameworkElement row = steps == null ? null : steps.ItemContainerGenerator.ContainerFromItem(_session.NowItem) as FrameworkElement;
            if (row != null) row.BringIntoView(new Rect(0, -20, 1, row.ActualHeight + 80));
        }

        private static ItemsControl FindSteps(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                ItemsControl list = child as ItemsControl;
                if (list != null && list.Name == "StepList") return list;
                ItemsControl found = FindSteps(child);
                if (found != null) return found;
            }
            return null;
        }

        private void Scroller_UserMoved(object sender, RoutedEventArgs e) { _userMoved = DateTime.UtcNow; }

        // ---------------------------------------------------------------- results

        private void ShowNothing()
        {
            HeadMark.State = "nothing";
            Headline.Text = "Nothing is running";
            SubLine.Text = "Go back to the review and confirm the run there. Nothing has been changed.";
            TodoLine.Visibility = CopiesCard.Visibility = ShowIssues.Visibility = IssuesCard.Visibility = PasswordsCard.Visibility = FilesCard.Visibility = DetailsTitle.Visibility = Visibility.Collapsed;
        }

        private static Visibility When(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }

        private void ShowResult(bool animate)
        {
            RunSession s = _session;
            bool cut = s.Stage == RunSession.Phase.Interrupted, stopped = s.Result != null && s.StoppedBefore.Count > 0;
            ShowHead();

            bool doubt = s.Issues.Any(i => i.State == "unknown");
            IssuesCard.Visibility = When(s.Issues.Count > 0);
            IssuesTitle.Text = cut || doubt ? "Check these in the Microsoft 365 admin center" : stopped ? "What was left undone" : "Needs your attention";
            IssuesNote.Text = cut ? "Steps marked Done below did finish. The app can't tell about the unknown ones, so look them up at " + s.Client + " before you run anything again."
                : !stopped ? "" : s.Blocks.Any(b => b.IsOpen) ? "You stopped the run. Offboard " + ReviewText.Some(s.StoppedBefore, 5) + " again to do the rest. For the copies that have started, use \"Check the copy and finish\" instead."
                : "You stopped the run. Offboard the same people again to do the rest.";
            IssuesNote.Visibility = When(IssuesNote.Text != "");
            Issues.ItemsSource = s.Issues;

            CopiesCard.Visibility = When(s.Blocks.Count > 0 || s.Commands.HasAny);
            CopiesTitle.Text = s.People.Count == 1 ? "OneDrive copy" : "OneDrive copies";
            if (CopyBlocks.ItemsSource != s.Blocks) CopyBlocks.ItemsSource = s.Blocks;

            List<RunPerson> secrets = s.WithPassword;
            string file = s.Result == null ? null : s.Result.PasswordFile;
            PasswordsCard.Visibility = When(secrets.Count > 0);
            PasswordsTitle.Text = secrets.Count == 1 ? "New password" : "New passwords";
            List<RunPerson> notInFile = secrets.Where(p => !p.InFile).ToList();
            PasswordsNote.Text = !string.IsNullOrEmpty(file) && notInFile.Count > 0 ? "Saved in plain text to " + SafeName(file) + " in the run folder, but not for " + ReviewText.Join(notInFile.Select(p => p.Name).ToList()) + ". Copy that before you leave this screen."
                : !string.IsNullOrEmpty(file) ? "Also saved in plain text to " + SafeName(file) + " in the run folder. Delete that file once you've passed " + (secrets.Count == 1 ? "it" : "them") + " on."
                : secrets.Count == 1 ? "This is the only place it's shown. It isn't stored, so copy it before you leave this screen." : "This is the only place they're shown. They aren't stored, so copy them before you leave this screen.";
            CopyAll.Visibility = When(secrets.Count > 1);
            Passwords.ItemsSource = secrets;
            ShowIssues.Visibility = When(s.Issues.Count > 0 && secrets.Count + 2 * s.Blocks.Count(b => !b.IsQuiet) > 3);       // a longer list of passwords or copies pushes the warnings out of view

            List<string> links = s.People.Where(p => p.HasLink).Select(p => p.Link).Distinct().ToList();
            OpenStatus.Visibility = When(s.Result != null && !string.IsNullOrEmpty(s.Result.StatusCsv));
            OpenErrors.Visibility = When(s.Result != null && !string.IsNullOrEmpty(s.Result.ErrorLog));
            OpenFolder.Visibility = When(s.Folder != null);
            OpenLink.Visibility = When(links.Count == 1);
            FilesNote.Text = (s.Folder == null ? "" : "Saved in " + s.Folder) + (links.Count > 1 ? (s.Folder == null ? "" : ". ") + "The SharePoint links are under each person below." : "");
            FilesNote.Visibility = When(FilesNote.Text != "");
            FilesCard.Visibility = When(s.Stage != RunSession.Phase.NotStarted && (s.Folder != null || links.Count > 0 || OpenStatus.Visibility == Visibility.Visible));

            DetailsTitle.Visibility = People.Visibility = When(s.Stage != RunSession.Phase.NotStarted);
            if (!animate) return;
            Scroller.ScrollToTop();
            int delay = 0;
            foreach (FrameworkElement e in new FrameworkElement[] { ResultHead, PasswordsCard, CopiesCard, IssuesCard, FilesCard }.Where(x => x.Visibility == Visibility.Visible)) { Motion.Enter(e, 0, 12, 220, delay); delay += 40; }
        }

        private void ShowHead()
        {
            HeadMark.State = _session.HeadState;
            Headline.Text = _session.Headline;
            SubLine.Text = _session.SubLine;
            TodoLine.Text = _session.Todo ?? "";
            TodoLine.Visibility = When(_session.Todo != null);
        }

        private static string SafeName(string path) { try { return System.IO.Path.GetFileName(path); } catch (Exception) { return path; } }

        // ---------------------------------------------------------------- clicks

        private void Stop_Click(object sender, RoutedEventArgs e) { if (_session != null) _session.Stop(); }
        private void Later_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            bool hadFocus = LaterButton.IsKeyboardFocusWithin;
            _session.FinishLater();
            if (!_session.Later) return;
            if (hadFocus) LaterNote.Focus();     // the button is off now, and this says what happens
            else OnSay(LaterNote.Text, true);
        }
        private void Commands_Click(object sender, RoutedEventArgs e)
        {
            Refollow();
            if (_session == null || !_session.Commands.IsOpen) { CopyScroller.ScrollToTop(); return; }
            FrameworkElement list = Over ? ResultCommands : (FrameworkElement)LiveCommands;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { UpdateLayout(); list.BringIntoView(); }));
        }
        private void CopyCommands_Click(object sender, RoutedEventArgs e)
        {
            CommandLog log = ((FrameworkElement)sender).DataContext as CommandLog;
            if (log == null) return;
            try { CopyText(log.Text); }
            catch (Exception) { AppState.Current.Toast(ToastKind.Error, "Couldn't copy: another program is using the clipboard. Try again."); return; }
            log.IsCopied = true;
            ReviewText.Announce(Announcer, "The commands are on the clipboard.");
        }
        private void ShowIssues_Click(object sender, RoutedEventArgs e) { Scroller.ScrollToVerticalOffset(IssuesCard.TranslatePoint(new Point(0, -12), (UIElement)Scroller.Content).Y); }
        private static RunPerson PersonOf(object sender) { return ((FrameworkElement)sender).DataContext as RunPerson; }
        private void Person_Click(object sender, RoutedEventArgs e) { RunPerson p = PersonOf(sender); if (p != null) p.Touched = true; }
        private void Show_Click(object sender, RoutedEventArgs e) { RunPerson p = PersonOf(sender); if (p != null) p.IsShown = !p.IsShown; }
        private void Copy_Click(object sender, RoutedEventArgs e) { RunPerson p = PersonOf(sender); if (p != null) Copy(new List<RunPerson> { p }); }
        private void CopyAll_Click(object sender, RoutedEventArgs e) { if (_session != null) Copy(_session.WithPassword); }

        private void Copy(List<RunPerson> people)
        {
            if (people.Count == 0) return;
            try { SecretClipboard.Copy(people.Count == 1 ? people[0].Password : string.Join(Environment.NewLine, people.Select(p => p.RawUpn + "\t" + p.Password))); }
            catch (Exception) { AppState.Current.Toast(ToastKind.Error, "Couldn't copy: another program is using the clipboard. Try again, or use Show."); return; }
            foreach (RunPerson p in people) p.IsCopied = true;
            Notify();
            Clipboard_Note((people.Count == 1 ? "The password for " + people[0].Name + " is" : people.Count + " addresses and passwords are") + " on the clipboard. The clipboard is cleared after " + (int)SecretClipboard.Keep.TotalSeconds + " seconds.");
        }

        private void OnExpired() { if (Over && ClipboardRow.Visibility == Visibility.Visible) Clipboard_Note("The password is no longer on the clipboard."); }

        private void Clipboard_Note(string text)
        {
            ClipboardNote.Text = text;
            ClipboardRow.Visibility = Visibility.Visible;
            ReviewText.Announce(Announcer, text);
        }

        private void OpenStatus_Click(object sender, RoutedEventArgs e) { if (_session != null && _session.Result != null) Open(_session.Result.StatusCsv); }
        private void OpenErrors_Click(object sender, RoutedEventArgs e) { if (_session != null && _session.Result != null) Open(_session.Result.ErrorLog); }
        private void OpenFolder_Click(object sender, RoutedEventArgs e) { if (_session != null) Open(_session.Folder); }
        private void OpenLink_Click(object sender, RoutedEventArgs e) { if (_session != null) Open(_session.People.Where(p => p.HasLink).Select(p => p.Link).FirstOrDefault()); }

        private static CopyBlock BlockOf(object sender) { return ((FrameworkElement)sender).DataContext as CopyBlock; }
        private void CopyFolder_Click(object sender, RoutedEventArgs e) { CopyBlock b = BlockOf(sender); if (b != null) Open(b.Folder); }

        /// The review for this one person opens in place of the results. AppState asks before new passwords are lost, and signs in if needed.
        private async void Finish_Click(object sender, RoutedEventArgs e)
        {
            CopyBlock b = BlockOf(sender);
            RunSession s = _session;
            if (b == null || s == null || !Over || s.Blocks.Any(x => x.Busy)) return;
            b.Busy = true;
            s.Finishes(b.Owner);
            bool there = false;
            try { there = await FinishCopy(s.ForApp(b.Owner)); }
            catch (Exception ex) { AppState.Current.Toast(ToastKind.Error, ex.Message); }
            b.Busy = false;
            if (there) return;
            s.Finishes(null);
            if (IsLoaded && _session == s) ((UIElement)sender).Focus();       // it was off meanwhile, so the keyboard had left it
        }

        private void SharePoint_Click(object sender, RoutedEventArgs e) { RunPerson p = PersonOf(sender); if (p != null) Open(p.Link); }

        /// Opens a folder, one of the run's text files, or an http(s) link. Nothing else.
        private static void Open(string target)
        {
            bool web = RunSession.WebLink(target) != null;
            string ext = web || string.IsNullOrEmpty(target) ? "" : System.IO.Path.GetExtension(target).ToLowerInvariant();
            if (!web && !Directory.Exists(target) && !(File.Exists(target) && (ext == ".csv" || ext == ".txt" || ext == ".log")))
            {
                AppState.Current.Toast(ToastKind.Warning, "It isn't there any more. It may have been moved or deleted.");
                return;
            }
            try { Launch(target); }
            catch (Exception ex) { AppState.Current.Toast(ToastKind.Error, "Couldn't open it: " + ex.Message); }
        }
    }
}

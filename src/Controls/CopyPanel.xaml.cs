using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using M365Offboarder.Core;
using M365Offboarder.Views;
using M365Offboarder.Views.Steps;

namespace M365Offboarder.Controls
{
    /// One person's OneDrive in the section "OneDrive copy" on the Review page. What was decided is in Draft.Copies and what the engine said in Draft.CopyChecks.
    public class CopyRow : ObservableObject
    {
        private string _kind = "wait", _line = "", _message = "", _place = "", _question = "", _hint = "", _nameText = "", _error = "", _offer = "", _asked = "";
        private bool _hasMessage, _asksName, _canCheck, _canRename;
        private string _behindNote = "", _foundText = "", _foundNext = "";
        private bool _isOld, _cleared;

        internal CopyPlan Plan;
        internal CopyCheck Check;
        internal string Looking;                 // the folder name the engine is looking up now
        internal bool Queued, Reading;           // its OneDrive is about to be looked at, or is being looked at
        internal bool Renames;                   // the technician wants another name although this one is free
        internal string About;                   // what the last look at the OneDrive said, when Check.Message is about the folder
        internal DateTime LookedUtc;             // when that was
        internal Action<CopyRow, bool> LeftOut, LeftBehind;

        public DirectoryUser User { get; private set; }
        public string Id { get { return User.Id; } }
        public string Name { get { return ReviewText.Name(User); } }
        public string Upn { get { return ReviewText.Breakable(User.Upn); } }
        public bool SameName { get; internal set; }          // somebody else here is called the same: the address tells them apart
        public bool Many { get; internal set; }

        public string Kind { get { return _kind; } }         // ok | wait | busy | warn | out | later
        public string Line { get { return _line; } }
        public string Message { get { return _message; } }
        public bool HasMessage { get { return _hasMessage; } }
        public string Place { get { return _place; } }
        public string Question { get { return _question; } }
        public bool AsksName { get { return _asksName; } }
        public string Hint { get { return _hint; } }
        public bool CanCheck { get { return _canCheck; } }
        public bool CanRename { get { return _canRename; } }
        public bool IsNew { get { return Plan.Earlier == null; } }
        public string NameText { get { return _nameText; } set { if (Set(ref _nameText, value ?? "", "NameText")) Error = ""; } }
        public string Error { get { return _error; } internal set { if (Set(ref _error, value ?? "", "Error")) Raise("HasError"); } }
        public bool HasError { get { return _error.Length > 0; } }
        public bool LeaveOut { get { return Plan.LeaveOut; } set { if (value != Plan.LeaveOut && LeftOut != null) LeftOut(this, value); } }

        /// Files that can never be copied would keep the licenses waiting for ever. So whoever saw how many are missing can finish without them.
        public bool Lacks { get { return Lost > 0; } }
        public bool Behind { get { return Plan.LeaveBehind > 0; } set { if (value != Behind && LeftBehind != null) LeftBehind(this, value); } }
        public string BehindText { get { return Lacks ? "Finish without " + TheMissing(Lost) : ""; } }
        public string BehindName { get { return BehindText + (Many ? ": " + Name : ""); } }
        public string BehindNote { get { return _behindNote; } }
        public string BehindFiles
        {
            get
            {
                List<string> notes = (!Lacks ? null : Compared ? Check.Notes : Plan.Earlier.Notes) ?? new List<string>();
                notes = notes.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                return string.Join("\n", notes.Take(4)) + (notes.Count > 4 ? "\nand " + (Compared ? More(notes) + " more" : (notes.Count - 4) + " more in History") : "");
            }
        }
        /// The heading of that list and what comes after it. IsOld = nobody has looked just now.
        public string FoundText { get { return _foundText; } }
        public string FoundNext { get { return _foundNext; } }
        public bool IsOld { get { return _isOld; } }

        /// The engine lists up to 50 and ends with "and 33 more" then.
        private static string More(List<string> notes)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(notes[notes.Count - 1], "^and ([\\d,]+) more$");
            int n;
            return (m.Success && int.TryParse(m.Groups[1].Value.Replace(",", ""), out n) ? notes.Count - 5 + n : notes.Count - 4).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// The archive was compared on this page. This is newer than the record of the earlier run, which stays as it is: the run needs its dates and names.
        internal bool Compared { get { return Plan.Earlier != null && Check != null && Check.Compared; } }
        public bool Complete { get { return Compared && Check.Missing == 0 && Check.Total > 0; } }
        internal int Lost { get { return Missing(Plan, Check); } }

        /// How many files and folders of an earlier copy are not in the archive, by the check on this page or else by the last run that compared.
        /// 0 = nothing, or nobody has compared.
        internal static int Missing(CopyPlan p, CopyCheck c) { return p == null || p.Earlier == null ? 0 : c != null && c.Compared ? c.Missing : p.Earlier.CheckedUtc == null ? 0 : p.Earlier.Missing; }
        internal static string TheMissing(int missing) { return "the " + RunWords.Left(missing) + (missing == 1 ? " that is missing" : " that are missing"); }

        public string LeaveText { get { return "Leave out the OneDrive of " + Name; } }
        public string AgainText { get { return "Check again: " + Name; } }
        public string RenameText { get { return "Change the folder name for " + Name; } }
        public string BoxText { get { return "Folder name for " + Name; } }

        internal CopyRow(DirectoryUser user) { User = user; }

        internal string Folder { get { return Copies.CleanName(Plan.Earlier != null && !string.IsNullOrEmpty(Plan.Earlier.FolderName) ? Plan.Earlier.FolderName : Plan.FolderName); } }
        internal bool Copied { get { return Plan.Earlier != null || !Plan.LeaveOut; } }
        internal bool Knows { get { return Check != null && string.Equals(Check.FolderName, Folder, StringComparison.OrdinalIgnoreCase); } }     // about this folder name
        internal bool Taken { get { return Knows && Check.FolderState == "taken"; } }
        internal string Drive { get { return Check == null || string.IsNullOrEmpty(Check.OneDrive) ? "notChecked" : Check.OneDrive; } }

        /// twin = somebody before this person in the list whose folder has the same name.
        internal void Refresh(CopyRow twin, Func<string, string> free, string library, bool licenses)
        {
            bool out_ = !Copied, later = Plan.Earlier != null, busy = Reading || Queued;
            string kind, line, message = "";
            if (out_) { kind = "out"; line = "Left out. Nothing is copied" + (licenses ? ", and the licenses are then removed as usual." : "."); }
            else if (later)
            {
                kind = busy ? "busy" : "later";
                DateTime? at = Plan.Earlier.StartedUtc;
                line = "Checks the copy from " + (at == null ? "an earlier run" : HistoryText.When(HistoryText.Local(at.Value))) + " in " + library + " / " + Folder + " and copies what is missing";
                if (Drive == "ready" || Drive == "tooBig")
                {
                    string has = Check.Files + Check.Folders == 0 ? "Access works, and the OneDrive is empty now."
                        : "Access works: " + Copies.Size(Check.Files, Check.Bytes) + (Check.Folders == 0 ? "" : " and " + ReviewText.N(Check.Folders, "folder", "folders")) + " in the OneDrive.";
                    message = has;
                    if (Complete)
                    {
                        if (!busy) kind = "ok";
                        line = (Check.Total == 1 ? "The only file or folder is" : "All " + Number(Check.Total) + " files and folders are") + " in the archive";
                        message = "Compared " + (JustNow ? "just now" : HistoryText.On(LookedUtc)) + " with " + library + " / " + Folder + ". " + has + Remarks();
                    }
                    else if (Compared && Check.Missing == 0) message += Remarks();
                    else if (!Compared)
                    {
                        if (!busy) kind = "warn";
                        line = "The archive couldn't be compared";
                        message = has + " " + (string.IsNullOrEmpty(About) ? "Try again in a moment." : About);
                    }
                }
                else if (Drive != "notChecked") message = State() + ". " + Why();
            }
            else if (busy) { kind = "busy"; line = Reading ? "Checking access" : "Waiting to be checked"; }
            else if (Drive == "notChecked") { kind = "wait"; line = "Access not checked yet"; }
            else if (Drive == "ready")
            {
                kind = Copies.Problem(User, Plan, Check) == null && twin == null ? "ok" : "wait";
                line = Check.Files + Check.Folders == 0 ? "Access works. The OneDrive is empty, so there is nothing to copy." : "Access works: " + Copies.Size(Check.Files, Check.Bytes);
            }
            else
            {
                kind = "warn";
                line = State() + (Drive == "tooBig" && Check.Files > 0 ? ": " + Copies.Size(Check.Files, Check.Bytes) : "");
                message = Why();
            }

            bool open = !out_ && !later && (Folder == "" || twin != null || Taken || Renames || _asksName && Looking != null);
            if (open && Looking == null) Ask(twin, free);
            Set(ref _kind, kind, "Kind");
            Set(ref _line, line, "Line");
            if (message != "") Set(ref _message, message, "Message");            // keeps its words while it slides shut
            Set(ref _hasMessage, message != "", "HasMessage");
            Set(ref _place, out_ ? "Not copied" : later ? "" : Folder == "" || twin != null || Taken ? "Needs another name" : library + " / " + Folder, "Place");
            Set(ref _hint, Looking != null ? "Checking whether this name is free" : "The app never uses a folder that is already there.", "Hint");
            Set(ref _asksName, open, "AsksName");
            Set(ref _canCheck, Many && !out_ && !busy && Drive != "notChecked", "CanCheck");
            Set(ref _canRename, !open && !out_ && !later && !string.Equals(Folder, Copies.FolderFor(User), StringComparison.OrdinalIgnoreCase), "CanRename");
            // Whoever checked the box saw another number.
            if (Plan.LeaveBehind > 0 && Plan.LeaveBehind != Lost) { Plan.LeaveBehind = 0; _cleared = true; }
            else if (Plan.LeaveBehind > 0 || !Lacks) _cleared = false;
            bool single = Lost == 1;
            Set(ref _isOld, Lacks && !(Compared && JustNow), "IsOld");
            Set(ref _foundText, !Lacks ? "" : (_isOld ? "At the last check, " + HistoryText.On(Compared ? LookedUtc : Plan.Earlier.CheckedUtc.Value) + ", " : "Just now, ")
                + RunWords.Left(Lost) + (single ? " was" : " were") + " not in the archive" + (BehindFiles == "" ? "." : ":"), "FoundText");
            Set(ref _foundNext, !Lacks ? "" : _isOld ? (single ? "It" : "They") + " can have arrived since then. Press " + CopyPanel.CheckBoth + " to look again."
                : Plan.Earlier.StartedUtc == null ? "Microsoft wasn't asked to copy yet. Finishing the copy does that." : "Microsoft may still be copying. Wait a while, then check again.", "FoundNext");
            Set(ref _behindNote, !Lacks ? "" : (_cleared ? "The number is different now, so this box was cleared. " : "") + "If " + (single ? "it" : "they") + " can't be copied, " + (licenses ? "the licenses are removed anyway" : "the copy counts as finished")
                + ", and " + (single ? "it is" : "the files are") + " lost when the OneDrive is deleted.", "BehindNote");
            foreach (string n in new[] { "IsNew", "LeaveOut", "SameName", "Many", "Lacks", "Behind", "BehindText", "BehindName", "BehindFiles", "Complete" }) Raise(n);
        }

        private bool JustNow { get { return DateTime.UtcNow - LookedUtc < CopyPanel.Fresh; } }
        private static string Number(int n) { return n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture); }

        /// What the comparison says although nothing is missing: another size, a shortcut that stays behind.
        private string Remarks()
        {
            List<string> notes = (Check.Notes ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            return notes.Count == 0 ? "" : "\nGood to know:\n" + string.Join("\n", notes.Take(4)) + (notes.Count > 4 ? "\nand " + More(notes) + " more" : "");
        }

        /// The row for a screen reader, after a check.
        internal string Said { get { return Name + ": " + Line.TrimEnd('.') + "." + (HasMessage ? " " + Message : "") + (!Lacks ? "" : " " + FoundText + " " + (BehindFiles == "" ? "" : BehindFiles + ". ") + FoundNext + (_cleared ? " " + BehindNote : "")); } }

        /// What is typed stays, unless it is still the name that was offered, or the one that has just turned out to be taken.
        private void Ask(CopyRow twin, Func<string, string> free)
        {
            string what = (twin != null ? "twin " + twin.Id : Taken ? "taken" : Folder == "" ? "none" : "own") + " " + Folder;
            if (what == _asked && _asksName) return;
            string offer = twin == null && !Taken ? Folder : free(Taken ? Copies.CleanName(Check.Suggestion) : "");
            if (!_asksName || _nameText == _offer || Copies.CleanName(_nameText) == Folder) NameText = offer;
            _asked = what;
            _offer = offer;
            Set(ref _question, twin != null ? twin.Name + " (" + ReviewText.Breakable(twin.User.Upn) + ") is in this run too, with the same folder name. What should the folder of " + Upn + " be called?"
                : Taken ? "A folder called " + Folder + " already exists. What should the new one be called?"
                : "What should the folder of " + Name + " be called?", "Question");
        }

        private string State()
        {
            return Drive == "noAccess" ? "No access yet" : Drive == "none" ? "No OneDrive found" : Drive == "tooBig" ? "Too big to copy" : Drive == "locked" ? "The OneDrive is locked" : "Couldn't be checked";
        }

        /// The engine's own words when it has some, and the way on when only leaving it out is left.
        private string Why()
        {
            string said = Check.FolderState == "free" || Check.FolderState == "taken" ? Check.Message : About, d = Drive;
            if (string.IsNullOrEmpty(said))
                said = d == "noAccess" ? "Get access to the files as described above, then check again. It can take a few minutes before it works."
                    : d == "none" ? "Microsoft 365 shows no OneDrive for this person."
                    : d == "tooBig" ? "Microsoft copies at most 30,000 files and folders or 100 GB in one go. Copy these files by hand."
                    : d == "locked" ? "Microsoft lets nobody read it now, for example because the license is gone."
                    : "Try again in a moment.";
            bool end = Plan.Earlier == null && (d == "none" || d == "tooBig" || d == "locked");
            return end && said.IndexOf("leave", StringComparison.OrdinalIgnoreCase) < 0 ? said + " To go on without a copy, check Leave\u00A0out." : said;
        }
    }

    /// The section "OneDrive copy" on the Review page (step 18): where each OneDrive goes, whether the files can be read, and what the technician decides about it.
    /// The archive and the folder names are looked up without being asked. A OneDrive is only looked at after a click, because that can create an empty one.
    public partial class CopyPanel : UserControl
    {
        private readonly ObservableCollection<CopyRow> _rows = new ObservableCollection<CopyRow>();
        private readonly List<CopyRow> _queue = new List<CopyRow>();
        private int _round;                      // every answer belongs to one round. Stop begins a new one, so what comes later is not wanted
        private int _look;                       // the same for "Check access" alone
        private int _open;                       // questions of this round that the engine has not answered
        private int _total, _done;
        private bool _looking;
        private DateTime _lookingSince;
        private string _failed;                  // why the last question about the archive got no answer
        private string _archive;                 // the same, or what the engine says is wrong with the archive. On screen now
        internal const string CheckBoth = "Check access and archive";
        internal static TimeSpan Fresh = TimeSpan.FromMinutes(2);          // so long a check is "just now"
        private readonly DispatcherTimer _ages = new DispatcherTimer();

        /// Something was decided or an answer came.
        public event Action Changed;
        /// Right before the section can change its height.
        public event Action Changing;

        public CopyPanel()
        {
            InitializeComponent();
            Rows.ItemsSource = _rows;
            _ages.Tick += delegate { _ages.Stop(); if (_rows.Count > 0) { Tell(Changing); Refresh(); } };
        }

        private static AppState App { get { return AppState.Current; } }
        private static OffboardDraft Draft { get { return AppState.Current.Draft; } }
        private static string Address { get { SharePointSettings s = Draft.Options.SharePoint; return s == null ? null : s.CopyLibraryUrl; } }

        // ---------------------------------------------------------------- the people

        /// null = this run copies nothing. fresh = look the names up again also where they are known.
        public void Show(IList<DirectoryUser> users, bool fresh)
        {
            Visibility = users == null ? Visibility.Collapsed : Visibility.Visible;
            if (users == null) { Stop(); _rows.Clear(); return; }
            foreach (string id in Draft.Copies.Keys.Concat(Draft.CopyChecks.Keys).Where(k => !users.Any(u => u.Id == k)).ToList()) { Draft.Copies.Remove(id); Draft.CopyChecks.Remove(id); }

            List<CopyRow> rows = users.Select(u => _rows.FirstOrDefault(r => r.User == u) ?? new CopyRow(u) { LeftOut = SetLeaveOut, LeftBehind = SetLeaveBehind }).ToList();
            foreach (CopyRow r in rows)
            {
                CopyPlan plan;
                if (!Draft.Copies.TryGetValue(r.Id, out plan) || plan == null) Draft.Copies[r.Id] = plan = new CopyPlan { UserId = r.Id, FolderName = Copies.FolderFor(r.User) };
                if (r.Plan != plan) { r.Plan = plan; r.Renames = false; r.About = null; }
                if (plan.Earlier != null && r.LookedUtc == default(DateTime)) Draft.CopyChecks.Remove(r.Id);       // nobody knows any more when that was
                r.Many = rows.Count > 1;
                r.SameName = rows.Any(x => x != r && string.Equals(x.Name, r.Name, StringComparison.OrdinalIgnoreCase));
            }
            if (!rows.SequenceEqual(_rows)) { _rows.Clear(); foreach (CopyRow r in rows) _rows.Add(r); }
            _queue.RemoveAll(r => !rows.Contains(r));
            ShowHowTo();
            Refresh();
            LookUp(rows.Where(r => fresh || !r.Knows || !Known(r.Check.FolderState)).ToList());
        }

        private void ShowHowTo()
        {
            bool certificate = App.ActiveClient != null && App.ActiveClient.AuthMode == "certificate", first = _rows.Any(r => r.IsNew);
            string account = App.Tenant == null || string.IsNullOrEmpty(App.Tenant.Account) ? "the admin account you use here" : App.Tenant.Account;
            SectionNote.Text = (!first ? (_rows.Count > 1 ? "The earlier copies are" : "The earlier copy is") + " checked, and what is missing is copied." + Before() : _rows.Count > 1 ? "Everything in each OneDrive goes to a new folder in the archive: " + Where(Address) : "Everything in the OneDrive goes to a new folder in the archive: " + Where(Address));
            HowTo.Visibility = first && !certificate ? Visibility.Visible : Visibility.Collapsed;
            OneLine.Visibility = first && !certificate ? Visibility.Collapsed : Visibility.Visible;
            OneLine.Text = certificate ? "This client signs in with a certificate, so nobody has to get access first. " + (_rows.All(r => r.IsNew) ? "Press Check access to see whether the files can be read." : "Press " + CheckBoth + " to see whether the files can be read and what has arrived.")
                : "This needs the same access as the first time. If it was removed since then, get it back first: Microsoft 365 admin center as " + account + ", Users, Active users, the person, OneDrive tab, Create link to files.";
            AccountRun.Text = account;
            CheckRun.Text = _rows.All(r => r.IsNew) ? "Check access" : CheckBoth;
            PersonRun.Text = _rows.Count == 1 ? _rows[0].Name : "the person";
            EachRun.Text = _rows.Count > 1 ? " Do this for each person." : "";
        }

        /// Where the earlier copies are: the client can have another archive by now.
        private string Before()
        {
            List<string> old = _rows.Where(r => !Copies.IsIn(r.Plan.Earlier.FolderUrl, Address)).Select(r => Where(r.Plan.Earlier.FolderUrl)).Select(f => f.Substring(0, Math.Max(0, f.LastIndexOf('/')))).Distinct().ToList();
            return old.Count == 0 ? " The archive: " + Where(Address)
                : old.Count > 1 || _rows.Any(r => Copies.IsIn(r.Plan.Earlier.FolderUrl, Address)) ? " They are not all in the same archive." : " " + (_rows.Count > 1 ? "They are" : "It is") + " in the archive that was used before: " + old[0];
        }

        /// contoso.sharepoint.com/sites/UserArchive/Shared Documents
        private static string Where(string url)
        {
            Uri u;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out u)) return "";
            string path = Uri.UnescapeDataString(u.AbsolutePath);
            int forms = path.IndexOf("/Forms/", StringComparison.OrdinalIgnoreCase);
            return (u.Host + (forms < 0 ? path : path.Substring(0, forms))).TrimEnd('/').Replace("/", "/\u200B").Replace(".", ".\u200B");
        }

        private string Library { get { return _rows.Select(r => r.Check == null || string.IsNullOrEmpty(r.Check.LibraryName) ? null : r.Check.LibraryName).FirstOrDefault(n => n != null); } }

        private static bool Known(string folderState) { return folderState == "free" || folderState == "taken"; }

        /// Who has this folder name already. Copies from an earlier run come first: their folder is there.
        private CopyRow Owner(CopyRow of, string name)
        {
            return _rows.Where(r => r != of && r.Copied && r.Folder != "" && string.Equals(r.Folder, name, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.IsNew ? 1 : 0).FirstOrDefault();
        }

        private CopyRow Twin(CopyRow of)
        {
            if (!of.Copied || !of.IsNew) return null;
            CopyRow r = Owner(of, of.Folder);
            return r == null || r.IsNew && _rows.IndexOf(r) > _rows.IndexOf(of) ? null : r;
        }

        /// A name nobody in this run has: the engine's suggestion, or the person's folder name with a number.
        private string Free(CopyRow row, string suggestion)
        {
            string start = suggestion != "" ? suggestion : row.Folder;
            for (int n = 2; ; n++)
            {
                string name = n == 2 && suggestion != "" ? suggestion : start + " " + n;
                if (Owner(row, name) == null && !string.Equals(name, row.Folder, StringComparison.OrdinalIgnoreCase)) return name;
            }
        }

        private void Refresh()
        {
            string library = Library;
            bool licenses = Draft.Actions.Contains(13);
            foreach (CopyRow r in _rows)
            {
                CopyCheck c;
                CopyRow row = r;
                r.Check = Draft.CopyChecks.TryGetValue(r.Id, out c) ? c : null;
                r.Refresh(Twin(r), s => Free(row, s), r.Plan.Earlier != null && !string.IsNullOrEmpty(r.Plan.Earlier.LibraryName) ? r.Plan.Earlier.LibraryName : library ?? "Archive", licenses);
            }
            List<CopyRow> mine = _rows.Where(r => r.Copied).ToList();
            CheckButton.IsEnabled = _looking || mine.Count > 0;
            CheckLabel.Text = _looking ? "Stop" : mine.All(r => r.IsNew) ? "Check access" : CheckBoth;
            CheckButton.MinWidth = mine.All(r => r.IsNew) ? 126 : 204;           // the same for both words
            Busy.Visibility = _looking ? Visibility.Visible : Visibility.Hidden;
            if (!_looking) Status.Text = Sum(mine);

            // Said once: the archive is the same for everybody
            CopyRow lost = mine.FirstOrDefault(r => r.IsNew && r.Looking == null && r.Knows && !Known(r.Check.FolderState));
            _archive = !mine.Any(r => r.IsNew) ? null : _failed ?? (lost == null ? null : string.IsNullOrEmpty(lost.Check.Message) ? "Try again in a moment." : lost.Check.Message);
            if (_archive != null) ArchiveText.Text = "The archive couldn't be checked. " + _archive;
            ArchiveNote.IsOpen = _archive != null;

            List<CopyCheck> seen = mine.Where(r => r.Drive == "ready").Select(r => r.Check).ToList();
            double need = mine.Where(r => r.IsNew && r.Drive == "ready").Sum(r => r.Check.Bytes);
            double? room = seen.Where(k => k.FreeBytes.HasValue).Select(k => k.FreeBytes).LastOrDefault();
            bool tight = room.HasValue && need > room.Value;
            if (tight) SpaceText.Text = "The archive may be too small: " + Bytes(room.Value) + " left, and " + (seen.Count == 1 ? "this OneDrive needs " : "these OneDrives need ") + Bytes(need) + ". Make room there first.";
            SpaceNote.IsOpen = tight;

            int shortcuts = seen.Sum(k => k.Shortcuts), notebooks = seen.Sum(k => k.Notebooks), paths = seen.Sum(k => k.LongPaths);
            ShortcutRun.Text = shortcuts > 0 ? " (" + shortcuts + ")" : "";
            if (notebooks > 0) NotebookText.Text = ReviewText.N(notebooks, "OneNote notebook", "OneNote notebooks") + ": open " + (notebooks == 1 ? "it" : "them") + " in the archive after the copy to see that everything is there.";
            NotebookNote.IsOpen = notebooks > 0;
            if (paths > 0) PathText.Text = ReviewText.N(paths, "file has a very long path", "files have a very long path") + ", which can be too long for the archive. What wasn't copied is listed in the results.";
            PathNote.IsOpen = paths > 0;
            ReadersRun.Text = library == null ? "the archive" : "the library " + library;
        }

        private static string Bytes(double n) { return Copies.Size(0, n).Split('(')[1].TrimEnd(')'); }

        private static string Sum(List<CopyRow> mine)
        {
            bool later = !mine.Any(r => r.IsNew);
            if (mine.Count == 0) return "Nothing to check: " + (Draft.Users.Count == 1 ? "it is" : "everybody is") + " left out.";
            List<CopyRow> ready = mine.Where(r => r.Drive == "ready").ToList();
            if (mine.All(r => r.Drive == "notChecked")) return later ? "This looks at what has arrived. It doesn't copy anything." : "This only looks. Nothing is copied yet.";
            string size = ready.All(r => r.Check.Files == 0) ? "" : ": " + Copies.Size(ready.Sum(r => r.Check.Files), ready.Sum(r => r.Check.Bytes));
            if (mine.Count == 1) return !later ? (ready.Count == 1 ? "Access works. Nothing is copied yet." : "Not ready yet.")
                : mine[0].Complete ? "Everything is in the archive." : mine[0].Lacks && mine[0].Compared ? "Not everything is in the archive." : mine[0].Compared ? "Access works." : "The check found a problem.";
            int compared = mine.Count(r => r.Compared), complete = mine.Count(r => r.Compared && r.Lost == 0);
            return (ready.Count == mine.Count ? "Access works for all " + mine.Count + size : "Access works for " + ready.Count + " of " + mine.Count + size)
                + (compared == 0 ? "" : ". " + (complete == compared ? (compared == 1 ? "The earlier copy is" : "The " + compared + " earlier copies are") + " complete" : ReviewText.N(compared - complete, "earlier copy isn't", "earlier copies aren't") + " complete"));
        }

        // ---------------------------------------------------------------- what stops the run

        private string ProblemOf(CopyRow r)
        {
            return Twin(r) != null ? "Two people in this run have the folder name " + r.Folder + ". Enter another name for " + r.Upn + "." : Copies.Problem(r.User, r.Plan, r.Check);
        }

        /// Nothing is wrong with it yet: nobody has looked, or the look isn't finished.
        private bool Waits(CopyRow r) { return (r.Drive == "notChecked" || r.Queued || r.Reading || r.Looking != null && r.Drive == "ready") && !r.Taken && r.Folder != "" && Twin(r) == null; }
        private CopyRow FirstProblem { get { List<CopyRow> all = _rows.Where(r => ProblemOf(r) != null).ToList(); return all.FirstOrDefault(r => !Waits(r)) ?? all.FirstOrDefault(r => r.Drive != "ready") ?? all.FirstOrDefault(); } }

        /// Why the run can't start yet, for the bar at the bottom. Null = nothing stops it.
        public string Problem
        {
            get
            {
                CopyRow first = Visibility == Visibility.Visible ? FirstProblem : null;
                if (first == null) return null;
                int n = _rows.Count(r => ProblemOf(r) != null);
                if (Waits(first))
                    return _archive != null ? "The archive for the OneDrive copy couldn't be checked." : _looking ? "The OneDrive check is still going. You can confirm when it is done."
                        : first.Drive == "ready" ? "The app is checking whether the folder name " + first.Folder + " is free." : n > 1 ? "Check access to the OneDrives of these " + n + " people first." : ProblemOf(first);
                string text = ProblemOf(first);
                if (_rows.Count > 1 && !text.Contains(first.Name) && !text.Contains(first.Upn)) text = first.Name + ": " + text;
                return text + (n == 1 ? "" : " " + ReviewText.N(n - 1, "more person isn't", "more people aren't") + " ready either.");
            }
        }

        public bool IsWaiting { get { CopyRow r = FirstProblem; return r != null && Waits(r) && _archive == null; } }

        /// Brings what has to be done into view and puts the focus there.
        public void ShowProblem()
        {
            CopyRow r = FirstProblem;
            if (r == null) return;
            FrameworkElement row = Rows.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement;
            if (row == null || Waits(r)) { BringIntoView(new Rect(0, 0, ActualWidth, Math.Min(ActualHeight, 320))); (_archive != null ? ArchiveButton : CheckButton).Focus(); return; }
            row.BringIntoView();
            Control box = r.AsksName ? Find<TextBox>(row) : (Control)Find<CheckBox>(row);
            if (box != null) box.Focus();
        }

        /// The rows, for keeping the page still.
        internal IEnumerable<FrameworkElement> Lines { get { return _rows.Select(r => Rows.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement).Where(e => e != null); } }

        private static T Find<T>(DependencyObject d) where T : UIElement
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            {
                DependencyObject c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
                T hit = c as T ?? Find<T>(c);
                if (hit != null && hit.IsVisible) return hit;
            }
            return null;
        }

        // ---------------------------------------------------------------- asking the engine

        /// What a question was about. The answer counts only while it is still true.
        private sealed class Asked
        {
            public IEngineClient Engine; public string Client, Library; public int Round;
            public bool Holds(CopyPanel p) { return Round == p._round && App.IsConnected && ReferenceEquals(Engine, App.Engine) && App.ActiveClient != null && App.ActiveClient.Id == Client && Address == Library; }
        }
        private Asked Now() { return new Asked { Engine = App.Engine, Client = App.ActiveClient == null ? null : App.ActiveClient.Id, Library = Address, Round = _round }; }

        /// Nothing that is still on its way is wanted any more. The engine does one thing at a time, so it has to stop, or the next question waits for it.
        public void Stop()
        {
            _round++;
            _failed = null;
            bool busy = _open > 0;
            _open = 0;
            EndLook();
            foreach (CopyRow r in _rows) r.Looking = null;
            if (busy) CancelEngine();
        }

        private static void CancelEngine()
        {
            try { if (App.Engine != null && !App.IsRunning) App.Engine.Cancel(); } catch (Exception) { }      // the connection is gone: nothing left to stop
        }

        private void EndLook()
        {
            _look++;
            _looking = false;
            _queue.Clear();
            foreach (CopyRow r in _rows) r.Queued = r.Reading = false;
        }

        private async Task<List<CopyCheck>> Ask(Asked about, List<CopyRow> rows, bool oneDrive, Action<StatusEvent> progress)
        {
            _open++;
            try
            {
                return await about.Engine.CheckCopyAsync(rows.Select(r => r.User).ToList(), Draft.Options, rows.Where(r => r.Folder != "").ToDictionary(r => r.Id, r => r.Folder),
                    rows.Where(r => r.Plan.Earlier != null).ToDictionary(r => r.Id, r => r.Plan.Earlier), oneDrive, progress) ?? new List<CopyCheck>();
            }
            finally { if (about.Round == _round) _open--; }
        }

        /// Is the name free? Looks only at the archive.
        private async void LookUp(List<CopyRow> rows, int tries = 0)
        {
            rows = rows.Where(r => r.Copied && r.IsNew && r.Folder != "" && r.Looking == null && Twin(r) == null).ToList();
            Asked about = Now();
            if (rows.Count == 0 || about.Engine == null) return;
            Dictionary<CopyRow, string> names = rows.ToDictionary(r => r, r => r.Folder);
            foreach (CopyRow r in rows) r.Looking = r.Folder;
            Refresh();
            List<CopyCheck> found = null;
            Exception error = null;
            try { found = await Ask(about, rows, false, null); }
            catch (Exception ex) { error = ex; }

            if (!about.Holds(this)) return;
            Tell(Changing);
            rows = rows.Where(r => _rows.Contains(r) && r.Looking == names[r]).ToList();           // the others have another name by now
            foreach (CopyRow r in rows) r.Looking = null;
            EngineException stopped = error as EngineException;
            if (stopped != null && stopped.Code == "CANCELLED" && tries < 3) { Refresh(); LookUp(rows, tries + 1); return; }       // "Stop" was about the OneDrives
            _failed = error == null ? null : error.Message;
            foreach (CopyRow r in rows.Where(r => r.Folder == names[r]))
            {
                Land(r, found == null ? null : found.FirstOrDefault(c => c != null && c.UserId == r.Id), false);
                if (!r.Taken) r.Renames = false;
            }
            Refresh();
            List<CopyRow> taken = rows.Where(r => r.Taken && r.AsksName).ToList();
            Done(_archive != null ? ArchiveText.Text : taken.Count == 0 ? null : taken.Count == 1 ? taken[0].Question : taken.Count + " folder names are taken. Enter other names.");
        }

        /// Takes over the part of an answer that fits. The folder only counts for the name that this person has now, the OneDrive only when it was looked at.
        private void Land(CopyRow r, CopyCheck c, bool drive)
        {
            CopyCheck k;
            if (!Draft.CopyChecks.TryGetValue(r.Id, out k) || k == null) Draft.CopyChecks[r.Id] = k = new CopyCheck { UserId = r.Id, OneDrive = "notChecked", FolderState = "unknown" };
            r.Check = k;
            string folder = Known(k.FolderState) ? null : k.Message, about = Known(k.FolderState) ? k.Message : r.About;
            if (r.IsNew && (c == null ? !drive : string.Equals(c.FolderName, r.Folder, StringComparison.OrdinalIgnoreCase)))
            {
                k.FolderName = r.Folder;
                k.FolderState = c == null ? "unknown" : c.FolderState;
                k.Suggestion = c == null ? null : c.Suggestion;
                folder = c == null ? null : c.Message;
                if (Known(k.FolderState)) _failed = null;
            }
            if (c != null && !string.IsNullOrEmpty(c.LibraryName)) { k.LibraryName = c.LibraryName; k.LibraryUrl = c.LibraryUrl; }
            if (drive)
            {
                k.OneDrive = c == null || string.IsNullOrEmpty(c.OneDrive) || c.OneDrive == "notChecked" ? "failed" : c.OneDrive;
                about = c == null ? "The check returned nothing for this person. Try again." : Known(c.FolderState) || !r.IsNew ? c.Message : null;
                k.SourceUrl = c == null ? null : c.SourceUrl;
                k.Files = c == null ? 0 : c.Files; k.Folders = c == null ? 0 : c.Folders; k.Bytes = c == null ? 0 : c.Bytes;
                k.Notebooks = c == null ? 0 : c.Notebooks; k.Shortcuts = c == null ? 0 : c.Shortcuts; k.LongPaths = c == null ? 0 : c.LongPaths;
                k.FreeBytes = c == null ? null : c.FreeBytes;
                k.Compared = c != null && c.Compared && !r.IsNew;
                k.Total = k.Compared ? c.Total : 0; k.Missing = k.Compared ? c.Missing : 0; k.Notes = k.Compared ? c.Notes : null;
                r.LookedUtc = DateTime.UtcNow;
                if (k.Compared) { _ages.Stop(); _ages.Interval = Fresh + TimeSpan.FromMilliseconds(100); _ages.Start(); }
            }
            r.About = about;
            k.Message = Known(k.FolderState) ? about : folder;
        }

        /// One person after the other, so that answers show as they come and a stop or a lost connection keeps those that are there.
        private async void Look(List<CopyRow> rows)
        {
            rows = rows.Where(r => r.Copied && !r.Reading && !_queue.Contains(r)).ToList();
            if (rows.Count == 0 || App.Engine == null) return;
            if (!_looking) { _total = 0; _done = 0; }
            _total += rows.Count;
            _queue.AddRange(rows);
            foreach (CopyRow r in rows) r.Queued = true;
            Status.Text = _looking ? Status.Text : "Checking access";
            if (_looking) { Refresh(); Tell(Changed); return; }
            _looking = true;
            _lookingSince = DateTime.UtcNow;
            int look = _look, broken = 0;
            Asked about = Now();
            ReviewText.Announce(Announcer, "Checking access");
            while (_queue.Count > 0)
            {
                CopyRow r = _queue[0];
                _queue.RemoveAt(0);
                r.Queued = false;
                _done++;
                if (!r.Copied) continue;
                r.Reading = true;
                string step = _total > 1 ? " (" + _done + " of " + _total + ")" : "";
                Status.Text = "Checking " + r.Name + step;
                Refresh();
                Tell(Changed);
                CopyCheck c = null;
                string error = null;
                try
                {
                    c = (await Ask(about, new List<CopyRow> { r }, true, delegate(StatusEvent e)
                    {
                        if (look == _look && r.Reading && e != null && !string.IsNullOrEmpty(e.Message)) Status.Text = e.Message + (e.Message.Contains(" of ") ? "" : step);
                    })).FirstOrDefault(x => x != null && x.UserId == r.Id);
                }
                catch (Exception ex) { error = ex.Message; }
                if (look != _look) return;
                if (!about.Holds(this)) { EndLook(); return; }
                r.Reading = false;
                if (!_rows.Contains(r)) continue;                       // removed from this run meanwhile
                Tell(Changing);
                if (error == null) { broken = 0; Land(r, c, true); }
                else
                {
                    Land(r, new CopyCheck { UserId = r.Id, OneDrive = "failed", Message = error, FolderState = "free" }, true);
                    if (++broken == 2) break;                           // not about one person: the rest would only wait for the same
                }
                Refresh();
                Tell(Changed);
            }
            EndLook();
            Tell(Changing);
            List<CopyRow> mine = _rows.Where(r => r.Copied).ToList();
            Done("Check finished. " + (mine.Count > 4 ? Sum(mine) + "." : string.Join(" ", mine.Select(r => r.Said))));
        }

        private void Done(string say)
        {
            Refresh();
            Tell(Changed);
            if (say != null && IsVisible) ReviewText.Announce(Announcer, say);
        }

        private static void Tell(Action h) { if (h != null) h(); }

        // ---------------------------------------------------------------- clicks

        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_looking)
            {
                if (DateTime.UtcNow - _lookingSince < TimeSpan.FromMilliseconds(700)) return;       // the second half of a double click
                EndLook();
                CancelEngine();
                Done("Check stopped.");
                return;
            }
            List<CopyRow> open = _rows.Where(r => r.Drive != "ready" || !r.IsNew && !r.Complete).ToList();
            Look(open.Any(r => r.Copied) ? open : _rows.ToList());       // those that are ready are only checked again when all are
        }

        private void Again_Click(object sender, RoutedEventArgs e)
        {
            CopyRow r = RowOf(sender);
            CheckBox leave = Find<CheckBox>(Rows.ItemContainerGenerator.ContainerFromItem(r));
            (leave ?? (Control)CheckButton).Focus();                     // the row's own button goes while it is checked
            Look(new List<CopyRow> { r });
        }

        private void Archive_Click(object sender, RoutedEventArgs e)
        {
            CheckButton.Focus();
            _failed = null;
            LookUp(_rows.Where(r => !r.Knows || !Known(r.Check.FolderState)).ToList());
        }

        private static CopyRow RowOf(object sender) { return (CopyRow)((FrameworkElement)sender).DataContext; }

        private void SetLeaveOut(CopyRow r, bool on)
        {
            Tell(Changing);
            r.Plan.LeaveOut = on;
            r.Renames = false;
            Done(null);
            LookUp(_rows.Where(x => !x.Knows).ToList());
        }

        private void SetLeaveBehind(CopyRow r, bool on)
        {
            r.Plan.LeaveBehind = on ? r.Lost : 0;
            Done(null);
        }

        private void Rename_Click(object sender, RoutedEventArgs e)
        {
            CopyRow r = RowOf(sender);
            Tell(Changing);
            r.Renames = true;
            Refresh();
            FocusBox(r);
        }

        private void FocusBox(CopyRow r)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                FrameworkElement row = Rows.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement;
                TextBox box = row == null || !r.AsksName ? null : Find<TextBox>(row);
                if (box != null && box.Focus()) box.SelectAll();
            }));
        }

        private void Name_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || e.IsRepeat) return;
            e.Handled = true;
            UseName(RowOf(sender));
        }

        private void UseName_Click(object sender, RoutedEventArgs e) { UseName(RowOf(sender)); }

        /// The new name counts when the engine has found it free.
        private void UseName(CopyRow r)
        {
            if (r.Looking != null) return;
            string name = Copies.CleanName(r.NameText);
            CopyRow other = Owner(r, name);
            string wrong = name == "" ? "Enter a name." : other != null ? name + " is already the folder of " + other.Name + " in this run. Enter another name."
                : r.Taken && string.Equals(name, r.Folder, StringComparison.OrdinalIgnoreCase) ? name + " already exists. Enter another name." : "";
            r.Error = wrong;
            if (wrong != "") { ReviewText.Announce(Announcer, wrong); FocusBox(r); return; }
            Tell(Changing);
            r.Plan.FolderName = name;
            r.NameText = name;
            if (r.Knows && Known(r.Check.FolderState)) { r.Renames = false; Done(null); FocusRow(r); return; }
            WaitForName(r);
        }

        private async void WaitForName(CopyRow r)
        {
            LookUp(_rows.Where(x => !x.Knows).ToList());
            Tell(Changed);
            while (r.Looking != null) await Task.Delay(30);
            FrameworkElement on = Keyboard.FocusedElement as FrameworkElement;
            if (!IsVisible || on == null || on.DataContext != r) return;         // the technician has gone on
            CopyRow next = r.AsksName ? r : _rows.FirstOrDefault(x => x.AsksName);
            if (next != null) FocusBox(next); else { FocusRow(r); ReviewText.Announce(Announcer, r.Folder + " is free."); }
        }

        /// The name box is about to go. With several people the button at the top can be far away, and the page would jump there.
        private void FocusRow(CopyRow r)
        {
            FrameworkElement row = Rows.ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement;
            Control on = r.Many && row != null ? (r.CanRename ? Find<Button>(row) : (Control)Find<CheckBox>(row)) : null;
            (on ?? CheckButton).Focus();
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace M365Offboarder.Core
{
    // Data folder layout:
    //   settings.json
    //   clients\<id>.json      one file per client
    //   history\<run id>.json  one file per run
    //   history\<run id>.run   the run that is going now, see RunJournal
    // A file that cannot be understood is renamed to *.bad, so nothing is lost and the other files still load.

    internal static class StoreFiles
    {
        /// File name for an id. Ids are normally guids; anything else is hashed so it can never point outside the folder.
        public static string PathFor(string dir, string id)
        {
            string key = id ?? "";
            if (!Regex.IsMatch(key, @"\A[0-9a-f]{32}\z"))
                using (SHA256 sha = SHA256.Create())
                    key = "id-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 16).Replace("-", "").ToLowerInvariant();
            return Path.Combine(dir, key + ".json");
        }

        public static List<string> List(string dir)
        {
            if (!Directory.Exists(dir)) return new List<string>();
            return Directory.GetFiles(dir, "*.json").Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// Reads one JSON object and converts it. Returns null if the file is missing, in use or damaged; a damaged file is set aside.
        public static T Read<T>(string path, Func<Dictionary<string, object>, T> convert) where T : class
        {
            string text;
            try { text = Retry(delegate { return TextFile.Read(path); }); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            try
            {
                Dictionary<string, object> o = ParseObject(text);
                T value = o == null ? null : convert(o);
                if (value != null) return value;
            }
            catch (Exception e) { if (!IsBadContent(e)) throw; }
            SetAside(path);
            return null;
        }

        public static void Write(string path, object value)
        {
            Retry(delegate { JsonUtil.WriteFile(path, value); return true; });
        }

        public static void Delete(string path)
        {
            Retry(delegate { File.Delete(path); return true; });
        }

        /// What JavaScriptSerializer throws for text that is not JSON or has the wrong kind of value in a field. The last two are for {} instead of a text or a date.
        public static bool IsBadContent(Exception e)
        {
            return e is ArgumentException || e is InvalidOperationException || e is FormatException || e is OverflowException
                || e is InvalidCastException || e is NotSupportedException || e is MissingMethodException || e is NullReferenceException || (e.InnerException != null && IsBadContent(e.InnerException));
        }

        /// The JSON object in the text without its null values (a null then means the same as a missing property), or null if it is not an object.
        public static Dictionary<string, object> ParseObject(string text)
        {
            return WithoutNulls(JsonUtil.Parse(text)) as Dictionary<string, object>;
        }

        private static object WithoutNulls(object node)
        {
            IDictionary<string, object> map = node as IDictionary<string, object>;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, object> kv in map)
                {
                    if (kv.Value != null) copy[kv.Key] = WithoutNulls(kv.Value);
                    else if (kv.Key == "DefaultActions") copy[kv.Key] = new object[0];          // none, not all sixteen
                }
                return copy;
            }
            IList list = node as IList;
            return list == null ? node : list.Cast<object>().Where(x => x != null).Select(WithoutNulls).ToArray();
        }

        private static readonly List<string> Damaged = new List<string>();

        /// One sentence about files that could not be read since the last call, or null.
        public static string DamagedNote()
        {
            lock (Damaged)
            {
                if (Damaged.Count == 0) return null;
                bool run = Damaged.Any(f => f.IndexOf(".run.", StringComparison.OrdinalIgnoreCase) >= 0);
                string note = (Damaged.Count == 1 ? "A file of this app was damaged and could not be read. It was kept as " : Damaged.Count + " files of this app were damaged and could not be read. They were kept as ")
                    + string.Join(", ", Damaged.Take(3).Select(Path.GetFileName)) + (Damaged.Count > 3 ? " and " + (Damaged.Count - 3) + " more" : "") + " in " + Path.GetDirectoryName(Damaged[0]) + "."
                    + (run ? " It belongs to a run that didn't finish, so check in the Microsoft 365 admin center what was done." : " Check your clients and settings.");
                Damaged.Clear();
                return note;
            }
        }

        internal static void SetAside(string path)
        {
            string bad = path + ".bad";
            for (int i = 2; File.Exists(bad); i++) bad = path + "." + i + ".bad";
            try { Retry(delegate { File.Move(path, bad); return true; }); lock (Damaged) Damaged.Add(bad); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// Virus scanners and sync tools hold files for a moment; wait briefly instead of failing.
        internal static T Retry<T>(Func<T> work)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return work(); }
                catch (FileNotFoundException) { throw; }
                catch (DirectoryNotFoundException) { throw; }
                catch (IOException) { if (attempt == 5) throw; }
                catch (UnauthorizedAccessException) { if (attempt == 5) throw; }
                Thread.Sleep(40 * attempt);
            }
        }
    }

    public class ProfileStore : IProfileStore
    {
        private const string NotAClientFile = "This isn't a client file. Choose a .json file that was exported from M365 Offboarder.";
        private readonly string _dir;

        public ProfileStore(string dataDir) { _dir = Path.Combine(dataDir, "clients"); }

        public List<ClientProfile> Load()
        {
            Dictionary<string, ClientProfile> byId = new Dictionary<string, ClientProfile>(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, ClientProfile>> strays = new List<KeyValuePair<string, ClientProfile>>();
            foreach (string file in StoreFiles.List(_dir))
            {
                bool hasId = false;
                ClientProfile p = StoreFiles.Read(file, delegate(Dictionary<string, object> o)
                {
                    hasId = o.ContainsKey("Id") && !string.IsNullOrWhiteSpace(o["Id"] as string);
                    return hasId || o.ContainsKey("Name") ? FromJson(o) : null;
                });
                if (p == null) continue;
                if (hasId && SamePath(file, StoreFiles.PathFor(_dir, p.Id)) && !byId.ContainsKey(p.Id)) byId[p.Id] = p;
                else strays.Add(new KeyValuePair<string, ClientProfile>(file, p));
            }
            // Files somebody copied into the folder by hand get their proper name.
            foreach (KeyValuePair<string, ClientProfile> stray in strays)
            {
                ClientProfile p = stray.Value;
                try
                {
                    bool copy = byId.ContainsKey(p.Id) || File.Exists(StoreFiles.PathFor(_dir, p.Id)), known = false;
                    if (copy)
                    {
                        // A copy of another client. It must not inherit that client's tenant: the technician confirms it on first connect.
                        ReplyTemplates.MakeOwn(p);
                        p.Id = CopyId(stray.Key);
                        p.TenantId = null;
                        p.TenantName = null;
                        p.LastConnectedUtc = null;
                        known = byId.ContainsKey(p.Id) || File.Exists(StoreFiles.PathFor(_dir, p.Id));       // it became a client before, but the file couldn't be removed then
                    }
                    string own = StoreFiles.PathFor(_dir, p.Id);
                    if (!known) byId[p.Id] = p;
                    File.SetAttributes(stray.Key, FileAttributes.Normal);         // a read-only file can't be removed
                    if (!known) StoreFiles.Write(own, ToJson(p));
                    try { StoreFiles.Delete(stray.Key); }
                    catch (Exception) { if (!copy) StoreFiles.Delete(own); throw; }      // both files with this id would be two clients
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return byId.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
        }

        public void Save(ClientProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            if (string.IsNullOrWhiteSpace(profile.Id)) profile.Id = NewId();
            Load();                                        // gives stray files their proper name first, so a client never ends up in two files
            StoreFiles.Write(StoreFiles.PathFor(_dir, profile.Id), ToJson(profile));
        }

        public void Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            Load();
            string file = StoreFiles.PathFor(_dir, id);
            if (File.Exists(file)) StoreFiles.Delete(file);
        }

        /// The tenant pin stays behind: whoever imports the file verifies the tenant on their own first connect.
        public void Export(ClientProfile profile, string path)
        {
            Dictionary<string, object> o = ToJson(profile);
            o.Remove("TenantId");
            o.Remove("TenantName");
            o.Remove("LastConnectedUtc");
            File.WriteAllText(path, JsonUtil.Serialize(o), new UTF8Encoding(false));
        }

        public ClientProfile Import(string path)
        {
            string text;
            try
            {
                if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException(NotAClientFile);
                text = TextFile.Read(path);
            }
            catch (IOException e) { throw new InvalidDataException("The client file couldn't be opened. " + e.Message, e); }
            catch (UnauthorizedAccessException e) { throw new InvalidDataException("The client file couldn't be opened. " + e.Message, e); }

            ClientProfile p;
            try
            {
                Dictionary<string, object> o = StoreFiles.ParseObject(text);
                if (o == null || !o.ContainsKey("Name")) throw new InvalidDataException(NotAClientFile);
                int replies = o.ContainsKey("ReplyTemplates") ? Entries(o["ReplyTemplates"]).Count() : 0;
                if (replies > ReplyTemplates.MaxCount)
                    throw new InvalidDataException("This client file has " + replies + " reply templates, and a client can have up to " + ReplyTemplates.MaxCount + ". Delete the ones you don't need, then export the client again.");
                o.Remove("TenantId");
                o.Remove("TenantName");
                o.Remove("LastConnectedUtc");
                p = FromJson(o);
            }
            catch (Exception e)
            {
                if (e is InvalidDataException || !StoreFiles.IsBadContent(e)) throw;
                throw new InvalidDataException(NotAClientFile, e);
            }
            if (p.Name.Length == 0) throw new InvalidDataException("The client file has no client name. Export it again from M365 Offboarder.");
            // Without a pinned tenant, the domain is the only thing the first connect can be checked against.
            if (!Regex.IsMatch(p.TenantDomain ?? "", @"\A[a-z0-9-]+(\.[a-z0-9-]+)+\z", RegexOptions.IgnoreCase))
                throw new InvalidDataException("The client file has no valid tenant domain, for example contoso.com. Add the domain to the client and export it again.");

            Guid id;
            p.Id = Guid.TryParse(p.Id, out id) ? id.ToString("N") : NewId();
            if (Load().Any(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
            {
                p.Id = NewId();
                ReplyTemplates.MakeOwn(p);
            }
            return p;
        }

        private static string NewId() { return Guid.NewGuid().ToString("N"); }

        /// The same id each time that very file is read: another program can have it open for a while, and it may not become one more client at every look.
        private static string CopyId(string file)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFileName(file) + "\n" + TextFile.Read(file))), 0, 16).Replace("-", "").ToLowerInvariant();
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, object> ToJson(ClientProfile p)
        {
            ReplyTemplates.Repair(p);
            Dictionary<string, object> o = new Dictionary<string, object>((IDictionary<string, object>)JsonUtil.Parse(JsonUtil.Serialize(p)));
            o.Remove("Initials");                          // calculated
            o["AutoReplyMessage"] = p.AutoReplyMessage;    // all that the version before the templates knows
            return o;
        }

        /// Missing properties keep the defaults of a new client. Values this version doesn't know fall back to the safe choice.
        private static ClientProfile FromJson(Dictionary<string, object> o)
        {
            object templates = Take(o, "ReplyTemplates"), chosen = Take(o, "DefaultReplyId"), message = Take(o, "AutoReplyMessage");
            ClientProfile p = JsonUtil.Convert<ClientProfile>(o);
            ReadReplies(p, templates, TextOf(chosen), TextOf(message));
            p.Name = (p.Name ?? "").Trim();
            p.TenantDomain = p.TenantDomain == null ? null : p.TenantDomain.Trim();
            p.Accent = (p.Accent ?? "").Trim();
            if (!Regex.IsMatch(p.Accent, @"\A#[0-9A-Fa-f]{6}\z")) p.Accent = new ClientProfile().Accent;
            p.AuthMode = string.Equals(p.AuthMode, "certificate", StringComparison.OrdinalIgnoreCase) ? "certificate" : "interactive";
            p.MobileWipeMode = string.Equals(p.MobileWipeMode, "full", StringComparison.OrdinalIgnoreCase) ? "full" : "accountOnly";
            p.DefaultActions = Copies.DefaultSteps(p).ToList();
            return p;
        }

        private static object Take(Dictionary<string, object> o, string name)
        {
            object value;
            if (o.TryGetValue(name, out value)) o.Remove(name);
            return value;
        }

        /// The templates of a file in any state. message is the only one in files from before the templates. Later files repeat the default's text there, for
        /// the version before, so the list wins; but when the list has lost its default, the message still has the text and says which one it was.
        private static void ReadReplies(ClientProfile p, object stored, string chosen, string message)
        {
            List<ReplyTemplate> list = new List<ReplyTemplate>();
            foreach (object entry in Entries(stored))
            {
                IDictionary<string, object> map = entry as IDictionary<string, object>;
                list.Add(map == null ? new ReplyTemplate { Id = null, Text = TextOf(entry) }
                    : new ReplyTemplate { Id = TextOf(Field(map, "Id")), Name = TextOf(Field(map, "Name")), Text = TextOf(Field(map, "Text")) });
            }
            ReplyTemplate first = string.IsNullOrWhiteSpace(chosen) ? null : list.FirstOrDefault(t => string.Equals(t.Id, chosen, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(message))
            {
                if (first != null) { if (string.IsNullOrWhiteSpace(first.Text)) first.Text = message; }
                else first = list.FirstOrDefault(t => t.Text == message);
            }
            if (first == null && message != null && (list.Count == 0 || !string.IsNullOrWhiteSpace(message)))
            {
                first = new ReplyTemplate { Id = null, Name = ReplyTemplate.DefaultName, Text = message };
                list.Insert(0, first);
            }
            p.ReplyTemplates = list;
            p.DefaultReplyId = null;
            ReplyTemplates.Repair(p, first);
        }

        /// The list, or whatever is there instead of one: a single template, templates by name, or just a text.
        private static IEnumerable<object> Entries(object node)
        {
            IDictionary<string, object> map = node as IDictionary<string, object>;
            if (map != null) return map.ContainsKey("Text") || map.ContainsKey("Name") ? new object[] { map } : (IEnumerable<object>)map.Values;
            IList list = node as IList;
            return list != null ? list.Cast<object>() : node is string ? new[] { node } : new object[0];
        }

        private static object Field(IDictionary<string, object> map, string name) { object value; return map.TryGetValue(name, out value) ? value : null; }

        /// Text of the wrong type (a number, or lines in a list) is still text.
        private static string TextOf(object node)
        {
            if (node == null || node is string) return (string)node;
            IDictionary<string, object> map = node as IDictionary<string, object>;
            IEnumerable parts = map == null ? node as IList : (IEnumerable)map.Values;
            return parts == null ? Convert.ToString(node, CultureInfo.InvariantCulture) : string.Join("\n", parts.Cast<object>().Select(TextOf));
        }
    }

    public class SettingsStore : ISettingsStore
    {
        private readonly string _dir;
        private readonly string _file;
        private AppSettings _guess;                        // what Load gave because the file was in use; null = Load read the file, or there is none

        /// Not Documents: that folder often syncs to OneDrive, and these files can hold new passwords and people's access.
        public static string DefaultOutputRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "M365 Offboarder"); } }

        public SettingsStore(string dataDir) { _dir = dataDir; _file = Path.Combine(dataDir, "settings.json"); }

        public AppSettings Load()
        {
            bool existed = File.Exists(_file);
            AppSettings s = Read();
            bool lost = existed && s == null;
            // Lost settings don't make this a first launch: importing the supplied clients again would duplicate them.
            if (s == null) s = Tidy(new AppSettings { SeedImported = lost });
            _guess = lost && File.Exists(_file) ? new AppSettings { Theme = s.Theme, OutputRoot = s.OutputRoot, LastProfileId = s.LastProfileId, SeedImported = s.SeedImported } : null;
            if (lost && _guess == null)
            {
                try { Save(s); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return s;
        }

        /// If the file was in use when the app started, the settings in it still count: only what was changed since then replaces them.
        public void Save(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            if (_guess != null)
            {
                AppSettings real = Read();
                if (real == null && File.Exists(_file)) throw new IOException("Another program is using the settings file. Try again in a moment.");
                if (real != null)
                {
                    if (settings.Theme == _guess.Theme) settings.Theme = real.Theme;
                    if (settings.OutputRoot == _guess.OutputRoot) settings.OutputRoot = real.OutputRoot;
                    if (settings.LastProfileId == _guess.LastProfileId) settings.LastProfileId = real.LastProfileId;
                    if (settings.SeedImported == _guess.SeedImported) settings.SeedImported = real.SeedImported;
                }
            }
            StoreFiles.Write(_file, settings);
            _guess = null;
        }

        private AppSettings Read()
        {
            return File.Exists(_file) ? StoreFiles.Read(_file, delegate(Dictionary<string, object> o) { return Tidy(JsonUtil.Convert<AppSettings>(o)); }) : null;
        }

        private AppSettings Tidy(AppSettings s)
        {
            string theme = (s.Theme ?? "").Trim().ToLowerInvariant();
            s.Theme = theme == "light" || theme == "dark" ? theme : "system";
            // A separate data folder (--data) keeps its output too, so tests never write to the normal one.
            if (string.IsNullOrWhiteSpace(s.OutputRoot)) s.OutputRoot = IsStandardFolder(_dir) ? DefaultOutputRoot : Path.Combine(_dir, "output");
            return s;
        }

        private static bool IsStandardFolder(string dir)
        {
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "M365Offboarder");
            return string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), standard, StringComparison.OrdinalIgnoreCase);
        }
    }

    public class HistoryStore : IHistoryStore
    {
        private readonly string _dir;
        private readonly List<HistoryEntry> _unsaved = new List<HistoryEntry>();        // recovered, but the folder can't be written

        public HistoryStore(string dataDir) { _dir = Path.Combine(dataDir, "history"); }

        public List<HistoryEntry> Load() { return Load(false); }

        /// Only the runs that started or finished a OneDrive copy, newest first. Quick: the others are looked through, but not converted.
        public List<HistoryEntry> LoadCopies() { return Load(true).Where(e => e.Result.Users.Any(u => u.Copy != null)).ToList(); }

        private List<HistoryEntry> Load(bool copies)
        {
            List<HistoryEntry> all = ReadAll(copies ? CopyMark : null).Select(x => x.Value).ToList();
            lock (_unsaved) all.AddRange(_unsaved);
            return all.GroupBy(x => x.RunId, StringComparer.Ordinal).Select(g => g.First())
                .OrderByDescending(x => x.StartedUtc).ToList();
        }

        /// Works on a copy: the caller still shows the new passwords on the results screen.
        public void Add(HistoryEntry entry)
        {
            IDictionary<string, object> copy = Clean(entry);
            StoreFiles.Write(StoreFiles.PathFor(_dir, (string)copy["RunId"]), copy);
        }

        /// Keeps a run on the disk while it is going. entry has what is known before the first step; it needs a RunId.
        public RunJournal Begin(HistoryEntry entry)
        {
            return new RunJournal(JournalOf(entry.RunId), JsonUtil.Serialize(Clean(entry)));
        }

        /// The other end of Begin. Call it after Add, or when there is nothing to add.
        public void End(RunJournal journal, HistoryEntry entry) { End(journal, entry, true); }

        /// saved: false = Add failed. Then the next start (Recover) puts the run in the history.
        public void End(RunJournal journal, HistoryEntry entry, bool saved)
        {
            object unsaved = null;
            try { if (!saved) unsaved = Clean(entry); }
            catch (Exception) { }                              // never a reason to lose the results on screen: the lines of its steps are still there
            journal.End(StoreFiles.PathFor(_dir, entry.RunId), saved, unsaved);
        }

        private string JournalOf(string runId) { return Path.ChangeExtension(StoreFiles.PathFor(_dir, runId), ".run"); }

        /// Runs that ended together with the app: killed, a power cut, the end of the Windows session. Each becomes a normal, interrupted run in the
        /// history and is returned once, newest first. A run that is still going in another app on the same folder is left alone. A run that ended but couldn't
        /// be saved gets its place in the history too, and is not returned.
        public List<HistoryEntry> Recover()
        {
            List<HistoryEntry> cut = new List<HistoryEntry>();
            if (!Directory.Exists(_dir)) return cut;
            foreach (string file in Directory.GetFiles(_dir, "*.run").Where(f => f.EndsWith(".run", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    string text = StoreFiles.Retry(delegate
                    {
                        // Not possible while an app still has it open for writing
                        using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (StreamReader r = new StreamReader(f, Encoding.UTF8)) return r.ReadToEnd();
                    });
                    bool over = false;
                    HistoryEntry ended = RunJournal.Unsaved(text), e = ended ?? RunJournal.Read(text, out over);
                    if (e == null) { StoreFiles.SetAside(file); continue; }
                    string record = StoreFiles.PathFor(_dir, e.RunId);
                    if (!over && (!File.Exists(record) || ReadOne(record) == null))         // the app can also have ended after it wrote the record
                    {
                        if (File.Exists(record)) continue;                                  // in use, so nobody knows yet whether it is a good one: the next start looks again
                        Fix(e);
                        if (ended == null) cut.Add(e);
                        try { Add(e); }
                        catch (Exception x) { if (!CantWrite(x)) throw; lock (_unsaved) _unsaved.Add(e); continue; }        // shown now, tried again at the next start
                    }
                    StoreFiles.Delete(file);
                }
                catch (Exception x) { if (!CantWrite(x)) throw; }
            }
            return cut.OrderByDescending(e => e.StartedUtc).ToList();
        }

        private static bool CantWrite(Exception e) { return e is IOException || e is UnauthorizedAccessException; }

        /// What goes to the disk: no passwords, and only values that can be read again.
        private static IDictionary<string, object> Clean(HistoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            List<string> passwords = new List<string>();
            if (entry.Result != null && entry.Result.Users != null)
                passwords = entry.Result.Users.Where(u => u != null && !string.IsNullOrEmpty(u.NewPassword)).Select(u => u.NewPassword).ToList();
            IDictionary<string, object> copy = (IDictionary<string, object>)WithoutPasswords(JsonUtil.Parse(JsonUtil.Serialize(entry)), passwords);
            copy["RunId"] = string.IsNullOrWhiteSpace(entry.RunId) ? Guid.NewGuid().ToString("N") : entry.RunId;
            copy["StartedUtc"] = Utc(entry.StartedUtc);
            if (double.IsNaN(entry.DurationSeconds) || double.IsInfinity(entry.DurationSeconds)) copy["DurationSeconds"] = 0;
            return copy;
        }

        public void Delete(string runId)
        {
            foreach (KeyValuePair<string, HistoryEntry> x in ReadAll(JsonUtil.Serialize(runId).Trim('"')))
                if (x.Value.RunId == runId) StoreFiles.Delete(x.Key);
            string file = StoreFiles.PathFor(_dir, runId);
            if (InUse(file)) StoreFiles.Delete(file);          // throws, or it was only for a moment
            lock (_unsaved)
                if (_unsaved.RemoveAll(x => x.RunId == runId) > 0) StoreFiles.Delete(JournalOf(runId));
        }

        private static bool InUse(string file) { return File.Exists(file) && ReadOne(file) == null && File.Exists(file); }        // a damaged one was set aside

        private const string CopyMark = "TargetFolderId";      // every record of a copy has it

        /// mark: only files with this text in them or as their name, null = all. Much quicker, because the others are not converted.
        private List<KeyValuePair<string, HistoryEntry>> ReadAll(string mark)
        {
            List<KeyValuePair<string, HistoryEntry>> all = new List<KeyValuePair<string, HistoryEntry>>();
            List<string> files = StoreFiles.List(_dir);
            if (mark != null) files = files.AsParallel().AsOrdered().Where(f => Path.GetFileNameWithoutExtension(f) == mark || Mentions(f, mark)).ToList();
            foreach (string file in files)
            {
                HistoryEntry e = ReadOne(file);
                if (e != null) all.Add(new KeyValuePair<string, HistoryEntry>(file, e));
            }
            return all;
        }

        private static bool Mentions(string file, string text)
        {
            try { return TextFile.Read(file).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0; }
            catch (Exception e) { if (!CantWrite(e)) throw; return true; }          // in use for a moment: ReadOne waits for it
        }

        private static HistoryEntry ReadOne(string file)
        {
            HistoryEntry e = StoreFiles.Read(file, delegate(Dictionary<string, object> o)
            {
                return o.ContainsKey("RunId") || o.ContainsKey("Result") ? JsonUtil.Convert<HistoryEntry>(o) : null;
            });
            if (e == null) return null;
            if (string.IsNullOrWhiteSpace(e.RunId)) e.RunId = Path.GetFileNameWithoutExtension(file);
            Fix(e);
            return e;
        }

        private static void Fix(HistoryEntry e)
        {
            e.StartedUtc = Utc(e.StartedUtc);
            if (e.Result == null) e.Result = new RunResult();
            if (e.Result.Users == null) e.Result.Users = new List<UserResult>();
            foreach (UserResult u in e.Result.Users)
            {
                u.NewPassword = null;
                if (u.Actions == null) u.Actions = new List<ActionResult>();
                if (u.Copy == null) continue;
                if (u.Copy.Notes == null) u.Copy.Notes = new List<string>();
                if (u.Copy.StartedUtc.HasValue) u.Copy.StartedUtc = Utc(u.Copy.StartedUtc.Value);
                if (u.Copy.CheckedUtc.HasValue) u.Copy.CheckedUtc = Utc(u.Copy.CheckedUtc.Value);
            }
        }

        private static DateTime Utc(DateTime t)
        {
            return t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
        }

        /// Drops every NewPassword property, and blanks a password that ended up in any other text such as an error message.
        private static object WithoutPasswords(object node, List<string> passwords)
        {
            IDictionary<string, object> map = node as IDictionary<string, object>;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object> kv in map)
                    if (!string.Equals(kv.Key, "NewPassword", StringComparison.OrdinalIgnoreCase)) copy[kv.Key] = WithoutPasswords(kv.Value, passwords);
                return copy;
            }
            IList list = node as IList;
            if (list != null) return list.Cast<object>().Select(x => WithoutPasswords(x, passwords)).ToArray();
            string text = node as string;
            if (text != null) foreach (string p in passwords) if (p.Length >= 8) text = text.Replace(p, "[password removed]");
            return text ?? node;
        }
    }
}

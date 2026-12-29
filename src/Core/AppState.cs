using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using M365Offboarder.Controls;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("M365 Offboarder")]
[assembly: AssemblyProduct("M365 Offboarder")]
[assembly: AssemblyDescription("Offboard Microsoft 365 users for any client")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace M365Offboarder.Core
{
    public enum ConnectionState { Disconnected, Connecting, Connected }
    public enum ToastKind { Info, Success, Warning, Error }

    /// Implemented by the shell (Controls/Dialogs). Every call is safe on the UI thread.
    public interface IDialogs
    {
        Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger);
        Task AlertAsync(string title, string body);
    }

    /// The offboarding being prepared. Reset whenever the active client changes.
    public class OffboardDraft : ObservableObject
    {
        private int _step;
        private RunOptions _options = new RunOptions();
        private List<PreflightResult> _preflight;
        private RunResult _result;
        private string _replyTemplateId;

        public ObservableCollection<DirectoryUser> Users { get; private set; }
        public ObservableCollection<int> Actions { get; private set; }
        public Dictionary<string, CopyPlan> Copies { get; private set; }                            // by user Id: what the Review page says about each OneDrive (step 18)
        public Dictionary<string, CopyCheck> CopyChecks { get; private set; }                       // by user Id: the engine's latest answer
        public ObservableCollection<string> NotFound { get; private set; }     // addresses from a pasted or imported list that nobody at the client has, so a leaver isn't forgotten
        public int Step { get { return _step; } set { Set(ref _step, value); } }                    // 0 people, 1 actions, 2 review, 3 run
        public bool HasList { get; set; }                                                          // the list field has text that was not added yet
        public RunOptions Options { get { return _options; } set { Set(ref _options, value); } }    // edits here apply to this run only
        public List<PreflightResult> Preflight { get { return _preflight; } set { Set(ref _preflight, value); } }
        public RunResult Result { get { return _result; } set { Set(ref _result, value); } }
        public string ReplyTemplateId { get { return _replyTemplateId; } set { Set(ref _replyTemplateId, value); } }     // where Options.AutoReplyMessage came from; null = that template was deleted

        public OffboardDraft()
        {
            Users = new ObservableCollection<DirectoryUser>();
            Actions = new ObservableCollection<int>();
            NotFound = new ObservableCollection<string>();
            Copies = new Dictionary<string, CopyPlan>();
            CopyChecks = new Dictionary<string, CopyCheck>();
        }

        public void Reset(ClientProfile p)
        {
            Users.Clear();
            NotFound.Clear();
            Actions.Clear();
            Copies.Clear();
            CopyChecks.Clear();
            ReplyTemplateId = p == null ? null : p.DefaultReplyId;
            if (p != null)
            {
                foreach (int id in Core.Copies.DefaultSteps(p)) Actions.Add(id);
            }
            Options = p == null ? new RunOptions() : RunOptions.FromProfile(p);       // nothing of a deleted client stays behind
            Preflight = null;
            Result = null;
            Step = 0;
        }
    }

    public class AppState : ObservableObject
    {
        public static AppState Current { get; private set; }

        public static string DefaultOutputRoot { get { return Core.SettingsStore.DefaultOutputRoot; } }

        public string DataDir { get; private set; }
        public bool DemoForced { get; private set; }
        public IProfileStore ProfileStore { get; private set; }
        public ISettingsStore SettingsStore { get; private set; }
        public IHistoryStore HistoryStore { get; private set; }
        public AppSettings Settings { get; private set; }
        public ObservableCollection<ClientProfile> Clients { get; private set; }
        public OffboardDraft Draft { get; private set; }
        public IDialogs Dialogs { get; set; }
        public Func<ClientProfile, Task<bool>> SwitchClient { get; set; }      // set by the shell: SetActiveClient, but asks first if that would end a sign-in or lose something

        private ClientProfile _active;
        private ConnectionState _connection;
        private string _status = "";
        private TenantInfo _tenant;
        private bool _running;
        private IEngineClient _engine;
        private string _connectedTo;                           // Id of the client the engine is signed in for
        private HistoryStore _history;
        private RunJournal _journal;                           // keeps the current run on the disk
        private bool _finishing;                               // FinishCopyAsync is on its way
        internal Func<bool, IEngineClient> NewEngine = delegate(bool demo) { return new EngineClient(demo); };

        public ClientProfile ActiveClient { get { return _active; } private set { Set(ref _active, value); } }
        public ConnectionState Connection { get { return _connection; } private set { Set(ref _connection, value); Raise("IsConnected"); } }
        public bool IsConnected { get { return _connection == ConnectionState.Connected; } }
        public string ConnectionStatus { get { return _status; } private set { Set(ref _status, value); } }
        public TenantInfo Tenant { get { return _tenant; } private set { Set(ref _tenant, value); } }
        public bool IsRunning { get { return _running; } private set { Set(ref _running, value); } }
        public IEngineClient Engine { get { return _engine; } }
        public List<HistoryEntry> Unfinished { get; private set; }     // runs that ended together with the app last time, newest first. The window tells the technician
        public bool IsDemo { get { return DemoForced || (ActiveClient != null && ActiveClient.IsDemo); } }

        public event Action<string> NavigateRequested;          // "offboard" | "clients" | "history" | "settings"
        public event Action<ToastKind, string> ToastRequested;
        public event Action HistoryChanged;

        public static AppState Create(string dataDir, bool demo)
        {
            Directory.CreateDirectory(dataDir);
            AppState s = new AppState();
            s.DataDir = dataDir;
            s.DemoForced = demo;
            s.ProfileStore = new ProfileStore(dataDir);
            s.SettingsStore = new SettingsStore(dataDir);
            s.HistoryStore = s._history = new HistoryStore(dataDir);
            s.Settings = s.SettingsStore.Load();
            s.Clients = new ObservableCollection<ClientProfile>();
            s.OpenCopies = new List<OpenCopy>();
            s.Draft = new OffboardDraft();
            Current = s;
            s.SeedOnce();
            s.ReloadClients();
            try { s.Unfinished = s._history.Recover(); }
            catch (Exception) { s.Unfinished = new List<HistoryEntry>(); }         // never a reason not to start
            s.ReadCopies();
            return s;                                          // no active client: only the technician chooses one, also when there is just one
        }

        /// First launch: import every *.json in a "Clients" folder next to the exe, except a client that is already there.
        private void SeedOnce()
        {
            if (Settings.SeedImported) return;
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Clients");
                if (!Directory.Exists(dir)) return;            // started from inside the zip, for example: look again next time
                if (!MarkSeeded()) return;                     // before the import: without the mark, a client that somebody deletes would be back at the next start
                List<ClientProfile> there = ProfileStore.Load();
                foreach (string f in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        ClientProfile p = ProfileStore.Import(f);
                        if (!there.Any(c => string.Equals(c.Name, p.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(c.TenantDomain, p.TenantDomain, StringComparison.OrdinalIgnoreCase)))
                            ProfileStore.Save(p);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private bool MarkSeeded()
        {
            try { Settings.SeedImported = true; SettingsStore.Save(Settings); return true; }
            catch (Exception) { Settings.SeedImported = false; return false; }
        }

        public void ReloadClients() { ReloadClients(null); }

        /// savedId is the client this app has just saved itself; its technician was already asked about passwords that aren't copied.
        private void ReloadClients(string savedId)
        {
            ClientProfile before = ActiveClient;
            List<ClientProfile> loaded = ProfileStore.Load();
            // A file that a virus scanner or backup holds for a moment can't be read, but that client isn't gone.
            foreach (ClientProfile known in Clients.Concat(new[] { before }).Where(c => c != null))
                if (!loaded.Any(c => c.Id == known.Id) && File.Exists(StoreFiles.PathFor(Path.Combine(DataDir, "clients"), known.Id))) loaded.Add(known);
            Clients.Clear();
            foreach (ClientProfile p in loaded.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)) Clients.Add(p);
            if (before == null) return;
            ClientProfile now = Clients.FirstOrDefault(c => c.Id == before.Id);
            bool same = now != null && string.Equals(now.TenantDomain, before.TenantDomain, StringComparison.OrdinalIgnoreCase)
                && (Connection != ConnectionState.Connected || string.Equals(now.TenantId, before.TenantId, StringComparison.OrdinalIgnoreCase));
            if (same) { ActiveClient = now; FollowSharePoint(before); return; }
            // Keep showing the client the run belongs to, also while its results hold new passwords that nobody copied yet.
            if (IsRunning) return;
            if (before.Id != savedId && Views.Steps.RunStep.UncopiedPasswords > 0)
            {
                if (now == null || _engine == null) return;     // a missing file can come back; until then nothing starts without it
                Disconnect();                                   // only the results stay: that sign-in belongs to settings this client doesn't have any more
                Toast(ToastKind.Warning, before.Name + " now has other tenant settings, so you were signed out. Its results stay here so you can copy the new passwords.");
                return;
            }
            // Deleted, or moved to another tenant: never keep a sign-in or chosen people under another client's name.
            bool hadWork = _engine != null || Draft.Users.Count > 0;
            Disconnect();
            ActiveClient = now;                                 // deleted: nobody is active, never the next one in the list
            Raise("IsDemo");
            Draft.Reset(ActiveClient);
            ThemeManager.Apply();
            if (hadWork) Toast(ToastKind.Warning, before.Name + (now == null ? " is no longer in the client list" : " now has other tenant settings") + ", so you were signed out and the selected people were cleared.");
        }

        /// Saves a client. If it is the active one and disconnected or its tenant settings changed, the draft and connection reset.
        public void SaveClient(ClientProfile p)
        {
            if (IsRunning && ActiveClient != null && ActiveClient.Id == p.Id)
                throw new InvalidOperationException("An offboarding is running for " + ActiveClient.Name + ". Save your changes when it has finished.");
            ClientProfile old = Clients.FirstOrDefault(c => c.Id == p.Id);
            bool tenantChanged = old != null && (old.TenantDomain != p.TenantDomain || old.AuthMode != p.AuthMode
                || old.AppClientId != p.AppClientId || old.CertificateThumbprint != p.CertificateThumbprint);
            if (tenantChanged) { p.TenantId = null; p.TenantName = null; p.LastConnectedUtc = null; }
            else if (old != null) { p.TenantId = old.TenantId; p.TenantName = old.TenantName; p.LastConnectedUtc = old.LastConnectedUtc; }   // an editor opened before the first connect must not erase the pin
            ProfileStore.Save(p);
            bool isActive = ActiveClient != null && ActiveClient.Id == p.Id;
            ReloadClients(p.Id);
            if (isActive)
            {
                bool fresh = tenantChanged || Draft.Step == 3 || Finishing;      // these people have already been offboarded
                List<DirectoryUser> picked = fresh ? new List<DirectoryUser>() : Draft.Users.ToList();
                List<string> notFound = fresh ? new List<string>() : Draft.NotFound.ToList();
                if (tenantChanged) Disconnect();
                Draft.Reset(ActiveClient);                             // new defaults, back to the first step
                foreach (DirectoryUser u in picked) Draft.Users.Add(u);   // same tenant: keep the people already chosen
                foreach (string a in notFound) Draft.NotFound.Add(a);
                Raise("ActiveClient");
                ThemeManager.Apply();
            }
        }

        public void DeleteClient(string id)
        {
            if (IsRunning) return;
            bool wasActive = ActiveClient != null && ActiveClient.Id == id;
            if (wasActive) Disconnect();
            ProfileStore.Delete(id);
            if (!Settings.SeedImported) MarkSeeded();          // it may be one of the supplied clients, added by hand: deleted is deleted
            if (wasActive) ActiveClient = null;
            ReloadClients();
            if (wasActive) SetActiveClient(null);
        }

        /// Returns false while a run is in progress. Always ends the previous client's engine process.
        public bool SetActiveClient(ClientProfile p)
        {
            if (IsRunning) return false;
            Disconnect();
            ActiveClient = p;
            Raise("IsDemo");
            Draft.Reset(p);
            ThemeManager.Apply();
            return true;
        }

        /// For a client's own button in the list: makes it the active client, shows the Offboard page and, with connect, signs in the way the Connect
        /// button of the window does, with the same error dialogs. A client that is already active, signed in or running is only shown.
        /// Returns false if the active client stays another one: a run is going, or the technician kept it when asked.
        public async Task<bool> OpenClient(ClientProfile p, bool connect)
        {
            p = p == null ? null : Clients.FirstOrDefault(c => c.Id == p.Id);       // the list's copy can be older
            if (p == null) return false;
            if (ActiveClient == null || ActiveClient.Id != p.Id)
            {
                bool switched = SwitchClient != null ? await SwitchClient(p) : SetActiveClient(p);
                if (!switched) return false;
            }
            Navigate("offboard");
            if (connect && !IsRunning) await ConnectFlow.RunAsync();
            return true;
        }

        /// Throws EngineException / Exception with a readable message. Returns false if the technician declined the module install.
        public async Task<bool> ConnectAsync()
        {
            if (ActiveClient == null || Connection != ConnectionState.Disconnected) return IsConnected;
            ClientProfile client = ToConnect();
            IEngineClient engine = NewEngine(IsDemo);
            _engine = engine;
            Connection = ConnectionState.Connecting;
            ConnectionStatus = "Starting";
            Action<StatusEvent> progress = delegate(StatusEvent e) { if (_engine == engine) ConnectionStatus = e.Message; };
            try
            {
                await engine.StartAsync();
                List<ModuleStatus> missing = (await engine.CheckModulesAsync()).Where(m => !m.Installed).ToList();
                if (missing.Count > 0)
                {
                    bool ok = Dialogs != null && await Dialogs.ConfirmAsync("Install Microsoft's PowerShell modules?",
                        "This app needs " + string.Join(" and ", missing.Select(m => (m.Name + " " + m.InstallVersion).Trim()
                            + (string.IsNullOrEmpty(m.Version) ? "" : " (this computer has " + m.Version + ", which is too " + (m.TooNew ? "new" : "old") + ")")))
                        + ". The download comes from the PowerShell Gallery and is only for your Windows account."
                        + (missing.Any(m => !string.IsNullOrEmpty(m.Version)) ? " The version you have stays installed." : ""), "Install", false);
                    if (!ok) { Abandon(engine); return false; }
                    await engine.InstallModulesAsync(missing.Select(m => m.Name), progress);
                }
                TenantInfo info = await engine.ConnectAsync(client, progress);
                if (_engine != engine) return false;           // cancelled or switched client meanwhile
                engine.Exited += delegate { if (_engine == engine) { Abandon(engine); Toast(ToastKind.Warning, "The connection to Microsoft 365 closed. Connect again to continue."); } };
                Pin(client, info);
                Tenant = info;
                _connectedTo = client.Id;
                Raise("ActiveClient");
                Connection = ConnectionState.Connected;
                ConnectionStatus = info.Account;
                return true;               // missing permissions are announced by the main window and noted on the People step
            }
            catch (Exception)
            {
                bool mine = _engine == engine;
                Abandon(engine);
                if (!mine) return false;
                throw;
            }
        }

        private const string NotSignedIn = "you weren't signed in", NotStarted = "the offboarding didn't start";

        /// The active client with everything its file has now. Other sign-in settings in the file are taken over, but the technician has to see them before
        /// anybody signs in with them: they can lead to another company.
        private ClientProfile ToConnect()
        {
            ClientProfile known = ActiveClient, now = ReadClient(known, NotSignedIn);
            if (now == null) throw InUse(known, NotSignedIn);
            if (SameTenant(known, now)) { Adopt(now); return ActiveClient; }
            if (string.Equals(known.TenantDomain, now.TenantDomain, StringComparison.OrdinalIgnoreCase)) Adopt(now);
            else ReloadClients();                               // people chosen at the other domain go
            throw new InvalidOperationException(ChangedOutside(known, NotSignedIn) + (ActiveClient != null && !SameTenant(ActiveClient, now)      // kept, because its results have new passwords
                ? "Copy the new passwords from the results first, then connect again."
                : "The app uses the changed settings now, with the domain " + now.TenantDomain + ". Check them under Clients, then connect again."));
        }

        /// Writes the tenant lock and the date into the client's file, and nothing else: what was changed there outside this app stays.
        /// This window only follows when that worked, so a client without a lock in its file never looks locked here.
        private void Pin(ClientProfile client, TenantInfo info)
        {
            bool pinned = !string.IsNullOrEmpty(client.TenantId);      // the engine has checked it; then a file that is in use only costs the date
            ClientProfile now = ReadClient(client, NotSignedIn);
            if (now == null && pinned) { ActiveClient.LastConnectedUtc = DateTime.UtcNow; return; }
            if (now == null) throw InUse(client, NotSignedIn);
            bool here = string.IsNullOrEmpty(now.TenantId) || string.Equals(now.TenantId, info.TenantId, StringComparison.OrdinalIgnoreCase);
            if (!here || !SameTenant(client, now)) throw new InvalidOperationException(ChangedOutside(client, NotSignedIn) + "Connect again to see what is different.");
            now.TenantId = info.TenantId;
            now.TenantName = info.TenantName;
            now.LastConnectedUtc = DateTime.UtcNow;
            try { ProfileStore.Save(now); }
            catch (Exception e)
            {
                if (!pinned) throw new InvalidOperationException("The tenant of " + now.Name + " couldn't be saved, so " + NotSignedIn + ". " + e.Message + " Try again in a moment.", e);
            }
            Adopt(now);
        }

        /// The last look at the file before a run: its settings can have been changed since the sign-in.
        private void CheckFile()
        {
            ClientProfile now = ReadClient(ActiveClient, NotStarted);
            if (now == null) throw InUse(ActiveClient, NotStarted);
            if (SameTenant(ActiveClient, now))
            {
                if (!Draft.Actions.Contains(Copies.Step) || Archive(now.SharePoint) == Archive(Draft.Options.SharePoint)) return;
                Adopt(now);
                FollowSharePoint(now);                          // also when this window has the new address already, but the offboarding on screen doesn't
                throw new InvalidOperationException("The archive for OneDrives of " + now.Name + " was changed outside this app, so " + NotStarted + ". The app uses the changed setting now.");
            }
            Disconnect();
            throw new InvalidOperationException(ChangedOutside(ActiveClient, NotStarted) + "Connect again first.");
        }

        /// Puts the client as its file has it into this window. The object in the list stays when only the sign-in is new: another one would sort the rows
        /// of the Clients page again, under a click that is on its way.
        private void Adopt(ClientProfile now)
        {
            ClientProfile was = ActiveClient, listed = Clients.FirstOrDefault(c => c.Id == now.Id);
            if (listed != null)
            {
                listed.TenantId = now.TenantId;
                listed.TenantName = now.TenantName;
                listed.LastConnectedUtc = now.LastConnectedUtc;
                if (JsonUtil.Fingerprint(listed) != JsonUtil.Fingerprint(now)) Clients[Clients.IndexOf(listed)] = now; else now = listed;
            }
            else Clients.Add(now);
            if (was == now) return;
            // An offboarding that still has the client's own settings follows them, a forward address for example. What was set for this run stays.
            bool untouched = Draft.Result == null && JsonUtil.Fingerprint(Draft.Options) == JsonUtil.Fingerprint(RunOptions.FromProfile(was)) && Draft.Actions.SequenceEqual(DefaultSteps(was));
            ActiveClient = now;
            Raise("IsDemo");
            FollowSharePoint(was);
            if (!untouched) return;
            Draft.Actions.Clear();
            foreach (int id in DefaultSteps(now)) Draft.Actions.Add(id);
            Draft.ReplyTemplateId = now.DefaultReplyId;
            Draft.Options = RunOptions.FromProfile(now);
            Draft.Preflight = null;
        }

        private static IEnumerable<int> DefaultSteps(ClientProfile p) { return Copies.DefaultSteps(p); }

        private static string Archive(SharePointSettings s) { return s == null || s.CopyLibraryUrl == null ? "" : s.CopyLibraryUrl.Trim(); }

        /// The addresses in SharePoint are settings of the client, never of one run. When they changed, the offboarding on screen has to be reviewed again.
        /// The upload of the status file starts ticked when the client has just got it. Before that, what was chosen for this run stays.
        /// Without an archive there is no step 18, and that is said: the steps that take licenses would no longer wait for a copy.
        private void FollowSharePoint(ClientProfile was)
        {
            if (IsRunning || Draft.Result != null) return;
            SharePointSettings mine = Draft.Options.SharePoint ?? new SharePointSettings(), next = ActiveClient.SharePoint == null ? new SharePointSettings() : ActiveClient.SharePoint.Copy();
            bool had = was != null && was.SharePoint != null && was.SharePoint.Enabled;
            next.Enabled = next.Enabled && (mine.Enabled || !had);
            if (JsonUtil.Fingerprint(next) == JsonUtil.Fingerprint(mine)) return;
            Draft.Options.SharePoint = next;
            Draft.Raise("SharePoint");
            if (Archive(mine) == Archive(next)) { Draft.Preflight = null; return; }
            Draft.CopyChecks.Clear();
            bool finishing = Finishing, dropped = !Copies.Has(ActiveClient) && Draft.Actions.Remove(Copies.Step);
            Draft.Preflight = null;
            if (!dropped) return;
            if (finishing) Draft.Reset(ActiveClient);
            Toast(ToastKind.Warning, ActiveClient.Name + " has no archive for OneDrives any more, so " + (finishing ? "the check of the copy was closed. The licenses have to stay until the copy is checked."
                : "that step was taken out. The licenses don't wait for a copy now, so look at the steps again."));
        }

        /// Is the offboarding on screen only the check of a copy that an earlier run started?
        private bool Finishing { get { return Draft.Copies.Values.Any(c => c != null && c.Earlier != null); } }

        /// Would both lead to the same tenant, in the same way? A client that has no lock yet fits any.
        private static bool SameTenant(ClientProfile a, ClientProfile b)
        {
            return Views.ClientRules.SameSignIn(a, b) && a.IsDemo == b.IsDemo
                && (string.IsNullOrEmpty(a.TenantId) || string.IsNullOrEmpty(b.TenantId) || string.Equals(a.TenantId, b.TenantId, StringComparison.OrdinalIgnoreCase));
        }

        private static string ChangedOutside(ClientProfile p, string so) { return "The sign-in settings of " + p.Name + " were changed outside this app, so " + so + ". "; }

        private void Abandon(IEngineClient engine)
        {
            if (_engine == engine) { _engine = null; _connectedTo = null; Tenant = null; Connection = ConnectionState.Disconnected; ConnectionStatus = ""; }
            engine.Dispose();
        }

        public void Disconnect()
        {
            if (_engine != null && !IsRunning) Abandon(_engine);
        }

        /// Last resort when a step hangs: ends the engine during a run. The run then fails as interrupted and History keeps what is known.
        public void AbortRun()
        {
            if (_engine != null && IsRunning) Abandon(_engine);
        }

        /// Step 18 in a client without an archive never reaches the engine.
        private List<int> StepsToRun { get { return Draft.Actions.Where(id => id != Copies.Step || Copies.Has(ActiveClient)).ToList(); } }

        /// Why the offboarding on screen can't start because of an earlier OneDrive copy (Copies.LicensesWait), or null.
        public string LicensesWait
        {
            get { return ActiveClient == null ? null : Copies.LicensesWait(OpenCopies, Tenant == null ? ActiveClient.TenantId : Tenant.TenantId, ActiveClient.Id, Draft.Users, Draft.Copies, StepsToRun); }
        }

        /// Runs the current draft and records it in history. UserResult.NewPassword is only ever in the returned object.
        public async Task<RunResult> RunDraftAsync(Action<RunEvent> progress)
        {
            if (!IsConnected || IsRunning) throw new InvalidOperationException("Connect to the client first.");
            // The client on screen must be the one that is signed in. The engine checks the same again before it starts.
            if (ActiveClient == null || ActiveClient.Id != _connectedTo || !string.Equals(ActiveClient.TenantId, Tenant.TenantId, StringComparison.OrdinalIgnoreCase))
            {
                Disconnect();
                throw new InvalidOperationException("The sign-in does not belong to the client on screen, so nothing was changed. Connect again.");
            }
            CheckFile();
            List<int> steps = StepsToRun;
            bool copying = steps.Contains(Copies.Step);
            string problem = copying ? Copies.FirstProblem(Draft.Users, Draft.Copies, Draft.CopyChecks) : null;
            if (problem == null) { ReadCopies(); problem = LicensesWait; }      // another window of the app can have started or finished a copy
            if (problem != null) throw new InvalidOperationException(problem);
            DateTime start = DateTime.UtcNow;
            RunRequest req = new RunRequest
            {
                RunId = Guid.NewGuid().ToString("N"), ProfileId = ActiveClient.Id, ExpectedTenantId = ActiveClient.TenantId,
                Users = Draft.Users.ToList(), NotFound = Draft.NotFound.ToList(), Options = Draft.Options,
                Actions = ActionCatalog.OrderFor(steps),
                Copies = copying ? Draft.Users.Select(u => Draft.Copies[u.Id]).ToList() : new List<CopyPlan>(),
                OutputFolder = RunWords.Folder(Settings.OutputRoot, IsDemo, ActiveClient.Name, DateTime.Now)
            };
            HistoryEntry entry = new HistoryEntry
            {
                RunId = req.RunId, StartedUtc = start, ProfileId = ActiveClient.Id, ClientName = ActiveClient.Name, TenantDomain = ActiveClient.TenantDomain, TenantId = Tenant.TenantId,
                Operator = Tenant.Account, Technician = Environment.UserName + " on " + Environment.MachineName, Demo = IsDemo, OutputFolder = req.OutputFolder
            };
            InterruptedRun sofar = new InterruptedRun(req);
            entry.Result = sofar.Result;
            RunJournal journal = _journal = _history.Begin(entry);
            bool saved = true;
            IsRunning = true;
            try
            {
                Directory.CreateDirectory(req.OutputFolder);
                // The run is on record before its first step. A slow disk gets a second, then the run goes ahead and the journal catches up.
                if (!journal.Wait(1000) && journal.Error != null)
                    Toast(ToastKind.Warning, "This run can't be written down while it is going, so keep the app open until it is done. " + journal.Error);
                RunResult result = await _engine.RunAsync(req, delegate(RunEvent e)
                {
                    ActionResult step = sofar.Track(e);
                    if (step != null) journal.Add(e.UserId, step, e.State == "running");
                    else if (e != null && e.Kind == "copy" && e.Copy != null) journal.Add(e.UserId, e.Copy);
                    if (progress != null) progress(e);
                });
                Draft.Result = result;
                saved = Record(entry, result);
                return result;
            }
            catch (Exception)
            {
                if (sofar.Started) saved = Record(entry, sofar.Result);      // something may have been changed: keep what is known
                throw;
            }
            finally { IsRunning = false; _journal = null; _history.End(journal, entry, saved); }
        }

        /// Windows may end the app at any moment: makes sure that every step of the current run so far is on the disk. The next start puts the run in
        /// History as interrupted, unless it finishes here after all. Does nothing when no run is going.
        public void KeepRunInHistory()
        {
            if (_journal != null) _journal.Wait(2000);
        }

        /// The OneDrive copies that still have to be checked (Copies.Open), newest first. Read again with every change of History, before HistoryChanged.
        public List<OpenCopy> OpenCopies { get { return _open; } private set { Set(ref _open, value); } }
        private List<OpenCopy> _open;

        /// "Check the copy and finish": makes the copy's client active, signs in if needed, finds the person again by their Id and opens the Review page
        /// with Copies.FinishSteps and the earlier record. Nothing runs before the technician starts it there.
        /// true = the Review page is open. false = the technician said no to a question or ended the sign-in, or this is already on its way: nothing more to
        /// say. Everything else throws an exception with a sentence for the screen. It asks by itself, once, before it clears anything or signs in.
        /// The copy doesn't have to be in History: a run that couldn't be saved is good enough, and what its Entry doesn't say is unknown.
        public async Task<bool> FinishCopyAsync(OpenCopy copy)
        {
            if (_finishing) return false;
            _finishing = true;
            try { return await FinishCopy(Latest(copy)); }
            finally { _finishing = false; }
        }

        private async Task<bool> FinishCopy(OpenCopy copy)
        {
            string who = string.IsNullOrEmpty(copy.User.DisplayName) ? copy.User.Upn : copy.User.DisplayName;
            if (IsRunning) throw new InvalidOperationException("An offboarding is running for " + ActiveClient.Name + ". Check this copy when it has finished.");
            if (string.IsNullOrEmpty(copy.User.UserId)) throw new InvalidOperationException("The record of this run doesn't say which account it was, so the app can't check the copy. " + ByHand);
            ClientProfile client = Copies.ClientOf(copy.Entry, Clients, DemoForced);
            if (client == null) throw new InvalidOperationException((string.IsNullOrEmpty(copy.Entry.ClientName) ? "The client of this copy" : copy.Entry.ClientName) + " is no longer in the client list, so the app can't check this copy. " + ByHand);
            CheckCopyClient(copy, client, client.TenantId);

            if (ActiveClient == null || ActiveClient.Id != client.Id) { if (!await OpenClient(client, false)) return false; }       // SwitchClient asks
            else
            {
                if (Connection == ConnectionState.Connecting) throw new InvalidOperationException("The sign-in to " + client.Name + " is still in progress. Finish it, then try again.");
                if (!await MayStartOver(who)) return false;
                Navigate("offboard");
            }
            string before = DraftNow();
            if (!IsConnected && !await ConnectFlow.RunAsync()) return false;            // it has explained what went wrong
            if (ActiveClient == null || ActiveClient.Id != client.Id || !IsConnected) return false;
            CheckCopyClient(copy, ActiveClient, Tenant.TenantId);

            IEngineClient engine = _engine;
            DirectoryUser person;
            try { person = await FindAgain(engine, copy.User, who); }
            catch (Exception) { if (_engine != engine) return false; throw; }          // signed out or switched client meanwhile
            if (_engine != engine) return false;
            if (IsRunning || DraftNow() != before) throw new InvalidOperationException("The offboarding on screen was changed meanwhile, so it was left alone. Try again when you are done with it.");

            CopyRecord earlier = JsonUtil.Deserialize<CopyRecord>(JsonUtil.Serialize(copy.Copy));
            Draft.Reset(ActiveClient);
            Draft.Actions.Clear();
            foreach (int id in Copies.FinishSteps(copy.User)) Draft.Actions.Add(id);
            Draft.Copies[person.Id] = new CopyPlan { UserId = person.Id, FolderName = earlier.FolderName, Earlier = earlier };
            Draft.Users.Add(person);
            Draft.Step = 2;
            Navigate("offboard");
            if (!Copies.IsIn(earlier.FolderUrl, ActiveClient.SharePoint.CopyLibraryUrl))
                Toast(ToastKind.Info, "This copy is in the archive that " + ActiveClient.Name + " used before. It is checked and finished there, not in the new one.");
            return true;
        }

        private const string ByHand = "Compare the OneDrive with the folder in the archive yourself before anybody removes the licenses.";

        /// Is this still the client the copy was made for? tenantId = where the client leads to, empty if nobody has signed in since it was changed.
        private static void CheckCopyClient(OpenCopy copy, ClientProfile client, string tenantId)
        {
            HistoryEntry run = copy.Entry;
            bool other = !string.IsNullOrEmpty(run.TenantId) ? !string.IsNullOrEmpty(tenantId) && !string.Equals(run.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)
                : !string.IsNullOrEmpty(run.TenantDomain) && !string.Equals(run.TenantDomain, client.TenantDomain, StringComparison.OrdinalIgnoreCase);
            if (other) throw new InvalidOperationException(client.Name + " leads to another Microsoft 365 tenant than when this copy was started"
                + (string.IsNullOrEmpty(run.TenantDomain) ? "" : " (" + run.TenantDomain + ")") + ", so the app can't check it. " + ByHand);
            if (!Copies.Has(client)) throw new InvalidOperationException(client.Name + " has no archive for OneDrives any more, so the app can't check this copy. Enter the address of the library under Clients, then try again.");
        }

        /// The person at the client who is signed in now, known by the object Id: the old address can belong to somebody else.
        private static async Task<DirectoryUser> FindAgain(IEngineClient engine, UserResult was, string who)
        {
            Func<IEnumerable<DirectoryUser>, DirectoryUser> same = delegate(IEnumerable<DirectoryUser> list) { return (list ?? new DirectoryUser[0]).FirstOrDefault(u => u != null && string.Equals(u.Id, was.UserId, StringComparison.OrdinalIgnoreCase)); };
            ResolveResult byAddress = await engine.ResolveUsersAsync(new[] { was.Upn, was.UserId }.Where(x => !string.IsNullOrEmpty(x)));
            List<DirectoryUser> found = byAddress == null || byAddress.Found == null ? new List<DirectoryUser>() : byAddress.Found;
            DirectoryUser person = same(found);
            if (person == null && !string.IsNullOrEmpty(was.DisplayName)) person = same(await engine.SearchUsersAsync(was.DisplayName));      // the address is another one now
            if (person != null) return person;
            throw new InvalidOperationException(who + " was not found any more" + (found.Count > 0 ? ", and " + was.Upn + " belongs to somebody else now" : "")
                + ", so the app can't check this copy. If the account was deleted, Microsoft deletes the OneDrive too after a while. " + ByHand);
        }

        /// For the client that is active already. SwitchClient asks when it is another one.
        private async Task<bool> MayStartOver(string who)
        {
            string title = "Check the OneDrive copy of " + who + "?";
            if (Views.Steps.RunStep.UncopiedPasswords > 0) return await Views.ClientEditor.AskAboutPasswordsAsync(title, "Checking the copy", "The run stays in History, without passwords.", "Check anyway");
            Views.Steps.RunSession run = Views.Steps.RunSession.Current;
            bool ran = Draft.Step == 3 && run != null && (run.Stage == Views.Steps.RunSession.Phase.Finished || run.Stage == Views.Steps.RunSession.Phase.Interrupted);
            if (ran || Draft.Result != null || Finishing) return true;      // a run is in History, and another copy can be opened again
            string loses = Views.ClientRules.DraftLoss(this, false);
            return loses == null || (Dialogs != null && await Dialogs.ConfirmAsync(title, loses, "Check the copy", false));
        }

        /// To see whether the technician went on with something else while the app was signing in.
        private string DraftNow() { return Draft.Step + "|" + (Draft.Result == null ? "" : Draft.Result.RunId) + "|" + string.Join("|", Draft.Users.Select(u => u.Id)); }

        /// What History knows about this copy by now, or the copy itself.
        private OpenCopy Latest(OpenCopy copy)
        {
            OpenCopy now = OpenCopies.FirstOrDefault(c => c.Copy.Key == copy.Copy.Key);
            return now != null && copy.Entry.StartedUtc != default(DateTime) && now.Entry.StartedUtc > copy.Entry.StartedUtc ? now : copy;      // no date: a run that isn't in History
        }

        /// Never throws: a history file that can't be written must not make a finished run look like a crash. Returns whether it is in History.
        private bool Record(HistoryEntry entry, RunResult result)
        {
            bool saved = false;
            try
            {
                entry.Result = result;
                entry.DurationSeconds = (DateTime.UtcNow - entry.StartedUtc).TotalSeconds;
                HistoryStore.Add(entry);
                saved = true;
                HistoryHasChanged();
            }
            catch (Exception ex) { if (!saved) Toast(ToastKind.Warning, "This run could not be saved in History: " + ex.Message + " The app tries it again at the next start."); }
            return saved;
        }

        /// Removes a run from History. Throws when its file can't be deleted.
        public void DeleteRun(string runId)
        {
            HistoryStore.Delete(runId);
            HistoryHasChanged();
        }

        private void HistoryHasChanged()
        {
            ReadCopies();
            Action h = HistoryChanged; if (h != null) h();
        }

        /// Never throws: what is known so far stays.
        private void ReadCopies()
        {
            try { OpenCopies = Copies.Open(_history.LoadCopies()); }
            catch (Exception) { }
        }

        // ---- automatic replies of the active client. Unlike SaveClient these leave the offboarding alone: people, steps, settings, page and sign-in stay.
        // When it worked, ActiveClient is a new object for the same client and is raised once. When not, they throw an InvalidOperationException with a
        // sentence for the screen, and nothing was saved.

        /// id null = a new template, otherwise that one gets this name and text. Returns the saved one from ActiveClient.ReplyTemplates.
        public ReplyTemplate SaveReplyTemplate(string id, string name, string text)
        {
            ReplyTemplate saved = null;
            ChangeReplies(delegate(ClientProfile p) { saved = ReplyTemplates.Save(p, id, name, text); });
            return saved;
        }

        /// The message of the offboarding stays, also when it came from this template. Draft.ReplyTemplateId is null then.
        public void DeleteReplyTemplate(string id) { ChangeReplies(delegate(ClientProfile p) { ReplyTemplates.Delete(p, id); }); }

        /// The one the next offboarding starts with. The current one keeps its message.
        public void SetDefaultReplyTemplate(string id) { ChangeReplies(delegate(ClientProfile p) { ReplyTemplates.SetDefault(p, id); }); }

        private void ChangeReplies(Action<ClientProfile> change)
        {
            ClientProfile known = ActiveClient;
            if (known == null) throw new InvalidOperationException("Choose a client first.");
            if (IsRunning) throw new InvalidOperationException("An offboarding is running for " + known.Name + ". Save your changes when it has finished.");
            ClientProfile p;
            try
            {
                p = FromFile(known);
                change(p);
                ProfileStore.Save(p);
            }
            catch (IOException e) { throw new InvalidOperationException("The template couldn't be saved. " + e.Message, e); }
            catch (UnauthorizedAccessException e) { throw new InvalidOperationException("The template couldn't be saved. " + e.Message, e); }
            ClientProfile listed = Clients.FirstOrDefault(c => c.Id == p.Id);
            if (listed != null) Clients[Clients.IndexOf(listed)] = p;
            if (p.FindReply(Draft.ReplyTemplateId) == null) Draft.ReplyTemplateId = null;
            ActiveClient = p;
            FollowSharePoint(known);
        }

        /// The client as its file has it now. Refuses when that is no longer the same client: another client's file must never get these texts.
        private ClientProfile FromFile(ClientProfile known)
        {
            ClientProfile p = ReadClient(known, "nothing was saved");
            if (p == null) throw InUse(known, "nothing was saved");
            bool same = p.Name == known.Name && Views.ClientRules.SameSignIn(p, known)
                && (string.IsNullOrEmpty(known.TenantId) || string.Equals(p.TenantId, known.TenantId, StringComparison.OrdinalIgnoreCase));
            if (!same) throw new InvalidOperationException("The file of " + known.Name + " was changed outside this app, so nothing was saved. Open " + known.Name + " under Clients, check it and save it, then try again.");
            return p;
        }

        /// What the file of this client has now, or null when another program holds it. so = what a missing file means, for the sentence on the screen.
        private ClientProfile ReadClient(ClientProfile known, string so)
        {
            ClientProfile p = ProfileStore.Load().FirstOrDefault(c => c.Id == known.Id);
            if (p == null && File.Exists(StoreFiles.PathFor(Path.Combine(DataDir, "clients"), known.Id))) return null;
            if (p == null) throw new InvalidOperationException("The file of " + known.Name + " is missing, so " + so + ". " + (Clients.Any(c => c.Id == known.Id)
                ? "Open " + known.Name + " under Clients, check it and save it, then try again." : "It is no longer in the client list. Add it again under Clients."));
            if (string.IsNullOrEmpty(p.TenantId)) { p.TenantId = known.TenantId; p.TenantName = known.TenantName; }     // the sign-in stays checked
            return p;
        }

        private static InvalidOperationException InUse(ClientProfile p, string so) { return new InvalidOperationException("Another program is using the file of " + p.Name + ", so " + so + ". Try again in a moment."); }

        public void SaveSettings() { SettingsStore.Save(Settings); ThemeManager.Apply(); }
        public void Navigate(string page) { Action<string> h = NavigateRequested; if (h != null) h(page); }
        public void Toast(ToastKind kind, string text) { Action<ToastKind, string> h = ToastRequested; if (h != null) h(kind, text); }
    }
}

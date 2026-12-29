using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace M365Offboarder.Core
{
    public class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
        public void Raise(string name)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    // ---------------------------------------------------------------- actions

    public class ActionDef
    {
        public int Id { get; set; }              // same numbers as script v3 (1-16)
        public string Title { get; set; }
        public string Description { get; set; }
        public string Group { get; set; }        // "Account", "Access", "Mailbox", "Handover", "SharePoint", "Finish"
        public string Glyph { get; set; }        // icon font character
        public bool Destructive { get; set; }    // cannot be undone from the snapshot
        public string CsvColumn { get; set; }    // v3 status CSV column
    }

    public static class ActionCatalog
    {
        public static readonly int[] ExecutionOrder = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 15, 16, 18, 13, 14 };      // 17 is "all of them" in script v3

        /// These steps in the order the engine does them ($OffRunOrder). With the OneDrive copy, sign-out comes before it and the licenses go last.
        public static List<int> OrderFor(IEnumerable<int> steps)
        {
            HashSet<int> chosen = new HashSet<int>(steps ?? new int[0]);
            int[] order = chosen.Contains(18) ? new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 15, 16, 14, 18, 13 } : ExecutionOrder;
            return order.Where(chosen.Contains).ToList();
        }

        public static readonly string[] Groups = { "Account", "Access", "Mailbox", "Handover", "SharePoint", "Finish" };

        public static readonly List<ActionDef> All = new List<ActionDef>
        {
            A(1,  "Account",  "\uE8F8", false, "Block sign-in",               "Disables the account so nobody can sign in with it.", "Disable User"),
            A(2,  "Account",  "\uE8D7", true,  "Reset password",              "Sets a random 16-character password. You see it once, on the results screen.", "Reset Password To Random"),
            A(3,  "Account",  "\uE731", false, "Set office name",             "Replaces the office field, for example with \"Former employee\".", "Reset OfficeName"),
            A(4,  "Account",  "\uE717", false, "Remove mobile number",        "Clears the mobile number in the directory.", "Remove Mobile Number"),
            A(5,  "Access",   "\uE716", false, "Remove from groups",          "Removes group and team memberships and ownerships.", "Remove Group Memberships"),
            A(6,  "Access",   "\uE7EF", false, "Remove admin roles",          "Takes away the admin roles the person holds now.", "Remove Admin Roles"),
            A(7,  "Access",   "\uE71D", false, "Remove app assignments",      "Removes enterprise apps assigned directly to the person.", "Remove AppRole Assignments"),
            A(8,  "Mailbox",  "\uED1A", false, "Hide from address list",      "Coworkers no longer see the person in Outlook's address book.", "Hide From Address List"),
            A(9,  "Mailbox",  "\uE8EC", false, "Remove email aliases",        "Mail sent to the extra addresses will bounce. The main address stays, and so does the onmicrosoft.com one.", "Remove Email Alias"),
            A(10, "Mailbox",  "\uE8EA", true,  "Wipe mobile devices",         "Wipes phones and tablets connected to the mailbox.", "Wiping Mobile Device"),
            A(11, "Mailbox",  "\uE71C", true,  "Delete inbox rules",          "Removes every rule, including hidden forwarding rules.", "Delete Inbox Rule"),
            A(12, "Mailbox",  "\uE715", false, "Convert to shared mailbox",   "Keeps the mail without needing a license (up to 50 GB).", "ConvertToSharedMailbox"),
            A(15, "Handover", "\uE89C", false, "Forward email",               "Sends new mail to another address.", "Forward Emails"),
            A(16, "Handover", "\uE97A", false, "Set automatic reply",         "Tells internal and external senders that the person has left.", "Auto Reply"),
            A(18, "SharePoint", "\uE753", false, "Copy OneDrive to SharePoint", "Copies everything in the person's OneDrive to the archive. The OneDrive itself stays as it is.", null),
            A(13, "Finish",   "\uE8C7", true,  "Remove licenses",             "Frees up every license assigned to the person.", "Remove License"),
            A(14, "Finish",   "\uF3B1", false, "Sign out everywhere",         "Ends all active sessions.", "SignOut From All Sessions")
        };

        /// Not a step of the engine: after a run it uploads each person's status file. The Steps page lists it next to the OneDrive copy. It is Options.SharePoint.Enabled and never in Actions.
        public static readonly ActionDef Upload = A(19, "SharePoint", "\uE898", false, "Upload status file to SharePoint", "After the run, uploads a spreadsheet for each person that shows what was done. Passwords are never uploaded.", null);

        public static ActionDef Get(int id) { return All.First(a => a.Id == id); }

        private static ActionDef A(int id, string group, string glyph, bool destructive, string title, string desc, string csv)
        {
            return new ActionDef { Id = id, Group = group, Glyph = glyph, Destructive = destructive, Title = title, Description = desc, CsvColumn = csv };
        }
    }

    // ---------------------------------------------------------------- client profiles

    public class SharePointSettings
    {
        public bool Enabled { get; set; }
        public string SiteUrl { get; set; }
        public string Library { get; set; }
        public string CopyLibraryUrl { get; set; }         // the library that leavers' OneDrives are copied to, as the browser shows it. Empty = this client has no such step

        public SharePointSettings Copy() { return new SharePointSettings { Enabled = Enabled, SiteUrl = SiteUrl, Library = Library, CopyLibraryUrl = CopyLibraryUrl }; }
    }

    /// A saved text for the automatic reply. It belongs to one client and exists only in that client's file. The rules are in ReplyTemplates.cs.
    public class ReplyTemplate
    {
        public const string DefaultName = "Default Auto Reply";
        public const int MaxName = 60;

        public string Id { get; set; }                     // guid "N"
        public string Name { get; set; }
        public string Text { get; set; }                   // plain text, {ForwardTo} {Company} {Name}

        public ReplyTemplate() { Id = NewId(); Name = ""; Text = ""; }
        public static string NewId() { return Guid.NewGuid().ToString("N"); }
    }

    public class ClientProfile
    {
        public string Id { get; set; }                     // guid "N"
        public string Name { get; set; }
        public string Accent { get; set; }                 // "#RRGGBB"
        public string TenantDomain { get; set; }           // any verified domain
        public string TenantId { get; set; }               // pinned after the first successful connect
        public string TenantName { get; set; }             // learned on connect
        public DateTime? LastConnectedUtc { get; set; }    // set on every connect, null = never (see LastConnected)
        public string AuthMode { get; set; }               // "interactive" | "certificate"
        public string AppClientId { get; set; }
        public string CertificateThumbprint { get; set; }
        public string ForwardTo { get; set; }
        public bool KeepCopyWhenForwarding { get; set; }
        public List<ReplyTemplate> ReplyTemplates { get; set; }    // this client's own, at least one
        public string DefaultReplyId { get; set; }                 // the one a new offboarding starts with
        public string OfficeValue { get; set; }
        public string MobileWipeMode { get; set; }         // "accountOnly" | "full"
        public List<int> DefaultActions { get; set; }
        public SharePointSettings SharePoint { get; set; }
        public bool SavePasswordFile { get; set; }
        public string Notes { get; set; }
        public bool IsDemo { get; set; }

        public ClientProfile()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "";
            Accent = "#0F7C8A";
            AuthMode = "interactive";
            KeepCopyWhenForwarding = true;
            OfficeValue = "";                          // every client has its own word for it, so the step is off until somebody enters one
            MobileWipeMode = "accountOnly";
            DefaultActions = ActionCatalog.ExecutionOrder.Where(a => a != 3 && a != 18).ToList();
            SharePoint = new SharePointSettings();
            AutoReplyMessage = "Thank you for your message. {Name} is no longer with {Company}.\nIf you need help, please email {ForwardTo} and we will get back to you.";
        }

        /// The template with this id, or null.
        public ReplyTemplate FindReply(string id)
        {
            return ReplyTemplates == null || string.IsNullOrEmpty(id) ? null : ReplyTemplates.FirstOrDefault(t => t != null && string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// The text of the default template, for code that knows only one message. Not a value of its own: setting it changes that template.
        /// Left out of the JSON, or reading it back could write it into the wrong template. ProfileStore adds it to the files, for the previous version.
        [ScriptIgnore]
        public string AutoReplyMessage
        {
            get { ReplyTemplate t = DefaultReply(); return t == null ? null : t.Text; }
            set
            {
                ReplyTemplate t = DefaultReply();
                if (t == null) { t = new ReplyTemplate { Name = ReplyTemplate.DefaultName }; ReplyTemplates = new List<ReplyTemplate> { t }; }
                DefaultReplyId = t.Id;
                t.Text = value;
            }
        }

        private ReplyTemplate DefaultReply()
        {
            return FindReply(DefaultReplyId) ?? (ReplyTemplates == null ? null : ReplyTemplates.FirstOrDefault(t => t != null));
        }

        public string Initials
        {
            get
            {
                string[] w = (Name ?? "").Split(new[] { ' ', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0) return "?";
                return w.Length == 1 ? w[0].Substring(0, Math.Min(2, w[0].Length)).ToUpperInvariant()
                                     : ("" + w[0][0] + w[1][0]).ToUpperInvariant();
            }
        }
    }

    // ---------------------------------------------------------------- engine payloads

    public class ModuleStatus
    {
        public string Name { get; set; }
        public bool Installed { get; set; }
        public string Version { get; set; }          // the one in use, or if Installed is false the newest one that can't be used
        public string MinimumVersion { get; set; }
        public string MaximumVersion { get; set; }
        public string InstallVersion { get; set; }

        /// The PC has it, but in a version that is newer than the ones this app works with.
        public bool TooNew
        {
            get
            {
                Version have, max;
                return !Installed && System.Version.TryParse(Version ?? "", out have) && System.Version.TryParse(MaximumVersion ?? "", out max) && have > max;
            }
        }
    }

    public class TenantInfo
    {
        public string TenantId { get; set; }
        public string TenantName { get; set; }
        public string InitialDomain { get; set; }
        public List<string> VerifiedDomains { get; set; }
        public string Account { get; set; }
        public List<string> MissingPermissions { get; set; }
    }

    public class DirectoryUser
    {
        public string Id { get; set; }
        public string Upn { get; set; }
        public string DisplayName { get; set; }
        public string GivenName { get; set; }
        public string Surname { get; set; }
        public string JobTitle { get; set; }
        public string Department { get; set; }
        public bool AccountEnabled { get; set; }
        public bool OnPremisesSynced { get; set; }

        public string Initials
        {
            get
            {
                string g = string.IsNullOrEmpty(GivenName) ? (DisplayName ?? Upn ?? "?") : GivenName;
                string s = Surname ?? "";
                return ((g.Length > 0 ? g.Substring(0, 1) : "") + (s.Length > 0 ? s.Substring(0, 1) : "")).ToUpperInvariant();
            }
        }
        public string Subtitle
        {
            get { return string.Join(", ", new[] { JobTitle, Department }.Where(x => !string.IsNullOrEmpty(x))); }
        }
    }

    public class ResolveResult
    {
        public List<DirectoryUser> Found { get; set; }
        public List<string> NotFound { get; set; }
    }

    public class RunOptions
    {
        public string CompanyName { get; set; }
        public string ForwardTo { get; set; }
        public bool KeepCopyWhenForwarding { get; set; }
        public string AutoReplyMessage { get; set; }
        public string OfficeValue { get; set; }
        public string MobileWipeMode { get; set; }
        public bool SavePasswordFile { get; set; }
        public SharePointSettings SharePoint { get; set; }

        public static RunOptions FromProfile(ClientProfile p)
        {
            return new RunOptions
            {
                CompanyName = p.Name, ForwardTo = p.ForwardTo, KeepCopyWhenForwarding = p.KeepCopyWhenForwarding,
                AutoReplyMessage = p.AutoReplyMessage, OfficeValue = p.OfficeValue, MobileWipeMode = p.MobileWipeMode,
                SavePasswordFile = p.SavePasswordFile, SharePoint = p.SharePoint == null ? new SharePointSettings() : p.SharePoint.Copy()      // its own: what is unticked for one run must not change the client
            };
        }
    }

    public class PreflightWarning
    {
        public string Level { get; set; }        // "info" | "warning" | "danger" | "block" (block = this user cannot be run)
        public int ActionId { get; set; }        // 0 = about the user
        public string Message { get; set; }
    }

    public class PreflightResult
    {
        public string UserId { get; set; }
        public string Upn { get; set; }
        public string MailboxType { get; set; }  // "UserMailbox" | "SharedMailbox" | "None" | other
        public double MailboxSizeGb { get; set; }
        public int GroupCount { get; set; }
        public int OwnedGroupCount { get; set; }
        public int AliasCount { get; set; }
        public int DeviceCount { get; set; }
        public int OutlookDeviceCount { get; set; }  // part of DeviceCount: these only ever lose their Outlook data
        public int InboxRuleCount { get; set; }
        public int AppCount { get; set; }
        public List<string> Licenses { get; set; }
        public List<string> AdminRoles { get; set; }
        public List<PreflightWarning> Warnings { get; set; }
    }

    public class RunRequest
    {
        public string RunId { get; set; }
        public string ProfileId { get; set; }
        public string ExpectedTenantId { get; set; }
        public List<DirectoryUser> Users { get; set; }
        public List<int> Actions { get; set; }
        public RunOptions Options { get; set; }
        public string OutputFolder { get; set; }
        public List<string> NotFound { get; set; }   // addresses from the technician's list that the tenant does not know; only written down
        public List<CopyPlan> Copies { get; set; }   // for step 18, one per person
    }

    public class StatusEvent
    {
        public string Message { get; set; }
        public int Percent { get; set; }         // 0 = unknown
    }

    public class RunEvent
    {
        public string Kind { get; set; }         // "userStart" | "action" | "userDone" | "upload" | "log" | "wait" | "copy" | "command"
        public string UserId { get; set; }
        public string Upn { get; set; }
        public int ActionId { get; set; }
        public string State { get; set; }        // running | success | failed | skipped | nothing | warning
        public string Message { get; set; }
        public CopyRecord Copy { get; set; }     // only with "copy": what is known about the OneDrive copy so far, null if this is only a progress text
        public int Total { get; set; }           // with a progress text of "copy", once Microsoft was asked: the files and folders to copy. 0 = nothing to count yet
        public int Done { get; set; }            // how many of them are in the archive
        public string Answer { get; set; }       // only with "command": what came back. Message = the command as PowerShell. Neither ever holds a key or a token
    }

    public class ActionResult
    {
        public int ActionId { get; set; }
        public string State { get; set; }
        public string Message { get; set; }
    }

    public class UserResult
    {
        public string UserId { get; set; }
        public string Upn { get; set; }
        public string DisplayName { get; set; }
        public List<ActionResult> Actions { get; set; }
        public string NewPassword { get; set; }      // in memory only; never stored in history or logs
        public string SnapshotFile { get; set; }
        public string SharePointUrl { get; set; }
        public string SharePointError { get; set; }
        public CopyRecord Copy { get; set; }         // the OneDrive copy, null if none was started
    }

    public class RunResult
    {
        public string RunId { get; set; }
        public bool Cancelled { get; set; }
        public List<UserResult> Users { get; set; }
        public string StatusCsv { get; set; }
        public string ErrorLog { get; set; }
        public string PasswordFile { get; set; }
        public List<string> NotFound { get; set; }   // same as in the request
        public string InvalidUsersFile { get; set; } // v3's file with those addresses, null if there were none or it could not be written
    }

    public class HistoryEntry
    {
        public string RunId { get; set; }
        public DateTime StartedUtc { get; set; }
        public double DurationSeconds { get; set; }
        public string ProfileId { get; set; }
        public string ClientName { get; set; }
        public string TenantDomain { get; set; }
        public string TenantId { get; set; }         // null in runs from before this was kept
        public string Operator { get; set; }         // signed-in admin
        public string Technician { get; set; }       // Windows user and PC, e.g. "sam on PC-07". Null in runs from before this was kept
        public bool Demo { get; set; }
        public string OutputFolder { get; set; }
        public RunResult Result { get; set; }        // stored with every NewPassword removed
    }

    public class AppSettings
    {
        public string Theme { get; set; }            // "system" | "light" | "dark"
        public string OutputRoot { get; set; }
        public string LastProfileId { get; set; }    // from versions that started with the client used last. This app neither reads nor sets it, it only keeps what the file has
        public bool SeedImported { get; set; }
        public AppSettings() { Theme = "system"; }
    }

    // ---------------------------------------------------------------- services (implemented by the "core" agent)

    public class EngineException : Exception
    {
        public string Code { get; private set; }
        public EngineException(string code, string message) : base(message) { Code = code; }
    }

    /// One engine child process. Callbacks and task continuations arrive on the UI thread when created on it.
    public interface IEngineClient : IDisposable
    {
        bool IsAlive { get; }
        event Action Exited;                          // the process ended without Dispose being called
        Task StartAsync();
        Task<List<ModuleStatus>> CheckModulesAsync();
        Task<List<ModuleStatus>> InstallModulesAsync(IEnumerable<string> names, Action<StatusEvent> progress);
        Task<TenantInfo> ConnectAsync(ClientProfile profile, Action<StatusEvent> progress);
        Task<List<DirectoryUser>> SearchUsersAsync(string query);
        Task<ResolveResult> ResolveUsersAsync(IEnumerable<string> upns);
        Task<List<PreflightResult>> PreflightAsync(List<DirectoryUser> users, List<int> actions, RunOptions options, Action<StatusEvent> progress);
        Task<List<CopyCheck>> CheckCopyAsync(List<DirectoryUser> users, RunOptions options, Dictionary<string, string> names, Dictionary<string, CopyRecord> earlier, bool oneDrive, Action<StatusEvent> progress);
        Task<RunResult> RunAsync(RunRequest request, Action<RunEvent> progress);
        void Cancel();
        void FinishLater();                           // the run stops waiting for OneDrive copies and goes on. Microsoft goes on copying
    }

    public interface IProfileStore
    {
        List<ClientProfile> Load();                   // sorted by name
        void Save(ClientProfile profile);             // add or replace by Id
        void Delete(string id);
        void Export(ClientProfile profile, string path);
        ClientProfile Import(string path);            // validates, new Id if it already exists, does not save
    }

    public interface ISettingsStore { AppSettings Load(); void Save(AppSettings settings); }

    public interface IHistoryStore
    {
        List<HistoryEntry> Load();                    // newest first
        void Add(HistoryEntry entry);                 // strips NewPassword
        void Delete(string runId);
    }
}

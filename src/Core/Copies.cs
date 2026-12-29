using System;
using System.Collections.Generic;
using System.Linq;

namespace M365Offboarder.Core
{
    // The OneDrive copy (step 18). The rules are in CONTRACT.md, "OneDrive copy".

    /// What the technician decided on the Review page about one person's OneDrive. One per person in a run with step 18.
    public class CopyPlan
    {
        public string UserId { get; set; }
        public bool LeaveOut { get; set; }           // no copy for this person; the other steps go on as if step 18 was not chosen
        public string FolderName { get; set; }       // the folder to create in the archive. Checked as free, never an existing one
        public CopyRecord Earlier { get; set; }      // set when this run checks and finishes a copy that an earlier run started
        public int LeaveBehind { get; set; }         // only with Earlier: the technician saw that this many files and folders are missing, and finishes without them. 0 = no
    }

    /// A copy that was started, as the results, History and the run journal keep it.
    public class CopyRecord
    {
        public const string Started = "started";     // Microsoft is working on it, or nobody has looked since
        public const string Done = "done";           // every file was found in the archive, or the technician finished without the missing ones (Missing > 0)

        public string State { get; set; }
        public string FolderName { get; set; }
        public string FolderUrl { get; set; }        // the person's folder in the archive
        public string LibraryName { get; set; }
        public string TargetDriveId { get; set; }
        public string TargetFolderId { get; set; }
        public string SourceDriveId { get; set; }
        public string SourceUrl { get; set; }        // the person's OneDrive
        public string Since { get; set; }            // Graph address that lists what changed in the archive since just before the copy
        public string StatusUrl { get; set; }        // Microsoft's progress address. Short-lived and only a hint
        public DateTime? StartedUtc { get; set; }    // of the latest request to copy something
        public DateTime? PiecesUtc { get; set; }     // when Microsoft was last asked for everything that was missing, while finishing. Then there is nothing left to try
        public DateTime? CheckedUtc { get; set; }    // the last time both lists were compared
        public int Files { get; set; }               // in the OneDrive, without what can't be copied. Stays as it was at the start when files are gone from both places
        public double Bytes { get; set; }
        public int Missing { get; set; }             // files and folders that are not in the archive (yet), and files that are gone from the OneDrive too
        public int Differs { get; set; }             // there, but with another size
        public List<string> Notes { get; set; }      // up to 50 lines: what was not copied and why, or is different

        [System.Web.Script.Serialization.ScriptIgnore]
        public string Key { get { return (TargetDriveId + "|" + TargetFolderId).ToLowerInvariant(); } }
    }

    /// The answer of the engine's checkCopy, for one person.
    public class CopyCheck
    {
        public string UserId { get; set; }
        public string FolderName { get; set; }       // the name that was looked up, without characters SharePoint refuses
        public string FolderState { get; set; }      // "free" | "taken" | "unknown"
        public string Suggestion { get; set; }       // a free name, when it is taken
        public string LibraryName { get; set; }      // "Documents"
        public string LibraryUrl { get; set; }
        public string OneDrive { get; set; }         // "notChecked" | "ready" | "noAccess" | "none" | "tooBig" | "locked" | "failed"
        public string Message { get; set; }          // why it isn't ready and what to do, or why the folder is unknown. Empty when all is well
        public string SourceUrl { get; set; }
        public int Files { get; set; }
        public int Folders { get; set; }
        public double Bytes { get; set; }
        public int Notebooks { get; set; }
        public int Shortcuts { get; set; }           // to other people's files: they are not copied
        public int LongPaths { get; set; }           // may be too long for the archive
        public double? FreeBytes { get; set; }       // what Microsoft says is left on the archive site, null if it doesn't say
        // Only for a copy that was started before, and only when its folder in the archive was compared with the OneDrive just now:
        public bool Compared { get; set; }
        public int Total { get; set; }               // files and folders that can be copied
        public int Missing { get; set; }             // like CopyRecord.Missing. 0 = everything is in the archive
        public List<string> Notes { get; set; }      // like CopyRecord.Notes
    }

    /// A copy in History that still has to be checked and finished.
    public class OpenCopy
    {
        public HistoryEntry Entry { get; set; }      // the latest run that knows about it
        public UserResult User { get; set; }
        public CopyRecord Copy { get { return User.Copy; } }
    }

    public static class Copies
    {
        public const int Step = 18;

        /// Does this client have an archive for OneDrives? Only then step 18 exists for it. Never test for a client's name.
        public static bool Has(ClientProfile p) { return p != null && p.SharePoint != null && IsLibrary(p.SharePoint.CopyLibraryUrl); }

        /// The address of a document library as the browser shows it. The engine finds out whether it exists.
        public static bool IsLibrary(string url)
        {
            Uri u;
            return !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps
                && u.Host.EndsWith(".sharepoint.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.Trim('/').Length > 0 && !u.AbsolutePath.StartsWith("/:", StringComparison.Ordinal);
        }

        /// The steps this client has, in the order of the screens.
        public static IEnumerable<ActionDef> Steps(ClientProfile p) { return ActionCatalog.All.Where(a => a.Id != Step || Has(p)); }

        /// What a new offboarding starts with. A file can have step 18 in its list and no archive.
        public static IEnumerable<int> DefaultSteps(ClientProfile p)
        {
            return ActionCatalog.ExecutionOrder.Where(id => p.DefaultActions != null && p.DefaultActions.Contains(id) && (id != Step || Has(p)));
        }

        /// Is this folder in the library with that address? Unknown counts as yes.
        public static bool IsIn(string folderUrl, string libraryUrl)
        {
            Uri folder, library;
            if (!Uri.TryCreate(folderUrl, UriKind.Absolute, out folder) || !Uri.TryCreate((libraryUrl ?? "").Trim(), UriKind.Absolute, out library)) return true;
            string path = Uri.UnescapeDataString(library.AbsolutePath);
            int forms = path.IndexOf("/Forms/", StringComparison.OrdinalIgnoreCase);
            return string.Equals(folder.Host, library.Host, StringComparison.OrdinalIgnoreCase)
                && Uri.UnescapeDataString(folder.AbsolutePath).StartsWith((forms < 0 ? path : path.Substring(0, forms)).TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// The name a folder starts with: "First Last", else the display name, else the part of the address before the @.
        public static string FolderFor(DirectoryUser u)
        {
            foreach (string name in new[] { (u.GivenName + " " + u.Surname), u.DisplayName, (u.Upn ?? "").Split('@')[0] })
            {
                string clean = CleanName(name);
                if (clean != "") return clean;
            }
            return "";
        }

        /// Without what SharePoint refuses in a folder name. The engine does the same (Get-OffSharePointName).
        public static string CleanName(string name)
        {
            string clean = System.Text.RegularExpressions.Regex.Replace(name ?? "", "[~\"#%&*:<>?/\\\\{|}\\x00-\\x1F]", "");
            clean = System.Text.RegularExpressions.Regex.Replace(clean, "\\s+", " ");
            return clean.Trim().Trim('.').Trim();
        }

        /// Why the run can't start yet because of this person's copy, or null. check = the latest answer of the engine, null if there is none.
        public static string Problem(DirectoryUser user, CopyPlan plan, CopyCheck check)
        {
            string who = string.IsNullOrEmpty(user.DisplayName) ? user.Upn : user.DisplayName;
            if (plan != null && (plan.LeaveOut || plan.Earlier != null)) return null;
            if (plan == null || CleanName(plan.FolderName) == "") return "Enter a folder name for " + who + ".";
            if (check == null || !string.Equals(check.FolderName, CleanName(plan.FolderName), StringComparison.OrdinalIgnoreCase)) return "Check access to the OneDrive of " + who + " first.";
            if (check.FolderState == "taken") return "A folder called " + check.FolderName + " already exists. Enter another name for " + who + ".";
            if (check.FolderState != "free") return string.IsNullOrEmpty(check.Message) ? "The archive could not be checked. Check access again." : check.Message;
            if (check.OneDrive == "ready") return null;
            if (check.OneDrive == "notChecked" || string.IsNullOrEmpty(check.OneDrive)) return "Check access to the OneDrive of " + who + " first.";
            return string.IsNullOrEmpty(check.Message) ? "The OneDrive of " + who + " can't be copied yet." : check.Message;
        }

        /// The same for everybody in a run with step 18. Two new folders with the same name count too: each of them looks free until the other one is made.
        public static string FirstProblem(IEnumerable<DirectoryUser> users, IDictionary<string, CopyPlan> plans, IDictionary<string, CopyCheck> checks)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DirectoryUser u in users)
            {
                CopyPlan plan;
                CopyCheck check;
                plans.TryGetValue(u.Id, out plan);
                checks.TryGetValue(u.Id, out check);
                string problem = Problem(u, plan, check);
                if (problem != null) return problem;
                if (!plan.LeaveOut && plan.Earlier == null && !names.Add(CleanName(plan.FolderName)))
                    return "Two people can't share the folder " + CleanName(plan.FolderName) + ". Enter another name for " + (string.IsNullOrEmpty(u.DisplayName) ? u.Upn : u.DisplayName) + ".";
            }
            return null;
        }

        /// The steps that finish a copy from an earlier run: the copy, and those that waited for it. 5 and 12 come along so that the mailbox stays checked.
        public static List<int> FinishSteps(UserResult earlier)
        {
            return ActionCatalog.OrderFor(new[] { 5, 12, Step, 13 }.Where(id => id == Step || (earlier.Actions != null && earlier.Actions.Any(a => a.ActionId == id))));
        }

        /// Was this run in that tenant? One that doesn't say its tenant counts for its client.
        private static bool IsAt(HistoryEntry e, string tenantId, string clientId)
        {
            return string.IsNullOrEmpty(e.TenantId) || string.IsNullOrEmpty(tenantId) ? !string.IsNullOrEmpty(clientId) && e.ProfileId == clientId
                : string.Equals(e.TenantId, tenantId, StringComparison.OrdinalIgnoreCase);
        }

        /// The client of this run, or null. One that was removed and added again has another Id: then it is the only client with that tenant.
        public static ClientProfile ClientOf(HistoryEntry e, IEnumerable<ClientProfile> clients, bool demoForced)
        {
            List<ClientProfile> known = (clients ?? new ClientProfile[0]).Where(c => c != null).ToList();
            ClientProfile same = string.IsNullOrEmpty(e.ProfileId) ? null : known.FirstOrDefault(c => c.Id == e.ProfileId);
            if (same != null || string.IsNullOrEmpty(e.TenantId)) return same;
            known = known.Where(c => (demoForced || c.IsDemo) == e.Demo && string.Equals(c.TenantId, e.TenantId, StringComparison.OrdinalIgnoreCase)).ToList();
            return known.Count == 1 ? known[0] : null;
        }

        /// Why this run can't start, or null: it would take the licenses of somebody whose copy from an earlier run isn't checked. With step 18 for that
        /// person it can, whatever copy it is about, because the engine keeps the licenses until that one is complete. steps = what would really run.
        /// Step 5 counts too: a group can give the license.
        public static string LicensesWait(IEnumerable<OpenCopy> open, string tenantId, string clientId, IEnumerable<DirectoryUser> users, IDictionary<string, CopyPlan> plans, ICollection<int> steps)
        {
            string takes = string.Join(" and ", new[] { 13, 5 }.Where(steps.Contains).Select(id => ActionCatalog.Get(id).Title));
            if (takes == "") return null;
            foreach (DirectoryUser u in users)
            {
                CopyPlan plan;
                if (steps.Contains(Step) && plans.TryGetValue(u.Id, out plan) && plan != null && !plan.LeaveOut) continue;
                OpenCopy c = open.FirstOrDefault(o => string.Equals(o.User.UserId, u.Id, StringComparison.OrdinalIgnoreCase) && IsAt(o.Entry, tenantId, clientId));
                if (c == null) continue;
                DateTime day = c.Copy.StartedUtc ?? c.Entry.StartedUtc;
                if (day.Kind != DateTimeKind.Local) day = DateTime.SpecifyKind(day, DateTimeKind.Utc).ToLocalTime();
                return "The OneDrive copy of " + (string.IsNullOrEmpty(u.DisplayName) ? u.Upn : u.DisplayName) + " from "
                    + day.ToString(day.Year == DateTime.Now.Year ? "MMMM d" : "MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)
                    + " isn't checked yet, so the licenses have to wait. Use \"Check the copy and finish\" in History first, or leave out " + takes + ".";
            }
            return null;
        }

        /// The copies that still have to be checked, newest first. A copy is known by its folder: the newest run that has it counts.
        /// Not an older one when every file is in a newer copy of the same OneDrive: it has nothing left to protect.
        public static List<OpenCopy> Open(IEnumerable<HistoryEntry> history)
        {
            List<OpenCopy> open = new List<OpenCopy>(), complete = new List<OpenCopy>();
            Dictionary<string, DateTime> begun = new Dictionary<string, DateTime>();        // the first run that has it
            foreach (HistoryEntry e in (history ?? new HistoryEntry[0]).Where(e => e != null && e.Result != null && e.Result.Users != null).OrderByDescending(e => e.StartedUtc))
                foreach (UserResult u in e.Result.Users.Where(u => u != null && u.Copy != null && !string.IsNullOrEmpty(u.Copy.TargetFolderId)))
                {
                    bool seen = begun.ContainsKey(u.Copy.Key);
                    begun[u.Copy.Key] = e.StartedUtc;
                    if (seen) continue;
                    OpenCopy c = new OpenCopy { Entry = e, User = u };
                    if (u.Copy.State != CopyRecord.Done) open.Add(c);
                    else if (u.Copy.Missing == 0 && !string.IsNullOrEmpty(u.Copy.SourceDriveId)) complete.Add(c);
                }
            open.RemoveAll(o => complete.Any(c => c.Copy.SourceDriveId == o.Copy.SourceDriveId && begun[c.Copy.Key] > begun[o.Copy.Key] && IsAt(c.Entry, o.Entry.TenantId, o.Entry.ProfileId)));
            return open;
        }

        /// 1,204 files (3.4 GB)
        public static string Size(int files, double bytes)
        {
            System.Globalization.CultureInfo c = System.Globalization.CultureInfo.InvariantCulture;
            string size = bytes >= 1073741824 ? (bytes / 1073741824).ToString("0.0", c) + " GB" : bytes >= 1048576 ? (bytes / 1048576).ToString("0", c) + " MB" : Math.Ceiling(bytes / 1024).ToString("0", c) + " KB";
            return files.ToString("N0", c) + (files == 1 ? " file (" : " files (") + size + ")";
        }
    }
}

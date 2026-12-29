using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace M365Offboarder.Core
{
    /// Sentences of the review, run and history screens that depend on what was chosen or what happened. No window needed, so tests can check them.
    internal static class RunWords
    {
        /// How long the engine may be silent before the run screen says something about it.
        public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);

        /// Only blocking sign-in takes somebody's access away. A run that only forwards mail must not claim that.
        public static string Confirm(string who, bool many, string client, bool losesAccess)
        {
            return losesAccess ? "I've checked that " + (many ? "these " : "") + who + " should lose access at " + client
                : "I've checked that " + (many ? "these " : "") + who + " at " + client + (many ? " are the right ones" : " is the right person") + " for these steps";
        }

        public static string Done(string who, bool losesAccess) { return losesAccess ? who + " offboarded" : "Everything is done for " + who; }

        // ---- the OneDrive copy (step 18)

        /// While a copy is open the page says this instead of Done: the licenses can still be waiting for it.
        public static string CopyOpen(IList<string> who) { return who.Count == 1 ? "The OneDrive copy for " + who[0] + " isn't finished yet" : who.Count + " OneDrive copies aren't finished yet"; }
        public static string NotCopied(IList<string> who) { return who.Count == 1 ? "The OneDrive of " + who[0] + " wasn't copied" : who.Count + " OneDrives weren't copied"; }

        /// Documents / First Last
        public static string Place(CopyRecord c)
        {
            string library = string.IsNullOrEmpty(c.LibraryName) ? "the archive" : c.LibraryName;
            return string.IsNullOrEmpty(c.FolderName) ? library : library + " / " + c.FolderName;
        }

        /// All 1,204 files (3.4 GB) are in Documents / First Last
        public static string Copied(CopyRecord c)
        {
            if (c.Missing > 0) return "The copy in " + Place(c) + " is finished without " + Left(c.Missing);
            if (c.Files <= 0) return "There were no files to copy. The folder is " + Place(c);
            return (c.Files == 1 ? "" : "All ") + Copies.Size(c.Files, c.Bytes) + (c.Files == 1 ? " is in " : " are in ") + Place(c);
        }

        /// Files that can never be copied, and the technician finished without them.
        public static string Left(int missing) { return missing.ToString("N0", CultureInfo.InvariantCulture) + (missing == 1 ? " file or folder" : " files or folders"); }

        /// What is known about a copy that isn't finished. when = the last time both sides were compared ("today at 2:14 PM"), null if that never happened.
        public static string Known(CopyRecord c, string when)
        {
            string all = (c.Files > 0 ? Copies.Size(c.Files, c.Bytes) + " to " : "To ") + Place(c) + ".";
            if (string.IsNullOrEmpty(when)) return all + " The app hasn't checked yet how much has arrived.";
            if (c.Missing <= 0) return all + " The app last looked " + when + ".";
            return all + " When the app last looked, " + when + ", " + c.Missing.ToString("N0", CultureInfo.InvariantCulture) + (c.Missing == 1 ? " file or folder wasn't there yet." : " files and folders weren't there yet.");
        }

        /// What step 18 says about Microsoft's part of a copy that isn't finished: true = it goes on by itself, false = it is over, so waiting helps nobody,
        /// null = not known. The words come from Get-OffCopyOpen, Get-OffCopyNotOver and Invoke-OffCopyPieces in Engine.Copy.ps1.
        public static bool? GoesOn(string message)
        {
            string m = message ?? "";
            Func<string, bool> has = delegate(string part) { return m.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; };
            if (has("Microsoft says that it is finished") || has("Microsoft stopped it with an error") || m.StartsWith("Nothing new was started.", StringComparison.OrdinalIgnoreCase)) return false;
            if (has("not known whether")) return null;
            return has("not finished") || has("still copying") ? true : (bool?)null;
        }

        // ---- while Microsoft copies

        public static string Copying(string who, string place) { return "Copying the OneDrive of " + who + " to " + place; }

        /// 3 of 4 files and folders have arrived
        public static string Arrived(int done, int total)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            return done.ToString("N0", c) + " of " + total.ToString("N0", c) + (total == 1 ? " file or folder has" : done == 1 ? " files and folders has" : " files and folders have") + " arrived";
        }

        /// 3 of 4 files and folders have arrived, running for 6 min. A OneDrive that was emptied while Microsoft copies has nothing to count, only the time.
        public static string Progress(int done, int total, TimeSpan t, bool checking)
        {
            string time = RunningFor(t, checking);
            return total > 0 ? Arrived(done, total) + ", " + time : char.ToUpperInvariant(time[0]) + time.Substring(1);
        }

        /// How long this run has been at it. checking = it looks after a copy that an earlier run started, so it doesn't know how long that one has been going.
        public static string RunningFor(TimeSpan t, bool checking)
        {
            int min = (int)t.TotalMinutes;
            return (checking ? "watching for " : "running for ") + (min < 1 ? "less than a minute" : min < 60 ? min + " min" : min / 60 + " h " + min % 60 + " min");
        }

        /// The line under the bar of the copy, or "". others = more people whose OneDrives Microsoft is copying. later = the technician doesn't wait any more.
        /// said = the engine's own text, for a copy without numbers.
        public static string CopyNews(int done, int total, int others, bool later, string said)
        {
            string wait = done > 0 || later ? "" : total == 0 ? said ?? "" : "Waiting for Microsoft. The first files can take 10 minutes or more, even when there are only a few.";
            string more = others < 1 ? "" : others == 1 ? "1 other OneDrive is being copied at the same time." : others + " other OneDrives are being copied at the same time.";
            return (wait + " " + more).Trim();
        }

        /// What "Finish later" does, or did.
        public static string FinishLater(bool pressed, bool stopping)
        {
            if (stopping) return "The run is stopping. Microsoft keeps copying.";
            return pressed ? "Finishing: one last look at what has arrived, then the other steps go on. Microsoft keeps copying."
                : "Finish later: the other steps go on, Microsoft keeps copying, the licenses stay until you press \"Check the copy and finish\".";
        }

        /// When it makes sense to check a copy that Microsoft is still working on.
        public const string CheckWhen = "Even a few files can take Microsoft 10 minutes or more, and many files take hours. Press the button in an hour or so, or tomorrow when there are many files. Too early does no harm.";

        /// Why the licenses are still there. chosen = the run was meant to remove them.
        public static string LicensesWait(bool chosen)
        {
            return chosen ? "The licenses weren't removed, because the copy still needs them." : "Don't remove this person's licenses yet, because the copy still needs them.";
        }

        /// The line under the headline that says what is left to do about OneDrives, or null. The lists have names; one = the page is about a single person.
        /// over = copies that aren't finished although Microsoft isn't at work on them, so there is nothing to wait for.
        public static string StillToDo(IList<string> open, IList<string> notCopied, bool one, bool licensesWait, IList<string> over = null)
        {
            List<string> parts = new List<string>();
            if (notCopied.Count > 0) parts.Add(notCopied.Count > 1 ? "copy " + notCopied.Count + " OneDrives" : "copy the OneDrive" + (one ? "" : " of " + notCopied[0]));
            if (over != null && over.Count > 0) parts.Add("finish " + (over.Count > 1 ? over.Count + " OneDrive copies" : "the OneDrive copy" + (one ? "" : " for " + over[0])));
            if (open.Count > 0) parts.Add((open.Count > 1 ? "check " + open.Count + " OneDrive copies" : "check the OneDrive copy" + (one ? "" : " for " + open[0])) + " when Microsoft is done");
            if (parts.Count == 0) return null;
            string all = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];
            return "Still to do: " + all + "." + (licensesWait ? " The licenses wait for the copy." : "");
        }

        /// Said once, when the technician leaves the results. kept = the copies are in History, so the app can remind them.
        public static string Leaving(IList<string> who, bool kept, string places)
        {
            bool one = who.Count == 1;
            return CopyOpen(who) + ". " + (kept ? (one ? "It's" : "They're") + " kept in History, and the app reminds you at the next start."
                : "This run isn't in History, so the app can't remind you. Write down where the files go: " + places + ".");
        }

        /// What the check found. The run can leave some alone, so it doesn't promise that all of them go.
        public static string Groups(int member, int owner)
        {
            if (member + owner == 0) return "No groups or teams found, so there is nothing to do.";
            string found = member == 0 ? "" : member + (member == 1 ? " membership" : " memberships");
            if (owner > 0) found += (found == "" ? "" : " and ") + owner + (owner == 1 ? " ownership" : " ownerships");
            return found + " found. They are removed where that is possible. Dynamic groups update by themselves.";
        }

        /// A line under the current step while nothing seems to happen, or null.
        public static string Hint(string waiting, TimeSpan silent, bool demo)
        {
            if (!string.IsNullOrEmpty(waiting)) return waiting;
            if (silent < Quiet || demo) return null;
            return "No news for a minute. Some steps take that long, so there is nothing to do yet. If it goes on, move this window aside: Microsoft may be asking for another sign-in behind it.";
        }

        /// Who ran it. The admin account is often shared, so the Windows account and the PC say which technician it was.
        public static string RunBy(string account, string technician)
        {
            if (string.IsNullOrEmpty(technician)) return string.IsNullOrEmpty(account) ? "" : "Run by " + account;
            return "Run by " + technician + (string.IsNullOrEmpty(account) ? "" : ", signed in as " + account);
        }

        /// The folder of a run. Always the Western calendar: Thai, Saudi and Persian Windows would write another year.
        public static string Folder(string root, bool demo, string client, DateTime day)
        {
            string safe = string.Join("_", client.Split(System.IO.Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
            return System.IO.Path.Combine(root, (demo ? "Demo - " : "") + safe, day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}

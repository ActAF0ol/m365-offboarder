using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace M365Offboarder.Core
{
    /// What is known about a run from its events, for when the engine never returns a result.
    public class InterruptedRun
    {
        public const string Unknown = "Unknown: this step was in progress when the run was interrupted. " + Look;
        public const string MaybeBegun = "Unknown: this step may have been in progress when the run was interrupted. " + Look;
        private const string Look = "Check it in the Microsoft 365 admin center.";

        public RunResult Result { get; private set; }
        public bool Started { get; private set; }
        private readonly bool _passwordFile;
        private readonly HashSet<string> _copying = new HashSet<string>();      // the people whose step 18 is going on

        public InterruptedRun(RunRequest r)
        {
            _passwordFile = r.Options.SavePasswordFile;
            Result = new RunResult
            {
                RunId = r.RunId, Cancelled = true, NotFound = r.NotFound,
                Users = r.Users.Select(u => new UserResult
                {
                    UserId = u.Id, Upn = u.Upn, DisplayName = u.DisplayName, Copy = Earlier(r, u.Id),
                    Actions = r.Actions.Select(a => new ActionResult { ActionId = a, State = "skipped", Message = "Not run: the run was interrupted." }).ToList()
                }).ToList()
            };
        }

        /// The copy that this run checks and finishes. It is known before the engine says anything about it.
        private static CopyRecord Earlier(RunRequest r, string userId)
        {
            CopyPlan plan = r.Copies == null ? null : r.Copies.FirstOrDefault(c => c != null && c.UserId == userId);
            return plan == null || plan.LeaveOut ? null : plan.Earlier;
        }

        /// Returns the step the event is about, as History would show it now, or null if it is about something else. What an event says about a OneDrive
        /// copy is kept too.
        public ActionResult Track(RunEvent e)
        {
            UserResult user = e == null ? null : Result.Users.FirstOrDefault(u => u.UserId == e.UserId);
            if (user != null && e.Kind == "copy" && e.Copy != null)
            {
                Started = true;
                user.Copy = e.Copy;
                ActionResult copying = _copying.Contains(user.UserId) ? user.Actions.FirstOrDefault(a => a.ActionId == Copies.Step) : null;
                if (copying != null) { copying.State = "failed"; copying.Message = Unknown; ExplainCopy(user); }
            }
            if (e == null || e.Kind != "action") return null;
            ActionResult step = user == null ? null : user.Actions.FirstOrDefault(a => a.ActionId == e.ActionId);
            if (step == null) return null;
            bool running = e.State == "running";
            Started = Started || e.State != "skipped";
            step.State = running ? "failed" : e.State;
            step.Message = running ? Unknown : e.Message;
            bool notInFile = (e.Message ?? "").IndexOf("password file could not be written", StringComparison.OrdinalIgnoreCase) >= 0;
            if (e.ActionId == 2 && (e.State == "success" || notInFile))      // the password itself only travels with the result, which never came
            {
                step.State = "warning";
                step.Message = _passwordFile && !notInFile ? "The password was changed. The new one is only in the password file in the output folder."
                                             : "The password was changed, but the new one was lost when the run was interrupted. Reset it again if you need it.";
            }
            if (e.ActionId == Copies.Step) { if (running) _copying.Add(user.UserId); else _copying.Remove(user.UserId); }
            if (running) ExplainCopy(user);
            return step;
        }

        /// Step 18 when it was cut off: the admin center has nothing about it, the archive has. "failed" = nothing was asked of Microsoft yet.
        internal static void ExplainCopy(UserResult user)
        {
            ActionResult step = user.Actions.FirstOrDefault(a => a.ActionId == Copies.Step);
            CopyRecord copy = user.Copy;
            if (step == null || step.State != "failed" || step.Message == null || !step.Message.StartsWith("Unknown: ", StringComparison.Ordinal)) return;
            if (copy == null) { step.Message = step.Message.Replace(Look, "Look in the archive for this person's folder before you run it again."); return; }
            if (copy.State == CopyRecord.Done)
            {
                step.State = copy.Missing > 0 ? "warning" : "success";
                step.Message = (copy.Missing > 0 ? "The copy was finished without the files and folders that are missing, as you chose." : "Every file was found in the archive.") + " The run was interrupted right after that.";
                return;
            }
            step.State = copy.StartedUtc == null ? "failed" : "warning";
            step.Message = copy.StartedUtc == null ? "The folder in the archive was created, but the run was interrupted before the copy was started. Use \"Check the copy and finish\" in History to start it."
                : "The copy was started, but the run was interrupted before every file was found in the archive. Microsoft goes on by itself. Use \"Check the copy and finish\" in History.";
        }
    }

    /// A run while it is going: history\<run id>.run. The first line is the record of a run in which nothing was done yet, every other line is one step
    /// that began or ended, or what is known about a OneDrive copy. If the app is killed or the power fails, the next start makes a normal record of it (HistoryStore.Recover).
    /// Its own thread writes to the disk, so a slow one holds up neither the run nor the window. The file stays open until the run is over: that is how
    /// another app on the same data folder can tell a run that is still going from one that was cut off.
    public class RunJournal
    {
        public class Line
        {
            public string User { get; set; }
            public int Step { get; set; }
            public string State { get; set; }           // like RunEvent.State
            public string Message { get; set; }
            public CopyRecord Copy { get; set; }        // then the line is about this and has no State
            public double Seconds { get; set; }         // since the run started
            public bool Over { get; set; }              // the last line of a run that the app saw end
            public object Record { get; set; }          // only in the last line: the whole record as History would have it, when that couldn't be saved there
        }

        private readonly string _path;
        private readonly object _gate = new object();
        private readonly List<string> _waiting = new List<string>();        // not on the disk yet
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _over, _saved;
        private string _record;
        private object _unsaved;

        /// Why the last attempt to write failed, null if it worked. What is waiting is tried again.
        public string Error { get; private set; }

        internal RunJournal(string path, string firstLine)
        {
            _path = path;
            _waiting.Add(firstLine + "\n");
            new Thread(Work) { IsBackground = true, Name = "run journal" }.Start();
        }

        /// A step as InterruptedRun.Track returns it. running: it only just began.
        public void Add(string userId, ActionResult step, bool running)
        {
            Add(new Line { User = userId, Step = step.ActionId, State = running ? "running" : step.State, Message = running ? null : step.Message });
        }

        /// What is known about this person's OneDrive copy now.
        public void Add(string userId, CopyRecord copy) { Add(new Line { User = userId, Step = Copies.Step, Copy = copy }); }

        private void Add(Line next)
        {
            next.Seconds = Math.Round(_clock.Elapsed.TotalSeconds, 1);
            string line = JsonUtil.Serialize(next);
            lock (_gate)
            {
                if (_over) return;
                _waiting.Add(line + "\n");
                Monitor.PulseAll(_gate);
            }
        }

        /// Waits until everything so far is on the disk, but no longer than this. Returns whether it is.
        public bool Wait(int milliseconds)
        {
            Stopwatch t = Stopwatch.StartNew();
            lock (_gate)
            {
                while (_waiting.Count > 0 && Error == null)
                {
                    int left = milliseconds - (int)t.ElapsedMilliseconds;
                    if (left <= 0 || !Monitor.Wait(_gate, left)) break;
                }
                return _waiting.Count == 0;
            }
        }

        /// The run is over and the technician was told how it went. The journal goes as soon as the record in History is safely on the disk.
        /// saved: false = it isn't in History, because that couldn't be written. Then the journal stays, with unsaved in it, for the next start.
        public void End(string record, bool saved, object unsaved)
        {
            lock (_gate) { _record = record; _saved = saved; _unsaved = unsaved; _over = true; Monitor.PulseAll(_gate); }
        }

        private void Work()
        {
            FileStream file = null;
            long good = 0;                                                  // up to here the file has whole lines
            while (true)
            {
                int count;
                string text;
                lock (_gate)
                {
                    while (_waiting.Count == 0 && !_over) Monitor.Wait(_gate);
                    if (_over) break;
                    count = _waiting.Count;
                    text = string.Concat(_waiting);
                }
                string error = null;
                try
                {
                    if (file == null) file = Open();
                    good = Append(file, good, text);
                }
                catch (Exception e) { error = e.Message; }
                lock (_gate)
                {
                    if (error == null) _waiting.RemoveRange(0, count);
                    Error = error;
                    Monitor.PulseAll(_gate);
                    if (error != null && !_over) Monitor.Wait(_gate, 1000);     // again with the next step, or in a second
                }
            }
            if (!_saved)
            {
                try
                {
                    if (file == null) file = Open();
                    Append(file, good, string.Concat(_waiting) + (_unsaved == null ? "" : JsonUtil.Serialize(new Line { Over = true, Record = _unsaved }) + "\n"));
                }
                catch (Exception) { }                                       // what is there so far stays, and becomes an interrupted run
                if (file != null) file.Dispose();
                return;
            }
            if (file == null) return;
            try { using (FileStream r = new FileStream(_record, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) r.Flush(true); }
            catch (Exception) { }                                           // no record: nothing was changed in that run
            try { Append(file, good, JsonUtil.Serialize(new Line { Over = true }) + "\n"); }
            catch (Exception) { }
            file.Dispose();
            try { StoreFiles.Delete(_path); }
            catch (Exception) { }                                           // the last line says it is over, so the next start removes it
        }

        private FileStream Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            return new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read, 1);         // 1 = no buffer that could keep half a line after an error
        }

        private static long Append(FileStream file, long at, string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text);
            if (file.Length != at) file.SetLength(at);                      // part of an attempt that failed
            file.Position = at;
            file.Write(b, 0, b.Length);
            file.Flush(true);
            return at + b.Length;
        }

        /// The record of a run that ended and couldn't be saved in History, or null if this journal is of another kind.
        internal static HistoryEntry Unsaved(string text)
        {
            string[] lines = text.Split('\n');
            Line last = lines.Length < 3 ? null : Parse<Line>(lines[lines.Length - 2]);
            if (last == null || !last.Over || last.Record == null) return null;
            try
            {
                HistoryEntry entry = JsonUtil.Convert<HistoryEntry>(last.Record);
                return entry == null || string.IsNullOrWhiteSpace(entry.RunId) ? null : entry;
            }
            catch (Exception e) { if (!StoreFiles.IsBadContent(e)) throw; return null; }
        }

        /// The record of a run from its journal. Null if the file doesn't say which run it was. over: the app saw it end, so there is nothing to report.
        internal static HistoryEntry Read(string text, out bool over)
        {
            over = false;
            string[] lines = text.Split('\n');                              // the last one is empty, or was cut off while it was written
            HistoryEntry entry = lines.Length < 2 ? null : Parse<HistoryEntry>(lines[0]);
            if (entry == null || string.IsNullOrWhiteSpace(entry.RunId) || entry.Result == null || entry.Result.Users == null || entry.Result.Users.Any(u => u.Actions == null)) return null;

            // In the order the engine works: one person after the other. With OneDrive copies everybody goes through the steps before the copy first, so that
            // nobody can sign in any more while the first one is copied, and then again one after the other with the rest.
            List<ActionResult> steps = new List<ActionResult>();
            Dictionary<string, int> places = new Dictionary<string, int>();
            foreach (bool late in new[] { false, true })
                foreach (UserResult u in entry.Result.Users)
                {
                    int copy = u.Actions.FindIndex(a => a.ActionId == Copies.Step);
                    for (int i = 0; i < u.Actions.Count; i++)
                        if ((copy >= 0 && i >= copy) == late) { places[u.Actions[i].ActionId + " " + u.UserId] = steps.Count; steps.Add(u.Actions[i]); }
                }

            HashSet<int> known = new HashSet<int>();
            int last = -1;
            bool running = false;
            for (int i = 1; i < lines.Length - 1; i++)
            {
                Line line = Parse<Line>(lines[i]);
                int at;
                if (line == null) continue;
                if (line.Over) { over = true; return entry; }
                if (line.Copy != null)
                {
                    foreach (UserResult u in entry.Result.Users.Where(u => u.UserId == line.User)) u.Copy = line.Copy;
                    entry.DurationSeconds = Math.Max(entry.DurationSeconds, line.Seconds);
                    continue;
                }
                if (string.IsNullOrEmpty(line.State) || !places.TryGetValue(line.Step + " " + line.User, out at)) continue;
                bool began = line.State == "running";
                steps[at].State = began ? "failed" : line.State;
                steps[at].Message = began ? InterruptedRun.Unknown : line.Message;
                known.Add(at);
                if (at >= last) { last = at; running = began; }
                entry.DurationSeconds = Math.Max(entry.DurationSeconds, line.Seconds);
            }
            // The file can be a moment behind the engine. A step before the last one it knows, or the one right after it, may have been done: never call that "not run".
            for (int i = 0; i < steps.Count && i <= (running ? last : last + 1); i++)
                if (!known.Contains(i))
                {
                    steps[i].State = "failed";
                    steps[i].Message = InterruptedRun.MaybeBegun;
                }
            foreach (UserResult u in entry.Result.Users) InterruptedRun.ExplainCopy(u);
            return entry;
        }

        private static T Parse<T>(string line) where T : class
        {
            try
            {
                Dictionary<string, object> o = StoreFiles.ParseObject(line);
                return o == null ? null : JsonUtil.Convert<T>(o);
            }
            catch (Exception e) { if (!StoreFiles.IsBadContent(e)) throw; return null; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace M365Offboarder.Core
{
    /// The app's side of one engine process (see EngineHost). Nothing here blocks the UI thread. Created on a UI thread, every callback and
    /// event arrives there, in order, with the answer after the last progress event.
    /// Error codes made here: CANCELLED (disposed), ENGINE_START, ENGINE_EXITED, BAD_REPLY. All others come from the engine.
    public class EngineClient : IEngineClient
    {
        private const int StartTimeoutMs = 90000;      // only for starting up. Commands have no time limit: a sign-in can take minutes.

        private sealed class Pending
        {
            public string Cmd;
            public Action<object> OnEvent;
            public Action<object> OnResult;
            public Action<EngineException> OnError;
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly bool _demo;
        private readonly string _exe;
        private readonly Dispatcher _ui;
        private readonly object _gate = new object();
        private readonly Dictionary<long, Pending> _pending = new Dictionary<long, Pending>();     // id 0 = StartAsync
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private NamedPipeServerStream _pipe;
        private Process _process;
        private Timer _startTimer;
        private Task _writes = Task.FromResult(0);
        private Action _exited;
        private string _startFailure;
        private long _lastId;
        private bool _started, _ready, _ended, _disposed, _exitRaised;

        public EngineClient(bool demo) : this(demo, typeof(EngineClient).Assembly.Location) { }

        internal EngineClient(bool demo, string exe)
        {
            _demo = demo;
            _exe = exe;
            if (SynchronizationContext.Current is DispatcherSynchronizationContext) _ui = Dispatcher.CurrentDispatcher;
        }

        internal string PipeName { get; private set; }
        internal int ProcessId { get; private set; }
        internal long ConsoleWindow { get; private set; }
        internal SignInWindow SignIn { get; private set; }

        public bool IsAlive { get { lock (_gate) return _ready && !_ended && !_disposed; } }

        /// Raised once when the process ends without Dispose. A handler added after that is still told.
        public event Action Exited
        {
            add
            {
                bool late;
                lock (_gate) { late = _exitRaised; if (!late) _exited += value; }
                if (late && value != null) Post(value, false);
            }
            remove { lock (_gate) _exited -= value; }
        }

        // ------------------------------------------------------------ commands

        public Task StartAsync()
        {
            long owner = OwnerWindow();
            Task task;
            lock (_gate)
            {
                if (_started) throw new InvalidOperationException("The engine was already started.");
                _started = true;
                task = Register<object>(0, "start", null, delegate(object data)
                {
                    ConsoleWindow = Convert.ToInt64(((Dictionary<string, object>)data)["Console"]);
                    lock (_gate) _ready = true;
                    return null;
                });
                if (_disposed) { FailAll(); return task; }
                _startTimer = new Timer(delegate { StartTimedOut(); }, null, StartTimeoutMs, Timeout.Infinite);
            }
            new Thread(delegate() { Work(owner); }) { IsBackground = true, Name = "engine link" }.Start();
            return task;
        }

        public Task<List<ModuleStatus>> CheckModulesAsync()
        {
            return Call<List<ModuleStatus>>("checkModules", null, null);
        }

        public Task<List<ModuleStatus>> InstallModulesAsync(IEnumerable<string> names, Action<StatusEvent> progress)
        {
            return Call<List<ModuleStatus>>("installModules", Args("Names", names.ToList()), On(progress));
        }

        public Task<TenantInfo> ConnectAsync(ClientProfile profile, Action<StatusEvent> progress)
        {
            if (ProcessId != 0) Native.AllowSetForegroundWindow(ProcessId);       // or the sign-in window may open behind the app
            if (_demo || _ui == null || !_ui.CheckAccess() || !IsAlive) return Call<TenantInfo>("connect", Args("Profile", profile), On(progress));
            return SignInAsync(profile, progress);
        }

        private async Task<TenantInfo> SignInAsync(ClientProfile profile, Action<StatusEvent> progress)
        {
            SignInWindow window = SignIn = await SignInWindow.OpenAsync(profile, new IntPtr(ConsoleWindow), ProcessId);
            if (window == null) return await Call<TenantInfo>("connect", Args("Profile", profile), On(progress));
            Action<StatusEvent> both = delegate(StatusEvent e)
            {
                Native.AllowSetForegroundWindow(ProcessId);                       // typing in the first of Microsoft's windows used the permission up
                window.Say(e.Message);
                if (progress != null) progress(e);
            };
            Action<object> status = On(both);
            Action<object> onEvent = delegate(object data)
            {
                Dictionary<string, object> map = data as Dictionary<string, object>;
                object taken;
                if (map != null && map.TryGetValue("WindowTaken", out taken)) Post(delegate { window.Taken(true.Equals(taken)); }, false);
                else status(data);
            };
            return await Call<TenantInfo>("connect", Args("Profile", profile), onEvent, window.Handle.ToInt64(), window.Leave);
        }

        public Task<List<DirectoryUser>> SearchUsersAsync(string query)
        {
            return Call<List<DirectoryUser>>("searchUsers", Args("Query", query ?? ""), null);
        }

        public Task<ResolveResult> ResolveUsersAsync(IEnumerable<string> upns)
        {
            return Call<ResolveResult>("resolveUsers", Args("Upns", upns.ToList()), null);
        }

        public Task<List<PreflightResult>> PreflightAsync(List<DirectoryUser> users, List<int> actions, RunOptions options, Action<StatusEvent> progress)
        {
            Dictionary<string, object> args = Args("Users", users);
            args["Actions"] = actions;
            args["Options"] = options;
            return Call<List<PreflightResult>>("preflight", args, On(progress));
        }

        /// names: folder name by user Id. earlier: the copies that this run finishes, by user Id; with oneDrive they are compared too. oneDrive false = look only at the archive, because looking at a OneDrive can create an empty one.
        public Task<List<CopyCheck>> CheckCopyAsync(List<DirectoryUser> users, RunOptions options, Dictionary<string, string> names, Dictionary<string, CopyRecord> earlier, bool oneDrive, Action<StatusEvent> progress)
        {
            Dictionary<string, object> args = Args("Users", users);
            args["Options"] = options;
            args["Names"] = names;
            args["Earlier"] = earlier ?? new Dictionary<string, CopyRecord>();
            args["OneDrive"] = oneDrive;
            return Call<List<CopyCheck>>("checkCopy", args, On(progress));
        }

        public Task<RunResult> RunAsync(RunRequest request, Action<RunEvent> progress)
        {
            return Call<RunResult>("run", request, On(progress));
        }

        /// Asks the engine to stop after the action it is doing now. The pending task still completes with the engine's own answer.
        public void Cancel()
        {
            lock (_gate) if (_ready && !_ended && !_disposed && _pending.Count > 0) Write("cancel");
        }

        /// The run that is going on stops waiting for OneDrive copies: it looks once more, then does its other steps. The copies go on at Microsoft.
        public void FinishLater()
        {
            lock (_gate) if (_ready && !_ended && !_disposed && _pending.Count > 0) Write("later");
        }

        /// Ends the process and every session in it. Returns at once; pending tasks fail with CANCELLED. The engine gets a moment to sign out
        /// (and, during a run, to finish the current action and write its files), then it is killed.
        public void Dispose()
        {
            Process process;
            int grace;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                process = _process;
                Pending running = _pending.Values.FirstOrDefault(p => p.Cmd == "run") ?? _pending.Values.FirstOrDefault(p => p.Cmd == "installModules");
                grace = !_ready ? 0 : EngineHost.GraceMs(running == null ? null : running.Cmd) + EngineHost.IdleGraceMs + 2000;     // a little longer than the engine gives itself
                if (_ready && !_ended) Write(EngineHost.DisconnectCmd);
                if (_startTimer != null) _startTimer.Dispose();
                FailAll();
            }
            _stop.Set();
            if (process != null) new Thread(delegate() { EndProcess(process, grace); }) { IsBackground = true, Name = "engine exit" }.Start();
        }

        // ------------------------------------------------------------ requests

        /// One request. The engine works through them one at a time, in this order. window: see EngineHost.LendConsole. done runs right before the task completes.
        internal Task<T> Call<T>(string cmd, object args, Action<object> onEvent, long window = 0, Action done = null)
        {
            lock (_gate)
            {
                long id = ++_lastId;
                Task<T> task = Register<T>(id, cmd, onEvent, To<T>, done);
                if (_disposed || _ended || !_ready) { FailAll(id); return task; }
                Write(JsonUtil.Serialize(new Dictionary<string, object> { { "Id", id }, { "Cmd", cmd }, { "Window", window }, { "Args", args ?? new Dictionary<string, object>() } }), true);
                return task;
            }
        }

        private Task<T> Register<T>(long id, string cmd, Action<object> onEvent, Func<object, T> convert, Action done = null)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<Action> finish = delegate(Action set) { Post(delegate { if (done != null) done(); set(); }, true); };
            _pending[id] = new Pending
            {
                Cmd = cmd,
                OnEvent = onEvent,
                OnError = delegate(EngineException ex) { finish(delegate { tcs.TrySetException(ex); }); },
                OnResult = delegate(object data)
                {
                    T value;
                    try { value = convert(data); }
                    catch (Exception ex)
                    {
                        EngineException bad = new EngineException("BAD_REPLY", "The engine's answer to '" + cmd + "' could not be read (" + ex.GetType().Name + ").");
                        finish(delegate { tcs.TrySetException(bad); });
                        return;
                    }
                    finish(delegate { tcs.TrySetResult(value); });
                }
            };
            return tcs.Task;
        }

        private static Dictionary<string, object> Args(string name, object value) { return new Dictionary<string, object> { { name, value } }; }

        internal Action<object> On<T>(Action<T> progress) where T : class
        {
            if (progress == null) return null;
            return delegate(object data)
            {
                T value = To<T>(data);
                if (value != null) Post(delegate { if (!_disposed) progress(value); }, false);
            };
        }

        /// Missing and null values keep the property's default; a null list becomes an empty one.
        private static T To<T>(object data)
        {
            if (data == null) return typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(List<>) ? Activator.CreateInstance<T>() : default(T);
            DropNulls(data);
            return JsonUtil.Convert<T>(data);
        }

        private static void DropNulls(object node)
        {
            Dictionary<string, object> map = node as Dictionary<string, object>;
            if (map != null)
            {
                foreach (string key in map.Keys.ToList())
                    if (map[key] == null) map.Remove(key); else DropNulls(map[key]);
                return;
            }
            object[] list = node as object[];
            if (list != null) foreach (object item in list) DropNulls(item);
        }

        private void Write(string cmd) { Write("{\"Id\":" + (++_lastId) + ",\"Cmd\":\"" + cmd + "\"}", true); }

        /// Called inside _gate, so lines leave in the order of their ids. The writing itself happens off the UI thread.
        private void Write(string json, bool line)
        {
            byte[] bytes = Utf8.GetBytes(json + "\n");
            NamedPipeServerStream pipe = _pipe;
            _writes = _writes.ContinueWith(delegate
            {
                try { pipe.Write(bytes, 0, bytes.Length); } catch (Exception) { }          // a broken pipe is reported by the reader
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        // ------------------------------------------------------------ the process (own thread)

        private void Work(long owner)
        {
            try
            {
                string name = "M365Offboarder-" + RandomName();
                _pipe = CreatePipe(name);
                PipeName = name;
                ProcessStartInfo info = new ProcessStartInfo(_exe, "--engine " + name + " " + Process.GetCurrentProcess().Id + " " + owner + (_demo ? " --demo" : ""));
                info.UseShellExecute = true;                                  // the only way .NET passes "hidden" on, which keeps the console invisible
                info.WindowStyle = ProcessWindowStyle.Hidden;
                info.WorkingDirectory = Environment.SystemDirectory;
                IAsyncResult waiting = _pipe.BeginWaitForConnection(null, null);
                Process process = Process.Start(info);
                bool kill;
                lock (_gate) { _process = process; ProcessId = process.Id; kill = _disposed; }
                if (kill) { EndProcess(process, 0); return; }
                using (ManualResetEvent died = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(process.Handle, false) })
                    if (WaitHandle.WaitAny(new[] { waiting.AsyncWaitHandle, died, _stop }) != 0) return;
                _pipe.EndWaitForConnection(waiting);
                uint pid;
                if (!Native.GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out pid) || pid != (uint)process.Id)
                {
                    _startFailure = "Another program answered in place of the engine. Nothing was sent to it.";
                    EndProcess(process, 0);
                    return;
                }
                using (StreamReader reader = new StreamReader(_pipe, Utf8, false, 65536))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) Receive(line);
                }
            }
            catch (IOException) { }                                           // the pipe broke: the engine is gone
            catch (Exception ex) { if (_startFailure == null) _startFailure = ex.Message; }
            finally { Ended(); }
        }

        private void Receive(string line)
        {
            Dictionary<string, object> msg = JsonUtil.Parse(line) as Dictionary<string, object>;
            if (msg == null) return;
            long id = Convert.ToInt64(msg["Id"]);
            string type = msg["Type"] as string;
            object data = msg["Data"];
            Pending p;
            lock (_gate)
            {
                if (!_pending.TryGetValue(id, out p)) return;
                if (type != "event") _pending.Remove(id);
                if (id == 0) _startTimer.Dispose();
            }
            if (type == "event")
            {
                if (p.OnEvent != null) try { p.OnEvent(data); } catch (Exception) { }      // an odd event must not end a run
            }
            else if (type == "result") p.OnResult(data);
            else
            {
                Dictionary<string, object> e = data as Dictionary<string, object> ?? new Dictionary<string, object>();
                object code, message;
                e.TryGetValue("Code", out code);
                e.TryGetValue("Message", out message);
                p.OnError(new EngineException(code as string ?? "ERROR", message as string ?? "The engine reported an error without any details."));
            }
        }

        private void StartTimedOut()
        {
            Process process;
            lock (_gate)
            {
                if (_ready || _ended || _disposed) return;
                _startFailure = "It did not answer within " + StartTimeoutMs / 1000 + " seconds.";
                process = _process;
                FailAll();
            }
            _stop.Set();
            if (process != null) EndProcess(process, 0);
        }

        private void Ended()
        {
            Process process = _process;
            if (process != null && !_disposed) EndProcess(process, 3000);     // after Dispose its own thread does this, with more patience
            lock (_gate)
            {
                _ended = true;
                if (_startTimer != null) _startTimer.Dispose();
                FailAll();
            }
            if (process != null) Post(RaiseExited, false);
            try { if (_pipe != null) _pipe.Dispose(); } catch (Exception) { }
        }

        private void RaiseExited()
        {
            Action h;
            lock (_gate)
            {
                if (_disposed || _exitRaised) return;
                _exitRaised = true;
                h = _exited;
            }
            if (h != null) h();
        }

        private static void EndProcess(Process process, int graceMs)
        {
            try { if (!process.WaitForExit(graceMs)) { process.Kill(); process.WaitForExit(3000); } }
            catch (Exception) { }                                             // it ended in between
        }

        /// Fails every pending task, or only one. Called inside _gate.
        private void FailAll(long? only = null)
        {
            foreach (long id in only.HasValue ? new List<long> { only.Value } : _pending.Keys.OrderBy(k => k).ToList())
            {
                Pending p = _pending[id];
                _pending.Remove(id);
                p.OnError(Failure(p.Cmd));
            }
        }

        private EngineException Failure(string cmd)
        {
            if (_disposed) return new EngineException("CANCELLED", "The connection was closed.");
            if (cmd == "start")
                return new EngineException("ENGINE_START", "The Microsoft 365 engine could not start. " + (_startFailure ?? "It closed right away" + ExitCode()).TrimEnd('.')
                    + ". Try again. If it keeps happening, check whether security software blocks this app.");
            if (!_ready) return new EngineException("ENGINE_START", "The Microsoft 365 engine has not started yet.");
            if (cmd == "run")
                return new EngineException("ENGINE_EXITED", "The Microsoft 365 engine stopped unexpectedly" + ExitCode()
                    + " during the run. Some actions may already be done. Connect again and check each person before you run it again.");
            return new EngineException("ENGINE_EXITED", "The Microsoft 365 engine stopped unexpectedly" + ExitCode() + ". Connect again to continue.");
        }

        private string ExitCode()
        {
            try { return _process != null && _process.HasExited ? " (code 0x" + _process.ExitCode.ToString("X") + ")" : ""; } catch (Exception) { return ""; }
        }

        private static string RandomName()
        {
            byte[] bytes = new byte[20];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "");
        }

        private static NamedPipeServerStream CreatePipe(string name)
        {
            PipeSecurity acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, acl);
        }

        /// The window the sign-in dialog should appear over.
        private static long OwnerWindow()
        {
            Application app = Application.Current;
            return app == null || !app.CheckAccess() || app.MainWindow == null ? 0 : new WindowInteropHelper(app.MainWindow).Handle.ToInt64();
        }

        // ------------------------------------------------------------ to the UI thread

        private struct Item { public Action Run; public bool Completes; }
        private readonly Queue<Item> _inbox = new Queue<Item>();
        private bool _scheduled;

        /// In order. completes = this finishes a task; its awaiting code gets to run before the next item.
        private void Post(Action action, bool completes)
        {
            if (_ui == null)
            {
                try { action(); } catch (Exception) { }                       // no UI thread: callers must not be able to break the reader
                return;
            }
            lock (_inbox)
            {
                _inbox.Enqueue(new Item { Run = action, Completes = completes });
                Schedule();
            }
        }

        private void Schedule()
        {
            if (_scheduled || _inbox.Count == 0) return;
            _scheduled = true;
            _ui.BeginInvoke(DispatcherPriority.Background, new Action(Deliver));     // below input and drawing, so a flood of events cannot freeze the app
        }

        private void Deliver()
        {
            lock (_inbox) _scheduled = false;
            Stopwatch time = Stopwatch.StartNew();
            try
            {
                while (time.ElapsedMilliseconds < 12)
                {
                    Item item;
                    lock (_inbox)
                    {
                        if (_inbox.Count == 0) return;
                        item = _inbox.Dequeue();
                    }
                    item.Run();
                    if (item.Completes) return;
                }
            }
            finally { lock (_inbox) Schedule(); }                             // also when a callback threw
        }
    }
}
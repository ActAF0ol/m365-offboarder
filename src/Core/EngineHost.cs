using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace M365Offboarder.Core
{
    /// The $Bridge variable of the engine scripts.
    public sealed class EngineBridge
    {
        private readonly EngineHost _host;
        internal EngineBridge(EngineHost host) { _host = host; }
        public bool CancelRequested { get { return _host.CancelRequested; } }
        /// The technician does not want to wait for the OneDrive copies of this run.
        public bool LaterRequested { get { return _host.LaterRequested; } }
        /// Sends a progress event for the current command. Never throws, so a closed window cannot break a run halfway.
        public void Emit(string json) { _host.Emit(json); }
        /// Call this before the first Microsoft module is imported, with the folders of the modules that are going to be used.
        public string[] ShareSignInLibraries(string[] moduleFolders) { return SignInLibraries.Use(moduleFolders); }
    }

    /// The engine process: one Windows PowerShell runspace behind a named pipe. Started by EngineClient, never by hand.
    /// Threads: main (STA) runs one command at a time; the reader takes requests, so cancel works during a run;
    /// the watchdog ends the process when a shutdown takes too long.
    /// Requests and results can hold a password: nothing in here may write them anywhere but the pipe.
    internal sealed class EngineHost
    {
        internal const string DisconnectCmd = "disconnect";
        // How long a shutdown may take, by what the engine is doing. A run may finish its current action (never stopped halfway) and write its files.
        internal const int RunGraceMs = 75000, InstallGraceMs = 10000, IdleGraceMs = 5000, OtherGraceMs = 1000;

        private sealed class Request
        {
            public long Id;
            public string Cmd;
            public string ArgsJson;
            public IntPtr Window;                                         // connect: the app's window for the sign-in, or zero
            public volatile bool Cancelled;
            public volatile bool Later;
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly object _gate = new object();
        private readonly object _writeLock = new object();
        private readonly BlockingCollection<Request> _queue = new BlockingCollection<Request>();
        private readonly List<Request> _open = new List<Request>();      // received and not answered yet
        private readonly bool _demo;
        private readonly IntPtr _owner;
        private readonly object _consoleLock = new object();
        private NamedPipeClientStream _pipe;
        private Runspace _runspace;
        private IntPtr _console, _oldOwner;
        private long _oldPopup;
        private bool _lent;
        private volatile Request _current;
        private PowerShell _shell;
        private bool _connectTried;
        private volatile int _closing;
        private long _deadline = long.MaxValue;

        private EngineHost(IntPtr owner, bool demo) { _owner = owner; _demo = demo; }

        /// args: --engine pipeName parentPid ownerHwnd [--demo]
        public static int Run(string[] args)
        {
            int parentPid;
            long owner;
            if (args.Length < 4 || !int.TryParse(args[2], out parentPid) || !long.TryParse(args[3], out owner)) return 2;
            Native.SetErrorMode(0x0001 | 0x0002);                         // no Windows error boxes from a process nobody can see
            AppDomain.CurrentDomain.UnhandledException += delegate { Native.TerminateProcess(Native.GetCurrentProcess(), 3); };
            return new EngineHost(new IntPtr(owner), args.Contains("--demo")).Serve(args[1], parentPid);
        }

        private int Serve(string pipeName, int parentPid)
        {
            IntPtr parent = Native.OpenProcess(0x00100000 /* SYNCHRONIZE */, false, parentPid);
            if (parent == IntPtr.Zero) return 4;
            StartThread("parent watch", delegate { Native.WaitForSingleObject(parent, 0xFFFFFFFF); BeginShutdown(); });
            StartThread("watchdog", Watchdog);

            CreateHiddenConsole();
            SetTls();
            try
            {
                _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                _pipe.Connect(20000);
                uint serverPid;
                if (!Native.GetNamedPipeServerProcessId(_pipe.SafePipeHandle, out serverPid) || serverPid != (uint)parentPid) return 4;
            }
            catch (Exception) { return 4; }
            StartThread("pipe reader", ReadRequests);

            // Request id 0 is the start itself.
            try
            {
                OpenRunspace();
                Send(0, "result", JsonUtil.Serialize(new Dictionary<string, object> { { "Console", _console.ToInt64() } }));
            }
            catch (Exception ex)
            {
                SendError(0, "ENGINE_LOAD", "The engine could not load. " + ErrorText(ex));
                BeginShutdown();
            }

            foreach (Request r in _queue.GetConsumingEnumerable()) Execute(r);

            if (_connectTried)
            {
                SetDeadline(IdleGraceMs);
                try { Invoke(DisconnectCmd, "{}"); } catch (Exception) { }
            }
            // Ends every session and token with the process. No CLR shutdown: a module's leftover threads must not be able to hold it up.
            Native.TerminateProcess(Native.GetCurrentProcess(), 0);
            return 0;
        }

        // ------------------------------------------------------------ requests

        private void ReadRequests()
        {
            try
            {
                using (StreamReader reader = new StreamReader(_pipe, Utf8, false, 65536))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Dictionary<string, object> msg = JsonUtil.Parse(line) as Dictionary<string, object>;
                        if (msg == null) continue;
                        string cmd = msg["Cmd"] as string;
                        if (cmd == "cancel") CancelOpen();
                        else if (cmd == "later") LeaveCopies();
                        else if (cmd == DisconnectCmd) BeginShutdown();
                        else
                        {
                            object args, window;
                            msg.TryGetValue("Args", out args);
                            msg.TryGetValue("Window", out window);
                            Request r = new Request { Id = Convert.ToInt64(msg["Id"]), Cmd = cmd, ArgsJson = args == null ? "{}" : JsonUtil.Serialize(args), Window = new IntPtr(Convert.ToInt64(window)) };
                            lock (_gate)
                            {
                                if (_closing != 0) continue;
                                _open.Add(r);
                                _queue.Add(r);
                            }
                        }
                    }
                }
            }
            catch (Exception) { }          // pipe gone, or the other side does not speak our protocol: either way this process is done
            BeginShutdown();
        }

        /// Cancels what was sent before the cancel, also when it has not started yet.
        private void CancelOpen()
        {
            lock (_gate) foreach (Request r in _open) r.Cancelled = true;
        }

        private void LeaveCopies()
        {
            lock (_gate) foreach (Request r in _open) r.Later = true;
        }

        internal bool LaterRequested
        {
            get { Request r = _current; return _closing != 0 || (r != null && r.Later); }
        }

        internal bool CancelRequested
        {
            get { Request r = _current; return _closing != 0 || (r != null && r.Cancelled); }
        }

        internal void Emit(string json)
        {
            Request r = _current;
            string data = r == null ? null : OneLineJson(json);
            if (data != null) Send(r.Id, "event", data);
        }

        private void Execute(Request r)
        {
            lock (_gate)
            {
                if (_closing != 0) return;                                // nothing new starts once the app is gone
                _current = r;
            }
            try
            {
                if (r.Cmd == "connect") { _connectTried = true; CenterConsoleOnOwner(); }
                if (r.Window != IntPtr.Zero) Send(r.Id, "event", LendConsole(r.Window) ? "{\"WindowTaken\":true}" : "{\"WindowTaken\":false}");
                string result;
                try { result = OneLineJson(Invoke(r.Cmd, r.ArgsJson)); }
                finally { TakeConsoleBack(); }                            // before the answer: the app closes its window then
                if (result == null) SendError(r.Id, "BAD_REPLY", "The engine gave an answer that could not be read.");
                else Send(r.Id, "result", result);
            }
            catch (Exception ex)
            {
                string code = "ERROR", text = ErrorText(ex);
                Match m = Regex.Match(text, @"^\s*([A-Z][A-Z0-9_]+)\|(.*)$", RegexOptions.Singleline);
                if (m.Success) { code = m.Groups[1].Value; text = m.Groups[2].Value.Trim(); }
                if (ex is PipelineStoppedException) { code = "CANCELLED"; text = "Cancelled."; }
                SendError(r.Id, code, text.Length > 0 ? text : "The engine reported an error without any details.");
            }
            finally
            {
                lock (_gate) { _current = null; _open.Remove(r); }
            }
        }

        /// Returns the command's JSON. Warnings, progress, Write-Host and stray objects stay in the PowerShell object and are dropped with it.
        private string Invoke(string cmd, string argsJson)
        {
            using (PowerShell ps = PowerShell.Create())
            {
                ps.Runspace = _runspace;
                ps.AddCommand("Invoke-OffboardCommand").AddParameter("Cmd", cmd).AddParameter("ArgsJson", argsJson);
                lock (_gate) _shell = ps;
                try
                {
                    Collection<PSObject> output = ps.Invoke();
                    for (int i = output.Count - 1; i >= 0; i--)
                        if (output[i] != null && output[i].BaseObject is string) return (string)output[i].BaseObject;
                    if (ps.Streams.Error.Count > 0) throw new RuntimeException(ErrorText(ps.Streams.Error[0]));
                    return null;
                }
                finally { lock (_gate) _shell = null; }
            }
        }

        // ------------------------------------------------------------ replies

        private void Send(long id, string type, string dataJson)
        {
            byte[] line = Utf8.GetBytes("{\"Id\":" + id + ",\"Type\":\"" + type + "\",\"Data\":" + dataJson + "}\n");
            try { lock (_writeLock) _pipe.Write(line, 0, line.Length); }
            catch (Exception) { }                                         // the app is gone; the reader notices and shuts down
        }

        private void SendError(long id, string code, string message)
        {
            Send(id, "error", JsonUtil.Serialize(new Dictionary<string, object> { { "Code", code }, { "Message", message } }));
        }

        /// Null when it is not valid JSON. Line breaks can only be white space between tokens.
        private static string OneLineJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { JsonUtil.Parse(json); } catch (Exception) { return null; }
            return json.Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string ErrorText(Exception ex)
        {
            IContainsErrorRecord rec = ex as IContainsErrorRecord;
            return rec != null && rec.ErrorRecord != null ? ErrorText(rec.ErrorRecord) : ex.Message;
        }

        private static string ErrorText(ErrorRecord rec)
        {
            if (rec.ErrorDetails != null && !string.IsNullOrEmpty(rec.ErrorDetails.Message)) return rec.ErrorDetails.Message;
            Exception ex = rec.Exception;
            if (ex is MethodInvocationException && ex.InnerException != null) ex = ex.InnerException;
            return ex == null ? rec.ToString() : ex.Message;
        }

        // ------------------------------------------------------------ runspace

        private void OpenRunspace()
        {
            CleanModulePath();
            InitialSessionState iss = InitialSessionState.CreateDefault();
            iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
            iss.Variables.Add(new SessionStateVariableEntry("Bridge", new EngineBridge(this), "Link to the app", ScopedItemOptions.Constant));
            iss.Variables.Add(new SessionStateVariableEntry("ProgressPreference", ActionPreference.SilentlyContinue, ""));   // nobody sees it, and it makes downloads slow
            _runspace = RunspaceFactory.CreateRunspace(iss);
            _runspace.ApartmentState = ApartmentState.STA;
            _runspace.ThreadOptions = PSThreadOptions.ReuseThread;        // like powershell.exe: every command on the same STA thread
            _runspace.Open();
            // Demo must not be able to reach the real modules, even by mistake.
            if (_demo) Environment.SetEnvironmentVariable("PSModulePath", Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"));

            List<string> files = new List<string> { "Engine.Base.ps1", "Engine.Actions.ps1", "Engine.Copy.ps1", "Engine.Run.ps1" };
            if (_demo) files.Add("Demo.ps1");
            foreach (string file in files)
            {
                try
                {
                    using (Stream s = typeof(EngineHost).Assembly.GetManifestResourceStream(file))
                    using (StreamReader reader = new StreamReader(s, Encoding.UTF8, true))
                    using (PowerShell ps = PowerShell.Create())
                    {
                        ps.Runspace = _runspace;
                        ps.AddScript(reader.ReadToEnd(), false);          // false = global scope
                        ps.Invoke();
                        if (ps.Streams.Error.Count > 0) throw new RuntimeException(ErrorText(ps.Streams.Error[0]));
                    }
                }
                catch (Exception ex) { throw new InvalidOperationException(file + ": " + ErrorText(ex)); }
            }
        }

        /// When the app is started from PowerShell 7 it inherits module folders that break Windows PowerShell.
        private static void CleanModulePath()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            List<string> paths = (Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p.IndexOf(@"\PowerShell\", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            if (docs.Length > 0) paths.Add(Path.Combine(docs, @"WindowsPowerShell\Modules"));
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsPowerShell\Modules"));
            paths.Add(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"));
            Environment.SetEnvironmentVariable("PSModulePath", string.Join(";", paths.Select(p => p.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase)));
        }

        private static void SetTls()
        {
            SecurityProtocolType tls = SecurityProtocolType.Tls12;
            if (Environment.OSVersion.Version.Build >= 20348) tls |= (SecurityProtocolType)12288;     // TLS 1.3 where Windows supports it
            ServicePointManager.SecurityProtocol = tls;
        }

        // ------------------------------------------------------------ console

        /// Microsoft's sign-in needs a console window as its parent. The process is started hidden, so Windows creates the console hidden
        /// too and does not hand it to Windows Terminal.
        private void CreateHiddenConsole()
        {
            Native.AllocConsole();
            _console = Native.GetConsoleWindow();
            if (_console == IntPtr.Zero) return;
            Native.ShowWindow(_console, 0);
            Native.SetConsoleTitle("M365 Offboarder");
        }

        /// The sign-in dialog centres on its parent, so put the hidden console in the middle of the app window.
        private void CenterConsoleOnOwner()
        {
            if (_console == IntPtr.Zero) return;
            Native.Rect o, c;
            if (_owner == IntPtr.Zero || Native.IsIconic(_owner) || !Native.GetWindowRect(_owner, out o))
                if (!Native.SystemParametersInfo(0x0030 /* SPI_GETWORKAREA */, 0, out o, 0)) return;
            for (int i = 0; i < 2; i++)                                   // twice: the console resizes itself when it lands on a screen with another scale
                if (Native.GetWindowRect(_console, out c))
                    Native.SetWindowPos(_console, IntPtr.Zero, (o.Left + o.Right - (c.Right - c.Left)) / 2, (o.Top + o.Bottom - (c.Bottom - c.Top)) / 2, 0, 0,
                        0x0001 | 0x0004 | 0x0010 /* NOSIZE, NOZORDER, NOACTIVATE */);
        }

        /// Both modules take the root owner of the console as the parent of Microsoft's window. With the app's sign-in window there, Windows keeps Microsoft's
        /// window in front of it. It needs WS_POPUP too, or Windows does not look at the owner. If the modules would still get something else, all of it is undone
        /// and the answer is false.
        private bool LendConsole(IntPtr window)
        {
            if (_console == IntPtr.Zero) return false;
            lock (_consoleLock)
            {
                long style = Native.GetWindowLongPtr(_console, Native.GWL_STYLE).ToInt64();
                _oldPopup = style & Native.WS_POPUP;
                _oldOwner = Native.SetWindowLongPtr(_console, Native.GWLP_HWNDPARENT, window);
                Native.SetWindowLongPtr(_console, Native.GWL_STYLE, new IntPtr(unchecked((int)(style | Native.WS_POPUP))));
                _lent = true;
            }
            if (Native.GetAncestor(Native.GetConsoleWindow(), 3 /* GA_ROOTOWNER */) == window) return true;
            TakeConsoleBack();
            return false;
        }

        private void TakeConsoleBack()
        {
            lock (_consoleLock)
            {
                if (!_lent) return;
                _lent = false;
                Native.SetWindowLongPtr(_console, Native.GWLP_HWNDPARENT, _oldOwner);
                long style = Native.GetWindowLongPtr(_console, Native.GWL_STYLE).ToInt64();
                Native.SetWindowLongPtr(_console, Native.GWL_STYLE, new IntPtr(unchecked((int)(style & ~Native.WS_POPUP | _oldPopup))));
            }
        }

        // ------------------------------------------------------------ shutdown

        /// The pipe closed, the app asked for it, or the app died.
        private void BeginShutdown()
        {
            PowerShell stop = null;
            lock (_gate)
            {
                if (_closing != 0) return;
                _closing = 1;
                foreach (Request r in _open) r.Cancelled = true;
                SetDeadline(GraceMs(_current == null ? null : _current.Cmd));
                if (_current != null && _current.Cmd != "run") stop = _shell;
                _queue.CompleteAdding();
            }
            TakeConsoleBack();
            if (stop != null) try { stop.BeginStop(null, null); } catch (Exception) { }
        }

        internal static int GraceMs(string cmd)
        {
            return cmd == null ? IdleGraceMs : cmd == "run" ? RunGraceMs : cmd == "installModules" ? InstallGraceMs : OtherGraceMs;
        }

        private void SetDeadline(int ms) { Interlocked.Exchange(ref _deadline, (long)Native.GetTickCount64() + ms); }

        private void Watchdog()
        {
            while ((long)Native.GetTickCount64() < Interlocked.Read(ref _deadline)) Thread.Sleep(100);
            Native.TerminateProcess(Native.GetCurrentProcess(), 5);
        }

        private static void StartThread(string name, ThreadStart body)
        {
            new Thread(body) { IsBackground = true, Name = name }.Start();
        }
    }

    internal static class Native
    {
        internal const int GWL_STYLE = -16, GWLP_HWNDPARENT = -8;
        internal const long WS_POPUP = 0x80000000L;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("kernel32.dll")] internal static extern bool AllocConsole();
        [DllImport("kernel32.dll")] internal static extern IntPtr GetConsoleWindow();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool SetConsoleTitle(string title);
        [DllImport("kernel32.dll")] internal static extern uint SetErrorMode(uint mode);
        [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] internal static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll")] internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(IntPtr handle, uint ms);
        [DllImport("kernel32.dll")] internal static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        internal delegate bool WindowProc(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowProc proc, IntPtr data);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] internal static extern bool SystemParametersInfo(uint action, uint param, out Rect rect, uint winIni);
        [DllImport("user32.dll")] internal static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, int kind);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, int kind);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool EnableWindow(IntPtr window, bool enable);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] internal static extern bool AttachThreadInput(uint thread, uint to, bool attach);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr answer);
        [DllImport("user32.dll")] internal static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetSystemMenu(IntPtr window, bool revert);
        [DllImport("user32.dll")] internal static extern int EnableMenuItem(IntPtr menu, int item, int flags);
        [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);
        [DllImport("user32.dll")] internal static extern bool ShutdownBlockReasonDestroy(IntPtr window);
    }
}

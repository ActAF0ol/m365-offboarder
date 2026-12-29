using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;
using M365Offboarder.Views.Steps;

namespace M365Offboarder
{
    /// Options: --demo (no real tenant can be touched), --data <dir> (use another data folder), --shots <dir> (off-screen screenshots, development only)
    public partial class App : Application
    {
        private readonly string[] _args;
        public App(string[] args) { _args = args; InitializeComponent(); ShutdownMode = ShutdownMode.OnMainWindowClose; }

        public string Arg(string name)
        {
            int i = Array.IndexOf(_args, name);
            return i >= 0 && i + 1 < _args.Length ? _args[i + 1] : null;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += OnUnhandled;
            string data = Arg("--data");
            try
            {
                bool demo = Array.IndexOf(_args, "--demo") >= 0;
                // Demo mode has its own folder: a made-up tenant must never be remembered on a real client.
                // DoNotVerify: when the folder is offline, Windows would answer "" and the clients would land in some other folder.
                if (data == null) data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), demo ? "M365Offboarder Demo" : "M365Offboarder");
                if (!FirstWindow(data)) { Shutdown(); return; }
                AppState.Create(data, demo);
                ThemeManager.Apply();
                MainWindow w = new MainWindow();
                MainWindow = w;
                w.SourceInitialized += delegate { HwndSource.FromHwnd(new WindowInteropHelper(w).Handle).AddHook(SessionProc); };
                string shots = Arg("--shots");
                if (shots != null) { Dev.Shots.Prepare(w); w.Show(); Dev.Shots.Run(w, shots); }
                else w.Show();
            }
            catch (Exception ex) { StartFailed(ex, data); }
        }

        private bool _startFailed;

        /// Says why and ends. An invisible process would stay behind otherwise, and as "the first window" block every later start.
        private void StartFailed(Exception ex, string data)
        {
            _startFailed = true;
            if (_onlyWait != null) _onlyWait.Unregister(null);
            if (_only != null) _only.Dispose();                             // before the message: a second start must get its own answer
            string shots = Arg("--shots");
            try
            {
                if (shots != null) { Directory.CreateDirectory(shots); File.WriteAllText(Path.Combine(shots, "error.txt"), ex.ToString()); }
                else MessageBox.Show("M365 Offboarder can't start.\n\nReason: " + ex.GetBaseException().Message + "\n\nData folder: " + data
                    + "\n\nCheck that this folder can be opened and has free space, then start the app again. If it is on a network drive, connect to the network first.",
                    "M365 Offboarder", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
            Shutdown(1);
        }

        // ------------------------------------------------------------ Windows sign-out and restart

        private DispatcherTimer _stayTimer;
        private string _stayReason;                                         // the text Windows has from us now
        private DateTime _explained;

        /// Why Windows should not end the app now, or null. WPF ignores a refused close when the session ends, so OnClosing is no help here.
        private static string StayReason()
        {
            AppState s = AppState.Current;
            if (s == null) return null;
            if (s.IsRunning) return "An offboarding is still running. Its new passwords would be lost.";
            if (RunStep.UncopiedPasswords > 0) return "New passwords have not been copied yet. They would be lost.";
            if (SecretClipboard.Holds) return "A new password is still on the clipboard. Paste it somewhere safe first.";
            if (Views.ClientsPage.HasUnsavedEdits) return "Changes to a client have not been saved yet.";
            return null;
        }

        /// Windows asks each window by itself: WPF's own hidden one ends up here, the main window in SessionProc.
        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            if (Stay()) e.Cancel = true;
        }

        private IntPtr SessionProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0011 /* WM_QUERYENDSESSION */ && Stay()) handled = true;                                        // answer 0 = no
            else if (msg == 0x0016 /* WM_ENDSESSION */ && w != IntPtr.Zero) AppState.Current.KeepRunInHistory();        // it ends anyway
            return IntPtr.Zero;
        }

        private bool Stay()
        {
            TellWindows();
            if (_stayReason == null) return false;
            // "Shut down anyway" ends the app without another word, so History has to be right from here on.
            AppState.Current.KeepRunInHistory();
            if (_stayTimer == null)
            {
                _stayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _stayTimer.Tick += delegate { TellWindows(); };
            }
            _stayTimer.Start();
            if (DateTime.UtcNow - _explained > TimeSpan.FromSeconds(5))      // once, although every window is asked
            {
                _explained = DateTime.UtcNow;
                Dispatcher.BeginInvoke(new Action(delegate { MainWindow w = MainWindow as MainWindow; if (w != null) w.ExplainStay(); }));
            }
            return true;
        }

        /// Keeps the reason on Windows' shutdown screen true while that screen is open, and takes it back when nothing is left to lose.
        private void TellWindows()
        {
            if (MainWindow == null) return;
            string reason = StayReason();
            if (reason == null && _stayTimer != null) _stayTimer.Stop();
            if (reason == _stayReason) return;
            IntPtr hwnd = new WindowInteropHelper(MainWindow).Handle;
            if (reason == null) Native.ShutdownBlockReasonDestroy(hwnd); else Native.ShutdownBlockReasonCreate(hwnd, reason);
            _stayReason = reason;
        }

        // ------------------------------------------------------------ one window

        private EventWaitHandle _only;
        private RegisteredWaitHandle _onlyWait;

        /// One window per data folder: two would change each other's clients behind their backs. A second start brings the first window forward.
        private bool FirstWindow(string data)
        {
            string name;
            using (SHA256 sha = SHA256.Create())
                name = "Local\\M365Offboarder-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(data).TrimEnd('\\').ToUpperInvariant()))).Replace("-", "").Substring(0, 32);
            bool first;
            _only = new EventWaitHandle(false, EventResetMode.AutoReset, name, out first);
            if (!first) { Native.AllowSetForegroundWindow(-1); _only.Set(); return false; }
            _onlyWait = ThreadPool.RegisterWaitForSingleObject(_only, delegate { Dispatcher.BeginInvoke(new Action(ComeForward)); }, null, Timeout.Infinite, false);
            return true;
        }

        private void ComeForward()
        {
            if (MainWindow == null) return;
            if (MainWindow.WindowState == WindowState.Minimized) MainWindow.WindowState = WindowState.Normal;
            MainWindow.Activate();
        }

        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (_startFailed) { Environment.Exit(1); return; }            // closing a half-made window failed too
            EngineException engine = e.Exception as EngineException;
            if (engine != null && engine.Code == "CANCELLED") return;      // the technician disconnected or switched client; not an error
            try { File.AppendAllText(Path.Combine(AppState.Current.DataDir, "app-errors.log"), DateTime.Now.ToString("s") + " " + e.Exception + Environment.NewLine); } catch (Exception) { }
            if (AppState.Current != null) AppState.Current.Toast(ToastKind.Error, "Something went wrong: " + e.Exception.Message);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (AppState.Current != null && AppState.Current.Engine != null) AppState.Current.Engine.Dispose();
            base.OnExit(e);
        }
    }
}

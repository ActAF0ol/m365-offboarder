using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder.Views
{
    public partial class SettingsPage : UserControl
    {
        private bool _filling;

        public SettingsPage()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += delegate { ModuleCheck.Shared.Changed -= ShowModules; };
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ModuleCheck.Shared.Changed -= ShowModules;
            ModuleCheck.Shared.Changed += ShowModules;

            string theme = AppState.Current.Settings.Theme;
            _filling = true;
            ThemeLight.IsChecked = theme == "light";
            ThemeDark.IsChecked = theme == "dark";
            ThemeSystem.IsChecked = theme != "light" && theme != "dark";
            _filling = false;

            ShowFolder();
            DataPath.Text = AppState.Current.DataDir;
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            VersionText.Text = "Version " + v.ToString(v.Build > 0 || v.Revision <= 0 ? 3 : 4);
            bool demo = AppState.Current.DemoForced;
            DemoOn.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;
            DemoHint.Visibility = demo ? Visibility.Collapsed : Visibility.Visible;

            ShowModules();
            if (ModuleCheck.Shared.NeverChecked) ModuleCheck.Shared.Start(false);
        }

        private static bool Save()
        {
            try { AppState.Current.SaveSettings(); return true; }
            catch (Exception ex) { AppState.Current.Toast(ToastKind.Error, "Couldn't save your settings: " + ex.Message); return false; }
        }

        // ------------------------------------------------------------ theme

        private void Theme_Checked(object sender, RoutedEventArgs e)
        {
            if (_filling) return;
            AppState.Current.Settings.Theme = ThemeLight.IsChecked == true ? "light" : ThemeDark.IsChecked == true ? "dark" : "system";
            Save();
        }

        // ------------------------------------------------------------ output folder

        private static string DefaultRoot { get { return AppState.DefaultOutputRoot; } }
        private static string LocalRoot { get { return AppState.DefaultOutputRoot; } }

        private void ShowFolder()
        {
            string root = AppState.Current.Settings.OutputRoot ?? "";
            FolderPath.Text = root;
            string cloud = CloudFolders.Find(root);
            ResetFolder.Visibility = cloud != null || CloudFolders.Same(root, DefaultRoot) ? Visibility.Collapsed : Visibility.Visible;   // the warning has its own button
            CloudWarning.Visibility = cloud == null ? Visibility.Collapsed : Visibility.Visible;
            CloudText.Text = "This folder syncs to the cloud with OneDrive (" + Path.GetFileName(cloud ?? "") + "). Status files, snapshots of people's access and any saved new passwords would be uploaded, and reach everyone the folder is shared with.";
            UseLocal.Visibility = CloudFolders.Find(LocalRoot) == null ? Visibility.Visible : Visibility.Collapsed;
            UseLocal.ToolTip = LocalRoot;
        }

        private async void SetFolder(string path)
        {
            string old = AppState.Current.Settings.OutputRoot;
            if (CloudFolders.Same(path, old)) return;
            string problem = await Task.Run<string>(delegate { return CannotWrite(path); });
            if (problem != null) { AppState.Current.Toast(ToastKind.Error, "The app can't save files in " + path + ": " + problem); return; }
            AppState.Current.Settings.OutputRoot = path;
            if (!Save()) AppState.Current.Settings.OutputRoot = old;
            else AppState.Current.Toast(ToastKind.Success, "New runs are saved in " + path + ". Earlier files stay where they are.");
            ShowFolder();
        }

        /// Finding out now is better than in the middle of a run. Leaves nothing behind except the folder itself.
        private static string CannotWrite(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                string probe = Path.Combine(path, ".write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.DeleteOnClose)) { }
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        private void ChooseFolder_Click(object sender, RoutedEventArgs e)
        {
            string picked = FolderPicker.Pick(Window.GetWindow(this), "Choose where runs are saved", AppState.Current.Settings.OutputRoot);
            if (picked != null) SetFolder(picked);
        }

        private void ResetFolder_Click(object sender, RoutedEventArgs e) { SetFolder(DefaultRoot); }
        private void UseLocal_Click(object sender, RoutedEventArgs e) { SetFolder(LocalRoot); }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            string root = AppState.Current.Settings.OutputRoot;
            try { Directory.CreateDirectory(root); }                         // it only exists after the first run
            catch (Exception ex) { AppState.Current.Toast(ToastKind.Error, "Couldn't open " + root + ": " + ex.Message); return; }
            Report(RecordFiles.OpenFolder(root));
        }

        private void OpenData_Click(object sender, RoutedEventArgs e) { Report(RecordFiles.OpenFolder(AppState.Current.DataDir)); }
        private static void Report(string error) { if (error != null) AppState.Current.Toast(ToastKind.Warning, error); }

        // ------------------------------------------------------------ PowerShell modules

        private void ShowModules()
        {
            ModuleCheck m = ModuleCheck.Shared;
            bool missing = m.Modules != null && m.Modules.Any(x => !x.Installed);
            ModuleList.ItemsSource = m.Modules == null ? null : m.Modules.Select(x => new SettingsModuleRow(x)).ToList();
            ModuleList.Opacity = m.Busy ? 0.55 : 1;

            BusyPanel.Visibility = m.Busy ? Visibility.Visible : Visibility.Collapsed;
            BusyText.Text = m.Message ?? "";
            BusyBar.IsIndeterminate = m.Busy && m.Percent <= 0;
            BusyBar.Value = m.Percent;

            ModuleError.Visibility = m.Error == null || m.Busy ? Visibility.Collapsed : Visibility.Visible;
            ModuleErrorText.Text = m.Error ?? "";

            CheckButton.IsEnabled = !m.Busy;
            CheckButton.Content = m.Modules == null && m.Error == null ? "Check now" : "Check again";
            InstallButton.IsEnabled = !m.Busy;
            InstallButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
            InstallNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
            CheckedText.Text = m.Busy || m.CheckedAt == null ? "" : "Checked at " + m.CheckedAt.Value.ToString("t") + (AppState.Current.IsDemo ? " in demo mode" : "");
        }

        private void Check_Click(object sender, RoutedEventArgs e) { ModuleCheck.Shared.Start(false); }
        private void Install_Click(object sender, RoutedEventArgs e) { ModuleCheck.Shared.Start(true); }
    }

    public class SettingsModuleRow
    {
        public string Name { get; private set; }
        public string Purpose { get; private set; }
        public string Status { get; private set; }
        public string State { get; private set; }
        public string Glyph { get { return StateUi.Glyph(State); } }
        public string BrushKey { get { return StateUi.BrushKey(State); } }
        public string SoftKey { get { return StateUi.SoftBrushKey(State); } }

        public SettingsModuleRow(ModuleStatus m)
        {
            Name = m.Name;
            Purpose = m.Name == "Microsoft.Graph.Authentication" ? "Signs you in and changes accounts, groups and licenses"
                : m.Name == "ExchangeOnlineManagement" ? "Changes mailboxes, forwarding and automatic replies" : "";
            State = m.Installed ? "success" : "failed";
            bool other = !m.Installed && !string.IsNullOrEmpty(m.Version);
            Status = m.Installed ? "Version " + m.Version : other ? "Version " + m.Version + " is too " + (m.TooNew ? "new" : "old") + ", needs " + (m.InstallVersion ?? m.MinimumVersion) : "Not installed";
        }
    }

    /// One check or install at a time in its own short-lived engine process. It outlives the page, so leaving Settings doesn't break an installation.
    internal class ModuleCheck
    {
        public static readonly ModuleCheck Shared = new ModuleCheck();
        private const int CheckTimeoutMs = 90000;
        private bool _demo;

        public bool Busy { get; private set; }
        public string Message { get; private set; }
        public int Percent { get; private set; }
        public string Error { get; private set; }
        public List<ModuleStatus> Modules { get; private set; }
        public DateTime? CheckedAt { get; private set; }
        public event Action Changed;

        /// True until a check has ended for the current mode (demo and real results are not the same thing).
        public bool NeverChecked { get { return !Busy && ((CheckedAt == null && Error == null) || _demo != AppState.Current.IsDemo); } }

        public async void Start(bool install)
        {
            if (Busy) return;
            bool demo = AppState.Current.IsDemo;
            if (demo != _demo) { Modules = null; CheckedAt = null; }
            _demo = demo;
            Busy = true; Error = null;
            Tell(install ? "Getting ready to install" : "Checking this computer", 0);
            EngineClient engine = null;
            try
            {
                engine = new EngineClient(demo);
                Task start = engine.StartAsync();
                await InTime(start);
                Task<List<ModuleStatus>> check = engine.CheckModulesAsync();
                await InTime(check);
                List<ModuleStatus> found = check.Result ?? new List<ModuleStatus>();
                List<string> missing = found.Where(m => !m.Installed).Select(m => m.Name).ToList();
                if (install && missing.Count > 0)
                {
                    Modules = found;
                    Tell("Installing " + string.Join(" and ", missing) + ". This can take a few minutes.", 0);
                    found = await engine.InstallModulesAsync(missing, delegate(StatusEvent e) { if (Busy) Tell(string.IsNullOrEmpty(e.Message) ? Message : e.Message, e.Percent); }) ?? found;
                    if (found.Any(m => !m.Installed)) Error = "The installation ended, but " + string.Join(" and ", found.Where(m => !m.Installed).Select(m => m.Name)) + " still isn't available. Check the internet connection and try again.";
                    else AppState.Current.Toast(ToastKind.Success, "Microsoft's PowerShell modules are installed.");
                }
                Modules = found;
                CheckedAt = DateTime.Now;
            }
            catch (Exception ex) { Error = (install ? "The modules weren't installed. " : "Couldn't check the modules. ") + ex.Message; }
            finally
            {
                if (engine != null) try { engine.Dispose(); } catch (Exception) { }
                Busy = false;
            }
            Tell(null, 0);
        }

        /// Awaits the task (and rethrows its error), but not forever.
        private static async Task InTime(Task t)
        {
            if (await Task.WhenAny(t, Task.Delay(CheckTimeoutMs)) != t) throw new TimeoutException("Windows PowerShell didn't answer. Try again, or restart the app.");
            await t;
        }

        private void Tell(string message, int percent)
        {
            Message = message;
            Percent = percent;
            Action h = Changed; if (h != null) h();
        }
    }

    /// Which OneDrive (or synced SharePoint library) a folder belongs to. Only reads where OneDrive itself says it syncs.
    internal static class CloudFolders
    {
        public static bool Same(string a, string b) { return string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase); }

        private static string Normal(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            try { return Path.GetFullPath(p).TrimEnd('\\') + "\\"; } catch (Exception) { return p.TrimEnd('\\') + "\\"; }
        }

        /// The synced folder that contains the path, or null.
        public static string Find(string path)
        {
            string full = Normal(path);
            if (full == "") return null;
            foreach (string root in Roots())
                if (full.StartsWith(Normal(root), StringComparison.OrdinalIgnoreCase)) return root.TrimEnd('\\');
            string[] parts = full.TrimEnd('\\').Split('\\');               // OneDrive not signed in here, but the folder name is unmistakable
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Equals("OneDrive", StringComparison.OrdinalIgnoreCase) || parts[i].StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase))
                    return string.Join("\\", parts.Take(i + 1));
            return null;
        }

        private static List<string> Roots()
        {
            List<string> r = new List<string>();
            foreach (string name in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }) r.Add(Environment.GetEnvironmentVariable(name));
            Sub(@"Software\Microsoft\OneDrive\Accounts", "UserFolder", r);
            Sub(@"Software\SyncEngines\Providers\OneDrive", "MountPoint", r);
            return r.Where(x => !string.IsNullOrWhiteSpace(x) && x.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Sub(string key, string value, List<string> into)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    if (k == null) return;
                    foreach (string n in k.GetSubKeyNames())
                        using (RegistryKey s = k.OpenSubKey(n)) if (s != null) into.Add(s.GetValue(value) as string);
                }
            }
            catch (Exception) { }
        }
    }

    /// The normal Windows folder dialog. (.NET Framework only wraps the old tree view, which is the fallback.)
    internal static class FolderPicker
    {
        private const uint PickFolders = 0x20, ForceFileSystem = 0x40;
        private const int Cancelled = unchecked((int)0x800704C7);

        public static string Pick(Window owner, string title, string start)
        {
            IntPtr hwnd = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            try
            {
                IFileDialog d = Create(title, start);
                int hr = d.Show(hwnd);
                if (hr == Cancelled) return null;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                IShellItem item;
                d.GetResult(out item);
                return PathOf(item);
            }
            catch (COMException) { return PickOld(title, start); }
            catch (InvalidCastException) { return PickOld(title, start); }
        }

        internal static IFileDialog Create(string title, string start)
        {
            IFileDialog d = (IFileDialog)new FileOpenDialog();
            uint options;
            d.GetOptions(out options);
            d.SetOptions(options | PickFolders | ForceFileSystem);
            d.SetTitle(title);
            string at = start;
            try { while (!string.IsNullOrEmpty(at) && !Directory.Exists(at)) at = Path.GetDirectoryName(at); } catch (Exception) { at = null; }
            if (!string.IsNullOrEmpty(at))
            {
                Guid iid = typeof(IShellItem).GUID;
                IShellItem item;
                if (SHCreateItemFromParsingName(at, IntPtr.Zero, ref iid, out item) == 0) d.SetFolder(item);
            }
            return d;
        }

        internal static string PathOf(IShellItem item)
        {
            IntPtr p;
            item.GetDisplayName(0x80058000, out p);        // SIGDN_FILESYSPATH
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }

        private static string PickOld(string title, string start)
        {
            using (System.Windows.Forms.FolderBrowserDialog d = new System.Windows.Forms.FolderBrowserDialog { Description = title, SelectedPath = start ?? "" })
                return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? d.SelectedPath : null;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        /// The methods up to GetResult, in the order of the COM interface.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem item);
        }
    }
}

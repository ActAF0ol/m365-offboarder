// Installs, updates and removes the program. If something goes wrong or the technician stops it, everything is put back.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace M365OffboarderSetup
{
    /// Where things go. Tests use folders and a registry file of their own.
    internal class Places
    {
        public string ProgramFiles, StartMenu, Startup, Desktop, Windows, Beside;
        public RegistryKey Machine;
        public Action<string> AtRestart = delegate(string file) { MoveFileExW(file, null, 4); };       // Windows deletes the file at the next restart
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool MoveFileExW(string from, string to, uint flags);
        public static Places OfThisPc()
        {
            return new Places
            {
                ProgramFiles = Of(Environment.SpecialFolder.ProgramFiles), StartMenu = Of(Environment.SpecialFolder.CommonPrograms),
                Startup = Of(Environment.SpecialFolder.CommonStartup), Desktop = Of(Environment.SpecialFolder.CommonDesktopDirectory),
                Windows = Of(Environment.SpecialFolder.Windows), Beside = AppDomain.CurrentDomain.BaseDirectory,
                Machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            };
        }
        /// Also when the folder doesn't exist. Without that it would be "", and an icon would land in the current folder.
        private static string Of(Environment.SpecialFolder f) { return Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify); }

        public SecurityIdentifier Tester;       // only in tests: they have no administrator rights, so this user may write too
        /// A new folder outside Program Files. It would inherit from the drive that every user may change what is in it, and the uninstaller in it gets administrator rights.
        public void Guarded(string folder)
        {
            DirectorySecurity s = new DirectorySecurity(); s.SetAccessRuleProtection(true, false);
            Action<SecurityIdentifier, FileSystemRights> allow = delegate(SecurityIdentifier who, FileSystemRights what) { s.AddAccessRule(new FileSystemAccessRule(who, what, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow)); };
            allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl); allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
            allow(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute); if (Tester != null) allow(Tester, FileSystemRights.FullControl);
            Directory.CreateDirectory(folder, s);
        }
    }

    /// What the Apps list knows about the installed program. Only administrators can change it.
    internal class Entry
    {
        public string Folder, Version, Group;
        public bool OnDesktop;
        public string[] Clients = new string[0];

        public static Entry Read(Places at)
        {
            using (RegistryKey k = at.Machine.OpenSubKey(App.Key))
            {
                if (k == null) return null;
                string folder = Whole(k.GetValue("InstallLocation") as string);
                if (folder == null) return null;
                string group = k.GetValue("SetupGroup") as string;
                return new Entry
                {
                    Folder = folder, Version = k.GetValue("DisplayVersion") as string ?? "?", Group = Install.GoodName(group) ? group : null, OnDesktop = Equals(k.GetValue("SetupDesktop"), 1),
                    Clients = (k.GetValue("SetupClients") as string[] ?? new string[0]).Where(Install.GoodClient).ToArray()
                };
            }
        }
        /// A full path to a folder on a drive, or null. "C:" or "\\Tools" would be somewhere below the current folder.
        private static string Whole(string f)
        {
            if (f == null || f.Length < 4 || !char.IsLetter(f[0]) || f[1] != ':' || f[2] != '\\') return null;
            try { f = Path.GetFullPath(f).TrimEnd('\\'); } catch (Exception) { return null; }
            return f.Length > 3 ? f : null;
        }
    }

    internal class Install : IWork
    {
        private readonly Places _at;
        private readonly Func<string, Stream> _payload;
        private Entry _before;
        private bool _moved;                // an update into another folder than before
        private List<string> _clients;      // the client files next to the setup and, if the program moves, the installed ones
        public int PauseMs = 25;            // so that the bar can be followed with the eyes; the files are small

        public Install(Places at, Func<string, Stream> payload) { _at = at; _payload = payload; }

        public Choices Start()
        {
            _before = Entry.Read(_at);
            if (_before != null && !File.Exists(Path.Combine(_before.Folder, App.Exe))) _before.Version = null;     // somebody deleted the folder: a new installation, at the same place
            Choices c = new Choices { Folder = _before == null ? Path.Combine(_at.ProgramFiles, App.Name) : _before.Folder, Installed = _before == null ? null : _before.Version };
            if (_before != null) { c.Group = _before.Group ?? App.Name; c.OnDesktop = _before.OnDesktop; }
            c.CanOpen = SameUser();
            try
            {
                string beside = Path.Combine(_at.Beside, App.Clients);
                if (Directory.Exists(beside)) foreach (string f in Directory.GetFiles(beside, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) if (GoodClient(Path.GetFileName(f)) && new FileInfo(f).Length < 4 << 20) c.ClientFiles.Add(f);
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            return c;
        }

        public string Terms { get { using (StreamReader r = new StreamReader(_payload("LICENSE.txt"))) return r.ReadToEnd(); } }

        // ---- checks -----------------------------------------------------------------------------------------

        public string CheckFolder(ref string folder)
        {
            string f = (folder ?? "").Trim().Trim('"').Trim();
            if (f.Length == 0) return "Please type a folder, or click Browse and select one.";
            if (f.Length < 3 || !char.IsLetter(f[0]) || f[1] != ':' || (f[2] != '\\' && f[2] != '/')) return "Please type a full path on this computer, such as " + Path.Combine(_at.ProgramFiles, App.Name) + ".";
            try { f = Path.GetFullPath(f).TrimEnd('\\'); }
            catch (Exception) { return "This is not a valid folder name:\n\n" + f; }
            string rest = f.Length > 3 ? f.Substring(3) : "";
            if (rest.Length == 0) return "The program needs a folder of its own.  Please choose a folder on drive " + f.Substring(0, 2) + " and not the drive itself.";
            if (rest.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0 || rest.Split('\\').Any(p => !GoodName(p))) return "This is not a valid folder name:\n\n" + f;
            if (f.Length > 180) return "This path is too long.  Please choose a shorter one.";
            DriveInfo d = new DriveInfo(f.Substring(0, 1));
            if (!d.IsReady || d.DriveType != DriveType.Fixed) return "Please choose a folder on a hard disk of this computer.";
            if (Inside(f, _at.Windows)) return "Please don't install into the Windows folder.";
            foreach (string own in new[] { _at.ProgramFiles, _at.StartMenu, _at.Desktop }) if (Same(f, own)) return "The program needs a folder of its own, such as " + Path.Combine(_at.ProgramFiles, App.Name) + ".";
            if (File.Exists(f)) return "There is a file with this name already:\n\n" + f;
            try
            {
                // The own folder is always fine, also if a virus scanner took the exe away. Elsewhere a copy of the app may be there, but nothing of somebody else.
                bool own = Same(f, Path.Combine(_at.ProgramFiles, App.Name)) || (_before != null && Same(f, _before.Folder)), copy = File.Exists(Path.Combine(f, App.Exe));
                if (!own && Directory.Exists(f) && Directory.EnumerateFileSystemEntries(f).Any(x => !Leftover(x) && !(copy && Part(x))))
                    return "This folder has other files in it:\n\n" + f + "\n\nPlease choose an empty or a new folder.";
                long need = Total(null) * 2 + (5 << 20);
                if (d.AvailableFreeSpace < need) return "There is not enough free space on drive " + f.Substring(0, 2) + ".  Setup needs " + (need >> 20) + " MB.";
            }
            catch (UnauthorizedAccessException) { return "Setup can't open this folder:\n\n" + f; }
            catch (IOException ex) { return "Setup can't use this folder: " + ex.Message; }
            folder = f; return null;
        }

        public string CheckGroup(string group)
        {
            if (string.IsNullOrEmpty(group)) return "Please type a name for the Program Folder.";
            if (!GoodName(group) || group.Length > 60) return "This name can't be used for a Program Folder.  Please use a short name without \\ / : * ? \" < > |";
            if (Same(Path.Combine(_at.StartMenu, group), _at.Startup)) return "Programs in this folder start by themselves with Windows.  Please choose another name.";
            return null;
        }

        /// A folder where people without administrator rights could swap the program: a question for the technician. null = nobody can.
        public string Doubt(string folder)
        {
            if (Inside(folder, _at.ProgramFiles)) return null;
            const FileSystemRights Swap = FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership, Change = Swap | FileSystemRights.Delete;
            bool open = Open(folder, Change | FileSystemRights.WriteData | FileSystemRights.AppendData);
            // A folder above that somebody can rename is as bad. The drive itself has no other name.
            for (string f = Path.GetDirectoryName(folder); f != null && !open; f = Path.GetDirectoryName(f)) open = Open(f, Path.GetDirectoryName(f) == null ? Swap : Change);
            return open ? "Other people and programs on this computer can change this folder:\n\n" + folder + "\n\nThey could replace " + App.Name + ", which works with administrator accounts of your clients.  A folder in " + _at.ProgramFiles + " is safer." : null;
        }
        private static bool Open(string folder, FileSystemRights bad)
        {
            if (!Directory.Exists(folder)) return false;        // Setup makes it, and only administrators can change it
            try
            {
                DirectorySecurity s = Directory.GetAccessControl(folder, AccessControlSections.Access | AccessControlSections.Owner);
                if (!Trusted(s.GetOwner(typeof(SecurityIdentifier)))) return true;
                foreach (FileSystemAccessRule r in s.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                    if (r.AccessControlType == AccessControlType.Allow && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && !Trusted(r.IdentityReference) && (((int)r.FileSystemRights & 0x50000000) != 0 || (r.FileSystemRights & bad) != 0)) return true;
                return false;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (Exception) { return true; }                  // a drive without rights
        }
        private static bool Trusted(IdentityReference who)
        {
            SecurityIdentifier s = who as SecurityIdentifier;       // administrators, the system, the installer of Windows, and the owner, who is checked by itself
            return s != null && (s.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || s.IsWellKnown(WellKnownSidType.LocalSystemSid) || s.IsWellKnown(WellKnownSidType.CreatorOwnerSid) || s.Value == "S-1-3-4" || s.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        }

        /// One plain file or folder name.
        public static bool GoodName(string n)
        {
            if (string.IsNullOrEmpty(n) || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n != n.Trim() || n.EndsWith(".")) return false;
            string stem = n.Split('.')[0].TrimEnd().ToUpperInvariant();
            return !(stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])));
        }
        public static bool GoodClient(string n) { return GoodName(n) && n.Length < 120 && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase); }
        private static bool Same(string a, string b) { return string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        private static bool Inside(string a, string b) { return Same(a, b) || (a + "\\").StartsWith((b ?? "?").TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
        private static bool Leftover(string path) { string n = Path.GetFileName(path); return App.Files.Any(f => Same(n, f + ".new") || Same(n, f + ".old")); }
        private static bool Part(string path) { string n = Path.GetFileName(path); return Same(n, App.Clients) || App.Files.Any(f => Same(n, f)); }
        /// Whether both names lead to the same folder, also through a junction: a file that is made in one of them is in the other.
        private static bool SamePlace(string a, string b)
        {
            if (Same(a, b)) return true;
            string mark = "setup-" + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(Path.Combine(a, mark), ""); return File.Exists(Path.Combine(b, mark)); } finally { Drop(Path.Combine(a, mark)); }
        }
        internal static void Drop(string file) { if (!File.Exists(file)) return; if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }

        // ---- installing --------------------------------------------------------------------------------------

        private long Total(Choices c)
        {
            long n = 0; foreach (string f in App.Files) using (Stream s = _payload(f)) n += s.Length;
            if (c != null) foreach (string f in _clients) n += new FileInfo(f).Length;
            return n;
        }

        void IWork.Install(Choices c, Action<int, string> progress, Func<bool> cancelled, Func<string, bool> retry)
        {
            Stack<Action> undo = new Stack<Action>(); List<string> old = new List<string>();
            try
            {
                _clients = new List<string>(c.ClientFiles);
                if (_before != null && !Same(_before.Folder, c.Folder)) foreach (string n in _before.Clients) { string f = Path.Combine(_before.Folder, App.Clients, n); if (File.Exists(f) && !_clients.Any(x => Same(Path.GetFileName(x), n))) _clients.Add(f); }
                Free(Path.Combine(c.Folder, App.Exe), cancelled, retry);
                if (_before != null && !Same(_before.Folder, c.Folder)) Free(Path.Combine(_before.Folder, App.Exe), cancelled, retry);
                NewFolder(c.Folder, undo); _moved = _before != null && !SamePlace(c.Folder, _before.Folder);
                long all = Math.Max(1, Total(c)), done = 0;
                List<KeyValuePair<string, Func<Stream>>> files = new List<KeyValuePair<string, Func<Stream>>>();
                foreach (string f in App.Files) { string name = f; files.Add(new KeyValuePair<string, Func<Stream>>(name, () => _payload(name))); }
                foreach (string f in _clients) { string from = f; files.Add(new KeyValuePair<string, Func<Stream>>(App.Clients + "\\" + Path.GetFileName(from), () => File.OpenRead(from))); }
                if (_clients.Count > 0) NewFolder(Path.Combine(c.Folder, App.Clients), undo);

                // First all files under another name: up to here nothing of an older version has changed.
                foreach (KeyValuePair<string, Func<Stream>> f in files)
                {
                    string to = Path.Combine(c.Folder, f.Key), fresh = to + ".new";
                    Drop(fresh); undo.Push(delegate { File.Delete(fresh); });       // never write into a file that is there: it could have a second name somewhere else. (CreateNew fails in a junction on some PCs.)
                    using (Stream s = f.Value()) using (FileStream o = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] b = new byte[65536]; int n; long size = 0;
                        do
                        {
                            if (cancelled()) throw new Stopped();
                            n = s.Read(b, 0, b.Length); o.Write(b, 0, n); size += n; done += n;
                            progress((int)(90 * done / all), to); if (PauseMs > 0) Thread.Sleep(PauseMs);
                        } while (n > 0);
                        o.Flush(true); if (size != s.Length) throw new IOException("A file could not be copied completely.");
                    }
                }
                // Then each takes its place. The old file stays beside it until everything is done.
                foreach (KeyValuePair<string, Func<Stream>> f in files)
                {
                    string to = Path.Combine(c.Folder, f.Key), keep = to + ".old";
                    if (File.Exists(to))
                    {
                        Drop(keep); File.Move(to, keep); old.Add(keep);
                        undo.Push(delegate { File.Delete(to); File.Move(keep, to); });
                    }
                    else undo.Push(delegate { File.Delete(to); });
                    File.Move(to + ".new", to);
                }
                progress(94, "Program icons");
                Icons(c, undo);
                progress(97, "Entry in the list of apps");
                Register(c, undo);
                if (cancelled()) throw new Stopped();
            }
            catch (Exception ex)
            {
                List<string> left = new List<string>();
                while (undo.Count > 0) { Action back = undo.Pop(); try { back(); } catch (Exception bad) { left.Add(bad.Message); } }
                if (left.Count > 0) throw new SetupProblem((ex is Stopped ? "Setup was stopped, but" : Why(ex) + "\n\nAlso,") + " not everything could be put back.  Please run Setup again.\n\n" + left[0], ex);
                if (ex is Stopped) throw;
                throw new SetupProblem(Why(ex) + "\n\nNothing was installed or changed.", ex);
            }
            foreach (string f in old) Quiet(delegate { Drop(f); });
            if (_before != null) Quiet(delegate { Forget(c); });
            progress(100, c.Folder); if (PauseMs > 0) Thread.Sleep(PauseMs * 12);
        }

        private static string Why(Exception ex)
        {
            if (ex is SetupProblem) return ex.Message;
            if (ex is UnauthorizedAccessException || ex is SecurityException) return "Setup is not allowed to do this: " + ex.Message;
            return "Setup could not finish: " + ex.Message;
        }
        internal static void Quiet(Action what) { try { what(); } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (SecurityException) { } }

        /// Creates the folder with everything above it, and remembers what is new.
        private void NewFolder(string folder, Stack<Action> undo)
        {
            Stack<string> missing = new Stack<string>();
            for (string f = folder; f != null && !Directory.Exists(f); f = Path.GetDirectoryName(f)) missing.Push(f);
            while (missing.Count > 0) { string f = missing.Pop(); if (Inside(f, _at.ProgramFiles) || Inside(f, _at.StartMenu)) Directory.CreateDirectory(f); else _at.Guarded(f); undo.Push(delegate { Directory.Delete(f, false); }); }
        }

        /// Waits until the program is closed. It is never closed from here: it could be in the middle of a run.
        internal static void Free(string exe, Func<bool> cancelled, Func<string, bool> retry)
        {
            for (int look = 0; File.Exists(exe); look++)
            {
                try { using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return; }
                catch (UnauthorizedAccessException) { return; }             // a read-only file: whether it can be replaced shows later
                catch (IOException)
                {
                    if (cancelled()) throw new Stopped();
                    if (look % 4 < 3) { Thread.Sleep(250); continue; }      // a virus scanner can hold it for a moment
                    if (!retry(App.Name + " is still open.\n\nIf it is working on somebody, let it finish first.  Then close it and click Retry.")) throw new Stopped();
                }
            }
        }

        private Dictionary<string, string> Links(string folder, string group, bool desktop)
        {
            Dictionary<string, string> l = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); string menu = Path.Combine(_at.StartMenu, group);
            l[Path.Combine(menu, App.Name + ".lnk")] = App.Exe; l[Path.Combine(menu, App.Name + " README.lnk")] = App.Readme; l[Path.Combine(menu, "Uninstall " + App.Name + ".lnk")] = App.Remover;
            if (desktop) l[Path.Combine(_at.Desktop, App.Name + ".lnk")] = App.Exe;
            return l;
        }
        private void Icons(Choices c, Stack<Action> undo)
        {
            NewFolder(Path.Combine(_at.StartMenu, c.Group), undo);
            foreach (KeyValuePair<string, string> l in Links(c.Folder, c.Group, c.OnDesktop))
            {
                string file = l.Key; byte[] was = File.Exists(file) ? File.ReadAllBytes(file) : null;
                undo.Push(delegate { if (was == null) File.Delete(file); else if (!File.Exists(file) || !File.ReadAllBytes(file).SequenceEqual(was)) File.WriteAllBytes(file, was); });
                Shortcut.Make(file, Path.Combine(c.Folder, l.Value), c.Folder, l.Value == App.Exe ? "Offboards Microsoft 365 users" : l.Value == App.Remover ? "Removes " + App.Name + " from this computer" : "The guide of " + App.Name);
            }
        }

        private void Register(Choices c, Stack<Action> undo)
        {
            Dictionary<string, object> was = null; Dictionary<string, RegistryValueKind> kinds = new Dictionary<string, RegistryValueKind>();
            using (RegistryKey k = _at.Machine.OpenSubKey(App.Key)) if (k != null) { was = new Dictionary<string, object>(); foreach (string n in k.GetValueNames()) { was[n] = k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames); kinds[n] = k.GetValueKind(n); } }
            undo.Push(delegate
            {
                if (was == null) { _at.Machine.DeleteSubKeyTree(App.Key, false); return; }
                using (RegistryKey k = _at.Machine.CreateSubKey(App.Key)) { foreach (string n in k.GetValueNames()) if (!was.ContainsKey(n)) k.DeleteValue(n, false); foreach (string n in was.Keys) k.SetValue(n, was[n], kinds[n]); }
            });
            using (RegistryKey k = _at.Machine.CreateSubKey(App.Key))
            {
                string remover = "\"" + Path.Combine(c.Folder, App.Remover) + "\"";
                k.SetValue("DisplayName", App.Name); k.SetValue("DisplayVersion", App.Version); k.SetValue("DisplayIcon", Path.Combine(c.Folder, App.Exe));
                if (App.Publisher.Length > 0) k.SetValue("Publisher", App.Publisher); else k.DeleteValue("Publisher", false);
                k.SetValue("InstallLocation", c.Folder); k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
                k.SetValue("UninstallString", remover); k.SetValue("Readme", Path.Combine(c.Folder, App.Readme)); k.SetValue("Comments", "Offboards Microsoft 365 users");
                k.SetValue("EstimatedSize", (int)(Total(c) / 1024), RegistryValueKind.DWord); k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("SetupGroup", c.Group); k.SetValue("SetupDesktop", c.OnDesktop ? 1 : 0, RegistryValueKind.DWord);
                string[] clients = _clients.Select(f => Path.GetFileName(f)).ToArray();
                if (_before != null && !_moved) clients = clients.Union(_before.Clients, StringComparer.OrdinalIgnoreCase).ToArray();
                k.SetValue("SetupClients", clients, RegistryValueKind.MultiString);
            }
        }

        /// After an update to another folder, menu name or without the desktop icon: the old ones go.
        private void Forget(Choices c)
        {
            if (_before.Group != null)
            {
                Dictionary<string, string> now = Links(c.Folder, c.Group, c.OnDesktop);
                foreach (string f in Links(_before.Folder, _before.Group, _before.OnDesktop).Keys) if (!now.ContainsKey(f)) { string gone = f; Quiet(delegate { File.Delete(gone); }); }
                if (!Same(_before.Group, c.Group)) Quiet(delegate { Directory.Delete(Path.Combine(_at.StartMenu, _before.Group), false); });
            }
            if (_moved) Remove.Files(_before, new List<string>(), App.Files);
        }

        // ---- after the setup ---------------------------------------------------------------------------------

        /// Through the desktop, so that the program does not get the administrator rights of the setup.
        public void Open(string file) { using (Process.Start(new ProcessStartInfo(Path.Combine(_at.Windows, "explorer.exe"), "\"" + file + "\"") { UseShellExecute = false })) { } }

        /// Whether the setup runs under the account that is signed in. If not, a program opened from here would belong to the wrong account.
        private static bool SameUser()
        {
            IntPtr p; int n;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 5, out p, out n)) return true;
            try { return Same(Marshal.PtrToStringUni(p), Environment.UserName); } finally { WTSFreeMemory(p); }
        }
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr p, out int n);
        [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr p);
    }

    internal static class Remove
    {
        /// Removes what the setup installed and nothing else. Returns what could not be removed.
        public static List<string> Everything(Places at, Entry e, Action<int> done)
        {
            List<string> left = new List<string>();
            Files(e, left, App.Files.Where(f => f != App.Remover)); done(1);
            if (e.Group != null)
            {
                string menu = Path.Combine(at.StartMenu, e.Group);
                foreach (string n in new[] { App.Name, App.Name + " README", "Uninstall " + App.Name }) Gone(Path.Combine(menu, n + ".lnk"), left);
                Empty(menu);
            }
            done(2); if (e.OnDesktop) Gone(Path.Combine(at.Desktop, App.Name + ".lnk"), left);
            done(3); if (left.Count == 0) { Aside(at, Path.Combine(e.Folder, App.Remover)); Files(e, left, new[] { App.Remover }); }       // last: as long as something is left, the Apps list has to find it
            if (left.Count == 0) at.Machine.DeleteSubKeyTree(App.Key, false);         // otherwise it stays in the list, so that it can be tried again
            done(4); return left;
        }
        public static void Files(Entry e, List<string> left, IEnumerable<string> which)
        {
            foreach (string f in which) { Gone(Path.Combine(e.Folder, f), left); Gone(Path.Combine(e.Folder, f + ".old"), left); Gone(Path.Combine(e.Folder, f + ".new"), left); }
            string clients = Path.Combine(e.Folder, App.Clients);
            foreach (string f in e.Clients) Gone(Path.Combine(clients, f), left);
            Empty(clients); Empty(e.Folder);
        }
        /// Windows can't delete a program that runs, but it can move it: this uninstaller leaves its folder, and the file goes at the next restart.
        private static void Aside(Places at, string file)
        {
            if (!string.Equals(Assembly.GetEntryAssembly().Location, file, StringComparison.OrdinalIgnoreCase)) return;
            string name = "M365 Offboarder Uninstall " + Guid.NewGuid().ToString("N") + ".tmp";
            foreach (string folder in new[] { Path.Combine(at.Windows, "Temp"), Path.GetDirectoryName(Path.GetDirectoryName(file)) })
            {
                if (folder == null || !string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(file), StringComparison.OrdinalIgnoreCase)) continue;       // moving works on the same drive only
                string to = Path.Combine(folder, name);
                try { File.Move(file, to); at.AtRestart(to); return; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        private static void Gone(string file, List<string> left)
        {
            for (int i = 0; ; i++)
            {
                try { Install.Drop(file); return; }
                catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException)) throw; if (i >= 12) { left.Add(file); return; } Thread.Sleep(250); }       // the first window of the uninstaller needs a moment to close
            }
        }
        private static void Empty(string folder) { Install.Quiet(delegate { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder, false); }); }
    }

    internal static class Shortcut
    {
        public static void Make(string file, string target, string folder, string says)
        {
            IShellLinkW l = (IShellLinkW)new ShellLink();
            try { l.SetPath(target); l.SetWorkingDirectory(folder); l.SetDescription(says); ((IPersistFile)l).Save(file, true); }
            finally { Marshal.FinalReleaseComObject(l); }
        }
        public static string Target(string file)
        {
            IShellLinkW l = (IShellLinkW)new ShellLink();
            try { ((IPersistFile)l).Load(file, 0); System.Text.StringBuilder s = new System.Text.StringBuilder(520); l.GetPath(s, 520, IntPtr.Zero, 0); return s.ToString(); }
            finally { Marshal.FinalReleaseComObject(l); }
        }
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int n, IntPtr data, uint flags);
            void GetIDList(out IntPtr p); void SetIDList(IntPtr p);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int n); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int n); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int n); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short k); void SetHotkey(short k); void GetShowCmd(out int c); void SetShowCmd(int c);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder s, int n, out int i); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r); void Resolve(IntPtr h, uint f); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }
    }
}

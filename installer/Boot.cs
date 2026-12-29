// What the setup and the uninstaller have in common at their start.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyProduct("M365 Offboarder")]
[assembly: AssemblyVersion(M365OffboarderSetup.App.Version + ".0")]
[assembly: AssemblyFileVersion(M365OffboarderSetup.App.Version + ".0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace M365OffboarderSetup
{
    internal static class Boot
    {
        /// Runs one program: plain old controls, one at a time, and no error without words.
        public static int Run(string title, Action<Places> program)
        {
            SetDefaultDllDirectories(0x800);                    // Windows' own files come from Windows, not from the download folder
            Environment.CurrentDirectory = Environment.SystemDirectory;     // a folder that is in use as the current one can't be removed
            Application.SetCompatibleTextRenderingDefault(false);           // no EnableVisualStyles: the look of today would come through
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Ui.Scale = Math.Max(1f, g.DpiX / 96f);
            Design.Current = (Design)Activator.CreateInstance(Assembly.GetExecutingAssembly().GetTypes().Single(t => t.BaseType == typeof(Design)));
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Say.Ask(null, title, "Something went wrong: " + e.Exception.Message, 'x', "OK"); };
            Places at = Where();
            try
            {
                string missing = Missing(at);
                if (missing != null) { Say.Ask(null, title, missing, 'x', "OK"); return 2; }
                using (Mutex one = new Mutex(false, Lock()))
                {
                    bool mine; try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
                    if (!mine) { Say.Ask(null, title, "Setup or the uninstaller of " + App.Name + " is already open.", '!', "OK"); return 3; }
                    try { program(at); } finally { one.ReleaseMutex(); }
                }
                return 0;
            }
            catch (UnauthorizedAccessException ex) { Say.Ask(null, title, title + " is not allowed to do this: " + ex.Message, 'x', "OK"); return 1; }
            catch (Exception ex) { Say.Ask(null, title, "Something went wrong: " + ex.Message, 'x', "OK"); return 1; }
            finally { at.Machine.Dispose(); }
        }

        private static string Missing(Places at)
        {
            if (Environment.OSVersion.Version.Major < 10 || !Environment.Is64BitOperatingSystem) return App.Name + " needs the 64-bit version of Windows 10 or 11.";
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
            {
                object r = k == null ? null : k.GetValue("Release");
                if (!(r is int) || (int)r < 528040) return App.Name + " needs Microsoft .NET Framework 4.8.  Please install it with Windows Update or from Microsoft's website, then run this program again.";
            }
            return null;
        }

        public static Stream Payload(string name)
        {
            Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (s == null) throw new IOException("This file is damaged: " + name + " is missing in it.  Please get it again.");
            return s;
        }

#if TEST
        // Only in the builds that the tests make: every place is in a folder of the test, the registry is a file in it.
        private static string Lock() { return "M365 Offboarder Setup test " + Environment.GetEnvironmentVariable("SETUP_TEST").GetHashCode(); }
        private static Places Where() { return Sandbox.At(Environment.GetEnvironmentVariable("SETUP_TEST")); }
#else
        private static string Lock() { return App.Lock; }
        private static Places Where() { return Places.OfThisPc(); }
#endif
        [DllImport("kernel32.dll")] private static extern bool SetDefaultDllDirectories(uint flags);
    }
}

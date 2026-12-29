using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace M365Offboarder.Core
{
    /// Microsoft's Graph and Exchange modules each bring their own copy of the sign-in library, and both run in this one process.
    /// Left alone, Exchange is handed the older copy that Graph loaded first, and every sign-in ends with "Method not found: ... WithBroker".
    /// This hands both of them the newest copy, like a binding redirect would. It must be in place before the first module is imported:
    /// Graph's own handler answers with any version, and the first handler that answers wins.
    public static class SignInLibraries
    {
        private sealed class Library { public string File; public Version Version; }

        private static readonly string[] Names =
        {
            "Microsoft.Identity.Client", "Microsoft.Identity.Client.Broker", "Microsoft.Identity.Client.NativeInterop", "Microsoft.IdentityModel.Abstractions"
        };
        // Folders with copies for PowerShell 7. "net472" and the like are fine, "net8.0" and "netCore" are not.
        private static readonly Regex OtherRuntime = new Regex(@"[\\/](core|netcore[^\\/]*|net\d+\.\d+[^\\/]*)[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static volatile Dictionary<string, Library> _picked = new Dictionary<string, Library>();
        private static bool _listening;

        /// moduleFolders: the folders of the exact module versions that will be imported. Returns "name version file" for each library found.
        public static string[] Use(string[] moduleFolders)
        {
            Dictionary<string, Library> picked = new Dictionary<string, Library>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in moduleFolders ?? new string[0])
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                foreach (string name in Names)
                {
                    foreach (string file in Directory.GetFiles(folder, name + ".dll", SearchOption.AllDirectories))
                    {
                        if (OtherRuntime.IsMatch(file.Substring(folder.TrimEnd('\\', '/').Length))) continue;
                        Version version = VersionOf(file);
                        Library best;
                        if (version != null && (!picked.TryGetValue(name, out best) || version > best.Version)) picked[name] = new Library { File = file, Version = version };
                    }
                }
            }
            _picked = picked;
            if (!_listening) { AppDomain.CurrentDomain.AssemblyResolve += Resolve; _listening = true; }
            return picked.Select(p => p.Key + " " + p.Value.Version + " " + p.Value.File).ToArray();
        }

        private static Version VersionOf(string file)
        {
            try { return AssemblyName.GetAssemblyName(file).Version; }
            catch (Exception) { return null; }                            // not a .NET library, or damaged: importing the module will say so
        }

        private static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            try
            {
                AssemblyName wanted = new AssemblyName(e.Name);
                Library library;
                if (!_picked.TryGetValue(wanted.Name, out library)) return null;
                if (wanted.Version != null && wanted.Version > library.Version) return null;      // an older copy than asked for is the very problem
                return Assembly.LoadFrom(library.File);
            }
            catch (Exception) { return null; }                            // let the next handler try
        }
    }
}

namespace M365OffboarderSetup
{
    /// What this setup installs. The build puts the files into the exe under the same names.
    internal static class App
    {
        public const string Name = "M365 Offboarder", Exe = "M365Offboarder.exe", Readme = "README.txt", Remover = "Uninstall.exe", Version = "1.2.0";
        /// The name of the publisher for the Apps list and the agreement. Empty = the list shows none. build-setup.ps1 -Publisher fills it.
        public const string Publisher = "";
        public static readonly string[] Files = { Exe, Readme, "FIRST-REAL-TEST.txt", "LICENSE.txt", Remover };
        public const string Clients = "Clients", Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\M365 Offboarder", Lock = @"Global\M365 Offboarder Setup";
    }
}

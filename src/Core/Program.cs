using System;
using System.Runtime.CompilerServices;

namespace M365Offboarder.Core
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--engine") return EngineHost.Run(args);
            return RunUi(args);
        }

        // Separate, so the engine process never loads WPF.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunUi(string[] args) { return new App(args).Run(); }
    }
}
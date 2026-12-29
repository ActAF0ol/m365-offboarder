using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("M365 Offboarder Setup")]

namespace M365OffboarderSetup
{
    internal static class Setup
    {
        [STAThread]
        private static int Main()
        {
            return Boot.Run(App.Name + " Setup", delegate(Places at)
            {
                using (Backdrop back = new Backdrop(Screen.PrimaryScreen.WorkingArea))
                using (Wizard w = new Wizard(new Install(at, Boot.Payload)))
                {
                    back.Shown += delegate { w.ShowDialog(back); back.Close(); };
                    Application.Run(back);
                }
            });
        }
    }
}

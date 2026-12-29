using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("M365 Offboarder Uninstaller")]

namespace M365OffboarderSetup
{
    internal static class Uninstall
    {
        private const string Title = "Remove M365 Offboarder", Stays = "Your clients, settings, history and results stay on this computer.";

        [STAThread]
        private static int Main()
        {
            return Boot.Run(Title, delegate(Places at)
            {
                Entry e = Entry.Read(at);
                if (e == null) { Say.Ask(null, Title, App.Name + " is not installed on this computer.", 'i', "OK"); return; }
                if (!Say.Ask(null, "Confirm File Deletion", "Are you sure you want to completely remove " + App.Name + " and all of its components?\n\n" + Stays, '?', "&Yes", "&No")) return;
                try { Install.Free(System.IO.Path.Combine(e.Folder, App.Exe), () => false, text => Say.Ask(null, Title, text, '!', "&Retry", "Cancel")); }
                catch (Stopped) { return; }
                Application.Run(new Removing(at, e));
            });
        }
    }

    /// Shows what is being removed, line by line.
    internal class Removing : Old
    {
        private static readonly string[] Lines = { "Program files", "Program icons", "Desktop icon", "Entry in the list of apps" };
        private readonly Bitmap _icon = Design.Current.IconPicture(32);
        private readonly Words _says;
        private readonly Btn _ok;
        private int _done;
        private bool _over;

        public Removing(Places at, Entry e) : base("Remove Programs From Your Computer", 420, 268)
        {
            StartPosition = FormStartPosition.CenterScreen; ShowInTaskbar = true;
            Controls.Add(new Picture(_icon, 20, 40, false) { AccessibleName = "Icon" });
            Controls.Add(new Words("The uninstaller removes " + App.Name + " from your computer.  Please wait while each of the following components is removed...", 70, 40, 330, 42));
            _says = new Words("", 70, 168, 330, 56); Controls.Add(_says);
            _ok = new Btn("OK", 325, 233) { Enabled = false }; _ok.Click += delegate { Close(); }; Controls.Add(_ok); AcceptButton = _ok; CancelButton = _ok;
            Shown += delegate
            {
                Thread t = new Thread(delegate()
                {
                    List<string> left = null; string bad = null;
                    try { left = Remove.Everything(at, e, delegate(int n) { BeginInvoke((MethodInvoker)delegate { _done = n; Invalidate(); }); Thread.Sleep(350); }); }
                    catch (Exception ex) { bad = ex.Message; }
                    BeginInvoke((MethodInvoker)delegate { Over(left, bad); });
                }) { IsBackground = false };
                t.Start();
            };
        }
        private void Over(List<string> left, string bad)
        {
            _over = true; _ok.Enabled = true; _ok.Focus();
            _says.Text = bad != null ? "It could not be removed completely: " + bad
                : left.Count > 0 ? "Some files could not be removed.  Close all programs and try it again.  The first one is:\n" + left[0]
                : "Uninstall successfully completed.\nYour clients, settings and history are still in %APPDATA%\\M365Offboarder, the results in the folder \"M365 Offboarder\" of your user folder or where you chose in Settings.";
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); Graphics g = e.Graphics;
            for (int i = 0; i < Lines.Length; i++)
            {
                int y = 90 + i * 18;
                if (i < _done) for (int k = 0; k < 9; k++) { int h = k < 3 ? 5 + k : 10 - k; using (Brush b = new SolidBrush(Color.FromArgb(0, 128, 0))) g.FillRectangle(b, Ui.Px(72 + k), Ui.Px(y + h - 1), Math.Max(1, Ui.Px(1)), Ui.Px(3)); }
                Ui.Text(g, Lines[i] + "...", Ui.Box(90, y, 300, 16), Color.Black, i == _done && !_over ? Ui.Heavy : Ui.Letters, 0x820);
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (!_over && e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true; base.OnFormClosing(e); }
        protected override void Dispose(bool on) { if (on) _icon.Dispose(); base.Dispose(on); }
    }
}

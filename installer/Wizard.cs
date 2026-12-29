// The pages of the setup, in the order of the setups of 1995.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace M365OffboarderSetup
{
    /// What the technician chose.
    internal class Choices
    {
        public string Folder, Group = App.Name;
        public bool OnDesktop = true;
        public List<string> ClientFiles = new List<string>();      // files of the folder "Clients" next to the setup
        public string Installed;                                    // the version that is there already, or null
        public bool CanOpen = true;                                 // false: the setup runs under another account than the one that is signed in
    }

    /// Does the real work. The pages know only this.
    internal interface IWork
    {
        Choices Start();
        string Terms { get; }
        /// null = fine, otherwise what is wrong, in words for the technician.
        string CheckFolder(ref string folder);
        string CheckGroup(string group);
        /// null = fine, otherwise why another folder would be better. The technician decides.
        string Doubt(string folder);
        /// Throws Stopped after Cancel, and SetupProblem with a text for the technician. Whatever it throws, the PC is as it was before.
        void Install(Choices c, Action<int, string> progress, Func<bool> cancelled, Func<string, bool> retry);
        void Open(string file);
    }
    internal class Stopped : Exception { }
    internal class SetupProblem : Exception { public SetupProblem(string text, Exception inner) : base(text, inner) { } }

    internal enum Page { Welcome, Terms, Folder, Group, Ready, Copying, Done }

    /// The background, as large as the screen.
    internal class Backdrop : Old
    {
        private Bitmap _drawn;
        public Backdrop(Rectangle where) : base(App.Name + " Setup", 100, 100)
        {
            StartPosition = FormStartPosition.Manual; ShowInTaskbar = true; Bounds = where;
            Controls[0].Left = Width - Ui.Px(4) - Ui.Px(16);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int t = Ui.Px(3), top = t + Ui.Px(BarHeight) + Ui.Px(1); Rectangle r = new Rectangle(t, top, Width - 2 * t, Height - top - t);
            if (_drawn == null) { _drawn = new Bitmap(r.Width, r.Height); using (Graphics g = Graphics.FromImage(_drawn)) Design.Current.Backdrop(g, new Rectangle(0, 0, r.Width, r.Height), Ui.Scale, App.Name + " Setup"); }
            e.Graphics.DrawImageUnscaled(_drawn, r.Location);
        }
        protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.Style |= 0x20000; return p; } }       // a click in the taskbar can put it away
        protected override void Dispose(bool on) { if (on && _drawn != null) _drawn.Dispose(); base.Dispose(on); }
    }

    internal class Wizard : Old
    {
        private readonly IWork _work;
        public readonly Choices Chosen;
        private readonly List<Control> _page = new List<Control>();
        private readonly Bitmap _picture = Design.Current.PanelPicture(), _icon = Design.Current.IconPicture(32);
        public Btn Back, Next, Quit;
        public Field Folder, Group;
        public Tick Desktop, Readme, Launch;
        private Gauge _gauge; private Words _file;
        private volatile bool _cancel, _asking;
        private Thread _copy;
        public Page Current { get; private set; }
        public bool Finished { get; private set; }

        public Wizard(IWork work) : base("Welcome", 480, 358) { _work = work; Chosen = work.Start(); Go(Page.Welcome); }

        private void Add(Control c) { _page.Add(c); Controls.Add(c); }
        private Words Say1(string text, int x, int y, int w, int h) { Words t = new Words(text, x, y, w, h); Add(t); return t; }

        public void Go(Page page)
        {
            SuspendLayout();
            foreach (Control c in _page) { Controls.Remove(c); c.Dispose(); }
            _page.Clear(); Current = page; Folder = Group = null; Desktop = Readme = Launch = null; Back = Next = Quit = null; AcceptButton = null; CancelButton = null;
            const int X = 154, W = 308;
            if (page != Page.Terms && page != Page.Copying) Add(new Picture(_picture, 17, 38, true) { AccessibleName = "Picture" });
            switch (page)
            {
                case Page.Welcome:
                    Text = "Welcome"; Add(new Picture(_icon, X, 38, false) { AccessibleName = "Icon" });
                    Say1("Welcome to the " + App.Name + " Setup program.  This program will " + (Chosen.Installed == null ? "install " : "update ") + App.Name + " on your computer.", 204, 38, 258, 42);
                    Say1("It is strongly recommended that you exit all Windows programs before running this Setup program.", X, 98, W, 28);
                    Say1("Click Cancel to quit Setup and then close any programs you have running.  Click Next to continue with the Setup program.", X, 134, W, 40);
                    Say1("WARNING: This program is protected by copyright law and international treaties.", X, 194, W, 28);
                    Say1("Unauthorized reproduction or distribution of this program, or any portion of it, may result in severe civil and criminal penalties, and will be prosecuted to the maximum extent possible under law.", X, 230, W, 56);
                    Buttons(null, "&Next >", "Cancel"); break;
                case Page.Terms:
                    Text = "Software License Agreement"; Add(new Picture(_icon, 18, 34, false) { AccessibleName = "Icon" });
                    Say1("Please read the following License Agreement.  Press the PAGE DOWN key to see the rest of the agreement.", 64, 36, 398, 28);
                    Field f = new Field("License Agreement", _work.Terms.Replace("\r\n", "\n").Replace("\n", "\r\n"), 18, 76, 444, 182, true); Add(f);
                    Say1("Do you accept all the terms of the preceding License Agreement?  If you choose No, Setup will close.  To install " + App.Name + ", you must accept this agreement.", 18, 266, 444, 42);
                    Buttons("< &Back", "&Yes", "&No"); f.Text1.Select(0, 0); ActiveControl = f.Text1; break;
                case Page.Folder:
                    Text = "Choose Destination Location";
                    Say1("Setup will install " + App.Name + " in the following folder.", X, 38, W, 28);
                    Say1("To install to this folder, click Next.", X, 74, W, 16);
                    Say1("To install to a different folder, click Browse and select another folder.", X, 98, W, 28);
                    Say1("You can choose not to install " + App.Name + " by clicking Cancel to exit Setup.", X, 134, W, 28);
                    if (Chosen.Installed != null) Say1("Version " + Chosen.Installed + " is already on this computer.  Setup will replace it.  Your clients, settings and history stay as they are.", X, 174, W, 42);
                    Frame box = new Frame("Destination Folder", X, 236, W, 52); Folder = new Field("Destination Folder", Chosen.Folder, 10, 20, 206, 22, false); box.Controls.Add(Folder);
                    Btn browse = new Btn("B&rowse...", 222, 19); browse.Click += delegate { Browse(); }; box.Controls.Add(browse); Add(box);
                    Buttons("< &Back", "&Next >", "Cancel"); break;
                case Page.Group:
                    Text = "Select Program Folder";
                    Say1("Setup will add program icons to the Program Folder listed below.  It is a folder in the Start menu.  You may type a new folder name.  Click Next to continue.", X, 38, W, 56);
                    Say1("Program Folder:", X, 108, W, 16); Group = new Field("Program Folder", Chosen.Group, X, 124, W, 22, false); Add(Group);
                    Desktop = new Tick("Put an icon on the &desktop too", X, 164, W, Chosen.OnDesktop); Add(Desktop);
                    Buttons("< &Back", "&Next >", "Cancel"); break;
                case Page.Ready:
                    Text = "Start Copying Files";
                    Say1("Setup has enough information to start copying the program files.  If you want to review or change any settings, click Back.  If you are satisfied with the settings, click Next to begin copying files.", X, 38, W, 56);
                    Say1("Current Settings:", X, 104, W, 16); Field now = new Field("Current Settings", Summary(), X, 120, W, 172, true); Add(now); now.Text1.WordWrap = true;
                    Buttons("< &Back", "&Next >", "Cancel"); break;
                case Page.Copying:
                    Text = App.Name + " Setup"; Add(new Picture(_icon, 224, 60, false) { AccessibleName = "Icon" });
                    Say1("Copying program files...", 60, 128, 360, 16); _file = Say1("", 60, 148, 360, 16); _file.Path = true;
                    _gauge = new Gauge(60, 172, 360, 22); Add(_gauge); Buttons(null, null, "Cancel"); break;
                case Page.Done:
                    Text = "Setup Complete"; Finished = true;
                    Say1("Setup has finished " + (Chosen.Installed == null ? "installing " : "updating ") + App.Name + " on your computer.", X, 38, W, 28);
                    if (!Chosen.CanOpen) Say1("You find " + App.Name + " in the Start menu.", X, 78, W, 28);
                    else
                    {
                        Say1("Setup can open the README file and start " + App.Name + ".  Choose the options you want below.", X, 78, W, 28);
                        Readme = new Tick("Yes, I want to view the &README file.", X, 124, W, true); Add(Readme); Launch = new Tick("Yes, I want to &start " + App.Name + " now.", X, 148, W, true); Add(Launch);
                    }
                    Say1("Click Finish to complete Setup.", X, 270, W, 16);
                    Buttons(null, "Finish", null); break;
            }
            ResumeLayout(); Invalidate(); if (ActiveControl == null && Next != null) ActiveControl = Next;
        }

        /// Up to three buttons at the bottom right.
        private void Buttons(string back, string next, string quit)
        {
            int x = 386, y = 322;
            if (quit != null) { Quit = new Btn(quit, x, y); Quit.Click += delegate { Close(); }; Add(Quit); CancelButton = Quit; x -= 86; }
            if (next != null) { Next = new Btn(next, x, y); Next.Click += delegate { Forward(); }; Add(Next); AcceptButton = Next; x -= 75; }
            if (back != null) { Back = new Btn(back, x, y); Back.Left = Next.Left - Back.Width; Back.Click += delegate { Keep(); Go(Current - 1); }; Add(Back); }
            // the order of the Tab key: Back, Next, Cancel come after the page
            int i = 0; foreach (Control c in _page) if (!(c is Btn)) c.TabIndex = i++;
            foreach (Btn b in new[] { Back, Next, Quit }) if (b != null) b.TabIndex = i++;
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Ui.Line(e.Graphics, Ui.Px(17), Ui.Px(312), Width - 2 * Ui.Px(17)); }

        private void Keep()
        {
            if (Folder != null) Chosen.Folder = Folder.Text1.Text.Trim();
            if (Group != null) { Chosen.Group = Group.Text1.Text.Trim(); Chosen.OnDesktop = Desktop.Checked; }
        }
        private void Forward()
        {
            Keep();
            string wrong = Current == Page.Folder ? _work.CheckFolder(ref Chosen.Folder) : Current == Page.Group ? _work.CheckGroup(Chosen.Group) : null;
            if (wrong != null) { Say.Ask(this, Text, wrong, '!', "OK"); return; }
            string doubt = Current == Page.Folder ? _work.Doubt(Chosen.Folder) : null;
            if (doubt != null && Say.Ask(this, Text, doubt, '!', "&Another folder", "&Use it")) return;
            if (Current == Page.Done) { Finish(); return; }
            Go(Current + 1); if (Current == Page.Copying) Copy();
        }
        private void Browse()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "Choose the folder for " + App.Name + "." })
                if (d.ShowDialog(this) == DialogResult.OK) Folder.Text1.Text = string.Equals(Path.GetFileName(d.SelectedPath.TrimEnd('\\')), App.Name, StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, App.Name);
        }
        private string Summary()
        {
            string s = "Destination Folder:\n    " + Chosen.Folder + "\n\nProgram Folder:\n    " + Chosen.Group + "\n\nFiles:\n    " + App.Name + "\n    README and test guide\n    Uninstaller";
            if (Chosen.ClientFiles.Count > 0) s += "\n\nClients, from the folder next to Setup:"; foreach (string c in Chosen.ClientFiles) s += "\n    " + Path.GetFileNameWithoutExtension(c);
            return (s + "\n\nDesktop icon:\n    " + (Chosen.OnDesktop ? "Yes" : "No")).Replace("\n", "\r\n");
        }

        private void Copy()
        {
            _cancel = false;
            _copy = new Thread(delegate()
            {
                Exception bad = null;
                try { _work.Install(Chosen, delegate(int percent, string file) { Tell(delegate { if (Current == Page.Copying) { _gauge.Value = percent; _file.Text = file; } }); }, () => { while (_asking) Thread.Sleep(30); return _cancel; }, delegate(string text) { bool again = false; Tell(delegate { again = Say.Ask(this, Text, text, '!', "&Retry", "Cancel"); }); return again; }); }
                catch (Exception ex) { bad = ex; }
                Tell(delegate { _copy = null; Copied(bad); });
            }) { IsBackground = false, Name = "Copy" };
            _copy.SetApartmentState(ApartmentState.STA); _copy.Start();
        }
        private void Tell(MethodInvoker what) { try { Invoke(what); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } }
        private void Copied(Exception bad)
        {
            if (bad == null) { Go(Page.Done); return; }
            if (!(bad is Stopped)) { Say.Ask(this, "Setup", bad.Message, 'x', "OK"); Go(Page.Ready); return; }
            Finished = true; Close();
        }
        private void Finish()
        {
            bool readme = Readme != null && Readme.Checked, launch = Launch != null && Launch.Checked; Hide();
            if (launch) Run(App.Exe); if (readme) Run(App.Readme);
            Close();
        }
        private void Run(string file) { try { _work.Open(Path.Combine(Chosen.Folder, file)); } catch (Exception ex) { Say.Ask(null, "Setup", file + " could not be opened: " + ex.Message, '!', "OK"); } }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!Finished && !_cancel && e.CloseReason != CloseReason.WindowsShutDown)
            {
                _asking = true;         // the copying waits for the answer. Otherwise it could be finished before somebody has read the question.
                try
                {
                    e.Cancel = !Say.Ask(this, "Exit Setup", "Setup is not complete.  If you quit the Setup program now, " + App.Name + " will not be " + (Chosen.Installed == null ? "installed" : "updated") + ".\n\nYou may run the Setup program at a later time to complete the installation.", '?', "E&xit Setup", "&Resume");
                    if (!e.Cancel && _copy != null) { _cancel = true; e.Cancel = true; if (Quit != null) Quit.Enabled = false; }
                    else if (Finished) e.Cancel = true;         // Cancel came too late, in the last moment of the copying: the page that says so stays
                }
                finally { _asking = false; }
            }
            else if (_copy != null) { _cancel = true; e.Cancel = true; }
            base.OnFormClosing(e);
        }
        protected override void Dispose(bool on) { if (on) { _picture.Dispose(); _icon.Dispose(); } base.Dispose(on); }
    }
}

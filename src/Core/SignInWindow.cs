using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace M365Offboarder.Core
{
    /// "Microsoft sign-in": a small window of the app that is there while Connect waits for the technician. The engine makes it the parent of Microsoft's window
    /// (EngineHost.LendConsole). Windows then keeps Microsoft's window in front of this one, and this one in front of the app, whatever gets clicked, and its taskbar
    /// button brings all of them back. Microsoft's window blocks its parent: this one, and not the app, so Cancel there keeps working.
    /// It has a thread of its own. Windows ties the keyboard and mouse of windows that own each other together, across programs: on the app's thread, a click in the
    /// app would freeze it for as long as Microsoft's window doesn't answer. See also Small.Watch.
    internal sealed class SignInWindow
    {
        /// Replaced in tests that count.
        internal static Func<IntPtr> Foreground = Native.GetForegroundWindow;
        internal static Action<IntPtr> ToFront = delegate(IntPtr window) { Native.SetForegroundWindow(window); };

        private readonly Window _main;
        private readonly IntPtr _app;
        private Small _small;
        private bool _over;

        internal IntPtr Handle { get; private set; }
        internal Window Window { get { return _small; } }

        private SignInWindow(Window main) { _main = main; _app = new WindowInteropHelper(main).Handle; }

        /// Call on the UI thread. Null when there is nothing to wait for (certificate), no app window to put it over, or it can't be made. The sign-in then works
        /// without it.
        internal static Task<SignInWindow> OpenAsync(ClientProfile profile, IntPtr console, int engine)
        {
            Window app = Application.Current == null ? null : Application.Current.MainWindow;
            if (console == IntPtr.Zero || app == null || !app.IsVisible || profile == null || profile.AuthMode == "certificate") return Task.FromResult<SignInWindow>(null);
            SignInWindow w = new SignInWindow(app);
            Look look = new Look(app);
            TaskCompletionSource<SignInWindow> ready = new TaskCompletionSource<SignInWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread thread = new Thread(delegate()
            {
                try
                {
                    w._small = new Small(w._app, engine, profile, look);
                    w._small.Show();
                    w.Handle = w._small.Handle;
                }
                catch (Exception) { ready.TrySetResult(null); return; }
                ready.TrySetResult(w);
                Dispatcher.Run();
            });
            thread.IsBackground = true;
            thread.Name = "sign-in window";
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            app.Closed += w.App_Closed;
            return ready.Task;
        }

        private void App_Closed(object sender, EventArgs e) { Leave(); }

        /// What the engine is doing now.
        internal void Say(string text)
        {
            if (!_over && !string.IsNullOrEmpty(text)) _small.Dispatcher.BeginInvoke(new Action(delegate { _small.Status.Text = text; }));
        }

        /// The engine's answer: is this window the parent of Microsoft's? If not, that one opens the old way, behind the app and without a taskbar button.
        internal void Taken(bool parent)
        {
            if (!_over) _small.Dispatcher.BeginInvoke(new Action(delegate { _small.Parent_(parent); }));
        }

        internal const string InFront = "Microsoft's window opens on top of this one. If something covers it, click here or on \u201CMicrosoft sign-in\u201D in the taskbar.";
        internal const string Behind = "Microsoft's window may be behind the app. Move or minimize this app to find it.";

        /// Connect has ended, one way or the other. Does not wait for the window's thread, and never throws: the answer comes right after this.
        internal void Leave()
        {
            if (_over) return;
            _over = true;
            _main.Closed -= App_Closed;
            try
            {
                // Whoever disabled the app for a sign-in can be gone without enabling it again. A dialog of the app's own does that itself.
                if (!ComponentDispatcher.IsThreadModal && !Native.IsWindowEnabled(_app)) Native.EnableWindow(_app, true);
                if (Foreground() == Handle) ToFront(_app);                // only on from this window, never away from another program
                _small.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(_small.End));
            }
            catch (Exception) { }
        }

        /// The app's colours and font, for another thread.
        private sealed class Look
        {
            public readonly Brush Back, Ink, Ink2, Ink3;
            public readonly FontFamily Font;
            public Look(Window app)
            {
                Back = Find(app, "Surface", Brushes.White); Ink = Find(app, "Ink", Brushes.Black); Ink2 = Find(app, "Ink2", Ink); Ink3 = Find(app, "Ink3", Ink);
                FontFamily font = app.TryFindResource("UiFont") as FontFamily;
                Font = new FontFamily(font == null ? "Segoe UI" : font.Source);
            }
            private static Brush Find(Window app, string key, Brush other) { return ((app.TryFindResource(key) as Brush) ?? other).GetCurrentValueAsFrozen() as Brush; }
        }

        private sealed class Small : Window
        {
            public readonly TextBlock Status, Where;
            public IntPtr Handle;
            private readonly IntPtr _app;
            private readonly int _engine;
            private readonly DispatcherTimer _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            private bool _end, _loose, _parent = true;

            public Small(IntPtr app, int engine, ClientProfile profile, Look look)
            {
                _app = app;
                _engine = engine;
                new WindowInteropHelper(this).Owner = app;
                Title = "Microsoft sign-in";
                ShowInTaskbar = true;
                ShowActivated = false;                                    // the keyboard stays where it is
                WindowStartupLocation = Native.IsIconic(app) || Native.IsZoomed(app) ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
                ResizeMode = ResizeMode.NoResize;
                SizeToContent = SizeToContent.Height;
                Width = 440;
                UseLayoutRounding = true;
                Background = look.Back;
                FontFamily = look.Font;

                string who = string.IsNullOrEmpty(profile.TenantDomain) ? profile.Name : profile.Name + "  \u00B7  " + profile.TenantDomain;
                Status = Line("Getting the sign-in ready", 15, look.Ink, 4);
                Status.FontWeight = FontWeights.SemiBold;
                StackPanel panel = new StackPanel { Margin = new Thickness(24, 18, 24, 22) };
                panel.Children.Add(Line(who, 12, look.Ink3, 0));
                panel.Children.Add(Status);
                panel.Children.Add(Where = Line(InFront, 14, look.Ink, 10));
                panel.Children.Add(Line("This window closes by itself. To stop, choose Cancel in the main window.", 14, look.Ink2, 10));
                Content = panel;
                _watch.Tick += delegate { Watch(); };
            }

            private static TextBlock Line(string text, double size, Brush ink, double above)
            {
                return new TextBlock { Text = text, FontSize = size, Foreground = ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, above, 0, 0) };
            }

            public void End() { _end = true; Close(); }

            /// Not while Connect is going: Microsoft's window would lose its parent and could end up behind everything. The X is grey for the same reason.
            protected override void OnClosing(CancelEventArgs e)
            {
                if (!_end) e.Cancel = true;
                base.OnClosing(e);
            }

            protected override void OnClosed(EventArgs e)
            {
                base.OnClosed(e);
                _watch.Stop();
                Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }

            protected override void OnSourceInitialized(EventArgs e)
            {
                base.OnSourceInitialized(e);
                Handle = new WindowInteropHelper(this).Handle;
                FreeKeyboard();
                _watch.Start();
                Native.EnableMenuItem(Native.GetSystemMenu(Handle, false), 0xF060 /* SC_CLOSE */, 1 /* grey */);
                SolidColorBrush back = Background as SolidColorBrush;
                if (back == null) return;
                int dark = back.Color.R + back.Color.G + back.Color.B < 384 ? 1 : 0, colour = back.Color.R | back.Color.G << 8 | back.Color.B << 16;
                Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                Native.DwmSetWindowAttribute(Handle, 35, ref colour, 4);
            }

            /// Undoes the tie that Windows made between the two threads because of the owner. The order of the windows stays.
            private void FreeKeyboard()
            {
                uint pid;
                Native.AttachThreadInput(Native.GetCurrentThreadId(), Native.GetWindowThreadProcessId(_app, out pid), false);
            }

            public void Parent_(bool parent) { _parent = parent; Tell(); }

            /// Microsoft's window can also have no parent at all: Exchange's second try, when the first window didn't work.
            private void Tell()
            {
                string text = _parent && !Astray() ? InFront : Behind;
                if (Where.Text != text) Where.Text = text;
            }

            /// Does the engine show a window that doesn't belong to this one?
            private bool Astray()
            {
                bool found = false;
                Native.EnumWindows(delegate(IntPtr window, IntPtr none)
                {
                    uint pid;
                    Native.GetWindowThreadProcessId(window, out pid);
                    if (pid != _engine || !Native.IsWindowVisible(window)) return true;
                    while (window != IntPtr.Zero && window != Handle) window = Native.GetWindow(window, 4 /* GW_OWNER */);
                    found = window == IntPtr.Zero;
                    return !found;
                }, IntPtr.Zero);
                return found;
            }

            /// A click in the app moves every window that belongs to it, and waits for each of them. While Microsoft's doesn't answer, this one doesn't belong to the
            /// app, so that Cancel can always be clicked.
            private void Watch()
            {
                Tell();
                IntPtr top = Native.GetWindow(Handle, 6 /* GW_ENABLEDPOPUP */), answer;
                bool hangs = top != IntPtr.Zero && top != Handle && Native.SendMessageTimeout(top, 0, IntPtr.Zero, IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 400, out answer) == IntPtr.Zero
                    && (Marshal.GetLastWin32Error() == 1460 /* ERROR_TIMEOUT */ || Native.IsHungAppWindow(top));
                if (_end) return;
                // Windows hides this one when the app is minimized. It only brings back what belongs to the app when that is restored.
                if (!IsVisible && !Native.IsIconic(_app)) Show();
                if (hangs == _loose) return;
                _loose = hangs;
                Native.SetWindowLongPtr(Handle, Native.GWLP_HWNDPARENT, hangs ? IntPtr.Zero : _app);
                if (hangs) return;
                FreeKeyboard();
                // Back to right in front of the app, but not of other programs. Already in front of it: it stays, or it would go behind what the technician
                // brought it forward from.
                IntPtr above = Native.GetWindow(_app, 3 /* GW_HWNDPREV */);
                for (IntPtr h = above; h != IntPtr.Zero; h = Native.GetWindow(h, 3)) if (h == Handle) return;
                Native.SetWindowPos(Handle, above, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE, NOMOVE, NOACTIVATE */);
            }
        }
    }
}

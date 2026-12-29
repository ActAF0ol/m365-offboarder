using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using M365Offboarder.Controls;
using M365Offboarder.Core;

namespace M365Offboarder
{
    // The custom title bar: snap layouts, resizing, maximising inside the work area, dark frame, DPI.
    public partial class MainWindow
    {
        private const double TitleHeight = 40;
        private IntPtr _hwnd;
        private bool _maxPressed;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd).AddHook(FrameProc);      // after WindowChrome's own hook, so this one is asked first
            int round = 2;
            DwmSetWindowAttribute(_hwnd, 33, ref round, 4);     // rounded corners (Windows 11; ignored elsewhere)
            ApplyFrameColours();
            ApplyDpi();
            StateChanged += delegate { FitMaximised(); };
            SizeChanged += delegate { FitMaximised(); };
            LocationChanged += delegate { FitMaximised(); };
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyDpi();
            FitMaximised();
        }

        /// Windows must not go to sleep in the middle of a run. Call on the UI thread both times: Windows counts this per thread. The screen may turn off.
        private static void KeepAwake(bool on) { SetThreadExecutionState(on ? 0x80000001u /* continuous, system required */ : 0x80000000u); }

        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

        /// Asks for attention with the taskbar button only: it blinks a few times and stays lit until the window comes to the front. Never takes the focus.
        /// A window without a taskbar button, like in the tests, has nothing to flash. Replaced in tests that count.
        internal static Action<Window> Flash = delegate(Window w)
        {
            if (!w.ShowInTaskbar) return;
            FLASHWINFO f = new FLASHWINFO { cbSize = Marshal.SizeOf(typeof(FLASHWINFO)), hwnd = new WindowInteropHelper(w).Handle, dwFlags = 2 | 12 /* the taskbar button, until the window is in front */, uCount = 5 };
            FlashWindowEx(ref f);
        };

        private void ApplyDpi()
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            // Whole-pixel glyphs are sharper at 100%; on high-DPI screens true shapes look better
            TextOptions.SetTextFormattingMode(this, scale < 1.25 ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            TitleIcon.Source = AppIcon(16 * scale);
            FirstStartIcon.Source = AppIcon(64 * scale);
        }

        private static ImageSource AppIcon(double pixels)
        {
            BitmapDecoder d = BitmapDecoder.Create(new Uri("pack://application:,,,/M365Offboarder;component/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return d.Frames.OrderBy(f => f.PixelWidth).FirstOrDefault(f => f.PixelWidth >= pixels - 0.5) ?? d.Frames.OrderBy(f => f.PixelWidth).Last();
        }

        private void ApplyFrameColours()
        {
            if (_hwnd == IntPtr.Zero) return;
            int dark = ThemeManager.IsDark ? 1 : 0;
            DwmSetWindowAttribute(_hwnd, 20, ref dark, 4);
            SolidColorBrush rail = TryFindResource("Rail") as SolidColorBrush;
            if (rail == null) return;
            int colour = rail.Color.R | rail.Color.G << 8 | rail.Color.B << 16;
            DwmSetWindowAttribute(_hwnd, 35, ref colour, 4);
        }

        // ------------------------------------------------------------ system buttons

        private void OnMinimise(object sender, RoutedEventArgs e) { SystemCommands.MinimizeWindow(this); }
        private void OnMaximise(object sender, RoutedEventArgs e) { ToggleMaximised(); }
        private void OnClose(object sender, RoutedEventArgs e) { SystemCommands.CloseWindow(this); }

        private void ToggleMaximised()
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this);
        }

        /// A maximised window overhangs the screen by its invisible resize border. Inset the content by exactly that much.
        private void FitMaximised()
        {
            bool max = WindowState == WindowState.Maximized;
            Thickness inset = new Thickness(0);
            if (max)
            {
                RECT w;
                MONITORINFO m = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetWindowRect(_hwnd, out w) && GetMonitorInfo(MonitorFromWindow(_hwnd, 2), ref m))
                {
                    double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
                    inset = new Thickness(Math.Max(0, m.rcWork.Left - w.Left) / s, Math.Max(0, m.rcWork.Top - w.Top) / s,
                                          Math.Max(0, w.Right - m.rcWork.Right) / s, Math.Max(0, w.Bottom - m.rcWork.Bottom) / s);
                }
            }
            if (Root.Margin != inset) Root.Margin = inset;
            Chrome.CaptionHeight = TitleHeight + inset.Top;
            MaxButton.Content = max ? "\uE923" : "\uE922";
            AutomationProperties.SetName(MaxButton, max ? "Restore" : "Maximize");
        }

        // ------------------------------------------------------------ messages

        private IntPtr FrameProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTMAXBUTTON = 9;
            switch (msg)
            {
                case 0x0084: // WM_NCHITTEST
                {
                    long v = lParam.ToInt64();
                    Point p = PointFromScreen(new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF)));
                    if (WindowState == WindowState.Normal && p.Y >= 0 && p.Y < 5 && p.X >= 0 && p.X < ActualWidth)
                    {
                        handled = true;     // keep the top edge resizable, also above the system buttons
                        return new IntPtr(p.X < 10 ? HTTOPLEFT : p.X >= ActualWidth - 10 ? HTTOPRIGHT : HTTOP);
                    }
                    Point b = MaxButton.TranslatePoint(new Point(0, 0), this);
                    if (p.X >= b.X && p.X < b.X + MaxButton.ActualWidth && p.Y >= b.Y && p.Y < b.Y + MaxButton.ActualHeight)
                    {
                        handled = true;     // Windows 11 shows its snap layouts for this answer
                        return new IntPtr(HTMAXBUTTON);
                    }
                    break;
                }
                case 0x00A0: // WM_NCMOUSEMOVE
                    if (wParam.ToInt32() == HTMAXBUTTON)
                    {
                        if (!_maxPressed) MaxButton.Tag = "hover";
                        TRACKMOUSEEVENT t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = 0x12, hwndTrack = hwnd };
                        TrackMouseEvent(ref t);
                    }
                    else ReleaseMax();
                    break;
                case 0x02A2: // WM_NCMOUSELEAVE
                case 0x0200: // WM_MOUSEMOVE
                    ReleaseMax();
                    break;
                case 0x00A1: // WM_NCLBUTTONDOWN
                case 0x00A3: // WM_NCLBUTTONDBLCLK
                    if (wParam.ToInt32() == HTMAXBUTTON) { _maxPressed = true; MaxButton.Tag = "pressed"; handled = true; }
                    break;
                case 0x00A2: // WM_NCLBUTTONUP
                    if (wParam.ToInt32() == HTMAXBUTTON)
                    {
                        bool click = _maxPressed;
                        ReleaseMax();
                        handled = true;
                        if (click) ToggleMaximised();
                    }
                    break;
                case 0x0024: // WM_GETMINMAXINFO
                    LeaveRoomForHiddenTaskbar(hwnd, lParam);
                    break;
                case 0x001A: // WM_SETTINGCHANGE: Windows switched between light and dark
                    if (lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet" && (_s.Settings.Theme ?? "system") == "system")
                        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ThemeManager.Apply));
                    break;
            }
            return IntPtr.Zero;
        }

        private void ReleaseMax() { _maxPressed = false; if (MaxButton.Tag != null) MaxButton.Tag = null; }

        /// An auto-hiding taskbar can only slide in if a maximised window leaves it a sliver of the screen edge.
        private static void LeaveRoomForHiddenTaskbar(IntPtr hwnd, IntPtr lParam)
        {
            MONITORINFO m = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref m)) return;
            for (int edge = 0; edge < 4; edge++)        // left, top, right, bottom
            {
                APPBARDATA a = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)), uEdge = edge, rc = m.rcMonitor };
                if (SHAppBarMessage(0xB, ref a) == IntPtr.Zero) continue;
                MINMAXINFO i = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
                int over = -(edge == 0 || edge == 2 ? i.ptMaxPosition.X : i.ptMaxPosition.Y);
                int cut = Math.Max(0, over) + 2;
                if (edge == 0) { i.ptMaxPosition.X += cut; i.ptMaxSize.X -= cut; }
                else if (edge == 1) { i.ptMaxPosition.Y += cut; i.ptMaxSize.Y -= cut; }
                else if (edge == 2) i.ptMaxSize.X -= cut;
                else i.ptMaxSize.Y -= cut;
                Marshal.StructureToPtr(i, lParam, false);
                return;
            }
        }

        // ------------------------------------------------------------ Win32

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
        [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public int cbSize; public int dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }
        [StructLayout(LayoutKind.Sequential)] private struct FLASHWINFO { public int cbSize; public IntPtr hwnd; public int dwFlags; public int uCount; public int dwTimeout; }
        [StructLayout(LayoutKind.Sequential)] private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public int uCallbackMessage; public int uEdge; public RECT rc; public IntPtr lParam; }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
        [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO f);
        [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(int message, ref APPBARDATA data);
    }
}

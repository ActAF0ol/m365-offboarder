using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using M365Offboarder.Core;

namespace M365Offboarder.Dev
{
    /// Development only: renders the real window off-screen to PNG files, then exits. Edit Run() freely in your own copy.
    public static class Shots
    {
        public static void Prepare(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = 0; w.Width = 1200; w.Height = 780;
            w.ShowActivated = false; w.ShowInTaskbar = false;
        }

        public static async void Run(Window w, string dir)
        {
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string theme in new[] { "light", "dark" })
                {
                    AppState.Current.Settings.Theme = theme;
                    Controls.ThemeManager.Apply();
                    foreach (string page in new[] { "offboard", "clients", "history", "settings" })
                    {
                        AppState.Current.Navigate(page);
                        await Task.Delay(700);
                        Save((FrameworkElement)w.Content, Path.Combine(dir, theme + "-" + page + ".png"));
                    }
                }
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "error.txt"), ex.ToString()); }
            Application.Current.Shutdown();
        }

        public static void Save(FrameworkElement el, string path)
        {
            el.UpdateLayout();
            RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            DrawingVisual v = new DrawingVisual();
            using (DrawingContext c = v.RenderOpen())
            {
                Rect r = new Rect(0, 0, el.ActualWidth, el.ActualHeight);
                c.DrawRectangle((Brush)Application.Current.Resources["Bg"] ?? Brushes.White, null, r);
                c.DrawRectangle(new VisualBrush(el) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = r }, null, r);
            }
            bmp.Render(v);
            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream f = File.Create(path)) enc.Save(f);
        }
    }
}

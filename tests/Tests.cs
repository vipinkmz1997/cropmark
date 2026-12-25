using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cropmark
{
    /// <summary>Checks the editor on a made-up image. Pass a folder to also save pictures of the interface.</summary>
    static class Tests
    {
        static int failed;
        static void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }

        static BitmapSource Sample(int w, int h)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(20, 90, 120), Color.FromRgb(240, 200, 150), 60), null, new Rect(0, 0, w, h));
                dc.DrawRectangle(Brushes.White, null, new Rect(w * .12, h * .15, w * .76, h * .7));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(225, 232, 236)), null, new Rect(w * .12, h * .15, w * .76, h * .07));
                for (int i = 0; i < 6; i++)
                    dc.DrawText(new FormattedText("Sample line " + (i + 1) + " for testing the editor", System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, new Typeface("Segoe UI"), h * .045, Brushes.Black, 1), new Point(w * .16, h * (.27 + i * .09)));
            }
            var r = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            r.Render(dv);
            return ScreenGrabber.Crop(r, new Int32Rect(0, 0, w, h));
        }

        static byte[] Px(BitmapSource b, int x, int y) { var p = new byte[4]; b.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0); return p; }
        static bool Same(byte[] a, byte[] b) { return a[0] == b[0] && a[1] == b[1] && a[2] == b[2]; }
        static Mark M(Tool t, double s, params double[] p)
        {
            var m = new Mark { Kind = t, Color = Draw.Magenta, Size = s };
            for (int i = 0; i < p.Length; i += 2) m.Points.Add(new Point(p[i], p[i + 1]));
            return m;
        }
        static void Pump() { Dispatcher.CurrentDispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); }
        static void Shoot(FrameworkElement e, string dir, string name)
        {
            if (dir == null) return;
            var r = new RenderTargetBitmap((int)(e.ActualWidth * 1.5), (int)(e.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            r.Render(e);
            ScreenGrabber.WriteImage(r, Path.Combine(dir, name + ".png"));
        }

        [STAThread]
        static int Main(string[] args)
        {
            string shots = args.Length > 0 ? Path.GetFullPath(args[0]) : null;
            string tmp = Path.Combine(Path.GetTempPath(), "cropmark-test-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("CROPMARK_DATA", tmp);
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                var set = Settings.Load();
                set.Folder = Path.Combine(tmp, "out"); set.AutoCopy = false; set.KeepInTray = false;
                set.Save();
                Check("settings round trip", Settings.Load().Folder == set.Folder && !Settings.Load().AutoCopy);

                var main = new MainWindow(set);
                main.Win.ShowActivated = false; main.Win.ShowInTaskbar = false;
                main.Win.WindowStartupLocation = WindowStartupLocation.Manual; main.Win.Left = -9000; main.Win.Top = -9000;
                main.Win.Show(); Pump();
                main.ApplyTheme(false); Pump();
                Shoot(main.Win, shots, "empty-light");

                var img = Sample(1600, 1000);
                main.AddCapture(img); main.AddCapture(Sample(700, 900)); main.AddCapture(img); Pump();
                Capture c = main.Items[0];
                Check("each capture is saved under its own name", Directory.GetFiles(set.Folder).Length == 3 && !c.Dirty);
                var back = ScreenGrabber.ReadImage(c.Path, 0);
                Check("saved file has the same pixels", back.PixelWidth == 1600 && Same(Px(back, 777, 333), Px(img, 777, 333)));

                main.Stage.Commit(M(Tool.Box, 6, 300, 300, 700, 420));
                Check("box is drawn", c.Dirty && Same(Px(c.State.Flatten(), 500, 300), new byte[] { 0x74, 0, 0xE6 }));
                main.Stage.Commit(M(Tool.Arrow, 6, 1200, 700, 720, 440));
                main.Stage.Commit(M(Tool.Highlight, 6, 250, 450, 800, 510));
                main.Stage.Commit(M(Tool.Pen, 6, 900, 300, 950, 340, 1000, 290, 1050, 350));
                var text = M(Tool.Text, 6, 1000, 720); text.Text = "Look here"; main.Stage.Commit(text);
                main.Stage.Commit(M(Tool.Pixelate, 6, 240, 610, 900, 690));
                var p = c.State.Flatten();
                Check("pixelated blocks are uniform", Same(Px(p, 241, 611), Px(p, 254, 624)));
                Check("pixels outside are untouched", Same(Px(p, 1500, 50), Px(img, 1500, 50)));
                Pump(); Shoot(main.Win, shots, "editor-light");
                main.ApplyTheme(true); Pump(); Shoot(main.Win, shots, "editor-dark");
                main.SaveCurrent();
                Check("save clears the unsaved mark", !c.Dirty && Same(Px(ScreenGrabber.ReadImage(c.Path, 0), 500, 300), new byte[] { 0x74, 0, 0xE6 }));

                main.Stage.Commit(M(Tool.Crop, 1, 200, 200, 1000, 700));
                Check("crop changes the size", c.State.Image.PixelWidth == 800 && c.State.Image.PixelHeight == 500);
                Check("crop keeps the right pixels", Same(Px(c.State.Image, 300, 100), new byte[] { 0x74, 0, 0xE6 }));
                c.Go(c.At - 1);
                Check("undo restores the full image and saved state", c.State.Image.PixelWidth == 1600 && !c.Dirty);
                c.Go(0);
                Check("undo to the start gives the original", Same(Px(c.State.Flatten(), 500, 300), Px(img, 500, 300)));
                c.Push(c.State.Add(M(Tool.Box, 6, 1, 1, 50, 50)));
                Check("editing after undo stays unsaved", c.Dirty && c.At == 1);
                for (int i = 0; i < 60; i++) c.Push(c.State.Add(M(Tool.Box, 6, 1, 1, 50, 50)));
                Check("history is capped", c.History.Count == 40 && c.Dirty);

                string jpg = Path.Combine(tmp, "x.jpg");
                ScreenGrabber.WriteImage(img, jpg);
                Check("JPEG export", File.ReadAllBytes(jpg)[0] == 0xFF && File.ReadAllBytes(jpg)[1] == 0xD8);

                var again = new MainWindow(set);
                Check("recent captures reload", again.Items.Count == 3);

                // Selection overlay on the sample image, never on the real desktop.
                var shot = new DesktopShot { Image = img, Bounds = new Int32Rect(0, 0, 1600, 1000), Windows = new System.Collections.Generic.List<Int32Rect> { new Int32Rect(192, 150, 1216, 700) } };
                var area = new SelectionOverlay.Layer(shot, CaptureMode.Area);
                area.SetForTest(new Point(300, 250), new Point(1099, 749));
                Check("dragged area includes both end pixels", area.Target().Equals(new Int32Rect(300, 250, 800, 500)));
                area.SetForTest(new Point(1099, 749), new Point(300, 250));
                Check("dragging backwards selects the same area", area.Target().Equals(new Int32Rect(300, 250, 800, 500)));
                area.SetForTest(new Point(300, 250), new Point(1099, 749));
                var win = new SelectionOverlay.Layer(shot, CaptureMode.Window);
                win.SetForTest(new Point(0, 0), new Point(500, 500));
                Check("window under the pointer is picked", win.Target().Equals(new Int32Rect(192, 150, 1216, 700)));
                var g = new System.Windows.Controls.Grid { Background = new ImageBrush(img) };
                g.Children.Add(area);
                g.Measure(new Size(1600, 1000)); g.Arrange(new Rect(0, 0, 1600, 1000)); g.UpdateLayout();
                Shoot(g, shots, "overlay");
            }
            finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
            Console.WriteLine(failed == 0 ? "All checks passed" : failed + " failed");
            return failed;
        }
    }
}

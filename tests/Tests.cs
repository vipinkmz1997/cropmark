using System;
using System.IO;
using System.Linq;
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

        static void Wait(int ms)
        {
            var f = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); f.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(f);
        }
        static Window OpenBar() { foreach (Window w in Application.Current.Windows) if (w is RecordingBar) return w; return null; }
        static void Press(Window w, string text)
        {
            foreach (var c in ((System.Windows.Controls.Panel)w.Content).Children)
            {
                var b = c as System.Windows.Controls.Button;
                if (b != null && (string)b.Content == text) { b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return; }
            }
            throw new Exception("No button " + text);
        }
        static bool Near(Color c, int r, int g, int b) { return Math.Abs(c.R - r) < 16 && Math.Abs(c.G - g) < 16 && Math.Abs(c.B - b) < 16; }
        /// <summary>True if the corners and edges of the area show only the given colour, so no outline or control leaked in.</summary>
        static bool GrabHasNo(Int32Rect r, Color c)
        {
            var d = ScreenGrabber.Grab();
            var im = ScreenGrabber.Crop(d.Image, new Int32Rect(r.X - d.Bounds.X, r.Y - d.Bounds.Y, r.Width, r.Height));
            foreach (int x in new[] { 0, r.Width / 2, r.Width - 1 }) foreach (int y in new[] { 0, r.Height - 1 })
                { var p = Px(im, x, y); if (!Near(Color.FromRgb(p[2], p[1], p[0]), c.R, c.G, c.B)) return false; }
            return true;
        }
        static Color FrameAt(MediaPlayer m, double s)
        {
            m.Position = TimeSpan.FromSeconds(s); Wait(700);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawVideo(m, new Rect(0, 0, 500, 300));
            var b = new RenderTargetBitmap(500, 300, 96, 96, PixelFormats.Pbgra32);
            b.Render(dv);
            var p = Px(b, 60, 60);
            return Color.FromRgb(p[2], p[1], p[0]);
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

                // Record a coloured window of our own, with a pause in the middle.
                var patch = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
                    Background = new SolidColorBrush(Color.FromRgb(20, 160, 90)), WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, Width = 640, Height = 420 };
                patch.Show();
                Wait(400);
                IntPtr ph = new System.Windows.Interop.WindowInteropHelper(patch).Handle;
                Native.RECT pr; Native.DwmGetWindowAttribute(ph, 9, out pr, 16);
                var zone = new Int32Rect(pr.Left + 20, pr.Top + 20, 501, 301);
                // Wireless headphones take most of a second to wake, so play the tone once beforehand.
                using (var sp = new System.Media.SoundPlayer(SoundCheck.Tone(1.5))) { sp.Load(); sp.Play(); Wait(2600); }
                set.RecordSound = true;
                main.StartRecording(zone);
                Wait(800);
                using (var sp = new System.Media.SoundPlayer(SoundCheck.Tone(0.6))) { sp.Load(); sp.Play(); Wait(1000); }
                var bar = OpenBar();
                Shoot((FrameworkElement)bar.Content, shots, "recording-bar");
                bool absent = GrabHasNo(zone, Color.FromRgb(20, 160, 90));
                Press(bar, "Pause"); Wait(1000); Press(bar, "Resume"); Wait(1000);
                patch.Background = new SolidColorBrush(Color.FromRgb(200, 40, 40)); Wait(500);
                main.FinishRecording(); patch.Close(); Pump();
                Capture v = main.Items[0];
                Check("recording is saved and listed", v.Video && !v.Dirty && new FileInfo(v.Path).Length > 1000 && Directory.GetFiles(set.Folder, "*.partial.mp4").Length == 0);
                Check("controls stay out of the recorded area", absent);
                var player = new MediaPlayer { ScrubbingEnabled = true, Volume = 0 };
                bool opened = false; string bad = null;
                player.MediaOpened += delegate { opened = true; };
                player.MediaFailed += delegate(object s, ExceptionEventArgs e) { bad = e.ErrorException.Message; };
                player.Open(new Uri(v.Path)); player.Pause();
                for (int i = 0; i < 50 && !opened && bad == null; i++) Wait(100);
                double secs = SoundCheck.PictureLength(v.Path); // MediaPlayer only gives whole seconds
                Console.WriteLine("      " + (bad ?? player.NaturalVideoWidth + "x" + player.NaturalVideoHeight + ", " + secs.ToString("0.00") + " s, shown as " + v.Length));
                Check("video opens with even dimensions", player.NaturalVideoWidth == 500 && player.NaturalVideoHeight == 300);
                Check("the pause is left out", secs > 2.8 && secs < 4.2);
                Color a = FrameAt(player, 0.5), z = FrameAt(player, secs - 0.15);
                Console.WriteLine("      start " + a + ", end " + z);
                Check("video shows what was on screen", Near(a, 20, 160, 90) && Near(z, 200, 40, 40));
                player.Close();
                var tone = SoundCheck.Find(v.Path);
                Check("recording has a sound track as long as the picture", tone != null && Math.Abs(tone.Count * 0.05 - secs) < 0.25);
                if (tone != null)
                {
                    int from = tone.FindIndex(x => x > 60), to = tone.FindLastIndex(x => x > 60);
                    Console.WriteLine("      sound " + (tone.Count * 0.05).ToString("0.00") + " s, tone from " + (from * 0.05).ToString("0.00") + " to " + ((to + 1) * 0.05).ToString("0.00") + ", strongest " + tone.Max().ToString("0"));
                    Check("the tone is there at the right time", from * 0.05 > 0.6 && from * 0.05 < 1.3 && (to - from + 1) * 0.05 > 0.45 && (to - from + 1) * 0.05 < 0.8);
                }
                set.RecordSound = false;
                main.StartRecording(new Int32Rect(0, 0, 100, 100)); Wait(500); main.FinishRecording();
                Capture quiet = main.Items[0];
                Check("no sound track when the option is off", quiet.Path != v.Path && SoundCheck.Find(quiet.Path) == null);
                main.Items.Remove(quiet); File.Delete(quiet.Path);
                Shoot(main.Win, shots, "recording-dark");
                bool threw = false;
                var small = new Recorder(new Int32Rect(0, 0, 100, 100), Path.Combine(tmp, "x\\none.mp4"), false);
                small.Pause(); 
                try { Directory.Delete(Path.Combine(tmp, "x")); small.Start(); Wait(300); small.Stop(); } catch (Exception) { threw = true; }
                Check("a recording that can't be written reports an error", threw);

                var again = new MainWindow(set);
                Check("recent captures reload", again.Items.Count == 4 && again.Items[0].Video && again.Items[0].Thumb.PixelWidth > 100);
                again.Win.Close();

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

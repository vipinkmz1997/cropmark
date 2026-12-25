using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GDI = System.Drawing;

namespace Cropmark
{
    /// <summary>The timer, Pause and Stop controls, and the outline around the area being recorded.</summary>
    class RecordingBar : Window
    {
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

        readonly Recorder recorder;
        readonly List<Window> edges = new List<Window>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        readonly TextBlock time;
        readonly Button pause;
        readonly Ellipse dot;

        public RecordingBar(Recorder recorder, Int32Rect area, ResourceDictionary theme, Action stop)
        {
            this.recorder = recorder;
            Title = "Cropmark recording";
            Resources = theme;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
            SetResourceReference(BackgroundProperty, "Base");
            SetResourceReference(ForegroundProperty, "Ink");

            dot = new Ellipse { Width = 12, Height = 12, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, "Accent");
            time = new TextBlock { Text = "0:00", FontFamily = Draw.Readout, FontSize = 18, MinWidth = 52, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            pause = new Button { Content = "Pause", Style = (Style)theme["Solid"], MinWidth = 82 };
            pause.Click += delegate { if (recorder.Paused) recorder.Resume(); else recorder.Pause(); Tick(); };
            var end = new Button { Content = "Stop", Style = (Style)theme["Primary"], Margin = new Thickness(0), MinWidth = 70 };
            AutomationProperties.SetName(end, "Stop recording");
            end.Click += delegate { stop(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
            var sound = new TextBlock { Text = recorder.Sound ? "Sound on" : "No sound", FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            sound.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            foreach (UIElement e in new UIElement[] { dot, time, sound, pause, end }) row.Children.Add(e);
            Content = row;
            MouseLeftButtonDown += delegate { DragMove(); };

            SourceInitialized += delegate
            {
                IntPtr h = Prepare(this);
                Native.SetDwm(h, 33, 2);            // rounded corners
                SetWindowDisplayAffinity(h, 0x11);  // visible to the person, absent from the video
            };
            Loaded += delegate { Place(area); };
            timer.Tick += delegate { if (recorder.Error != null) stop(); else Tick(); };
            timer.Start();
            AddEdges(area);
            Closed += delegate { timer.Stop(); foreach (var e in edges) e.Close(); };
        }

        void Tick()
        {
            var t = recorder.Elapsed;
            time.Text = Format(t);
            pause.Content = recorder.Paused ? "Resume" : "Pause";
            dot.Opacity = recorder.Paused ? 0.35 : 1;
        }

        public static string Format(TimeSpan t) { return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }

        static IntPtr Prepare(Window w)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            return h;
        }

        /// <summary>Just below the area, or inside its bottom edge when there is no room.</summary>
        void Place(Int32Rect a)
        {
            IntPtr h = new WindowInteropHelper(this).Handle;
            Native.RECT r;
            Native.DwmGetWindowAttribute(h, 9, out r, 16);
            int w = r.Right - r.Left, t = r.Bottom - r.Top;
            var work = System.Windows.Forms.Screen.FromRectangle(new GDI.Rectangle(a.X, a.Y, a.Width, a.Height)).WorkingArea;
            int x = Math.Max(work.Left + 8, Math.Min(work.Right - w - 8, a.X + (a.Width - w) / 2));
            int y = a.Y + a.Height + 14;
            if (y + t > work.Bottom - 8) y = Math.Min(a.Y + a.Height, work.Bottom) - t - 14;
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        void AddEdges(Int32Rect a)
        {
            const int n = 3; // drawn outside the area, so never part of the video
            foreach (var r in new[] {
                new Int32Rect(a.X - n, a.Y - n, a.Width + 2 * n, n), new Int32Rect(a.X - n, a.Y + a.Height, a.Width + 2 * n, n),
                new Int32Rect(a.X - n, a.Y, n, a.Height), new Int32Rect(a.X + a.Width, a.Y, n, a.Height) })
            {
                Int32Rect at = r;
                var w = new Window
                {
                    Title = "Cropmark outline", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                    Topmost = true, Background = new SolidColorBrush(Draw.Magenta), WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = -9000, Width = 1, Height = 1
                };
                w.SourceInitialized += delegate
                {
                    IntPtr h = Prepare(w);
                    Native.SetDwm(h, 33, 1);
                    SetWindowDisplayAffinity(h, 0x11);
                };
                w.Show();
                Native.SetWindowPos(new WindowInteropHelper(w).Handle, Native.HWND_TOPMOST, at.X, at.Y, at.Width, at.Height, Native.SWP_NOACTIVATE);
                edges.Add(w);
            }
        }
    }
}

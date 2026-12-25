using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cropmark
{
    enum CaptureMode { Area, Window, Screen, Record }

    static class Draw
    {
        public static readonly Color Magenta = Color.FromRgb(0xE6, 0x00, 0x74);
        public static readonly FontFamily Readout = new FontFamily("Bahnschrift, Segoe UI");

        public static FormattedText Text(string s, double size, Brush b, Visual v)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Readout, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, b,
                VisualTreeHelper.GetDpi(v).PixelsPerDip);
        }

        /// <summary>Printer's crop marks: short lines just outside each corner.</summary>
        public static void CropMarks(DrawingContext dc, Rect r, Pen pen, double gap, double len)
        {
            foreach (double x in new[] { r.Left, r.Right })
                foreach (double y in new[] { r.Top, r.Bottom })
                {
                    double dx = x == r.Left ? -1 : 1, dy = y == r.Top ? -1 : 1;
                    dc.DrawLine(pen, new Point(x + dx * gap, y), new Point(x + dx * (gap + len), y));
                    dc.DrawLine(pen, new Point(x, y + dy * gap), new Point(x, y + dy * (gap + len)));
                }
        }
    }

    /// <summary>Shows the frozen desktop on every monitor and lets the person pick an area or a window.</summary>
    class SelectionOverlay : Window
    {
        const int EscId = 90;
        readonly DesktopShot shot;
        readonly Layer layer;
        HwndSource source;
        IntPtr handle;
        bool placing;
        public Int32Rect? Result;

        public SelectionOverlay(DesktopShot shot, CaptureMode mode)
        {
            this.shot = shot;
            Title = "Cropmark selection";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Top = 0; Width = Height = 100;
            Cursor = mode == CaptureMode.Window ? Cursors.Hand : Cursors.Cross;
            layer = new Layer(shot, mode);
            var g = new Grid();
            g.Children.Add(new Backdrop(shot.Image));
            g.Children.Add(layer);
            Content = g;
            SourceInitialized += delegate
            {
                IntPtr h = handle = new WindowInteropHelper(this).Handle;
                Native.SetDwm(h, 33, 1); // square corners
                Native.SetDwm(h, 3, 1);  // no open/close animation
                source = HwndSource.FromHwnd(h);
                source.AddHook(Hook);
                Place();
                // Registered globally because Windows may refuse to give us focus after a countdown.
                Native.RegisterHotKey(h, EscId, 0, 0x1B);
            };
            Loaded += delegate
            {
                Place();
                Activate();
                Native.SetForegroundWindow(handle);
            };
            Closed += delegate { Native.UnregisterHotKey(handle, EscId); };
        }

        void Place()
        {
            placing = true;
            Native.SetWindowPos(handle, Native.HWND_TOPMOST, shot.Bounds.X, shot.Bounds.Y,
                shot.Bounds.Width, shot.Bounds.Height, Native.SWP_SHOWWINDOW);
            placing = false;
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && w.ToInt32() == EscId) { handled = true; Finish(null); }
            // Changing monitor scale would resize us; go back to covering the whole desktop.
            if (msg == 0x02E0 && !placing) Dispatcher.BeginInvoke(new Action(Place), DispatcherPriority.Loaded);
            return IntPtr.Zero;
        }

        void Finish(Int32Rect? r) { Result = r; Close(); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            layer.Down();
            CaptureMouse();
        }
        protected override void OnMouseMove(MouseEventArgs e) { layer.Move(); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            ReleaseMouseCapture();
            var r = layer.Up();
            if (r.HasValue) Finish(r);
        }
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) { Finish(null); }

        class Backdrop : FrameworkElement
        {
            readonly BitmapSource img;
            public Backdrop(BitmapSource i) { img = i; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor); }
            protected override void OnRender(DrawingContext dc)
            {
                double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
                dc.DrawImage(img, new Rect(0, 0, img.PixelWidth / s, img.PixelHeight / s));
            }
            protected override void OnDpiChanged(DpiScale a, DpiScale b) { InvalidateVisual(); }
        }

        internal class Layer : FrameworkElement
        {
            readonly DesktopShot shot;
            readonly CaptureMode mode;
            readonly Brush dim = new SolidColorBrush(Color.FromArgb(120, 10, 18, 26));
            readonly Brush pill = new SolidColorBrush(Color.FromRgb(0x16, 0x24, 0x2E));
            readonly Brush accent = new SolidColorBrush(Draw.Magenta);
            Point cur; Point? start;

            public Layer(DesktopShot s, CaptureMode m) { shot = s; mode = m; cur = Pointer(); }

            Point Pointer()
            {
                Native.POINT p;
                Native.GetCursorPos(out p);
                return new Point(p.X - shot.Bounds.X, p.Y - shot.Bounds.Y);
            }

            public void Down() { cur = Pointer(); start = cur; InvalidateVisual(); }
            public void Move() { cur = Pointer(); InvalidateVisual(); }
            public Int32Rect? Up()
            {
                cur = Pointer();
                if (start == null) return null;
                Int32Rect r = Target();
                start = null;
                InvalidateVisual();
                // When recording, a click without a drag means the whole screen.
                if (mode == CaptureMode.Record && (r.Width < 5 || r.Height < 5)) return ScreenGrabber.MonitorAtCursor(shot);
                // A stray click in area mode is not a selection.
                if (r.IsEmpty || r.Width < 3 || r.Height < 3) return null;
                return r;
            }

            internal void SetForTest(Point a, Point b) { start = a; cur = b; InvalidateVisual(); }

            internal Int32Rect Target()
            {
                if (mode == CaptureMode.Window)
                {
                    foreach (var w in shot.Windows)
                        if (cur.X >= w.X && cur.Y >= w.Y && cur.X < w.X + w.Width && cur.Y < w.Y + w.Height) return w;
                    return Int32Rect.Empty;
                }
                if (start == null) return Int32Rect.Empty;
                // Include the pixel under the pointer at both ends.
                int l = (int)Math.Max(0, Math.Min(start.Value.X, cur.X)), t = (int)Math.Max(0, Math.Min(start.Value.Y, cur.Y));
                int r = (int)Math.Min(shot.Bounds.Width, Math.Max(start.Value.X, cur.X) + 1), b = (int)Math.Min(shot.Bounds.Height, Math.Max(start.Value.Y, cur.Y) + 1);
                return new Int32Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t));
            }

            protected override void OnDpiChanged(DpiScale a, DpiScale b) { InvalidateVisual(); }

            protected override void OnRender(DrawingContext dc)
            {
                double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
                dc.PushTransform(new ScaleTransform(1 / s, 1 / s)); // draw in physical pixels
                var full = new Rect(0, 0, shot.Bounds.Width, shot.Bounds.Height);
                Int32Rect t = Target();
                if (t.IsEmpty || t.Width == 0)
                {
                    dc.DrawRectangle(dim, null, full);
                }
                else
                {
                    var r = new Rect(t.X, t.Y, t.Width, t.Height);
                    dc.DrawGeometry(dim, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(r)));
                    var edge = r; edge.Inflate(1, 1);
                    dc.DrawRectangle(null, new Pen(accent, 2), edge);
                    Draw.CropMarks(dc, edge, new Pen(Brushes.White, 2), 6 * s, 14 * s);
                    Label(dc, t.Width + " × " + t.Height, new Point(r.Left, r.Bottom + 10 * s), s, r);
                }
                if (mode != CaptureMode.Window) Loupe(dc, s);
                if (start == null) Hint(dc, s);
                dc.Pop();
            }

            void Pill(DrawingContext dc, FormattedText f, Point at, double s)
            {
                dc.DrawRoundedRectangle(pill, null, new Rect(at.X, at.Y, f.Width + 20 * s, f.Height + 10 * s), 5 * s, 5 * s);
                dc.DrawText(f, new Point(at.X + 10 * s, at.Y + 5 * s));
            }

            void Label(DrawingContext dc, string text, Point at, double s, Rect r)
            {
                var f = Draw.Text(text, 14 * s, Brushes.White, this);
                if (at.Y + f.Height + 14 * s > shot.Bounds.Height) at.Y = Math.Max(4, r.Bottom - f.Height - 20 * s);
                Pill(dc, f, new Point(Math.Max(4, at.X), at.Y), s);
            }

            void Hint(DrawingContext dc, double s)
            {
                string text = mode == CaptureMode.Area ? "Drag to select an area. Esc to cancel."
                    : mode == CaptureMode.Record ? "Drag over the area to record, or click to record the whole screen. Esc to cancel."
                    : "Click the window you want. Esc to cancel.";
                var m = ScreenGrabber.MonitorAtCursor(shot);
                if (m.IsEmpty) return;
                var f = Draw.Text(text, 16 * s, Brushes.White, this);
                Pill(dc, f, new Point(m.X + (m.Width - f.Width) / 2 - 10 * s, m.Y + 28 * s), s);
            }

            void Loupe(DrawingContext dc, double s)
            {
                const int n = 15;                       // source pixels across
                double cell = Math.Round(8 * s), size = n * cell;
                double x = cur.X + 24 * s, y = cur.Y + 24 * s;
                if (x + size > shot.Bounds.Width) x = cur.X - 24 * s - size;
                if (y + size > shot.Bounds.Height) y = cur.Y - 24 * s - size;
                var box = new Rect(x, y, size, size);
                var br = new ImageBrush(shot.Image)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(cur.X - n / 2, cur.Y - n / 2, n, n),
                    Stretch = Stretch.Fill
                };
                RenderOptions.SetBitmapScalingMode(br, BitmapScalingMode.NearestNeighbor);
                dc.DrawRectangle(pill, null, box);
                dc.DrawRectangle(br, new Pen(Brushes.White, 2 * s), box);
                dc.DrawRectangle(null, new Pen(accent, 2 * s), new Rect(x + n / 2 * cell, y + n / 2 * cell, cell, cell));
            }
        }
    }

    /// <summary>A click-through countdown so menus and hover states can be set up first.</summary>
    class Countdown : Window
    {
        readonly TextBlock number;
        Countdown()
        {
            Title = "Cropmark countdown";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
            Width = 96; Height = 96;
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = SystemParameters.WorkArea.Bottom - Height - 32;
            number = new TextBlock
            {
                FontFamily = Draw.Readout, FontSize = 44, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x24, 0x2E)), BorderBrush = new SolidColorBrush(Draw.Magenta),
                BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(48), Child = number
            };
            SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                Native.SetDwm(h, 3, 1);
                Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE)
                    | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            };
        }

        public static async Task Run(int seconds)
        {
            var w = new Countdown();
            w.number.Text = seconds.ToString();
            w.Show();
            for (int i = seconds; i > 0; i--)
            {
                w.number.Text = i.ToString();
                await Task.Delay(1000);
            }
            w.Close();
        }
    }
}

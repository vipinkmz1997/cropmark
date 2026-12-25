using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cropmark
{
    enum Tool { Arrow, Box, Pen, Highlight, Text, Pixelate, Crop }

    /// <summary>One drawn annotation, in image pixels.</summary>
    class Mark
    {
        public Tool Kind; public Color Color; public double Size;
        public List<Point> Points = new List<Point>();
        public string Text;

        public Rect Bounds { get { return new Rect(Points[0], Points[Points.Count - 1]); } }

        public void Render(DrawingContext dc)
        {
            var brush = new SolidColorBrush(Color);
            var pen = new Pen(brush, Size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            Point a = Points[0], b = Points[Points.Count - 1];
            switch (Kind)
            {
                case Tool.Box:
                    dc.DrawRoundedRectangle(null, pen, Bounds, Size / 2, Size / 2);
                    break;
                case Tool.Highlight:
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, Color.R, Color.G, Color.B)), null, Bounds);
                    break;
                case Tool.Pen:
                    var g = new StreamGeometry();
                    using (var c = g.Open())
                    {
                        c.BeginFigure(a, false, false);
                        c.PolyLineTo(Points.Count > 1 ? Points.Skip(1).ToList() : new List<Point> { new Point(a.X + .1, a.Y) }, true, true);
                    }
                    dc.DrawGeometry(null, pen, g);
                    break;
                case Tool.Arrow:
                    Vector v = b - a;
                    if (v.Length < 1) return;
                    double head = Math.Min(Size * 4.5, v.Length);
                    v.Normalize();
                    var n = new Vector(-v.Y, v.X);
                    Point neck = b - v * head;
                    pen.EndLineCap = PenLineCap.Flat;
                    dc.DrawLine(pen, a, neck + v * head * .2);
                    var tri = new StreamGeometry();
                    using (var c = tri.Open())
                    {
                        c.BeginFigure(b, true, true);
                        c.LineTo(neck + n * head * .5, true, true);
                        c.LineTo(neck - n * head * .5, true, true);
                    }
                    dc.DrawGeometry(brush, new Pen(brush, Size * .4) { LineJoin = PenLineJoin.Round }, tri);
                    break;
                case Tool.Text:
                    dc.DrawText(new FormattedText(Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        Stage.TextFace, Stage.TextSize(Size), brush, 1.0), a);
                    break;
            }
        }
    }

    /// <summary>One step in the undo history. Immutable once created.</summary>
    class EditState
    {
        public BitmapSource Image;
        public Mark[] Marks = new Mark[0];

        public BitmapSource Flatten()
        {
            if (Marks.Length == 0) return Image;
            int w = Image.PixelWidth, h = Image.PixelHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(Image, new Rect(0, 0, w, h));
                foreach (var m in Marks) m.Render(dc);
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return ScreenGrabber.Crop(rtb, new Int32Rect(0, 0, w, h));
        }

        public EditState Add(Mark m) { return new EditState { Image = Image, Marks = Marks.Concat(new[] { m }).ToArray() }; }
        public EditState Crop(Int32Rect r) { return new EditState { Image = ScreenGrabber.Crop(Flatten(), r) }; }

        /// <summary>Replaces the pixels themselves with block averages, so the original is not in the saved file.</summary>
        public EditState Pixelate(Int32Rect r)
        {
            var src = Flatten();
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);
            int block = Math.Max(16, Math.Min(r.Width, r.Height) / 5);
            for (int by = r.Y; by < r.Y + r.Height; by += block)
                for (int bx = r.X; bx < r.X + r.Width; bx += block)
                {
                    int x2 = Math.Min(bx + block, r.X + r.Width), y2 = Math.Min(by + block, r.Y + r.Height);
                    long b = 0, g = 0, d = 0; int n = (x2 - bx) * (y2 - by);
                    for (int y = by; y < y2; y++) for (int x = bx; x < x2; x++)
                        { int i = y * stride + x * 4; b += px[i]; g += px[i + 1]; d += px[i + 2]; }
                    for (int y = by; y < y2; y++) for (int x = bx; x < x2; x++)
                        { int i = y * stride + x * 4; px[i] = (byte)(b / n); px[i + 1] = (byte)(g / n); px[i + 2] = (byte)(d / n); }
                }
            var o = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, stride);
            o.Freeze();
            return new EditState { Image = o };
        }
    }

    /// <summary>Shows the current capture between crop marks and handles drawing on it.</summary>
    class Stage : Canvas
    {
        public static readonly Typeface TextFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        public static double TextSize(double stroke) { return 10 + stroke * 4; }

        public static readonly DependencyProperty MarkBrushProperty = DependencyProperty.Register("MarkBrush", typeof(Brush), typeof(Stage),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush MarkBrush { get { return (Brush)GetValue(MarkBrushProperty); } set { SetValue(MarkBrushProperty, value); } }

        public bool ReadOnly;
        public Tool Tool = Tool.Arrow;
        public Color Ink = Draw.Magenta;
        public double Stroke = 5;
        public event Action<EditState> Edited;

        EditState state; Mark live; TextBox box; Point boxAt;
        double scale = 1; Rect view;

        public Stage()
        {
            ClipToBounds = true; Focusable = true; Background = Brushes.Transparent;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public void Show(EditState s)
        {
            DropText(false);
            live = null; state = s;
            InvalidateVisual();
        }

        public double Zoom { get { return scale * VisualTreeHelper.GetDpi(this).DpiScaleX; } }
        public bool IsTyping { get { return box != null; } }

        void Measure()
        {
            double w = state.Image.PixelWidth, h = state.Image.PixelHeight, pad = 34, dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            scale = Math.Min(1 / dpi, Math.Min(Math.Max(1, ActualWidth - pad * 2) / w, Math.Max(1, ActualHeight - pad * 2) / h));
            double x = Math.Round((ActualWidth - w * scale) / 2 * dpi) / dpi, y = Math.Round((ActualHeight - h * scale) / 2 * dpi) / dpi;
            view = new Rect(x, y, w * scale, h * scale);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (state == null || ActualWidth < 1) return;
            Measure();
            dc.DrawImage(state.Image, view);
            Draw.CropMarks(dc, view, new Pen(MarkBrush, 1.5), 7, 16);
            dc.PushClip(new RectangleGeometry(view));
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, view.X, view.Y));
            foreach (var m in state.Marks) m.Render(dc);
            if (live != null)
            {
                if (live.Kind == Tool.Crop || live.Kind == Tool.Pixelate)
                {
                    var r = live.Bounds;
                    if (live.Kind == Tool.Crop)
                        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(130, 10, 18, 26)), null, new CombinedGeometry(GeometryCombineMode.Exclude,
                            new RectangleGeometry(new Rect(0, 0, state.Image.PixelWidth, state.Image.PixelHeight)), new RectangleGeometry(r)));
                    dc.DrawRectangle(live.Kind == Tool.Pixelate ? new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)) : null,
                        new Pen(new SolidColorBrush(Draw.Magenta), 1.5 / scale), r);
                }
                else live.Render(dc);
            }
            dc.Pop(); dc.Pop();
        }

        Point ToImage(Point p)
        {
            return new Point(Math.Max(0, Math.Min(state.Image.PixelWidth, (p.X - view.X) / scale)),
                             Math.Max(0, Math.Min(state.Image.PixelHeight, (p.Y - view.Y) / scale)));
        }

        // Keep strokes a similar visual weight on small crops and 4K screens.
        double ImageStroke { get { return Stroke * Math.Max(1, state.Image.PixelWidth / 1600.0); } }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (state == null || ReadOnly || (box != null && box.IsMouseOver)) return;
            if (box != null) { DropText(true); e.Handled = true; return; }
            Focus();
            Point p = e.GetPosition(this);
            if (!view.Contains(p)) return;
            if (Tool == Tool.Text) { StartText(ToImage(p)); e.Handled = true; return; }
            live = new Mark { Kind = Tool, Color = Ink, Size = ImageStroke };
            live.Points.Add(ToImage(p));
            CaptureMouse();
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (state == null) return;
            Cursor = ReadOnly || !view.Contains(e.GetPosition(this)) ? Cursors.Arrow : Tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
            if (live == null) return;
            Point p = ToImage(e.GetPosition(this));
            if (live.Kind != Tool.Pen && live.Points.Count > 1) live.Points[1] = p; else live.Points.Add(p);
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (live == null) return;
            var m = live;
            live = null;
            ReleaseMouseCapture();
            Commit(m);
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { live = null; InvalidateVisual(); }

        internal void Commit(Mark m)
        {
            Rect b = m.Bounds;
            if (m.Kind == Tool.Crop || m.Kind == Tool.Pixelate)
            {
                int l = (int)Math.Floor(b.Left), t = (int)Math.Floor(b.Top);
                var r = new Int32Rect(l, t, (int)Math.Ceiling(b.Right) - l, (int)Math.Ceiling(b.Bottom) - t);
                if (r.Width < 4 || r.Height < 4) return;
                Push(m.Kind == Tool.Crop ? state.Crop(r) : state.Pixelate(r));
            }
            else if (m.Kind == Tool.Pen || m.Kind == Tool.Text || b.Width + b.Height >= 4) Push(state.Add(m));
        }

        void Push(EditState s) { state = s; if (Edited != null) Edited(s); InvalidateVisual(); }

        void StartText(Point at)
        {
            boxAt = at;
            box = new TextBox
            {
                FontFamily = TextFace.FontFamily, FontWeight = TextFace.Weight, FontSize = TextSize(ImageStroke) * scale,
                Foreground = new SolidColorBrush(Ink), CaretBrush = new SolidColorBrush(Ink), Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                BorderThickness = new Thickness(0), Padding = new Thickness(0), MinWidth = 40, AcceptsReturn = false
            };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { DropText(true); e.Handled = true; }
                if (e.Key == Key.Escape) { DropText(false); e.Handled = true; }
            };
            box.LostKeyboardFocus += delegate { DropText(true); };
            SetLeft(box, view.X + at.X * scale - 2); // the text box insets its text by 2
            SetTop(box, view.Y + at.Y * scale);
            Children.Add(box);
            box.Focus();
        }

        /// <summary>Ends text entry, keeping or discarding what was typed.</summary>
        public void DropText(bool keep)
        {
            if (box == null) return;
            var b = box;
            box = null;
            Children.Remove(b);
            if (!keep || b.Text.Trim().Length == 0) return;
            var m = new Mark { Kind = Tool.Text, Color = ((SolidColorBrush)b.Foreground).Color, Size = ImageStroke, Text = b.Text };
            m.Points.Add(boxAt);
            Push(state.Add(m));
        }
    }
}

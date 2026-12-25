using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GDI = System.Drawing;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Cropmark
{
    /// <summary>A frozen copy of the whole desktop. All coordinates are physical pixels from its top left.</summary>
    class DesktopShot
    {
        public BitmapSource Image;
        public Int32Rect Bounds;            // position on the virtual desktop
        public List<Int32Rect> Windows;     // topmost first, clipped to the image
    }

    static class ScreenGrabber
    {
        public static DesktopShot Grab()
        {
            int x = Native.GetSystemMetrics(76), y = Native.GetSystemMetrics(77);
            int w = Native.GetSystemMetrics(78), h = Native.GetSystemMetrics(79);
            var shot = new DesktopShot { Bounds = new Int32Rect(x, y, w, h) };
            shot.Windows = FindWindows(shot.Bounds);
            using (var bmp = new GDI.Bitmap(w, h, PixelFormat.Format32bppRgb))
            {
                using (var g = GDI.Graphics.FromImage(bmp))
                    g.CopyFromScreen(x, y, 0, 0, new GDI.Size(w, h), GDI.CopyPixelOperation.SourceCopy);
                var data = bmp.LockBits(new GDI.Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    shot.Image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * h, data.Stride);
                    shot.Image.Freeze();
                }
                finally { bmp.UnlockBits(data); }
            }
            return shot;
        }

        /// <summary>The monitor under the pointer, relative to the shot.</summary>
        public static Int32Rect MonitorAtCursor(DesktopShot shot)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            var b = System.Windows.Forms.Screen.FromPoint(new GDI.Point(p.X, p.Y)).Bounds;
            return Clip(b.X, b.Y, b.Right, b.Bottom, shot.Bounds);
        }

        public static BitmapSource Crop(BitmapSource src, Int32Rect r)
        {
            // Copy the pixels so the full desktop image can be released.
            int stride = r.Width * 4;
            var px = new byte[stride * r.Height];
            new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0).CopyPixels(r, px, stride, 0);
            var b = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, px, stride);
            b.Freeze();
            return b;
        }

        static Int32Rect Clip(int l, int t, int r, int b, Int32Rect d)
        {
            l = Math.Max(l, d.X); t = Math.Max(t, d.Y);
            r = Math.Min(r, d.X + d.Width); b = Math.Min(b, d.Y + d.Height);
            if (r <= l || b <= t) return Int32Rect.Empty;
            return new Int32Rect(l - d.X, t - d.Y, r - l, b - t);
        }

        static List<Int32Rect> FindWindows(Int32Rect desktop)
        {
            var found = new List<Int32Rect>();
            uint me = (uint)Process.GetCurrentProcess().Id;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) != 0) return true;
                var title = new StringBuilder(256);
                if (Native.GetWindowText(h, title, 256) == 0) return true;
                var cls = new StringBuilder(256);
                Native.GetClassName(h, cls, 256);
                if (cls.ToString() == "Progman" || cls.ToString() == "WorkerW") return true;
                Native.RECT r;
                if (Native.DwmGetWindowAttribute(h, 9, out r, 16) != 0) return true;
                var c = Clip(r.Left, r.Top, r.Right, r.Bottom, desktop);
                if (!c.IsEmpty && c.Width > 20 && c.Height > 20) found.Add(c);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static void WriteImage(BitmapSource img, string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            BitmapEncoder enc;
            if (ext == ".jpg" || ext == ".jpeg") enc = new JpegBitmapEncoder { QualityLevel = 92 };
            else enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Write beside the target first, so a failed save never damages an existing file.
            string tmp = path + ".tmp";
            try
            {
                using (var fs = File.Create(tmp)) enc.Save(fs);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        public static BitmapSource ReadImage(string path, int decodeHeight)
        {
            var b = new BitmapImage();
            using (var fs = File.OpenRead(path))
            {
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (decodeHeight > 0) b.DecodePixelHeight = decodeHeight;
                b.StreamSource = fs;
                b.EndInit();
            }
            b.Freeze();
            if (decodeHeight > 0) return b;
            return Crop(b, new Int32Rect(0, 0, b.PixelWidth, b.PixelHeight)); // normalises to 96 dpi
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using GDI = System.Drawing;

namespace Cropmark
{
    /// <summary>Records part of the desktop to an MP4 file, using the H.264 encoder built into Windows, with or without the computer's sound.</summary>
    class Recorder
    {
        const int Fps = 30;
        readonly Int32Rect area;            // physical pixels on the virtual desktop
        readonly string partial;
        readonly Stopwatch clock = new Stopwatch();
        readonly Thread thread;
        volatile bool stop;
        volatile Exception error;
        long frames;

        public readonly string Path;
        public readonly bool Sound;
        public System.Windows.Media.Imaging.BitmapSource Poster;
        public TimeSpan Elapsed { get { return clock.Elapsed; } }
        public bool Paused { get { return !clock.IsRunning; } }
        /// <summary>Set if recording ended on its own, for example because the disk filled up.</summary>
        public Exception Error { get { return error; } }

        public static bool CanRecord(Int32Rect r) { return r.Width >= 64 && r.Height >= 64; }

        public Recorder(Int32Rect desktopArea, string path, bool sound)
        {
            Sound = sound;
            // H.264 needs even dimensions.
            area = new Int32Rect(desktopArea.X, desktopArea.Y, desktopArea.Width & ~1, desktopArea.Height & ~1);
            Path = path;
            partial = System.IO.Path.ChangeExtension(path, ".partial.mp4");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            thread = new Thread(Run) { IsBackground = true, Name = "Recorder", Priority = ThreadPriority.AboveNormal };
            thread.SetApartmentState(ApartmentState.MTA);
        }

        public void Start() { clock.Start(); thread.Start(); }
        public void Pause() { clock.Stop(); }
        public void Resume() { clock.Start(); }

        /// <summary>Finishes the file. Throws if there is no usable recording.</summary>
        public void Stop()
        {
            stop = true;
            thread.Join();
            clock.Stop();
            if (frames > 0 && File.Exists(partial) && error == null) { File.Move(partial, Path); return; }
            try { File.Delete(partial); } catch (IOException) { }
            throw error ?? new InvalidOperationException("Nothing was recorded.");
        }

        void Run()
        {
            IMFSinkWriter writer = null;
            bool started = false;
            try
            {
                MF.Check(MF.MFStartup(0x20070, 0));
                started = true;
                int stream, soundStream;
                writer = Open(out stream, out soundStream);
                Capture(writer, stream, soundStream);
                if (frames > 0) MF.Check(writer.DoFinalize());
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                if (writer != null) Marshal.ReleaseComObject(writer);
                if (started) MF.MFShutdown();
            }
        }

        IMFSinkWriter Open(out int stream, out int soundStream)
        {
            IMFSinkWriter w;
            MF.Check(MF.MFCreateSinkWriterFromURL(partial, IntPtr.Zero, IntPtr.Zero, out w));
            // About 0.1 bits per pixel keeps text readable without huge files.
            long rate = Math.Max(1500000, Math.Min(30000000, (long)area.Width * area.Height * Fps / 10));
            var output = MF.VideoType(MF.H264, area.Width, area.Height, Fps);
            ((IMFAttributes)output).SetUINT32(ref MF.AvgBitrate, (int)rate);
            MF.Check(w.AddStream(output, out stream));
            var input = MF.VideoType(MF.Rgb32, area.Width, area.Height, Fps);
            ((IMFAttributes)input).SetUINT32(ref MF.DefaultStride, area.Width * 4);
            MF.Check(w.SetInputMediaType(stream, input, IntPtr.Zero));
            soundStream = -1;
            if (Sound)
            {
                var aac = MF.SoundType(MF.Aac);
                MF.Check(((IMFAttributes)aac).SetUINT32(ref MF.BytesPerSecond, 24000)); // 192 kbit/s
                MF.Check(w.AddStream(aac, out soundStream));
                MF.Check(w.SetInputMediaType(soundStream, MF.SoundType(MF.Pcm), IntPtr.Zero));
            }
            MF.Check(w.BeginWriting());
            return w;
        }

        void Capture(IMFSinkWriter writer, int stream, int soundStream)
        {
            int stride = area.Width * 4, size = stride * area.Height;
            const long tick = 10000000 / Fps;
            long last = -tick;
            SystemSound sound = null;
            if (Sound) sound = new SystemSound(delegate { return clock.Elapsed; }, delegate { return Paused; }, delegate(byte[] data, int bytes, long at)
            {
                var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                try { Write(writer, soundStream, pin.AddrOfPinnedObject(), bytes, at * 10000000 / SystemSound.Rate, (long)bytes / SystemSound.Frame * 10000000 / SystemSound.Rate); }
                finally { pin.Free(); }
            });
            IntPtr pixels = Marshal.AllocHGlobal(size);
            timeBeginPeriod(1); // the default 15 ms sleep steps are too coarse for 30 frames a second
            try
            {
                using (var bmp = new GDI.Bitmap(area.Width, area.Height, stride, GDI.Imaging.PixelFormat.Format32bppRgb, pixels))
                using (var g = GDI.Graphics.FromImage(bmp))
                {
                    while (!stop)
                    {
                        if (sound != null) sound.Pump();
                        long now = clock.Elapsed.Ticks;
                        if (now - last < tick) { Thread.Sleep(Paused ? 20 : (int)Math.Max(1, (tick - (now - last)) / 10000)); continue; }
                        try
                        {
                            g.CopyFromScreen(area.X, area.Y, 0, 0, bmp.Size, GDI.CopyPixelOperation.SourceCopy);
                            DrawCursor(g);
                            g.Flush(GDI.Drawing2D.FlushIntention.Sync);
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                            // The lock screen and permission prompts can't be read. Keep the previous picture until they close.
                            if (frames == 0) { Thread.Sleep(50); continue; }
                        }
                        if (Poster == null)
                        {
                            var p = System.Windows.Media.Imaging.BitmapSource.Create(area.Width, area.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, size, stride);
                            p.Freeze();
                            Poster = p;
                        }
                        Write(writer, stream, pixels, size, now, tick);
                        // Keep to the frame grid instead of drifting later with every frame.
                        last = now - last < 2 * tick ? last + tick : now;
                        frames++;
                    }
                    clock.Stop();
                    if (sound != null) sound.Finish();
                }
            }
            finally { timeEndPeriod(1); Marshal.FreeHGlobal(pixels); if (sound != null) sound.Dispose(); }
        }

        static void Write(IMFSinkWriter writer, int stream, IntPtr data, int size, long time, long duration)
        {
            IMFMediaBuffer buffer; IMFSample sample = null;
            MF.Check(MF.MFCreateMemoryBuffer(size, out buffer));
            try
            {
                IntPtr p; int max, cur;
                MF.Check(buffer.Lock(out p, out max, out cur));
                MF.CopyMemory(p, data, new UIntPtr((uint)size));
                MF.Check(buffer.Unlock());
                MF.Check(buffer.SetCurrentLength(size));
                MF.Check(MF.MFCreateSample(out sample));
                MF.Check(sample.AddBuffer(buffer));
                MF.Check(sample.SetSampleTime(time));
                MF.Check(sample.SetSampleDuration(duration));
                MF.Check(writer.WriteSample(stream, sample));
            }
            finally
            {
                // Released at once: waiting for the garbage collector would pile up full-screen buffers.
                if (sample != null) Marshal.ReleaseComObject(sample);
                Marshal.ReleaseComObject(buffer);
            }
        }

        void DrawCursor(GDI.Graphics g)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
            if (!GetCursorInfo(ref ci) || ci.flags != 1) return;
            ICONINFO ii;
            if (!GetIconInfo(ci.hCursor, out ii)) return;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            IntPtr dc = g.GetHdc();
            try { DrawIconEx(dc, ci.pos.X - ii.x - area.X, ci.pos.Y - ii.y - area.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3); }
            finally { g.ReleaseHdc(dc); }
        }

        [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public Native.POINT pos; }
        [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int x, y; public IntPtr hbmMask, hbmColor; }
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO c);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO i);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    }

    /// <summary>The few parts of Windows Media Foundation that writing a video needs.</summary>
    static class MF
    {
        public static Guid AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
            BytesPerSecond = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        public static readonly Guid H264 = new Guid("34363248-0000-0010-8000-00aa00389b71"), Rgb32 = new Guid("00000016-0000-0010-8000-00aa00389b71"),
            Aac = new Guid("00001610-0000-0010-8000-00aa00389b71"), Pcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        static Guid major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            video = new Guid("73646976-0000-0010-8000-00aa00389b71"), interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            frameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d"), frameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            pixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), audio = new Guid("73647561-0000-0010-8000-00aa00389b71"),
            channels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"), sampleRate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
            sampleBits = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), blockAlign = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");

        [DllImport("mfplat.dll")] public static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] public static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType t);
        [DllImport("mfplat.dll")] public static extern int MFCreateSample(out IMFSample s);
        [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer b);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IMFSinkWriter w);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] public static extern void CopyMemory(IntPtr to, IntPtr from, UIntPtr n);

        public static void Check(int hr) { Marshal.ThrowExceptionForHR(hr); }
        static long Pair(int a, int b) { return ((long)a << 32) | (uint)b; }

        /// <summary>48 kHz 16-bit stereo, which is what SystemSound delivers.</summary>
        public static IMFMediaType SoundType(Guid format)
        {
            IMFMediaType t;
            Check(MFCreateMediaType(out t));
            var a = (IMFAttributes)t;
            Check(a.SetGUID(ref major, ref audio));
            Check(a.SetGUID(ref subtype, ref format));
            Check(a.SetUINT32(ref channels, 2));
            Check(a.SetUINT32(ref sampleRate, SystemSound.Rate));
            Check(a.SetUINT32(ref sampleBits, 16));
            if (format != Pcm) return t;
            Check(a.SetUINT32(ref blockAlign, SystemSound.Frame));
            Check(a.SetUINT32(ref BytesPerSecond, SystemSound.Rate * SystemSound.Frame));
            return t;
        }

        public static IMFMediaType VideoType(Guid format, int w, int h, int fps)
        {
            IMFMediaType t;
            Check(MFCreateMediaType(out t));
            var a = (IMFAttributes)t;
            Check(a.SetGUID(ref major, ref video));
            Check(a.SetGUID(ref subtype, ref format));
            Check(a.SetUINT32(ref interlace, 2)); // progressive
            Check(a.SetUINT64(ref frameSize, Pair(w, h)));
            Check(a.SetUINT64(ref frameRate, Pair(fps, 1)));
            Check(a.SetUINT64(ref pixelAspect, Pair(1, 1)));
            return t;
        }
    }

    // COM finds methods by position, so the unused ones are declared as numbered placeholders.
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFAttributes
    {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10();
        void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18();
        [PreserveSig] int SetUINT32(ref Guid key, int value);
        [PreserveSig] int SetUINT64(ref Guid key, long value);
        void _21();
        [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaType { }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSample
    {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10();
        void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20();
        void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29(); void _30();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
        [PreserveSig] int SetSampleTime(long t);
        void GetSampleDuration();
        [PreserveSig] int SetSampleDuration(long t);
        void GetBufferCount(); void GetBufferByIndex();
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer b);
        [PreserveSig] int AddBuffer(IMFMediaBuffer b);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr data, out int max, out int current);
        [PreserveSig] int Unlock();
        void GetCurrentLength();
        [PreserveSig] int SetCurrentLength(int n);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSinkWriter
    {
        [PreserveSig] int AddStream(IMFMediaType type, out int index);
        [PreserveSig] int SetInputMediaType(int index, IMFMediaType type, IntPtr parameters);
        [PreserveSig] int BeginWriting();
        [PreserveSig] int WriteSample(int index, IMFSample sample);
        void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        [PreserveSig] int DoFinalize();
    }

    /// <summary>Asks Windows for the picture it shows for a video file in Explorer.</summary>
    static class VideoThumbnail
    {
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        public static System.Windows.Media.Imaging.BitmapSource Get(string path, int size)
        {
            if (!File.Exists(path)) throw new FileNotFoundException(path);
            var iid = typeof(IShellItemImageFactory).GUID;
            IShellItemImageFactory item; IntPtr h;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item) == 0 && item.GetImage(new SIZE { W = size, H = size }, 9, out h) == 0)
                try
                {
                    var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                    return ScreenGrabber.Crop(b, new Int32Rect(0, 0, b.PixelWidth, b.PixelHeight));
                }
                finally { DeleteObject(h); }
            // No picture available: a plain dark frame still lets the recording be played.
            var blank = System.Windows.Media.Imaging.BitmapSource.Create(320, 180, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[320 * 180 * 4], 320 * 4);
            blank.Freeze();
            return blank;
        }
    }
}

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cropmark
{
    /// <summary>Captures what the computer is playing, as 48 kHz 16-bit stereo, and places it on the recording's timeline.
    /// Windows sends nothing while no app plays sound, so gaps are filled with silence to keep sound and picture together.</summary>
    class SystemSound : IDisposable
    {
        public const int Rate = 48000, Frame = 4; // bytes for one moment in both channels
        const int Settle = Rate / 5;              // sound can arrive this late
        readonly Func<TimeSpan> elapsed;
        readonly Func<bool> paused;
        readonly Action<byte[], int, long> write;  // samples, length in bytes, position in frames
        readonly IMMDeviceEnumerator devices;
        readonly Stopwatch check = Stopwatch.StartNew();
        IAudioClient client; IAudioCaptureClient capture; string device;
        byte[] buffer = new byte[Rate * Frame / 10];
        long written;

        public SystemSound(Func<TimeSpan> elapsed, Func<bool> paused, Action<byte[], int, long> write)
        {
            this.elapsed = elapsed; this.paused = paused; this.write = write;
            devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Open();
        }

        long Now { get { return elapsed().Ticks * Rate / 10000000; } }

        string DefaultDevice(out IMMDevice d)
        {
            string id = null;
            if (devices.GetDefaultAudioEndpoint(0, 0, out d) == 0) d.GetId(out id);
            return id;
        }

        void Open()
        {
            Close();
            IMMDevice d;
            device = DefaultDevice(out d);
            if (device == null) return; // no speakers or headphones: silence until there are some
            var iid = typeof(IAudioClient).GUID;
            object o;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return;
            var c = (IAudioClient)o;
            var format = new WAVEFORMATEX { Tag = 1, Channels = 2, Rate = Rate, BytesPerSecond = Rate * Frame, Align = Frame, Bits = 16 };
            // Loopback, with Windows converting whatever the device uses to the format above.
            if (c.Initialize(0, unchecked((int)0x88020000), 10000000, 0, ref format, IntPtr.Zero) != 0) { Marshal.ReleaseComObject(c); return; }
            iid = typeof(IAudioCaptureClient).GUID;
            if (c.GetService(ref iid, out o) != 0) { Marshal.ReleaseComObject(c); return; }
            client = c;
            capture = (IAudioCaptureClient)o;
            client.Start();
        }

        void Close()
        {
            if (client != null) { client.Stop(); Marshal.ReleaseComObject(capture); Marshal.ReleaseComObject(client); }
            client = null; capture = null;
        }

        /// <summary>Writes everything that has arrived. Call it often, always from the same thread.</summary>
        public void Pump()
        {
            if (check.ElapsedMilliseconds > 1000)
            {
                // Follow the person to newly connected headphones or speakers.
                check.Restart();
                IMMDevice d;
                string id = DefaultDevice(out d);
                if (id != device || (client == null && id != null)) Open();
            }
            int frames;
            while (capture != null)
            {
                int hr = capture.GetNextPacketSize(out frames);
                if (hr != 0) { Close(); break; } // the device went away; the check above looks for another
                if (frames == 0) break;
                IntPtr data; int flags; long position, stamp;
                if (capture.GetBuffer(out data, out frames, out flags, out position, out stamp) != 0) { Close(); break; }
                if (!paused()) Place(data, frames, (flags & 2) != 0, (flags & 4) != 0 ? 0 : stamp);
                capture.ReleaseBuffer(frames);
            }
            if (Now - written > Settle * 3 / 2) Silence(Now - Settle);
        }

        void Place(IntPtr data, int frames, bool silent, long stamp)
        {
            // stamp says when the sound played, on the same counter as Stopwatch but in 100 ns units.
            long age = stamp == 0 ? 0 : (long)(Stopwatch.GetTimestamp() * (10000000.0 / Stopwatch.Frequency)) - stamp;
            long at = Now - age * Rate / 10000000;
            int skip = 0;
            if (at - written > Rate / 50) Silence(at);
            else if (written - at > Rate / 10) skip = (int)Math.Min(frames, written - at);
            int bytes = (frames - skip) * Frame;
            if (bytes == 0) return;
            if (buffer.Length < bytes) buffer = new byte[bytes];
            if (silent) Array.Clear(buffer, 0, bytes);
            else Marshal.Copy(IntPtr.Add(data, skip * Frame), buffer, 0, bytes);
            Write(bytes);
        }

        void Silence(long until)
        {
            Array.Clear(buffer, 0, buffer.Length);
            while (written < until) Write((int)Math.Min(buffer.Length, (until - written) * Frame));
        }

        void Write(int bytes) { write(buffer, bytes, written); written += bytes / Frame; }

        /// <summary>Makes the sound as long as the picture.</summary>
        public void Finish() { Pump(); Silence(Now); }

        public void Dispose() { Close(); }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        internal struct WAVEFORMATEX { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

        [ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")] class MMDeviceEnumerator { }

        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void _1();
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
        }

        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            void _2();
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int share, int flags, long duration, long period, ref WAVEFORMATEX format, IntPtr session);
            void _2(); void _3(); void _4(); void _5(); void _6(); void _7();
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            void _10(); void _11();
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("c8adbd64-e71e-48a0-a4de-185c395cd317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long stamp);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }
    }
}

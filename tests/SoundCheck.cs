using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Cropmark
{
    /// <summary>Plays a very quiet tone and finds it again in a finished video.</summary>
    static class SoundCheck
    {
        const int Hz = 3137;

        public static Stream Tone(double seconds)
        {
            int n = (int)(48000 * seconds);
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            w.Write("RIFF".ToCharArray()); w.Write(36 + n * 2); w.Write("WAVEfmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16); w.Write("data".ToCharArray()); w.Write(n * 2);
            for (int i = 0; i < n; i++) w.Write((short)(400 * Math.Sin(2 * Math.PI * Hz * i / 48000)));
            m.Position = 0;
            return m;
        }

        /// <summary>Strength of the tone in each 50 ms of the video's sound, or null if it has no sound.</summary>
        public static List<double> Find(string path)
        {
            MF.Check(MF.MFStartup(0x20070, 0));
            try
            {
                IMFSourceReader r;
                MF.Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out r));
                const int audio = unchecked((int)0xFFFFFFFD);
                if (r.SetCurrentMediaType(audio, IntPtr.Zero, MF.SoundType(MF.Pcm)) != 0) return null;
                var all = new List<short>();
                while (true)
                {
                    int index, flags; long time; IMFSample s;
                    MF.Check(r.ReadSample(audio, 0, out index, out flags, out time, out s));
                    if (s != null)
                    {
                        IMFMediaBuffer b; IntPtr p; int max, n;
                        MF.Check(s.ConvertToContiguousBuffer(out b));
                        MF.Check(b.Lock(out p, out max, out n));
                        var part = new short[n / 2]; Marshal.Copy(p, part, 0, part.Length); b.Unlock();
                        for (int i = 0; i < part.Length; i += 2) all.Add(part[i]);
                    }
                    if ((flags & 2) != 0) break;
                }
                Marshal.ReleaseComObject(r);
                var found = new List<double>();
                for (int at = 0; at + 2400 <= all.Count; at += 2400)
                {
                    double x = 0, y = 0;
                    for (int i = 0; i < 2400; i++) { double a = 2 * Math.PI * Hz * i / 48000; x += all[at + i] * Math.Cos(a); y += all[at + i] * Math.Sin(a); }
                    found.Add(Math.Sqrt(x * x + y * y) / 1200);
                }
                return found;
            }
            finally { MF.MFShutdown(); }
        }

        /// <summary>When the last picture in the video appears, in seconds.</summary>
        public static double PictureLength(string path)
        {
            MF.Check(MF.MFStartup(0x20070, 0));
            try
            {
                IMFSourceReader r;
                MF.Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out r));
                long last = 0;
                while (true)
                {
                    int index, flags; long time; IMFSample s;
                    MF.Check(r.ReadSample(unchecked((int)0xFFFFFFFC), 0, out index, out flags, out time, out s));
                    if (s != null) { last = Math.Max(last, time); Marshal.ReleaseComObject(s); }
                    if ((flags & 2) != 0) break;
                }
                Marshal.ReleaseComObject(r);
                return last / 1e7;
            }
            finally { MF.MFShutdown(); }
        }

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IMFSourceReader r);

        [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMFSourceReader
        {
            void _1(); void _2(); void _3(); void _4();
            [PreserveSig] int SetCurrentMediaType(int index, IntPtr reserved, IMFMediaType type);
            void _6();
            [PreserveSig] int ReadSample(int index, int control, out int actual, out int flags, out long time, out IMFSample sample);
        }
    }
}

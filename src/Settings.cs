using System;
using System.Collections.Generic;
using System.IO;

namespace Cropmark
{
    class Settings
    {
        public bool AutoCopy = true, AutoSave = true, KeepInTray = true, RecordSound = true, TrayHintShown = false;
        public string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Cropmark");

        // CROPMARK_DATA lets tests run without touching the user's own settings.
        static string FilePath
        {
            get
            {
                string dir = Environment.GetEnvironmentVariable("CROPMARK_DATA");
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cropmark");
                return Path.Combine(dir, "settings.txt");
            }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                var map = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) map[line.Substring(0, i)] = line.Substring(i + 1);
                }
                s.AutoCopy = Flag(map, "AutoCopy", s.AutoCopy);
                s.AutoSave = Flag(map, "AutoSave", s.AutoSave);
                s.KeepInTray = Flag(map, "KeepInTray", s.KeepInTray);
                s.RecordSound = Flag(map, "RecordSound", s.RecordSound);
                s.TrayHintShown = Flag(map, "TrayHintShown", s.TrayHintShown);
                string f;
                if (map.TryGetValue("Folder", out f) && f.Trim().Length > 0) s.Folder = f;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        static bool Flag(Dictionary<string, string> m, string k, bool fallback)
        {
            string v; bool b;
            return m.TryGetValue(k, out v) && bool.TryParse(v, out b) ? b : fallback;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[] {
                    "AutoCopy=" + AutoCopy, "AutoSave=" + AutoSave, "KeepInTray=" + KeepInTray, "RecordSound=" + RecordSound,
                    "TrayHintShown=" + TrayHintShown, "Folder=" + Folder });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

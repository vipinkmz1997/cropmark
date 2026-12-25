using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Cropmark
{
    /// <summary>A screenshot or recording in the strip, with its own undo history.</summary>
    class Capture : INotifyPropertyChanged
    {
        public string Path;                 // null until saved
        public string Name { get; set; }
        public bool Video { get; set; }      // a recording: shown as a still picture, played elsewhere
        public string Length;               // of a recording made in this session
        public List<EditState> History = new List<EditState>();
        public int At = -1, SavedAt = -1;
        BitmapSource thumb;
        public BitmapSource Thumb { get { return thumb; } set { thumb = value; Raise("Thumb"); } }
        public bool Dirty { get { return At != SavedAt; } }
        public EditState State { get { return History[At]; } }
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string p) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(p)); }

        public void Push(EditState s)
        {
            if (SavedAt > At) SavedAt = -2;  // the saved version is on a discarded branch
            History.RemoveRange(At + 1, History.Count - At - 1);
            History.Add(s);
            if (History.Count > 40) { History.RemoveAt(0); SavedAt = SavedAt <= 0 ? -2 : SavedAt - 1; }
            At = History.Count - 1;
            Refresh();
        }
        public void Go(int i) { At = i; Refresh(); }
        public void MarkSaved() { SavedAt = At; Raise("Dirty"); }
        void Refresh() { Thumb = MakeThumb(State.Flatten()); Raise("Dirty"); }

        static BitmapSource MakeThumb(BitmapSource src)
        {
            double k = Math.Min(1, 152.0 / src.PixelHeight);
            var t = new CachedBitmap(new TransformedBitmap(src, new ScaleTransform(k, k)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            t.Freeze();
            return t;
        }
    }

    class MainWindow
    {
        public readonly Window Win;
        internal readonly Settings Set;
        internal readonly Stage Stage = new Stage();
        internal readonly ObservableCollection<Capture> Items = new ObservableCollection<Capture>();
        readonly ListBox strip; readonly TextBlock status, sizeText; readonly Popup settingsPopup;
        readonly string[] hotkeys = { "Ctrl+Alt+A", "Ctrl+Alt+W", "Ctrl+Alt+S", "Ctrl+Alt+R" };
        readonly bool[] hotkeyOk = new bool[4];
        Forms.NotifyIcon tray;
        IntPtr handle;
        bool busy, exiting;
        Recorder recorder; RecordingBar bar;

        T Get<T>(string name) where T : class { return (T)Win.FindName(name); }
        Capture Current { get { return strip.SelectedItem as Capture; } }

        public MainWindow(Settings set)
        {
            Set = set;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Win = (Window)XamlReader.Load(s);
            strip = Get<ListBox>("Strip"); status = Get<TextBlock>("Status"); sizeText = Get<TextBlock>("SizeText");
            settingsPopup = Get<Popup>("SettingsPopup");
            Get<Border>("StageHost").Child = Stage;
            Stage.SetResourceReference(Stage.MarkBrushProperty, "Muted");
            strip.ItemsSource = Items;
            ApplyTheme(SystemIsDark());

            Click("AreaBtn", delegate { Begin(CaptureMode.Area); });
            Click("WindowBtn", delegate { Begin(CaptureMode.Window); });
            Click("ScreenBtn", delegate { Begin(CaptureMode.Screen); });
            Click("RecordBtn", delegate { ToggleRecording(); });
            Click("PlayBtn", delegate { Play(); });
            Click("UndoBtn", delegate { Step(-1); });
            Click("RedoBtn", delegate { Step(1); });
            Click("CopyBtn", delegate { CopyCurrent(); });
            Click("SaveBtn", delegate { SaveCurrent(); });
            Click("SaveAsBtn", delegate { SaveAs(); });
            Click("DeleteBtn", delegate { DeleteCurrent(); });
            Click("OpenFolderBtn", delegate { OpenFolder(); });
            Click("SettingsBtn", delegate { settingsPopup.IsOpen = true; });
            Click("FolderBtn", delegate { ChooseFolder(); });
            SetUpTools();
            SetUpSettings();

            Stage.Edited += delegate(EditState s)
            {
                if (Current == null) return;
                Current.Push(s);
                Say("");
                Refresh();
            };
            Stage.SizeChanged += delegate { Stage.DropText(true); if (Current != null) Stage.InvalidateVisual(); };
            strip.SelectionChanged += delegate { ShowCurrent(); };
            Win.PreviewKeyDown += OnKey;
            Win.Closing += OnClosing;
            Win.SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(Win).Handle;
                Native.SetDwm(handle, 3, 1); // hide instantly, so the window never appears in a capture
                ApplyTheme(SystemIsDark());
            };
            LoadRecent();
            Refresh();
        }

        // ---- setup -------------------------------------------------------------------------

        void Click(string name, RoutedEventHandler h) { Get<ButtonBase>(name).Click += h; }

        void SetUpTools()
        {
            foreach (Tool t in Enum.GetValues(typeof(Tool)))
            {
                Tool tool = t;
                Get<RadioButton>(t + "Tool").Checked += delegate { Stage.DropText(true); Stage.Tool = tool; };
            }
            var colours = new[] { "Magenta", "#E60074", "Red", "#E5341D", "Yellow", "#FFC400", "Blue", "#1273EB", "Black", "#101820", "White", "#FFFFFF" };
            var panel = Get<WrapPanel>("Swatches");
            for (int i = 0; i < colours.Length; i += 2)
            {
                var c = (Color)ColorConverter.ConvertFromString(colours[i + 1]);
                var r = new RadioButton { Style = (Style)Win.FindResource("Swatch"), Background = new SolidColorBrush(c), GroupName = "colour", ToolTip = colours[i], IsChecked = i == 0 };
                AutomationProperties.SetName(r, colours[i]);
                r.Checked += delegate { Stage.Ink = c; };
                panel.Children.Add(r);
            }
            Get<RadioButton>("Thin").Checked += delegate { Stage.Stroke = 3; };
            Get<RadioButton>("Medium").Checked += delegate { Stage.Stroke = 5; };
            Get<RadioButton>("Thick").Checked += delegate { Stage.Stroke = 9; };
        }

        void SetUpSettings()
        {
            Bind("AutoCopyBox", Set.AutoCopy, delegate(bool v) { Set.AutoCopy = v; });
            Bind("AutoSaveBox", Set.AutoSave, delegate(bool v) { Set.AutoSave = v; });
            Bind("SoundBox", Set.RecordSound, delegate(bool v) { Set.RecordSound = v; Refresh(); });
            Bind("TrayBox", Set.KeepInTray, delegate(bool v) { Set.KeepInTray = v; });
            Get<TextBlock>("FolderText").Text = Set.Folder;
        }

        void Bind(string name, bool value, Action<bool> set)
        {
            var c = Get<CheckBox>(name);
            c.IsChecked = value;
            c.Click += delegate { set(c.IsChecked == true); Set.Save(); };
        }

        /// <summary>Registers shortcuts and the tray icon. Kept apart from the constructor so tests can skip it.</summary>
        public void ConnectToSystem()
        {
            new WindowInteropHelper(Win).EnsureHandle();
            HwndSource.FromHwnd(handle).AddHook(Hook);
            uint[] keys = { 'A', 'W', 'S', 'R' };
            for (int i = 0; i < 4; i++) hotkeyOk[i] = Native.RegisterHotKey(handle, i + 1, 0x4000 | 2 | 1, keys[i]);

            tray = new Forms.NotifyIcon { Text = "Cropmark", Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location), Visible = true };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Cropmark", null, delegate { Reveal(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Capture area", null, delegate { Begin(CaptureMode.Area); });
            menu.Items.Add("Capture window", null, delegate { Begin(CaptureMode.Window); });
            menu.Items.Add("Capture screen", null, delegate { Begin(CaptureMode.Screen); });
            menu.Items.Add("Start or stop recording", null, delegate { ToggleRecording(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Exit(); });
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) Reveal(); };
            Refresh();
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && w.ToInt32() >= 1 && w.ToInt32() <= 4)
            {
                handled = true;
                if (w.ToInt32() == 4) ToggleRecording();
                else Begin((CaptureMode)(w.ToInt32() - 1));
            }
            if (msg == 0x001A) ApplyTheme(SystemIsDark()); // WM_SETTINGCHANGE
            return IntPtr.Zero;
        }

        static bool SystemIsDark()
        {
            object v = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return v is int && (int)v == 0;
        }

        internal void ApplyTheme(bool dark)
        {
            string[] names = { "Base", "Panel", "Bench", "Line", "Ink", "Muted", "Hover", "Accent", "AccentHover", "OnAccent" };
            string[] light = { "#E6ECF0", "#FFFFFF", "#D3DDE4", "#C3CFD7", "#16242E", "#50616E", "#CBD6DD", "#D0006A", "#AD0058", "#FFFFFF" };
            string[] night = { "#202A33", "#2E3B46", "#151C23", "#42515E", "#EDF2F5", "#A3B2BE", "#3B4A56", "#FF6BAE", "#FF8DC1", "#1B1016" };
            for (int i = 0; i < names.Length; i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString((dark ? night : light)[i]));
                b.Freeze();
                Win.Resources[names[i]] = b;
            }
            if (handle == IntPtr.Zero) return;
            Native.SetDwm(handle, 20, dark ? 1 : 0);
            Native.SetDwm(handle, 35, dark ? 0x332A20 : 0xF0ECE6); // title bar matches the window (0x00BBGGRR)
        }

        // ---- capturing ---------------------------------------------------------------------

        int Delay { get { return Get<RadioButton>("Delay3").IsChecked == true ? 3 : Get<RadioButton>("Delay10").IsChecked == true ? 10 : 0; } }

        public async void Begin(CaptureMode mode)
        {
            if (busy) return;
            busy = true;
            bool wasVisible = Win.IsVisible && Win.WindowState != WindowState.Minimized;
            BitmapSource result = null;
            string error = null;
            try
            {
                Stage.DropText(true);
                settingsPopup.IsOpen = false;
                if (wasVisible) { Win.Hide(); await Task.Delay(180); }
                if (Delay > 0) { await Countdown.Run(Delay); await Task.Delay(80); }
                DesktopShot shot = ScreenGrabber.Grab();
                Int32Rect? pick = ScreenGrabber.MonitorAtCursor(shot);
                if (mode != CaptureMode.Screen)
                {
                    var o = new SelectionOverlay(shot, mode);
                    var done = new TaskCompletionSource<bool>();
                    o.Closed += delegate { done.TrySetResult(true); };
                    o.Show();
                    await done.Task;
                    pick = o.Result;
                }
                if (pick.HasValue && !pick.Value.IsEmpty) result = ScreenGrabber.Crop(shot.Image, pick.Value);
            }
            catch (Exception ex) { error = "The capture failed: " + ex.Message; }
            busy = false;
            if (result != null || wasVisible || error != null) Reveal();
            if (error != null) Say(error);
            else if (result != null) AddCapture(result);
        }

        // ---- recording ---------------------------------------------------------------------

        async void ToggleRecording()
        {
            if (recorder != null) { FinishRecording(); return; }
            if (busy) return;
            busy = true;
            bool wasVisible = Win.IsVisible && Win.WindowState != WindowState.Minimized;
            string error = null;
            Int32Rect? pick = null;
            try
            {
                Stage.DropText(true);
                settingsPopup.IsOpen = false;
                if (wasVisible) { Win.Hide(); await Task.Delay(180); }
                DesktopShot shot = ScreenGrabber.Grab();
                var o = new SelectionOverlay(shot, CaptureMode.Record);
                var done = new TaskCompletionSource<bool>();
                o.Closed += delegate { done.TrySetResult(true); };
                o.Show();
                await done.Task;
                pick = o.Result;
                if (pick.HasValue && !Recorder.CanRecord(pick.Value)) error = "That area is too small to record. Choose at least 64 × 64 pixels.";
                else if (pick.HasValue)
                {
                    if (Delay > 0) await Countdown.Run(Delay);
                    var p = pick.Value;
                    StartRecording(new Int32Rect(p.X + shot.Bounds.X, p.Y + shot.Bounds.Y, p.Width, p.Height));
                }
            }
            catch (Exception ex)
            {
                error = "Recording couldn't start: " + ex.Message;
                recorder = null;
            }
            busy = false;
            if (error != null || (!pick.HasValue && wasVisible)) Reveal();
            if (error != null) Say(error);
            Refresh();
        }

        /// <summary>Starts recording part of the desktop, in physical pixels.</summary>
        internal void StartRecording(Int32Rect area)
        {
            recorder = new Recorder(area, FreePath("Recording " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss"), ".mp4"), Set.RecordSound);
            bar = new RecordingBar(recorder, area, Win.Resources, FinishRecording);
            bar.Show();
            recorder.Start();
        }

        internal void FinishRecording()
        {
            if (recorder == null) return;
            var r = recorder;
            recorder = null;
            bar.Close();
            string error = null;
            try { r.Stop(); }
            catch (Exception ex) { error = "The recording couldn't be saved. " + ex.Message; }
            Reveal();
            if (error == null)
            {
                var c = new Capture { Path = r.Path, Name = Path.GetFileNameWithoutExtension(r.Path), Video = true, Length = RecordingBar.Format(r.Elapsed) };
                c.Push(new EditState { Image = r.Poster });
                c.MarkSaved();
                Items.Insert(0, c);
                strip.SelectedItem = c;
                strip.ScrollIntoView(c);
            }
            Refresh();
            Say(error ?? "Recording saved");
        }

        void Play()
        {
            if (Current == null || !Current.Video) return;
            try { Process.Start(Current.Path); }
            catch (Exception ex) { Say("Couldn't play the recording. " + ex.Message); }
        }

        string FreePath(string name, string ext)
        {
            string path = Path.Combine(Set.Folder, name + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(Set.Folder, name + " (" + i + ")" + ext);
            return path;
        }

        internal void AddCapture(BitmapSource img)
        {
            var c = new Capture { Name = "Screenshot " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") };
            c.Push(new EditState { Image = img });
            c.SavedAt = -2;
            Items.Insert(0, c);
            strip.SelectedItem = c;
            strip.ScrollIntoView(c);
            bool saved = Set.AutoSave && Store(c);
            bool copied = Set.AutoCopy && CopyImage(img);
            if (Set.AutoSave && !saved) { Refresh(); return; } // Store has already explained the problem
            if (Set.AutoCopy && !copied) Say("Another app is using the clipboard. Choose Copy to try again.");
            else Say(saved && copied ? "Copied and saved" : saved ? "Saved" : copied ? "Copied, not saved yet" : "Not saved yet");
            Refresh();
        }

        public void Reveal()
        {
            if (busy) return;
            Win.Show();
            if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
            Win.Activate();
            Native.SetForegroundWindow(handle);
        }

        // ---- the current capture -----------------------------------------------------------

        void LoadRecent()
        {
            try
            {
                if (!Directory.Exists(Set.Folder)) return;
                foreach (var f in new DirectoryInfo(Set.Folder).GetFiles().Where(IsOurs).OrderByDescending(f => f.LastWriteTime).Take(30))
                {
                    try
                    {
                        bool video = f.Extension.ToLowerInvariant() == ".mp4";
                        Items.Add(new Capture { Path = f.FullName, Name = Path.GetFileNameWithoutExtension(f.Name), Video = video,
                            Thumb = video ? VideoThumbnail.Get(f.FullName, 256) : ScreenGrabber.ReadImage(f.FullName, 152) });
                    }
                    catch (Exception) { } // skip files that are not readable images
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (Items.Count > 0) strip.SelectedIndex = 0;
        }

        static bool IsOurs(FileInfo f)
        {
            string e = f.Extension.ToLowerInvariant();
            return e == ".png" || (e == ".mp4" && !f.Name.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase));
        }

        void ShowCurrent()
        {
            Stage.DropText(true);
            var c = Current;
            if (c != null && c.At < 0)
            {
                try
                {
                    c.Push(new EditState { Image = c.Video ? VideoThumbnail.Get(c.Path, 1024) : ScreenGrabber.ReadImage(c.Path, 0) });
                    c.MarkSaved();
                }
                catch (Exception)
                {
                    Items.Remove(c);
                    Say(c.Name + " can't be opened. It may have been moved or deleted.");
                    if (Items.Count > 0 && Current == null) strip.SelectedIndex = 0;
                    return;
                }
            }
            Say("");
            Refresh();
        }

        void Refresh()
        {
            var c = Current;
            bool any = c != null && c.At >= 0;
            bool video = any && c.Video;
            Stage.ReadOnly = video;
            Stage.Show(any ? c.State : null);
            foreach (string n in new[] { "CopyBtn", "SaveAsBtn", "DeleteBtn" }) Get<UIElement>(n).IsEnabled = any;
            Get<UIElement>("Rail").IsEnabled = any && !video;
            Get<UIElement>("Rail").Opacity = any && !video ? 1 : 0.4;
            Get<UIElement>("PlayBtn").Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("RecordText").Text = recorder != null ? "Stop" : "Record";
            Get<UIElement>("SaveBtn").IsEnabled = any && c.Dirty;
            Get<UIElement>("UndoBtn").IsEnabled = any && c.At > 0;
            Get<UIElement>("RedoBtn").IsEnabled = any && c.At < c.History.Count - 1;
            Get<UIElement>("Empty").Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            strip.Visibility = Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            sizeText.Text = video ? (c.Length == null ? "Recording" : "Recording, " + c.Length) : any ? c.State.Image.PixelWidth + " × " + c.State.Image.PixelHeight : "";

            string[] btn = { "AreaBtn", "WindowBtn", "ScreenBtn", "RecordBtn" }, what = { "Area", "Window", "Screen", "Record" };
            string lines = "";
            for (int i = 0; i < 4; i++)
            {
                Get<Button>(btn[i]).ToolTip = (i == 3 ? "Record the screen, " + (Set.RecordSound ? "with" : "without") + " computer sound" : "Capture " + what[i].ToLower()) + (hotkeyOk[i] ? " (" + hotkeys[i] + ")" : "");
                lines += (i > 0 ? "\n" : "") + what[i] + ": " + (hotkeyOk[i] ? hotkeys[i] : "shortcut in use by another app");
            }
            Get<TextBlock>("HotkeyText").Text = lines;
            Get<TextBlock>("EmptyText").Text = hotkeyOk[0] ? "Choose Area, or press " + hotkeys[0] + " from any app." : "Choose Area and drag over what you want to keep.";
        }

        void Say(string s) { status.Text = s; status.ToolTip = s.Length > 0 ? s : null; }

        void Step(int d)
        {
            var c = Current;
            if (c == null || c.At + d < 0 || c.At + d >= c.History.Count) return;
            c.Go(c.At + d);
            Refresh();
        }

        internal bool CopyImage(BitmapSource img)
        {
            var png = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            enc.Save(png);
            var data = new DataObject();
            data.SetImage(img);
            data.SetData("PNG", png, false);
            for (int i = 0; i < 4; i++)
            {
                try { Clipboard.SetDataObject(data, true); return true; }
                catch (System.Runtime.InteropServices.ExternalException) { System.Threading.Thread.Sleep(60); }
            }
            return false;
        }

        void CopyCurrent()
        {
            Stage.DropText(true);
            if (Current == null) return;
            if (Current.Video)
            {
                try
                {
                    Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { Current.Path });
                    Say("Copied the video file");
                }
                catch (System.Runtime.InteropServices.ExternalException) { Say("Another app is using the clipboard. Choose Copy to try again."); }
                return;
            }
            Say(CopyImage(Current.State.Flatten()) ? "Copied" : "Another app is using the clipboard. Choose Copy to try again.");
        }

        bool Store(Capture c)
        {
            try
            {
                string path = c.Path ?? FreePath(c.Name, ".png");
                ScreenGrabber.WriteImage(c.State.Flatten(), path);
                c.Path = path;
                c.MarkSaved();
                return true;
            }
            catch (Exception ex)
            {
                Say("Couldn't save to " + Set.Folder + ". " + ex.Message);
                return false;
            }
        }

        internal void SaveCurrent()
        {
            Stage.DropText(true);
            if (Current == null || !Current.Dirty) return;
            if (Store(Current)) Say("Saved");
            Refresh();
        }

        void SaveAs()
        {
            Stage.DropText(true);
            var c = Current;
            if (c == null) return;
            var d = new Microsoft.Win32.SaveFileDialog { FileName = c.Name, Filter = "PNG image|*.png|JPEG image|*.jpg", DefaultExt = ".png", InitialDirectory = Directory.Exists(Set.Folder) ? Set.Folder : "" };
            if (c.Video) { d.Filter = "MP4 video|*.mp4"; d.DefaultExt = ".mp4"; }
            if (d.ShowDialog(Win) != true) return;
            try
            {
                if (!c.Video) ScreenGrabber.WriteImage(c.State.Flatten(), d.FileName);
                else if (!string.Equals(Path.GetFullPath(c.Path), Path.GetFullPath(d.FileName), StringComparison.OrdinalIgnoreCase)) File.Copy(c.Path, d.FileName, true);
                if (c.Path == null) { c.Path = d.FileName; c.MarkSaved(); }
                Say("Saved to " + d.FileName);
            }
            catch (Exception ex) { Say("Couldn't save the file. " + ex.Message); }
            Refresh();
        }

        void DeleteCurrent()
        {
            Stage.DropText(false);
            var c = Current;
            if (c == null) return;
            try
            {
                if (c.Path == null)
                {
                    // Nothing on disk means nothing to recover from the Recycle Bin.
                    if (MessageBox.Show(Win, "This capture was never saved, so it can't be recovered. Delete it?", "Cropmark", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                }
                else if (File.Exists(c.Path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(c.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Say("Couldn't delete the file. " + ex.Message); return; }
            int i = strip.SelectedIndex;
            Items.Remove(c);
            if (Items.Count > 0) strip.SelectedIndex = Math.Min(i, Items.Count - 1);
            Refresh();
            Say(c.Path == null ? "Deleted" : "Moved to the Recycle Bin");
        }

        void OpenFolder()
        {
            try { Directory.CreateDirectory(Set.Folder); Process.Start("explorer.exe", "\"" + Set.Folder + "\""); }
            catch (Exception ex) { Say("Couldn't open the folder. " + ex.Message); }
        }

        void ChooseFolder()
        {
            settingsPopup.IsOpen = false;
            using (var d = new Forms.FolderBrowserDialog { SelectedPath = Set.Folder, Description = "Choose where new captures are saved" })
            {
                if (d.ShowDialog() != Forms.DialogResult.OK) return;
                Set.Folder = d.SelectedPath;
                Set.Save();
                Get<TextBlock>("FolderText").Text = Set.Folder;
                Say("New captures will be saved to " + Set.Folder);
            }
        }

        void OnKey(object s, KeyEventArgs e)
        {
            if (Stage.IsTyping) return;
            var m = Keyboard.Modifiers;
            bool ctrl = m == ModifierKeys.Control;
            bool handled = true;
            if (ctrl && e.Key == Key.C) CopyCurrent();
            else if (ctrl && e.Key == Key.S) SaveCurrent();
            else if (m == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) SaveAs();
            else if (ctrl && e.Key == Key.Z) Step(-1);
            else if (ctrl && e.Key == Key.Y) Step(1);
            else if (m == ModifierKeys.None && e.Key == Key.Delete) DeleteCurrent();
            else
            {
                int i = "ABPHTXC".IndexOf(e.Key.ToString(), StringComparison.Ordinal);
                if (m == ModifierKeys.None && e.Key.ToString().Length == 1 && i >= 0 && Current != null) Get<RadioButton>((Tool)i + "Tool").IsChecked = true;
                else handled = false;
            }
            e.Handled = handled;
        }

        // ---- closing -----------------------------------------------------------------------

        void OnClosing(object s, CancelEventArgs e)
        {
            if (exiting) return;
            e.Cancel = true;
            if (Set.KeepInTray && tray != null)
            {
                Win.Hide();
                if (!Set.TrayHintShown)
                {
                    tray.ShowBalloonTip(5000, "Cropmark is still running", "Shortcuts keep working. Right-click the tray icon to exit.", Forms.ToolTipIcon.None);
                    Set.TrayHintShown = true;
                    Set.Save();
                }
            }
            else Win.Dispatcher.BeginInvoke(new Action(Exit)); // a window can't be closed again while it is closing
        }

        void Exit()
        {
            if (busy) return;
            FinishRecording();
            Stage.DropText(true);
            var dirty = Items.Where(c => c.Dirty).ToList();
            if (dirty.Count > 0)
            {
                Reveal();
                string q = dirty.Count == 1 ? "Save changes to 1 capture before exiting?" : "Save changes to " + dirty.Count + " captures before exiting?";
                var a = MessageBox.Show(Win, q, "Cropmark", MessageBoxButton.YesNoCancel);
                if (a == MessageBoxResult.Cancel || a == MessageBoxResult.None) return;
                if (a == MessageBoxResult.Yes && !dirty.All(Store)) return;
            }
            exiting = true;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            Application.Current.Shutdown();
        }
    }
}

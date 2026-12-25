using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Cropmark Setup")]
[assembly: AssemblyProduct("Cropmark")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace CropmarkSetup
{
    /// <summary>Installs Cropmark for the current user only, so no administrator rights are needed.
    /// The same program is copied to the install folder as Uninstall.exe.</summary>
    static class Setup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Cropmark";
        static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Cropmark");
        static readonly string App = Path.Combine(Dir, "Cropmark.exe");
        static readonly string Remover = Path.Combine(Dir, "Uninstall.exe");
        static readonly string StartLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Cropmark.lnk");
        static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Cropmark.lnk");

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            if (args.Length > 0 && args[0] == "/uninstall") Uninstall();
            else Application.Run(new Dialog());
        }

        static bool AppIsRunning()
        {
            Mutex m;
            if (!Mutex.TryOpenExisting(@"Local\Cropmark.Running", out m)) return false;
            m.Dispose();
            return true;
        }

        /// <summary>Asks the person to exit Cropmark rather than ending it, which could lose unsaved captures.</summary>
        static bool WaitForExit()
        {
            while (AppIsRunning())
                if (MessageBox.Show("Cropmark is running. Right-click its tray icon, choose Exit, then select Retry.", "Cropmark Setup",
                    MessageBoxButtons.RetryCancel) != DialogResult.Retry) return false;
            return true;
        }

        static void Install(bool desktop)
        {
            Directory.CreateDirectory(Dir);
            using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("Cropmark.exe"))
            using (var dst = File.Create(App)) src.CopyTo(dst);
            File.Copy(Application.ExecutablePath, Remover, true);
            Shortcut(StartLink);
            if (desktop) Shortcut(DesktopLink);
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                k.SetValue("DisplayName", "Cropmark");
                k.SetValue("DisplayVersion", "1.1.0");
                k.SetValue("DisplayIcon", App);
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", "\"" + Remover + "\" /uninstall");
                k.SetValue("EstimatedSize", (int)((new FileInfo(App).Length + new FileInfo(Remover).Length) / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static void Shortcut(string path)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            Type lt = link.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { App });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Dir });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Take a screenshot" });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        static void Uninstall()
        {
            if (MessageBox.Show("Remove Cropmark? Your screenshots stay where they are.", "Uninstall Cropmark", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            if (!WaitForExit()) return;
            try
            {
                File.Delete(StartLink);
                File.Delete(DesktopLink);
                File.Delete(App);
                Registry.CurrentUser.DeleteSubKeyTree(Key, false);
                MessageBox.Show("Cropmark was removed.", "Uninstall Cropmark");
                // A running program can't delete itself, so this waits two seconds and then removes Uninstall.exe and the empty folder.
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del \"" + Remover + "\" & rmdir \"" + Dir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            }
            catch (Exception ex) { MessageBox.Show("Cropmark couldn't be removed completely.\n\n" + ex.Message, "Uninstall Cropmark"); }
        }

        class Dialog : Form
        {
            static readonly Color Ink = Color.FromArgb(0x16, 0x24, 0x2E), Accent = Color.FromArgb(0xD0, 0x00, 0x6A);
            readonly Label title, text;
            readonly CheckBox desktop;
            readonly Button go, close;
            bool done;

            public Dialog()
            {
                AutoScaleDimensions = new SizeF(96, 96);
                AutoScaleMode = AutoScaleMode.Dpi;
                Text = "Cropmark Setup";
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                Font = new Font("Segoe UI", 10);
                BackColor = Color.FromArgb(0xE6, 0xEC, 0xF0); ForeColor = Ink;
                FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
                StartPosition = FormStartPosition.CenterScreen;
                ClientSize = new Size(460, 250);
                title = new Label { Text = "Install Cropmark", Font = new Font("Bahnschrift", 20), Location = new Point(28, 24), Size = new Size(404, 40) };
                text = new Label { Text = "It will be installed for your Windows account in\n" + Dir, Location = new Point(30, 74), Size = new Size(402, 62) };
                desktop = new CheckBox { Text = "Add a desktop shortcut", Location = new Point(32, 142), Size = new Size(300, 26), Checked = true };
                go = Make("Install", Accent, Color.White, 214);
                close = Make("Cancel", Color.White, Ink, 326);
                go.Click += delegate { Go(); };
                close.Click += delegate { Close(); };
                Controls.AddRange(new Control[] { title, text, desktop, go, close });
                AcceptButton = go; CancelButton = close;
            }

            static Button Make(string s, Color back, Color fore, int x)
            {
                var b = new Button { Text = s, BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat, Location = new Point(x, 192), Size = new Size(104, 36) };
                b.FlatAppearance.BorderSize = 0;
                return b;
            }

            void Go()
            {
                try
                {
                    if (done) { Process.Start(App); Close(); return; }
                    if (!WaitForExit()) return;
                    Install(desktop.Checked);
                    done = true;
                    title.Text = "Cropmark is installed";
                    text.Text = "Open it from the Start menu. To remove it later, go to Settings > Apps > Installed apps.";
                    desktop.Visible = false;
                    go.Text = "Open"; close.Text = "Close";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, (done ? "Cropmark couldn't be opened." : "Cropmark couldn't be installed.") + "\n\n" + ex.Message, "Cropmark Setup");
                }
            }
        }
    }
}

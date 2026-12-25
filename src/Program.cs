using System;
using System.Threading;
using System.Windows;

namespace Cropmark
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\Cropmark.Running", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Cropmark.Show"))
            {
                if (!first) { show.Set(); return; } // hand over to the copy already running
                System.Windows.Forms.Application.EnableVisualStyles();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    e.Handled = true;
                    MessageBox.Show("Something went wrong. You can keep working, but save your captures.\n\n" + e.Exception, "Cropmark");
                };
                var main = new MainWindow(Settings.Load());
                main.ConnectToSystem();
                ThreadPool.RegisterWaitForSingleObject(show, delegate { app.Dispatcher.BeginInvoke(new Action(main.Reveal)); }, null, -1, false);
                main.Win.Show();
                app.Run();
            }
        }
    }
}

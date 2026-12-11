using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace SlimeHelper
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private Mutex? _singleInstanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            _singleInstanceMutex = new Mutex(true, @"Local\SlimeHelper_SingleInstance_Mutex", out bool createdNew);
            if (!createdNew)
            {
                // Prevent duplicate Slime instances fighting over hotkeys, Mouse 5, Discord, and slime.db
                try { _singleInstanceMutex.Dispose(); } catch { }
                _singleInstanceMutex = null;
                Shutdown();
                return;
            }

            base.OnStartup(e);

            string[] args = Environment.GetCommandLineArgs();

            if (args.Length > 1)
            {
                if (int.TryParse(args[1], out int parentPid))
                {
                    try
                    {
                        Process parentProcess = Process.GetProcessById(parentPid);

                        parentProcess.EnableRaisingEvents = true;

                        parentProcess.Exited += (s, evt) =>
                        {
                            this.Dispatcher.Invoke(() =>
                            {
                                Shutdown();
                            });
                        };
                    }
                    catch (Exception)
                    {
                        Shutdown();
                    }
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex.Dispose(); } catch { }
                _singleInstanceMutex = null;
            }
            base.OnExit(e);
        }
    }
}

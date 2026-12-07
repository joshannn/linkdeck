using System;
using System.Threading;
using System.Windows.Forms;
using LinkDeck.Core.Logging;

namespace LinkDeck.App
{
    internal static class Program
    {
        private const string MutexName = "LinkDeck_SingleInstance_Mutex_550e8400";
        private static Mutex? _singleInstanceMutex;

        [STAThread]
        private static void Main()
        {
            // Enforce single instance application
            _singleInstanceMutex = new Mutex(true, MutexName, out bool isNewInstance);
            if (!isNewInstance)
            {
                MessageBox.Show(
                    "LinkDeck is already running in the Windows system tray.",
                    "LinkDeck",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Global exception handlers
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                FileLogger.Error("Program", "Unhandled UI Thread Exception", e.Exception);
            };

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    FileLogger.Error("Program", "Unhandled AppDomain Exception", ex);
                }
            };

            try
            {
                Application.Run(new TrayApplicationContext());
            }
            catch (Exception ex)
            {
                FileLogger.Error("Program", "Fatal application loop exception", ex);
            }
            finally
            {
                _singleInstanceMutex.ReleaseMutex();
                _singleInstanceMutex.Dispose();
            }
        }
    }
}

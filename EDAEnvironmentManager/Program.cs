
using System;
using System.Windows.Forms;

namespace EDAEnvironmentManager
{
    internal static class Program
    {
        internal static readonly AppLogger Logger = new();

        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            Application.ThreadException += (_, e) =>
                Logger.Error("Errors", "Unhandled UI thread exception.", e.Exception);

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                Logger.Error("Errors", "Unhandled AppDomain exception.", e.ExceptionObject as Exception);

            Logger.Info("Application", $"Application started. LogsDir={Logger.LogsDirectory}");

            try
            {
                // Launch the startup window
                Application.Run(new StartupWindow());
            }
            finally
            {
                Logger.Info("Application", "Application exited.");
                Logger.Dispose();
            }
        }
    }
}

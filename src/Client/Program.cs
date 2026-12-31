using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Madara.Client
{
    static class Program
    {
        /// <summary>Where unexpected errors are written; tests point it elsewhere.</summary>
        internal static string LogFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadaraPOS", "client.log");

        private static bool _showing;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            CatchErrors();
            MakeDpiAware(() => SetProcessDPIAware());   // never stretched by Windows; fonts and layout are both in pixels (Theme.Px)
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LoginForm(ClientConfig.Load()));
        }

        /// <summary>
        /// SetProcessDPIAware is the Vista and Windows 7 call; the per-monitor ones need Windows 8.1. A Windows without
        /// it only gets a stretched window, so the program still starts. False when the call was not there or failed.
        /// </summary>
        internal static bool MakeDpiAware(Func<bool> call)
        {
            try { return call(); }
            catch (EntryPointNotFoundException) { return false; }
            catch (DllNotFoundException) { return false; }
        }

        /// <summary>An error on a screen is logged and shown, and the program stays open. Call before any window exists.</summary>
        internal static void CatchErrors()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Report(e.Exception);
            // outside the screens nothing can keep the program running, but the cause is still recorded
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);
        }

        internal static void Report(Exception ex)
        {
            Log(ex);
            if (_showing) return;       // a fault in painting repeats while its own message is up
            _showing = true;
            try { Ui.Error("Something went wrong: " + ex?.Message + "\nThe details are in " + LogFile); }
            finally { _showing = false; }
        }

        private static void Log(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                var file = new FileInfo(LogFile);
                if (file.Exists && file.Length > 1000000) file.Delete();
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (IOException) { }                     // a log that cannot be written must not stop the sale
            catch (UnauthorizedAccessException) { }
        }
    }
}

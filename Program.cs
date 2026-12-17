using System.Runtime.InteropServices;

namespace Soundflower
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "Local\\Soundflower_AudioControl_SingleInstance_v1";
        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

        public static readonly int WM_SHOWME = RegisterWindowMessage("WM_SOUNDFLOWER_SHOWME");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string message);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [STAThread]
        static void Main()
        {
            using var singleInstance = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                // Bring the already-running instance to the foreground
                PostMessage(HWND_BROADCAST, WM_SHOWME, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => LogUnexpectedError("UI", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    LogUnexpectedError("Domain", ex);
                }
            };

            ApplicationConfiguration.Initialize();
            Application.Run(new Form1());
        }

        private static void LogUnexpectedError(string source, Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Soundflower");
                Directory.CreateDirectory(dir);
                string logPath = Path.Combine(dir, "error.log");
                File.AppendAllText(
                    logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({source}) {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch
            {
            }
        }
    }
}
using Microsoft.Win32;

namespace Soundflower.UI
{
    /// <summary>
    /// Manages the per-user Windows logon auto-start entry in HKCU\...\Run (no elevation required).
    /// </summary>
    internal static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "Soundflower";

        public static string? GetLaunchCommand()
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath))
            {
                return null;
            }

            string fileName = Path.GetFileName(processPath);
            if (!fileName.Equals("Soundflower.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return $"\"{processPath}\"";
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                object? val = key?.GetValue(AppValueName);
                return val is string s && !string.IsNullOrWhiteSpace(s);
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStart(bool enable)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                    ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

                if (key == null) return false;

                if (enable)
                {
                    string? cmd = GetLaunchCommand();
                    if (string.IsNullOrWhiteSpace(cmd)) return false;
                    key.SetValue(AppValueName, cmd, RegistryValueKind.String);
                }
                else
                {
                    if (key.GetValue(AppValueName) != null)
                    {
                        key.DeleteValue(AppValueName, throwOnMissingValue: false);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}

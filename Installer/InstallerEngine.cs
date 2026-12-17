using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;

namespace SoundflowerSetup
{
    internal sealed class InstallOptions
    {
        public string InstallDirectory { get; set; } = InstallerEngine.DefaultInstallDir;
        public bool CreateStartMenuShortcut { get; set; } = true;
        public bool CreateDesktopShortcut { get; set; } = true;
        public bool StartWithWindows { get; set; } = false;
        public bool LaunchAfterInstall { get; set; } = true;
    }

    internal static class InstallerEngine
    {
        public const string AppName = "Soundflower";
        public const string AppVersion = "1.0.0";
        public const string DefaultInstallDir = @"C:\Program Files\Soundflower";
        private const string PayloadResourceName = "Soundflower.Payload.exe";
        private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Soundflower";
        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string StartMenuFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            AppName);

        public static string DesktopShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            $"{AppName}.lnk");

        public static string UserDesktopShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"{AppName}.lnk");

        public static bool HasEmbeddedPayload()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadResourceName) != null;
        }

        public static string GetInstalledDirectoryOrDefault()
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(UninstallRegPath, writable: false);
                if (key?.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                {
                    return loc;
                }
            }
            catch
            {
            }

            return DefaultInstallDir;
        }

        public static void Install(InstallOptions options, Action<int, string> reportProgress)
        {
            string targetDir = Path.GetFullPath(options.InstallDirectory.Trim());
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                throw new InvalidOperationException("Install directory cannot be empty.");
            }

            reportProgress(10, "Stopping any running Soundflower instance...");
            StopRunningSoundflower();

            reportProgress(25, $"Creating {targetDir}...");
            Directory.CreateDirectory(targetDir);

            reportProgress(45, "Extracting Soundflower.exe...");
            string targetExe = Path.Combine(targetDir, "Soundflower.exe");
            long exeSizeBytes = ExtractPayloadTo(targetExe);

            reportProgress(62, "Installing uninstaller...");
            string uninstallerExe = Path.Combine(targetDir, "Uninstall.exe");
            string? selfExe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(selfExe) &&
                File.Exists(selfExe) &&
                !string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstallerExe), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfExe, uninstallerExe, overwrite: true);
            }

            reportProgress(76, "Creating shortcuts...");
            if (options.CreateStartMenuShortcut)
            {
                ShortcutHelper.CreateShortcut(
                    Path.Combine(StartMenuFolder, $"{AppName}.lnk"),
                    targetExe,
                    targetDir,
                    "Soundflower Windows Audio Control");

                if (File.Exists(uninstallerExe))
                {
                    ShortcutHelper.CreateShortcut(
                        Path.Combine(StartMenuFolder, $"Uninstall {AppName}.lnk"),
                        uninstallerExe,
                        targetDir,
                        "Uninstall Soundflower",
                        arguments: "--uninstall");
                }
            }

            if (options.CreateDesktopShortcut)
            {
                ShortcutHelper.CreateShortcut(
                    DesktopShortcutPath,
                    targetExe,
                    targetDir,
                    "Soundflower Windows Audio Control");
            }

            reportProgress(88, "Registering application in Windows...");
            RegisterUninstallEntry(targetDir, targetExe, uninstallerExe, exeSizeBytes);
            ConfigureAutoStart(options.StartWithWindows, targetExe);

            reportProgress(100, "Soundflower installed successfully.");
        }

        public static void Uninstall(string installDir, Action<int, string> reportProgress)
        {
            string targetDir = Path.GetFullPath(string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir);

            reportProgress(15, "Stopping Soundflower...");
            StopRunningSoundflower();

            reportProgress(35, "Removing shortcuts...");
            TryDeleteFile(DesktopShortcutPath);
            TryDeleteFile(UserDesktopShortcutPath);
            TryDeleteDirectory(StartMenuFolder);

            reportProgress(55, "Removing Windows startup and registry entries...");
            ConfigureAutoStart(enable: false, targetExe: string.Empty);
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
            }
            catch
            {
            }

            reportProgress(78, "Removing application files...");
            string targetExe = Path.Combine(targetDir, "Soundflower.exe");
            TryDeleteFile(targetExe);

            // Schedule cleanup of Uninstall.exe & install directory after this process exits
            string? selfExe = Environment.ProcessPath;
            bool runningInsideInstallDir = !string.IsNullOrWhiteSpace(selfExe) &&
                Path.GetFullPath(selfExe).StartsWith(targetDir, StringComparison.OrdinalIgnoreCase);

            if (runningInsideInstallDir)
            {
                ScheduleDelayedFolderCleanup(targetDir);
            }
            else
            {
                TryDeleteFile(Path.Combine(targetDir, "Uninstall.exe"));
                TryDeleteDirectory(targetDir);
            }

            reportProgress(100, "Soundflower has been uninstalled.");
        }

        public static void LaunchInstalledApp(string installDir)
        {
            string exePath = Path.Combine(installDir, "Soundflower.exe");
            if (!File.Exists(exePath)) return;

            try
            {
                // Launch through explorer.exe so Soundflower runs under the normal user token (de-elevated)
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{exePath}\"",
                    UseShellExecute = false
                });
            }
            catch
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true
                });
            }
        }

        private static long ExtractPayloadTo(string destinationPath)
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
            if (stream == null)
            {
                throw new InvalidOperationException("Embedded Soundflower payload was not found inside this installer.");
            }

            string tempPath = destinationPath + ".installing";
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.CopyTo(fs);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            return new FileInfo(destinationPath).Length;
        }

        private static void StopRunningSoundflower()
        {
            foreach (Process proc in Process.GetProcessesByName("Soundflower"))
            {
                try
                {
                    if (!proc.CloseMainWindow())
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                    else if (!proc.WaitForExit(1500))
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                    proc.WaitForExit(1500);
                }
                catch
                {
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        private static void RegisterUninstallEntry(string installDir, string targetExe, string uninstallerExe, long exeSizeBytes)
        {
            using RegistryKey? key = Registry.LocalMachine.CreateSubKey(UninstallRegPath, writable: true);
            if (key == null) return;

            int estimatedKb = (int)Math.Max(1, (exeSizeBytes * 2) / 1024);
            key.SetValue("DisplayName", AppName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
            key.SetValue("Publisher", AppName, RegistryValueKind.String);
            key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
            key.SetValue("DisplayIcon", targetExe, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        private static void ConfigureAutoStart(bool enable, string targetExe)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true)
                    ?? Registry.CurrentUser.CreateSubKey(RunRegPath, writable: true);
                if (key == null) return;

                if (enable && !string.IsNullOrWhiteSpace(targetExe))
                {
                    key.SetValue(AppName, $"\"{targetExe}\"", RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(AppName, throwOnMissingValue: false);
                }
            }
            catch
            {
            }
        }

        private static void ScheduleDelayedFolderCleanup(string targetDir)
        {
            try
            {
                string safeDir = targetDir.Replace("\"", string.Empty);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{safeDir}\"",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch
            {
            }
        }
    }
}

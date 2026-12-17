namespace SoundflowerSetup
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool uninstall = args.Any(a =>
                a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));

            bool silent = args.Any(a =>
                a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/S", StringComparison.OrdinalIgnoreCase));

            string? customDir = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--dir", StringComparison.OrdinalIgnoreCase))
                {
                    customDir = args[i + 1];
                }
            }

            if (silent)
            {
                try
                {
                    if (uninstall)
                    {
                        InstallerEngine.Uninstall(customDir ?? InstallerEngine.GetInstalledDirectoryOrDefault(), (_, _) => { });
                    }
                    else
                    {
                        InstallerEngine.Install(new InstallOptions
                        {
                            InstallDirectory = customDir ?? InstallerEngine.DefaultInstallDir,
                            CreateStartMenuShortcut = true,
                            CreateDesktopShortcut = true,
                            StartWithWindows = false,
                            LaunchAfterInstall = false
                        }, (_, _) => { });
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new SetupForm(uninstall));
            return 0;
        }
    }
}


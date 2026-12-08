using System.Windows;

namespace SystemPulsePro.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args;
        bool isUninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) || a.Equals("/u", StringComparison.OrdinalIgnoreCase));
        bool isRepair = args.Any(a => a.Equals("--repair", StringComparison.OrdinalIgnoreCase));
        bool isUpgrade = args.Any(a => a.Equals("--upgrade", StringComparison.OrdinalIgnoreCase));
        bool isSilent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.OrdinalIgnoreCase));
        bool noShortcuts = args.Any(a => a.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase));
        bool noRegistry = args.Any(a => a.Equals("--no-registry", StringComparison.OrdinalIgnoreCase));
        bool removeData = args.Any(a => a.Equals("--remove-data", StringComparison.OrdinalIgnoreCase));

        string? customDir = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--install-dir", StringComparison.OrdinalIgnoreCase))
            {
                customDir = args[i + 1];
                break;
            }
        }

        SetupActionMode mode = isUninstall
            ? SetupActionMode.Uninstall
            : isRepair
                ? SetupActionMode.Repair
                : isUpgrade
                    ? SetupActionMode.Upgrade
                    : SetupActionMode.CleanInstall;

        if (isSilent)
        {
            try
            {
                var existing = InstallerEngine.DetectExistingInstallation(customDir);
                string targetDir = customDir ?? existing.InstalledPath ?? InstallerEngine.DefaultInstallDir;
                if (mode == SetupActionMode.CleanInstall && existing.IsInstalled)
                    mode = SetupActionMode.Upgrade;

                if (mode == SetupActionMode.Uninstall)
                    await InstallerEngine.UninstallAsync(targetDir, removeData, unregisterKey: !noRegistry);
                else
                    await InstallerEngine.InstallOrRepairAsync(targetDir, mode, !noShortcuts, !noShortcuts, registerUninstallKey: !noRegistry);

                Shutdown(0);
            }
            catch
            {
                Shutdown(1);
            }
            return;
        }

        var win = new SetupWindow(mode, customDir);
        win.Show();
    }
}

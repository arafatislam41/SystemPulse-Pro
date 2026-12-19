using System.IO;
using System.Text.Json;
using System.Windows;

namespace SystemPulsePro.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args;

        // Internal deferred self-cleanup mode (replaces unsafe cmd.exe shell interpolation)
        if (args.Length >= 4 && args[0].Equals("--cleanup-self", StringComparison.OrdinalIgnoreCase))
        {
            int.TryParse(args[1], out int parentPid);
            InstallerEngine.RunDeferredSelfCleanup(parentPid, args[2], args[3]);
            Shutdown(0);
            return;
        }

        bool isUninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) || a.Equals("/u", StringComparison.OrdinalIgnoreCase));
        bool isRepair = args.Any(a => a.Equals("--repair", StringComparison.OrdinalIgnoreCase));
        bool isUpgrade = args.Any(a => a.Equals("--upgrade", StringComparison.OrdinalIgnoreCase));
        bool isSilent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.OrdinalIgnoreCase));
        bool noShortcuts = args.Any(a => a.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase));
        bool noRegistry = args.Any(a => a.Equals("--no-registry", StringComparison.OrdinalIgnoreCase));
        bool removeData = args.Any(a => a.Equals("--remove-data", StringComparison.OrdinalIgnoreCase));
        // Only honored when explicitly passed by an authorized verified in-app update handoff!
        // Standard silent installs (--silent) NEVER launch the application by default.
        bool explicitRelaunchStandard = args.Any(a => a.Equals("--relaunch-standard", StringComparison.OrdinalIgnoreCase));

        string? customDir = null;
        string? journalPath = null;
        string? langArg = null;
        int waitForPid = 0;

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--install-dir", StringComparison.OrdinalIgnoreCase))
                customDir = args[i + 1];
            else if (args[i].Equals("--wait-for-pid", StringComparison.OrdinalIgnoreCase))
                int.TryParse(args[i + 1], out waitForPid);
            else if (args[i].Equals("--journal", StringComparison.OrdinalIgnoreCase))
                journalPath = args[i + 1];
            else if (args[i].Equals("--lang", StringComparison.OrdinalIgnoreCase))
                langArg = args[i + 1];
        }

        if (waitForPid > 0)
            InstallerEngine.WaitForProcessExitSafe(waitForPid, timeoutMs: 20000);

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
                {
                    await InstallerEngine.UninstallAsync(targetDir, removeData, unregisterKey: !noRegistry);
                }
                else
                {
                    await InstallerEngine.InstallOrRepairAsync(targetDir, mode, !noShortcuts, !noShortcuts, registerUninstallKey: !noRegistry);
                    UpdatePendingJournal(journalPath, "Completed");

                    // Silent installation does NOT launch the application by default.
                    // Only launch (strictly de-elevated Standard Mode) when explicitly authorized by an in-app update.
                    if (explicitRelaunchStandard && mode == SetupActionMode.Upgrade)
                    {
                        string appExe = Path.Combine(targetDir, "SystemPulsePro.exe");
                        InteractiveUserLauncher.TryLaunchStandardMode(appExe);
                    }
                }

                Shutdown(0);
            }
            catch
            {
                UpdatePendingJournal(journalPath, "RolledBack");
                Shutdown(1);
            }
            return;
        }

        bool preferBengali = DeterminePreferBengali(langArg);
        var win = new SetupWindow(mode, customDir, preferBengali);
        win.Show();
    }

    private static bool DeterminePreferBengali(string? langArg)
    {
        if (!string.IsNullOrWhiteSpace(langArg))
            return langArg.StartsWith("bn", StringComparison.OrdinalIgnoreCase);

        try
        {
            string settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SystemPulsePro",
                "settings.json");
            if (File.Exists(settingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (doc.RootElement.TryGetProperty("LanguageCode", out var prop) &&
                    prop.GetString()?.StartsWith("bn", StringComparison.OrdinalIgnoreCase) == true)
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static void UpdatePendingJournal(string? journalPath, string newStatus)
    {
        if (string.IsNullOrWhiteSpace(journalPath) || !File.Exists(journalPath))
            return;
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(journalPath));
            if (dict is null) return;
            dict["Status"] = newStatus;
            File.WriteAllText(journalPath, JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

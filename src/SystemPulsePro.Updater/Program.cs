using System.Diagnostics;

namespace SystemPulsePro.Updater;

internal static class Program
{
    private static int Main(string[] args)
    {
        bool applyPortable = args.Any(a => a.Equals("--apply-portable", StringComparison.OrdinalIgnoreCase));
        if (!applyPortable)
            return 2;

        int waitPid = 0;
        string? targetDir = null;
        string? stagedDir = null;
        string? backupDir = null;
        string? journalPath = null;
        bool relaunchStandard = args.Any(a => a.Equals("--relaunch-standard", StringComparison.OrdinalIgnoreCase));

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--wait-for-pid", StringComparison.OrdinalIgnoreCase))
                int.TryParse(args[i + 1], out waitPid);
            else if (args[i].Equals("--target-dir", StringComparison.OrdinalIgnoreCase))
                targetDir = args[i + 1];
            else if (args[i].Equals("--staged-dir", StringComparison.OrdinalIgnoreCase))
                stagedDir = args[i + 1];
            else if (args[i].Equals("--backup-dir", StringComparison.OrdinalIgnoreCase))
                backupDir = args[i + 1];
            else if (args[i].Equals("--journal", StringComparison.OrdinalIgnoreCase))
                journalPath = args[i + 1];
        }

        if (string.IsNullOrWhiteSpace(targetDir) ||
            string.IsNullOrWhiteSpace(stagedDir) ||
            string.IsNullOrWhiteSpace(backupDir))
        {
            return 3;
        }

        PortableUpdateApplier.WaitForProcessExitSafe(waitPid, timeoutMs: 20000);
        // Short settle delay so Windows releases file mappings cleanly
        Thread.Sleep(350);

        var result = PortableUpdateApplier.ApplyStagedPortableUpdate(
            targetDir,
            stagedDir,
            backupDir,
            journalPath);

        if (result.Succeeded && relaunchStandard)
        {
            string exePath = Path.Combine(targetDir, "SystemPulsePro.exe");
            if (File.Exists(exePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = targetDir,
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        }

        return result.Succeeded ? 0 : 1;
    }
}

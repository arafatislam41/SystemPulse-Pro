using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SystemPulsePro.Setup;

public enum SetupLifecycleState
{
    Ready,
    Running,
    CompletedSuccess,
    CompletedFailed,
    Cancelled,
    Finished
}

public sealed record FinishOutcome(
    bool ShouldCloseWindow,
    bool LaunchedApplication,
    string StatusMessage);

/// <summary>
/// Authoritative, thread-safe state machine governing installer completion and application launch.
/// Enforces every launch-control invariant:
/// - Reaching 100% progress NEVER launches the application automatically.
/// - Application launches ONLY on explicit Finish click after a verified CleanInstall or Upgrade
///   when LaunchApplicationChecked is true.
/// - Repeated Finish clicks cannot spawn duplicate processes (Interlocked guard).
/// - Closing without Finish, unchecked Launch box, Repair, Uninstall, Failed, Canceled, and Silent runs
///   NEVER launch the application.
/// </summary>
public sealed class SetupCompletionController
{
    private readonly Func<string, bool> _launchAppDelegate;
    private int _launchInvokedFlag;

    public SetupActionMode Mode { get; private set; }
    public SetupLifecycleState State { get; private set; } = SetupLifecycleState.Ready;
    public bool IsSilentMode { get; }
    public bool LaunchCheckboxVisible => State == SetupLifecycleState.CompletedSuccess && Mode is SetupActionMode.CleanInstall or SetupActionMode.Upgrade;
    public bool LaunchApplicationChecked { get; set; }
    public bool HasLaunchedApplication => Volatile.Read(ref _launchInvokedFlag) == 1;
    public string? VerifiedInstallDirectory { get; private set; }
    public string? LastErrorMessage { get; private set; }

    public SetupCompletionController(
        SetupActionMode initialMode,
        bool isSilentMode = false,
        Func<string, bool>? launchAppDelegate = null)
    {
        Mode = initialMode;
        IsSilentMode = isSilentMode;
        _launchAppDelegate = launchAppDelegate ?? InteractiveUserLauncher.TryLaunchStandardMode;
        // Default checked only on interactive CleanInstall/Upgrade completion page; never launches until Finish click.
        LaunchApplicationChecked = !isSilentMode && initialMode is SetupActionMode.CleanInstall or SetupActionMode.Upgrade;
    }

    public void SetMode(SetupActionMode mode)
    {
        if (State == SetupLifecycleState.Running)
            throw new InvalidOperationException("Cannot change setup mode while operation is running.");
        Mode = mode;
        LaunchApplicationChecked = !IsSilentMode && mode is SetupActionMode.CleanInstall or SetupActionMode.Upgrade;
    }

    public void MarkStarted()
    {
        if (State == SetupLifecycleState.Running)
            throw new InvalidOperationException("Setup operation is already running.");
        State = SetupLifecycleState.Running;
        LastErrorMessage = null;
        VerifiedInstallDirectory = null;
    }

    /// <summary>
    /// Transitions to the Completion Page after installation integrity verification passes.
    /// Deliberately NEVER launches the application here — waits for explicit Finish click.
    /// </summary>
    public void MarkCompletedSuccess(string verifiedInstallDir)
    {
        if (State != SetupLifecycleState.Running)
            throw new InvalidOperationException("Cannot complete an operation that is not running.");

        VerifiedInstallDirectory = verifiedInstallDir;
        State = SetupLifecycleState.CompletedSuccess;

        // Repair, Uninstall, and Silent runs never offer or trigger automatic launch.
        if (IsSilentMode || Mode is SetupActionMode.Repair or SetupActionMode.Uninstall)
            LaunchApplicationChecked = false;
    }

    public void MarkFailed(string errorMessage)
    {
        State = SetupLifecycleState.CompletedFailed;
        LastErrorMessage = errorMessage;
        LaunchApplicationChecked = false;
    }

    public void MarkCancelled()
    {
        State = SetupLifecycleState.Cancelled;
        LaunchApplicationChecked = false;
    }

    /// <summary>
    /// Handles explicit Finish click on the completion page.
    /// Atomic Interlocked guard ensures repeated clicks can never spawn duplicate processes.
    /// </summary>
    public FinishOutcome HandleFinishClicked()
    {
        if (State != SetupLifecycleState.CompletedSuccess)
        {
            return new FinishOutcome(
                ShouldCloseWindow: State is SetupLifecycleState.Finished or SetupLifecycleState.Cancelled or SetupLifecycleState.CompletedFailed,
                LaunchedApplication: false,
                StatusMessage: "Setup is not in a completed success state; application not launched.");
        }

        State = SetupLifecycleState.Finished;

        bool eligibleToLaunch =
            !IsSilentMode &&
            Mode is SetupActionMode.CleanInstall or SetupActionMode.Upgrade &&
            LaunchApplicationChecked &&
            !string.IsNullOrWhiteSpace(VerifiedInstallDirectory);

        if (!eligibleToLaunch)
        {
            return new FinishOutcome(
                ShouldCloseWindow: true,
                LaunchedApplication: false,
                StatusMessage: "Finished without launching application.");
        }

        // Prevent duplicate process launches from rapid/repeated Finish clicks.
        if (Interlocked.Exchange(ref _launchInvokedFlag, 1) != 0)
        {
            return new FinishOutcome(
                ShouldCloseWindow: true,
                LaunchedApplication: false,
                StatusMessage: "Launch already triggered once; duplicate launch suppressed.");
        }

        string exePath = Path.Combine(VerifiedInstallDirectory!, "SystemPulsePro.exe");
        bool launched = _launchAppDelegate(exePath);
        return new FinishOutcome(
            ShouldCloseWindow: true,
            LaunchedApplication: launched,
            StatusMessage: launched
                ? "Launched SystemPulse Pro in Standard Mode."
                : "Installation completed, but application executable could not be started.");
    }

    /// <summary>
    /// Closing the completion page via X / Close / Alt+F4 without clicking Finish NEVER launches the app.
    /// </summary>
    public FinishOutcome HandleWindowClosedWithoutFinish()
    {
        if (State == SetupLifecycleState.CompletedSuccess)
            State = SetupLifecycleState.Finished;

        return new FinishOutcome(
            ShouldCloseWindow: true,
            LaunchedApplication: false,
            StatusMessage: "Setup closed without clicking Finish; application not launched.");
    }
}

/// <summary>
/// Launches the installed application in the interactive desktop user's normal (Standard Mode)
/// privilege context — even if the Setup executable itself was started as Administrator.
/// Never grants unintended Administrator elevation to SystemPulsePro.exe.
/// </summary>
public static class InteractiveUserLauncher
{
    public static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryLaunchStandardMode(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return false;

        string workDir = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory;

        // If Setup is already non-elevated (the default asInvoker path), a direct launch is already Standard Mode.
        if (!IsCurrentProcessElevated())
        {
            return TryDirectLaunch(executablePath, workDir);
        }

        // Setup is running elevated: de-elevate by duplicating the interactive Explorer shell's medium-IL token.
        if (TryLaunchViaShellToken(executablePath, workDir))
            return true;

        // Secondary de-elevation fallback via Windows Explorer Shell COM (IShellDispatch2.ShellExecute)
        if (TryLaunchViaExplorerShellCom(executablePath, workDir))
            return true;

        // Never silently grant Administrator privileges if both de-elevation methods fail!
        return false;
    }

    private static bool TryDirectLaunch(string exePath, string workDir)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = workDir,
                UseShellExecute = true
            };
            using var proc = Process.Start(psi);
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryLaunchViaShellToken(string exePath, string workDir)
    {
        IntPtr shellProc = IntPtr.Zero;
        IntPtr shellToken = IntPtr.Zero;
        IntPtr primaryToken = IntPtr.Zero;
        try
        {
            IntPtr shellHwnd = GetShellWindow();
            if (shellHwnd == IntPtr.Zero) return false;

            _ = GetWindowThreadProcessId(shellHwnd, out uint shellPid);
            if (shellPid == 0) return false;

            shellProc = OpenProcess(ProcessQueryLimitedInformation, false, shellPid);
            if (shellProc == IntPtr.Zero) return false;

            if (!OpenProcessToken(shellProc, TokenDuplicate | TokenQuery, out shellToken))
                return false;

            if (!DuplicateTokenEx(
                    shellToken,
                    TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSessionId,
                    IntPtr.Zero,
                    SecurityImpersonation,
                    TokenPrimary,
                    out primaryToken))
            {
                return false;
            }

            var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
            string cmdLine = $"\"{exePath}\"";
            bool created = CreateProcessWithTokenW(
                primaryToken,
                LogonWithProfile,
                exePath,
                cmdLine,
                0,
                IntPtr.Zero,
                workDir,
                ref si,
                out var pi);

            if (created)
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            if (shellProc != IntPtr.Zero) CloseHandle(shellProc);
        }
    }

    private static bool TryLaunchViaExplorerShellCom(string exePath, string workDir)
    {
        try
        {
            var shellAppType = Type.GetTypeFromProgID("Shell.Application");
            if (shellAppType is null) return false;
            dynamic? shellApp = Activator.CreateInstance(shellAppType);
            if (shellApp is null) return false;
            shellApp.ShellExecute(exePath, string.Empty, workDir, "open", 1);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAdjustDefault = 0x0080;
    private const uint TokenAdjustSessionId = 0x0100;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint LogonWithProfile = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        IntPtr hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        string? lpCommandLine,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}

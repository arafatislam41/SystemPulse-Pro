using Microsoft.Win32;

namespace SystemPulsePro.Infrastructure.System;

public interface IStartupRegistryStore
{
    string? GetValue(string subKeyPath, string valueName);
    void SetValue(string subKeyPath, string valueName, string value);
    void DeleteValue(string subKeyPath, string valueName);
}

internal sealed class HkcuStartupRegistryStore : IStartupRegistryStore
{
    public string? GetValue(string subKeyPath, string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
        return key?.GetValue(valueName) as string;
    }

    public void SetValue(string subKeyPath, string valueName, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
        key?.SetValue(valueName, value, RegistryValueKind.String);
    }

    public void DeleteValue(string subKeyPath, string valueName)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
        if (key?.GetValue(valueName) is not null)
            key.DeleteValue(valueName, throwOnMissingValue: false);
    }
}

/// <summary>
/// Manages opt-in per-user Windows startup registration (HKCU Run key).
/// Always launches in Standard Mode (never requests automatic UAC elevation).
/// </summary>
public sealed class WindowsStartupRegistrationService
{
    public const string DefaultRunSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "SystemPulsePro";

    private readonly string _runSubKeyPath;
    private readonly string _valueName;
    private readonly IStartupRegistryStore _store;

    public WindowsStartupRegistrationService(
        string runSubKeyPath = DefaultRunSubKeyPath,
        string valueName = DefaultValueName,
        IStartupRegistryStore? store = null)
    {
        _runSubKeyPath = runSubKeyPath;
        _valueName = valueName;
        _store = store ?? new HkcuStartupRegistryStore();
    }

    public static string BuildStartupCommand(string executablePath, bool startMinimizedToTray)
    {
        string cleanPath = (executablePath ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleanPath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        return startMinimizedToTray
            ? $"\"{cleanPath}\" --minimized-to-tray"
            : $"\"{cleanPath}\"";
    }

    public bool ApplyStartupPreference(bool enabled, bool startMinimizedToTray, string? executablePathOverride = null)
    {
        try
        {
            if (!enabled)
            {
                _store.DeleteValue(_runSubKeyPath, _valueName);
                return true;
            }

            string? exePath = executablePathOverride;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                string? procPath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(procPath) &&
                    procPath.EndsWith("SystemPulsePro.exe", StringComparison.OrdinalIgnoreCase))
                {
                    exePath = procPath;
                }
                else
                {
                    string candidate = Path.Combine(AppContext.BaseDirectory, "SystemPulsePro.exe");
                    exePath = File.Exists(candidate) ? candidate : procPath;
                }
            }

            if (string.IsNullOrWhiteSpace(exePath))
                return false;

            string cmd = BuildStartupCommand(exePath, startMinimizedToTray);
            _store.SetValue(_runSubKeyPath, _valueName, cmd);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public string? GetRegisteredCommand()
    {
        try
        {
            return _store.GetValue(_runSubKeyPath, _valueName);
        }
        catch
        {
            return null;
        }
    }

    public bool IsRegistered() => !string.IsNullOrWhiteSpace(GetRegisteredCommand());
}

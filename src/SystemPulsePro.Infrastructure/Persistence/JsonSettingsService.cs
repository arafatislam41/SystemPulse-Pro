using System.Text.Json;
using System.Text.Json.Serialization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Persistence;

public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AppSettings Current { get; private set; } = new();
    public string SettingsFilePath { get; }
    public event EventHandler<AppSettings>? SettingsChanged;

    public JsonSettingsService(string? customSettingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsPath))
        {
            SettingsFilePath = customSettingsPath;
            return;
        }

        // Portable edition support: if 'portable.mode' exists next to the executable, store config locally in ./data/
        string portableMarker = Path.Combine(AppContext.BaseDirectory, "portable.mode");
        SettingsFilePath = File.Exists(portableMarker)
            ? Path.Combine(AppContext.BaseDirectory, "data", "settings.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemPulsePro", "settings.json");
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = await File.ReadAllTextAsync(SettingsFilePath, cancellationToken).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.PollingIntervalMs = Math.Clamp(parsed.PollingIntervalMs, 1000, 10000);
                    parsed.BackgroundRefreshIntervalMs = Math.Clamp(parsed.BackgroundRefreshIntervalMs, 2000, 30000);
                    parsed.SmartRefreshIntervalSeconds = Math.Clamp(parsed.SmartRefreshIntervalSeconds, 60, 3600);
                    parsed.HistoryRetentionDays = Math.Clamp(parsed.HistoryRetentionDays, 1, 365);
                    if (parsed.AlertRules is null || parsed.AlertRules.Count == 0)
                        parsed.AlertRules = AppSettings.CreateDefaultAlertRules();

                    Current = parsed;
                    return Current;
                }
            }
        }
        catch
        {
            // Fall back to safe defaults if settings file was corrupted
        }

        Current = new AppSettings();
        await SaveAsync(Current, cancellationToken).ConfigureAwait(false);
        return Current;
    }

    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        settings.PollingIntervalMs = Math.Clamp(settings.PollingIntervalMs, 1000, 10000);
        settings.BackgroundRefreshIntervalMs = Math.Clamp(settings.BackgroundRefreshIntervalMs, 2000, 30000);
        settings.SmartRefreshIntervalSeconds = Math.Clamp(settings.SmartRefreshIntervalSeconds, 60, 3600);
        settings.HistoryRetentionDays = Math.Clamp(settings.HistoryRetentionDays, 1, 365);

        await _saveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            // Unique temp file per atomic save prevents concurrent .tmp collisions (AUD-017)
            tempPath = $"{SettingsFilePath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
            tempPath = null;

            Current = settings;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
            _saveLock.Release();
        }

        SettingsChanged?.Invoke(this, settings);
    }
}

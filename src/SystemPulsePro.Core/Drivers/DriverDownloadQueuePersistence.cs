using System.Text.Json;

namespace SystemPulsePro.Core.Drivers;

public sealed record PersistedDriverQueueItem(
    string PackageIdentityKey,
    string DriverPackName,
    string DeviceName,
    string DeviceInstanceId,
    string InfRelativePath,
    string TargetVersion,
    long TotalSizeBytes,
    long DownloadedBytes,
    DriverQueueItemState LastState,
    string? LastErrorMessage,
    DateTime SavedUtc);

public sealed record PersistedDriverQueueState(
    int SchemaVersion,
    DateTime SavedUtc,
    IReadOnlyList<PersistedDriverQueueItem> Items);

/// <summary>
/// Atomic JSON persistence for the Driver Manager download/extraction queue so paused,
/// interrupted, or queued items survive application restarts cleanly without corruption.
/// </summary>
public static class DriverDownloadQueuePersistence
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public static void SaveQueueAtomic(string filePath, IEnumerable<PersistedDriverQueueItem> items)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var activeItems = items
            .Where(i => i.LastState is DriverQueueItemState.Queued
                     or DriverQueueItemState.Paused
                     or DriverQueueItemState.Downloading
                     or DriverQueueItemState.Connecting
                     or DriverQueueItemState.WaitingForPeers
                     or DriverQueueItemState.Verifying
                     or DriverQueueItemState.Extracting
                     or DriverQueueItemState.ReadyToInstall
                     or DriverQueueItemState.Failed)
            .ToList();

        var state = new PersistedDriverQueueState(CurrentSchemaVersion, DateTime.UtcNow, activeItems);
        string json = JsonSerializer.Serialize(state, JsonOpts);
        string tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static IReadOnlyList<PersistedDriverQueueItem> LoadQueue(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return [];

        try
        {
            string json = File.ReadAllText(filePath);
            var state = JsonSerializer.Deserialize<PersistedDriverQueueState>(json, JsonOpts);
            if (state?.Items is null || state.Items.Count == 0)
                return [];

            // Any item that was actively downloading/extracting when the app closed/crashed resumes as Paused/Recoverable
            var restored = new List<PersistedDriverQueueItem>(state.Items.Count);
            foreach (var item in state.Items)
            {
                var normalizedState = item.LastState is DriverQueueItemState.Downloading
                    or DriverQueueItemState.Connecting
                    or DriverQueueItemState.WaitingForPeers
                    or DriverQueueItemState.Verifying
                    or DriverQueueItemState.Extracting
                    ? DriverQueueItemState.Paused
                    : item.LastState;
                restored.Add(item with { LastState = normalizedState });
            }
            return restored;
        }
        catch
        {
            return [];
        }
    }

    public static void ClearQueueFile(string filePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                File.Delete(filePath);
        }
        catch { }
    }
}

using System.Text.RegularExpressions;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Lightweight bounded rolling diagnostic flight recorder (RAM ring buffer + safe periodic SQLite checkpoint gating)
/// and evidence-based Windows Event Log crash correlator.
/// Never records passwords, keystrokes, clipboard, screenshots, or network payloads.
/// Never persists checkpoints onto an unhealthy/Critical drive (falls back cleanly to memory-only).
/// </summary>
public sealed class BlackBoxRecorderService
{
    private readonly object _sync = new();
    private readonly Queue<BlackBoxFrame> _buffer = new();
    private int _windowMinutes = 10;
    private int _maxFrames = 300;
    private DateTime _lastCheckpointUtc = DateTime.MinValue;

    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..12];
    public bool IsMemoryOnlyFallback { get; private set; }
    public int WindowMinutes
    {
        get { lock (_sync) return _windowMinutes; }
        set
        {
            int clamped = value switch { <= 5 => 5, <= 10 => 10, <= 15 => 15, _ => 30 };
            lock (_sync)
            {
                _windowMinutes = clamped;
                _maxFrames = clamped * 30; // ~1 frame per 2 seconds max
                TrimLocked();
            }
        }
    }

    public int FrameCount
    {
        get { lock (_sync) return _buffer.Count; }
    }

    public void RecordSnapshot(HardwareSnapshot snapshot, string? activeWorkload = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var gpu = snapshot.Gpus.FirstOrDefault();
        double? maxDriveTemp = snapshot.StorageDrives.Where(d => d.TemperatureC.HasValue).Select(d => d.TemperatureC!.Value).DefaultIfEmpty().Max();
        bool hasDriveTemp = snapshot.StorageDrives.Any(d => d.TemperatureC.HasValue);

        var frame = new BlackBoxFrame
        {
            TimestampUtc = snapshot.TimestampUtc == default ? DateTime.UtcNow : snapshot.TimestampUtc.ToUniversalTime(),
            CpuLoadPct = snapshot.Cpu.TotalLoadPercent,
            CpuTempC = snapshot.Cpu.PackageTemperatureC,
            CpuClockMhz = snapshot.Cpu.CoreClockAverageMhz,
            CpuPowerW = snapshot.Cpu.PackagePowerWatts,
            GpuLoadPct = gpu?.CoreLoadPercent,
            GpuTempC = gpu?.TemperatureC,
            GpuClockMhz = gpu?.CoreClockMhz,
            GpuPowerW = gpu?.PowerWatts,
            GpuVramUsedMb = gpu?.VramUsedMb,
            RamUsedPct = snapshot.Ram.TotalPhysicalGb > 0 ? snapshot.Ram.UsagePercent : null,
            RamAvailableGb = snapshot.Ram.TotalPhysicalGb > 0 ? snapshot.Ram.AvailablePhysicalGb : null,
            MaxDriveTempC = hasDriveTemp ? maxDriveTemp : null,
            PrimaryFanRpm = snapshot.Motherboard.CpuFanRpm ?? gpu?.FanSpeedRpm,
            ThermalThrottling = snapshot.Cpu.IsThermalThrottling == true,
            ActiveWorkload = activeWorkload
        };

        RecordFrame(frame);
    }

    public void RecordFrame(BlackBoxFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_sync)
        {
            _buffer.Enqueue(frame);
            TrimLocked();
        }
    }

    public IReadOnlyList<BlackBoxFrame> GetFramesBefore(DateTime incidentUtc, int minutesBefore = 10)
    {
        int mins = Math.Clamp(minutesBefore, 1, 30);
        DateTime end = incidentUtc.ToUniversalTime();
        DateTime start = end.AddMinutes(-mins);

        lock (_sync)
        {
            return _buffer
                .Where(f => f.TimestampUtc >= start && f.TimestampUtc <= end.AddSeconds(5))
                .OrderBy(f => f.TimestampUtc)
                .ToList();
        }
    }

    public IReadOnlyList<BlackBoxFrame> GetAllFrames()
    {
        lock (_sync) return _buffer.ToList();
    }

    public void Clear()
    {
        lock (_sync) _buffer.Clear();
    }

    /// <summary>
    /// Restores previously checkpointed telemetry frames (e.g. after an interrupted session)
    /// in chronological order while respecting the configured rolling window limit.
    /// </summary>
    public int RestoreFromCheckpoint(IEnumerable<BlackBoxFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        int restored = 0;
        lock (_sync)
        {
            foreach (var f in frames.OrderBy(x => x.TimestampUtc))
            {
                _buffer.Enqueue(f);
                restored++;
            }
            TrimLocked();
        }
        return restored;
    }

    /// <summary>
    /// Periodic durable checkpoint guard: avoids write amplification (60s cadence) and refuses to persist
    /// onto an unhealthy/Critical drive, falling back gracefully to RAM-only recording.
    /// </summary>
    public bool ShouldPersistCheckpoint(bool storageDriveIsHealthy, DateTime? nowUtc = null, TimeSpan? interval = null)
    {
        DateTime now = nowUtc ?? DateTime.UtcNow;
        if (!storageDriveIsHealthy)
        {
            IsMemoryOnlyFallback = true;
            return false;
        }

        IsMemoryOnlyFallback = false;
        var minInterval = interval ?? TimeSpan.FromSeconds(60);
        lock (_sync)
        {
            if (_buffer.Count == 0) return false;
            if (_lastCheckpointUtc != DateTime.MinValue && (now - _lastCheckpointUtc) < minInterval)
                return false;
            _lastCheckpointUtc = now;
            return true;
        }
    }

    /// <summary>
    /// Classifies a Windows Event Log record strictly by Provider + Channel + EventID (never EventID alone).
    /// Explicitly avoids claiming Kernel-Power 41 proves PSU failure or blaming drivers without crash-dump analysis.
    /// </summary>
    public CrashIncidentRecord? CorrelateEvent(
        string providerName,
        string channelName,
        int eventId,
        DateTime occurredUtc,
        string? rawDescription,
        string? minidumpMetadata = null,
        string? machineNameToRedact = null)
    {
        if (string.IsNullOrWhiteSpace(providerName))
            return null;

        string safeDesc = ReportPrivacyRedactor.RedactFreeText(rawDescription ?? string.Empty, machineNameToRedact ?? Environment.MachineName, true);
        var preFrames = GetFramesBefore(occurredUtc, 10);
        string preSummary = preFrames.Count > 0
            ? $"{preFrames.Count} pre-incident telemetry sample(s) captured."
            : "No Black Box telemetry frames available prior to this event.";

        string dedupId = $"{providerName.ToLowerInvariant()}_{eventId}_{occurredUtc.ToUniversalTime():yyyyMMddHHmm}";

        if (providerName.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase) && eventId == 41)
        {
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "Unexpected Shutdown / Power Interruption",
                Summary = "System rebooted without cleanly shutting down first (Kernel-Power Event 41).",
                ConfirmedEvidence = $"Kernel-Power Event 41 recorded at {occurredUtc.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC. {preSummary}",
                PossibleContributingFactors = "Sudden power loss, forced power-button reset, OS freeze/BSOD, unstable overclock, or power delivery issue. Kernel-Power 41 alone is NOT definitive proof of PSU failure.",
                Confidence = preFrames.Count > 0 ? IncidentConfidence.Probable : IncidentConfidence.Possible,
                MinidumpMetadata = minidumpMetadata,
                RecommendedSteps = "Check for a paired BugCheck (Event 1001) or WHEA event near the same timestamp, review pre-incident temperatures, and inspect power stability.",
                PreIncidentFrames = preFrames
            };
        }

        if ((providerName.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) ||
             providerName.Equals("BugCheck", StringComparison.OrdinalIgnoreCase)) && eventId == 1001)
        {
            var m = Regex.Match(safeDesc, @"0x[0-9a-fA-F]{4,8}");
            string? bugCode = m.Success ? m.Value : null;
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "Windows BugCheck (BSOD)",
                Summary = bugCode is not null ? $"Windows BugCheck ({bugCode}) recorded." : "Windows BugCheck (stop error) recorded.",
                ConfirmedEvidence = $"{providerName} Event 1001 recorded. {preSummary}",
                PossibleContributingFactors = "Kernel driver fault, hardware instability (RAM/CPU/GPU), or corrupted system files. Full root-cause driver attribution requires dedicated symbol-backed dump analysis.",
                Confidence = IncidentConfidence.Confirmed,
                BugCheckCode = bugCode,
                MinidumpMetadata = minidumpMetadata,
                RecommendedSteps = "Run RAM Integrity Tester, verify storage health, and update GPU/chipset drivers.",
                PreIncidentFrames = preFrames
            };
        }

        if (providerName.Equals("Microsoft-Windows-WHEA-Logger", StringComparison.OrdinalIgnoreCase))
        {
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "Hardware Error (WHEA)",
                Summary = $"WHEA hardware error logged (Event {eventId}).",
                ConfirmedEvidence = $"Microsoft-Windows-WHEA-Logger Event {eventId}. {preSummary}",
                PossibleContributingFactors = "CPU cache/core error, memory ECC/uncorrected error, PCIe link error, or unstable voltage/frequency settings.",
                Confidence = IncidentConfidence.Confirmed,
                RecommendedSteps = "Verify stock CPU/RAM BIOS settings, check temperatures, and run RAM Integrity Tester.",
                PreIncidentFrames = preFrames
            };
        }

        if (providerName.Equals("Display", StringComparison.OrdinalIgnoreCase) && eventId == 4101)
        {
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "GPU Driver Reset (TDR)",
                Summary = "Display driver stopped responding and recovered (Event 4101).",
                ConfirmedEvidence = $"Display Event 4101 recorded. {preSummary}",
                PossibleContributingFactors = "GPU driver crash, GPU thermal/power instability, or application shader hang.",
                Confidence = IncidentConfidence.Confirmed,
                RecommendedSteps = "Inspect GPU temperatures, update graphics drivers, and test GPU stability.",
                PreIncidentFrames = preFrames
            };
        }

        if ((providerName.Equals("Disk", StringComparison.OrdinalIgnoreCase) ||
             providerName.Equals("Ntfs", StringComparison.OrdinalIgnoreCase) ||
             providerName.Equals("stornvme", StringComparison.OrdinalIgnoreCase) ||
             providerName.Equals("StorPort", StringComparison.OrdinalIgnoreCase)) &&
            eventId is 7 or 11 or 51 or 55 or 129 or 153)
        {
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "Storage Controller / I/O Error",
                Summary = $"{providerName} I/O error or timeout (Event {eventId}).",
                ConfirmedEvidence = $"{providerName} Event {eventId}. {preSummary}",
                PossibleContributingFactors = "Failing drive media, loose SATA/M.2 connection, or storage controller timeout.",
                Confidence = IncidentConfidence.Probable,
                RecommendedSteps = "Check Storage Health History and SMART attributes immediately; back up critical files.",
                PreIncidentFrames = preFrames
            };
        }

        if (providerName.Equals("Application Error", StringComparison.OrdinalIgnoreCase) && eventId == 1000)
        {
            return new CrashIncidentRecord
            {
                Id = dedupId,
                OccurredUtc = occurredUtc.ToUniversalTime(),
                ProviderName = providerName,
                ChannelName = channelName,
                EventId = eventId,
                IncidentKind = "Application Crash",
                Summary = "Application fault recorded in Windows Application log (Event 1000).",
                ConfirmedEvidence = $"Application Error Event 1000. {preSummary}",
                PossibleContributingFactors = "Software bug, corrupted application module, or underlying system instability.",
                Confidence = IncidentConfidence.Possible,
                RecommendedSteps = "Review application stability; check hardware only if multiple unrelated apps crash.",
                PreIncidentFrames = preFrames
            };
        }

        return null;
    }

    private void TrimLocked()
    {
        while (_buffer.Count > _maxFrames)
            _buffer.Dequeue();
    }
}

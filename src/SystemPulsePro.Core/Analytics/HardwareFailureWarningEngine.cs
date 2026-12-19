using System.Globalization;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Transparent, explainable Hardware Failure Early Warning engine.
/// Evaluates storage SMART deltas (differentiating media degradation vs cable CRC vs power interruptions vs historical unchanged errors),
/// CPU/GPU thermal &amp; confirmed hardware throttling, WHEA/ECC memory errors (never diagnosing RAM from utilization alone),
/// and battery wear (never penalizing desktops without batteries).
/// Includes deduplication, cooldown, Acknowledge, Snooze, and Clear Resolved state management.
/// </summary>
public sealed class HardwareFailureWarningEngine
{
    private readonly object _sync = new();
    private readonly Dictionary<string, DateTime> _lastNotifiedUtc = new(StringComparer.Ordinal);
    private readonly HashSet<string> _acknowledgedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _snoozedUntilUtc = new(StringComparer.Ordinal);

    public TimeSpan DefaultCooldown { get; set; } = TimeSpan.FromMinutes(15);

    public IReadOnlyList<HardwareEarlyWarning> Evaluate(
        HardwareSnapshot snapshot,
        IReadOnlyDictionary<string, StorageHealthSnapshotRecord>? previousStorageByUid = null,
        int recentWheaErrorCount = 0,
        int recentGpuResetCount = 0,
        DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        DateTime now = nowUtc ?? DateTime.UtcNow;
        var raw = new List<HardwareEarlyWarning>();

        // 1. Storage Early Warnings (delta-aware, never falsely alarming on unchanged historical counters)
        foreach (var drive in snapshot.StorageDrives)
        {
            var cur = DriveIdentityResolver.FromStorageDrive(drive, now);
            StorageHealthSnapshotRecord? prev = null;
            previousStorageByUid?.TryGetValue(cur.DriveUid, out prev);

            EvaluateStorageDrive(cur, prev, now, raw);
        }

        // 2. CPU & GPU Thermal / Throttling Warnings
        if (snapshot.Cpu.PackageTemperatureC is double cpuTemp && cpuTemp >= 92.0)
        {
            raw.Add(new HardwareEarlyWarning
            {
                DedupKey = "cpu:high-temp",
                Severity = cpuTemp >= 98.0 ? EarlyWarningSeverity.Critical : EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.Thermal,
                ComponentName = snapshot.Cpu.Name,
                WhatHappened = "CPU package temperature is critically elevated.",
                Evidence = $"Observed CPU package temperature {cpuTemp:F1}°C.",
                DetectedUtc = now,
                PreviousValue = "Normal (<92°C)",
                CurrentValue = $"{cpuTemp:F1}°C",
                Confidence = "Confirmed (Sensor)",
                RecommendedAction = "Inspect CPU cooler seating, fan curve, airflow, and thermal paste."
            });
        }

        if (snapshot.Cpu.IsThermalThrottling == true)
        {
            raw.Add(new HardwareEarlyWarning
            {
                DedupKey = "cpu:hw-throttle",
                Severity = EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.CpuGpuThrottling,
                ComponentName = snapshot.Cpu.Name,
                WhatHappened = "Confirmed hardware thermal throttling flag active on CPU.",
                Evidence = snapshot.Cpu.ThermalThrottlingDisplay ?? "Hardware PROCHOT / Thermal Throttle flag asserted.",
                DetectedUtc = now,
                PreviousValue = "Inactive",
                CurrentValue = "Active",
                Confidence = "Confirmed (Hardware Flag)",
                RecommendedAction = "Inspect cooling performance and clean dust filters."
            });
        }

        foreach (var gpu in snapshot.Gpus)
        {
            if (gpu.TemperatureC is double gt && gt >= 88.0)
            {
                raw.Add(new HardwareEarlyWarning
                {
                    DedupKey = $"gpu:high-temp:{gpu.Name}",
                    Severity = gt >= 95.0 ? EarlyWarningSeverity.Critical : EarlyWarningSeverity.Warning,
                    Category = HardwareWarningCategory.Thermal,
                    ComponentName = gpu.Name,
                    WhatHappened = "GPU core temperature is excessively high.",
                    Evidence = $"Observed GPU temperature {gt:F1}°C.",
                    DetectedUtc = now,
                    PreviousValue = "Normal (<88°C)",
                    CurrentValue = $"{gt:F1}°C",
                    Confidence = "Confirmed (Sensor)",
                    RecommendedAction = "Verify GPU fans are spinning and case airflow is unobstructed."
                });
            }
        }

        if (recentGpuResetCount >= 2)
        {
            raw.Add(new HardwareEarlyWarning
            {
                DedupKey = "gpu:tdr-resets",
                Severity = EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.GpuDriverReset,
                ComponentName = snapshot.Gpus.FirstOrDefault()?.Name ?? "Display Adapter",
                WhatHappened = "Repeated GPU display driver resets (TDR) detected in Windows Event Log.",
                Evidence = $"{recentGpuResetCount} display driver reset events correlated recently.",
                DetectedUtc = now,
                PreviousValue = "0",
                CurrentValue = recentGpuResetCount.ToString(CultureInfo.InvariantCulture),
                Confidence = "Probable (Event Log)",
                RecommendedAction = "Update or cleanly reinstall GPU drivers, check power cables, and monitor GPU thermals."
            });
        }

        // 3. Memory & System Hardware Warnings (NEVER diagnose defective RAM from high RAM usage alone!)
        if (recentWheaErrorCount > 0)
        {
            raw.Add(new HardwareEarlyWarning
            {
                DedupKey = "sys:whea-errors",
                Severity = recentWheaErrorCount >= 3 ? EarlyWarningSeverity.Critical : EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.MemoryHardwareError,
                ComponentName = "CPU / Memory / PCIe (WHEA)",
                WhatHappened = "Windows Hardware Error Architecture (WHEA) logged hardware error events.",
                Evidence = $"{recentWheaErrorCount} WHEA hardware error event(s) detected.",
                DetectedUtc = now,
                PreviousValue = "0",
                CurrentValue = recentWheaErrorCount.ToString(CultureInfo.InvariantCulture),
                Confidence = "Confirmed (WHEA Event Log)",
                RecommendedAction = "Run RAM Integrity Tester, verify stock CPU/RAM clocks, and inspect Event Viewer WHEA details."
            });
        }

        // 4. Battery Degradation Warning (desktop without battery is NEVER flagged unhealthy)
        if (snapshot.Battery.HasBattery && snapshot.Battery.WearLevelPercent is double wear && wear >= 35.0)
        {
            raw.Add(new HardwareEarlyWarning
            {
                DedupKey = "battery:wear",
                Severity = wear >= 60.0 ? EarlyWarningSeverity.Warning : EarlyWarningSeverity.Attention,
                Category = HardwareWarningCategory.BatteryDegradation,
                ComponentName = "System Battery",
                WhatHappened = "Significant battery capacity degradation observed.",
                Evidence = $"Reported battery wear is {wear:F1}% (full charge capacity reduced relative to design capacity).",
                DetectedUtc = now,
                PreviousValue = "0% wear (Design)",
                CurrentValue = $"{wear:F1}% wear",
                Confidence = "Confirmed (Battery ACPI)",
                RecommendedAction = "Expect reduced unplugged runtime; consider battery replacement if runtime is insufficient."
            });
        }

        // Apply deduplication, acknowledge, and snooze state
        lock (_sync)
        {
            var result = new List<HardwareEarlyWarning>(raw.Count);
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var w in raw)
            {
                if (!seenKeys.Add(w.DedupKey)) continue;
                bool ack = _acknowledgedKeys.Contains(w.DedupKey);
                DateTime? snoozedUntil = _snoozedUntilUtc.TryGetValue(w.DedupKey, out var su) && su > now ? su : null;
                result.Add(w with { IsAcknowledged = ack, SnoozedUntilUtc = snoozedUntil });
            }

            return result
                .OrderByDescending(w => (int)w.Severity)
                .ThenBy(w => w.ComponentName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public bool ShouldEmitNotification(HardwareEarlyWarning warning, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(warning);
        DateTime now = nowUtc ?? DateTime.UtcNow;

        lock (_sync)
        {
            if (_acknowledgedKeys.Contains(warning.DedupKey))
                return false;
            if (_snoozedUntilUtc.TryGetValue(warning.DedupKey, out var snoozedUntil) && snoozedUntil > now)
                return false;
            if (_lastNotifiedUtc.TryGetValue(warning.DedupKey, out var last) && (now - last) < DefaultCooldown)
                return false;

            _lastNotifiedUtc[warning.DedupKey] = now;
            return true;
        }
    }

    public void Acknowledge(string dedupKey)
    {
        if (string.IsNullOrWhiteSpace(dedupKey)) return;
        lock (_sync) _acknowledgedKeys.Add(dedupKey);
    }

    public void Snooze(string dedupKey, TimeSpan duration, DateTime? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(dedupKey)) return;
        DateTime now = nowUtc ?? DateTime.UtcNow;
        lock (_sync) _snoozedUntilUtc[dedupKey] = now.Add(duration > TimeSpan.Zero ? duration : TimeSpan.FromHours(1));
    }

    public void ClearResolved(IEnumerable<string> activeDedupKeys)
    {
        var active = new HashSet<string>(activeDedupKeys, StringComparer.Ordinal);
        lock (_sync)
        {
            _acknowledgedKeys.RemoveWhere(k => !active.Contains(k));
            foreach (var k in _snoozedUntilUtc.Keys.Where(k => !active.Contains(k)).ToList())
                _snoozedUntilUtc.Remove(k);
        }
    }

    private static void EvaluateStorageDrive(
        StorageHealthSnapshotRecord cur,
        StorageHealthSnapshotRecord? prev,
        DateTime now,
        List<HardwareEarlyWarning> target)
    {
        // A. Critical NVMe warning flags or Available Spare below threshold
        if (cur.NvmeCriticalWarningFlags is > 0)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:nvme-crit:{cur.DriveUid}",
                Severity = EarlyWarningSeverity.Critical,
                Category = HardwareWarningCategory.MediaDegradation,
                ComponentName = cur.DisplayModel,
                WhatHappened = "NVMe controller asserted a Critical Warning flag.",
                Evidence = $"NVMe Critical Warning bitmask = 0x{cur.NvmeCriticalWarningFlags.Value:X2}.",
                DetectedUtc = now,
                PreviousValue = prev?.NvmeCriticalWarningFlags is int pf ? $"0x{pf:X2}" : "N/A",
                CurrentValue = $"0x{cur.NvmeCriticalWarningFlags.Value:X2}",
                Confidence = "Confirmed (NVMe SMART)",
                RecommendedAction = "Back up important files immediately and plan drive replacement."
            });
        }

        if (cur.AvailableSparePercent is double spare &&
            cur.AvailableSpareThresholdPercent is double thresh &&
            thresh > 0 && spare <= thresh)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:nvme-spare:{cur.DriveUid}",
                Severity = EarlyWarningSeverity.Critical,
                Category = HardwareWarningCategory.EnduranceWear,
                ComponentName = cur.DisplayModel,
                WhatHappened = "NVMe available spare blocks fell to or below the manufacturer threshold.",
                Evidence = $"Available Spare {spare:F0}% <= Threshold {thresh:F0}%.",
                DetectedUtc = now,
                PreviousValue = prev?.AvailableSparePercent is double ps ? $"{ps:F0}%" : "N/A",
                CurrentValue = $"{spare:F0}%",
                Confidence = "Confirmed (NVMe SMART)",
                RecommendedAction = "Back up important files immediately and replace the SSD."
            });
        }

        // B. Media Degradation Counters (Reallocated / Pending / Uncorrectable / NVMe Media Errors)
        EvaluateMediaCounter(cur, prev, "Reallocated Sectors", "realloc", cur.ReallocatedSectors, prev?.ReallocatedSectors, now, target);
        EvaluateMediaCounter(cur, prev, "Current Pending Sectors", "pending", cur.PendingSectors, prev?.PendingSectors, now, target);
        EvaluateMediaCounter(cur, prev, "Offline Uncorrectable Sectors", "uncorr", cur.UncorrectableSectors, prev?.UncorrectableSectors, now, target);
        EvaluateMediaCounter(cur, prev, "NVMe Media & Integrity Errors", "mediaerr", cur.MediaErrors, prev?.MediaErrors, now, target);

        // C. Cable / Interface CRC Errors (distinctly classified as CableOrInterface, NOT media degradation!)
        if (cur.InterfaceCrcErrors is > 0)
        {
            long delta = prev?.InterfaceCrcErrors is long pc ? cur.InterfaceCrcErrors.Value - pc : 0;
            if (delta > 0)
            {
                target.Add(new HardwareEarlyWarning
                {
                    DedupKey = $"storage:crc-inc:{cur.DriveUid}",
                    Severity = EarlyWarningSeverity.Warning,
                    Category = HardwareWarningCategory.CableOrInterface,
                    ComponentName = cur.DisplayModel,
                    WhatHappened = "Interface CRC errors are increasing (likely SATA cable or port signal issue, not disk media failure).",
                    Evidence = $"UltraDMA CRC Error Count increased from {prev!.InterfaceCrcErrors:N0} to {cur.InterfaceCrcErrors:N0} (+{delta:N0}).",
                    DetectedUtc = now,
                    PreviousValue = $"{prev.InterfaceCrcErrors:N0}",
                    CurrentValue = $"{cur.InterfaceCrcErrors:N0}",
                    Confidence = "Probable (Interface SMART)",
                    RecommendedAction = "Reseat or replace the SATA data cable or try a different motherboard SATA port."
                });
            }
            else if (prev is null || delta == 0)
            {
                target.Add(new HardwareEarlyWarning
                {
                    DedupKey = $"storage:crc-hist:{cur.DriveUid}",
                    Severity = EarlyWarningSeverity.Information,
                    Category = HardwareWarningCategory.CableOrInterface,
                    ComponentName = cur.DisplayModel,
                    WhatHappened = "Historical unchanged interface CRC error count recorded.",
                    Evidence = $"UltraDMA CRC Error Count is steady at {cur.InterfaceCrcErrors:N0} (no new errors detected).",
                    DetectedUtc = now,
                    PreviousValue = prev?.InterfaceCrcErrors is long p ? $"{p:N0}" : "Baseline",
                    CurrentValue = $"{cur.InterfaceCrcErrors:N0}",
                    Confidence = "Confirmed (Historical SMART)",
                    RecommendedAction = "No immediate action required unless the counter continues increasing."
                });
            }
        }

        // D. Rapid SSD Endurance Drop (only for SSD/NVMe — never HDD)
        if (cur.MediaKind != StorageMediaKind.Hdd &&
            prev?.HealthRemainingPercent is double prevRem &&
            cur.HealthRemainingPercent is double curRem &&
            (prevRem - curRem) >= 5.0)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:wear-drop:{cur.DriveUid}",
                Severity = EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.EnduranceWear,
                ComponentName = cur.DisplayModel,
                WhatHappened = "Rapid SSD rated endurance reduction observed between recorded snapshots.",
                Evidence = $"Rated endurance remaining dropped from {prevRem:F0}% to {curRem:F0}% (-{prevRem - curRem:F0}%).",
                DetectedUtc = now,
                PreviousValue = $"{prevRem:F0}%",
                CurrentValue = $"{curRem:F0}%",
                Confidence = "Confirmed (SMART Delta)",
                RecommendedAction = "Review background disk write activity and maintain regular backups."
            });
        }

        // E. Repeated Unsafe Shutdowns
        if (prev?.UnsafeShutdowns is long prevUs && cur.UnsafeShutdowns is long curUs && (curUs - prevUs) >= 2)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:unsafe-shutdown:{cur.DriveUid}",
                Severity = EarlyWarningSeverity.Attention,
                Category = HardwareWarningCategory.PowerInterruption,
                ComponentName = cur.DisplayModel,
                WhatHappened = "Repeated unsafe power shutdowns recorded by drive controller.",
                Evidence = $"Unsafe Shutdowns increased from {prevUs:N0} to {curUs:N0} (+{curUs - prevUs:N0}).",
                DetectedUtc = now,
                PreviousValue = $"{prevUs:N0}",
                CurrentValue = $"{curUs:N0}",
                Confidence = "Confirmed (SMART Delta)",
                RecommendedAction = "Review system power stability, UPS battery, and abrupt power-off events."
            });
        }

        // F. Persistent High Drive Temperature
        double highTempLimit = cur.MediaKind == StorageMediaKind.Hdd ? 55.0 : 70.0;
        if (cur.TemperatureC is double dt && dt >= highTempLimit)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:high-temp:{cur.DriveUid}",
                Severity = dt >= highTempLimit + 10.0 ? EarlyWarningSeverity.Critical : EarlyWarningSeverity.Warning,
                Category = HardwareWarningCategory.Thermal,
                ComponentName = cur.DisplayModel,
                WhatHappened = "Drive temperature exceeds recommended operating range.",
                Evidence = $"Observed drive temperature {dt:F1}°C (threshold {highTempLimit:F0}°C).",
                DetectedUtc = now,
                PreviousValue = prev?.TemperatureC is double pt ? $"{pt:F1}°C" : "N/A",
                CurrentValue = $"{dt:F1}°C",
                Confidence = "Confirmed (SMART Sensor)",
                RecommendedAction = "Improve chassis airflow or check M.2 heatsink contact."
            });
        }
    }

    private static void EvaluateMediaCounter(
        StorageHealthSnapshotRecord cur,
        StorageHealthSnapshotRecord? prev,
        string attrName,
        string keySuffix,
        long? curVal,
        long? prevVal,
        DateTime now,
        List<HardwareEarlyWarning> target)
    {
        if (curVal is not > 0) return;

        // If we have a prior snapshot and the count INCREASED -> Active Degradation (Critical)
        if (prevVal.HasValue && curVal.Value > prevVal.Value)
        {
            long delta = curVal.Value - prevVal.Value;
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:{keySuffix}-inc:{cur.DriveUid}",
                Severity = EarlyWarningSeverity.Critical,
                Category = HardwareWarningCategory.MediaDegradation,
                ComponentName = cur.DisplayModel,
                WhatHappened = $"{attrName} increased — active storage media degradation detected.",
                Evidence = $"{attrName} increased from {prevVal.Value:N0} to {curVal.Value:N0} (+{delta:N0}).",
                DetectedUtc = now,
                PreviousValue = $"{prevVal.Value:N0}",
                CurrentValue = $"{curVal.Value:N0}",
                Confidence = "Confirmed (SMART Delta)",
                RecommendedAction = "Back up important files immediately. Avoid intensive disk writes and plan drive replacement."
            });
            return;
        }

        // If we have a prior snapshot and the count is UNCHANGED -> Historical (do NOT re-alarm as a brand-new fault every startup!)
        if (prevVal.HasValue && curVal.Value == prevVal.Value)
        {
            target.Add(new HardwareEarlyWarning
            {
                DedupKey = $"storage:{keySuffix}-hist:{cur.DriveUid}",
                Severity = cur.HealthState == HealthState.Critical ? EarlyWarningSeverity.Warning : EarlyWarningSeverity.Attention,
                Category = HardwareWarningCategory.MediaDegradation,
                ComponentName = cur.DisplayModel,
                WhatHappened = $"Existing nonzero {attrName} (unchanged since previous snapshot).",
                Evidence = $"{attrName} remains steady at {curVal.Value:N0} (no new increase since last check).",
                DetectedUtc = now,
                PreviousValue = $"{prevVal.Value:N0}",
                CurrentValue = $"{curVal.Value:N0}",
                Confidence = "Confirmed (Historical SMART)",
                RecommendedAction = "Keep backups current and monitor Storage Health History for any further increase."
            });
            return;
        }

        // First baseline observation with nonzero count (or after counter reset) -> Critical if overall drive is Critical, else Warning
        target.Add(new HardwareEarlyWarning
        {
            DedupKey = $"storage:{keySuffix}-base:{cur.DriveUid}",
            Severity = cur.HealthState == HealthState.Critical ? EarlyWarningSeverity.Critical : EarlyWarningSeverity.Warning,
            Category = HardwareWarningCategory.MediaDegradation,
            ComponentName = cur.DisplayModel,
            WhatHappened = $"Nonzero {attrName} reported by SMART.",
            Evidence = $"{attrName} = {curVal.Value:N0} (SMART status: {cur.HealthState}).",
            DetectedUtc = now,
            PreviousValue = prevVal.HasValue ? $"{prevVal.Value:N0} (reset)" : "Baseline",
            CurrentValue = $"{curVal.Value:N0}",
            Confidence = "Confirmed (SMART)",
            RecommendedAction = "Back up important data and monitor whether this counter increases over time."
        });
    }
}

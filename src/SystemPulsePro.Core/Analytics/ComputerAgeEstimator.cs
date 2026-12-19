using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public static class ComputerAgeEstimator
{
    private static readonly DateTime EarliestPlausibleDateUtc = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static ComputerAgeAndUsageInfo Estimate(
        DateTime? biosReleaseDateUtc,
        DateTime? windowsInstallDateUtc,
        DateTime? lastBootTimeUtc,
        TimeSpan currentUptime,
        FirmwareBootMode bootMode,
        IReadOnlyList<HardwareManufactureDateInfo> hardwareDates,
        IReadOnlyList<BootShutdownEvent> recentEvents,
        int? recordedBootCount,
        int? recordedCleanShutdownCount,
        int? recordedUnexpectedShutdownCount,
        DateTime? earliestEventLogDateUtc,
        string eventLogStatusNote,
        IReadOnlyList<StorageDriveInfo>? drives = null,
        DateTime? referenceNowUtc = null)
    {
        var now = referenceNowUtc ?? DateTime.UtcNow;
        var evidence = new List<AgeEvidenceItem>();

        bool IsValidDate(DateTime? d) =>
            d.HasValue && d.Value >= EarliestPlausibleDateUtc && d.Value <= now.AddDays(2);

        // 1. Hardware manufacturing dates (highest hardware fidelity when internal component)
        var validHwDates = hardwareDates
            .Where(h => IsValidDate(h.ManufactureDateUtc))
            .OrderBy(h => h.ManufactureDateUtc)
            .ToList();

        foreach (var hw in validHwDates)
        {
            evidence.Add(new AgeEvidenceItem(
                $"{hw.Component} Manufacture Date ({hw.DeviceName})",
                hw.ManufactureDateUtc,
                hw.DisplayDate,
                $"Reported by {hw.Source}. External monitors may be older or newer than the PC; internal component dates precede final purchase."));
        }

        // 2. BIOS release date (firmware timestamp — never exact purchase date)
        bool biosNewerThanWindows = IsValidDate(biosReleaseDateUtc) && IsValidDate(windowsInstallDateUtc) &&
                                    biosReleaseDateUtc!.Value > windowsInstallDateUtc!.Value.AddDays(14);
        if (IsValidDate(biosReleaseDateUtc))
        {
            var biosCaveat = biosNewerThanWindows
                ? "BIOS release date is NEWER than Windows installation — confirms BIOS was updated after OS install. Not a purchase date."
                : "Reflects installed firmware build date (BIOS updates replace this with a newer date). Not a purchase date.";

            evidence.Add(new AgeEvidenceItem(
                "BIOS / UEFI Firmware Release Date",
                biosReleaseDateUtc,
                biosReleaseDateUtc!.Value.ToString("yyyy-MM-dd"),
                biosCaveat));
        }

        // 3. Windows installation date (OS install timestamp — never exact purchase date)
        if (IsValidDate(windowsInstallDateUtc))
        {
            evidence.Add(new AgeEvidenceItem(
                "Windows Installation Date",
                windowsInstallDateUtc,
                windowsInstallDateUtc!.Value.ToLocalTime().ToString("yyyy-MM-dd"),
                "Reflects current OS install or major feature upgrade date (OS reinstalls reset this date). Not a purchase date."));
        }

        // 4. Earliest Windows System Event Log timestamp (only adds independent timeline evidence if older than Windows install)
        bool eventLogPredatesInstall = IsValidDate(earliestEventLogDateUtc) &&
                                       (!IsValidDate(windowsInstallDateUtc) || earliestEventLogDateUtc!.Value < windowsInstallDateUtc!.Value.AddDays(-7));
        if (IsValidDate(earliestEventLogDateUtc))
        {
            evidence.Add(new AgeEvidenceItem(
                "Earliest System Event Log Entry",
                earliestEventLogDateUtc,
                earliestEventLogDateUtc!.Value.ToLocalTime().ToString("yyyy-MM-dd"),
                eventLogPredatesInstall
                    ? "Predates current Windows install date — provides an earlier OS activity bound."
                    : "Derived from current OS installation window (not an independent hardware age signal)."));
        }

        // 5. Storage cumulative Power-On Hours (physical runtime lower bound — exclude removable/USB drives per AUD-027)
        var internalDrives = drives?
            .Where(d => d.PowerOnHours is > 0 && !IsExternalOrRemovableDrive(d))
            .ToList() ?? [];
        long? maxDrivePowerOnHours = internalDrives.Count > 0
            ? internalDrives.Max(d => d.PowerOnHours!.Value)
            : null;
        bool hasDriveHours = maxDrivePowerOnHours is > 0;

        if (hasDriveHours && maxDrivePowerOnHours is > 0)
        {
            double daysActive = maxDrivePowerOnHours.Value / 24.0;
            double yearsActive = maxDrivePowerOnHours.Value / 8760.0;
            var impliedMinDate = now.AddHours(-maxDrivePowerOnHours.Value);
            evidence.Add(new AgeEvidenceItem(
                "Primary Storage Cumulative Power-On Time",
                impliedMinDate,
                $"{maxDrivePowerOnHours.Value:N0} hrs ({daysActive:F1} days / {yearsActive:F2} yrs powered on)",
                "Physical lower bound on drive runtime; original drives imply calendar age is at least this long (swapped drives may differ)."));
        }

        // Strict evidence-based confidence calibration — NEVER inflate confidence from BIOS + OS dates alone!
        var internalHwAnchor = validHwDates.FirstOrDefault(h =>
            h.Component.Contains("Battery", StringComparison.OrdinalIgnoreCase) ||
            h.Component.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
            h.Component.Contains("System", StringComparison.OrdinalIgnoreCase));

        var hardwareAnchors = new List<(DateTime DateUtc, string Source)>();
        if (internalHwAnchor?.ManufactureDateUtc is DateTime ihd)
            hardwareAnchors.Add((ihd, $"{internalHwAnchor.Component} manufacture date ({ihd:yyyy-MM-dd})"));
        if (hasDriveHours && maxDrivePowerOnHours is >= 24)
            hardwareAnchors.Add((now.AddHours(-maxDrivePowerOnHours.Value), $"storage power-on runtime ({maxDrivePowerOnHours.Value:N0} hrs)"));

        var indirectAnchors = new List<(DateTime DateUtc, string Source)>();
        if (IsValidDate(biosReleaseDateUtc))
            indirectAnchors.Add((biosReleaseDateUtc!.Value, $"BIOS release date ({biosReleaseDateUtc.Value:yyyy-MM-dd})"));
        if (IsValidDate(windowsInstallDateUtc))
            indirectAnchors.Add((windowsInstallDateUtc!.Value, $"Windows install date ({windowsInstallDateUtc.Value:yyyy-MM-dd})"));
        if (eventLogPredatesInstall && earliestEventLogDateUtc.HasValue)
            indirectAnchors.Add((earliestEventLogDateUtc.Value, $"earliest Event Log entry ({earliestEventLogDateUtc.Value:yyyy-MM-dd})"));

        var allAnchors = hardwareAnchors.Concat(indirectAnchors).ToList();

        if (allAnchors.Count == 0)
        {
            return new ComputerAgeAndUsageInfo
            {
                EstimatedAgeDisplay = "N/A",
                EstimatedAgeYears = null,
                Confidence = AgeConfidenceLevel.Unavailable,
                EvidenceSourceSummary = "No reliable BIOS, OS, hardware manufacture, or SMART runtime dates were accessible.",
                CaveatDisclaimer = "No exact computer purchase date exists in hardware or Windows APIs. BIOS release dates and Windows installation dates reflect firmware or OS events, NOT the exact computer purchase date.",
                FirmwareBootMode = bootMode,
                BiosReleaseDateUtc = IsValidDate(biosReleaseDateUtc) ? biosReleaseDateUtc : null,
                WindowsInstallDateUtc = IsValidDate(windowsInstallDateUtc) ? windowsInstallDateUtc : null,
                LastBootTimeUtc = lastBootTimeUtc,
                CurrentUptime = currentUptime,
                RecordedBootCount = recordedBootCount,
                RecordedCleanShutdownCount = recordedCleanShutdownCount,
                RecordedUnexpectedShutdownCount = recordedUnexpectedShutdownCount,
                EarliestEventLogDateUtc = earliestEventLogDateUtc,
                EventLogStatusNote = eventLogStatusNote,
                EvidenceItems = evidence,
                HardwareManufactureDates = hardwareDates,
                RecentBootShutdownEvents = recentEvents
            };
        }

        var earliest = allAnchors.OrderBy(c => c.DateUtc).First();
        var ageSpan = now - earliest.DateUtc;
        double ageYears = Math.Max(0, ageSpan.TotalDays / 365.2425);
        string formattedSpan = FormatEstimatedAge(ageSpan);

        AgeConfidenceLevel confidence;
        string sourceSummary;
        string ageDisplay;

        if (internalHwAnchor is not null && (indirectAnchors.Count >= 1 || hardwareAnchors.Count >= 2))
        {
            confidence = AgeConfidenceLevel.High;
            ageDisplay = $"~{formattedSpan}";
            sourceSummary = $"Hardware-backed estimate anchored on {earliest.Source} and corroborated by {allAnchors.Count} independent signals.";
        }
        else if (hardwareAnchors.Count >= 1)
        {
            confidence = AgeConfidenceLevel.Medium;
            ageDisplay = $"≥ {formattedSpan}";
            sourceSummary = $"Lower-bound estimate anchored on {earliest.Source} (includes physical hardware runtime/manufacture data).";
        }
        else
        {
            // Only indirect BIOS / Windows OS timestamps exist — ALWAYS Low confidence & clearly labeled as lower bound!
            confidence = AgeConfidenceLevel.Low;
            ageDisplay = $"≥ {formattedSpan} (indirect)";
            sourceSummary = $"Low-confidence lower bound based only on firmware/OS dates ({earliest.Source}). No internal hardware manufacture date or SMART power-on hours were available; BIOS updates or OS reinstalls make actual PC age older.";
        }

        return new ComputerAgeAndUsageInfo
        {
            EstimatedAgeDisplay = ageDisplay,
            EstimatedAgeYears = Math.Round(ageYears, 2),
            Confidence = confidence,
            EvidenceSourceSummary = sourceSummary,
            CaveatDisclaimer = "No exact computer purchase date exists in hardware or Windows APIs. BIOS release dates and Windows installation dates reflect firmware updates or OS installs, NOT the exact computer purchase date.",
            FirmwareBootMode = bootMode,
            BiosReleaseDateUtc = IsValidDate(biosReleaseDateUtc) ? biosReleaseDateUtc : null,
            WindowsInstallDateUtc = IsValidDate(windowsInstallDateUtc) ? windowsInstallDateUtc : null,
            LastBootTimeUtc = lastBootTimeUtc,
            CurrentUptime = currentUptime,
            RecordedBootCount = recordedBootCount,
            RecordedCleanShutdownCount = recordedCleanShutdownCount,
            RecordedUnexpectedShutdownCount = recordedUnexpectedShutdownCount,
            EarliestEventLogDateUtc = earliestEventLogDateUtc,
            EventLogStatusNote = eventLogStatusNote,
            EvidenceItems = evidence,
            HardwareManufactureDates = hardwareDates,
            RecentBootShutdownEvents = recentEvents
        };
    }

    public static string FormatEstimatedAge(TimeSpan span)
    {
        if (span.TotalDays < 1)
            return "< 1 day";

        int totalDays = (int)Math.Floor(span.TotalDays);
        int years = totalDays / 365;
        int months = (totalDays % 365) / 30;
        int remDays = (totalDays % 365) % 30;

        if (years > 0)
            return months > 0 ? $"{years} yr{(years == 1 ? "" : "s")} {months} mo" : $"{years} yr{(years == 1 ? "" : "s")}";
        if (months > 0)
            return remDays > 0 ? $"{months} mo {remDays} d" : $"{months} month{(months == 1 ? "" : "s")}";
        return $"{totalDays} day{(totalDays == 1 ? "" : "s")}";
    }

    public static string FormatPowerOnTime(long? hours)
    {
        if (!hours.HasValue || hours.Value < 0)
            return "N/A";

        double days = hours.Value / 24.0;
        double years = hours.Value / 8760.0;
        return $"{hours.Value:N0} hrs ({days:F1} d · {years:F2} yrs)";
    }

    public static string FormatDataVolumeGbTb(long? bytes)
    {
        if (!bytes.HasValue || bytes.Value < 0)
            return "N/A";

        double gb = bytes.Value / (1024.0 * 1024.0 * 1024.0);
        double tb = gb / 1024.0;
        return tb >= 1.0 ? $"{tb:F2} TB ({gb:N0} GB)" : $"{gb:F2} GB";
    }

    /// <summary>
    /// Honest lifetime usage summary:
    /// - For SSD/NVMe: reports real controller wear/endurance percentage ONLY when exposed by SMART; clearly separates wear from actual device health.
    /// - For HDD: NEVER invents an arbitrary power-on-hour lifespan percentage! Reports factual cumulative runtime and mechanical wear state instead.
    /// </summary>
    public static string EstimateDriveLifetimeUsage(StorageDriveInfo drive)
    {
        bool isSsd = drive.MediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd;
        if (isSsd)
        {
            if (drive.WearLevelUsedPercent.HasValue)
            {
                double used = Math.Clamp(drive.WearLevelUsedPercent.Value, 0, 255);
                double rem = drive.HealthRemainingPercent ?? Math.Clamp(100.0 - used, 0, 100);
                return $"Wear: {used:F0}% used · Rated endurance left: {rem:F0}% (Health: {drive.HealthState})";
            }

            if (drive.PowerOnHours is > 0)
                return $"{drive.PowerOnHours:N0} hrs powered on · Controller wear counter N/A";

            return "N/A (wear counter not exposed)";
        }

        // HDD / Mechanical drives: never fabricate a % lifespan from arbitrary hour thresholds
        if (drive.PowerOnHours is > 0)
        {
            double years = drive.PowerOnHours.Value / 8760.0;
            var cycles = drive.LoadUnloadCycleCount.HasValue
                ? $" · {drive.LoadUnloadCycleCount:N0} head cycles"
                : (drive.StartStopCount.HasValue ? $" · {drive.StartStopCount:N0} start/stops" : string.Empty);
            return $"{years:F2} yrs active runtime{cycles} (no % lifespan spec on HDD)";
        }

        return "N/A";
    }

    public static bool IsExternalOrRemovableDrive(StorageDriveInfo drive)
    {
        if (drive is null) return false;
        if (drive.MediaKind == StorageMediaKind.Removable)
            return true;

        string bus = drive.InterfaceBus ?? string.Empty;
        string model = drive.Model ?? string.Empty;

        return bus.Contains("USB", StringComparison.OrdinalIgnoreCase)
            || bus.Contains("Removable", StringComparison.OrdinalIgnoreCase)
            || bus.Contains("SD", StringComparison.OrdinalIgnoreCase)
            || bus.Contains("MMC", StringComparison.OrdinalIgnoreCase)
            || model.Contains("USB", StringComparison.OrdinalIgnoreCase);
    }
}

using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Drivers;

/// <summary>
/// Matches enumerated Windows devices against a loaded SDI-compatible driver index,
/// evaluates Windows driver ranking, OEM specificity, high-risk protections, confirmed downgrade history,
/// and computes the compact Dashboard DriverHealthSummary.
/// </summary>
public sealed class DriverMatchingService
{
    public (IReadOnlyList<DriverEvaluationResult> Results, DriverHealthSummary Summary) EvaluateInventory(
        IReadOnlyList<InstalledDriverDevice> devices,
        IReadOnlyList<DriverIndexEntry> indexEntries,
        IReadOnlyDictionary<string, IReadOnlyList<DriverVersionHistoryRecord>>? versionHistoryByDevice = null,
        IReadOnlySet<string>? ignoredKeys = null,
        bool isIndexAvailable = false,
        bool isScanIncomplete = false,
        int osMajorVersion = 10,
        int osBuildNumber = 22631,
        string osArchitecture = "x64",
        DateTime? scanCompletedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(indexEntries);

        var results = new List<DriverEvaluationResult>(devices.Count);
        var now = scanCompletedUtc ?? DateTime.UtcNow;

        // Build O(1) HWID/CompatibleID lookup index so matching scales cleanly to millions of SDI records
        Dictionary<string, List<DriverIndexEntry>>? entriesById = null;
        if (isIndexAvailable && indexEntries.Count > 0)
        {
            entriesById = new Dictionary<string, List<DriverIndexEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in indexEntries)
            {
                foreach (var h in entry.HardwareIds)
                {
                    if (string.IsNullOrWhiteSpace(h)) continue;
                    if (!entriesById.TryGetValue(h, out var list)) { list = []; entriesById[h] = list; }
                    list.Add(entry);
                }
                foreach (var c in entry.CompatibleIds)
                {
                    if (string.IsNullOrWhiteSpace(c)) continue;
                    if (!entriesById.TryGetValue(c, out var list)) { list = []; entriesById[c] = list; }
                    list.Add(entry);
                }
            }
        }

        foreach (var device in devices)
        {
            var (isHighRisk, highRiskReason) = DriverCompatibilityEvaluator.EvaluateHighRisk(device);

            // Find best compatible candidate using Windows driver ranking (lowest rank, then newest version/date)
            DriverIndexEntry? bestCandidate = null;
            DriverMatchTier bestTier = DriverMatchTier.None;
            int bestRank = int.MaxValue;
            string bestMatchReason = isIndexAvailable ? "No matching package found in loaded SDI index." : "Online/local SDI index unavailable — update status unknown.";

            if (entriesById is not null)
            {
                var candidateSet = new HashSet<DriverIndexEntry>(ReferenceEqualityComparer.Instance);
                foreach (var hwid in device.HardwareIds)
                    if (entriesById.TryGetValue(hwid, out var list))
                        foreach (var e in list) candidateSet.Add(e);
                foreach (var compat in device.CompatibleIds)
                    if (entriesById.TryGetValue(compat, out var list))
                        foreach (var e in list) candidateSet.Add(e);

                foreach (var entry in candidateSet)
                {
                    var (tier, rank, reason) = DriverCompatibilityEvaluator.EvaluateMatch(
                        device, entry, osMajorVersion, osBuildNumber, osArchitecture);
                    if (tier == DriverMatchTier.None) continue;

                    bool better = bestCandidate is null
                        || rank < bestRank
                        || (rank == bestRank && DriverCompatibilityEvaluator.CompareNumericVersions(entry.Version, bestCandidate.Version) > 0)
                        || (rank == bestRank && DriverCompatibilityEvaluator.CompareNumericVersions(entry.Version, bestCandidate.Version) == 0
                            && (entry.ReleaseDateUtc ?? DateTime.MinValue) > (bestCandidate.ReleaseDateUtc ?? DateTime.MinValue));

                    if (better)
                    {
                        bestCandidate = entry;
                        bestTier = tier;
                        bestRank = rank;
                        bestMatchReason = reason;
                    }
                }
            }

            // Check confirmed downgrade from local SQLite version history
            IReadOnlyList<DriverVersionHistoryRecord> devHist = versionHistoryByDevice is not null && versionHistoryByDevice.TryGetValue(device.DeviceInstanceId, out var h)
                ? h : [];
            string? confirmedPrevNewer = DriverCompatibilityEvaluator.DetectConfirmedDowngrade(device, devHist);

            // Determine authoritative status
            DriverStatus status;
            string recReason;
            bool isIgnored = bestCandidate is not null && ignoredKeys is not null
                && ignoredKeys.Contains($"{device.DeviceInstanceId}::{bestCandidate.Version}");

            if (device.IsDisabled)
            {
                status = DriverStatus.DisabledDevice;
                recReason = "Device is disabled in Windows Device Manager (Problem Code 22).";
            }
            else if (device.ProblemCode == 28 || (!device.HasDriverInstalled && (!device.IsStatusOk || device.ProblemCode == 1)))
            {
                status = DriverStatus.MissingDriver;
                recReason = bestCandidate is not null
                    ? $"No driver installed (Code {device.ProblemCode}). Compatible package {bestCandidate.Version} ({bestCandidate.Provider}) found via {bestTier}."
                    : $"No driver installed for this device (Windows Problem Code {device.ProblemCode}).";
            }
            else if (!device.HasDriverInstalled && device.IsStatusOk && device.ProblemCode == 0)
            {
                // Healthy bus/service enumerator (e.g. Bluetooth SPP profile) managed by parent stack — NOT a missing driver!
                status = isIndexAvailable ? DriverStatus.UpToDate : DriverStatus.Unknown;
                recReason = "Managed by Windows parent driver stack (Status: OK, Problem Code 0).";
            }
            else if (device.ProblemCode != 0)
            {
                status = DriverStatus.DriverProblem;
                recReason = $"Windows reported device problem code {device.ProblemCode} ({device.ProblemDescription ?? "Device error"}).";
            }
            else if (device.IsRestartRequired)
            {
                status = DriverStatus.RestartRequired;
                recReason = "Windows indicates a restart is required to activate the staged/installed driver.";
            }
            else if (confirmedPrevNewer is not null)
            {
                status = DriverStatus.Downgraded;
                recReason = $"Confirmed downgrade: local history recorded newer version {confirmedPrevNewer} before current {device.DriverVersion}.";
            }
            else if (!isIndexAvailable)
            {
                status = DriverStatus.Unknown;
                recReason = "Local driver inventory collected; SDI index not loaded so update availability is unknown.";
            }
            else if (bestCandidate is null)
            {
                status = DriverStatus.UpToDate;
                recReason = "No newer compatible driver found in the loaded SDI index.";
            }
            else
            {
                int cmp = DriverCompatibilityEvaluator.CompareNumericVersions(bestCandidate.Version, device.DriverVersion);
                bool oemBlocked = DriverCompatibilityEvaluator.IsBlockedByOemSpecificityGuard(device, bestCandidate, bestTier);

                if (oemBlocked && cmp > 0)
                {
                    status = DriverStatus.ReviewRequired;
                    recReason = $"Newer generic package ({bestCandidate.Version}) exists, but current driver ({device.DriverVersion}) is OEM-specific. Manual review required.";
                }
                else if (cmp > 0)
                {
                    bool candidateIsOlderByDate = bestCandidate.ReleaseDateUtc.HasValue
                        && device.DriverDateUtc.HasValue
                        && bestCandidate.ReleaseDateUtc.Value.Date < device.DriverDateUtc.Value.Date;

                    if (isIgnored)
                    {
                        status = DriverStatus.OptionalUpdate;
                        recReason = $"Update {bestCandidate.Version} is available (ignored by user).";
                    }
                    else if (candidateIsOlderByDate)
                    {
                        status = DriverStatus.ReviewRequired;
                        recReason = $"Higher version number ({bestCandidate.Version}) has an older release date ({bestCandidate.ReleaseDateUtc:yyyy-MM-dd}) than installed driver ({device.DriverVersion}, {device.DriverDateUtc:yyyy-MM-dd}). Manual review required.";
                    }
                    else if (isHighRisk)
                    {
                        status = DriverStatus.ReviewRequired;
                        recReason = $"Update {bestCandidate.Version} available for high-risk device. {highRiskReason}";
                    }
                    else if (bestTier >= DriverMatchTier.HardwareIdSubsystem)
                    {
                        status = DriverStatus.RecommendedUpdate;
                        recReason = $"Newer signed exact/subsystem-matched driver {bestCandidate.Version} available ({bestMatchReason}).";
                    }
                    else
                    {
                        status = DriverStatus.UpdateAvailable;
                        recReason = $"Compatible newer driver {bestCandidate.Version} available ({bestMatchReason}).";
                    }
                }
                else if (cmp < 0)
                {
                    status = DriverStatus.CurrentDriverNewer;
                    recReason = $"Installed driver ({device.DriverVersion}) is newer than catalog package ({bestCandidate.Version}).";
                }
                else
                {
                    status = DriverStatus.UpToDate;
                    recReason = $"Installed driver ({device.DriverVersion}) matches latest catalog version.";
                }
            }

            string compatDetails = bestCandidate is not null
                ? $"Arch: {bestCandidate.Architecture} · Min Win: {bestCandidate.MinWindowsMajor} ({bestCandidate.MinWindowsBuild}) · Rank: 0x{bestRank:X4} · Package Verification: Pending download · Pack: {bestCandidate.DriverPackName}"
                : bestMatchReason;

            results.Add(new DriverEvaluationResult
            {
                Device = device,
                AvailablePackage = bestCandidate,
                Status = status,
                MatchTier = bestTier,
                WindowsRankScore = bestRank,
                IsHighRisk = isHighRisk,
                HighRiskReason = highRiskReason,
                IsIgnoredVersion = isIgnored,
                RequiresRestart = device.IsRestartRequired || (bestCandidate?.RestartLikelyRequired == true),
                RecommendationReason = recReason,
                CompatibilityDetails = compatDetails,
                ConfirmedPreviousNewerVersion = confirmedPrevNewer,
                IsSelectedForInstall = false // Never preselect drivers automatically
            });
        }

        // Compute separated Dashboard summary (never lumping ReviewRequired into eligible UpdatesAvailableCount)
        var present = results.Where(r => r.Device.IsPresent).ToList();
        int currentNewer = present.Count(r => r.Status == DriverStatus.CurrentDriverNewer);
        int upToDate = present.Count(r => r.Status is DriverStatus.UpToDate or DriverStatus.CurrentDriverNewer);
        int recommended = present.Count(r => r.Status == DriverStatus.RecommendedUpdate);
        int optional = present.Count(r => r.Status is DriverStatus.UpdateAvailable or DriverStatus.OptionalUpdate);
        int manualReview = present.Count(r => r.Status == DriverStatus.ReviewRequired);
        int eligibleUpdates = recommended + optional;
        int missing = present.Count(r => r.Status == DriverStatus.MissingDriver);
        int downgraded = present.Count(r => r.Status == DriverStatus.Downgraded);
        int problems = present.Count(r => r.Status is DriverStatus.DriverProblem or DriverStatus.Incompatible or DriverStatus.RestartRequired);
        int disabled = present.Count(r => r.Status == DriverStatus.DisabledDevice);
        int unknown = present.Count(r => r.Status == DriverStatus.Unknown);

        string headline;
        if (isScanIncomplete)
            headline = "Scan incomplete — update status unknown";
        else if (!isIndexAvailable)
            headline = $"{present.Count} devices inventoried · Index unavailable (update status unknown)";
        else if (missing > 0 || problems > 0)
            headline = $"{recommended} recommended · {optional} available · {missing} missing · {problems} problem(s)";
        else if (eligibleUpdates > 0 || manualReview > 0 || downgraded > 0)
            headline = $"{recommended} recommended · {optional} available · {manualReview} manual review";
        else
            headline = $"All {upToDate} checked drivers up to date";

        var summary = new DriverHealthSummary
        {
            HasCompletedScan = !isScanIncomplete,
            IsIndexAvailable = isIndexAvailable,
            IsScanIncompleteOrFailed = isScanIncomplete,
            LastSuccessfulScanUtc = isScanIncomplete ? null : now,
            TotalPresentDevices = present.Count,
            UpToDateCount = upToDate,
            RecommendedUpdatesCount = recommended,
            OptionalUpdatesCount = optional,
            ManualReviewCount = manualReview,
            CurrentDriverNewerCount = currentNewer,
            UpdatesAvailableCount = eligibleUpdates,
            MissingDriversCount = missing,
            DowngradedCount = downgraded,
            DriverProblemsCount = problems,
            DisabledDevicesCount = disabled,
            UnknownUpdateStatusCount = unknown,
            StatusHeadline = headline
        };

        return (results, summary);
    }
}

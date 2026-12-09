// Derived from official CrystalDiskMark v9.0.3 (https://github.com/hiyohiyo/CrystalDiskMark)
// DiskBench.cpp & DiskMarkDlg.cpp (Copyright 2008-2026 hiyohiyo / Noriyuki Miyazaki, MIT License).
// Clean-room C# implementation for SystemPulse Pro (MIT License).

using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed record BenchmarkWorkloadSpec(
    string Name,
    string AccessPattern,
    int BlockSizeKb,
    int QueueDepth,
    int Threads,
    int DurationSeconds,
    bool IsRandom,
    bool IsWrite,
    int WritePercent = 0);

public sealed record ReadOnlyConsentEvaluation(
    bool IsAllowed,
    bool UsesExistingFile,
    bool RequiresScratchCreation,
    string? BlockReason);

/// <summary>
/// Upstream CrystalDiskMark v9.0.3-equivalent DiskSpd workload profile definitions,
/// command-line builder, multi-pass Max-Score / Min-Latency aggregator, and strict
/// zero-write / explicit-consent Read-Only safety validator.
/// </summary>
public static class CrystalDiskMarkMethodology
{
    public const long MinimumExistingReadOnlyFileBytes = 32L * 1024L * 1024L; // 32 MiB

    public static bool IsEffectiveReadOnly(BenchmarkRequest request) =>
        request.ReadOnlyMode || request.Preset == BenchmarkPreset.ThoroughReadOnly;

    public static bool IsCrystalDiskMarkPreset(BenchmarkPreset preset) =>
        preset is BenchmarkPreset.CrystalDiskMarkDefault
            or BenchmarkPreset.CrystalDiskMarkNvme
            or BenchmarkPreset.CrystalDiskMarkRealWorld;

    /// <summary>
    /// Validates Read-Only Mode safety before any directory or scratch file is created:
    /// - Never silently creates or writes a benchmark scratch file when Read-Only Mode is active.
    /// - Permits strictly zero-write benchmarking against an existing readable file (>= 32 MiB),
    ///   OR one-time scratch file preparation ONLY when explicit user disclosure &amp; consent is provided.
    /// </summary>
    public static ReadOnlyConsentEvaluation ValidateReadOnlySafety(BenchmarkRequest request, Func<string, (bool Exists, long LengthBytes, bool IsReparsePoint)>? fileProbe = null)
    {
        if (!IsEffectiveReadOnly(request))
            return new ReadOnlyConsentEvaluation(IsAllowed: true, UsesExistingFile: false, RequiresScratchCreation: true, BlockReason: null);

        if (!string.IsNullOrWhiteSpace(request.ExistingReadOnlyFilePath))
        {
            string p = request.ExistingReadOnlyFilePath.Trim();
            if (p.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
                p.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase))
            {
                return new ReadOnlyConsentEvaluation(
                    false, false, false,
                    "Raw physical device paths are permanently blocked for data safety. Select a regular existing file.");
            }

            (bool Exists, long LengthBytes, bool IsReparsePoint) info;
            if (fileProbe is not null)
            {
                info = fileProbe(p);
            }
            else
            {
                try
                {
                    if (!File.Exists(p))
                    {
                        info = (false, 0, false);
                    }
                    else
                    {
                        var fi = new FileInfo(p);
                        bool isReparse = (fi.Attributes & FileAttributes.ReparsePoint) != 0;
                        info = (true, fi.Length, isReparse);
                    }
                }
                catch
                {
                    info = (false, 0, false);
                }
            }

            if (!info.Exists)
            {
                return new ReadOnlyConsentEvaluation(
                    false, false, false,
                    $"Selected existing Read-Only benchmark file was not found: {p}");
            }
            if (info.IsReparsePoint)
            {
                return new ReadOnlyConsentEvaluation(
                    false, false, false,
                    "Symlink/reparse-point targets are blocked for Read-Only benchmark file safety.");
            }
            if (info.LengthBytes < MinimumExistingReadOnlyFileBytes)
            {
                return new ReadOnlyConsentEvaluation(
                    false, false, false,
                    $"Existing Read-Only file must be at least 32 MiB (selected file is {MetricFormatter.FormatBytes(info.LengthBytes)}).");
            }

            return new ReadOnlyConsentEvaluation(IsAllowed: true, UsesExistingFile: true, RequiresScratchCreation: false, BlockReason: null);
        }

        if (!request.AllowReadOnlyScratchFileCreation)
        {
            return new ReadOnlyConsentEvaluation(
                IsAllowed: false,
                UsesExistingFile: false,
                RequiresScratchCreation: true,
                BlockReason:
                    "READ-ONLY CONSENT REQUIRED: Unbuffered read benchmarking normally requires writing a temporary scratch file first. " +
                    "SystemPulse Pro will NOT silently create or write files in Read-Only Mode. Either select an existing readable file (>= 32 MiB) " +
                    "for strictly zero-write testing, or explicitly check the consent box to allow one-time temporary scratch file creation.");
        }

        return new ReadOnlyConsentEvaluation(IsAllowed: true, UsesExistingFile: false, RequiresScratchCreation: true, BlockReason: null);
    }

    /// <summary>
    /// Builds workload phase plans matching CrystalDiskMark v9.0.3 DiskMarkDlg.cpp lines 1218-1270
    /// and SystemPulse Pro presets. Never includes Write phases when Read-Only Mode is active.
    /// </summary>
    public static IReadOnlyList<BenchmarkWorkloadSpec> BuildWorkloadPlan(BenchmarkRequest request, int durationSec)
    {
        bool effectiveReadOnly = IsEffectiveReadOnly(request);
        var list = new List<BenchmarkWorkloadSpec>();

        // Individual single-workload execution (with configurable Queue Depth & Threads; always honors Read-Only Mode)
        if (request.WorkloadScope != BenchmarkWorkloadScope.AllProfileWorkloads)
        {
            (string baseTag, string pattern, int blockKb, int defQ, int defT, bool isRand) = request.WorkloadScope switch
            {
                BenchmarkWorkloadScope.Seq1MOnly => ("SEQ1M", "Sequential", 1024, 8, 1, false),
                BenchmarkWorkloadScope.Seq128KOnly => ("SEQ128K", "Sequential", 128, 32, 1, false),
                BenchmarkWorkloadScope.Rnd4KOnly => ("RND4K", "Random", 4, 32, 1, true),
                BenchmarkWorkloadScope.CustomSingle => (
                    (request.CustomIsRandom ?? false) ? $"RND{Math.Clamp(request.CustomBlockSizeKb ?? 4, 4, 4096)}K" : $"SEQ{Math.Clamp(request.CustomBlockSizeKb ?? 1024, 4, 4096)}K",
                    (request.CustomIsRandom ?? false) ? "Random" : "Sequential",
                    Math.Clamp(request.CustomBlockSizeKb ?? 1024, 4, 4096),
                    Math.Clamp(request.CustomQueueDepth ?? 8, 1, 64),
                    Math.Clamp(request.CustomThreads ?? 1, 1, 16),
                    request.CustomIsRandom ?? false),
                _ => ("SEQ1M", "Sequential", 1024, 8, 1, false)
            };

            int q = Math.Clamp(request.CustomQueueDepth ?? defQ, 1, 64);
            int t = Math.Clamp(request.CustomThreads ?? defT, 1, 16);
            string labelPrefix = $"{baseTag} Q{q}T{t}";

            list.Add(new($"{labelPrefix} Read", pattern, blockKb, q, t, durationSec, isRand, false, 0));
            if (!effectiveReadOnly)
                list.Add(new($"{labelPrefix} Write", pattern, blockKb, q, t, durationSec, isRand, true, 100));
            return list;
        }

        switch (request.Preset)
        {
            case BenchmarkPreset.CrystalDiskMarkDefault:
                // CrystalDiskMark v9.0.3 Default profile: SEQ1M Q8T1, SEQ1M Q1T1, RND4K Q32T1, RND4K Q1T1
                list.Add(new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, durationSec, false, false, 0));
                list.Add(new("SEQ1M Q1T1 Read", "Sequential", 1024, 1, 1, durationSec, false, false, 0));
                list.Add(new("RND4K Q32T1 Read", "Random", 4, 32, 1, durationSec, true, false, 0));
                list.Add(new("RND4K Q1T1 Read", "Random", 4, 1, 1, durationSec, true, false, 0));
                if (!effectiveReadOnly)
                {
                    list.Add(new("SEQ1M Q8T1 Write", "Sequential", 1024, 8, 1, durationSec, false, true, 100));
                    list.Add(new("SEQ1M Q1T1 Write", "Sequential", 1024, 1, 1, durationSec, false, true, 100));
                    list.Add(new("RND4K Q32T1 Write", "Random", 4, 32, 1, durationSec, true, true, 100));
                    list.Add(new("RND4K Q1T1 Write", "Random", 4, 1, 1, durationSec, true, true, 100));
                }
                break;

            case BenchmarkPreset.CrystalDiskMarkNvme:
                // CrystalDiskMark v9.0.3 NVMe SSD profile: SEQ1M Q8T1, SEQ128K Q32T1, RND4K Q32T16, RND4K Q1T1
                list.Add(new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, durationSec, false, false, 0));
                list.Add(new("SEQ128K Q32T1 Read", "Sequential", 128, 32, 1, durationSec, false, false, 0));
                list.Add(new("RND4K Q32T16 Read", "Random", 4, 32, 16, durationSec, true, false, 0));
                list.Add(new("RND4K Q1T1 Read", "Random", 4, 1, 1, durationSec, true, false, 0));
                if (!effectiveReadOnly)
                {
                    list.Add(new("SEQ1M Q8T1 Write", "Sequential", 1024, 8, 1, durationSec, false, true, 100));
                    list.Add(new("SEQ128K Q32T1 Write", "Sequential", 128, 32, 1, durationSec, false, true, 100));
                    list.Add(new("RND4K Q32T16 Write", "Random", 4, 32, 16, durationSec, true, true, 100));
                    list.Add(new("RND4K Q1T1 Write", "Random", 4, 1, 1, durationSec, true, true, 100));
                }
                break;

            case BenchmarkPreset.CrystalDiskMarkRealWorld:
                // CrystalDiskMark v9.0.3 Real World Performance profile: SEQ1M Q1T1, RND4K Q1T1
                list.Add(new("SEQ1M Q1T1 Read", "Sequential", 1024, 1, 1, durationSec, false, false, 0));
                list.Add(new("RND4K Q1T1 Read", "Random", 4, 1, 1, durationSec, true, false, 0));
                if (!effectiveReadOnly)
                {
                    list.Add(new("SEQ1M Q1T1 Write", "Sequential", 1024, 1, 1, durationSec, false, true, 100));
                    list.Add(new("RND4K Q1T1 Write", "Random", 4, 1, 1, durationSec, true, true, 100));
                }
                break;

            default:
                // SystemPulse Pro QuickSafe / Standard / ThoroughReadOnly
                list.Add(new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, durationSec, false, false, 0));
                if (!effectiveReadOnly)
                    list.Add(new("SEQ1M Q8T1 Write", "Sequential", 1024, 8, 1, durationSec, false, true, 100));

                list.Add(new("RND4K Q32T1 Read", "Random", 4, 32, 1, durationSec, true, false, 0));
                if (!effectiveReadOnly)
                    list.Add(new("RND4K Q32T1 Write", "Random", 4, 32, 1, durationSec, true, true, 100));

                if (request.Preset is BenchmarkPreset.Standard or BenchmarkPreset.ThoroughReadOnly)
                {
                    list.Add(new("RND4K Q1T1 Read", "Random", 4, 1, 1, durationSec, true, false, 0));
                    if (!effectiveReadOnly)
                        list.Add(new("RND4K Q1T1 Write", "Random", 4, 1, 1, durationSec, true, true, 100));
                }
                break;
        }

        return list;
    }

    /// <summary>
    /// Builds official Microsoft DiskSpd CLI arguments faithfully matching CrystalDiskMark DiskBench.cpp lines 768-913:
    /// -b{BlockSizeKb}K -o{QueueDepth} -t{Threads} -W{warmupSeconds} -S -w{0|100} [-r] [-Z{KB}K|-Z] -ag [-si] -d{Duration} -L -Rxml
    /// </summary>
    public static string BuildDiskSpdArguments(
        BenchmarkWorkloadSpec spec,
        string targetFilePath,
        BenchmarkTestDataPattern testDataPattern = BenchmarkTestDataPattern.Random,
        int warmupSeconds = 0)
    {
        var parts = new List<string>(14)
        {
            $"-b{spec.BlockSizeKb}K",
            $"-o{spec.QueueDepth}",
            $"-t{spec.Threads}",
            $"-W{Math.Max(0, warmupSeconds)}",
            "-S",
            $"-w{(spec.IsWrite ? (spec.WritePercent > 0 ? spec.WritePercent : 100) : 0)}"
        };

        if (spec.IsRandom)
            parts.Add("-r");

        // Write buffer entropy matching CrystalDiskMark DiskBench.cpp lines 768-803
        if (spec.IsWrite)
        {
            parts.Add(testDataPattern == BenchmarkTestDataPattern.AllZeroFill
                ? "-Z"
                : $"-Z{spec.BlockSizeKb}K");
        }

        parts.Add("-ag");

        // Interlocked sequential (-si) ONLY for multi-threaded sequential (DiskBench.cpp line 883)
        if (!spec.IsRandom && spec.Threads > 1)
            parts.Add("-si");

        parts.Add($"-d{spec.DurationSeconds}");
        parts.Add("-L");
        parts.Add("-Rxml");
        parts.Add($"\"{targetFilePath}\"");

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Aggregates multiple measured passes identically to CrystalDiskMark DiskBench.cpp lines 917-927:
    /// retains the peak Throughput (MB/s &amp; IOPS) and minimum average latency across measured passes.
    /// </summary>
    public static BenchmarkPhaseResult? AggregatePasses(IReadOnlyList<BenchmarkPhaseResult> measuredPasses)
    {
        if (measuredPasses.Count == 0)
            return null;
        if (measuredPasses.Count == 1)
            return measuredPasses[0];

        var bestThroughput = measuredPasses.OrderByDescending(p => p.ThroughputMbPerSec).First();
        var bestAvgLat = measuredPasses
            .Where(p => p.AverageLatencyMs.HasValue && p.AverageLatencyMs.Value > 0)
            .OrderBy(p => p.AverageLatencyMs!.Value)
            .FirstOrDefault();

        return bestThroughput with
        {
            AverageLatencyMs = bestAvgLat?.AverageLatencyMs ?? bestThroughput.AverageLatencyMs,
            P50LatencyMs = bestAvgLat?.P50LatencyMs ?? bestThroughput.P50LatencyMs,
            P99LatencyMs = bestAvgLat?.P99LatencyMs ?? bestThroughput.P99LatencyMs
        };
    }

    /// <summary>
    /// Converts throughput bytes/sec to decimal MB/s (10^6 B/s, matching CrystalDiskMark)
    /// or binary MiB/s (2^20 B/s).
    /// </summary>
    public static double ComputeThroughputMbPerSec(long bytesTransferred, double elapsedSeconds, bool useDecimalMegabytes = true)
    {
        if (bytesTransferred <= 0 || elapsedSeconds <= 0)
            return 0;
        double divisor = useDecimalMegabytes ? 1_000_000.0 : (1024.0 * 1024.0);
        return (bytesTransferred / divisor) / elapsedSeconds;
    }
}

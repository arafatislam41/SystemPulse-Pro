namespace SystemPulsePro.Core.Diagnostics;

public sealed record FrameTimingStatistics(
    double AverageFps,
    double OnePercentLowFps,
    double PointOnePercentLowFps,
    double AverageFrameMs,
    double P50FrameMs,
    double P95FrameMs,
    double P99FrameMs,
    double P999FrameMs,
    double AverageCpuSubmissionMs,
    int SampleCount);

public sealed record BandwidthSampleStatistics(
    double MedianGbPerSec,
    double MinGbPerSec,
    double MaxGbPerSec,
    double MeanGbPerSec,
    double CoefficientOfVariationPercent,
    int SampleCount);

/// <summary>
/// Pure deterministic mathematical helpers for GPU frame-time percentiles and Memory bandwidth
/// repeatability/budget accounting (AUD-015, AUD-016).
/// </summary>
public static class BenchmarkStatisticsMath
{
    public static FrameTimingStatistics ComputeFrameTimingStatistics(
        IReadOnlyList<double> gpuFrameTimesMs,
        IReadOnlyList<double>? cpuSubmissionTimesMs = null)
    {
        if (gpuFrameTimesMs is null || gpuFrameTimesMs.Count == 0)
            return new FrameTimingStatistics(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        var valid = gpuFrameTimesMs.Where(v => v > 0 && !double.IsNaN(v) && !double.IsInfinity(v)).ToArray();
        if (valid.Length == 0)
            return new FrameTimingStatistics(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        Array.Sort(valid);
        double avgMs = valid.Average();
        double p50 = PercentileNearestRank(valid, 0.50);
        double p95 = PercentileNearestRank(valid, 0.95);
        double p99 = PercentileNearestRank(valid, 0.99);
        double p999 = PercentileNearestRank(valid, 0.999);

        double avgFps = avgMs > 0 ? 1000.0 / avgMs : 0;
        double onePctLowFps = p99 > 0 ? 1000.0 / p99 : 0;
        double pointOnePctLowFps = p999 > 0 ? 1000.0 / p999 : 0;

        double avgCpuMs = 0;
        if (cpuSubmissionTimesMs is { Count: > 0 })
        {
            var validCpu = cpuSubmissionTimesMs.Where(v => v >= 0 && !double.IsNaN(v) && !double.IsInfinity(v)).ToArray();
            if (validCpu.Length > 0)
                avgCpuMs = validCpu.Average();
        }

        return new FrameTimingStatistics(
            avgFps, onePctLowFps, pointOnePctLowFps,
            avgMs, p50, p95, p99, p999, avgCpuMs, valid.Length);
    }

    public static BandwidthSampleStatistics ComputeBandwidthStatistics(IReadOnlyList<double> samplesGbPerSec)
    {
        if (samplesGbPerSec is null || samplesGbPerSec.Count == 0)
            return new BandwidthSampleStatistics(0, 0, 0, 0, 0, 0);

        var valid = samplesGbPerSec.Where(v => v > 0 && !double.IsNaN(v) && !double.IsInfinity(v)).ToArray();
        if (valid.Length == 0)
            return new BandwidthSampleStatistics(0, 0, 0, 0, 0, 0);

        Array.Sort(valid);
        double median = (valid.Length % 2 == 1)
            ? valid[valid.Length / 2]
            : (valid[valid.Length / 2 - 1] + valid[valid.Length / 2]) * 0.5;
        double min = valid[0];
        double max = valid[^1];
        double mean = valid.Average();

        double cvPct = 0;
        if (valid.Length >= 2 && mean > 1e-9)
        {
            double sumSq = 0;
            for (int i = 0; i < valid.Length; i++)
            {
                double d = valid[i] - mean;
                sumSq += d * d;
            }
            double stdDev = Math.Sqrt(sumSq / (valid.Length - 1));
            cvPct = (stdDev / mean) * 100.0;
        }

        return new BandwidthSampleStatistics(median, min, max, mean, cvPct, valid.Length);
    }

    /// <summary>
    /// Computes the maximum safe per-buffer WorkingSetMb for MemoryBenchmarkEngine accounting for
    /// ALL simultaneous buffers: src (WorkingSetMb) + dst (WorkingSetMb) + latency chain/order overhead (up to 136 MiB).
    /// Prevents the 2.2x RAM safety cap overrun (AUD-016).
    /// </summary>
    public static int ComputeSafeMemoryWorkingSetMb(int requestedWorkingSetMb, long safeRamAllocationLimitMb, bool includeRandomLatency)
    {
        long latencyReserveMb = includeRandomLatency ? 136 : 0;
        long availableForSrcDstMb = Math.Max(64, safeRamAllocationLimitMb - latencyReserveMb);
        int maxPerBufferMb = (int)Math.Clamp(availableForSrcDstMb / 2, 32, 1024);
        int normalizedReq = requestedWorkingSetMb <= 0 ? 256 : requestedWorkingSetMb;
        return Math.Clamp(normalizedReq, 32, maxPerBufferMb);
    }

    private static double PercentileNearestRank(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        int idx = Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }
}

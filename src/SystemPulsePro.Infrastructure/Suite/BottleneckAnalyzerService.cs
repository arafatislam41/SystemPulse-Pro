using System.Runtime.InteropServices;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Suite;

/// <summary>
/// Real-time evidence-based workload bottleneck analyzer.
/// Evaluates rolling multi-window telemetry across per-core CPU utilization, GPU utilization,
/// VRAM pressure, RAM utilization, read-only Windows PDH PhysicalDisk queue/latency/throughput counters,
/// and active thermal/power throttling. Never generates fabricated bottleneck percentages or
/// universal CPU/GPU compatibility scores.
/// </summary>
public sealed class BottleneckAnalyzerService : IBottleneckAnalyzer, IDisposable
{
    private readonly object _lock = new();
    private readonly Queue<TelemetryPoint> _window = new();
    private readonly bool _enablePdhCounters;
    private nint _pdhQuery;
    private nint _pdhQueueCounter;
    private nint _pdhLatencyCounter;
    private nint _pdhBytesCounter;
    private bool _pdhInitialized;
    private BottleneckAnalysisResult _latest = new();

    public BottleneckAnalyzerService() : this(enablePdhCounters: true) { }

    public BottleneckAnalyzerService(bool enablePdhCounters)
    {
        _enablePdhCounters = enablePdhCounters;
    }

    public BottleneckAnalysisResult LatestAnalysis
    {
        get { lock (_lock) return _latest; }
    }

    public void ResetObservationWindow()
    {
        lock (_lock)
        {
            _window.Clear();
            _latest = new BottleneckAnalysisResult
            {
                CapturedAtUtc = DateTime.UtcNow,
                Classification = BottleneckClassification.InsufficientEvidence,
                ClassificationLabel = "Insufficient Evidence",
                Confidence = BottleneckConfidence.Low,
                Summary = "Observation window reset. Run a real workload to evaluate active bottlenecks.",
                DetailedExplanation = "At least 3 consecutive telemetry samples under active load are required before classifying a system bottleneck."
            };
        }
    }

    public BottleneckAnalysisResult IngestSnapshot(HardwareSnapshot snapshot, ThrottlingStatusSnapshot throttling)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(throttling);

        lock (_lock)
        {
            var now = snapshot.TimestampUtc == default ? DateTime.UtcNow : snapshot.TimestampUtc;
            var (queueDepth, avgLatencyMs, diskThroughputMb) = ReadStoragePdhSafe();

            double? cpuAvg = snapshot.Cpu.TotalLoadPercent;
            var validCores = snapshot.Cpu.Cores.Where(c => c.LoadPercent.HasValue).Select(c => c.LoadPercent!.Value).ToList();
            double? cpuMaxCore = validCores.Count > 0 ? validCores.Max() : cpuAvg;

            var primaryGpu = snapshot.Gpus.FirstOrDefault();
            double? gpuLoad = primaryGpu?.CoreLoadPercent;
            double? vramPressure = (primaryGpu?.VramUsedMb is >= 0 && primaryGpu.VramTotalMb is > 0)
                ? Math.Clamp((primaryGpu.VramUsedMb.Value / primaryGpu.VramTotalMb.Value) * 100.0, 0, 100)
                : primaryGpu?.VramLoadPercent;
            double? ramPressure = snapshot.Ram.TotalPhysicalGb > 0 ? snapshot.Ram.UsagePercent : null;

            _window.Enqueue(new TelemetryPoint(
                now,
                cpuAvg,
                cpuMaxCore,
                gpuLoad,
                vramPressure,
                ramPressure,
                queueDepth,
                avgLatencyMs,
                diskThroughputMb,
                throttling.CpuThermalThrottling || throttling.GpuThermalThrottling,
                throttling.CpuPowerThrottling || throttling.CpuCurrentThrottling || throttling.GpuPowerThrottling));

            while (_window.Count > 60 || (_window.Count > 1 && (now - _window.Peek().TimestampUtc).TotalSeconds > 60))
                _window.Dequeue();

            _latest = AnalyzeWindow(_window.ToList(), now);
            return _latest;
        }
    }

    private static BottleneckAnalysisResult AnalyzeWindow(IReadOnlyList<TelemetryPoint> points, DateTime now)
    {
        if (points.Count < 3)
        {
            return new BottleneckAnalysisResult
            {
                CapturedAtUtc = now,
                ObservationWindowSeconds = points.Count > 1 ? Math.Round((points[^1].TimestampUtc - points[0].TimestampUtc).TotalSeconds, 1) : 0,
                SampleCount = points.Count,
                Classification = BottleneckClassification.InsufficientEvidence,
                ClassificationLabel = "Insufficient Evidence",
                Confidence = BottleneckConfidence.Low,
                Summary = $"Gathering baseline samples ({points.Count}/3 minimum).",
                DetailedExplanation = "Sustained workload observation requires multiple consecutive telemetry samples to avoid single-spike false positives."
            };
        }

        double windowSec = Math.Max(1.0, Math.Round((points[^1].TimestampUtc - points[0].TimestampUtc).TotalSeconds, 1));
        double? avgCpu = Mean(points.Select(p => p.CpuAvg));
        double? avgMaxCore = Mean(points.Select(p => p.CpuMaxCore));
        double? avgGpu = Mean(points.Select(p => p.GpuLoad));
        double? avgVram = Mean(points.Select(p => p.VramPressure));
        double? avgRam = Mean(points.Select(p => p.RamPressure));
        double? avgQueue = Mean(points.Select(p => p.StorageQueueDepth));
        double? avgLatMs = Mean(points.Select(p => p.StorageLatencyMs));
        double? avgDiskMb = Mean(points.Select(p => p.StorageThroughputMb));

        int thermalSamples = points.Count(p => p.ThermalThrottling);
        int powerSamples = points.Count(p => p.PowerThrottling);
        bool thermalObserved = thermalSamples >= Math.Max(2, points.Count / 4);
        bool powerObserved = powerSamples >= Math.Max(2, points.Count / 4);

        var evidence = new List<BottleneckEvidenceItem>();
        if (avgCpu.HasValue)
            evidence.Add(new BottleneckEvidenceItem("CPU (Aggregate)", "Average Utilization", $"{avgCpu:F1}%", avgCpu.Value, avgCpu >= 85 ? "Sustained multi-core saturation" : "Normal headroom"));
        if (avgMaxCore.HasValue)
            evidence.Add(new BottleneckEvidenceItem("CPU (Peak Core)", "Busiest Core / Thread", $"{avgMaxCore:F1}%", avgMaxCore.Value, avgMaxCore >= 92 ? "Single-thread / primary-core saturation" : "No single-core saturation"));
        if (avgGpu.HasValue)
            evidence.Add(new BottleneckEvidenceItem("GPU", "Core Utilization", $"{avgGpu:F1}%", avgGpu.Value, avgGpu >= 92 ? "Sustained GPU compute/render saturation" : "GPU headroom available"));
        if (avgVram.HasValue)
            evidence.Add(new BottleneckEvidenceItem("VRAM", "Dedicated Memory Pressure", $"{avgVram:F1}%", avgVram.Value, avgVram >= 90 ? "High VRAM allocation pressure (risk of PCIe spillover)" : "Sufficient VRAM headroom"));
        if (avgRam.HasValue)
            evidence.Add(new BottleneckEvidenceItem("System RAM", "Physical Memory Utilization", $"{avgRam:F1}%", avgRam.Value, avgRam >= 88 ? "High RAM pressure (risk of OS paging)" : "Healthy RAM headroom"));
        if (avgQueue.HasValue || avgLatMs.HasValue)
        {
            double ioScore = Math.Min(100, Math.Max((avgQueue ?? 0) * 25.0, (avgLatMs ?? 0) * 3.0));
            evidence.Add(new BottleneckEvidenceItem(
                "Storage I/O",
                "Queue Depth / Avg Latency",
                $"QD {(avgQueue?.ToString("F2") ?? "N/A")} · {(avgLatMs?.ToString("F1") ?? "N/A")} ms · {(avgDiskMb?.ToString("F1") ?? "N/A")} MB/s",
                ioScore,
                (avgQueue >= 2.0 || avgLatMs >= 20.0) ? "Elevated disk I/O wait / queue saturation" : "Storage I/O responsive"));
        }
        if (thermalObserved)
            evidence.Add(new BottleneckEvidenceItem("Thermals", "Thermal Throttling", $"{thermalSamples}/{points.Count} samples", 98, "Active thermal throttling is capping clock speeds"));
        if (powerObserved)
            evidence.Add(new BottleneckEvidenceItem("Power Delivery", "Power / Current Limit", $"{powerSamples}/{points.Count} samples", 90, "Power or current limit throttling is constraining boost clocks"));

        var activeLimits = new List<BottleneckClassification>();
        if (thermalObserved) activeLimits.Add(BottleneckClassification.ThermalLimited);
        if (powerObserved) activeLimits.Add(BottleneckClassification.PowerLimited);
        if (avgRam >= 88.0) activeLimits.Add(BottleneckClassification.RamCapacityLimited);
        if (avgVram >= 92.0) activeLimits.Add(BottleneckClassification.VramCapacityLimited);
        if (avgQueue >= 2.5 && (avgLatMs is >= 15.0 || avgDiskMb is >= 150.0)) activeLimits.Add(BottleneckClassification.StorageIoLimited);

        bool cpuSaturated = (avgCpu >= 85.0) || (avgMaxCore >= 92.0 && (avgGpu is null or < 80.0));
        bool gpuSaturated = avgGpu >= 92.0;

        if (cpuSaturated && !gpuSaturated) activeLimits.Add(BottleneckClassification.CpuLimited);
        else if (gpuSaturated && !cpuSaturated) activeLimits.Add(BottleneckClassification.GpuLimited);
        else if (cpuSaturated && gpuSaturated)
        {
            activeLimits.Add(BottleneckClassification.CpuLimited);
            activeLimits.Add(BottleneckClassification.GpuLimited);
        }

        bool isUnderMeaningfulLoad =
            (avgCpu is >= 25.0) || (avgMaxCore is >= 45.0) || (avgGpu is >= 25.0) ||
            (avgRam is >= 80.0) || (avgVram is >= 80.0) || (avgQueue is >= 1.5) ||
            thermalObserved || powerObserved;

        BottleneckClassification classification;
        BottleneckConfidence confidence;
        string summary;
        string explanation;

        if (!isUnderMeaningfulLoad)
        {
            classification = BottleneckClassification.InsufficientEvidence;
            confidence = BottleneckConfidence.Low;
            summary = "System is currently idle or lightly loaded — no active workload bottleneck.";
            explanation = $"Over the last {windowSec:F0} s ({points.Count} samples), CPU ({avgCpu?.ToString("F1") ?? "N/A"}%), GPU ({avgGpu?.ToString("F1") ?? "N/A"}%), RAM ({avgRam?.ToString("F1") ?? "N/A"}%), and Storage I/O remained below saturation. Run an active workload or benchmark to diagnose a real bottleneck.";
        }
        else if (activeLimits.Count == 0)
        {
            classification = BottleneckClassification.Balanced;
            confidence = points.Count >= 8 ? BottleneckConfidence.High : BottleneckConfidence.Moderate;
            summary = "Balanced active workload — no single subsystem is critically saturated.";
            explanation = $"Over {windowSec:F0} s ({points.Count} samples), CPU, GPU, memory, storage, and thermals operated within balanced headroom without sustained saturation.";
        }
        else if (activeLimits.Count > 1 && !(activeLimits.Count == 2 && activeLimits.Contains(BottleneckClassification.ThermalLimited) && (activeLimits.Contains(BottleneckClassification.CpuLimited) || activeLimits.Contains(BottleneckClassification.GpuLimited))))
        {
            classification = BottleneckClassification.MixedLimitation;
            confidence = points.Count >= 8 ? BottleneckConfidence.High : BottleneckConfidence.Moderate;
            var names = string.Join(" + ", activeLimits.Select(FormatClassificationLabel));
            summary = $"Mixed limitation observed: {names}.";
            explanation = $"Multiple subsystems exhibited sustained saturation simultaneously during the {windowSec:F0} s observation window ({points.Count} samples): {names}.";
        }
        else
        {
            classification = activeLimits.Contains(BottleneckClassification.ThermalLimited)
                ? BottleneckClassification.ThermalLimited
                : activeLimits[0];
            confidence = points.Count >= 10 ? BottleneckConfidence.High : BottleneckConfidence.Moderate;
            summary = $"{FormatClassificationLabel(classification)} observed over {windowSec:F0} s ({points.Count} samples).";
            explanation = BuildDetailedExplanation(classification, avgCpu, avgMaxCore, avgGpu, avgRam, avgVram, avgQueue, avgLatMs, windowSec, points.Count);
        }

        return new BottleneckAnalysisResult
        {
            CapturedAtUtc = now,
            ObservationWindowSeconds = windowSec,
            SampleCount = points.Count,
            Classification = classification,
            ClassificationLabel = FormatClassificationLabel(classification),
            Confidence = confidence,
            Summary = summary,
            DetailedExplanation = explanation,
            CpuAveragePercent = avgCpu.HasValue ? Math.Round(avgCpu.Value, 1) : null,
            CpuMaxCorePercent = avgMaxCore.HasValue ? Math.Round(avgMaxCore.Value, 1) : null,
            GpuLoadPercent = avgGpu.HasValue ? Math.Round(avgGpu.Value, 1) : null,
            VramPressurePercent = avgVram.HasValue ? Math.Round(avgVram.Value, 1) : null,
            RamPressurePercent = avgRam.HasValue ? Math.Round(avgRam.Value, 1) : null,
            StorageQueueDepth = avgQueue.HasValue ? Math.Round(avgQueue.Value, 2) : null,
            StorageAvgLatencyMs = avgLatMs.HasValue ? Math.Round(avgLatMs.Value, 2) : null,
            StorageThroughputMbPerSec = avgDiskMb.HasValue ? Math.Round(avgDiskMb.Value, 1) : null,
            ThermalThrottlingObserved = thermalObserved,
            PowerThrottlingObserved = powerObserved,
            EvidenceItems = evidence
        };
    }

    public static string FormatClassificationLabel(BottleneckClassification c) => c switch
    {
        BottleneckClassification.CpuLimited => "CPU-Limited Workload",
        BottleneckClassification.GpuLimited => "GPU-Limited Workload",
        BottleneckClassification.RamCapacityLimited => "RAM Capacity Limitation",
        BottleneckClassification.VramCapacityLimited => "VRAM Capacity Limitation",
        BottleneckClassification.StorageIoLimited => "Storage I/O Limitation",
        BottleneckClassification.ThermalLimited => "Thermal Limitation",
        BottleneckClassification.PowerLimited => "Power Limitation",
        BottleneckClassification.MixedLimitation => "Mixed Limitation",
        BottleneckClassification.Balanced => "Balanced Workload",
        _ => "Insufficient Evidence"
    };

    private static string BuildDetailedExplanation(
        BottleneckClassification c,
        double? cpu, double? maxCore, double? gpu, double? ram, double? vram, double? qd, double? lat,
        double sec, int samples) => c switch
    {
        BottleneckClassification.CpuLimited =>
            $"CPU utilization averaged {cpu:F1}% (peak core {maxCore:F1}%) while GPU utilization remained {gpu?.ToString("F1") ?? "N/A"}% across {samples} samples ({sec:F0} s). The workload is constrained by processor throughput or single-thread latency.",
        BottleneckClassification.GpuLimited =>
            $"GPU utilization sustained {gpu:F1}% while CPU utilization averaged {cpu?.ToString("F1") ?? "N/A"}% across {samples} samples ({sec:F0} s). Rendering or compute throughput is limited by the graphics processor.",
        BottleneckClassification.RamCapacityLimited =>
            $"Physical RAM pressure reached {ram:F1}% across {samples} samples ({sec:F0} s), increasing page-file activity and memory allocation stalls.",
        BottleneckClassification.VramCapacityLimited =>
            $"Dedicated GPU VRAM pressure reached {vram:F1}% across {samples} samples ({sec:F0} s), risking shared system-memory spillover over PCIe.",
        BottleneckClassification.StorageIoLimited =>
            $"Storage I/O queue depth averaged {qd:F2} with {lat:F1} ms latency across {samples} samples ({sec:F0} s), indicating disk throughput or seek wait.",
        BottleneckClassification.ThermalLimited =>
            $"Active thermal throttling reduced operating frequencies during load across {samples} samples ({sec:F0} s). Inspect cooling airflow, heatsink contact, and fan curves.",
        BottleneckClassification.PowerLimited =>
            $"Power or current limits constrained boost frequencies under active load across {samples} samples ({sec:F0} s).",
        _ => $"Evaluated {samples} samples over {sec:F0} s."
    };

    // ---------- Read-only Windows PDH (pdh.dll) storage queue/latency/throughput counters ----------

    private (double? QueueDepth, double? AvgLatencyMs, double? ThroughputMbSec) ReadStoragePdhSafe()
    {
        if (!_enablePdhCounters) return (null, null, null);
        try
        {
            if (!_pdhInitialized)
            {
                _pdhInitialized = true;
                if (PdhOpenQueryW(null, 0, out _pdhQuery) != 0)
                {
                    _pdhQuery = 0;
                    return (null, null, null);
                }
                PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Current Disk Queue Length", 0, out _pdhQueueCounter);
                PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Avg. Disk sec/Transfer", 0, out _pdhLatencyCounter);
                PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Disk Bytes/sec", 0, out _pdhBytesCounter);
                PdhCollectQueryData(_pdhQuery);
                return (0, 0, 0);
            }

            if (_pdhQuery == 0 || PdhCollectQueryData(_pdhQuery) != 0)
                return (null, null, null);

            double? qd = ReadPdhDouble(_pdhQueueCounter);
            double? latSec = ReadPdhDouble(_pdhLatencyCounter);
            double? bps = ReadPdhDouble(_pdhBytesCounter);
            return (
                qd.HasValue ? Math.Max(0, qd.Value) : null,
                latSec.HasValue ? Math.Max(0, latSec.Value * 1000.0) : null,
                bps.HasValue ? Math.Max(0, bps.Value / (1024.0 * 1024.0)) : null);
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static double? ReadPdhDouble(nint counter)
    {
        if (counter == 0) return null;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, out _, out var val) == 0 && val.CStatus <= 1)
            return val.DoubleValue;
        return null;
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, nuint dwUserData, out nint phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nuint dwUserData, out nint phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(nint hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint hQuery);

    private static double? Mean(IEnumerable<double?> values)
    {
        var list = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return list.Count > 0 ? list.Average() : null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_pdhQuery != 0)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = 0;
                _pdhInitialized = false;
            }
        }
    }

    private sealed record TelemetryPoint(
        DateTime TimestampUtc,
        double? CpuAvg,
        double? CpuMaxCore,
        double? GpuLoad,
        double? VramPressure,
        double? RamPressure,
        double? StorageQueueDepth,
        double? StorageLatencyMs,
        double? StorageThroughputMb,
        bool ThermalThrottling,
        bool PowerThrottling);
}

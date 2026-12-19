using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Services;

public interface IHardwareTopologyService
{
    Task<HardwareTopologySnapshot> CaptureTopologyAsync(CancellationToken cancellationToken = default);
}

public interface IThermalThrottlingDetector
{
    ThrottlingStatusSnapshot EvaluateSnapshot(HardwareSnapshot snapshot);
    ThrottlingStatusSnapshot LatestStatus { get; }
    void ResetHistory();
}

public interface IBottleneckAnalyzer
{
    BottleneckAnalysisResult IngestSnapshot(HardwareSnapshot snapshot, ThrottlingStatusSnapshot throttling);
    BottleneckAnalysisResult LatestAnalysis { get; }
    void ResetObservationWindow();
}

public interface IWheaMonitorService
{
    int CountRecentWheaEvents(DateTime sinceUtc);
}

public interface IGpuAdapterDiscoveryService
{
    Task<IReadOnlyList<GpuAdapterDescriptor>> DiscoverAdaptersAsync(CancellationToken cancellationToken = default);
}

public interface ISafetySupervisor
{
    DiagnosticToolKind? ActiveIntensiveTool { get; }
    bool IsAnyIntensiveToolRunning { get; }
    SafetyPolicyConfig CurrentPolicy { get; }
    void UpdatePolicy(SafetyPolicyConfig policy);
    SafetyPreCheckResult EvaluatePreCheck(DiagnosticToolKind tool, HardwareSnapshot? latestSnapshot, int requestedDurationSeconds, int requestedIntensityPercent = 100, long requestedRamMb = 0, long requestedVramMb = 0, GpuAdapterDescriptor? selectedGpu = null);
    Task<DiagnosticRunRecord> ExecuteSupervisedAsync(
        DiagnosticToolKind tool,
        DiagnosticWorkerCommand command,
        Func<HardwareSnapshot?> snapshotProvider,
        IProgress<DiagnosticProgressUpdate>? progress = null,
        GpuAdapterDescriptor? selectedGpu = null,
        int requestedDurationSeconds = 60,
        int requestedIntensityPercent = 100,
        long requestedRamMb = 0,
        long requestedVramMb = 0,
        CancellationToken cancellationToken = default);
    void RequestEmergencyStop(string reason = "Stopped by user");
    void RequestEmergencyStop(string reason, bool immediateKill) => RequestEmergencyStop(reason);
    IDisposable? TryAcquireExclusiveWorkload(DiagnosticToolKind tool, out string? blockReason)
    {
        blockReason = null;
        return null;
    }
}

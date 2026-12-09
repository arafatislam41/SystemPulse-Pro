using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Suite;

/// <summary>
/// Centralized Unified Safety Supervisor & Isolated Worker Process Host shared by all benchmarks
/// and stability tests. Guarantees explicit user initiation, mutual exclusion, pre-test capability
/// validation, real-time thermal/WHEA/TDR/watchdog monitoring, and deterministic JobObject cleanup.
/// </summary>
public sealed class SafetySupervisorService : ISafetySupervisor, IGpuAdapterDiscoveryService
{
    private readonly IWheaMonitorService _wheaMonitor;
    private readonly IThermalThrottlingDetector _throttlingDetector;
    private readonly SemaphoreSlim _exclusiveRunLock = new(1, 1);
    private readonly object _stateLock = new();

    private SafetyPolicyConfig _policy = new();
    private DiagnosticToolKind? _activeTool;
    private CancellationTokenSource? _activeEmergencyCts;
    private string? _emergencyAbortReason;
    private IReadOnlyList<GpuAdapterDescriptor>? _cachedGpuAdapters;

    public SafetySupervisorService(
        IWheaMonitorService wheaMonitor,
        IThermalThrottlingDetector throttlingDetector)
    {
        _wheaMonitor = wheaMonitor;
        _throttlingDetector = throttlingDetector;
    }

    public DiagnosticToolKind? ActiveIntensiveTool
    {
        get { lock (_stateLock) return _activeTool; }
    }

    public bool IsAnyIntensiveToolRunning => ActiveIntensiveTool.HasValue;

    public SafetyPolicyConfig CurrentPolicy
    {
        get { lock (_stateLock) return _policy; }
    }

    public void UpdatePolicy(SafetyPolicyConfig policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        lock (_stateLock) _policy = policy;
    }

    public void RequestEmergencyStop(string reason = "Stopped by user")
    {
        lock (_stateLock)
        {
            _emergencyAbortReason ??= reason;
            try { _activeEmergencyCts?.Cancel(); } catch { }
        }
    }

    public SafetyPreCheckResult EvaluatePreCheck(
        DiagnosticToolKind tool,
        HardwareSnapshot? latestSnapshot,
        int requestedDurationSeconds,
        int requestedIntensityPercent = 100,
        long requestedRamMb = 0,
        long requestedVramMb = 0,
        GpuAdapterDescriptor? selectedGpu = null)
    {
        var policy = CurrentPolicy;
        var active = ActiveIntensiveTool;

        long totalRamMb = latestSnapshot?.Ram.TotalPhysicalGb > 0
            ? (long)(latestSnapshot.Ram.TotalPhysicalGb * 1024.0)
            : (long)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));

        long availRamMb = latestSnapshot?.Ram.AvailablePhysicalGb > 0
            ? (long)(latestSnapshot.Ram.AvailablePhysicalGb * 1024.0)
            : totalRamMb / 2;

        double? cpuTemp = latestSnapshot?.Cpu.PackageTemperatureC;
        var matchedGpu = selectedGpu is not null
            ? latestSnapshot?.Gpus.FirstOrDefault(g => g.Name.Contains(selectedGpu.Name, StringComparison.OrdinalIgnoreCase)) ?? latestSnapshot?.Gpus.FirstOrDefault()
            : latestSnapshot?.Gpus.FirstOrDefault();

        double? gpuTemp = matchedGpu?.TemperatureC ?? matchedGpu?.HotSpotTemperatureC;
        double? vramTemp = matchedGpu?.MemoryTemperatureC;
        long vramMb = selectedGpu?.DedicatedVideoMemoryMb > 0
            ? selectedGpu.DedicatedVideoMemoryMb
            : (matchedGpu?.VramTotalMb is > 0 ? (long)matchedGpu.VramTotalMb.Value : 0);

        bool hasGpu = selectedGpu is not null
            ? !selectedGpu.IsSoftwareAdapter
            : (latestSnapshot?.Gpus.Count > 0 || (_cachedGpuAdapters?.Any(a => !a.IsSoftwareAdapter) ?? true));

        var ctx = new SafetyPreCheckContext
        {
            Tool = tool,
            RequestedDurationSeconds = requestedDurationSeconds,
            RequestedIntensityPercent = requestedIntensityPercent,
            RequestedRamAllocationMb = requestedRamMb,
            RequestedVramAllocationMb = requestedVramMb,
            TotalSystemRamMb = totalRamMb,
            AvailableSystemRamMb = availRamMb,
            DedicatedGpuVramMb = vramMb,
            HasSupportedGpuAdapter = hasGpu,
            CurrentCpuTempC = cpuTemp,
            CurrentGpuTempC = gpuTemp,
            CurrentVramTempC = vramTemp,
            IsAnotherIntensiveTestRunning = active.HasValue,
            ActiveOtherTool = active
        };

        return SafetySupervisorEvaluator.EvaluatePreCheck(ctx, policy);
    }

    public async Task<IReadOnlyList<GpuAdapterDescriptor>> DiscoverAdaptersAsync(CancellationToken cancellationToken = default)
    {
        var workerPath = ResolveWorkerExecutablePath();
        if (workerPath is null)
            return [];

        using var job = new Win32JobObject();
        using var proc = StartWorkerProcess(workerPath);
        if (proc is null) return [];
        job.TryAssignProcess(proc);

        try
        {
            var cmd = new DiagnosticWorkerCommand
            {
                CommandType = "DiscoverGpus",
                ParentProcessId = Environment.ProcessId
            };
            await proc.StandardInput.WriteLineAsync(JsonSerializer.Serialize(cmd));
            await proc.StandardInput.FlushAsync(cancellationToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            while (!timeoutCts.IsCancellationRequested)
            {
                var line = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token);
                if (line is null) break;
                var ev = TryDeserializeEvent(line);
                if (ev?.EventType == "GpuAdapters" && ev.GpuAdapters is not null)
                {
                    _cachedGpuAdapters = ev.GpuAdapters;
                    return ev.GpuAdapters;
                }
            }
        }
        catch
        {
            // Fall through to cached/empty list cleanly
        }
        finally
        {
            job.TerminateAll(0);
        }

        return _cachedGpuAdapters ?? [];
    }

    public async Task<DiagnosticRunRecord> ExecuteSupervisedAsync(
        DiagnosticToolKind tool,
        DiagnosticWorkerCommand command,
        Func<HardwareSnapshot?> snapshotProvider,
        IProgress<DiagnosticProgressUpdate>? progress = null,
        GpuAdapterDescriptor? selectedGpu = null,
        int requestedDurationSeconds = 60,
        int requestedIntensityPercent = 100,
        long requestedRamMb = 0,
        long requestedVramMb = 0,
        CancellationToken cancellationToken = default)
    {
        var initialSnap = snapshotProvider();
        var preCheck = EvaluatePreCheck(tool, initialSnap, requestedDurationSeconds, requestedIntensityPercent, requestedRamMb, requestedVramMb, selectedGpu);
        if (!preCheck.IsAllowed)
        {
            return new DiagnosticRunRecord
            {
                ToolKind = tool,
                ToolDisplayName = tool.ToString(),
                EngineName = "SystemPulse Pro Safety Supervisor",
                FinalState = DiagnosticRunState.AbortedBySafety,
                CompletionReason = preCheck.HardBlockReason ?? "Blocked by safety pre-check.",
                Notes = string.Join(" ", preCheck.Warnings)
            };
        }

        if (!await _exclusiveRunLock.WaitAsync(0, cancellationToken))
        {
            return new DiagnosticRunRecord
            {
                ToolKind = tool,
                ToolDisplayName = tool.ToString(),
                EngineName = "SystemPulse Pro Safety Supervisor",
                FinalState = DiagnosticRunState.AbortedBySafety,
                CompletionReason = $"Another intensive workload ({ActiveIntensiveTool}) is already active."
            };
        }

        var workerPath = ResolveWorkerExecutablePath();
        if (workerPath is null)
        {
            _exclusiveRunLock.Release();
            return new DiagnosticRunRecord
            {
                ToolKind = tool,
                ToolDisplayName = tool.ToString(),
                EngineName = "SystemPulse Pro Isolated Worker",
                FinalState = DiagnosticRunState.Failed,
                CompletionReason = "Isolated worker executable (SystemPulsePro.Worker.exe) was not found next to the application."
            };
        }

        using var emergencyCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, emergencyCts.Token);

        lock (_stateLock)
        {
            _activeTool = tool;
            _activeEmergencyCts = emergencyCts;
            _emergencyAbortReason = null;
        }

        var startedUtc = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        double? maxCpuTemp = initialSnap?.Cpu.PackageTemperatureC;
        double? maxGpuTemp = initialSnap?.Gpus.FirstOrDefault()?.TemperatureC;
        int throttlingCount = 0;
        int wheaDelta = 0;
        long observedErrors = 0;
        bool observedDeviceLost = false;
        DateTime lastHeartbeatUtc = DateTime.UtcNow;
        DiagnosticRunRecord? workerResult = null;
        string? workerFailure = null;
        bool safetyAborted = false;
        string? safetyAbortReason = null;

        using var job = new Win32JobObject();
        Process? proc = null;

        try
        {
            // Enforce clamped parameters from safety pre-check before dispatching to worker
            var safeCommand = EnforceSafeCommandBounds(command, preCheck) with { ParentProcessId = Environment.ProcessId };
            proc = StartWorkerProcess(workerPath);
            if (proc is null)
            {
                return new DiagnosticRunRecord
                {
                    ToolKind = tool,
                    ToolDisplayName = tool.ToString(),
                    EngineName = "SystemPulse Pro Isolated Worker",
                    FinalState = DiagnosticRunState.Failed,
                    CompletionReason = "Failed to launch isolated workload worker process."
                };
            }

            job.TryAssignProcess(proc);

            var payloadLine = JsonSerializer.Serialize(safeCommand);
            await proc.StandardInput.WriteLineAsync(payloadLine);
            await proc.StandardInput.FlushAsync(linkedCts.Token);

            // Background safety supervisor watchdog loop (evaluates temps, throttling, WHEA, worker heartbeat)
            var watchdogTask = Task.Run(async () =>
            {
                int tick = 0;
                while (!linkedCts.IsCancellationRequested && !proc.HasExited)
                {
                    try { await Task.Delay(500, linkedCts.Token); }
                    catch (OperationCanceledException) { break; }

                    tick++;
                    var snap = snapshotProvider();
                    var policy = CurrentPolicy;

                    double? cTemp = snap?.Cpu.PackageTemperatureC;
                    var gpuInfo = selectedGpu is not null
                        ? snap?.Gpus.FirstOrDefault(g => g.Name.Contains(selectedGpu.Name, StringComparison.OrdinalIgnoreCase)) ?? snap?.Gpus.FirstOrDefault()
                        : snap?.Gpus.FirstOrDefault();
                    double? gTemp = gpuInfo?.TemperatureC ?? gpuInfo?.HotSpotTemperatureC;
                    double? vTemp = gpuInfo?.MemoryTemperatureC;

                    if (cTemp.HasValue) maxCpuTemp = maxCpuTemp.HasValue ? Math.Max(maxCpuTemp.Value, cTemp.Value) : cTemp.Value;
                    if (gTemp.HasValue) maxGpuTemp = maxGpuTemp.HasValue ? Math.Max(maxGpuTemp.Value, gTemp.Value) : gTemp.Value;

                    if (snap is not null)
                    {
                        var th = _throttlingDetector.LatestStatus;
                        if (th.AnyThrottlingActive) throttlingCount++;
                    }

                    // Check WHEA every 2 seconds (lightweight EventLog query)
                    if (tick % 4 == 0)
                    {
                        wheaDelta = _wheaMonitor.CountRecentWheaEvents(startedUtc);
                    }

                    var live = new SafetyLiveTelemetry
                    {
                        Tool = tool,
                        ElapsedSeconds = sw.Elapsed.TotalSeconds,
                        EffectiveMaxDurationSeconds = preCheck.EffectiveMaxDurationSeconds,
                        CpuTempC = cTemp,
                        GpuTempC = gTemp,
                        VramTempC = vTemp,
                        CalculationErrors = Interlocked.Read(ref observedErrors),
                        WheaErrorsDelta = wheaDelta,
                        GpuDeviceLost = Volatile.Read(ref observedDeviceLost),
                        SecondsSinceLastWorkerHeartbeat = (DateTime.UtcNow - lastHeartbeatUtc).TotalSeconds
                    };

                    var decision = SafetySupervisorEvaluator.EvaluateLiveSafety(live, policy);
                    if (decision.ShouldAbort)
                    {
                        safetyAborted = true;
                        safetyAbortReason = decision.AbortReason;
                        RequestEmergencyStop(decision.AbortReason ?? "Aborted by Safety Supervisor");
                        break;
                    }
                }
            }, CancellationToken.None);

            // Read structured worker JSON events until exit or cancellation
            while (!linkedCts.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await proc.StandardOutput.ReadLineAsync(linkedCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line is null) break;
                lastHeartbeatUtc = DateTime.UtcNow;

                var ev = TryDeserializeEvent(line);
                if (ev is null) continue;

                if (ev.DeviceLost)
                    Volatile.Write(ref observedDeviceLost, true);

                switch (ev.EventType)
                {
                    case "Heartbeat":
                        break;
                    case "Progress" when ev.Progress is not null:
                        Interlocked.Exchange(ref observedErrors, ev.Progress.ErrorsDetected);
                        progress?.Report(ev.Progress);
                        break;
                    case "Completed" when ev.Result is not null:
                        Interlocked.Exchange(ref observedErrors, ev.Result.ErrorsDetected);
                        workerResult = ev.Result;
                        break;
                    case "Error":
                        workerFailure = ev.ErrorMessage ?? "Worker reported an unexpected error.";
                        break;
                }
            }

            // Ensure immediate deterministic termination if cancelled or aborted
            if (linkedCts.IsCancellationRequested && !proc.HasExited)
            {
                try
                {
                    await proc.StandardInput.WriteLineAsync("STOP");
                    await proc.StandardInput.FlushAsync();
                }
                catch { }

                if (!proc.WaitForExit(1000))
                {
                    job.TerminateAll(1);
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
            }

            try { await watchdogTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        finally
        {
            job.TerminateAll(0);
            try { proc?.Dispose(); } catch { }
            lock (_stateLock)
            {
                _activeTool = null;
                _activeEmergencyCts = null;
            }
            _exclusiveRunLock.Release();
        }

        sw.Stop();
        var finalWhea = _wheaMonitor.CountRecentWheaEvents(startedUtc);
        wheaDelta = Math.Max(wheaDelta, finalWhea);

        DiagnosticRunState finalState;
        string reason;
        if (safetyAborted)
        {
            finalState = DiagnosticRunState.AbortedBySafety;
            reason = safetyAbortReason ?? "Aborted by Unified Safety Supervisor.";
        }
        else if (cancellationToken.IsCancellationRequested || _emergencyAbortReason is not null)
        {
            finalState = DiagnosticRunState.Cancelled;
            reason = _emergencyAbortReason ?? "Cancelled by user.";
        }
        else if (!string.IsNullOrWhiteSpace(workerFailure))
        {
            finalState = DiagnosticRunState.Failed;
            reason = workerFailure;
        }
        else if (workerResult is not null)
        {
            finalState = workerResult.FinalState;
            reason = workerResult.CompletionReason;
        }
        else
        {
            finalState = DiagnosticRunState.Failed;
            reason = "Worker exited without returning a final result.";
        }

        if (workerResult is not null)
        {
            return workerResult with
            {
                DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2),
                FinalState = finalState,
                CompletionReason = reason,
                MaxCpuTempC = maxCpuTemp.HasValue ? Math.Round(maxCpuTemp.Value, 1) : workerResult.MaxCpuTempC,
                MaxGpuTempC = maxGpuTemp.HasValue ? Math.Round(maxGpuTemp.Value, 1) : workerResult.MaxGpuTempC,
                ThrottlingEventsDetected = throttlingCount,
                WheaEventsDetected = wheaDelta,
                DeviceResetDetected = workerResult.DeviceResetDetected || observedDeviceLost,
                Notes = preCheck.Warnings.Count > 0
                    ? string.Join(" ", preCheck.Warnings.Append(workerResult.Notes).Where(s => !string.IsNullOrWhiteSpace(s)))
                    : workerResult.Notes
            };
        }

        return new DiagnosticRunRecord
        {
            ToolKind = tool,
            ToolDisplayName = tool.ToString(),
            EngineName = "SystemPulse Pro Isolated Worker",
            EngineVersion = AppIdentity.Version,
            ExecutedAtUtc = startedUtc,
            DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 2),
            FinalState = finalState,
            CompletionReason = reason,
            MaxCpuTempC = maxCpuTemp.HasValue ? Math.Round(maxCpuTemp.Value, 1) : null,
            MaxGpuTempC = maxGpuTemp.HasValue ? Math.Round(maxGpuTemp.Value, 1) : null,
            ErrorsDetected = observedErrors,
            ThrottlingEventsDetected = throttlingCount,
            WheaEventsDetected = wheaDelta,
            DeviceResetDetected = observedDeviceLost,
            Notes = string.Join(" ", preCheck.Warnings)
        };
    }

    private static DiagnosticWorkerCommand EnforceSafeCommandBounds(DiagnosticWorkerCommand cmd, SafetyPreCheckResult preCheck)
    {
        return cmd with
        {
            CpuStress = cmd.CpuStress is null ? null : cmd.CpuStress with
            {
                DurationSeconds = Math.Min(cmd.CpuStress.DurationSeconds, preCheck.EffectiveMaxDurationSeconds),
                IntensityPercent = Math.Min(cmd.CpuStress.IntensityPercent, preCheck.EffectiveMaxIntensityPercent)
            },
            GpuStress = cmd.GpuStress is null ? null : cmd.GpuStress with
            {
                DurationSeconds = Math.Min(cmd.GpuStress.DurationSeconds, preCheck.EffectiveMaxDurationSeconds),
                IntensityPercent = Math.Min(cmd.GpuStress.IntensityPercent, preCheck.EffectiveMaxIntensityPercent)
            },
            RamTest = cmd.RamTest is null ? null : cmd.RamTest with
            {
                DurationSeconds = Math.Min(cmd.RamTest.DurationSeconds, preCheck.EffectiveMaxDurationSeconds),
                AllocationMb = Math.Clamp(cmd.RamTest.AllocationMb, 64, Math.Max(64, preCheck.SafeRamAllocationLimitMb))
            },
            VramTest = cmd.VramTest is null ? null : cmd.VramTest with
            {
                DurationSeconds = Math.Min(cmd.VramTest.DurationSeconds, preCheck.EffectiveMaxDurationSeconds),
                AllocationMb = Math.Clamp(cmd.VramTest.AllocationMb, 64, Math.Max(64, preCheck.SafeVramAllocationLimitMb))
            },
            MemoryBenchmark = cmd.MemoryBenchmark is null ? null : cmd.MemoryBenchmark with
            {
                WorkingSetMb = (int)Math.Clamp(cmd.MemoryBenchmark.WorkingSetMb, 32, Math.Max(64, Math.Min(1024, preCheck.SafeRamAllocationLimitMb)))
            }
        };
    }

    public static string? ResolveWorkerExecutablePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "SystemPulsePro.Worker.exe"),
            Path.Combine(baseDir, "worker", "SystemPulsePro.Worker.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "SystemPulsePro.Worker", "bin", "Debug", "net10.0-windows", "SystemPulsePro.Worker.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "SystemPulsePro.Worker", "bin", "Release", "net10.0-windows", "SystemPulsePro.Worker.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "SystemPulsePro.Worker", "bin", "Debug", "net10.0-windows", "SystemPulsePro.Worker.exe")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "SystemPulsePro.Worker", "bin", "Release", "net10.0-windows", "SystemPulsePro.Worker.exe"))
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static Process? StartWorkerProcess(string workerPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = workerPath,
                WorkingDirectory = Path.GetDirectoryName(workerPath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            };
            var proc = Process.Start(psi);
            if (proc is not null)
            {
                // Keep UI responsive by running intensive workers slightly below normal priority
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            }
            return proc;
        }
        catch
        {
            return null;
        }
    }

    private static DiagnosticWorkerEvent? TryDeserializeEvent(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{'))
            return null;
        try
        {
            return JsonSerializer.Deserialize<DiagnosticWorkerEvent>(line);
        }
        catch
        {
            return null;
        }
    }
}

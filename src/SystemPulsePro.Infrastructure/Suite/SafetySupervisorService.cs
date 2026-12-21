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
    private Win32JobObject? _activeJob;
    private string? _emergencyAbortReason;
    private IReadOnlyList<GpuAdapterDescriptor>? _cachedGpuAdapters;
    private const int MaxStderrTailChars = 16 * 1024;
    private const double MaxSnapshotFreshnessSeconds = 6.0;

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

    public void RequestEmergencyStop(string reason = "Stopped by user") =>
        RequestEmergencyStop(reason, immediateKill: false);

    public void RequestEmergencyStop(string reason, bool immediateKill)
    {
        Win32JobObject? jobToKill = null;
        lock (_stateLock)
        {
            _emergencyAbortReason ??= reason;
            try { _activeEmergencyCts?.Cancel(); } catch { }
            if (immediateKill)
                jobToKill = _activeJob;
        }
        if (jobToKill is not null)
        {
            try { jobToKill.TerminateAll(1); } catch { }
        }
    }

    public IDisposable? TryAcquireExclusiveWorkload(DiagnosticToolKind tool, out string? blockReason)
    {
        if (!_exclusiveRunLock.Wait(0))
        {
            blockReason = $"Another intensive workload ({ActiveIntensiveTool}) is already running. Stop it before starting {tool}.";
            return null;
        }

        lock (_stateLock)
        {
            _activeTool = tool;
        }

        blockReason = null;
        return new ExclusiveWorkloadLease(this);
    }

    private sealed class ExclusiveWorkloadLease(SafetySupervisorService owner) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;
            lock (owner._stateLock)
            {
                owner._activeTool = null;
            }
            owner._exclusiveRunLock.Release();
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

        bool isSnapshotFresh = latestSnapshot is not null &&
            !latestSnapshot.IsSnapshotStale &&
            (DateTime.UtcNow - latestSnapshot.TimestampUtc).TotalSeconds <= MaxSnapshotFreshnessSeconds;
        bool isTelemetryStaleOrPaused = latestSnapshot is not null && !isSnapshotFresh;
        double? cpuTemp = isSnapshotFresh ? latestSnapshot!.Cpu.PackageTemperatureC : null;
        GpuMetrics? matchedGpu = isSnapshotFresh ? MatchGpuAdapterStrict(latestSnapshot!, selectedGpu) : null;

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
            IsTelemetryStaleOrPaused = isTelemetryStaleOrPaused,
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
        if (!job.TryAssignProcess(proc))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return _cachedGpuAdapters ?? [];
        }

        // Drain StandardError asynchronously to avoid 4 KiB pipe deadlock (AUD-009)
        _ = Task.Run(async () =>
        {
            try
            {
                while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is not null) { }
            }
            catch { }
        });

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
        int eventsReceived = 0;
        string lastEventType = "None";
        string lastStage = "Startup";
        DiagnosticRunRecord? workerResult = null;
        string? workerFailure = null;
        bool safetyAborted = false;
        string? safetyAbortReason = null;
        string? capturedEmergencyReason = null;

        using var job = new Win32JobObject();
        Process? proc = null;
        var stderrRing = new StringBuilder();
        var stderrLock = new object();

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

            if (!job.TryAssignProcess(proc))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new DiagnosticRunRecord
                {
                    ToolKind = tool,
                    ToolDisplayName = tool.ToString(),
                    EngineName = "SystemPulse Pro Isolated Worker",
                    FinalState = DiagnosticRunState.AbortedBySafety,
                    CompletionReason = "Failed to bind isolated worker process to Win32 Job Object containment (fail-closed safety abort)."
                };
            }

            lock (_stateLock)
            {
                _activeJob = job;
            }

            // Continuously drain StandardError asynchronously into a bounded 16 KiB tail ring buffer (AUD-009)
            var stderrTask = Task.Run(async () =>
            {
                try
                {
                    string? errLine;
                    while ((errLine = await proc.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
                    {
                        lock (stderrLock)
                        {
                            if (errLine.Length > MaxStderrTailChars)
                                errLine = errLine[^MaxStderrTailChars..];
                            if (stderrRing.Length + errLine.Length + 1 > MaxStderrTailChars)
                            {
                                int trim = Math.Min(stderrRing.Length, (stderrRing.Length + errLine.Length + 1) - MaxStderrTailChars);
                                stderrRing.Remove(0, trim);
                            }
                            stderrRing.AppendLine(errLine);
                        }
                    }
                }
                catch { }
            });

            var payloadLine = JsonSerializer.Serialize(safeCommand);
            await proc.StandardInput.WriteLineAsync(payloadLine).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(linkedCts.Token).ConfigureAwait(false);

            // Background safety supervisor watchdog loop (evaluates temps, staleness, throttling, WHEA, worker heartbeat)
            var watchdogTask = Task.Run(async () =>
            {
                int tick = 0;
                DateTime? staleSinceUtc = null;
                while (!linkedCts.IsCancellationRequested && !proc.HasExited)
                {
                    try { await Task.Delay(500, linkedCts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    tick++;
                    var snap = snapshotProvider();
                    var policy = CurrentPolicy;

                    bool snapFresh = snap is not null &&
                        !snap.IsSnapshotStale &&
                        (DateTime.UtcNow - snap.TimestampUtc).TotalSeconds <= MaxSnapshotFreshnessSeconds;

                    double staleSeconds = 0;
                    if (!snapFresh)
                    {
                        staleSinceUtc ??= DateTime.UtcNow;
                        staleSeconds = (DateTime.UtcNow - staleSinceUtc.Value).TotalSeconds;
                    }
                    else
                    {
                        staleSinceUtc = null;
                    }

                    double? cTemp = snapFresh ? snap!.Cpu.PackageTemperatureC : null;
                    var gpuInfo = snapFresh ? MatchGpuAdapterStrict(snap!, selectedGpu) : null;
                    double? gTemp = gpuInfo?.TemperatureC ?? gpuInfo?.HotSpotTemperatureC;
                    double? vTemp = gpuInfo?.MemoryTemperatureC;

                    if (cTemp.HasValue) maxCpuTemp = maxCpuTemp.HasValue ? Math.Max(maxCpuTemp.Value, cTemp.Value) : cTemp.Value;
                    if (gTemp.HasValue) maxGpuTemp = maxGpuTemp.HasValue ? Math.Max(maxGpuTemp.Value, gTemp.Value) : gTemp.Value;

                    if (snapFresh && snap is not null)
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
                        SecondsSinceLastWorkerHeartbeat = (DateTime.UtcNow - lastHeartbeatUtc).TotalSeconds,
                        IsTelemetryStaleOrPaused = !snapFresh,
                        TelemetryStaleSeconds = staleSeconds
                    };

                    var decision = SafetySupervisorEvaluator.EvaluateLiveSafety(live, policy);
                    if (decision.ShouldAbort)
                    {
                        safetyAborted = true;
                        safetyAbortReason = decision.AbortReason;
                        RequestEmergencyStop(decision.AbortReason ?? "Aborted by Safety Supervisor", immediateKill: true);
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
                    line = await proc.StandardOutput.ReadLineAsync(linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line is null) break;
                lastHeartbeatUtc = DateTime.UtcNow;

                var ev = TryDeserializeEvent(line);
                if (ev is null) continue;
                eventsReceived++;
                lastEventType = ev.EventType ?? "Unknown";

                if (ev.DeviceLost)
                    Volatile.Write(ref observedDeviceLost, true);

                switch (ev.EventType)
                {
                    case "Heartbeat":
                        break;
                    case "Progress" when ev.Progress is not null:
                        lastStage = ev.Progress.Stage ?? lastStage;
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

            // Ensure immediate deterministic non-blocking termination if cancelled or aborted (AUD-008)
            if (linkedCts.IsCancellationRequested && !proc.HasExited)
            {
                try
                {
                    await proc.StandardInput.WriteLineAsync("STOP").ConfigureAwait(false);
                    await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                }
                catch { }

                try
                {
                    using var graceCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                    await proc.WaitForExitAsync(graceCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    job.TerminateAll(1);
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
            }

            try { await watchdogTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }

            // Deterministically wait for worker exit and stderr pipe drain before inspecting ExitCode/stderr
            if (!linkedCts.IsCancellationRequested && !proc.HasExited)
            {
                try
                {
                    using var exitWaitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await proc.WaitForExitAsync(exitWaitCts.Token).ConfigureAwait(false);
                }
                catch { }
            }
            try { await stderrTask.WaitAsync(TimeSpan.FromMilliseconds(linkedCts.IsCancellationRequested ? 250 : 1000)).ConfigureAwait(false); } catch { }

            if (workerResult is null && string.IsNullOrWhiteSpace(workerFailure) && proc.HasExited && proc.ExitCode != 0)
            {
                string tail;
                lock (stderrLock) { tail = stderrRing.ToString().Trim(); }
                double hbAge = (DateTime.UtcNow - lastHeartbeatUtc).TotalSeconds;
                string diag = $"code {proc.ExitCode} (0x{unchecked((uint)proc.ExitCode):X8}), elapsed={sw.Elapsed.TotalSeconds:F2}s, events={eventsReceived}, lastEvent={lastEventType}, lastStage={lastStage}, lastHeartbeatAge={hbAge:F1}s";
                workerFailure = string.IsNullOrWhiteSpace(tail)
                    ? $"Worker exited abnormally ({diag})."
                    : $"Worker exited abnormally ({diag}): {tail}";
            }
        }
        finally
        {
            job.TerminateAll(0);
            try { proc?.Dispose(); } catch { }
            lock (_stateLock)
            {
                capturedEmergencyReason = _emergencyAbortReason;
                _activeJob = null;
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
        else if (cancellationToken.IsCancellationRequested || capturedEmergencyReason is not null)
        {
            finalState = DiagnosticRunState.Cancelled;
            reason = capturedEmergencyReason ?? "Cancelled by user.";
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
                // Account for ALL simultaneous worker buffers: src + dst + pointer-chasing latency overhead (AUD-016)
                WorkingSetMb = BenchmarkStatisticsMath.ComputeSafeMemoryWorkingSetMb(
                    cmd.MemoryBenchmark.WorkingSetMb,
                    preCheck.SafeRamAllocationLimitMb,
                    cmd.MemoryBenchmark.RunRandomLatency)
            }
        };
    }

    public static GpuMetrics? MatchGpuAdapterStrict(HardwareSnapshot snapshot, GpuAdapterDescriptor? selectedGpu)
    {
        if (snapshot.Gpus.Count == 0)
            return null;

        if (selectedGpu is null)
            return snapshot.Gpus.Count == 1 ? snapshot.Gpus[0] : snapshot.Gpus.FirstOrDefault();

        var matched = snapshot.Gpus.FirstOrDefault(g =>
            g.Name.Contains(selectedGpu.Name, StringComparison.OrdinalIgnoreCase) ||
            selectedGpu.Name.Contains(g.Name, StringComparison.OrdinalIgnoreCase));

        // Never fall back to a DIFFERENT GPU on multi-GPU systems (e.g. cool iGPU while stressing dGPU) (AUD-002)
        if (matched is null && snapshot.Gpus.Count == 1)
            matched = snapshot.Gpus[0];

        return matched;
    }

    public static string? ResolveWorkerExecutablePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "SystemPulsePro.Worker.exe"),
            Path.Combine(baseDir, "worker", "SystemPulsePro.Worker.exe")
        };

#if DEBUG
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "SystemPulsePro.Worker", "bin", "Debug", "net10.0-windows", "SystemPulsePro.Worker.exe")));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "SystemPulsePro.Worker", "bin", "Release", "net10.0-windows", "SystemPulsePro.Worker.exe")));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "SystemPulsePro.Worker", "bin", "Debug", "net10.0-windows", "SystemPulsePro.Worker.exe")));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "SystemPulsePro.Worker", "bin", "Release", "net10.0-windows", "SystemPulsePro.Worker.exe")));
#endif

        foreach (var c in candidates)
        {
            if (Diagnostics.DiskSpdBenchmarkService.IsSafeTrustedToolExecutable(c, "SystemPulsePro.Worker.exe", requireElevatedTrust: false))
                return c;
        }
        return null;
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

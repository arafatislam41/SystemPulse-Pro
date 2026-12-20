using System.Windows;
using Microsoft.Win32;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Hardware;

namespace SystemPulsePro.App.Services;

public sealed class RingSeries<T>
{
    private readonly object _sync = new();
    private readonly T[] _buffer;
    private int _start;
    private int _count;
    private T[]? _cachedSnapshot;

    public RingSeries(int capacity)
    {
        _buffer = new T[Math.Max(1, capacity)];
    }

    public int Count
    {
        get { lock (_sync) return _count; }
    }

    public void Add(T item)
    {
        lock (_sync)
        {
            if (_count < _buffer.Length)
            {
                _buffer[(_start + _count) % _buffer.Length] = item;
                _count++;
            }
            else
            {
                _buffer[_start] = item;
                _start = (_start + 1) % _buffer.Length;
            }

            _cachedSnapshot = null;
        }
    }

    public IReadOnlyList<T> Snapshot()
    {
        lock (_sync)
        {
            if (_cachedSnapshot is not null)
                return _cachedSnapshot;

            if (_count == 0)
                return Array.Empty<T>();

            var arr = new T[_count];
            int firstLen = Math.Min(_count, _buffer.Length - _start);
            Array.Copy(_buffer, _start, arr, 0, firstLen);
            if (_count > firstLen)
                Array.Copy(_buffer, 0, arr, firstLen, _count - firstLen);

            _cachedSnapshot = arr;
            return arr;
        }
    }
}

public sealed class LiveTelemetryRingBuffer
{
    private readonly RingSeries<DateTime> _timestamps;
    private readonly RingSeries<double?> _cpuLoad;
    private readonly RingSeries<double?> _cpuTemp;
    private readonly RingSeries<double?> _gpuLoad;
    private readonly RingSeries<double?> _gpuTemp;
    private readonly RingSeries<double?> _gpuVramPercent;
    private readonly RingSeries<double?> _ramUsage;
    private readonly RingSeries<double?> _powerWatts;
    private readonly RingSeries<double?> _measuredPowerWatts;
    private readonly RingSeries<double?> _estimatedPowerWatts;
    private readonly RingSeries<double?> _cpuPowerWatts;
    private readonly RingSeries<double?> _gpuPowerWatts;
    private readonly RingSeries<double?> _batteryPowerWatts;
    private readonly RingSeries<double?> _primaryFanRpm;
    private readonly RingSeries<double?> _peakSystemTempC;

    public LiveTelemetryRingBuffer(int capacity = 90)
    {
        _timestamps = new RingSeries<DateTime>(capacity);
        _cpuLoad = new RingSeries<double?>(capacity);
        _cpuTemp = new RingSeries<double?>(capacity);
        _gpuLoad = new RingSeries<double?>(capacity);
        _gpuTemp = new RingSeries<double?>(capacity);
        _gpuVramPercent = new RingSeries<double?>(capacity);
        _ramUsage = new RingSeries<double?>(capacity);
        _powerWatts = new RingSeries<double?>(capacity);
        _measuredPowerWatts = new RingSeries<double?>(capacity);
        _estimatedPowerWatts = new RingSeries<double?>(capacity);
        _cpuPowerWatts = new RingSeries<double?>(capacity);
        _gpuPowerWatts = new RingSeries<double?>(capacity);
        _batteryPowerWatts = new RingSeries<double?>(capacity);
        _primaryFanRpm = new RingSeries<double?>(capacity);
        _peakSystemTempC = new RingSeries<double?>(capacity);
    }

    public void Push(HardwareSnapshot s)
    {
        _timestamps.Add(s.TimestampUtc);
        _cpuLoad.Add(s.Cpu.TotalLoadPercent);
        _cpuTemp.Add(s.Cpu.PackageTemperatureC);
        var primaryGpu = s.Gpus.Count > 0 ? s.Gpus[0] : null;
        _gpuLoad.Add(primaryGpu?.CoreLoadPercent);
        _gpuTemp.Add(primaryGpu?.TemperatureC);
        _gpuVramPercent.Add(primaryGpu?.VramLoadPercent);
        _ramUsage.Add(s.Ram.TotalPhysicalGb > 0 ? s.Ram.UsagePercent : null);
        _powerWatts.Add(s.Power.WallPowerWatts ?? s.Power.EstimatedSystemWatts ?? s.Power.MeasuredComponentSumWatts);
        _measuredPowerWatts.Add(s.Power.MeasuredComponentSumWatts);
        _estimatedPowerWatts.Add(s.Power.EstimatedSystemWatts);
        _cpuPowerWatts.Add(s.Power.CpuPackageWatts ?? s.Cpu.PackagePowerWatts);
        _gpuPowerWatts.Add(s.Power.GpuTotalWatts ?? primaryGpu?.PowerWatts);
        double? battWatts = s.Battery.HasBattery
            ? (s.Battery.DischargeRateWatts is > 0 ? s.Battery.DischargeRateWatts : (s.Battery.ChargeRateWatts is > 0 ? s.Battery.ChargeRateWatts : null))
            : null;
        _batteryPowerWatts.Add(battWatts);
        double? primaryFan = s.Motherboard.CpuFanRpm
            ?? s.ThermalsAndFans.Fans.FirstOrDefault(f => f.Rpm.HasValue)?.Rpm;
        _primaryFanRpm.Add(primaryFan);
        _peakSystemTempC.Add(s.ThermalsAndFans.MaxSystemTemperatureC);
    }

    public IReadOnlyList<DateTime> Timestamps => _timestamps.Snapshot();
    public IReadOnlyList<double?> CpuLoad => _cpuLoad.Snapshot();
    public IReadOnlyList<double?> CpuTemp => _cpuTemp.Snapshot();
    public IReadOnlyList<double?> GpuLoad => _gpuLoad.Snapshot();
    public IReadOnlyList<double?> GpuTemp => _gpuTemp.Snapshot();
    public IReadOnlyList<double?> GpuVramPercent => _gpuVramPercent.Snapshot();
    public IReadOnlyList<double?> RamUsage => _ramUsage.Snapshot();
    public IReadOnlyList<double?> PowerWatts => _powerWatts.Snapshot();
    public IReadOnlyList<double?> MeasuredPowerWatts => _measuredPowerWatts.Snapshot();
    public IReadOnlyList<double?> EstimatedPowerWatts => _estimatedPowerWatts.Snapshot();
    public IReadOnlyList<double?> CpuPowerWatts => _cpuPowerWatts.Snapshot();
    public IReadOnlyList<double?> GpuPowerWatts => _gpuPowerWatts.Snapshot();
    public IReadOnlyList<double?> BatteryPowerWatts => _batteryPowerWatts.Snapshot();
    public IReadOnlyList<double?> PrimaryFanRpm => _primaryFanRpm.Snapshot();
    public IReadOnlyList<double?> PeakSystemTempC => _peakSystemTempC.Snapshot();
}

public sealed class TelemetryCoordinator : IDisposable
{
    private readonly IHardwareMonitorService _monitor;
    private readonly IHardwareInventoryService _inventoryService;
    private readonly IHistoryRepository _historyRepo;
    private readonly ISettingsService _settingsService;
    private readonly AlertEvaluator _alertEvaluator;
    private readonly IThermalThrottlingDetector _throttlingDetector;
    private readonly IBottleneckAnalyzer _bottleneckAnalyzer;
    private readonly ISafetySupervisor? _safetySupervisor;
    private readonly HardwareFailureWarningEngine _earlyWarningEngine = new();
    private readonly BlackBoxRecorderService _blackBox = new();
    private readonly Dictionary<string, StorageHealthSnapshotRecord> _lastRecordedStorageByUid = new(StringComparer.Ordinal);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private readonly SemaphoreSlim _pollSerialize = new(1, 1);
    private DateTime _lastPruneUtc = DateTime.MinValue;
    private DateTime _lastDbWriteUtc = DateTime.MinValue;
    private double _pendingMeasuredWh;
    private double _pendingEstimatedWh;
    private double _pendingWallWh;
    private double _pendingPeakWatts;
    private bool _powerEventsAttached;
    private bool _disposed;
    private long _pollCount;
    private long _cumulativePollMs;
    private long _lastPollDurationMs;
    private long _maxPollDurationMs;

    public LiveTelemetryRingBuffer LiveBuffer { get; } = new(90);
    public long TotalPollCount => Interlocked.Read(ref _pollCount);
    public long LastPollDurationMs => Interlocked.Read(ref _lastPollDurationMs);
    public long MaxPollDurationMs => Interlocked.Read(ref _maxPollDurationMs);
    public double AveragePollDurationMs
    {
        get
        {
            long count = Interlocked.Read(ref _pollCount);
            return count > 0 ? Interlocked.Read(ref _cumulativePollMs) / (double)count : 0;
        }
    }
    public HardwareSnapshot LatestSnapshot { get; private set; } = new();
    public HardwareInventory LatestInventory { get; private set; } = new();
    public ThrottlingStatusSnapshot LatestThrottling => _throttlingDetector.LatestStatus;
    public BottleneckAnalysisResult LatestBottleneck => _bottleneckAnalyzer.LatestAnalysis;
    public IReadOnlyList<HardwareEarlyWarning> LatestEarlyWarnings { get; private set; } = [];
    public HardwareFailureWarningEngine EarlyWarningEngine => _earlyWarningEngine;
    public BlackBoxRecorderService BlackBox => _blackBox;
    public bool IsPaused { get; set; }
    public bool IsHiddenInTray { get; set; }

    public event EventHandler<HardwareSnapshot>? SnapshotUpdated;
    public event Action<HardwareSnapshot>? BackgroundSnapshotCaptured;
    public event EventHandler<HardwareInventory>? InventoryUpdated;
    public event EventHandler<IReadOnlyList<AlertEvent>>? AlertsTriggered;

    public void EmitLatestSnapshotToUi()
    {
        var snap = LatestSnapshot;
        if (snap is not null)
            Dispatch(() => SnapshotUpdated?.Invoke(this, snap));
    }

    public TelemetryCoordinator(
        IHardwareMonitorService monitor,
        IHardwareInventoryService inventoryService,
        IHistoryRepository historyRepo,
        ISettingsService settingsService,
        AlertEvaluator alertEvaluator,
        IThermalThrottlingDetector throttlingDetector,
        IBottleneckAnalyzer bottleneckAnalyzer,
        ISafetySupervisor? safetySupervisor = null)
    {
        _monitor = monitor;
        _inventoryService = inventoryService;
        _historyRepo = historyRepo;
        _settingsService = settingsService;
        _alertEvaluator = alertEvaluator;
        _throttlingDetector = throttlingDetector;
        _bottleneckAnalyzer = bottleneckAnalyzer;
        _safetySupervisor = safetySupervisor;
    }

    public async Task StartAsync()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        await _settingsService.LoadAsync(ct);
        await _historyRepo.InitializeAsync(ct);

        // Run initial hardware monitor init & WMI inventory concurrently
        var initMonitor = _monitor.InitializeAsync(ct);
        var invTask = _inventoryService.CollectInventoryAsync(ct);
        await Task.WhenAll(initMonitor, invTask);

        LatestInventory = await invTask;
        Dispatch(() => InventoryUpdated?.Invoke(this, LatestInventory));

        // Capture first snapshot immediately so UI populates cleanly
        await PollOnceAsync(ct);

        if (!_powerEventsAttached)
        {
            try
            {
                SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
                _powerEventsAttached = true;
            }
            catch { }
        }

        _loopTask = Task.Run(() => PollingLoopAsync(ct), ct);
    }

    public void ResetStatistics()
    {
        _monitor.ResetStatistics();
        _ = RunSafeBackgroundRefreshAsync(includeSmart: false);
    }

    private async Task RunSafeBackgroundRefreshAsync(bool includeSmart)
    {
        try
        {
            if (!_disposed)
                await ForceRefreshAsync(includeSmart);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            HandlePowerModeChange(isSuspended: true);
        }
        else if (e.Mode == PowerModes.Resume)
        {
            HandlePowerModeChange(isSuspended: false);
        }
    }

    public void HandlePowerModeChange(bool isSuspended)
    {
        if (isSuspended)
        {
            // Abort any active benchmark or stress test safely before Windows suspends
            try { _safetySupervisor?.RequestEmergencyStop("System entering sleep/suspend mode.", immediateKill: true); } catch { }
            _monitor.HandlePowerModeChanged(isSuspended: true);
        }
        else
        {
            _monitor.HandlePowerModeChanged(isSuspended: false);
            _ = RunSafeBackgroundRefreshAsync(includeSmart: false);
        }
    }

    public async Task ForceRefreshAsync(bool includeSmart = true)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        if (includeSmart)
            await _monitor.RefreshSmartDiagnosticsAsync(_settingsService.Current, ct);
        await PollOnceAsync(ct);
    }

    /// <summary>
    /// Re-opens underlying hardware handles (e.g., immediately after verified PawnIO driver installation)
    /// and captures a fresh telemetry & SMART snapshot so newly unlocked sensors appear live.
    /// </summary>
    public async Task ReinitializeAndRefreshAsync()
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        await _monitor.ReinitializeHardwareAsync(ct);
        await _monitor.RefreshSmartDiagnosticsAsync(_settingsService.Current, ct);
        await PollOnceAsync(ct);
    }

    public async Task RefreshInventoryAsync()
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        LatestInventory = await _inventoryService.CollectInventoryAsync(ct);
        Dispatch(() => InventoryUpdated?.Invoke(this, LatestInventory));
    }

    private async Task PollingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                int delay = TrayClosePolicyEvaluator.ResolveEffectivePollingIntervalMs(
                    _settingsService.Current.PollingIntervalMs,
                    _settingsService.Current.BackgroundRefreshIntervalMs,
                    IsHiddenInTray,
                    _safetySupervisor?.IsAnyIntensiveToolRunning == true);
                await Task.Delay(delay, ct);

                if (IsPaused) continue;
                await PollOnceAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep monitoring loop resilient across transient hardware errors
                try { await Task.Delay(2000, ct); } catch { break; }
            }
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        if (!await _pollSerialize.WaitAsync(0, ct))
            return;

        try
        {
            var pollSw = System.Diagnostics.Stopwatch.StartNew();
            var settings = _settingsService.Current;
            var snapshot = await _monitor.CaptureSnapshotAsync(settings, ct);
            pollSw.Stop();
            long elapsedPollMs = pollSw.ElapsedMilliseconds;
            Interlocked.Exchange(ref _lastPollDurationMs, elapsedPollMs);
            Interlocked.Add(ref _cumulativePollMs, elapsedPollMs);
            Interlocked.Increment(ref _pollCount);
            long prevMax;
            while (elapsedPollMs > (prevMax = Interlocked.Read(ref _maxPollDurationMs)))
            {
                if (Interlocked.CompareExchange(ref _maxPollDurationMs, elapsedPollMs, prevMax) == prevMax)
                    break;
            }
            LatestSnapshot = snapshot;
            LiveBuffer.Push(snapshot);

            try
            {
                var throttle = _throttlingDetector.EvaluateSnapshot(snapshot);
                _bottleneckAnalyzer.IngestSnapshot(snapshot, throttle);
            }
            catch { }

            // Persist historical sample & batched daily energy rollup to SQLite WAL database
            // Throttle DB commits to >= 5s (first sample writes immediately) to reduce disk/WAL overhead
            // while accumulating 100% of trapezoidal Wh deltas without data loss.
            if (settings.EnableHistoryLogging)
            {
                if (_monitor is LibreHardwareMonitorService lhmSvc)
                {
                    var delta = lhmSvc.LastEnergyDelta;
                    if (delta.MeasuredWhDelta > 0) _pendingMeasuredWh += delta.MeasuredWhDelta;
                    if (delta.EstimatedWhDelta > 0) _pendingEstimatedWh += delta.EstimatedWhDelta;
                    if (delta.WallWhDelta > 0) _pendingWallWh += delta.WallWhDelta;
                    if (delta.ActiveWatts > _pendingPeakWatts) _pendingPeakWatts = delta.ActiveWatts;
                }

                bool shouldWriteDb = _lastDbWriteUtc == DateTime.MinValue ||
                                     (DateTime.UtcNow - _lastDbWriteUtc).TotalSeconds >= 5.0;

                if (shouldWriteDb)
                {
                    _lastDbWriteUtc = DateTime.UtcNow;

                    var maxDiskTemp = snapshot.StorageDrives.Where(d => d.TemperatureC.HasValue).Select(d => d.TemperatureC!.Value).DefaultIfEmpty().Max();
                    bool hasDiskTemp = snapshot.StorageDrives.Any(d => d.TemperatureC.HasValue);
                    var sysW = snapshot.Power.WallPowerWatts ?? snapshot.Power.EstimatedSystemWatts ?? snapshot.Power.MeasuredComponentSumWatts;
                    bool isEst = snapshot.Power.SystemTotalProvenance == DataProvenance.Estimated;

                    var sample = new TelemetryHistorySample(
                        0,
                        snapshot.TimestampUtc,
                        snapshot.Cpu.TotalLoadPercent,
                        snapshot.Cpu.PackageTemperatureC,
                        snapshot.Cpu.PackagePowerWatts,
                        snapshot.Gpus.FirstOrDefault()?.CoreLoadPercent,
                        snapshot.Gpus.FirstOrDefault()?.TemperatureC,
                        snapshot.Gpus.FirstOrDefault()?.PowerWatts,
                        snapshot.Ram.TotalPhysicalGb > 0 ? snapshot.Ram.UsagePercent : null,
                        hasDiskTemp ? maxDiskTemp : null,
                        sysW,
                        isEst,
                        snapshot.Health.OverallScore);

                    try { await _historyRepo.InsertSampleAsync(sample, ct); } catch { }

                    await FlushPendingEnergyDeltasAsync(ct);

                    if ((DateTime.UtcNow - _lastPruneUtc).TotalHours >= 6)
                    {
                        _lastPruneUtc = DateTime.UtcNow;
                        try
                        {
                            await _historyRepo.PruneOldSamplesAsync(settings.HistoryRetentionDays, ct);
                            await _historyRepo.PruneExcessRowsAsync(settings.MaxHistoryRows, ct);
                        }
                        catch { }
                    }
                }
            }

            // Evaluate alerts
            if (settings.EnableAlerts)
            {
                var newAlerts = _alertEvaluator.Evaluate(snapshot, settings.AlertRules);
                if (newAlerts.Count > 0)
                {
                    var saved = new List<AlertEvent>(newAlerts.Count);
                    foreach (var a in newAlerts)
                    {
                        try
                        {
                            var id = await _historyRepo.InsertAlertEventAsync(a, ct);
                            saved.Add(a with { Id = id });
                        }
                        catch
                        {
                            saved.Add(a);
                        }
                    }
                    Dispatch(() => AlertsTriggered?.Invoke(this, saved));
                }
            }

            // Evaluate explainable Hardware Failure Early Warnings & record change-based Storage Health History (zero extra smartctl calls)
            try
            {
                _blackBox.RecordSnapshot(snapshot, _safetySupervisor?.ActiveIntensiveTool?.ToString());
                LatestEarlyWarnings = _earlyWarningEngine.Evaluate(snapshot, _lastRecordedStorageByUid);
                foreach (var drive in snapshot.StorageDrives)
                {
                    var rec = DriveIdentityResolver.FromStorageDrive(drive, snapshot.TimestampUtc);
                    _lastRecordedStorageByUid.TryGetValue(rec.DriveUid, out var prevRec);
                    if (DriveIdentityResolver.ShouldRecordSnapshot(prevRec, rec, TimeSpan.FromHours(6)))
                    {
                        _lastRecordedStorageByUid[rec.DriveUid] = rec;
                        if (settings.EnableHistoryLogging)
                        {
                            try { await _historyRepo.InsertStorageHealthSnapshotAsync(rec, ct).ConfigureAwait(false); } catch { }
                        }
                    }
                }
            }
            catch { }

            try { BackgroundSnapshotCaptured?.Invoke(snapshot); } catch { }

            // Stop unnecessary WPF visual/chart refreshes while hidden in the system tray
            if (!IsHiddenInTray)
                Dispatch(() => SnapshotUpdated?.Invoke(this, snapshot));
        }
        finally
        {
            _pollSerialize.Release();
        }
    }

    private async Task FlushPendingEnergyDeltasAsync(CancellationToken ct)
    {
        if (_pendingMeasuredWh <= 0 && _pendingEstimatedWh <= 0 && _pendingWallWh <= 0 && _pendingPeakWatts <= 0)
            return;

        double m = _pendingMeasuredWh, e = _pendingEstimatedWh, w = _pendingWallWh, p = _pendingPeakWatts;
        _pendingMeasuredWh = 0;
        _pendingEstimatedWh = 0;
        _pendingWallWh = 0;
        _pendingPeakWatts = 0;

        try
        {
            await _historyRepo.RecordEnergyDeltaAsync(DateTime.Now, m, e, w, p, ct).ConfigureAwait(false);
        }
        catch { }
    }

    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_powerEventsAttached)
        {
            try { SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
            _powerEventsAttached = false;
        }
        try { _cts?.Cancel(); } catch { }
        try { _loopTask?.Wait(1500); } catch { }
        // Run off UI SynchronizationContext with bounded timeout to prevent shutdown deadlock (AUD-017)
        try { Task.Run(() => FlushPendingEnergyDeltasAsync(CancellationToken.None)).Wait(1000); } catch { }
        _cts?.Dispose();
        _pollSerialize.Dispose();
        _monitor.Dispose();
    }
}

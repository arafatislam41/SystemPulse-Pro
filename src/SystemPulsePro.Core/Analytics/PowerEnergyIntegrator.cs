using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed record EnergyIntegrationSnapshot(
    double SessionMeasuredWh,
    double SessionEstimatedWh,
    double SessionWallWh,
    double ActiveSessionWh,
    DataProvenance ActiveProvenance,
    TimeSpan ActiveDuration,
    double DeltaMeasuredWh,
    double DeltaEstimatedWh,
    double DeltaWallWh,
    double? IdlePowerBaselineWatts,
    double? LoadPowerAverageWatts,
    double? EstimatedSessionCost,
    double? EstimatedHourlyCost,
    double? EstimatedDailyCost,
    double? EstimatedMonthlyCost);

/// <summary>
/// Timestamp-aware trapezoidal energy integrator (Wh / kWh) with sleep/gap clamping,
/// idle-vs-load power separation, and configurable electricity tariff cost estimation.
/// Never extrapolates energy across system sleep/hibernation gaps.
/// </summary>
public sealed class PowerEnergyIntegrator
{
    private readonly object _lock = new();
    private readonly double _maxValidGapSeconds;

    private DateTime? _lastSampleUtc;
    private double? _prevMeasuredW;
    private double? _prevEstimatedW;
    private double? _prevWallW;

    private double _sessionMeasuredWh;
    private double _sessionEstimatedWh;
    private double _sessionWallWh;
    private TimeSpan _accumulatedDuration = TimeSpan.Zero;

    private double _idleSumW;
    private int _idleCount;
    private double _loadSumW;
    private int _loadCount;

    public PowerEnergyIntegrator(double maxValidGapSeconds = 30.0)
    {
        _maxValidGapSeconds = Math.Clamp(maxValidGapSeconds, 5.0, 300.0);
    }

    public EnergyIntegrationSnapshot RecordSample(
        DateTime timestampUtc,
        double? measuredComponentW,
        double? estimatedSystemW,
        double? wallPsuW,
        double? cpuLoadPercent,
        double? gpuLoadPercent,
        double tariffRatePerKwh)
    {
        lock (_lock)
        {
            double deltaMeasuredWh = 0;
            double deltaEstimatedWh = 0;
            double deltaWallWh = 0;

            if (_lastSampleUtc.HasValue)
            {
                double dtSeconds = (timestampUtc - _lastSampleUtc.Value).TotalSeconds;
                // Strictly ignore negative clock jumps or sleep/hibernate gaps > maxValidGapSeconds
                if (dtSeconds > 0 && dtSeconds <= _maxValidGapSeconds)
                {
                    double dtHours = dtSeconds / 3600.0;
                    _accumulatedDuration += TimeSpan.FromSeconds(dtSeconds);

                    if (_prevMeasuredW.HasValue && measuredComponentW.HasValue && measuredComponentW.Value >= 0)
                    {
                        deltaMeasuredWh = 0.5 * (_prevMeasuredW.Value + measuredComponentW.Value) * dtHours;
                        _sessionMeasuredWh += deltaMeasuredWh;
                    }

                    if (_prevEstimatedW.HasValue && estimatedSystemW.HasValue && estimatedSystemW.Value >= 0)
                    {
                        deltaEstimatedWh = 0.5 * (_prevEstimatedW.Value + estimatedSystemW.Value) * dtHours;
                        _sessionEstimatedWh += deltaEstimatedWh;
                    }

                    if (_prevWallW.HasValue && wallPsuW.HasValue && wallPsuW.Value >= 0)
                    {
                        deltaWallWh = 0.5 * (_prevWallW.Value + wallPsuW.Value) * dtHours;
                        _sessionWallWh += deltaWallWh;
                    }
                }
            }

            _lastSampleUtc = timestampUtc;
            _prevMeasuredW = measuredComponentW;
            _prevEstimatedW = estimatedSystemW;
            _prevWallW = wallPsuW;

            // Track Idle vs Load power comparison using highest-fidelity available power rail
            double? activeW = wallPsuW ?? estimatedSystemW ?? measuredComponentW;
            if (activeW is > 0.05)
            {
                bool isIdle = (cpuLoadPercent is null || cpuLoadPercent.Value <= 20.0) &&
                              (gpuLoadPercent is null || gpuLoadPercent.Value <= 15.0);
                bool isLoad = (cpuLoadPercent is >= 35.0) || (gpuLoadPercent is >= 35.0);

                if (isIdle)
                {
                    _idleSumW += activeW.Value;
                    _idleCount++;
                }
                else if (isLoad)
                {
                    _loadSumW += activeW.Value;
                    _loadCount++;
                }
            }

            DataProvenance activeProv;
            double activeWh;
            double? currentRateW;
            if (_sessionWallWh > 0 || wallPsuW.HasValue)
            {
                activeProv = DataProvenance.Measured;
                activeWh = _sessionWallWh;
                currentRateW = wallPsuW;
            }
            else if (_sessionEstimatedWh > 0 || estimatedSystemW.HasValue)
            {
                activeProv = DataProvenance.Estimated;
                activeWh = _sessionEstimatedWh;
                currentRateW = estimatedSystemW;
            }
            else if (_sessionMeasuredWh > 0 || measuredComponentW.HasValue)
            {
                activeProv = DataProvenance.Measured;
                activeWh = _sessionMeasuredWh;
                currentRateW = measuredComponentW;
            }
            else
            {
                activeProv = DataProvenance.Unavailable;
                activeWh = 0;
                currentRateW = null;
            }

            double rate = Math.Max(0, tariffRatePerKwh);
            double? sessionCost = activeProv != DataProvenance.Unavailable ? Math.Round((activeWh / 1000.0) * rate, 4) : null;
            double? avgWattsForProjection = _accumulatedDuration.TotalSeconds >= 10 && activeWh > 0
                ? activeWh / _accumulatedDuration.TotalHours
                : currentRateW;

            double? hourlyCost = avgWattsForProjection.HasValue ? Math.Round((avgWattsForProjection.Value / 1000.0) * rate, 4) : null;
            double? dailyCost = hourlyCost.HasValue ? Math.Round(hourlyCost.Value * 24.0, 2) : null;
            double? monthlyCost = dailyCost.HasValue ? Math.Round(dailyCost.Value * 30.0, 2) : null;

            return new EnergyIntegrationSnapshot(
                Math.Round(_sessionMeasuredWh, 4),
                Math.Round(_sessionEstimatedWh, 4),
                Math.Round(_sessionWallWh, 4),
                Math.Round(activeWh, 4),
                activeProv,
                _accumulatedDuration,
                deltaMeasuredWh,
                deltaEstimatedWh,
                deltaWallWh,
                _idleCount > 0 ? Math.Round(_idleSumW / _idleCount, 1) : null,
                _loadCount > 0 ? Math.Round(_loadSumW / _loadCount, 1) : null,
                sessionCost,
                hourlyCost,
                dailyCost,
                monthlyCost);
        }
    }

    /// <summary>
    /// Clears the previous integration timestamp across system sleep/hibernation so resume never creates a spike.
    /// </summary>
    public void HandleSleepOrResume()
    {
        lock (_lock)
        {
            _lastSampleUtc = null;
            _prevMeasuredW = null;
            _prevEstimatedW = null;
            _prevWallW = null;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _lastSampleUtc = null;
            _prevMeasuredW = null;
            _prevEstimatedW = null;
            _prevWallW = null;
            _sessionMeasuredWh = 0;
            _sessionEstimatedWh = 0;
            _sessionWallWh = 0;
            _accumulatedDuration = TimeSpan.Zero;
            _idleSumW = 0;
            _idleCount = 0;
            _loadSumW = 0;
            _loadCount = 0;
        }
    }
}

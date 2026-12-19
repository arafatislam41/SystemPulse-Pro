using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Suite;

/// <summary>
/// Real-time thermal, power-limit, and current-limit throttling detector.
/// Uses explicit hardware throttle flags from LibreHardwareMonitor / NVML (CPU IsThermalThrottling,
/// ThermalLimitDistanceC, PPT/TDC/EDC limits, Effective vs Reported Clock; GPU IsThermalThrottling,
/// IsPowerThrottling, ThrottleReasonSummary) while separating Confirmed Hardware Indicators from
/// Suspected Telemetry Inferences and enforcing strict idle protection.
/// </summary>
public sealed class ThermalThrottlingDetectorService : IThermalThrottlingDetector
{
    private readonly object _lock = new();
    private readonly List<ThrottlingEventRecord> _events = [];
    private double? _observedCpuActivePeakClockMhz;
    private double? _observedGpuActivePeakClockMhz;
    private DateTime? _cpuThrottleStartedUtc;
    private DateTime? _gpuThrottleStartedUtc;
    private ThrottlingStatusSnapshot _latest = new();

    public ThrottlingStatusSnapshot LatestStatus
    {
        get { lock (_lock) return _latest; }
    }

    public void ResetHistory()
    {
        lock (_lock)
        {
            _events.Clear();
            _observedCpuActivePeakClockMhz = null;
            _observedGpuActivePeakClockMhz = null;
            _cpuThrottleStartedUtc = null;
            _gpuThrottleStartedUtc = null;
            _latest = new ThrottlingStatusSnapshot();
        }
    }

    public ThrottlingStatusSnapshot EvaluateSnapshot(HardwareSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_lock)
        {
            var now = snapshot.TimestampUtc == default ? DateTime.UtcNow : snapshot.TimestampUtc;
            var cpu = snapshot.Cpu;

            double? cpuTemp = cpu.PackageTemperatureC;
            double? cpuLoad = cpu.TotalLoadPercent;
            double? cpuPower = cpu.PackagePowerWatts;
            double? cpuReportedClock = cpu.CoreClockAverageMhz;
            double? cpuEffectiveClock = cpu.EffectiveClockAverageMhz;
            double? distanceToTjMax = cpu.ThermalLimitDistanceC;

            bool hwCpuThermalFlag = cpu.IsThermalThrottling == true || (distanceToTjMax.HasValue && distanceToTjMax.Value <= 1.0);
            bool hwCpuPowerFlag = (cpu.PptPercent.HasValue && cpu.PptPercent.Value >= 98.0) ||
                                  (cpu.PptWatts.HasValue && cpu.PptLimitWatts is > 1 && cpu.PptWatts.Value >= cpu.PptLimitWatts.Value * 0.98);
            bool hwCpuCurrentFlag = (cpu.TdcPercent.HasValue && cpu.TdcPercent.Value >= 98.0) ||
                                    (cpu.EdcPercent.HasValue && cpu.EdcPercent.Value >= 98.0);

            double? cpuThermalLimit = (cpuTemp.HasValue && distanceToTjMax.HasValue && distanceToTjMax.Value >= 0)
                ? Math.Round(cpuTemp.Value + distanceToTjMax.Value, 1)
                : (cpuTemp.HasValue ? 95.0 : null);

            double? cpuHeadroom = (cpuTemp.HasValue && cpuThermalLimit.HasValue)
                ? Math.Round(cpuThermalLimit.Value - cpuTemp.Value, 1)
                : (distanceToTjMax.HasValue ? Math.Round(distanceToTjMax.Value, 1) : null);

            double? clockRatioPct = (cpuEffectiveClock.HasValue && cpuReportedClock is > 100)
                ? Math.Round(Math.Clamp((cpuEffectiveClock.Value / cpuReportedClock.Value) * 100.0, 0, 120), 1)
                : null;

            // Strict idle protection: normal P-state/C-state frequency reduction under low load is NEVER thermal throttling
            bool cpuIsIdle = !cpuLoad.HasValue || cpuLoad.Value < 40.0;
            if (!cpuIsIdle && cpuReportedClock is > 500 && (!cpuTemp.HasValue || cpuTemp.Value < 82.0))
            {
                _observedCpuActivePeakClockMhz = _observedCpuActivePeakClockMhz.HasValue
                    ? Math.Max(_observedCpuActivePeakClockMhz.Value, cpuReportedClock.Value)
                    : cpuReportedClock.Value;
            }

            bool cpuThermal = false;
            bool cpuPowerThrottle = false;
            bool cpuCurrentThrottle = false;
            var cpuProvenance = ThrottlingProvenance.None;
            string cpuDetail = string.Empty;

            if (hwCpuThermalFlag)
            {
                cpuThermal = true;
                cpuProvenance = ThrottlingProvenance.ConfirmedHardware;
                cpuDetail = "Hardware PROCHOT / TjMax thermal throttling indicator asserted.";
            }
            if (hwCpuPowerFlag && !cpuIsIdle)
            {
                cpuPowerThrottle = true;
                cpuProvenance = ThrottlingProvenance.ConfirmedHardware;
                cpuDetail = string.IsNullOrEmpty(cpuDetail)
                    ? $"CPU PPT power limit reached ({cpu.PptPercent:F0}%)."
                    : $"{cpuDetail} PPT power limit reached.";
            }
            if (hwCpuCurrentFlag && !cpuIsIdle)
            {
                cpuCurrentThrottle = true;
                cpuProvenance = ThrottlingProvenance.ConfirmedHardware;
                cpuDetail = string.IsNullOrEmpty(cpuDetail)
                    ? $"CPU current limit reached (TDC {cpu.TdcPercent?.ToString("F0") ?? "N/A"}% / EDC {cpu.EdcPercent?.ToString("F0") ?? "N/A"}%)."
                    : $"{cpuDetail} Current limit reached.";
            }

            // Telemetry-inferred CPU thermal throttling ONLY under active load (>= 60%) near thermal limit
            if (!cpuThermal && !cpuIsIdle && cpuLoad >= 60.0 && cpuTemp.HasValue && cpuThermalLimit.HasValue && cpuTemp.Value >= cpuThermalLimit.Value - 3.0)
            {
                bool clockDropped = _observedCpuActivePeakClockMhz is > 1000 && cpuReportedClock.HasValue &&
                                    cpuReportedClock.Value < _observedCpuActivePeakClockMhz.Value * 0.86;
                bool effectiveDropped = clockRatioPct.HasValue && clockRatioPct.Value < 85.0;
                if (clockDropped || effectiveDropped || cpuTemp.Value >= cpuThermalLimit.Value)
                {
                    cpuThermal = true;
                    cpuProvenance = ThrottlingProvenance.SuspectedTelemetry;
                    cpuDetail = $"Suspected CPU thermal throttling: {cpuTemp.Value:F1} °C under {cpuLoad.Value:F0}% load with reduced clock ({cpuReportedClock:F0} MHz).";
                }
            }

            // GPU throttling evaluation (NVML / LHM explicit flags + telemetry check)
            var primaryGpu = snapshot.Gpus.FirstOrDefault();
            double? gpuTemp = primaryGpu?.TemperatureC ?? primaryGpu?.HotSpotTemperatureC;
            double? gpuLoad = primaryGpu?.CoreLoadPercent;
            double? gpuClock = primaryGpu?.CoreClockMhz;
            double? gpuPower = primaryGpu?.PowerWatts;
            double? gpuThermalLimit = gpuTemp.HasValue ? 85.0 : null;
            double? gpuHeadroom = (gpuTemp.HasValue && gpuThermalLimit.HasValue) ? Math.Round(gpuThermalLimit.Value - gpuTemp.Value, 1) : null;

            bool gpuIsIdle = !gpuLoad.HasValue || gpuLoad.Value < 35.0;
            if (!gpuIsIdle && gpuClock is > 300 && (!gpuTemp.HasValue || gpuTemp.Value < 76.0))
            {
                _observedGpuActivePeakClockMhz = _observedGpuActivePeakClockMhz.HasValue
                    ? Math.Max(_observedGpuActivePeakClockMhz.Value, gpuClock.Value)
                    : gpuClock.Value;
            }

            bool gpuThermal = false;
            bool gpuPowerThrottle = false;
            var gpuProvenance = ThrottlingProvenance.None;
            string gpuDetail = string.Empty;

            if (primaryGpu?.IsThermalThrottling == true)
            {
                gpuThermal = true;
                gpuProvenance = ThrottlingProvenance.ConfirmedHardware;
                gpuDetail = $"GPU hardware thermal throttle asserted ({primaryGpu.ThrottleReasonSummary ?? "Thermal Limit"}).";
            }
            if ((primaryGpu?.IsPowerThrottling == true ||
                (primaryGpu?.PowerWatts.HasValue == true && primaryGpu.PowerLimitWatts is > 10 && primaryGpu.PowerWatts.Value >= primaryGpu.PowerLimitWatts.Value * 0.98)) && !gpuIsIdle)
            {
                gpuPowerThrottle = true;
                gpuProvenance = ThrottlingProvenance.ConfirmedHardware;
                gpuDetail = string.IsNullOrEmpty(gpuDetail)
                    ? $"GPU power-limit throttling active ({primaryGpu?.ThrottleReasonSummary ?? $"{gpuPower:F0}W / {primaryGpu?.PowerLimitWatts:F0}W"})."
                    : $"{gpuDetail} Power limit active.";
            }

            if (!gpuThermal && !gpuIsIdle && gpuLoad >= 65.0 && gpuTemp.HasValue && gpuThermalLimit.HasValue && gpuTemp.Value >= gpuThermalLimit.Value - 2.0)
            {
                bool gpuClockDrop = _observedGpuActivePeakClockMhz is > 500 && gpuClock.HasValue &&
                                    gpuClock.Value < _observedGpuActivePeakClockMhz.Value * 0.88;
                if (gpuClockDrop || gpuTemp.Value >= gpuThermalLimit.Value)
                {
                    gpuThermal = true;
                    gpuProvenance = ThrottlingProvenance.SuspectedTelemetry;
                    gpuDetail = $"Suspected GPU thermal throttling: {gpuTemp.Value:F1} °C at {gpuLoad.Value:F0}% load ({gpuClock:F0} MHz).";
                }
            }

            if (cpuThermal || cpuPowerThrottle || cpuCurrentThrottle)
            {
                _cpuThrottleStartedUtc ??= now;
                var flags = (cpuThermal ? ThrottlingReasonFlags.CpuThermal : ThrottlingReasonFlags.None) |
                            (cpuPowerThrottle ? ThrottlingReasonFlags.CpuPowerLimit : ThrottlingReasonFlags.None) |
                            (cpuCurrentThrottle ? ThrottlingReasonFlags.CpuCurrentLimit : ThrottlingReasonFlags.None);
                RecordOrUpdateEvent(new ThrottlingEventRecord(
                    now,
                    "CPU",
                    flags,
                    cpuProvenance,
                    Math.Max(1.0, (now - _cpuThrottleStartedUtc.Value).TotalSeconds),
                    cpuTemp,
                    cpuEffectiveClock,
                    cpuReportedClock,
                    cpuLoad,
                    cpuPower,
                    cpuDetail));
            }
            else
            {
                _cpuThrottleStartedUtc = null;
            }

            if (gpuThermal || gpuPowerThrottle)
            {
                _gpuThrottleStartedUtc ??= now;
                var flags = (gpuThermal ? ThrottlingReasonFlags.GpuThermal : ThrottlingReasonFlags.None) |
                            (gpuPowerThrottle ? ThrottlingReasonFlags.GpuPowerLimit : ThrottlingReasonFlags.None);
                RecordOrUpdateEvent(new ThrottlingEventRecord(
                    now,
                    primaryGpu?.Name ?? "GPU",
                    flags,
                    gpuProvenance,
                    Math.Max(1.0, (now - _gpuThrottleStartedUtc.Value).TotalSeconds),
                    gpuTemp,
                    null,
                    gpuClock,
                    gpuLoad,
                    gpuPower,
                    gpuDetail));
            }
            else
            {
                _gpuThrottleStartedUtc = null;
            }

            bool isIdleProtected = cpuIsIdle && gpuIsIdle && !cpuThermal && !cpuPowerThrottle && !cpuCurrentThrottle && !gpuThermal && !gpuPowerThrottle;

            string summary;
            if (cpuThermal || gpuThermal)
                summary = $"Thermal throttling detected ({(cpuThermal ? $"CPU {cpuProvenance}" : "")}{(cpuThermal && gpuThermal ? ", " : "")}{(gpuThermal ? $"GPU {gpuProvenance}" : "")})";
            else if (cpuPowerThrottle || cpuCurrentThrottle || gpuPowerThrottle)
                summary = "Power or current limit throttling active";
            else if (isIdleProtected)
                summary = "Normal — Idle Power Saving Active (No Throttling)";
            else
                summary = "Normal — No Thermal or Power Throttling Detected";

            string techExplanation = isIdleProtected
                ? "System load is low (< 40% CPU / < 35% GPU). Frequency reductions at idle are normal OS/hardware power-saving states and are excluded from thermal throttling detection."
                : (!cpuTemp.HasValue
                    ? "CPU package temperature is unavailable in Standard Mode (Administrator + PawnIO unlocks CPU thermal & MSR throttle indicators). GPU sensors remain live where exposed."
                    : $"Evaluating CPU ({cpuTemp:F1} °C, headroom {cpuHeadroom?.ToString("F1") ?? "N/A"} °C) and GPU ({gpuTemp?.ToString("F1") ?? "N/A"} °C). Confirmed hardware indicators are strictly distinguished from telemetry-inferred throttling.");

            _latest = new ThrottlingStatusSnapshot
            {
                CapturedAtUtc = now,
                CpuThermalThrottling = cpuThermal,
                CpuPowerThrottling = cpuPowerThrottle,
                CpuCurrentThrottling = cpuCurrentThrottle,
                GpuThermalThrottling = gpuThermal,
                GpuPowerThrottling = gpuPowerThrottle,
                CpuProvenance = cpuProvenance,
                GpuProvenance = gpuProvenance,
                CpuTempC = cpuTemp,
                CpuThermalLimitC = cpuThermalLimit,
                CpuHeadroomC = cpuHeadroom,
                CpuReportedClockMhz = cpuReportedClock,
                CpuEffectiveClockMhz = cpuEffectiveClock,
                CpuClockRatioPercent = clockRatioPct,
                CpuLoadPercent = cpuLoad,
                CpuPowerWatts = cpuPower,
                GpuTempC = gpuTemp,
                GpuThermalLimitC = gpuThermalLimit,
                GpuHeadroomC = gpuHeadroom,
                GpuClockMhz = gpuClock,
                GpuLoadPercent = gpuLoad,
                GpuPowerWatts = gpuPower,
                IsIdleProtected = isIdleProtected,
                TotalEventsRecorded = _events.Count,
                StatusSummary = summary,
                TechnicalExplanation = techExplanation,
                RecentEvents = _events.AsReadOnly().Reverse().Take(50).ToList()
            };

            return _latest;
        }
    }

    private void RecordOrUpdateEvent(ThrottlingEventRecord ev)
    {
        if (_events.Count > 0)
        {
            var last = _events[^1];
            if (last.Component == ev.Component && last.Reason == ev.Reason && (ev.TimestampUtc - last.TimestampUtc).TotalSeconds < 5.0)
            {
                _events[^1] = ev;
                return;
            }
        }
        _events.Add(ev);
        if (_events.Count > 200) _events.RemoveAt(0);
    }
}

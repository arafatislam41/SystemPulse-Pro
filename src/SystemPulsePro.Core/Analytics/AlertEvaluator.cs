using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed class AlertEvaluator
{
    private readonly Dictionary<string, DateTime> _lastTriggeredUtc = new();

    public IReadOnlyList<AlertEvent> Evaluate(HardwareSnapshot snapshot, IEnumerable<AlertRule> rules, DateTime? nowUtc = null)
    {
        var timestamp = nowUtc ?? snapshot.TimestampUtc;
        var triggered = new List<AlertEvent>();

        foreach (var rule in rules.Where(r => r.IsEnabled))
        {
            foreach (var (component, value) in ExtractMeasurements(snapshot, rule.Metric))
            {
                if (!value.HasValue || double.IsNaN(value.Value))
                    continue;

                AlertSeverity? severity = null;
                double threshold = 0;

                if (value.Value >= rule.CriticalThreshold)
                {
                    severity = AlertSeverity.Critical;
                    threshold = rule.CriticalThreshold;
                }
                else if (value.Value >= rule.WarningThreshold)
                {
                    severity = AlertSeverity.Warning;
                    threshold = rule.WarningThreshold;
                }

                if (!severity.HasValue)
                    continue;

                var cooldownKey = $"{rule.Id}|{component}|{severity.Value}";
                if (_lastTriggeredUtc.TryGetValue(cooldownKey, out var last) &&
                    (timestamp - last).TotalSeconds < Math.Max(5, rule.CooldownSeconds))
                {
                    continue;
                }

                _lastTriggeredUtc[cooldownKey] = timestamp;
                var msg = $"{rule.Name} on {component} reached {value.Value:F1} {rule.Unit} (threshold: {threshold:F1} {rule.Unit}).";
                triggered.Add(new AlertEvent(
                    0,
                    timestamp,
                    rule.Id,
                    rule.Name,
                    rule.Metric,
                    severity.Value,
                    component,
                    Math.Round(value.Value, 2),
                    threshold,
                    rule.Unit,
                    msg,
                    false));
            }
        }

        return triggered;
    }

    public void ResetCooldowns() => _lastTriggeredUtc.Clear();

    private static IEnumerable<(string Component, double? Value)> ExtractMeasurements(HardwareSnapshot s, AlertMetricType metric)
    {
        switch (metric)
        {
            case AlertMetricType.CpuTemperatureC:
                yield return (s.Cpu.Name, s.Cpu.PackageTemperatureC);
                break;

            case AlertMetricType.CpuLoadPercent:
                yield return (s.Cpu.Name, s.Cpu.TotalLoadPercent);
                break;

            case AlertMetricType.GpuTemperatureC:
                foreach (var gpu in s.Gpus)
                    yield return (gpu.Name, gpu.TemperatureC);
                break;

            case AlertMetricType.GpuLoadPercent:
                foreach (var gpu in s.Gpus)
                    yield return (gpu.Name, gpu.CoreLoadPercent);
                break;

            case AlertMetricType.RamUsagePercent:
                if (s.Ram.TotalPhysicalGb > 0)
                    yield return ("System Memory", s.Ram.UsagePercent);
                break;

            case AlertMetricType.StorageTemperatureC:
                foreach (var drive in s.StorageDrives)
                    yield return (drive.Model, drive.TemperatureC);
                break;

            case AlertMetricType.StorageWearUsedPercent:
                foreach (var drive in s.StorageDrives)
                    yield return (drive.Model, drive.WearLevelUsedPercent);
                break;

            case AlertMetricType.BatteryWearPercent:
                if (s.Battery.HasBattery)
                    yield return (s.Battery.Name, s.Battery.WearLevelPercent);
                break;

            case AlertMetricType.PowerWatts:
                var watts = s.Power.PsuMeasuredWatts ?? s.Power.MeasuredComponentSumWatts;
                if (watts.HasValue)
                    yield return ("Measured Hardware Power", watts);
                break;

            case AlertMetricType.MotherboardTemperatureC:
                if (s.Motherboard.MotherboardTempC.HasValue)
                    yield return (s.Motherboard.BoardName, s.Motherboard.MotherboardTempC);
                break;

            case AlertMetricType.VrmTemperatureC:
                if (s.Motherboard.VrmTempC.HasValue)
                    yield return ($"{s.Motherboard.BoardName} VRM", s.Motherboard.VrmTempC);
                break;
        }
    }
}

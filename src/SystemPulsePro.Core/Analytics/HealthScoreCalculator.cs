using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public static class HealthScoreCalculator
{
    public static SystemHealthSummary Evaluate(HardwareSnapshot snapshot)
    {
        var diagnostics = new List<HealthDiagnosticItem>();
        int penalty = 0;
        int evaluatedSubsystems = 0;
        int physicalHealthSignals = 0;

        // 1. CPU Evaluation
        HealthState cpuState = HealthState.Unknown;
        if (snapshot.Cpu.PackageTemperatureC.HasValue || snapshot.Cpu.TotalLoadPercent.HasValue)
        {
            evaluatedSubsystems++;
            if (snapshot.Cpu.PackageTemperatureC.HasValue)
                physicalHealthSignals++;
            cpuState = HealthState.Healthy;

            if (snapshot.Cpu.PackageTemperatureC is >= 92)
            {
                cpuState = HealthState.Critical;
                penalty += 25;
                diagnostics.Add(new("CPU", HealthState.Critical, "CPU Overheating",
                    $"CPU package temperature reached {snapshot.Cpu.PackageTemperatureC:F1} °C."));
            }
            else if (snapshot.Cpu.PackageTemperatureC is >= 80)
            {
                cpuState = HealthState.Warning;
                penalty += 10;
                diagnostics.Add(new("CPU", HealthState.Warning, "Elevated CPU Temperature",
                    $"CPU package temperature is {snapshot.Cpu.PackageTemperatureC:F1} °C."));
            }

            if (snapshot.Cpu.TotalLoadPercent is >= 95 && cpuState == HealthState.Healthy)
            {
                cpuState = HealthState.Warning;
                penalty += 5;
                diagnostics.Add(new("CPU", HealthState.Warning, "Heavy CPU Saturation",
                    $"CPU utilization is at {snapshot.Cpu.TotalLoadPercent:F1}%."));
            }
        }

        // 2. GPU Evaluation
        HealthState gpuState = HealthState.Unknown;
        if (snapshot.Gpus.Count > 0)
        {
            var gpusWithData = snapshot.Gpus.Where(g => g.TemperatureC.HasValue || g.CoreLoadPercent.HasValue).ToList();
            if (gpusWithData.Count > 0)
            {
                evaluatedSubsystems++;
                if (gpusWithData.Any(g => g.TemperatureC.HasValue || g.HotSpotTemperatureC.HasValue))
                    physicalHealthSignals++;
                gpuState = HealthState.Healthy;
                foreach (var gpu in gpusWithData)
                {
                    if (gpu.TemperatureC is >= 92 || gpu.HotSpotTemperatureC is >= 105)
                    {
                        gpuState = HealthState.Critical;
                        penalty += 22;
                        diagnostics.Add(new("GPU", HealthState.Critical, $"{gpu.Name} Thermal Critical",
                            $"GPU core {MetricFormatter.FormatNullable(gpu.TemperatureC, "°C")} / hotspot {MetricFormatter.FormatNullable(gpu.HotSpotTemperatureC, "°C")}."));
                    }
                    else if (gpu.TemperatureC is >= 82 || gpu.HotSpotTemperatureC is >= 95)
                    {
                        if (gpuState != HealthState.Critical) gpuState = HealthState.Warning;
                        penalty += 8;
                        diagnostics.Add(new("GPU", HealthState.Warning, $"{gpu.Name} Running Warm",
                            $"GPU temperature is {MetricFormatter.FormatNullable(gpu.TemperatureC, "°C")}."));
                    }
                }
            }
        }

        // 3. RAM Evaluation
        HealthState ramState = HealthState.Unknown;
        if (snapshot.Ram.TotalPhysicalGb > 0)
        {
            evaluatedSubsystems++;
            ramState = HealthState.Healthy;
            if (snapshot.Ram.UsagePercent >= 94)
            {
                ramState = HealthState.Critical;
                penalty += 18;
                diagnostics.Add(new("Memory", HealthState.Critical, "Critical Memory Pressure",
                    $"Physical RAM usage is {snapshot.Ram.UsagePercent:F1}% ({snapshot.Ram.UsedPhysicalGb:F1} / {snapshot.Ram.TotalPhysicalGb:F1} GB)."));
            }
            else if (snapshot.Ram.UsagePercent >= 85)
            {
                ramState = HealthState.Warning;
                penalty += 8;
                diagnostics.Add(new("Memory", HealthState.Warning, "High Memory Usage",
                    $"Physical RAM usage is {snapshot.Ram.UsagePercent:F1}%."));
            }
        }

        // 4. Storage Evaluation
        HealthState storageState = HealthState.Unknown;
        if (snapshot.StorageDrives.Count > 0)
        {
            var evaluatedDrives = snapshot.StorageDrives.Where(d => d.HealthState != HealthState.Unknown).ToList();
            if (evaluatedDrives.Count > 0)
            {
                evaluatedSubsystems++;
                physicalHealthSignals++;
                storageState = HealthState.Healthy;
                foreach (var drive in evaluatedDrives)
                {
                    if (drive.HealthState == HealthState.Critical)
                    {
                        storageState = HealthState.Critical;
                        penalty += 30;
                        diagnostics.Add(new("Storage", HealthState.Critical, $"{drive.Model} Critical", drive.HealthSummary));
                    }
                    else if (drive.HealthState == HealthState.Warning)
                    {
                        if (storageState != HealthState.Critical) storageState = HealthState.Warning;
                        penalty += 12;
                        diagnostics.Add(new("Storage", HealthState.Warning, $"{drive.Model} Warning", drive.HealthSummary));
                    }
                }
            }
        }

        // 5. Thermal Overall Evaluation
        HealthState thermalState = HealthState.Unknown;
        if (snapshot.ThermalsAndFans.MaxSystemTemperatureC.HasValue)
        {
            evaluatedSubsystems++;
            physicalHealthSignals++;
            var maxT = snapshot.ThermalsAndFans.MaxSystemTemperatureC.Value;
            if (maxT >= 92)
                thermalState = HealthState.Critical;
            else if (maxT >= 80)
                thermalState = HealthState.Warning;
            else
                thermalState = HealthState.Healthy;
        }

        // 6. Battery Evaluation
        HealthState batteryState = HealthState.Unknown;
        if (snapshot.Battery.HasBattery)
        {
            evaluatedSubsystems++;
            if (snapshot.Battery.WearLevelPercent.HasValue || snapshot.Battery.HealthPercent.HasValue)
                physicalHealthSignals++;
            batteryState = snapshot.Battery.HealthState;
            if (snapshot.Battery.WearLevelPercent is >= 55)
            {
                batteryState = HealthState.Critical;
                penalty += 12;
                diagnostics.Add(new("Battery", HealthState.Critical, "Severe Battery Degradation",
                    $"Battery wear level is {snapshot.Battery.WearLevelPercent:F1}% ({snapshot.Battery.HealthPercent:F1}% capacity remaining)."));
            }
            else if (snapshot.Battery.WearLevelPercent is >= 35)
            {
                batteryState = HealthState.Warning;
                penalty += 6;
                diagnostics.Add(new("Battery", HealthState.Warning, "Moderate Battery Wear",
                    $"Battery wear level is {snapshot.Battery.WearLevelPercent:F1}%."));
            }
        }

        bool hasFaultDiagnostics = diagnostics.Count > 0;
        bool hasSufficientEvidenceForScore = evaluatedSubsystems >= 2 && physicalHealthSignals >= 1;

        if (evaluatedSubsystems == 0 || (!hasSufficientEvidenceForScore && !hasFaultDiagnostics))
        {
            return new SystemHealthSummary
            {
                OverallScore = null,
                OverallState = HealthState.Unknown,
                CpuState = cpuState,
                GpuState = gpuState,
                MemoryState = ramState,
                StorageState = storageState,
                ThermalState = thermalState,
                BatteryState = batteryState,
                Headline = evaluatedSubsystems == 0
                    ? "Insufficient hardware sensor evidence — overall health score unavailable."
                    : "Limited hardware sensor evidence — core utilization active, but thermal/SMART telemetry is insufficient for an overall health score.",
                Diagnostics = diagnostics
            };
        }

        int? score = hasSufficientEvidenceForScore ? Math.Clamp(100 - penalty, 0, 100) : null;
        HealthState overallState = diagnostics.Any(d => d.Severity == HealthState.Critical) || (score.HasValue && score.Value < 60)
            ? HealthState.Critical
            : diagnostics.Any(d => d.Severity == HealthState.Warning) || (score.HasValue && score.Value < 85)
                ? HealthState.Warning
                : HealthState.Healthy;

        string headline = overallState switch
        {
            HealthState.Healthy => "All monitored subsystems are operating within healthy thresholds.",
            HealthState.Warning => $"{diagnostics.Count} warning condition(s) detected across monitored hardware.",
            HealthState.Critical => $"{diagnostics.Count(d => d.Severity == HealthState.Critical)} critical hardware condition(s) require immediate attention.",
            _ => "Telemetry active."
        };

        return new SystemHealthSummary
        {
            OverallScore = score,
            OverallState = overallState,
            CpuState = cpuState,
            GpuState = gpuState,
            MemoryState = ramState,
            StorageState = storageState,
            ThermalState = thermalState,
            BatteryState = batteryState,
            Headline = headline,
            Diagnostics = diagnostics
        };
    }
}

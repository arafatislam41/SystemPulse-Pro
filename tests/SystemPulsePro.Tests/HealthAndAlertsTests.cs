using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class HealthAndAlertsTests
{
    [Fact]
    public void HealthScoreCalculator_ReturnsUnknownWhenZeroSensorsExist()
    {
        var emptySnapshot = new HardwareSnapshot();
        var summary = HealthScoreCalculator.Evaluate(emptySnapshot);

        Assert.Null(summary.OverallScore);
        Assert.Equal(HealthState.Unknown, summary.OverallState);
    }

    [Fact]
    public void HealthScoreCalculator_PenalizesOverheatingAndFailingDrive()
    {
        var snapshot = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 40, PackageTemperatureC = 95 },
            Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 12, UsagePercent = 37.5 },
            StorageDrives =
            [
                new StorageDriveInfo { Model = "Test Disk", HealthState = HealthState.Critical, HealthSummary = "SMART FAILED" }
            ]
        };

        var summary = HealthScoreCalculator.Evaluate(snapshot);
        Assert.NotNull(summary.OverallScore);
        Assert.True(summary.OverallScore < 60);
        Assert.Equal(HealthState.Critical, summary.OverallState);
        Assert.Equal(HealthState.Critical, summary.CpuState);
        Assert.Equal(HealthState.Critical, summary.StorageState);
        Assert.Equal(HealthState.Healthy, summary.MemoryState);
    }

    [Fact]
    public void AlertEvaluator_TriggersAndRespectsCooldownAndIgnoresNullSensors()
    {
        var evaluator = new AlertEvaluator();
        var rules = AppSettings.CreateDefaultAlertRules();
        var t0 = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        var hotSnap = new HardwareSnapshot
        {
            TimestampUtc = t0,
            Cpu = new CpuMetrics { Name = "Ryzen 9", PackageTemperatureC = 86, TotalLoadPercent = null },
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 15.5, UsagePercent = 96.8 }
        };

        var first = evaluator.Evaluate(hotSnap, rules, t0);
        Assert.Contains(first, a => a.Metric == AlertMetricType.CpuTemperatureC && a.Severity == AlertSeverity.Warning);
        Assert.Contains(first, a => a.Metric == AlertMetricType.RamUsagePercent && a.Severity == AlertSeverity.Critical);
        Assert.DoesNotContain(first, a => a.Metric == AlertMetricType.CpuLoadPercent); // null sensor never fires

        // Within cooldown (10s later) -> should NOT duplicate
        var second = evaluator.Evaluate(hotSnap, rules, t0.AddSeconds(10));
        Assert.Empty(second);

        // After cooldown (120s later) -> should trigger again
        var third = evaluator.Evaluate(hotSnap, rules, t0.AddSeconds(120));
        Assert.Equal(2, third.Count);
    }

    [Fact]
    public void MetricFormatter_AlwaysDisplaysNAForMissingOrInvalidSensors()
    {
        Assert.Equal("N/A", MetricFormatter.FormatNullable(null, "%"));
        Assert.Equal("N/A", MetricFormatter.FormatNullable(double.NaN, "W"));
        Assert.Equal("N/A", MetricFormatter.FormatTemperature(null, TemperatureUnit.Celsius));
        Assert.Equal("N/A", MetricFormatter.FormatBytes(null));
        Assert.Equal("104.0 °F", MetricFormatter.FormatTemperature(40.0, TemperatureUnit.Fahrenheit));
    }
}

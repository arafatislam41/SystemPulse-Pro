using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V130BlackBoxAndCrashTests
{
    [Fact]
    public void BlackBoxRecorder_BoundsBufferCapacity_HandlesClockJumps_AndFallsBackToMemoryOnlyOnUnhealthyDrive()
    {
        var recorder = new BlackBoxRecorderService { WindowMinutes = 5 }; // max 150 frames
        var t0 = DateTime.UtcNow.AddMinutes(-3);
        for (int i = 0; i < 220; i++)
        {
            // Simulate a clock jump backwards at sample 100
            var ts = i == 100 ? t0.AddMinutes(-20) : t0.AddSeconds(i);
            recorder.RecordFrame(new BlackBoxFrame { TimestampUtc = ts, CpuLoadPct = i % 100, CpuTempC = 55 });
        }

        Assert.Equal(150, recorder.FrameCount);

        // Unhealthy drive MUST refuse disk checkpoint and activate memory-only fallback
        Assert.False(recorder.ShouldPersistCheckpoint(storageDriveIsHealthy: false));
        Assert.True(recorder.IsMemoryOnlyFallback);

        // Healthy drive allows checkpoint once per interval
        var now = DateTime.UtcNow;
        Assert.True(recorder.ShouldPersistCheckpoint(storageDriveIsHealthy: true, nowUtc: now, interval: TimeSpan.FromSeconds(60)));
        Assert.False(recorder.ShouldPersistCheckpoint(storageDriveIsHealthy: true, nowUtc: now.AddSeconds(10), interval: TimeSpan.FromSeconds(60)));
        Assert.False(recorder.IsMemoryOnlyFallback);
    }

    [Fact]
    public void CrashCorrelator_ValidatesProviderNotJustEventId_RedactsPaths_AndNeverClaimsKernelPower41ProvesPsuFailure()
    {
        var recorder = new BlackBoxRecorderService();
        var incidentTime = DateTime.UtcNow;
        recorder.RecordFrame(new BlackBoxFrame { TimestampUtc = incidentTime.AddSeconds(-30), CpuTempC = 72, CpuLoadPct = 65 });

        // Unrelated provider with EventID=41 MUST NOT be misclassified as Kernel-Power 41!
        var ignored = recorder.CorrelateEvent("SomeRandomAppProvider", "System", 41, incidentTime, "unrelated");
        Assert.Null(ignored);

        // Real Kernel-Power 41 must correlate pre-incident telemetry & explicitly disclaim PSU proof
        var kp41 = recorder.CorrelateEvent(
            "Microsoft-Windows-Kernel-Power",
            "System",
            41,
            incidentTime,
            @"Log path C:\Users\AlicePrivate\AppData\Local\crash.dmp",
            machineNameToRedact: "ALICE-PC");

        Assert.NotNull(kp41);
        Assert.Single(kp41!.PreIncidentFrames);
        Assert.Contains("NOT definitive proof of PSU failure", kp41.PossibleContributingFactors, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AlicePrivate", kp41.ConfirmedEvidence, StringComparison.OrdinalIgnoreCase);

        // BugCheck 1001 extracts stop code cleanly
        var bsod = recorder.CorrelateEvent("BugCheck", "System", 1001, incidentTime, "The computer has rebooted from a bugcheck. The bugcheck was: 0x0000001a.");
        Assert.NotNull(bsod);
        Assert.Equal("0x0000001a", bsod!.BugCheckCode);
        Assert.Equal(IncidentConfidence.Confirmed, bsod.Confidence);
    }
}

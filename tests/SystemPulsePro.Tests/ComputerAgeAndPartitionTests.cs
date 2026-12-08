using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.System;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class ComputerAgeAndPartitionTests
{
    [Fact]
    public void ComputerAgeEstimator_HighConfidenceWithInternalHardwareAndNeverClaimsExactPurchaseDate()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        var hwDates = new List<HardwareManufactureDateInfo>
        {
            new("Internal Battery", "LGC-L20M4P71", new DateTime(2023, 4, 15, 0, 0, 0, DateTimeKind.Utc), "2023-04-15", "ACPI WMI BatteryStaticData")
        };
        var drives = new List<StorageDriveInfo>
        {
            new() { Model = "Samsung 990 PRO", PowerOnHours = 8760 } // 1.00 yr active runtime
        };

        var info = ComputerAgeEstimator.Estimate(
            biosReleaseDateUtc: new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            windowsInstallDateUtc: new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            lastBootTimeUtc: now.AddHours(-5),
            currentUptime: TimeSpan.FromHours(5),
            bootMode: FirmwareBootMode.Uefi,
            hardwareDates: hwDates,
            recentEvents: [],
            recordedBootCount: 120,
            recordedCleanShutdownCount: 118,
            recordedUnexpectedShutdownCount: 2,
            earliestEventLogDateUtc: new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            eventLogStatusNote: "Read 240 events.",
            drives: drives,
            referenceNowUtc: now);

        Assert.Equal(AgeConfidenceLevel.High, info.Confidence);
        Assert.Equal("UEFI", info.FirmwareBootModeLabel);
        Assert.Contains("3 yrs", info.EstimatedAgeDisplay);
        Assert.Contains("NOT the exact computer purchase date", info.CaveatDisclaimer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(info.EvidenceItems, e => e.Source.Contains("BIOS") && e.Caveat.Contains("Not a purchase date"));
        Assert.Contains(info.EvidenceItems, e => e.Source.Contains("Windows Installation") && e.Caveat.Contains("Not a purchase date"));
        Assert.Contains(info.EvidenceItems, e => e.Source.Contains("Storage Cumulative Power-On"));
    }

    [Fact]
    public void ComputerAgeEstimator_ReturnsLowConfidenceForSingleIndirectSignalAndUnavailableWhenEmpty()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        var singleSignal = ComputerAgeEstimator.Estimate(
            biosReleaseDateUtc: null,
            windowsInstallDateUtc: new DateTime(2025, 12, 8, 0, 0, 0, DateTimeKind.Utc),
            lastBootTimeUtc: now.AddHours(-1),
            currentUptime: TimeSpan.FromHours(1),
            bootMode: FirmwareBootMode.LegacyBios,
            hardwareDates: [],
            recentEvents: [],
            recordedBootCount: null,
            recordedCleanShutdownCount: null,
            recordedUnexpectedShutdownCount: null,
            earliestEventLogDateUtc: null,
            eventLogStatusNote: "Restricted",
            drives: null,
            referenceNowUtc: now);

        Assert.Equal(AgeConfidenceLevel.Low, singleSignal.Confidence);
        Assert.Equal("Legacy BIOS", singleSignal.FirmwareBootModeLabel);

        var none = ComputerAgeEstimator.Estimate(
            null, null, null, TimeSpan.Zero, FirmwareBootMode.Unknown,
            [], [], null, null, null, null, "Unavailable", null, now);

        Assert.Equal(AgeConfidenceLevel.Unavailable, none.Confidence);
        Assert.Equal("N/A", none.EstimatedAgeDisplay);
        Assert.Null(none.EstimatedAgeYears);
    }

    [Fact]
    public void LifetimeFormatters_ConvertHoursToDaysYearsAndBytesToGbTb()
    {
        Assert.Equal("8,760 hrs (365.0 d · 1.00 yrs)", ComputerAgeEstimator.FormatPowerOnTime(8760));
        Assert.Equal("N/A", ComputerAgeEstimator.FormatPowerOnTime(null));

        long twoTb = 2L * 1024L * 1024L * 1024L * 1024L;
        Assert.Equal("2.00 TB (2,048 GB)", ComputerAgeEstimator.FormatDataVolumeGbTb(twoTb));
        Assert.Equal("512.00 GB", ComputerAgeEstimator.FormatDataVolumeGbTb(512L * 1024L * 1024L * 1024L));
        Assert.Equal("N/A", ComputerAgeEstimator.FormatDataVolumeGbTb(null));

        var ssd = new StorageDriveInfo { MediaKind = StorageMediaKind.NvmeSsd, WearLevelUsedPercent = 12, HealthRemainingPercent = 88, HealthState = HealthState.Healthy };
        Assert.Contains("Wear: 12% used", ssd.EstimatedLifetimeUsage);
        Assert.Contains("Rated endurance left: 88%", ssd.EstimatedLifetimeUsage);
        Assert.Contains("Health: Healthy", ssd.EstimatedLifetimeUsage);

        var hdd = new StorageDriveInfo { MediaKind = StorageMediaKind.Hdd, PowerOnHours = 21900 };
        Assert.Contains("2.50 yrs active runtime", hdd.EstimatedLifetimeUsage);
        Assert.DoesNotContain("50%", hdd.EstimatedLifetimeUsage); // Never fabricate arbitrary HDD % lifespan!
        Assert.Contains("no % lifespan spec on HDD", hdd.EstimatedLifetimeUsage);
    }

    [Fact]
    public void DiskPartitionLayoutBuilder_ClassifiesGptEfiMsrBootRecoveryAndUnallocatedSpace()
    {
        const long gb = 1024L * 1024L * 1024L;
        const long mb = 1024L * 1024L;
        long totalCap = 1000L * gb;

        var rawParts = new List<RawPartitionEntry>
        {
            new(1, 1 * mb, 260 * mb, null, "SYSTEM", "FAT32", "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}", null, false, true, false, true),
            new(2, 261 * mb, 16 * mb, null, null, null, "{e3c9e316-0b5c-4db8-817d-f92df00215ae}", null, false, false, false, true),
            new(3, 277 * mb, 700 * gb, "C", "Windows", "NTFS", "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}", null, true, false, false, false),
            new(4, 700 * gb + 277 * mb, 1 * gb, null, "WinRE", "NTFS", "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}", null, false, false, false, true)
        };

        var layout = DiskPartitionLayoutBuilder.Build(
            diskIndex: 0,
            style: PartitionStyle.Gpt,
            capacityBytes: totalCap,
            logicalSectorSize: 512,
            physicalSectorSize: 4096,
            bootMode: FirmwareBootMode.Uefi,
            rawPartitions: rawParts);

        Assert.Equal("GPT", layout.PartitionStyleLabel);
        Assert.Equal("UEFI", layout.BootModeDisplay);
        Assert.Equal("512 B logical / 4,096 B physical", layout.SectorSizeDisplay);
        Assert.Equal(4, layout.PartitionCount);
        Assert.Equal(5, layout.Partitions.Count); // 4 real partitions + 1 trailing ~298 GB unallocated block

        Assert.Equal(PartitionRole.EfiSystem, layout.Partitions[0].Role);
        Assert.True(layout.Partitions[0].IsEfi);
        Assert.Equal(PartitionRole.MicrosoftReserved, layout.Partitions[1].Role);
        Assert.Equal(PartitionRole.SystemBoot, layout.Partitions[2].Role);
        Assert.Equal("C:", layout.Partitions[2].DriveLetter);
        Assert.Equal(PartitionRole.Recovery, layout.Partitions[3].Role);
        Assert.True(layout.Partitions[3].IsRecovery);
        Assert.Equal(PartitionRole.Unallocated, layout.Partitions[4].Role);
        Assert.True(layout.UnallocatedBytes > 290 * gb);
    }

    [Fact]
    public void DiskPartitionLayoutBuilder_HandlesRawAndMbrDisksSafely()
    {
        const long gb = 1024L * 1024L * 1024L;
        var rawDisk = DiskPartitionLayoutBuilder.Build(1, PartitionStyle.Raw, 500 * gb, 512, 512, FirmwareBootMode.LegacyBios, []);
        Assert.Equal("RAW", rawDisk.PartitionStyleLabel);
        Assert.Equal(0, rawDisk.PartitionCount);
        Assert.Single(rawDisk.Partitions);
        Assert.Equal(PartitionRole.Unallocated, rawDisk.Partitions[0].Role);
        Assert.Equal("512 B (Native)", rawDisk.SectorSizeDisplay);

        var mbrDisk = DiskPartitionLayoutBuilder.Build(2, PartitionStyle.Mbr, 500 * gb, 512, null, FirmwareBootMode.LegacyBios,
        [
            new RawPartitionEntry(1, 1024 * 1024, 250 * gb, "D:", "Archive", "exFAT", null, 0x07, false, false, false, false)
        ]);
        Assert.Equal("MBR", mbrDisk.PartitionStyleLabel);
        Assert.Equal(PartitionRole.BasicData, mbrDisk.Partitions[0].Role);
        Assert.Equal(PartitionRole.Unallocated, mbrDisk.Partitions[1].Role);
    }

    [Fact]
    public void SmartCtlJsonParser_ExtractsManufacturerHddStartStopLoadUnloadUnsafeShutdownsAndWarnings()
    {
        const string json = """
        {
          "device": { "name": "/dev/sdc", "protocol": "ATA" },
          "model_name": "ST8000VN004-2M2101",
          "serial_number": "WSD12345",
          "firmware_version": "SC60",
          "rotation_rate": 7200,
          "smart_status": { "passed": true },
          "ata_smart_attributes": {
            "table": [
              { "id": 4, "name": "Start_Stop_Count", "value": 99, "worst": 99, "thresh": 20, "when_failed": "", "raw": { "value": 412, "string": "412" } },
              { "id": 5, "name": "Reallocated_Sector_Ct", "value": 100, "worst": 100, "thresh": 10, "when_failed": "", "raw": { "value": 3, "string": "3" } },
              { "id": 9, "name": "Power_On_Hours", "value": 88, "worst": 88, "thresh": 0, "when_failed": "", "raw": { "value": 11000, "string": "11000" } },
              { "id": 12, "name": "Power_Cycle_Count", "value": 100, "worst": 100, "thresh": 20, "when_failed": "", "raw": { "value": 195, "string": "195" } },
              { "id": 187, "name": "Reported_Uncorrect", "value": 98, "worst": 98, "thresh": 0, "when_failed": "", "raw": { "value": 2, "string": "2" } },
              { "id": 192, "name": "Power-Off_Retract_Count", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 17, "string": "17" } },
              { "id": 193, "name": "Load_Cycle_Count", "value": 95, "worst": 95, "thresh": 0, "when_failed": "", "raw": { "value": 14820, "string": "14820" } }
            ]
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(json, 2);
        Assert.NotNull(drive);
        Assert.Equal("Seagate", drive.Manufacturer);
        Assert.Equal(StorageMediaKind.Hdd, drive.MediaKind);
        Assert.Equal(412, drive.StartStopCount);
        Assert.Equal(14820, drive.LoadUnloadCycleCount);
        Assert.Equal(17, drive.UnsafeShutdowns);
        Assert.Equal(195, drive.PowerCycleCount);
        Assert.Equal(2, drive.MediaErrors);
        Assert.Equal(3, drive.ReallocatedSectors);
        Assert.NotEmpty(drive.SmartWarnings);
        Assert.Contains(drive.SmartWarnings, w => w.Contains("reallocated", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(drive.SmartWarnings, w => w.Contains("media", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public void ComputerAgeAndUsageService_ParsesWindowsEventLogXmlAndRunsReadOnlySafely()
    {
        const string eventXml = """
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
          <System>
            <Provider Name="EventLog"/>
            <EventID>6008</EventID>
            <TimeCreated SystemTime="2026-12-07T18:30:15.123456Z"/>
          </System>
        </Event>
        """;

        var parsed = ComputerAgeAndUsageService.ParseEventXml(eventXml);
        Assert.NotNull(parsed);
        Assert.Equal(6008, parsed.EventId);
        Assert.Equal("Unexpected Shutdown", parsed.EventType);
        Assert.Equal("EventLog", parsed.Source);

        var liveSvc = new ComputerAgeAndUsageService();
        var liveInfo = liveSvc.BuildCurrentInfo();
        Assert.NotNull(liveInfo);
        Assert.True(liveInfo.CurrentUptime > TimeSpan.Zero);
        Assert.NotNull(liveInfo.LastBootTimeUtc);
        Assert.Contains("NOT the exact computer purchase date", liveInfo.CaveatDisclaimer, StringComparison.OrdinalIgnoreCase);
    }
}

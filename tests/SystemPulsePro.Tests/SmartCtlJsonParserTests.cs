using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class SmartCtlJsonParserTests
{
    [Fact]
    public void ParseScanOutput_ExtractsNvmeAndAtaDevices()
    {
        const string json = """
        {
          "devices": [
            { "name": "/dev/sda", "type": "sat", "protocol": "ATA" },
            { "name": "/dev/nvme0", "type": "nvme", "protocol": "NVMe" }
          ]
        }
        """;

        var devices = SmartCtlJsonParser.ParseScanOutput(json);
        Assert.Equal(2, devices.Count);
        Assert.Equal("/dev/sda", devices[0].Name);
        Assert.Equal("ATA", devices[0].Protocol);
        Assert.Equal("/dev/nvme0", devices[1].Name);
        Assert.Equal("NVMe", devices[1].Protocol);
    }

    [Fact]
    public void ParseDriveInfo_ParsesNvmeSsdCorrectly()
    {
        const string json = """
        {
          "device": { "name": "/dev/nvme0", "protocol": "NVMe" },
          "model_name": "Samsung SSD 990 PRO 2TB",
          "serial_number": "S73WNU0T123456",
          "firmware_version": "4B2QJXD7",
          "user_capacity": { "bytes": 2000398934016 },
          "smart_status": { "passed": true, "nvme": { "value": 0 } },
          "temperature": { "current": 41 },
          "nvme_smart_health_information_log": {
            "critical_warning": 0,
            "temperature": 41,
            "available_spare": 100,
            "available_spare_threshold": 10,
            "percentage_used": 4,
            "data_units_read": 1000000,
            "data_units_written": 2000000,
            "power_cycles": 85,
            "power_on_hours": 1420,
            "unsafe_shutdowns": 3,
            "media_errors": 0,
            "num_err_log_entries": 0,
            "temperature_sensors": [41, 47]
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(json, 0);
        Assert.NotNull(drive);
        Assert.Equal(StorageMediaKind.NvmeSsd, drive.MediaKind);
        Assert.Equal("NVMe", drive.InterfaceBus);
        Assert.Equal("Samsung SSD 990 PRO 2TB", drive.Model);
        Assert.Equal(41, drive.TemperatureC);
        Assert.Equal(4, drive.WearLevelUsedPercent);
        Assert.Equal(96, drive.HealthRemainingPercent);
        Assert.Equal(100, drive.AvailableSparePercent);
        Assert.Equal(1420, drive.PowerOnHours);
        Assert.Equal(2_000_000L * 512_000L, drive.TotalBytesWritten);
        Assert.Equal(HealthState.Healthy, drive.HealthState);
        Assert.True(drive.SmartAttributes.Count >= 10);
    }

    [Fact]
    public void ParseDriveInfo_DetectsDegradedHddWithReallocatedAndPendingSectors()
    {
        const string json = """
        {
          "device": { "name": "/dev/sdb", "protocol": "ATA" },
          "model_name": "WDC WD4003FFBX-68MU3N0",
          "serial_number": "WD-WX123456",
          "firmware_version": "83.00A83",
          "rotation_rate": 7200,
          "user_capacity": { "bytes": 4000787030016 },
          "smart_status": { "passed": true },
          "ata_smart_attributes": {
            "table": [
              { "id": 5, "name": "Reallocated_Sector_Ct", "value": 98, "worst": 98, "thresh": 140, "when_failed": "", "raw": { "value": 16, "string": "16" } },
              { "id": 9, "name": "Power_On_Hours", "value": 90, "worst": 90, "thresh": 0, "when_failed": "", "raw": { "value": 8500, "string": "8500" } },
              { "id": 194, "name": "Temperature_Celsius", "value": 112, "worst": 99, "thresh": 0, "when_failed": "", "raw": { "value": 38, "string": "38" } },
              { "id": 197, "name": "Current_Pending_Sector", "value": 100, "worst": 100, "thresh": 0, "when_failed": "", "raw": { "value": 2, "string": "2" } }
            ]
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(json, 1);
        Assert.NotNull(drive);
        Assert.Equal(StorageMediaKind.Hdd, drive.MediaKind);
        Assert.Equal(7200, drive.RotationRateRpm);
        Assert.Equal(16, drive.ReallocatedSectors);
        Assert.Equal(2, drive.PendingSectors);
        Assert.Equal(38, drive.TemperatureC);
        Assert.Equal(HealthState.Critical, drive.HealthState);
    }

    [Fact]
    public void ParseDriveInfo_DetectsSataSsdWithZeroRpmAndWearLevel()
    {
        const string json = """
        {
          "device": { "name": "/dev/sda", "protocol": "ATA" },
          "model_name": "Crucial MX500 CT1000MX500SSD1",
          "rotation_rate": 0,
          "smart_status": { "passed": true },
          "ata_smart_attributes": {
            "table": [
              { "id": 202, "name": "Percent_Lifetime_Remain", "value": 87, "worst": 87, "thresh": 0, "when_failed": "", "raw": { "value": 13, "string": "13" } }
            ]
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(json, 0);
        Assert.NotNull(drive);
        Assert.Equal(StorageMediaKind.SataSsd, drive.MediaKind);
        Assert.Null(drive.RotationRateRpm);
        Assert.Equal(87, drive.HealthRemainingPercent);
        Assert.Equal(13, drive.WearLevelUsedPercent);
        Assert.Equal(HealthState.Healthy, drive.HealthState);
    }
}

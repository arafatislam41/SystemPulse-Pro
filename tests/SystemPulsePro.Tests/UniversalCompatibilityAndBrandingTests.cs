using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Hardware;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Automated tests covering Universal Hardware Compatibility (via clearly labeled SIMULATED fixtures
/// for hardware configurations not physically present on the test machine), Developer Branding,
/// Privacy Redaction by default, and English/Bengali (en/bn) Localization parity.
/// NOTE: Simulated fixtures verify domain logic, parsers, and compatibility classification only;
/// live physical hardware validation is tracked separately in RealHardwareAuditTests and AUDIT_REPORT.md.
/// </summary>
public sealed class UniversalCompatibilityAndBrandingTests
{
    [Fact]
    public void SimulatedFixture_IntelCoreUltraLaptop_Ddr5_IntelArcIgpu_Nvme_AcpiBattery_EvaluatesFullCompatibility()
    {
        var snap = new HardwareSnapshot
        {
            ActiveAccessMode = HardwareAccessMode.Advanced,
            IsElevated = true,
            IsPawnIoInstalled = true,
            Cpu = new CpuMetrics { Name = "Intel Core Ultra 7 155H", Vendor = "GenuineIntel", PhysicalCores = 16, LogicalProcessors = 22, TotalLoadPercent = 18.0, PackageTemperatureC = 54.0, PackagePowerWatts = 24.5 },
            Gpus = [new GpuMetrics { Name = "Intel Arc Graphics", Vendor = "Intel", IsIntegrated = true, CoreLoadPercent = 11.0, TemperatureC = 51.0, PowerWatts = 7.2, TelemetrySource = "LHM 0.9.6" }],
            Ram = new RamMetrics { TotalPhysicalGb = 32.0, UsedPhysicalGb = 14.0, Modules = [new("DIMM0", "SK Hynix", "HMCG78", 16L * 1024 * 1024 * 1024, 5600, 5600, "DDR5", "SO-DIMM"), new("DIMM1", "SK Hynix", "HMCG78", 16L * 1024 * 1024 * 1024, 5600, 5600, "DDR5", "SO-DIMM")] },
            Motherboard = new MotherboardMetrics { BoardName = "Lenovo 21KC", IsSuperIoDetected = false },
            StorageDrives = [new StorageDriveInfo { Model = "WD PC SN810", MediaKind = StorageMediaKind.NvmeSsd, SmartSource = "smartctl 7.5", PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Gpt } }],
            Battery = new BatteryMetrics { HasBattery = true, IsUpsDevice = false, PowerBackupKind = PowerBackupSourceKind.InternalBattery, Name = "L22M4PF0", ChargePercent = 82, HealthPercent = 94.5, IsAcConnected = true },
            ComputerAge = new ComputerAgeAndUsageInfo { FirmwareBootMode = FirmwareBootMode.Uefi }
        };

        var inv = new HardwareInventory { OsName = "Windows 11 Home", OsBuild = "26100", FormFactor = SystemFormFactor.Laptop, MotherboardManufacturer = "LENOVO", MotherboardProduct = "21KC", BiosVendor = "LENOVO", BiosVersion = "N3YET60W" };
        var env = CreateEnv(isAdmin: true, pawnRunning: true, smartCtl: true);

        var report = SystemCompatibilityEvaluator.Evaluate(snap, inv, env, osDescriptionOverride: "Windows 11 Home (Build 26100)", osArchOverride: "X64", procArchOverride: "X64");

        Assert.Equal(SystemFormFactor.Laptop, report.FormFactor);
        Assert.Equal("Laptop / Notebook", report.FormFactorLabel);
        Assert.Contains("Compatible", report.OverallVerdict);
        Assert.Equal(CompatibilitySupportLevel.FullySupported, report.Subsystems.Single(s => s.Subsystem == "Processor (CPU)").SupportLevel);
        Assert.Equal(CompatibilitySupportLevel.FullySupported, report.Subsystems.Single(s => s.Subsystem.StartsWith("Graphics")).SupportLevel);
        Assert.Equal(CompatibilitySupportLevel.FullySupported, report.Subsystems.Single(s => s.Subsystem == "Battery / UPS Backup").SupportLevel);
        Assert.Contains("DDR5", report.Subsystems.Single(s => s.Subsystem == "System Memory (RAM)").DetectedHardware);
        Assert.Contains("Internal ACPI Battery", report.Subsystems.Single(s => s.Subsystem == "Battery / UPS Backup").DetectedHardware);
    }

    [Fact]
    public void SimulatedFixture_AmdDualGpuWorkstation_RadeonPlusNvidia_MultiVendorMotherboard_EvaluatesCleanly()
    {
        var snap = new HardwareSnapshot
        {
            ActiveAccessMode = HardwareAccessMode.Advanced,
            IsElevated = true,
            IsPawnIoInstalled = true,
            Cpu = new CpuMetrics { Name = "AMD Ryzen 9 7950X", Vendor = "AuthenticAMD", PhysicalCores = 16, LogicalProcessors = 32, PackageTemperatureC = 61.5, PackagePowerWatts = 92.0 },
            Gpus =
            [
                new GpuMetrics { Index = 0, Name = "AMD Radeon RX 7900 XTX", Vendor = "AMD", IsIntegrated = false, CoreLoadPercent = 42.0, TemperatureC = 58.0, HotSpotTemperatureC = 74.0, MemoryTemperatureC = 68.0, PowerWatts = 215.0, TelemetrySource = "LHM 0.9.6 (ADLX)" },
                new GpuMetrics { Index = 1, Name = "NVIDIA RTX A4000", Vendor = "NVIDIA", IsIntegrated = false, CoreLoadPercent = 5.0, TemperatureC = 39.0, PowerWatts = 22.0, PowerLimitWatts = 140.0, TelemetrySource = "LHM 0.9.6 + NVML (nvml.dll)" }
            ],
            Ram = new RamMetrics { TotalPhysicalGb = 64.0, UsedPhysicalGb = 22.0, Modules = [new("A2", "Corsair", "CMK64", 32L * 1024 * 1024 * 1024, 6000, 6000, "DDR5", "DIMM")] },
            Motherboard = new MotherboardMetrics
            {
                BoardName = "MSI MAG X670E TOMAHAWK",
                SuperIoChipName = "Nuvoton NCT6687D",
                IsSuperIoDetected = true,
                Temperatures = [new("Board", "Motherboard", "VRM MOS", 48, 45, 52, HealthState.Healthy)],
                Fans = [new("Board", "CPU_FAN1", 1150, 45, HealthState.Healthy)]
            },
            StorageDrives =
            [
                new StorageDriveInfo { Model = "Seagate Exos SAS", MediaKind = StorageMediaKind.Hdd, InterfaceBus = "SAS / SCSI", SmartSource = "smartctl 7.5", PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Gpt } },
                new StorageDriveInfo { Model = "Samsung T7 USB", MediaKind = StorageMediaKind.SataSsd, InterfaceBus = "USB (SAT)", SmartSource = "smartctl 7.5", PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Gpt } }
            ]
        };

        var inv = new HardwareInventory { OsName = "Windows 11 Pro for Workstations", OsBuild = "26100", FormFactor = SystemFormFactor.Workstation, MotherboardManufacturer = "Micro-Star International Co., Ltd.", MotherboardProduct = "MAG X670E TOMAHAWK" };
        var env = CreateEnv(isAdmin: true, pawnRunning: true, smartCtl: true);

        var report = SystemCompatibilityEvaluator.Evaluate(snap, inv, env, osDescriptionOverride: "Windows 11 Pro for Workstations", osArchOverride: "X64", procArchOverride: "X64");

        var gpuItem = report.Subsystems.Single(s => s.Subsystem == "Graphics (2 GPUs)");
        Assert.Equal(CompatibilitySupportLevel.FullySupported, gpuItem.SupportLevel);
        Assert.Contains("AMD Radeon RX 7900 XTX", gpuItem.DetectedHardware);
        Assert.Contains("NVIDIA RTX A4000", gpuItem.DetectedHardware);
        Assert.Equal(CompatibilitySupportLevel.FullySupported, report.Subsystems.Single(s => s.Subsystem == "Motherboard & SuperIO Cooling").SupportLevel);
        Assert.Contains("Nuvoton NCT6687D", report.Subsystems.Single(s => s.Subsystem == "Motherboard & SuperIO Cooling").DetectedHardware);
    }

    [Fact]
    public void SimulatedFixture_LegacyBiosMbrDesktop_Ddr3_ExternalHidUps_EvaluatesLegacyAndUpsSupport()
    {
        var snap = new HardwareSnapshot
        {
            ActiveAccessMode = HardwareAccessMode.Standard,
            Cpu = new CpuMetrics { Name = "Intel Core i7-4790K", Vendor = "GenuineIntel", PhysicalCores = 4, LogicalProcessors = 8, TotalLoadPercent = 12.0 },
            Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 970", Vendor = "NVIDIA", TemperatureC = 38.0, PowerWatts = 24.0, TelemetrySource = "LHM 0.9.6 + NVML" }],
            Ram = new RamMetrics { TotalPhysicalGb = 16.0, Modules = [new("DIMM1", "Kingston", "KHX1600", 8L * 1024 * 1024 * 1024, 1600, 1600, "DDR3", "DIMM")] },
            StorageDrives = [new StorageDriveInfo { Model = "Crucial MX500", MediaKind = StorageMediaKind.SataSsd, SmartSource = "smartctl 7.5", PartitionLayout = new DiskPartitionLayout { PartitionStyle = PartitionStyle.Mbr } }],
            Battery = new BatteryMetrics { HasBattery = true, IsUpsDevice = true, PowerBackupKind = PowerBackupSourceKind.ExternalUps, Name = "APC Back-UPS 1100", ChargePercent = 100, IsAcConnected = true },
            ComputerAge = new ComputerAgeAndUsageInfo { FirmwareBootMode = FirmwareBootMode.LegacyBios }
        };

        var inv = new HardwareInventory { OsName = "Windows 10 Pro", OsBuild = "19045", FormFactor = SystemFormFactor.Desktop, MotherboardManufacturer = "Gigabyte Technology Co., Ltd.", MotherboardProduct = "Z97X-UD3H" };
        var env = CreateEnv(isAdmin: false, pawnRunning: false, smartCtl: true);

        var report = SystemCompatibilityEvaluator.Evaluate(snap, inv, env, osDescriptionOverride: "Windows 10 Pro (Build 19045)", osArchOverride: "X64", procArchOverride: "X64");

        Assert.Equal(FirmwareBootMode.LegacyBios, report.FirmwareBootMode);
        Assert.Contains("DDR3", report.Subsystems.Single(s => s.Subsystem == "System Memory (RAM)").DetectedHardware);
        Assert.Contains("MBR", report.Subsystems.Single(s => s.Subsystem == "Storage & Partitioning").DetectedHardware);
        Assert.Contains("External UPS", report.Subsystems.Single(s => s.Subsystem == "Battery / UPS Backup").DetectedHardware);
        Assert.Equal(CompatibilitySupportLevel.RequiresAdvancedMode, report.Subsystems.Single(s => s.Subsystem == "Processor (CPU)").SupportLevel);
    }

    [Fact]
    public void SimulatedFixture_WindowsArm64AndX86_ReportsExperimentalOrUnsupportedHonestly()
    {
        var snap = new HardwareSnapshot { Cpu = new CpuMetrics { Name = "Snapdragon X Elite", Vendor = "Qualcomm" } };
        var inv = new HardwareInventory { OsName = "Windows 11 Pro", OsBuild = "26100", FormFactor = SystemFormFactor.Laptop };
        var env = CreateEnv(isAdmin: false, pawnRunning: false, smartCtl: true);

        var armReport = SystemCompatibilityEvaluator.Evaluate(snap, inv, env, osDescriptionOverride: "Windows 11 ARM64", osArchOverride: "Arm64", procArchOverride: "Arm64");
        Assert.Equal(CompatibilitySupportLevel.ExperimentalPartial, armReport.Subsystems.Single(s => s.Subsystem == "Operating System & Architecture").SupportLevel);
        Assert.Contains("Partially Compatible", armReport.OverallVerdict);

        var x86Report = SystemCompatibilityEvaluator.Evaluate(snap, inv, env, osDescriptionOverride: "Windows 10 x86", osArchOverride: "X86", procArchOverride: "X86");
        Assert.Equal(CompatibilitySupportLevel.NotPresentOrUnsupported, x86Report.Subsystems.Single(s => s.Subsystem == "Operating System & Architecture").SupportLevel);
        Assert.Contains("Unsupported Architecture", x86Report.OverallVerdict);
    }

    [Fact]
    public void SmartCtlJsonParser_ParsesEnterpriseSasScsiJsonCleanly()
    {
        const string sasJson = """
        {
          "smartctl": { "version": [7, 5], "exit_status": 0 },
          "device": { "name": "/dev/pd2", "type": "scsi", "protocol": "SCSI" },
          "scsi_vendor": "SEAGATE",
          "scsi_model_name": "ST4000NM0025",
          "serial_number": "ZC19AB22",
          "firmware_version": "N003",
          "user_capacity": { "bytes": 4000787030016 },
          "rotation_rate": 7200,
          "smart_status": { "passed": true },
          "temperature": { "current": 34 },
          "power_on_time": { "hours": 12400 },
          "scsi_grown_defect_list": 0,
          "scsi_start_stop_cycle_counter": {
            "accumulated_start_stop_cycles": 42,
            "accumulated_load_unload_cycles": 115
          },
          "scsi_error_counter_log": {
            "read": { "total_uncorrected_errors": 0, "gigabytes_processed": "8450.5" },
            "write": { "total_uncorrected_errors": 0, "gigabytes_processed": "4120.2" },
            "verify": { "total_uncorrected_errors": 0 }
          }
        }
        """;

        var drive = SmartCtlJsonParser.ParseDriveInfo(sasJson, 2);
        Assert.NotNull(drive);
        Assert.Equal("SEAGATE", drive.Manufacturer);
        Assert.Equal("ST4000NM0025", drive.Model);
        Assert.Equal("SAS / SCSI", drive.InterfaceBus);
        Assert.Equal(StorageMediaKind.Hdd, drive.MediaKind);
        Assert.Equal(34, drive.TemperatureC);
        Assert.Equal(12400, drive.PowerOnHours);
        Assert.Equal(42, drive.StartStopCount);
        Assert.Equal(115, drive.LoadUnloadCycleCount);
        Assert.Equal(0, drive.ReallocatedSectors);
        Assert.Equal(0, drive.MediaErrors);
        Assert.Equal(HealthState.Healthy, drive.HealthState);
    }

    [Fact]
    public async Task ReportPrivacyRedactor_RedactsHostSerialsMacAndUserPathsByDefaultAcrossAllExports()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"SystemPulsePro_RedactionTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string secretSerial = "SIM-SECRET-SN-999";
            const string secretHost = "WORKSTATION-PRIVATE-99";
            const string secretUserPath = @"C:\Users\AliceDeveloper\Documents\secret\smartctl.exe";
            const string secretMac = "AA:BB:CC:DD:EE:FF";

            var snap = new HardwareSnapshot
            {
                Cpu = new CpuMetrics { Name = "Test CPU", TotalLoadPercent = 10 },
                StorageDrives = [new StorageDriveInfo { Model = "Test NVMe", SerialNumber = secretSerial, SmartSource = "smartctl 7.5" }]
            };
            var inv = new HardwareInventory
            {
                ComputerName = secretHost,
                OsName = "Windows 11 Pro",
                AllEntries =
                [
                    new("System", "Computer Name", secretHost),
                    new("Motherboard", "Serial Number", "MB-99887766"),
                    new("Network", "Ethernet", $"Intel I225-V · MAC {secretMac} · 1000 Mbps")
                ]
            };
            var env = new EnvironmentDiagnosticStatus(
                false, false, true, secretUserPath, false, null,
                @"C:\Users\AliceDeveloper\AppData\Local\SystemPulsePro\history.db",
                @"C:\Users\AliceDeveloper\AppData\Local\SystemPulsePro\settings.json");

            var exporter = new ReportExportService();

            // 1. Default HTML export (redactSensitiveData defaults to true)
            var htmlPath = Path.Combine(tempDir, "report.html");
            await exporter.ExportHtmlReportAsync(htmlPath, snap, inv, [], [], [], TemperatureUnit.Celsius);
            var html = await File.ReadAllTextAsync(htmlPath);
            Assert.DoesNotContain(secretSerial, html);
            Assert.DoesNotContain(secretHost, html);
            Assert.DoesNotContain(secretMac, html);
            Assert.DoesNotContain("MB-99887766", html);
            Assert.Contains("[REDACTED-HOST]", html);
            Assert.Contains("[REDACTED-SERIAL]", html);
            Assert.Contains("Md. Arafat Islam", html);
            Assert.True(html.Contains("© 2026 Md. Arafat Islam") || html.Contains("&#169; 2026 Md. Arafat Islam"));

            // 2. Default Snapshot CSV export
            var csvPath = Path.Combine(tempDir, "snap.csv");
            await exporter.ExportSnapshotCsvAsync(csvPath, snap, inv);
            var csv = await File.ReadAllTextAsync(csvPath);
            Assert.DoesNotContain(secretSerial, csv);
            Assert.DoesNotContain(secretHost, csv);
            Assert.Contains("Md. Arafat Islam", csv);

            // 3. Default Hardware Diagnostics report
            var diagPath = Path.Combine(tempDir, "diag.txt");
            await exporter.ExportHardwareDiagnosticsReportAsync(diagPath, snap, env);
            var diag = await File.ReadAllTextAsync(diagPath);
            Assert.DoesNotContain("AliceDeveloper", diag);
            Assert.Contains(@"C:\Users\[REDACTED]", diag);
            Assert.Contains("Md. Arafat Islam (Bangladesh)", diag);

            // 4. Compatibility Report export
            var compatReport = SystemCompatibilityEvaluator.Evaluate(snap, inv, env);
            var compatPath = Path.Combine(tempDir, "compat.txt");
            await exporter.ExportCompatibilityReportAsync(compatPath, compatReport);
            var compatTxt = await File.ReadAllTextAsync(compatPath);
            Assert.Contains("Verified Operating System & Architecture Compatibility Matrix", compatTxt);
            Assert.Contains("Md. Arafat Islam (Bangladesh)", compatTxt);
            Assert.Contains("[REDACTED-HOST]", compatTxt);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DeveloperBranding_MatchesOfficialMdArafatIslamIdentityWithEmptyDefaultContacts()
    {
        Assert.Equal("SystemPulse Pro", AppIdentity.ProductName);
        Assert.Equal("Md. Arafat Islam", AppIdentity.DeveloperName);
        Assert.Equal("iamarafatislam41@gmail.com", AppIdentity.DeveloperEmail);
        Assert.Equal("Bangladesh", AppIdentity.DeveloperCountry);
        Assert.Equal("United International University (UIU)", AppIdentity.DeveloperUniversity);
        Assert.Equal("Computer Science and Engineering (CSE)", AppIdentity.DeveloperAcademicDepartment);
        Assert.Equal("Student", AppIdentity.DeveloperAcademicStatus);
        Assert.Equal("1.4.1-beta", AppIdentity.Version);
        Assert.Equal("Hardware Monitoring, Diagnostics & Performance Analysis", AppIdentity.ProductCategory);
        Assert.Equal("© 2026 Md. Arafat Islam", AppIdentity.Copyright);

        // Official developer email is configured; optional third-party links MUST stay empty (never fabricated!)
        var defaults = new AppSettings();
        Assert.True(defaults.RedactSensitiveIdentifiersInExports);
        Assert.Equal("en", defaults.LanguageCode);
        Assert.Equal(AppIdentity.DeveloperEmail, defaults.DeveloperEmail);
        Assert.Equal(string.Empty, defaults.DeveloperWebsite);
        Assert.Equal(string.Empty, defaults.DeveloperGitHub);
        Assert.Equal(string.Empty, defaults.DeveloperSocialLinks);
        Assert.True(defaults.GetDeveloperProfile().HasAnyContactInfo);
        Assert.Equal(AppIdentity.DeveloperEmail, defaults.GetDeveloperProfile().Email);
    }

    [Fact]
    public void LocalizationCatalog_EnglishAndBengaliHave100PercentKeyParityAndSupportCustomLocaleRegistration()
    {
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");

        Assert.NotEmpty(en);
        Assert.Equal(en.Count, bn.Count);

        foreach (var key in en.Keys)
        {
            Assert.True(bn.ContainsKey(key), $"Missing Bengali translation for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"Empty English value for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(bn[key]), $"Empty Bengali value for key '{key}'");
        }

        // Verify key Bengali labels actually contain Bengali Unicode script (U+0980..U+09FF)
        Assert.Contains("সারসংক্ষেপ", LocalizationCatalog.Get("Nav.Dashboard", "bn"));
        Assert.Contains("সেটিংস", LocalizationCatalog.Get("Nav.Settings", "bn"));
        Assert.Contains("বাংলাদেশ", LocalizationCatalog.Get("App.DeveloperCredit", "bn"));
        Assert.Equal("en", LocalizationCatalog.NormalizeCode("unknown-locale"));
        Assert.Equal("bn", LocalizationCatalog.NormalizeCode("bn-BD"));

        // Scalability: registering a new community locale falls back cleanly for omitted keys
        LocalizationCatalog.RegisterLocale("de-test", new Dictionary<string, string> { ["Nav.Settings"] = "Einstellungen" });
        Assert.Equal("Einstellungen", LocalizationCatalog.Get("Nav.Settings", "de-test"));
        Assert.Equal("Overview", LocalizationCatalog.Get("Nav.Dashboard", "de-test"));
    }

    [Fact]
    public void WmiHardwareInventoryService_ClassifiesAllChassisFormFactorsAndUpsIndicatorsCleanly()
    {
        Assert.Equal(SystemFormFactor.Desktop, WmiHardwareInventoryService.ClassifyChassisType(3));
        Assert.Equal(SystemFormFactor.Laptop, WmiHardwareInventoryService.ClassifyChassisType(10));
        Assert.Equal(SystemFormFactor.MiniPc, WmiHardwareInventoryService.ClassifyChassisType(35));
        Assert.Equal(SystemFormFactor.AllInOne, WmiHardwareInventoryService.ClassifyChassisType(13));
        Assert.Equal(SystemFormFactor.Server, WmiHardwareInventoryService.ClassifyChassisType(23));
        Assert.Equal(SystemFormFactor.Tablet, WmiHardwareInventoryService.ClassifyChassisType(30));

        Assert.True(WmiHardwareInventoryService.IsUpsIndicator("APC Back-UPS XS 1100"));
        Assert.True(WmiHardwareInventoryService.IsUpsIndicator("CyberPower CP1500PFCLCD UPS"));
        Assert.False(WmiHardwareInventoryService.IsUpsIndicator("Microsoft ACPI-Compliant Control Method Battery"));
    }

    private static EnvironmentDiagnosticStatus CreateEnv(bool isAdmin, bool pawnRunning, bool smartCtl) =>
        new(
            IsAdministrator: isAdmin,
            IsPawnIoInstalled: pawnRunning,
            IsSmartCtlAvailable: smartCtl,
            SmartCtlPath: smartCtl ? @"tools\smartmontools\smartctl.exe" : null,
            IsDiskSpdAvailable: false,
            DiskSpdPath: null,
            DatabasePath: @"data\history.db",
            SettingsPath: @"data\settings.json",
            SmartCtlVersion: smartCtl ? "smartctl 7.5 (r5714)" : null,
            IsSmartCtlBundled: smartCtl,
            PawnIoDiagnostics: new PawnIoDiagnosticInfo(
                pawnRunning ? PawnIoDriverState.RunningAccessible : PawnIoDriverState.NotInstalled,
                pawnRunning, pawnRunning, pawnRunning,
                pawnRunning ? "Running" : "Not Registered",
                pawnRunning ? "2.2.0" : null, null, null, "Test", "None"),
            IsHvciEnabled: true,
            IsSecureBootEnabled: true);
}

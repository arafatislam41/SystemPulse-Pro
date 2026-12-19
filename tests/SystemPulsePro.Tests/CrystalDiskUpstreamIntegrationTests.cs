using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SystemPulsePro.App.Services;
using SystemPulsePro.App.ViewModels;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Diagnostics;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// Upstream CrystalDiskInfo v9.9.5 &amp; CrystalDiskMark v9.0.3 compatibility,
/// strict zero-write Read-Only consent safety, and centralized Access Panel reopen tests.
/// </summary>
public sealed class CrystalDiskUpstreamIntegrationTests
{
    [Fact]
    public void NvmeSmartLogParser_DecodesRaw512ByteLogAndIdentifyController_IdenticallyToCrystalDiskInfo()
    {
        // Build authentic 512-byte NVMe SMART / Health Information Log (LID=0x02)
        var log = new byte[512];
        log[0x00] = 0x00;                                                     // Critical Warning = 0
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(0x01, 2), 319);   // 319 K = 46 °C
        log[0x03] = 100;                                                      // Available Spare = 100%
        log[0x04] = 10;                                                       // Available Spare Threshold = 10%
        log[0x05] = 2;                                                        // Percentage Used = 2% -> Life 98%
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x20, 8), 50_000_000UL); // Data Units Read
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x30, 8), 42_000_000UL); // Data Units Written
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x40, 8), 410_000_000UL); // Host Read Cmds
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x50, 8), 320_000_000UL); // Host Write Cmds
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x60, 8), 1840UL); // Controller Busy Time (min)
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x70, 8), 1250UL); // Power Cycles
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x80, 8), 2450UL); // Power-On Hours
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0x90, 8), 48UL);   // Unsafe Shutdowns
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0xA0, 8), 0UL);    // Media Errors
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(0xB0, 8), 3UL);    // Error Log Entries
        BinaryPrimitives.WriteUInt32LittleEndian(log.AsSpan(0xC0, 4), 0u);     // Warning Comp Temp Time
        BinaryPrimitives.WriteUInt32LittleEndian(log.AsSpan(0xC4, 4), 0u);     // Critical Comp Temp Time
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(200, 2), 321);     // Temp Sensor 1 = 48 °C
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(202, 2), 326);     // Temp Sensor 2 = 53 °C

        // Build authentic 4096-byte Identify Controller buffer (CNS=0x01)
        var identify = new byte[4096];
        Encoding.ASCII.GetBytes("TESTSN0001").CopyTo(identify, 4);
        Encoding.ASCII.GetBytes("SAMSUNG MZVL2512HCJQ-00B00").CopyTo(identify, 24);
        Encoding.ASCII.GetBytes("GXA7401Q").CopyTo(identify, 64);
        BinaryPrimitives.WriteUInt32LittleEndian(identify.AsSpan(80, 4), (1u << 16) | (4u << 8)); // NVMe 1.4
        BinaryPrimitives.WriteUInt16LittleEndian(identify.AsSpan(266, 2), 355); // WCTEMP
        BinaryPrimitives.WriteUInt16LittleEndian(identify.AsSpan(268, 2), 358); // CCTEMP
        BinaryPrimitives.WriteUInt16LittleEndian(identify.AsSpan(520, 2), 1 << 2); // ONCS TRIM
        identify[525] = 0x01; // VWC present

        var idInfo = NvmeSmartLogParser.ParseIdentifyController(identify);
        Assert.NotNull(idInfo);
        Assert.Equal("SAMSUNG MZVL2512HCJQ-00B00", idInfo!.Model);
        Assert.Equal("TESTSN0001", idInfo.SerialNumber);
        Assert.Equal("GXA7401Q", idInfo.FirmwareVersion);
        Assert.Equal("NVM Express 1.4", idInfo.StandardVersion);
        Assert.True(idInfo.SupportsTrim);
        Assert.True(idInfo.SupportsVolatileWriteCache);

        var parsed = NvmeSmartLogParser.ParseSmartLog(log);
        Assert.NotNull(parsed);
        Assert.Equal(46.0, parsed!.CompositeTemperatureC);
        Assert.Equal(98.0, parsed.HealthRemainingPercent);
        Assert.Equal(50_000_000L * 512_000L, parsed.TotalBytesRead);
        Assert.Equal(42_000_000L * 512_000L, parsed.TotalBytesWritten);
        Assert.Equal(2450L, parsed.PowerOnHours);
        Assert.Equal(1250L, parsed.PowerCycles);
        Assert.Equal([48.0, 53.0], parsed.AdditionalTemperaturesC);

        var drive = NvmeSmartLogParser.BuildDriveInfo(1, parsed, idInfo, "PCIe 3.0 x4", "PCIe 4.0 x4", 512_110_190_592L);
        Assert.Equal(CrystalDiskHealthStatus.Good, drive.CrystalHealthStatus);
        Assert.Equal("Good (98%)", drive.CrystalHealthLabel);
        Assert.Equal("PCIe 3.0 x4 | PCIe 4.0 x4", drive.TransferModeDisplay);
        Assert.Equal("NVM Express 1.4", drive.StandardVersion);
        Assert.Contains("TRIM", drive.SupportedFeatures);
        Assert.Contains("VolatileWriteCache", drive.SupportedFeatures);
    }

    [Fact]
    public void CrystalDiskInfoSmartEvaluator_MatchesUpstreamCheckDiskStatusForNvmeHddAndSataSsds()
    {
        // 1. Virtual NVMe returns Unknown (CDI issue #99)
        var vmDrive = new StorageDriveInfo { Model = "VMware Virtual NVMe Disk", MediaKind = StorageMediaKind.NvmeSsd, HealthRemainingPercent = 100 };
        Assert.Equal(CrystalDiskHealthStatus.Unknown, CrystalDiskInfoSmartEvaluator.Evaluate(vmDrive).Status);

        // 2. NVMe with Available Spare below threshold -> Bad
        var lowSpareNvme = new StorageDriveInfo
        {
            Model = "Samsung 980 PRO 1TB",
            MediaKind = StorageMediaKind.NvmeSsd,
            CriticalWarningFlags = 0,
            AvailableSparePercent = 5,
            AvailableSpareThresholdPercent = 10,
            HealthRemainingPercent = 92
        };
        Assert.Equal(CrystalDiskHealthStatus.Bad, CrystalDiskInfoSmartEvaluator.Evaluate(lowSpareNvme).Status);

        // 3. HDD with 8 reallocated sectors (0x05 >= 1) -> Caution (matching CrystalDiskInfo default Threshold05 = 1)
        var hddCaution = new StorageDriveInfo
        {
            Model = "ST1000DM010-2EP102",
            MediaKind = StorageMediaKind.Hdd,
            SmartOverallPassed = true,
            SmartAttributes =
            [
                new(0x05, "Reallocated_Sector_Ct", 100, 100, 10, 8, "8", HealthState.Warning),
                new(0xC2, "Temperature_Celsius", 34, 48, 0, 34, "34", HealthState.Healthy),
                new(0xC5, "Current_Pending_Sector", 100, 100, 0, 0, "0", HealthState.Healthy),
                new(0xC6, "Offline_Uncorrectable", 100, 100, 0, 0, "0", HealthState.Healthy)
            ]
        };
        var hddEval = CrystalDiskInfoSmartEvaluator.Evaluate(hddCaution);
        Assert.Equal(CrystalDiskHealthStatus.Caution, hddEval.Status);
        Assert.Equal("Caution", hddEval.Label);

        // 4. HDD with 0xFFFFFFFF sentinel raw value on 0x05 must NOT trigger false Caution (CDI line 12651)
        var hddSentinel = new StorageDriveInfo
        {
            Model = "WDC WD10EZEX",
            MediaKind = StorageMediaKind.Hdd,
            SmartOverallPassed = true,
            SmartAttributes =
            [
                new(0x05, "Reallocated_Sector_Ct", 200, 200, 140, 0xFFFFFFFFL, "4294967295", HealthState.Healthy),
                new(0xC2, "Temperature_Celsius", 10, 10, 50, 35, "35", HealthState.Healthy) // Temp threshold bug ignored (CDI line 12610)
            ]
        };
        Assert.Equal(CrystalDiskHealthStatus.Good, CrystalDiskInfoSmartEvaluator.Evaluate(hddSentinel).Status);

        // 5. Vendor-specific SATA SSD life & host writes (Samsung 0xB1 + 512B 0xF1; Intel 0xE9 + 32MiB 0xF1; WDC 0xE6 raw[1])
        var samsungSata = new StorageDriveInfo
        {
            Model = "Samsung SSD 870 EVO 1TB",
            MediaKind = StorageMediaKind.SataSsd,
            SmartAttributes =
            [
                new(0xB1, "Wear_Leveling_Count", 96, 96, 0, 40, "40", HealthState.Healthy),
                new(0xF1, "Total_LBAs_Written", 99, 99, 0, 20_971_520_000L, "20971520000", HealthState.Healthy) // 10 TiB in 512B LBAs
            ]
        };
        var samEval = CrystalDiskInfoSmartEvaluator.Evaluate(samsungSata);
        Assert.Equal(CrystalDiskSsdVendor.Samsung, samEval.VendorSchema);
        Assert.Equal(96.0, samEval.CalibratedLifePercent);
        Assert.Equal(CrystalDiskHealthStatus.Good, samEval.Status);
        Assert.Equal("Good (96%)", samEval.Label);
        Assert.Equal(20_971_520_000L * 512L, samEval.CalibratedBytesWritten);

        var wdSata = new StorageDriveInfo
        {
            Model = "WDC WDS500G2B0A",
            MediaKind = StorageMediaKind.SataSsd,
            SmartAttributes =
            [
                new(0xE6, "Media_Wearout_Indicator", 100, 100, 0, (12L << 8), "3072", HealthState.Healthy) // raw[1] = 12 -> 88% life
            ]
        };
        var wdEval = CrystalDiskInfoSmartEvaluator.Evaluate(wdSata);
        Assert.Equal(CrystalDiskSsdVendor.Wdc, wdEval.VendorSchema);
        Assert.Equal(88.0, wdEval.CalibratedLifePercent);

        // 6. Legacy ATA Power-On Hours time-unit conversion (Hitachi minutes, Samsung half-minutes)
        Assert.Equal(100L, CrystalDiskInfoSmartEvaluator.NormalizeAtaPowerOnHours(6000, "HITACHI_DK23DA-30", "00K1", "UDMA/100"));
        Assert.Equal(100L, CrystalDiskInfoSmartEvaluator.NormalizeAtaPowerOnHours(12000, "SAMSUNG SP1614N", "TM100", "UDMA/133"));
        Assert.Equal(2500L, CrystalDiskInfoSmartEvaluator.NormalizeAtaPowerOnHours(2500, "SAMSUNG HD103SJ", "1AJ10001", "SATA/300"));
    }

    [Fact]
    public void CrystalDiskMarkMethodology_BuildsExactUpstreamProfilesArgsAndAggregatesPeakScoreMinLatency()
    {
        // Default profile (Read+Write = 8 phases)
        var defPlan = CrystalDiskMarkMethodology.BuildWorkloadPlan(
            new BenchmarkRequest { Preset = BenchmarkPreset.CrystalDiskMarkDefault, ReadOnlyMode = false }, 5);
        Assert.Equal(8, defPlan.Count);
        Assert.Equal(("SEQ1M Q8T1 Read", 1024, 8, 1, false, false),
            (defPlan[0].Name, defPlan[0].BlockSizeKb, defPlan[0].QueueDepth, defPlan[0].Threads, defPlan[0].IsRandom, defPlan[0].IsWrite));
        Assert.Equal(("RND4K Q32T1 Read", 4, 32, 1, true, false),
            (defPlan[2].Name, defPlan[2].BlockSizeKb, defPlan[2].QueueDepth, defPlan[2].Threads, defPlan[2].IsRandom, defPlan[2].IsWrite));

        // NVMe profile Read-Only = 4 read phases only (SEQ1M Q8T1, SEQ128K Q32T1, RND4K Q32T16, RND4K Q1T1)
        var nvmeRo = CrystalDiskMarkMethodology.BuildWorkloadPlan(
            new BenchmarkRequest { Preset = BenchmarkPreset.CrystalDiskMarkNvme, ReadOnlyMode = true }, 5);
        Assert.Equal(4, nvmeRo.Count);
        Assert.All(nvmeRo, p => Assert.False(p.IsWrite));
        Assert.Contains(nvmeRo, p => p.BlockSizeKb == 128 && p.QueueDepth == 32 && p.Threads == 1 && !p.IsRandom);
        Assert.Contains(nvmeRo, p => p.BlockSizeKb == 4 && p.QueueDepth == 32 && p.Threads == 16 && p.IsRandom);

        // DiskSpd CLI argument generation matches CrystalDiskMark DiskBench.cpp
        string seqReadArgs = CrystalDiskMarkMethodology.BuildDiskSpdArguments(defPlan[0], @"C:\tmp\test.tmp");
        Assert.Contains("-b1024K -o8 -t1 -W0 -S -w0 -ag -d5 -L -Rxml", seqReadArgs);
        Assert.DoesNotContain("-si", seqReadArgs); // T=1 must NOT add -si

        var multiThreadSeq = new BenchmarkWorkloadSpec("SEQ1M Q8T2 Write", "Sequential", 1024, 8, 2, 5, false, true, 100);
        string mtSeqWriteRandom = CrystalDiskMarkMethodology.BuildDiskSpdArguments(multiThreadSeq, @"C:\tmp\test.tmp", BenchmarkTestDataPattern.Random);
        Assert.Contains("-w100 -Z1024K -ag -si -d5 -L -Rxml", mtSeqWriteRandom);

        string mtSeqWriteZero = CrystalDiskMarkMethodology.BuildDiskSpdArguments(multiThreadSeq, @"C:\tmp\test.tmp", BenchmarkTestDataPattern.AllZeroFill);
        Assert.Contains("-w100 -Z -ag -si -d5 -L -Rxml", mtSeqWriteZero);

        // Multi-pass aggregation keeps Max Throughput and Min Latency (DiskBench.cpp lines 917-927)
        var agg = CrystalDiskMarkMethodology.AggregatePasses(
        [
            new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, 3100.5, 3100, 2.65, 2.50, 4.10, "DiskSpd"),
            new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, 3450.2, 3450, 2.40, 2.30, 3.80, "DiskSpd"),
            new("SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, 3290.8, 3290, 2.15, 2.10, 3.50, "DiskSpd")
        ]);
        Assert.NotNull(agg);
        Assert.Equal(3450.2, agg!.ThroughputMbPerSec);
        Assert.Equal(2.15, agg.AverageLatencyMs);

        // Decimal MB/s XML parsing matches CrystalDiskMark (10^6 B/s) while preserving default MiB/s compatibility
        const string xml = """
            <Results><TimeSpan><TestTimeSeconds>5.00</TestTimeSeconds>
              <Thread><Target><ReadBytes>10000000000</ReadBytes><WriteBytes>0</WriteBytes><ReadCount>9536</ReadCount><WriteCount>0</WriteCount></Target></Thread>
            </TimeSpan></Results>
            """;
        var dec = DiskSpdXmlParser.ParsePhaseResult(xml, "SEQ1M Q8T1 Read", "Sequential", 1024, 8, 1, false, useDecimalMegabytes: true);
        Assert.NotNull(dec);
        Assert.Equal(2000.0, dec!.ThroughputMbPerSec, precision: 1); // 10,000 MB / 5s = 2000.0 MB/s

        // Regression test for real Microsoft DiskSpd v2.3.0 XML where <Profile><TimeSpans><TimeSpan> precedes <Results><TimeSpan>
        const string diskSpd23Xml = """
            <Results>
              <System><Tool><Version>2.3.0</Version></Tool></System>
              <Profile>
                <TimeSpans>
                  <TimeSpan><Duration>3</Duration><Warmup>0</Warmup></TimeSpan>
                </TimeSpans>
              </Profile>
              <TimeSpan>
                <TestTimeSeconds>3.00</TestTimeSeconds>
                <Latency>
                  <AverageWriteMilliseconds>1.720</AverageWriteMilliseconds>
                  <AverageTotalMilliseconds>1.720</AverageTotalMilliseconds>
                  <Bucket><Percentile>50</Percentile><WriteMilliseconds>1.610</WriteMilliseconds><TotalMilliseconds>1.610</TotalMilliseconds></Bucket>
                  <Bucket><Percentile>99</Percentile><WriteMilliseconds>3.980</WriteMilliseconds><TotalMilliseconds>3.980</TotalMilliseconds></Bucket>
                </Latency>
                <Thread>
                  <Id>0</Id>
                  <Target>
                    <ReadBytes>0</ReadBytes><ReadCount>0</ReadCount>
                    <WriteBytes>14400000000</WriteBytes><WriteCount>13733</WriteCount>
                  </Target>
                </Thread>
              </TimeSpan>
            </Results>
            """;
        var v23 = DiskSpdXmlParser.ParsePhaseResult(diskSpd23Xml, "SEQ1M Q8T1 Write", "Sequential", 1024, 8, 1, isWriteWorkload: true, useDecimalMegabytes: true);
        Assert.NotNull(v23);
        Assert.Equal(4800.0, v23!.ThroughputMbPerSec, precision: 1);
        Assert.Equal(1.720, v23.AverageLatencyMs);
        Assert.Equal(1.610, v23.P50LatencyMs);
        Assert.Equal(3.980, v23.P99LatencyMs);
    }

    [Fact]
    public async Task BenchmarkReadOnlySafety_RefusesSilentScratchFileAndSupportsStrictZeroWriteExistingFile()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SysPulseRoAudit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var svc = new DiskSpdBenchmarkService();

            // 1. Read-Only Mode WITHOUT existing file AND WITHOUT explicit consent MUST fail and write ZERO files
            var silentDenied = await svc.RunBenchmarkAsync(new BenchmarkRequest
            {
                TargetDriveRoot = Path.GetPathRoot(tempRoot) ?? "C:\\",
                CustomDirectory = tempRoot,
                TestFileSizeMb = 32,
                DurationSecondsPerPhase = 2,
                ReadOnlyMode = true,
                AllowReadOnlyScratchFileCreation = false,
                Preset = BenchmarkPreset.QuickSafe
            }, configuredDiskSpdPath: null);

            Assert.False(silentDenied.Succeeded);
            Assert.Contains("CONSENT REQUIRED", silentDenied.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.GetFileSystemEntries(tempRoot)); // ZERO files or dirs created!

            // 2. Strictly Zero-Write Read-Only Mode against an existing 32 MiB file leaves it 100% untouched
            string existingFile = Path.Combine(tempRoot, "existing_readonly_fixture.bin");
            var payload = new byte[32 * 1024 * 1024];
            new Random(42).NextBytes(payload);
            await File.WriteAllBytesAsync(existingFile, payload);
            string hashBefore = Convert.ToHexString(SHA256.HashData(payload));
            DateTime mtimeBefore = File.GetLastWriteTimeUtc(existingFile);

            var zeroWriteOk = await svc.RunBenchmarkAsync(new BenchmarkRequest
            {
                TargetDriveRoot = Path.GetPathRoot(tempRoot) ?? "C:\\",
                CustomDirectory = tempRoot,
                DurationSecondsPerPhase = 2,
                ReadOnlyMode = true,
                ExistingReadOnlyFilePath = existingFile,
                AllowReadOnlyScratchFileCreation = false,
                Preset = BenchmarkPreset.QuickSafe
            }, configuredDiskSpdPath: null);

            Assert.True(zeroWriteOk.Succeeded, zeroWriteOk.ErrorMessage);
            Assert.True(zeroWriteOk.ReadOnlyMode);
            Assert.All(zeroWriteOk.Phases, p => Assert.DoesNotContain("Write", p.PhaseName, StringComparison.OrdinalIgnoreCase));
            Assert.Contains("zero-write", zeroWriteOk.Notes!, StringComparison.OrdinalIgnoreCase);

            // Verify existing file was NOT modified, deleted, or accompanied by any temp file
            Assert.True(File.Exists(existingFile));
            Assert.Single(Directory.GetFileSystemEntries(tempRoot));
            Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(existingFile));
            string hashAfter = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(existingFile)));
            Assert.Equal(hashBefore, hashAfter);

            // 3. Unhealthy drive MUST remain hard-blocked even in zero-write Read-Only Mode!
            var deterioratingHdd = new StorageDriveInfo
            {
                Model = "Deteriorating SATA HDD",
                MediaKind = StorageMediaKind.Hdd,
                ReallocatedSectors = 8,
                MediaErrors = 63,
                HealthState = HealthState.Critical,
                HealthSummary = "Critical SMART faults"
            };
            var blockedUnhealthy = await svc.RunBenchmarkAsync(new BenchmarkRequest
            {
                TargetDriveRoot = Path.GetPathRoot(tempRoot) ?? "C:\\",
                ReadOnlyMode = true,
                ExistingReadOnlyFilePath = existingFile,
                TargetPhysicalDrive = deterioratingHdd,
                Preset = BenchmarkPreset.QuickSafe
            }, configuredDiskSpdPath: null);
            Assert.False(blockedUnhealthy.Succeeded);
            Assert.Contains("BENCHMARK BLOCKED", blockedUnhealthy.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task AccessPanel_CanAlwaysBeReopenedAfterDismissalOrDontShowAgain_WithoutDuplicateButtons()
    {
        var harness = V113AuditAndUiTests.CreateTestHarness();
        var access = harness.AccessVm;

        access.EvaluateStartupVisibility();
        Assert.True(access.IsOpen);

        // 1. Dismiss via "Continue in Standard Mode" -> reopen via Header Pill
        await access.ContinueInStandardModeCommand.ExecuteAsync(null);
        Assert.False(access.IsOpen);
        access.TogglePanelFromHeaderCommand.Execute(null);
        Assert.True(access.IsOpen);

        // 2. Dismiss via "Don't Show Again" -> reopen via Settings & Sensor Diagnostics buttons
        await access.DontShowAgainCommand.ExecuteAsync(null);
        Assert.False(access.IsOpen);
        Assert.True(harness.Settings.Current.SuppressAdvancedAccessPrompt);

        harness.SettingsVm.OpenAccessPanelCommand.Execute(null);
        Assert.True(access.IsOpen);
        access.ClosePanelCommand.Execute(null);
        Assert.False(access.IsOpen);

        harness.DiagnosticsVm.OpenAccessPanelCommand.Execute(null);
        Assert.True(access.IsOpen);

        // 3. Header tooltip clearly guides user to click to reopen/toggle
        Assert.Contains("Hardware Access Panel", access.HeaderStatusTooltip, StringComparison.OrdinalIgnoreCase);

        // 4. In Advanced Mode Active: panel stays closed on startup, yet header click still reopens non-promotional Active status view
        access.ClosePanelCommand.Execute(null);
        harness.Privilege.IsAdmin = true;
        harness.Privilege.PawnState = PawnIoDriverState.RunningAccessible;
        harness.Monitor.SnapshotToReturn = new HardwareSnapshot
        {
            IsElevated = true,
            IsPawnIoInstalled = true,
            ActiveAccessMode = HardwareAccessMode.Advanced,
            ActiveSensorCount = 24,
            Cpu = new CpuMetrics { PackageTemperatureC = 44.0, PackagePowerWatts = 28.0, CoreClockAverageMhz = 3800, CoreVoltageV = 1.1 },
            Motherboard = new MotherboardMetrics { IsSuperIoDetected = true, MotherboardTempC = 32.0, CpuFanRpm = 1200, Fans = [new("MB", "CPU Fan", 1200, 40, HealthState.Healthy)] }
        };
        await harness.Coordinator.ForceRefreshAsync(includeSmart: false);
        access.RefreshFromCurrentState(forceInvalidateCache: true);

        Assert.True(access.IsAdvancedModeActiveAndFunctioning);
        Assert.False(access.CanShowEnableAdvancedButton);

        access.TogglePanelFromHeaderCommand.Execute(null);
        Assert.True(access.IsOpen);
        Assert.False(access.CanShowEnableAdvancedButton); // Strictly non-promotional active status banner only
    }

    [Fact]
    public async Task BenchmarkViewModel_ReadOnlyConsentGate_DisablesStartUntilConsentedOrExistingFileSelected()
    {
        var harness = V113AuditAndUiTests.CreateTestHarness();
        var vm = harness.BenchmarkVm;

        // Seed a simulated healthy physical drive matching SelectedDriveRoot (fail-closed AUD-001 policy)
        var targetLetter = DriveBenchmarkSafetyPolicy.NormalizeDriveLetter(vm.SelectedDriveRoot);
        harness.Monitor.SnapshotToReturn = harness.Monitor.SnapshotToReturn with
        {
            StorageDrives =
            [
                new StorageDriveInfo
                {
                    DiskIndex = 1,
                    Model = "Simulated Healthy NVMe SSD",
                    MediaKind = StorageMediaKind.NvmeSsd,
                    HealthState = HealthState.Healthy,
                    SmartOverallPassed = true,
                    DriveLetters = [string.IsNullOrEmpty(targetLetter) ? "C:" : targetLetter]
                }
            ]
        };
        await harness.Coordinator.ForceRefreshAsync(includeSmart: false);
        await vm.OnActivatedAsync();

        // Default QuickSafe (Read+Write) allows starting on healthy drive
        vm.SelectedPreset = BenchmarkPreset.QuickSafe;
        Assert.False(vm.ReadOnlyMode);
        Assert.False(vm.IsReadOnlyConsentMissing);

        // Switching to Read-Only blocks Start until explicit consent or valid existing file
        vm.ReadOnlyMode = true;
        Assert.True(vm.IsReadOnlyConsentMissing);
        Assert.False(vm.CanStartBenchmark);

        // Explicit consent enables Start cleanly
        vm.AllowReadOnlyScratchConsent = true;
        Assert.False(vm.IsReadOnlyConsentMissing);
        Assert.True(vm.CanStartBenchmark);

        // Leaving Read-Only mode clears consent so next Read-Only entry requires fresh disclosure consent
        vm.ReadOnlyMode = false;
        Assert.False(vm.AllowReadOnlyScratchConsent);
    }

    [Fact]
    [Trait("Category", "PhysicalHardware")]
    public async Task PhysicalHost_CrystalDiskNativeStorageProbe_EnrichesNvmeWithPcieLinkAndCrystalHealth()
    {
        if (!OperatingSystem.IsWindows()) return;

        var smartSvc = new SmartCtlDiagnosticsService();
        var drives = await smartSvc.ProbeDrivesAsync(null, avoidWakingIdleHdds: true);
        Assert.NotEmpty(drives);

        var nvme = drives.FirstOrDefault(d => d.MediaKind == StorageMediaKind.NvmeSsd);
        Assert.NotNull(nvme);
        Assert.NotEqual(CrystalDiskHealthStatus.Unknown, nvme!.CrystalHealthStatus);
        Assert.Contains("%", nvme.CrystalHealthLabel);
        // PCIe slot speed from SlotSpeedGetter (SetupAPI DEVPKEY_PciDevice)
        Assert.Contains("PCIe", nvme.TransferModeDisplay, StringComparison.OrdinalIgnoreCase);
    }
}

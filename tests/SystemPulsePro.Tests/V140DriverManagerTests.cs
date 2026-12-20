using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using SystemPulsePro.Core.Drivers;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Drivers;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V140DriverManagerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp_v140_drv_{Guid.NewGuid():N}");

    public V140DriverManagerTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void NumericVersionComparison_AndMissingVsDisabledClassification()
    {
        Assert.True(DriverCompatibilityEvaluator.CompareNumericVersions("32.0.15.6614", "32.0.15.900") > 0);
        Assert.True(DriverCompatibilityEvaluator.CompareNumericVersions("10.0.22621.1", "10.0.22621.1") == 0);
        Assert.True(DriverCompatibilityEvaluator.CompareNumericVersions("1.2.3.4", "2.0.0.0") < 0);

        var matcher = new DriverMatchingService();
        var devices = new[]
        {
            new InstalledDriverDevice { DeviceInstanceId = "PCI\\DEV_MISSING", DeviceName = "Unknown PCI Device", HasDriverInstalled = false, ProblemCode = 28, HardwareIds = ["PCI\\VEN_10DE&DEV_1401"] },
            new InstalledDriverDevice { DeviceInstanceId = "PCI\\DEV_DISABLED", DeviceName = "Disabled Audio", HasDriverInstalled = true, DriverVersion = "1.0.0.0", IsDisabled = true, ProblemCode = 22, HardwareIds = ["HDAUDIO\\FUNC_01"] },
            new InstalledDriverDevice { DeviceInstanceId = "PCI\\DEV_PROBLEM", DeviceName = "Faulty NIC", HasDriverInstalled = true, DriverVersion = "1.0.0.0", ProblemCode = 43, ProblemDescription = "Device stopped", HardwareIds = ["PCI\\VEN_10EC&DEV_8168"] }
        };

        var (results, summary) = matcher.EvaluateInventory(devices, [], isIndexAvailable: true);
        Assert.Equal(DriverStatus.MissingDriver, results.Single(r => r.Device.DeviceInstanceId == "PCI\\DEV_MISSING").Status);
        Assert.Equal(DriverStatus.DisabledDevice, results.Single(r => r.Device.DeviceInstanceId == "PCI\\DEV_DISABLED").Status);
        Assert.Equal(DriverStatus.DriverProblem, results.Single(r => r.Device.DeviceInstanceId == "PCI\\DEV_PROBLEM").Status);
        Assert.Equal(1, summary.MissingDriversCount);
        Assert.Equal(1, summary.DisabledDevicesCount);
        Assert.Equal(1, summary.DriverProblemsCount);
    }

    [Fact]
    public void HardwareIdRanking_OemGuard_ArchitectureMismatch_AndHighRiskExclusion()
    {
        var matcher = new DriverMatchingService();
        var oemGpu = new InstalledDriverDevice
        {
            DeviceInstanceId = "PCI\\VEN_10DE&DEV_1401&SUBSYS_12341043",
            DeviceName = "OEM Graphics Card",
            DeviceClass = "Display",
            Category = DriverDeviceCategory.Graphics,
            DriverProvider = "ASUS NVIDIA",
            DriverVersion = "31.0.15.1000",
            HasDriverInstalled = true,
            IsInboxMicrosoftDriver = false,
            HardwareIds = ["PCI\\VEN_10DE&DEV_1401&SUBSYS_12341043&REV_A1", "PCI\\VEN_10DE&DEV_1401"],
            CompatibleIds = ["PCI\\CC_030000"]
        };
        var nvmeCtrl = new InstalledDriverDevice
        {
            DeviceInstanceId = "PCI\\VEN_144D&DEV_A808",
            DeviceName = "Standard NVM Express Controller",
            DeviceClass = "SCSIAdapter",
            Category = DriverDeviceCategory.StorageControllers,
            DriverProvider = "Microsoft",
            DriverVersion = "10.0.22621.1",
            HasDriverInstalled = true,
            IsInboxMicrosoftDriver = true,
            HardwareIds = ["PCI\\VEN_144D&DEV_A808"]
        };

        var index = new[]
        {
            // Generic Compatible ID driver (newer version, should trigger OEM guard -> ReviewRequired)
            new DriverIndexEntry { PackageId = "gen-gpu", DriverPackName = "DP_Video.7z", InfRelativePath = "nv_disp.inf", Provider = "Generic", Version = "32.0.15.6614", Architecture = "x64", IsSignedWhql = true, IsOemSpecific = false, CompatibleIds = ["PCI\\CC_030000"] },
            // Wrong architecture (x86) for NVMe — must be ignored
            new DriverIndexEntry { PackageId = "nvme-x86", DriverPackName = "DP_MassStorage.7z", InfRelativePath = "nvme_x86.inf", Provider = "Samsung", Version = "9.9.0.0", Architecture = "x86", IsSignedWhql = true, HardwareIds = ["PCI\\VEN_144D&DEV_A808"] },
            // Valid x64 NVMe update — must be marked HighRisk -> ReviewRequired (never bulk-selected)
            new DriverIndexEntry { PackageId = "nvme-x64", DriverPackName = "DP_MassStorage.7z", InfRelativePath = "nvme_x64.inf", Provider = "Samsung", Version = "10.0.26100.5", Architecture = "x64", IsSignedWhql = true, HardwareIds = ["PCI\\VEN_144D&DEV_A808"] }
        };

        var (results, _) = matcher.EvaluateInventory([oemGpu, nvmeCtrl], index, isIndexAvailable: true, osArchitecture: "x64");

        var gpuRes = results.Single(r => r.Device.DeviceInstanceId == oemGpu.DeviceInstanceId);
        Assert.Equal(DriverStatus.ReviewRequired, gpuRes.Status);
        Assert.False(gpuRes.IsSelectedForInstall);

        var nvmeRes = results.Single(r => r.Device.DeviceInstanceId == nvmeCtrl.DeviceInstanceId);
        Assert.True(nvmeRes.IsHighRisk);
        Assert.Equal(DriverStatus.ReviewRequired, nvmeRes.Status);
        Assert.Equal("10.0.26100.5", nvmeRes.AvailablePackage?.Version);
    }

    [Fact]
    public void ConfirmedDowngrade_RequiresLocalHistory_AndOfflineIndexNeverClaimsAllClear()
    {
        var matcher = new DriverMatchingService();
        var nic = new InstalledDriverDevice
        {
            DeviceInstanceId = "PCI\\VEN_10EC&DEV_8168",
            DeviceName = "Realtek PCIe GbE Family Controller",
            DriverProvider = "Realtek",
            DriverVersion = "10.50.0.1",
            HasDriverInstalled = true,
            HardwareIds = ["PCI\\VEN_10EC&DEV_8168"]
        };

        // 1. Offline / no index -> Unknown, never "All up to date"
        var (offlineRes, offlineSum) = matcher.EvaluateInventory([nic], [], isIndexAvailable: false);
        Assert.Equal(DriverStatus.Unknown, offlineRes[0].Status);
        Assert.False(offlineSum.IsIndexAvailable);
        Assert.Equal(1, offlineSum.UnknownUpdateStatusCount);
        Assert.Contains("unknown", offlineSum.StatusHeadline, StringComparison.OrdinalIgnoreCase);

        // 2. Ordinary newer catalog driver WITHOUT history -> RecommendedUpdate (NOT Downgraded!)
        var newerEntry = new DriverIndexEntry { PackageId = "rtk-new", DriverPackName = "DP_LAN.7z", InfRelativePath = "rt640x64.inf", Provider = "Realtek", Version = "10.68.0.1", Architecture = "x64", IsSignedWhql = true, HardwareIds = ["PCI\\VEN_10EC&DEV_8168"] };
        var (updRes, _) = matcher.EvaluateInventory([nic], [newerEntry], isIndexAvailable: true);
        Assert.Equal(DriverStatus.UpdateAvailable, updRes[0].Status);

        // 3. Local history confirms 10.65.0.1 was previously installed -> Confirmed Downgraded!
        var hist = new Dictionary<string, IReadOnlyList<DriverVersionHistoryRecord>>
        {
            [nic.DeviceInstanceId] = [new DriverVersionHistoryRecord(1, nic.DeviceInstanceId, nic.DeviceName, "Realtek", "10.65.0.1", null, "oem12.inf", DateTime.UtcNow.AddDays(-5), "LocalScan")]
        };
        var (downRes, downSum) = matcher.EvaluateInventory([nic], [newerEntry], hist, isIndexAvailable: true);
        Assert.Equal(DriverStatus.Downgraded, downRes[0].Status);
        Assert.Equal("10.65.0.1", downRes[0].ConfirmedPreviousNewerVersion);
        Assert.Equal(1, downSum.DowngradedCount);

        // 4. Older catalog version -> CurrentDriverNewer
        var olderEntry = newerEntry with { Version = "10.20.0.1" };
        var (curNewerRes, _) = matcher.EvaluateInventory([nic], [olderEntry], isIndexAvailable: true);
        Assert.Equal(DriverStatus.CurrentDriverNewer, curNewerRes[0].Status);
    }

    [Fact]
    public void SdiIndexParser_RejectsCorruptedJsonAndPathTraversal_AndParsesSdiTextDump()
    {
        var (badEntries, warn) = SdiTextIndexParser.ParseJsonIndex("{ broken json");
        Assert.Empty(badEntries);
        Assert.NotNull(warn);

        string traversalJson = """[{"PackageId":"bad","InfRelativePath":"..\\..\\Windows\\evil.inf","HardwareIds":["PCI\\VEN_10DE"]}]""";
        var (travEntries, _) = SdiTextIndexParser.ParseJsonIndex(traversalJson);
        Assert.Empty(travEntries);

        string sdiTxt = """
            ; SDI Text Index Dump
            Realtek\x64\rt640x64.inf
            Provider="Realtek"
            DriverVer=05/15/2025,10.72.515.2025
            Desc="Realtek PCIe GbE"
            PCI\VEN_10EC&DEV_8168&SUBSYS_816810EC
            """;
        var parsed = SdiTextIndexParser.ParseSdiTextDump(sdiTxt, "DP_LAN_Realtek_25050.7z");
        Assert.Single(parsed);
        Assert.Equal("10.72.515.2025", parsed[0].Version);
        Assert.Equal("Realtek", parsed[0].Provider);
        Assert.Contains("PCI\\VEN_10EC&DEV_8168&SUBSYS_816810EC", parsed[0].HardwareIds);
    }

    [Fact]
    public async Task DriverDownload_AndSignatureVerifier_EnforceApprovalSha256AndCatalogTrust()
    {
        byte[] payload = Encoding.UTF8.GetBytes("sample-driver-payload-bytes");
        string expectedSha = Convert.ToHexString(SHA256.HashData(payload));
        using var http = new HttpClient(new StubHttpHandler(payload));
        var dl = new DriverDownloadService(http);

        var entry = new DriverIndexEntry
        {
            PackageId = "pkg1",
            DownloadUrl = "https://example.invalid/dp_test.7z",
            ExpectedSha256 = expectedSha,
            RequiredDownloadBytes = payload.Length
        };

        // Without approval -> rejected
        var noApprove = await dl.DownloadOrStagePackageAsync(entry, _tempDir, userApprovedDownload: false, allowPeerToPeerOptIn: false);
        Assert.False(noApprove.Success);

        // Tampered SHA-256 -> rejected and partial file cleaned
        var tampered = await dl.DownloadOrStagePackageAsync(entry with { ExpectedSha256 = new string('0', 64) }, _tempDir, userApprovedDownload: true, allowPeerToPeerOptIn: false);
        Assert.False(tampered.Success);
        Assert.Contains("SHA-256", tampered.Message);

        // Valid SHA-256 -> succeeds
        var ok = await dl.DownloadOrStagePackageAsync(entry, _tempDir, userApprovedDownload: true, allowPeerToPeerOptIn: false);
        Assert.True(ok.Success);
        Assert.True(File.Exists(ok.StagedPath));

        // Signature verifier rejects unsigned INF without CatalogFile
        string stageDir = Path.Combine(_tempDir, "stage");
        Directory.CreateDirectory(stageDir);
        File.WriteAllText(Path.Combine(stageDir, "unsigned.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n");
        var sig = new DriverSignatureVerifier().VerifyStagedPackage(stageDir, "unsigned.inf");
        Assert.False(sig.IsValid);
    }

    [Fact]
    public async Task DriverInstallation_SimulatedUacCancel_RestartRequired_AndSqliteV3HistoryPersistence()
    {
        string dbPath = Path.Combine(_tempDir, "history.db");
        var history = new SqliteDriverHistoryService(dbPath);
        var dev = new InstalledDriverDevice { DeviceInstanceId = "PCI\\VEN_10EC&DEV_8168", DeviceName = "Test NIC", DriverProvider = "Realtek", DriverVersion = "10.50.0.1", HasDriverInstalled = true, IsInboxMicrosoftDriver = true };
        var pkg = new DriverIndexEntry { PackageId = "rtk", DriverPackName = "DP_LAN.7z", InfRelativePath = "rtk.inf", Provider = "Realtek", Version = "10.70.0.1", IsSignedWhql = true };
        var eval = new DriverEvaluationResult { Device = dev, AvailablePackage = pkg, Status = DriverStatus.RecommendedUpdate };

        var stubInv = new StubInventoryService([dev]);
        var stubSig = new StubSignatureVerifier(valid: true);
        var stubBackup = new DriverBackupService();

        // 1. UAC Cancelled (exit 1223)
        var uacCancelSvc = new DriverInstallationService(stubInv, stubSig, stubBackup, history, elevatedPnpUtilRunner: (_, _) => Task.FromResult((1223, "UAC cancelled")));
        var r1 = await uacCancelSvc.InstallDriverAsync(new DriverInstallRequest(eval, _tempDir, false, false, UserExplicitlyConfirmed: true));
        Assert.Equal(DriverInstallOutcomeState.CancelledByUser, r1.Outcome);

        // 2. Restart Required (exit 3010)
        var restartSvc = new DriverInstallationService(stubInv, stubSig, stubBackup, history, elevatedPnpUtilRunner: (_, _) => Task.FromResult((3010, "Reboot required")));
        var r2 = await restartSvc.InstallDriverAsync(new DriverInstallRequest(eval, _tempDir, false, false, UserExplicitlyConfirmed: true));
        Assert.Equal(DriverInstallOutcomeState.RestartPending, r2.Outcome);
        Assert.True(r2.RestartRequired);

        // 3. Reopen SQLite DB (simulate app restart) and verify history & ignored versions persisted
        await history.RecordDeviceVersionsAsync([dev], "UnitTest");
        await history.IgnoreVersionAsync(dev.DeviceInstanceId, "10.70.0.1");
        var historyReopened = new SqliteDriverHistoryService(dbPath);
        var installs = await historyReopened.GetInstallHistoryAsync();
        Assert.Equal(2, installs.Count);
        var ignored = await historyReopened.GetIgnoredKeysAsync();
        Assert.Contains($"{dev.DeviceInstanceId}::10.70.0.1", ignored);
    }

    [Fact]
    public void V140Localization_DriverManagerKeysHaveFullEnglishAndBengaliParity()
    {
        var en = LocalizationCatalog.GetStrings(LocalizationCatalog.EnglishCode);
        var bn = LocalizationCatalog.GetStrings(LocalizationCatalog.BengaliCode);

        var drvKeys = en.Keys.Where(k => k.StartsWith("Drivers.", StringComparison.Ordinal) || k is "Nav.DriverManager" or "Page.driver-manager.Title" or "Page.driver-manager.Subtitle").ToList();
        Assert.True(drvKeys.Count >= 22);
        foreach (var k in drvKeys)
        {
            Assert.True(bn.ContainsKey(k), $"Missing Bengali key: {k}");
            Assert.False(string.IsNullOrWhiteSpace(bn[k]), $"Empty Bengali value for: {k}");
        }
    }

    [Fact]
    public void FalsePositiveMissingDriver_HealthyBluetoothSppBusNode_NotFlaggedMissing()
    {
        var matcher = new DriverMatchingService();
        var sppNode = new InstalledDriverDevice
        {
            DeviceInstanceId = @"BTHENUM\{df21fe2c-2515-4fdb-8886-f12c4d67927c}_LOCALMFG&000a",
            DeviceName = "SPP",
            HasDriverInstalled = false,
            IsStatusOk = true,
            ProblemCode = 0,
            HardwareIds = [@"BTHENUM\{df21fe2c-2515-4fdb-8886-f12c4d67927c}_LOCALMFG&000a"]
        };

        var (results, summary) = matcher.EvaluateInventory([sppNode], [], isIndexAvailable: false);
        Assert.NotEqual(DriverStatus.MissingDriver, results[0].Status);
        Assert.Equal(0, summary.MissingDriversCount);
    }

    [Fact]
    public void SdiTorrentCatalogParser_AndSdiBinaryHeaderValidator_VerifyRealFormats()
    {
        // Verify official SDI_Update.torrent path layout ("Index/SDI/DP_*.bin") as well as "indexes/" layout
        string bencode = "d8:announce24:https://sdi-tool.org/ann4:infod5:filesl" +
            "d6:lengthi2048e4:pathl5:Index3:SDI16:DP_LAN_26111.binee" +
            "d6:lengthi1024e4:pathl7:indexes3:SDI16:DP_USB_26111.binee" +
            "d6:lengthi1048576e4:pathl7:drivers15:DP_LAN_26111.7zee" +
            "d6:lengthi500000e4:pathl17:SDI_x64_R2611.exeee4:name3:SDIee";

        var (cat, err) = SdiTorrentCatalogParser.ParseTorrentBytes(Encoding.ASCII.GetBytes(bencode));
        Assert.Null(err);
        Assert.NotNull(cat);
        Assert.Equal("SDI_x64_R2611", cat!.RevisionLabel);
        Assert.Equal(2, cat.IndexFileCount);
        Assert.Equal(3072, cat.TotalIndexBytes);
        Assert.Equal(1, cat.DriverPackCount);
        Assert.Equal(1048576, cat.TotalDriverPackBytes);
        Assert.Equal(40, cat.InfoHashHex.Length);

        // Corrupted torrent rejected
        var (badCat, badErr) = SdiTorrentCatalogParser.ParseTorrentBytes(Encoding.ASCII.GetBytes("not-a-torrent"));
        Assert.Null(badCat);
        Assert.NotNull(badErr);

        // Valid SDW v0x205 LZMA86 binary header
        byte[] validBin = new byte[32];
        validBin[0] = (byte)'S'; validBin[1] = (byte)'D'; validBin[2] = (byte)'W';
        BitConverter.GetBytes(0x205).CopyTo(validBin, 3);
        validBin[7] = 1; // LZMA86 filter flag
        BitConverter.GetBytes((ulong)65536).CopyTo(validBin, 13);
        var hdr = SdiBinaryIndexReader.InspectBinaryHeader(validBin);
        Assert.True(hdr.IsValid);
        Assert.Equal(0x205, hdr.FormatVersion);
        Assert.True(hdr.IsLzma86Compressed);
        Assert.Equal(65536UL, hdr.UnpackedSizeBytes);

        // Invalid magic rejected
        validBin[0] = (byte)'X';
        Assert.False(SdiBinaryIndexReader.InspectBinaryHeader(validBin).IsValid);
    }

    [Fact]
    public async Task DriverSignatureVerifier_RejectsMissingReferencedBinary_AndRollbackDetectsStagedVsActive()
    {
        string stageDir = Path.Combine(_tempDir, "pkg_missing_sys");
        Directory.CreateDirectory(stageDir);
        File.WriteAllText(Path.Combine(stageDir, "drv.inf"), "[Version]\r\nCatalogFile=drv.cat\r\n[SourceDisksFiles]\r\nmissing_driver.sys=1\r\n");
        File.WriteAllBytes(Path.Combine(stageDir, "drv.cat"), Encoding.Unicode.GetBytes("drv.inf"));

        var sig = new DriverSignatureVerifier().VerifyStagedPackage(stageDir, "drv.inf");
        Assert.False(sig.IsValid);
        Assert.Contains("missing_driver.sys", sig.Summary);

        // Rollback re-enumeration: if Windows kept newer version 2.0.0.0 active after staging 1.0.0.0 -> Staged (NOT Active!)
        string bkpDir = Path.Combine(_tempDir, "bkp_1");
        Directory.CreateDirectory(bkpDir);
        File.WriteAllText(Path.Combine(bkpDir, "old.inf"), "[Version]\r\n");
        string sha = DriverBackupService.ComputeDirectorySha256(bkpDir, out long sz);
        var bkp = new DriverBackupRecord { BackupId = "BKP1", DeviceInstanceId = "PCI\\DEV1", DeviceName = "Test Dev", Version = "1.0.0.0", BackupDirectory = bkpDir, ManifestSha256 = sha, SizeBytes = sz, IsRestorable = true };

        var liveStillNewer = new InstalledDriverDevice { DeviceInstanceId = "PCI\\DEV1", DeviceName = "Test Dev", DriverVersion = "2.0.0.0", HasDriverInstalled = true };
        var history = new SqliteDriverHistoryService(Path.Combine(_tempDir, "rb.db"));
        var svc = new DriverInstallationService(
            new StubInventoryService([liveStillNewer]),
            new StubSignatureVerifier(true),
            new DriverBackupService(),
            history,
            elevatedPnpUtilRunner: (_, _) => Task.FromResult((0, "OK")));

        var rbResult = await svc.RestoreBackupAsync(bkp, userExplicitlyConfirmed: true);
        Assert.Equal(DriverInstallOutcomeState.Staged, rbResult.Outcome);
        Assert.Contains("2.0.0.0", rbResult.Details);
    }

    private sealed class StubHttpHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private sealed class StubInventoryService(IReadOnlyList<InstalledDriverDevice> devices) : IDriverInventoryService
    {
        public Task<IReadOnlyList<InstalledDriverDevice>> EnumerateDevicesAsync(bool includeHiddenDevices = false, CancellationToken cancellationToken = default)
            => Task.FromResult(devices);
    }

    private sealed class StubSignatureVerifier(bool valid) : IDriverSignatureVerifier
    {
        public DriverSignatureVerificationResult VerifyStagedPackage(string stagedDirectory, string infRelativePath)
            => new(valid, valid, valid, valid ? "Trusted Test Signer" : "Untrusted", valid ? "OK" : "Invalid");
    }
}

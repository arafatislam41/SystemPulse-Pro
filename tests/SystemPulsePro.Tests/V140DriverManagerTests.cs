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

    [Fact]
    public async Task MonoTorrentSdiDownloadService_SelectivePlanning_BoundaryPieces_AndConsentGate()
    {
        // Build a valid minimal multi-file bencoded torrent with piece length 16384 and 20-byte SHA1 piece hashes
        int pieceLen = 16384;
        long idxLen = 10000;
        long packLen = 30000;
        long exeLen = 5000;
        long totalLen = idxLen + packLen + exeLen;
        int pieceCount = (int)((totalLen + pieceLen - 1) / pieceLen);
        byte[] fakePieces = new byte[pieceCount * 20];

        using var ms = new MemoryStream();
        void WriteAscii(string s) { byte[] b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }
        WriteAscii("d8:announce24:https://sdi-tool.org/ann4:infod5:filesl");
        WriteAscii($"d6:lengthi{idxLen}e4:pathl5:Index3:SDI16:DP_LAN_26111.binee");
        WriteAscii($"d6:lengthi{packLen}e4:pathl7:drivers15:DP_LAN_26111.7zee");
        WriteAscii($"d6:lengthi{exeLen}e4:pathl17:SDI_x64_R2611.exeeee");
        WriteAscii($"4:name3:SDI12:piece lengthi{pieceLen}e6:pieces{fakePieces.Length}:");
        ms.Write(fakePieces, 0, fakePieces.Length);
        WriteAscii("ee");
        byte[] torrentBytes = ms.ToArray();

        var mtSvc = new MonoTorrentSdiDownloadService();
        var plan = mtSvc.PlanSelectiveDownload(torrentBytes, SdiDriverIndexProvider.IsIndexBinaryPath);

        Assert.Equal("SDI_x64_R2611", plan.RevisionLabel);
        Assert.Equal(1, plan.SelectedFileCount);
        Assert.Equal(2, plan.ExcludedFileCount);
        Assert.Equal(idxLen, plan.SelectedPayloadBytes);
        Assert.Equal(1, plan.SelectedPieceCount);
        Assert.True(plan.EstimatedWireBytesWithBoundaryPieces >= plan.SelectedPayloadBytes);
        Assert.Equal(pieceLen - idxLen, plan.BoundaryOverheadBytes);

        // Must refuse immediately without explicit P2P consent
        var denied = await mtSvc.DownloadSelectedFilesAsync(
            torrentBytes,
            Path.Combine(_tempDir, "mt_denied"),
            SdiDriverIndexProvider.IsIndexBinaryPath,
            new SdiTorrentDownloadOptions(UserExplicitlyConsentedP2p: false));
        Assert.False(denied.Succeeded);
        Assert.Contains("consent", denied.Summary, StringComparison.OrdinalIgnoreCase);

        // Verify lazy initialization: SdiDriverIndexProvider must NOT initialize torrent engine on construction
        var provider = new SdiDriverIndexProvider(Path.Combine(_tempDir, "lazy_cache"));
        Assert.False(provider.IsTorrentEngineInitialized);
    }

    [Fact]
    public void SdiBinaryIndexReader_FullNativeSdwV205Lzma86Decode_Matching_AndSecurityGuards()
    {
        byte[] validSdw = BuildSyntheticSdwV205Lzma86Binary(
            infDir: "Display\\NVIDIA",
            infFile: "nv_disp.inf",
            provider: "NVIDIA",
            catAmd64: "nv_disp.cat",
            desc: "NVIDIA GeForce GTX 960",
            sections: "NTamd64.10.0",
            primaryHwid: "PCI\\VEN_10DE&DEV_1401&SUBSYS_32051462",
            compatHwid: "PCI\\VEN_10DE&DEV_1401",
            year: 2026, month: 4, day: 15, v1: 32, v2: 0, v3: 15, v4: 8253);

        var decoded = SdiBinaryIndexReader.DecodeBinaryIndex(validSdw, "DP_Video_nVIDIA-NT_26111.7z", knownDriverPackBytes: 987654321);
        Assert.True(decoded.Succeeded, decoded.ErrorMessage);
        Assert.Equal(SdiBinaryIndexReader.SupportedVersion205, decoded.FormatVersion);
        Assert.Single(decoded.Entries);

        var entry = decoded.Entries[0];
        Assert.Equal("DP_Video_nVIDIA-NT_26111.7z", entry.DriverPackName);
        Assert.Equal("Display\\NVIDIA\\nv_disp.inf", entry.InfRelativePath);
        Assert.Equal("nv_disp.cat", entry.CatalogFileName);
        Assert.Equal("NVIDIA", entry.Provider);
        Assert.Equal("NVIDIA GeForce GTX 960", entry.DeviceDescription);
        Assert.Equal("32.0.15.8253", entry.Version);
        Assert.Equal(new DateTime(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc), entry.ReleaseDateUtc);
        Assert.Equal("x64", entry.Architecture);
        Assert.Equal(10, entry.MinWindowsMajor);
        Assert.True(entry.IsSignedWhql);
        Assert.Equal(987654321, entry.FullDriverPackBytes);
        Assert.Contains("PCI\\VEN_10DE&DEV_1401&SUBSYS_32051462", entry.HardwareIds);
        Assert.Contains("PCI\\VEN_10DE&DEV_1401", entry.CompatibleIds);

        // End-to-end matching against a simulated GTX 960 running an older driver
        var matcher = new DriverMatchingService();
        var olderDevice = new InstalledDriverDevice
        {
            DeviceInstanceId = "PCI\\VEN_10DE&DEV_1401&SUBSYS_32051462&REV_A1\\4&1234",
            DeviceName = "NVIDIA GeForce GTX 960",
            Manufacturer = "NVIDIA",
            DriverProvider = "NVIDIA",
            DriverVersion = "31.0.15.3623",
            Category = DriverDeviceCategory.Graphics,
            HasDriverInstalled = true,
            IsStatusOk = true,
            Architecture = "x64",
            HardwareIds = ["PCI\\VEN_10DE&DEV_1401&SUBSYS_32051462", "PCI\\VEN_10DE&DEV_1401"]
        };
        var (results, _) = matcher.EvaluateInventory([olderDevice], decoded.Entries, isIndexAvailable: true);
        Assert.Single(results);
        Assert.Equal(DriverStatus.RecommendedUpdate, results[0].Status);
        Assert.True(results[0].MatchTier >= DriverMatchTier.HardwareIdSubsystem);

        // Security guard 1: Decompression bomb (>128 MiB declared unpack size) rejected before allocation
        byte[] bomb = (byte[])validSdw.Clone();
        BitConverter.GetBytes(512UL * 1024UL * 1024UL).CopyTo(bomb, 13);
        var bombRes = SdiBinaryIndexReader.DecodeBinaryIndex(bomb, "DP_Bomb.7z");
        Assert.False(bombRes.Succeeded);
        Assert.Contains("safety limit", bombRes.ErrorMessage ?? "", StringComparison.OrdinalIgnoreCase);

        // Security guard 2: Truncated LZMA86 stream rejected cleanly
        byte[] truncated = validSdw[..Math.Min(validSdw.Length - 4, 28)];
        Assert.False(SdiBinaryIndexReader.DecodeBinaryIndex(truncated, "DP_Trunc.7z").Succeeded);

        // Security guard 3: Unsupported version rejected cleanly
        byte[] badVer = (byte[])validSdw.Clone();
        BitConverter.GetBytes(0x999).CopyTo(badVer, 3);
        Assert.False(SdiBinaryIndexReader.DecodeBinaryIndex(badVer, "DP_BadVer.7z").Succeeded);

        // Security guard 4: Cancellation respected
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SdiBinaryIndexReader.DecodeBinaryIndex(validSdw, "DP_Cancel.7z", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task SdiDriverIndexProvider_DecodesNativeLocalBin_AndPreservesDatabaseOnFailedRefresh()
    {
        string cacheRoot = Path.Combine(_tempDir, "sdi_native_cache");
        string indexDir = Path.Combine(cacheRoot, "indexes", "SDI");
        Directory.CreateDirectory(indexDir);

        byte[] validSdw = BuildSyntheticSdwV205Lzma86Binary(
            infDir: "LAN\\Realtek",
            infFile: "rt640x64.inf",
            provider: "Realtek",
            catAmd64: "rt640x64.cat",
            desc: "Realtek PCIe GbE Family Controller",
            sections: "NTamd64.10.0",
            primaryHwid: "PCI\\VEN_10EC&DEV_8168",
            compatHwid: "PCI\\VEN_10EC&CC_0200",
            year: 2026, month: 3, day: 10, v1: 10, v2: 72, v3: 310, v4: 2026);
        await File.WriteAllBytesAsync(Path.Combine(indexDir, "DP_LAN_Realtek-NT_26111.bin"), validSdw);
        await File.WriteAllBytesAsync(Path.Combine(cacheRoot, "SDI_Update.torrent"), Encoding.ASCII.GetBytes("invalid-cached"));

        var failingTorrentSvc = new StubFailingTorrentService();
        var provider = new SdiDriverIndexProvider(
            cacheRoot: cacheRoot,
            httpClient: new HttpClient(new StubFailingHttpHandler()),
            torrentServiceFactory: () => failingTorrentSvc);

        // Native .bin decoding works offline without any JSON or TXT conversion
        var loaded = await provider.LoadEntriesAsync();
        Assert.Single(loaded);
        Assert.Equal("Realtek PCIe GbE Family Controller", loaded[0].DeviceDescription);
        Assert.Equal("10.72.310.2026", loaded[0].Version);

        // Failed P2P refresh must preserve the existing working local database
        var metaAfterFail = await provider.RefreshIndexAsync(allowPeerToPeerOptIn: true);
        Assert.True(metaAfterFail.IsAvailable);
        Assert.Equal(1, metaAfterFail.EntryCount);
    }

    [Fact]
    public void SdiBinaryIndexReader_Version0x206_StreamingFilter_AndOlderDateGuard()
    {
        // Build a genuine SDW v0x206 binary with 148-byte data_inffile_t (fields[13] + cats[13] + Version at +112)
        byte[] sdw206 = BuildSyntheticSdwBinary(
            formatVersion: SdiBinaryIndexReader.SupportedVersion206,
            infDir: "Realtek\\FORCED\\10x64",
            infFile: "HDXASUS.inf",
            provider: "Realtek",
            catAmd64: "HDXASUS.cat",
            desc: "Realtek High Definition Audio",
            sections: "NTamd64.10.0",
            primaryHwid: "HDAUDIO\\FUNC_01&VEN_10EC&DEV_0897&SUBSYS_104387FB",
            compatHwid: "HDAUDIO\\FUNC_01&VEN_10EC&DEV_0897",
            year: 2026, month: 10, day: 13, v1: 6, v2: 0, v3: 10057, v4: 1);

        var decoded = SdiBinaryIndexReader.DecodeBinaryIndex(sdw206, "DP_Sounds_Realtek_DCH_26111.7z");
        Assert.True(decoded.Succeeded, decoded.ErrorMessage);
        Assert.Equal(SdiBinaryIndexReader.SupportedVersion206, decoded.FormatVersion);
        Assert.Single(decoded.Entries);
        Assert.Equal("6.0.10057.1", decoded.Entries[0].Version);
        Assert.Equal(new DateTime(2026, 10, 13, 0, 0, 0, DateTimeKind.Utc), decoded.Entries[0].ReleaseDateUtc);

        // Streaming HWID filter: unrelated HWID set returns 0 materialized entries without error
        var unrelated = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PCI\\VEN_8086&DEV_0000" };
        var filteredEmpty = SdiBinaryIndexReader.DecodeBinaryIndex(sdw206, "DP_Sounds_Realtek_DCH_26111.7z", targetHwidFilter: unrelated);
        Assert.True(filteredEmpty.Succeeded);
        Assert.Empty(filteredEmpty.Entries);

        // Older-date guard: higher version number with older release date must require manual review (not auto-recommend)
        var matcher = new DriverMatchingService();
        var voiceClarity = new InstalledDriverDevice
        {
            DeviceInstanceId = "SWC\\VEN_MSFT&AUDIO_EFFECTPACK_VOICECLARITY\\1",
            DeviceName = "Voice Clarity",
            DriverProvider = "Microsoft",
            DriverVersion = "1.0.4.55794",
            DriverDateUtc = new DateTime(2026, 10, 16, 0, 0, 0, DateTimeKind.Utc),
            HasDriverInstalled = true,
            IsStatusOk = true,
            HardwareIds = ["SWC\\VEN_MSFT&AUDIO_EFFECTPACK_VOICECLARITY"]
        };
        var olderDatedCandidate = new DriverIndexEntry
        {
            PackageId = "vc-old",
            DriverPackName = "DP_Sound_Others_26111.7z",
            Provider = "Microsoft",
            Version = "10.0.26100.6700",
            ReleaseDateUtc = new DateTime(2025, 11, 12, 0, 0, 0, DateTimeKind.Utc),
            Architecture = "x64",
            IsSignedWhql = true,
            HardwareIds = ["SWC\\VEN_MSFT&AUDIO_EFFECTPACK_VOICECLARITY"]
        };
        var (res, _) = matcher.EvaluateInventory([voiceClarity], [olderDatedCandidate], isIndexAvailable: true);
        Assert.Single(res);
        Assert.Equal(DriverStatus.ReviewRequired, res[0].Status);
        Assert.Contains("older release date", res[0].RecommendationReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SdiDriverIndexProvider_LoadsBundledOfflineDatabase_AndSkipsRedundantP2pWhenUpToDate()
    {
        string userCache = Path.Combine(_tempDir, "empty_user_cache");
        string bundledDir = Path.Combine(_tempDir, "bundled_offline_db");
        Directory.CreateDirectory(bundledDir);

        // Build a matching bencoded torrent so we know its exact InfoHash
        string bencode = "d8:announce24:https://sdi-tool.org/ann4:infod5:filesl" +
            "d6:lengthi2048e4:pathl5:Index3:SDI16:DP_LAN_26111.binee" +
            "d6:lengthi1048576e4:pathl7:drivers15:DP_LAN_26111.7zee" +
            "d6:lengthi500000e4:pathl17:SDI_x64_R2611.exeee4:name3:SDIee";
        byte[] torrentBytes = Encoding.ASCII.GetBytes(bencode);
        var (parsedCat, _) = SdiTorrentCatalogParser.ParseTorrentBytes(torrentBytes);
        Assert.NotNull(parsedCat);

        // Place genuine SDW v0x206 .bin + index_manifest.json + SDI_Update.torrent in bundledDir
        byte[] sdw206 = BuildSyntheticSdwBinary(
            formatVersion: SdiBinaryIndexReader.SupportedVersion206,
            infDir: "Realtek\\LAN",
            infFile: "rt68cx21x64.inf",
            provider: "Realtek",
            catAmd64: "rt68cx21x64.cat",
            desc: "Realtek PCIe GbE Family Controller",
            sections: "NTamd64.10.0",
            primaryHwid: "PCI\\VEN_10EC&DEV_8168&SUBSYS_86771043&REV_15",
            compatHwid: "PCI\\VEN_10EC&DEV_8168",
            year: 2026, month: 6, day: 3, v1: 1168, v2: 31, v3: 50, v4: 603);
        await File.WriteAllBytesAsync(Path.Combine(bundledDir, "DP_LAN_26111.bin"), sdw206);
        await File.WriteAllBytesAsync(Path.Combine(bundledDir, "SDI_Update.torrent"), torrentBytes);
        await File.WriteAllTextAsync(
            Path.Combine(bundledDir, "index_manifest.json"),
            System.Text.Json.JsonSerializer.Serialize(new SdiIndexManifest(
                parsedCat!.RevisionLabel, parsedCat.InfoHashHex, 1, DateTime.UtcNow, IsBundled: true)));

        var provider = new SdiDriverIndexProvider(
            cacheRoot: userCache,
            httpClient: new HttpClient(new StubHttpHandler(torrentBytes)),
            torrentServiceFactory: () => new StubFailingTorrentService(),
            bundledIndexDirectory: bundledDir);

        // 1. Metadata immediately reports bundled offline database available without user cache or P2P
        var meta = await provider.GetMetadataAsync();
        Assert.True(meta.IsAvailable);
        Assert.Equal("SDI_x64_R2611", meta.IndexVersion);
        Assert.Contains("Built-in offline SDI database", meta.StatusMessage);

        // 2. Streaming offline decode works immediately from bundled DB and enriches pack size from offline torrent
        var entries = await provider.LoadEntriesForHwidsAsync(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PCI\\VEN_10EC&DEV_8168&SUBSYS_86771043&REV_15" });
        Assert.Single(entries);
        Assert.Equal("1168.31.50.603", entries[0].Version);
        Assert.Equal(1048576, entries[0].FullDriverPackBytes);

        // 3. Direct automatic update check detects InfoHash match -> skips P2P completely!
        var (updateAvail, _, msg) = await provider.CheckForIndexUpdateAsync();
        Assert.False(updateAvail);
        Assert.Contains("up to date", msg, StringComparison.OrdinalIgnoreCase);

        var refreshMeta = await provider.RefreshIndexAsync(allowPeerToPeerOptIn: true);
        Assert.True(refreshMeta.IsAvailable);
        Assert.Contains("No P2P download needed", refreshMeta.StatusMessage);
        Assert.False(provider.IsTorrentEngineInitialized);
    }

    [Fact]
    public void DriverDisplayFormatting_HumanLabels_IecUnits_AndThreeStageSignature()
    {
        Assert.Equal("Recommended", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.RecommendedUpdate));
        Assert.Equal("Available", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.UpdateAvailable));
        Assert.Equal("Review Required", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.ReviewRequired));
        Assert.Equal("Newer Installed", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.CurrentDriverNewer));
        Assert.Equal("Missing", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.MissingDriver));
        Assert.Equal("Restart Required", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.RestartRequired));
        Assert.Equal("Blocked", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.Incompatible));
        Assert.Equal("No Match", DriverDisplayFormatting.FormatStatusLabel(DriverStatus.Unknown));

        Assert.Equal("1.50 GiB", DriverDisplayFormatting.FormatIecBytes((long)(1.5 * 1024 * 1024 * 1024)));
        Assert.Equal("3.17 MiB/s", DriverDisplayFormatting.FormatIecSpeed((long)(3.17 * 1024 * 1024)));

        // Three-stage signature progression: pending -> verified -> blocked
        Assert.Equal("Signature verification pending", DriverDisplayFormatting.FormatDownloadedPackageVerification(null));
        var okSig = new DriverSignatureVerificationResult(true, true, true, "Realtek Semiconductor Corp.", "Verified");
        Assert.Contains("Verified Publisher (Realtek Semiconductor Corp.)", DriverDisplayFormatting.FormatDownloadedPackageVerification(okSig));
        var badSig = new DriverSignatureVerificationResult(false, false, false, "Untrusted", "Missing binary");
        Assert.StartsWith("Blocked — Signature verification failed", DriverDisplayFormatting.FormatDownloadedPackageVerification(badSig));
    }

    [Fact]
    public void DriverPackDeduplicator_DeduplicatesSharedPacks_ReusesCached_AndChecksDiskSpace()
    {
        string packCache = Path.Combine(_tempDir, "pack_dedup_cache");
        Directory.CreateDirectory(packCache);

        // Pre-cache DP_LAN_Realtek-NT_26111.7z with exact expected size AND valid 7z magic header (37 7A BC AF 27 1C)
        string cachedLan = Path.Combine(packCache, "DP_LAN_Realtek-NT_26111.7z");
        byte[] validHeaderBytes = new byte[2048];
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }.CopyTo(validHeaderBytes, 0);
        File.WriteAllBytes(cachedLan, validHeaderBytes);

        // Preallocated zero-filled sparse file must NOT be treated as cached!
        string sparseChipset = Path.Combine(packCache, "DP_Chipset_26111.7z");
        File.WriteAllBytes(sparseChipset, new byte[64]);

        DriverEvaluationResult MakeItem(string name, string pack, long sz, DriverStatus st, DriverDeviceCategory cat = DriverDeviceCategory.Chipset, bool highRisk = false) => new()
        {
            Device = new InstalledDriverDevice { DeviceName = name, Category = cat },
            Status = st,
            IsHighRisk = highRisk,
            AvailablePackage = new DriverIndexEntry { DriverPackName = pack, FullDriverPackBytes = sz, RequiredDownloadBytes = sz }
        };

        // 7 manually selected drivers across 5 unique packs (AMD PSP, SMBUS, GPIO share DP_Chipset)
        var selected = new[]
        {
            MakeItem("Realtek LAN", "DP_LAN_Realtek-NT_26111.7z", 2048, DriverStatus.RecommendedUpdate, DriverDeviceCategory.Network),
            MakeItem("Realtek Audio", "DP_Sounds_Realtek_DCH_26111.7z", 10_000_000, DriverStatus.RecommendedUpdate, DriverDeviceCategory.Audio),
            MakeItem("AMD GPIO", "DP_Chipset_26111.7z", 500_000_000, DriverStatus.UpdateAvailable),
            MakeItem("AMD PSP", "DP_Chipset_26111.7z", 500_000_000, DriverStatus.ReviewRequired, highRisk: true),
            MakeItem("AMD SMBUS", "DP_Chipset_26111.7z", 500_000_000, DriverStatus.ReviewRequired, highRisk: true),
            MakeItem("NVIDIA GTX 960", "DP_Video_nVIDIA_Legacy-DCH_26093.7z", 1_000_000_000, DriverStatus.ReviewRequired, DriverDeviceCategory.Graphics),
            MakeItem("NVIDIA HD Audio", "DP_Sounds_HDMI_26104.7z", 12_000_000, DriverStatus.ReviewRequired, DriverDeviceCategory.Audio)
        };

        var plan = DriverPackDeduplicator.BuildBatchPlan(selected, "SDI_x64_R2611", packCache, availableDiskBytesOverride: 50L * 1024 * 1024 * 1024);
        Assert.Equal(7, plan.SelectedDriverCount);
        Assert.Equal(5, plan.UniquePackageCount);
        Assert.Equal(1, plan.CachedPackageCount);
        Assert.Equal(10_000_000L + 500_000_000L + 1_000_000_000L + 12_000_000L, plan.TotalUniqueDownloadBytes);
        Assert.True(plan.HasSufficientDiskSpace);
        Assert.True(plan.IncludesDisplayDriver);
        Assert.True(plan.IncludesNetworkDriver);
        Assert.True(plan.IncludesManualReviewDrivers);
        Assert.True(plan.IncludesHighRiskDrivers);

        // Insufficient disk space blocked cleanly
        var lowDiskPlan = DriverPackDeduplicator.BuildBatchPlan(selected, "SDI_x64_R2611", packCache, availableDiskBytesOverride: 100L * 1024 * 1024);
        Assert.False(lowDiskPlan.HasSufficientDiskSpace);
    }

    [Fact]
    public void DriverMatchingService_SeparatesRecommendedOptionalAndManualReview_AndExcludesReviewFromBulkSelect()
    {
        var matcher = new DriverMatchingService();
        var devices = new[]
        {
            new InstalledDriverDevice { DeviceInstanceId = "DEV1", DeviceName = "NIC", DriverProvider = "Realtek", DriverVersion = "1.0.0.0", HasDriverInstalled = true, IsStatusOk = true, HardwareIds = ["PCI\\VEN_10EC&DEV_8168&SUBSYS_86771043"] },
            new InstalledDriverDevice { DeviceInstanceId = "DEV2", DeviceName = "GPIO", DriverProvider = "AMD", DriverVersion = "2.2.0.136", HasDriverInstalled = true, IsStatusOk = true, HardwareIds = ["ACPI\\AMDI0030"] },
            new InstalledDriverDevice { DeviceInstanceId = "DEV3", DeviceName = "PSP", DeviceClass = "SecurityDevices", Category = DriverDeviceCategory.Chipset, DriverProvider = "AMD", DriverVersion = "5.44.0.0", DriverDateUtc = new DateTime(2026, 3, 16, 0, 0, 0, DateTimeKind.Utc), HasDriverInstalled = true, IsStatusOk = true, HardwareIds = ["PCI\\VEN_1022&DEV_15DF"] }
        };
        var entries = new[]
        {
            new DriverIndexEntry { PackageId = "p1", DriverPackName = "DP_LAN.7z", Provider = "Realtek", Version = "2.0.0.0", IsSignedWhql = true, HardwareIds = ["PCI\\VEN_10EC&DEV_8168&SUBSYS_86771043"] },
            new DriverIndexEntry { PackageId = "p2", DriverPackName = "DP_Chipset.7z", Provider = "AMD", Version = "2.2.0.137", IsSignedWhql = true, HardwareIds = ["ACPI\\AMDI0030"] },
            new DriverIndexEntry { PackageId = "p3", DriverPackName = "DP_Chipset.7z", Provider = "AMD", Version = "6.0.0.3", ReleaseDateUtc = new DateTime(2025, 9, 8, 0, 0, 0, DateTimeKind.Utc), IsSignedWhql = true, HardwareIds = ["PCI\\VEN_1022&DEV_15DF"] }
        };

        var (results, summary) = matcher.EvaluateInventory(devices, entries, isIndexAvailable: true);
        Assert.Equal(1, summary.RecommendedUpdatesCount);
        Assert.Equal(1, summary.OptionalUpdatesCount);
        Assert.Equal(1, summary.ManualReviewCount);
        Assert.Equal(2, summary.UpdatesAvailableCount); // Excludes ManualReview!
        Assert.Equal("1 Recommended · 1 Optional · 0 Missing", summary.CompactDashboardSummary);

        var psp = results.Single(r => r.Device.DeviceInstanceId == "DEV3");
        Assert.Equal(DriverStatus.ReviewRequired, psp.Status);
        Assert.False(psp.IsEligibleForBulkSelect);
        Assert.Contains("Pending download", psp.CompatibilityDetails);
    }

    [Fact]
    public async Task DriverInstallationService_ResolvesStrippedInfPath_RejectsSparse7z_AndHandlesPnpUtil259()
    {
        // 1. Preallocated zero-filled sparse file of exact expected size must be rejected by IsValidSevenZipArchiveFile & deduplicator
        string sparseDir = Path.Combine(_tempDir, "sparse_check");
        Directory.CreateDirectory(sparseDir);
        string sparsePack = Path.Combine(sparseDir, "DP_Sparse_26111.7z");
        File.WriteAllBytes(sparsePack, new byte[4096]);
        Assert.False(SdiDriverIndexProvider.IsValidSevenZipArchiveFile(sparsePack));

        var sparseEval = new DriverEvaluationResult
        {
            Device = new InstalledDriverDevice { DeviceName = "Test NIC" },
            Status = DriverStatus.RecommendedUpdate,
            AvailablePackage = new DriverIndexEntry { DriverPackName = "DP_Sparse_26111.7z", FullDriverPackBytes = 4096, RequiredDownloadBytes = 4096 }
        };
        var plan = DriverPackDeduplicator.BuildBatchPlan([sparseEval], "SDI_x64_R2611", sparseDir);
        Assert.Equal(0, plan.CachedPackageCount);
        Assert.Equal(4096, plan.TotalUniqueDownloadBytes);

        // 2. Stripped-prefix INF path in staging dir (as produced by ExtractSelectiveInfPackage) resolves cleanly for pnputil,
        //    and pnputil exit code 259 (ERROR_NO_MORE_ITEMS) maps to Staged when Windows retains existing driver version
        string stagedDir = Path.Combine(_tempDir, "staged_flat");
        Directory.CreateDirectory(stagedDir);
        File.WriteAllText(Path.Combine(stagedDir, "rt68cx21x64.inf"), "[Version]\r\n");

        var dev = new InstalledDriverDevice { DeviceInstanceId = "PCI\\VEN_10EC&DEV_8168", DeviceName = "Realtek LAN", DriverVersion = "1168.29.50.202", HasDriverInstalled = true, IsInboxMicrosoftDriver = true };
        var eval = new DriverEvaluationResult
        {
            Device = dev,
            Status = DriverStatus.RecommendedUpdate,
            AvailablePackage = new DriverIndexEntry
            {
                DriverPackName = "DP_LAN_Realtek-NT_26111.7z",
                InfRelativePath = @"Realtek\matchver\FORCED\11x64\22000\rt68cx21x64.inf",
                Version = "1168.31.50.603"
            }
        };

        string? capturedArgs = null;
        var hist = new SqliteDriverHistoryService(Path.Combine(_tempDir, "inst259.db"));
        var svc = new DriverInstallationService(
            new StubInventoryService([dev]),
            new StubSignatureVerifier(true),
            new DriverBackupService(),
            hist,
            elevatedPnpUtilRunner: (args, _) => { capturedArgs = args; return Task.FromResult((259, "No matching devices needed update")); });

        var rec = await svc.InstallDriverAsync(new DriverInstallRequest(eval, stagedDir, CreateBackup: false, CreateRestorePoint: false, UserExplicitlyConfirmed: true, HighRiskExplicitlyConfirmed: false));
        Assert.NotNull(capturedArgs);
        Assert.Contains(Path.Combine(stagedDir, "rt68cx21x64.inf"), capturedArgs!, StringComparison.OrdinalIgnoreCase);
        // Microsoft pnputil exit 259 must NOT automatically mean Staged: since active version remained 1168.29.50.202, outcome is Skipped!
        Assert.Equal(DriverInstallOutcomeState.Skipped, rec.Outcome);

        // When active version ALREADY equals target version and pnputil returns 259 -> AlreadyCurrent!
        var alreadyDev = dev with { DriverVersion = "1168.31.50.603" };
        var svc2 = new DriverInstallationService(
            new StubInventoryService([alreadyDev]),
            new StubSignatureVerifier(true),
            new DriverBackupService(),
            hist,
            elevatedPnpUtilRunner: (_, _) => Task.FromResult((259, "Already current")));
        var rec2 = await svc2.InstallDriverAsync(new DriverInstallRequest(eval with { Device = alreadyDev }, stagedDir, CreateBackup: false, CreateRestorePoint: false, UserExplicitlyConfirmed: true, HighRiskExplicitlyConfirmed: false));
        Assert.Equal(DriverInstallOutcomeState.AlreadyCurrent, rec2.Outcome);
    }

    [Fact]
    public void SdiTorrentPieceVerifier_AndDriverCacheManager_VerifyInteriorPiecesAndPreserveBackups()
    {
        // Build a valid torrent with piece length 16384 and a 32768-byte pack (2 exact interior SHA-1 pieces)
        int pieceLen = 16384;
        byte[] packData = new byte[32768];
        new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }.CopyTo(packData, 0);
        for (int i = 6; i < packData.Length; i++) packData[i] = (byte)(i & 0xFF);

        byte[] sha1_0 = System.Security.Cryptography.SHA1.HashData(packData.AsSpan(0, pieceLen));
        byte[] sha1_1 = System.Security.Cryptography.SHA1.HashData(packData.AsSpan(pieceLen, pieceLen));
        byte[] pieces = new byte[40];
        sha1_0.CopyTo(pieces, 0);
        sha1_1.CopyTo(pieces, 20);

        using var ms = new MemoryStream();
        void W(string s) { byte[] b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }
        W($"d8:announce24:https://sdi-tool.org/ann4:infod5:filesld6:lengthi{packData.Length}e4:pathl7:Drivers16:DP_Test_26111.7zeee4:name3:SDI12:piece lengthi{pieceLen}e6:pieces40:");
        ms.Write(pieces, 0, pieces.Length);
        W("ee");
        byte[] torrentBytes = ms.ToArray();

        string cacheRoot = Path.Combine(_tempDir, "cache_audit_test");
        string driversDir = Path.Combine(cacheRoot, "drivers");
        string dupDir = Path.Combine(cacheRoot, "SDI", "Drivers");
        string stagingDir = Path.Combine(cacheRoot, "staging", "tmp1");
        Directory.CreateDirectory(driversDir);
        Directory.CreateDirectory(dupDir);
        Directory.CreateDirectory(stagingDir);

        string goodPack = Path.Combine(driversDir, "DP_Test_26111.7z");
        File.WriteAllBytes(goodPack, packData);
        File.WriteAllBytes(Path.Combine(dupDir, "DP_Test_26111.7z"), packData);
        File.WriteAllBytes(Path.Combine(stagingDir, "temp.bin"), new byte[1024]);

        // 1. Valid interior pieces pass SHA-1 verification
        var okRes = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(goodPack, torrentBytes);
        Assert.True(okRes.IsVerified, okRes.Summary);
        Assert.Equal(2, okRes.InteriorPiecesChecked);
        Assert.Equal(2, okRes.InteriorPiecesPassed);

        // 2. Cache audit detects 1 verified pack, 1 duplicate, 1 temp file
        var audit = DriverCacheManager.InspectCache(cacheRoot, torrentBytes);
        Assert.Equal(1, audit.VerifiedPackageCount);
        Assert.Equal(1, audit.DuplicateFileCount);
        Assert.Equal(1, audit.TemporaryFileCount);
        Assert.Equal(packData.Length + 1024, audit.ReclaimableBytes);

        // 3. Remove duplicates & temp files while keeping verified primary pack intact
        var (dels, _) = DriverCacheManager.RemoveVerifiedDuplicates(cacheRoot, isTransferActive: false, torrentBytes);
        Assert.Equal(1, dels);
        Assert.True(File.Exists(goodPack));

        var (tDels, _) = DriverCacheManager.CleanTemporaryFiles(cacheRoot, isTransferActive: false);
        Assert.Equal(1, tDels);
        Assert.True(File.Exists(goodPack));

        // 4. Flip a single interior byte -> SHA-1 piece check MUST catch corruption even though size & 7z header match!
        packData[20000] ^= 0xFF;
        File.WriteAllBytes(goodPack, packData);
        var badRes = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(goodPack, torrentBytes);
        Assert.False(badRes.IsVerified);
        Assert.Equal(1, badRes.InteriorPiecesFailed);
    }

    private static byte[] BuildSyntheticSdwV205Lzma86Binary(
        string infDir, string infFile, string provider, string catAmd64,
        string desc, string sections, string primaryHwid, string compatHwid,
        int year, int month, int day, int v1, int v2, int v3, int v4)
        => BuildSyntheticSdwBinary(SdiBinaryIndexReader.SupportedVersion205, infDir, infFile, provider, catAmd64, desc, sections, primaryHwid, compatHwid, year, month, day, v1, v2, v3, v4);

    private static byte[] BuildSyntheticSdwBinary(
        int formatVersion,
        string infDir, string infFile, string provider, string catAmd64,
        string desc, string sections, string primaryHwid, string compatHwid,
        int year, int month, int day, int v1, int v2, int v3, int v4)
    {
        var textPool = new MemoryStream();
        textPool.WriteByte(0); // offset 0 = empty string
        uint AddStr(string s)
        {
            uint off = (uint)textPool.Position;
            byte[] b = Encoding.UTF8.GetBytes(s);
            textPool.Write(b, 0, b.Length);
            textPool.WriteByte(0);
            return off;
        }

        uint infDirOff = AddStr(infDir);
        uint infFileOff = AddStr(infFile);
        uint provOff = AddStr(provider);
        uint catOff = AddStr(catAmd64);
        uint descOff = AddStr(desc);
        uint sectOff = AddStr(sections);
        uint hwid1Off = AddStr(primaryHwid);
        uint hwid2Off = AddStr(compatHwid);

        // Block 1: 1 x data_inffile_t (132 bytes for v0x205, 148 bytes for v0x206)
        int infRecSize = formatVersion >= SdiBinaryIndexReader.SupportedVersion206 ? 148 : 132;
        int verOff = formatVersion >= SdiBinaryIndexReader.SupportedVersion206 ? 112 : 96;
        byte[] infRec = new byte[infRecSize];
        BitConverter.GetBytes(infDirOff).CopyTo(infRec, 0);
        BitConverter.GetBytes(infFileOff).CopyTo(infRec, 4);
        BitConverter.GetBytes(provOff).CopyTo(infRec, 8 + 2 * 4);  // FieldProvider
        BitConverter.GetBytes(catOff).CopyTo(infRec, 8 + 7 * 4);   // FieldCatalogFileNtAmd64
        BitConverter.GetBytes(day).CopyTo(infRec, verOff);
        BitConverter.GetBytes(month).CopyTo(infRec, verOff + 4);
        BitConverter.GetBytes(year).CopyTo(infRec, verOff + 8);
        BitConverter.GetBytes(v1).CopyTo(infRec, verOff + 12);
        BitConverter.GetBytes(v2).CopyTo(infRec, verOff + 16);
        BitConverter.GetBytes(v3).CopyTo(infRec, verOff + 20);
        BitConverter.GetBytes(v4).CopyTo(infRec, verOff + 24);

        // Block 2: 1 x data_manufacturer_t (16 bytes)
        byte[] mfgRec = new byte[16];
        BitConverter.GetBytes(0u).CopyTo(mfgRec, 0);       // inffile_index
        BitConverter.GetBytes(provOff).CopyTo(mfgRec, 4);  // manufacturer
        BitConverter.GetBytes(sectOff).CopyTo(mfgRec, 8);  // sections
        BitConverter.GetBytes(1).CopyTo(mfgRec, 12);

        // Block 3: 1 x data_desc_t (24 bytes)
        byte[] descRec = new byte[24];
        BitConverter.GetBytes(0u).CopyTo(descRec, 0);       // manufacturer_index
        BitConverter.GetBytes(descOff).CopyTo(descRec, 8);  // desc
        BitConverter.GetBytes(sectOff).CopyTo(descRec, 16); // install_picked

        // Block 4: 2 x data_HWID_t (24 bytes: primary inf_pos=0, compat inf_pos=1)
        byte[] hwidRec = new byte[24];
        BitConverter.GetBytes(0u).CopyTo(hwidRec, 0);
        BitConverter.GetBytes(0).CopyTo(hwidRec, 4);
        BitConverter.GetBytes(hwid1Off).CopyTo(hwidRec, 8);
        BitConverter.GetBytes(0u).CopyTo(hwidRec, 12);
        BitConverter.GetBytes(1).CopyTo(hwidRec, 16);
        BitConverter.GetBytes(hwid2Off).CopyTo(hwidRec, 20);

        byte[] textBytes = textPool.ToArray();

        using var unpackedMs = new MemoryStream();
        void WriteVector(byte[] data, int elemCount)
        {
            unpackedMs.Write(BitConverter.GetBytes(data.Length));
            unpackedMs.Write(BitConverter.GetBytes(elemCount));
            unpackedMs.Write(data);
        }
        WriteVector(infRec, 1);
        WriteVector(mfgRec, 1);
        WriteVector(descRec, 1);
        WriteVector(hwidRec, 2);
        WriteVector(textBytes, textBytes.Length);
        WriteVector([], 0); // empty hash table
        byte[] unpacked = unpackedMs.ToArray();

        // Compress with SharpCompress LzmaStream (LZMA1) and wrap in SDW v0x205 + LZMA86 header
        using var compMs = new MemoryStream();
        var lzmaProps = new SharpCompress.Compressors.LZMA.LzmaEncoderProperties(eos: false, dictionary: 1 << 16, numFastBytes: 32);
        using (var enc = SharpCompress.Compressors.LZMA.LzmaStream.Create(lzmaProps, isLzma2: false, compMs))
        {
            enc.Write(unpacked, 0, unpacked.Length);
        }
        byte[] lzmaPropsBytes = new byte[5];
        using (var tmp = new MemoryStream())
        using (var encProps = SharpCompress.Compressors.LZMA.LzmaStream.Create(lzmaProps, isLzma2: false, tmp))
        {
            Buffer.BlockCopy(encProps.Properties, 0, lzmaPropsBytes, 0, 5);
        }

        using var outMs = new MemoryStream();
        outMs.Write(Encoding.ASCII.GetBytes("SDW"));
        outMs.Write(BitConverter.GetBytes(formatVersion));
        outMs.WriteByte(0); // LZMA86 filter flag = 0 (raw LZMA1)
        outMs.Write(lzmaPropsBytes);
        outMs.Write(BitConverter.GetBytes((ulong)unpacked.Length));
        outMs.Write(compMs.ToArray());
        return outMs.ToArray();
    }

    [Fact]
    public void NativeSevenZipExtractor_VerifiesPinnedBinaryAndRejectsTamperedCopy()
    {
        var realCheck = NativeSevenZipExtractor.VerifyPinnedSevenZr();
        Assert.True(realCheck.IsTrusted, realCheck.Reason);
        Assert.NotNull(realCheck.VerifiedPath);

        string tempFake = Path.Combine(Path.GetTempPath(), $"fake_7zr_{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(tempFake, Encoding.ASCII.GetBytes("TAMPERED_BINARY_NOT_OFFICIAL_7ZR"));
            var fakeCheck = NativeSevenZipExtractor.VerifyPinnedSevenZr(tempFake);
            Assert.False(fakeCheck.IsTrusted);
            Assert.Contains("SHA-256 mismatch", fakeCheck.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { File.Delete(tempFake); } catch { }
        }
    }

    [Fact]
    public void NativeSevenZipExtractor_RejectsPathTraversalAndAbsolutePaths()
    {
        Assert.False(NativeSevenZipExtractor.IsSafeArchiveRelativePath(@"..\..\Windows\System32\evil.dll"));
        Assert.False(NativeSevenZipExtractor.IsSafeArchiveRelativePath(@"C:\Windows\evil.sys"));
        Assert.False(NativeSevenZipExtractor.IsSafeArchiveRelativePath(@"\\server\share\evil.inf"));
        Assert.True(NativeSevenZipExtractor.IsSafeArchiveRelativePath(@"AMD\FORCED\GPIO\10x64\2_2.2.0.137\amdgpio2.inf"));
    }

    [Fact]
    public void SdiTorrentPieceVerifier_Crc32NeverQualifiesAsCompleteTorrentSha1_AndBoundaryPiecesVerifyWithNeighbors()
    {
        var partial = new SdiTorrentPieceVerificationResult(
            IsVerified: true,
            ExpectedLengthBytes: 100_000,
            ActualLengthBytes: 100_000,
            InteriorPiecesChecked: 10,
            InteriorPiecesPassed: 10,
            InteriorPiecesFailed: 0,
            Summary: "Interior pieces verified.",
            BoundaryPiecesCount: 2,
            VerificationLevel: SdiVerificationLevel.InteriorPiecesOnly,
            BoundaryPiecesVerified: 0,
            BoundaryPiecesFailed: 0);

        Assert.True(partial.HasUnverifiedBoundaryPieces);
        Assert.False(partial.IsCompleteTorrentSha1Verified);

        // CRC32 MUST NOT promote partial torrent verification to CompleteTorrentSha1!
        var combinedPass = SdiTorrentPieceVerifier.CombineWithArchiveCrcTest(partial, archiveCrcPassed: true, "Everything is Ok");
        Assert.True(combinedPass.IsVerified);
        Assert.Equal(SdiVerificationLevel.InteriorSha1WithArchiveCrc, combinedPass.VerificationLevel);
        Assert.False(combinedPass.IsCompleteTorrentSha1Verified);
        Assert.True(combinedPass.HasUnverifiedBoundaryPieces);

        var combinedFail = SdiTorrentPieceVerifier.CombineWithArchiveCrcTest(partial, archiveCrcPassed: false, "CRC Failed");
        Assert.False(combinedFail.IsVerified);
        Assert.Equal(SdiVerificationLevel.Failed, combinedFail.VerificationLevel);

        // Build a real 3-file multi-file bencoded torrent (piece size = 1024 B) where middle file spans 2 boundary + 1 interior piece
        string tempDir = Path.Combine(Path.GetTempPath(), $"spp_boundary_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            byte[] fileA = Enumerable.Range(0, 600).Select(i => (byte)(i & 0xFF)).ToArray();        // [0..600)
            byte[] fileB = Enumerable.Range(0, 2000).Select(i => (byte)((i * 3) & 0xFF)).ToArray(); // [600..2600) -> boundary p0, interior p1, boundary p2
            byte[] fileC = Enumerable.Range(0, 800).Select(i => (byte)((i * 7) & 0xFF)).ToArray();  // [2600..3400)

            string pathA = Path.Combine(tempDir, "prev.bin");
            string pathB = Path.Combine(tempDir, "target.7z");
            string pathC = Path.Combine(tempDir, "next.bin");
            File.WriteAllBytes(pathA, fileA);
            File.WriteAllBytes(pathB, fileB);
            File.WriteAllBytes(pathC, fileC);

            byte[] concat = fileA.Concat(fileB).Concat(fileC).ToArray();
            using var piecesMs = new MemoryStream();
            for (int off = 0; off < concat.Length; off += 1024)
            {
                int len = Math.Min(1024, concat.Length - off);
                piecesMs.Write(SHA1.HashData(concat.AsSpan(off, len)));
            }
            byte[] pieces = piecesMs.ToArray();

            using var tMs = new MemoryStream();
            void W(string s) => tMs.Write(Encoding.ASCII.GetBytes(s));
            W("d4:infod5:filesl");
            W($"d6:lengthi{fileA.Length}e4:pathl8:prev.binee");
            W($"d6:lengthi{fileB.Length}e4:pathl9:target.7zee");
            W($"d6:lengthi{fileC.Length}e4:pathl8:next.binee");
            W($"e12:piece lengthi1024e6:pieces{pieces.Length}:");
            tMs.Write(pieces);
            W("ee");
            byte[] torrentBytes = tMs.ToArray();

            // 1. Without torrent layout root: only 1 interior piece verified, 2 boundary pieces unverified
            var noRoot = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(pathB, torrentBytes);
            Assert.True(noRoot.IsVerified);
            Assert.Equal(SdiVerificationLevel.InteriorPiecesOnly, noRoot.VerificationLevel);
            Assert.Equal(1, noRoot.InteriorPiecesPassed);
            Assert.Equal(2, noRoot.BoundaryPiecesCount);
            Assert.Equal(0, noRoot.BoundaryPiecesVerified);
            Assert.False(noRoot.IsCompleteTorrentSha1Verified);

            // 2. With torrent layout root: ALL 3 pieces (1 interior + 2 boundary) cryptographically SHA-1 verified!
            var withRoot = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(pathB, torrentBytes, default, tempDir);
            Assert.True(withRoot.IsCompleteTorrentSha1Verified, withRoot.Summary);
            Assert.Equal(SdiVerificationLevel.CompleteTorrentSha1, withRoot.VerificationLevel);
            Assert.Equal(1, withRoot.InteriorPiecesPassed);
            Assert.Equal(2, withRoot.BoundaryPiecesVerified);

            // 3. Flip 1 byte in target.7z's first boundary slice (byte 0) -> boundary SHA-1 MUST FAIL!
            fileB[0] ^= 0xFF;
            File.WriteAllBytes(pathB, fileB);
            var tampered = SdiTorrentPieceVerifier.VerifyFileAgainstTorrent(pathB, torrentBytes, default, tempDir);
            Assert.False(tampered.IsVerified);
            Assert.Equal(SdiVerificationLevel.Failed, tampered.VerificationLevel);
            Assert.Equal(1, tampered.BoundaryPiecesFailed);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task DriverDownloadService_ControlledLocalTransfer_ValidatesPauseResumeRestartAndNetworkDrop()
    {
        // Deterministic 512 KiB test payload
        byte[] payload = new byte[512 * 1024];
        new Random(42).NextBytes(payload);
        string expectedSha256 = Convert.ToHexString(SHA256.HashData(payload));

        string tempCache = Path.Combine(Path.GetTempPath(), $"spp_http_dl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempCache);

        var handler = new ControlledRangeHttpHandler(payload);
        using var httpClient = new HttpClient(handler);

        try
        {
            var entry = new DriverIndexEntry
            {
                PackageId = "local-test-pkg",
                DriverPackName = "test_driver.bin",
                DownloadUrl = "https://127.0.0.1/test_driver.bin",
                RequiredDownloadBytes = payload.Length,
                ExpectedSha256 = expectedSha256
            };

            // Scenario A: Pause mid-stream + Application Restart Recovery (cancel -> preserve .part -> new service resumes via HTTP 206!)
            handler.DropFirstRequestAtBytes = 0;
            var svc1 = new DriverDownloadService(httpClient);
            using var cancelMidway = new CancellationTokenSource();
            bool pausedOnce = false;

            var prog1 = new Progress<DriverDownloadProgress>(p =>
            {
                if (!pausedOnce && p.BytesReceived >= 128 * 1024)
                {
                    pausedOnce = true;
                    cancelMidway.Cancel(); // Simulates pause + app close mid-transfer
                }
            });

            var res1 = await svc1.DownloadOrStagePackageResumableAsync(entry, tempCache, true, false, prog1, null, cancelMidway.Token);
            Assert.False(res1.Success);
            string partPath = Path.Combine(tempCache, "test_driver.bin.part");
            Assert.True(File.Exists(partPath), "Partial .part file must be preserved across pause/app restart.");
            long partialLen = new FileInfo(partPath).Length;
            Assert.InRange(partialLen, 64 * 1024, payload.Length - 1);

            // Persist queue state as on app shutdown, then construct BRAND NEW DriverDownloadService (simulating app restart)
            string queueFile = Path.Combine(tempCache, "driver_queue_state.json");
            DriverDownloadQueuePersistence.SaveQueueAtomic(queueFile, [
                new PersistedDriverQueueItem("k1", "test_driver.bin", "Test Dev", "DEV\\1", "a.inf", "1.0", payload.Length, partialLen, DriverQueueItemState.Downloading, null, DateTime.UtcNow)
            ]);
            var restoredQueue = DriverDownloadQueuePersistence.LoadQueue(queueFile);
            Assert.Single(restoredQueue);
            Assert.Equal(DriverQueueItemState.Paused, restoredQueue[0].LastState);

            var svc2 = new DriverDownloadService(httpClient);
            var res2 = await svc2.DownloadOrStagePackageResumableAsync(entry, tempCache, true, false);
            Assert.True(res2.Success, res2.Message);
            Assert.True(handler.RangeRequestsSeen >= 1, "Resumed download must use HTTP Range (206 Partial Content).");
            Assert.Equal(payload.Length, new FileInfo(res2.StagedPath!).Length);

            // Scenario B: Network Interruption Drop mid-stream + Automatic Bounded Retry & Range Recovery
            File.Delete(res2.StagedPath!);
            handler.ResetCounters();
            handler.DropFirstRequestAtBytes = 192 * 1024;

            var svc3 = new DriverDownloadService(httpClient) { MaxRetries = 2, InitialRetryDelay = TimeSpan.FromMilliseconds(50) };
            var res3 = await svc3.DownloadOrStagePackageResumableAsync(entry, tempCache, true, false);
            Assert.True(res3.Success, res3.Message);
            Assert.Contains("recovered", res3.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(handler.RangeRequestsSeen >= 1, "Automatic retry after network drop must resume via HTTP Range.");
            Assert.Equal(payload.Length, new FileInfo(res3.StagedPath!).Length);
        }
        finally
        {
            try { Directory.Delete(tempCache, recursive: true); } catch { }
        }
    }

    private sealed class ControlledRangeHttpHandler(byte[] payload) : HttpMessageHandler
    {
        private int _requests;
        private int _rangeRequests;
        public int DropFirstRequestAtBytes { get; set; }
        public int RangeRequestsSeen => _rangeRequests;
        public void ResetCounters() { Interlocked.Exchange(ref _requests, 0); Interlocked.Exchange(ref _rangeRequests, 0); }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int reqNum = Interlocked.Increment(ref _requests);
            long start = 0;
            if (request.Headers.Range?.Ranges.FirstOrDefault()?.From is long from && from > 0)
            {
                Interlocked.Increment(ref _rangeRequests);
                start = from;
            }

            if (start >= payload.Length)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));

            int dropAfter = (reqNum == 1 && DropFirstRequestAtBytes > 0) ? DropFirstRequestAtBytes : -1;
            var stream = new SimulatedChunkedStream(payload, (int)start, dropAfter);
            var resp = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(stream)
            };
            resp.Content.Headers.ContentLength = payload.Length - start;
            if (start > 0)
                resp.Content.Headers.ContentRange = new global::System.Net.Http.Headers.ContentRangeHeaderValue(start, payload.Length - 1, payload.Length);
            return Task.FromResult(resp);
        }

        private sealed class SimulatedChunkedStream(byte[] data, int startOffset, int dropAfterBytes) : Stream
        {
            private readonly int _startOffset = startOffset;
            private int _pos = startOffset;
            private int _sent;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => data.Length - _startOffset;
            public override long Position { get => _pos - _startOffset; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset1, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset1, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset1, int count) => ReadAsync(buffer, offset1, count, CancellationToken.None).GetAwaiter().GetResult();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (dropAfterBytes > 0 && _sent >= dropAfterBytes)
                    throw new IOException("Simulated mid-stream TCP network interruption.");

                int remaining = data.Length - _pos;
                if (remaining <= 0) return 0;

                int toCopy = Math.Min(Math.Min(buffer.Length, 32 * 1024), remaining);
                if (dropAfterBytes > 0 && _sent + toCopy > dropAfterBytes)
                    toCopy = dropAfterBytes - _sent;

                data.AsMemory(_pos, toCopy).CopyTo(buffer);
                _pos += toCopy;
                _sent += toCopy;
                await Task.Delay(2, cancellationToken);
                return toCopy;
            }
        }
    }

    [Fact]
    public void DriverDownloadQueuePersistence_SavesAndRestoresInterruptedItemsAsPaused()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"spp_queue_{Guid.NewGuid():N}.json");
        try
        {
            var items = new[]
            {
                new PersistedDriverQueueItem("R2611::DP_Chipset.7z::1000", "DP_Chipset.7z", "AMD GPIO", "ACPI\\AMDI0030\\0", "amdgpio2.inf", "2.2.0.137", 1000, 450, DriverQueueItemState.Downloading, null, DateTime.UtcNow),
                new PersistedDriverQueueItem("R2611::DP_LAN.7z::500", "DP_LAN.7z", "Realtek LAN", "PCI\\VEN_10EC\\0", "rt68cx21x64.inf", "10.74.1128.2024", 500, 500, DriverQueueItemState.Completed, null, DateTime.UtcNow)
            };

            DriverDownloadQueuePersistence.SaveQueueAtomic(tempFile, items);
            var restored = DriverDownloadQueuePersistence.LoadQueue(tempFile);

            Assert.Single(restored);
            Assert.Equal("AMD GPIO", restored[0].DeviceName);
            Assert.Equal(DriverQueueItemState.Paused, restored[0].LastState);
            Assert.Equal(450, restored[0].DownloadedBytes);
        }
        finally
        {
            DriverDownloadQueuePersistence.ClearQueueFile(tempFile);
        }
    }

    [Fact]
    public void SetupApiLogInspector_Classifies0xE0000247ByActualRootCause()
    {
        var sigCase = SetupApiLogInspector.ClassifyLogText(
            ">>> [Import Driver Package - nv_dispi.inf]\r\n!!! sto: Failed to import driver package into Driver Store. Error = 0xE0000247\r\n!!! sig: Error 0xe0000242: The publisher of an Authenticode signed catalog was not established as trusted.",
            "nv_dispi.inf");
        Assert.Equal(DriverInstallOutcomeState.SignatureVerificationFailed, sigCase.Outcome);

        var missingFileCase = SetupApiLogInspector.ClassifyLogText(
            ">>> [Import Driver Package - amdgpio2.inf]\r\n!!! flq: Failed to copy file amdgpio2.sys. Error = 0x00000002 (ERROR_FILE_NOT_FOUND)\r\n!!! sto: Error = 0xE0000247",
            "amdgpio2.inf");
        Assert.Equal(DriverInstallOutcomeState.Failed, missingFileCase.Outcome);
        Assert.Contains("missing", missingFileCase.Reason, StringComparison.OrdinalIgnoreCase);

        var genericCase = SetupApiLogInspector.ClassifyLogText(null, "rt68cx21x64.inf");
        Assert.Equal(DriverInstallOutcomeState.Failed, genericCase.Outcome);
        Assert.Contains("ERROR_DRIVER_STORE_ADD_FAILED", genericCase.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DriverInstallationService_Exit259WithNewerInstalledDriver_ReportsBetterDriverAlreadyInstalled()
    {
        string tempStage = Path.Combine(Path.GetTempPath(), $"spp_stage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStage);
        try
        {
            File.WriteAllText(Path.Combine(tempStage, "test.inf"), "[Version]\nCatalogFile=test.cat\n");
            var installedDev = new InstalledDriverDevice
            {
                DeviceInstanceId = @"PCI\VEN_10DE&DEV_1401\0",
                DeviceName = "NVIDIA GeForce GTX 960",
                DriverVersion = "32.0.15.8299",
                DriverProvider = "NVIDIA",
                InfFileName = "oem12.inf",
                HasDriverInstalled = true,
                IsStatusOk = true
            };
            var pkg = new DriverIndexEntry
            {
                PackageId = "p1",
                DriverPackName = "DP_Video.7z",
                InfRelativePath = "test.inf",
                Version = "32.0.15.8278",
                Provider = "NVIDIA"
            };
            var eval = new DriverEvaluationResult
            {
                Device = installedDev,
                AvailablePackage = pkg,
                Status = DriverStatus.UpdateAvailable
            };

            string dbPath = Path.Combine(tempStage, "hist.db");
            var svc = new DriverInstallationService(
                new StubInventoryService([installedDev]),
                new StubSignatureVerifier(valid: true),
                new DriverBackupService(),
                new SqliteDriverHistoryService(dbPath),
                elevatedPnpUtilRunner: (_, _) => Task.FromResult((259, "No more items")));

            var rec = await svc.InstallDriverAsync(new DriverInstallRequest(
                eval, tempStage, CreateBackup: false, CreateRestorePoint: false,
                UserExplicitlyConfirmed: true, HighRiskExplicitlyConfirmed: true));

            Assert.Equal(DriverInstallOutcomeState.BetterDriverAlreadyInstalled, rec.Outcome);
            Assert.Contains("Better driver already installed", rec.Details, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tempStage, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SqliteDriverHistoryService_ReconcilePendingRestarts_TransitionsToInstalledWhenActiveVersionMatches()
    {
        string dbPath = Path.Combine(_tempDir, $"reconcile_{Guid.NewGuid():N}.db");
        var hist = new SqliteDriverHistoryService(dbPath);

        const string devId = @"HDAUDIO\FUNC_01&VEN_10DE&DEV_0072\0";
        await hist.RecordInstallHistoryAsync(new DriverInstallHistoryRecord
        {
            TimestampUtc = DateTime.UtcNow.AddMinutes(-5),
            DeviceInstanceId = devId,
            DeviceName = "NVIDIA High Definition Audio",
            Action = "Install",
            PreviousVersion = "1.4.5.7",
            TargetVersion = "1.4.6.6",
            Outcome = DriverInstallOutcomeState.RestartPending,
            BackupCreated = true,
            RestartRequired = true,
            Details = "Restart required: driver 1.4.6.6 installed."
        });

        // Pre-reboot: still 1.4.5.7 with RestartRequired=true -> must NOT transition yet
        int preCount = await hist.ReconcilePendingRestartsAsync([
            new InstalledDriverDevice { DeviceInstanceId = devId, DeviceName = "NVIDIA High Definition Audio", DriverVersion = "1.4.5.7", InfFileName = "oem16.inf", HasDriverInstalled = true, ProblemCode = 0, IsRestartRequired = true }
        ]);
        Assert.Equal(0, preCount);

        // Post-reboot: 1.4.6.6 active with oem27.inf, ProblemCode=0, IsRestartRequired=false -> MUST transition to Installed!
        int postCount = await hist.ReconcilePendingRestartsAsync([
            new InstalledDriverDevice { DeviceInstanceId = devId, DeviceName = "NVIDIA High Definition Audio", DriverVersion = "1.4.6.6", InfFileName = "oem27.inf", HasDriverInstalled = true, ProblemCode = 0, IsRestartRequired = false }
        ]);
        Assert.Equal(1, postCount);

        var rows = await hist.GetInstallHistoryAsync(10);
        Assert.Single(rows);
        Assert.Equal(DriverInstallOutcomeState.Installed, rows[0].Outcome);
        Assert.False(rows[0].RestartRequired);
        Assert.Contains("Post-reboot verified active: v1.4.6.6 (oem27.inf, ProblemCode=0)", rows[0].Details);
    }

    [Fact]
    public async Task SdiDriverIndexProvider_CanonicalBundledPath_UsesDataSdiIndexes_WithZeroNetworkOrP2pOnFreshCache()
    {
        // Verify canonical path matches packaged Data\SdiIndexes (fixing RC4 data\driver-index mismatch)
        Assert.EndsWith(Path.Combine("Data", "SdiIndexes"), SdiDriverIndexProvider.CanonicalBundledIndexDirectory, StringComparison.OrdinalIgnoreCase);

        string freshCache = Path.Combine(_tempDir, $"fresh_cache_{Guid.NewGuid():N}");
        string bundledDir = Path.Combine(_tempDir, $"bundled_Data_SdiIndexes_{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundledDir);

        byte[] sdwBin = BuildSyntheticSdwV205Lzma86Binary(@"nVidia\10x64\", "nv_dispi.inf", "NVIDIA", "nv_disp.cat", "NVIDIA GeForce GTX 960", "NTamd64", "PCI\\VEN_10DE&DEV_1401", "PCI\\VEN_10DE", 2026, 9, 21, 32, 0, 15, 8278);
        File.WriteAllBytes(Path.Combine(bundledDir, "DP_Video_Test.bin"), sdwBin);

        byte[] fakeTorrent = Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi100e4:pathl5:Index3:SDI17:DP_Video_Test.bineee4:name13:SDI_x64_R261112:piece lengthi16384e6:pieces20:01234567890123456789ee");
        File.WriteAllBytes(Path.Combine(bundledDir, "SDI_Update.torrent"), fakeTorrent);
        var manifest = SdiDriverIndexProvider.GenerateManifestForDirectory(bundledDir, fakeTorrent, isBundled: true);
        Assert.Equal(1, manifest.IndexFileCount);
        Assert.True(manifest.FileChecksums?.ContainsKey("DP_Video_Test.bin"));

        bool p2pConstructed = false;
        using var offlineHttp = new HttpClient(new StubFailingHttpHandler());
        var prov = new SdiDriverIndexProvider(
            cacheRoot: freshCache,
            httpClient: offlineHttp,
            torrentServiceFactory: () => { p2pConstructed = true; return new StubFailingTorrentService(); },
            bundledIndexDirectory: bundledDir);

        var meta = await prov.GetMetadataAsync();
        Assert.True(meta.IsAvailable, meta.StatusMessage);
        Assert.Contains("Built-in offline SDI database", meta.StatusMessage, StringComparison.OrdinalIgnoreCase);

        var entries = await prov.LoadEntriesAsync();
        Assert.NotEmpty(entries);
        Assert.False(p2pConstructed, "Offline first-launch scan must NEVER initialize P2P.");
        Assert.False(prov.IsTorrentEngineInitialized);
    }

    [Fact]
    public async Task SdiDriverIndexProvider_IncompleteOrOlderCache_DoesNotOverrideCompleteBundledDatabase()
    {
        string cacheRoot = Path.Combine(_tempDir, $"cache_prio_{Guid.NewGuid():N}");
        string userIdxDir = Path.Combine(cacheRoot, "indexes", "SDI");
        string bundledDir = Path.Combine(_tempDir, $"bundled_prio_{Guid.NewGuid():N}");
        Directory.CreateDirectory(userIdxDir);
        Directory.CreateDirectory(bundledDir);

        byte[] bin1 = BuildSyntheticSdwV205Lzma86Binary(@"Realtek\10x64\", "rt68.inf", "Realtek", "rt68.cat", "Realtek LAN", "NTamd64", "PCI\\VEN_10EC&DEV_8168", "PCI\\VEN_10EC", 2026, 8, 1, 1168, 31, 0, 0);
        byte[] bin2 = BuildSyntheticSdwV205Lzma86Binary(@"nVidia\10x64\", "nv.inf", "NVIDIA", "nv.cat", "NVIDIA GPU", "NTamd64", "PCI\\VEN_10DE&DEV_1401", "PCI\\VEN_10DE", 2026, 9, 21, 32, 0, 15, 8278);

        // Complete bundled R2611 database (2 files + manifest)
        File.WriteAllBytes(Path.Combine(bundledDir, "DP_LAN_Test.bin"), bin1);
        File.WriteAllBytes(Path.Combine(bundledDir, "DP_Video_Test.bin"), bin2);
        byte[] tNew = Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi100e4:pathl5:Index3:SDI15:DP_LAN_Test.bineee4:name13:SDI_x64_R261112:piece lengthi16384e6:pieces20:01234567890123456789ee");
        SdiDriverIndexProvider.GenerateManifestForDirectory(bundledDir, tNew, isBundled: true);

        // Incomplete older R2600 user cache (1 file)
        File.WriteAllBytes(Path.Combine(userIdxDir, "DP_LAN_Test.bin"), bin1);
        byte[] tOld = Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi100e4:pathl5:Index3:SDI15:DP_LAN_Test.bineee4:name13:SDI_x64_R260012:piece lengthi16384e6:pieces20:01234567890123456789ee");
        SdiDriverIndexProvider.GenerateManifestForDirectory(userIdxDir, tOld, isBundled: false);

        using var offlineHttp = new HttpClient(new StubFailingHttpHandler());
        var prov = new SdiDriverIndexProvider(cacheRoot: cacheRoot, httpClient: offlineHttp, bundledIndexDirectory: bundledDir);

        var meta = await prov.GetMetadataAsync();
        Assert.True(meta.IsAvailable);
        Assert.Contains("Built-in offline SDI database", meta.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, (await prov.LoadEntriesAsync()).Count);
    }

    [Fact]
    public async Task SdiDriverIndexProvider_DailyUpdateCheck_ThrottlesWithin24Hours_AndAvoidsRedundantDownload()
    {
        string cacheRoot = Path.Combine(_tempDir, $"daily_check_{Guid.NewGuid():N}");
        string bundledDir = Path.Combine(_tempDir, $"bundled_daily_{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundledDir);

        byte[] bin1 = BuildSyntheticSdwV205Lzma86Binary(@"Realtek\10x64\", "rt68.inf", "Realtek", "rt68.cat", "Realtek LAN", "NTamd64", "PCI\\VEN_10EC&DEV_8168", "PCI\\VEN_10EC", 2026, 8, 1, 1168, 31, 0, 0);
        File.WriteAllBytes(Path.Combine(bundledDir, "DP_LAN_Test.bin"), bin1);
        byte[] sameTorrent = Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi100e4:pathl5:Index3:SDI15:DP_LAN_Test.bineee4:name13:SDI_x64_R261112:piece lengthi16384e6:pieces20:01234567890123456789ee");
        File.WriteAllBytes(Path.Combine(bundledDir, "SDI_Update.torrent"), sameTorrent);
        SdiDriverIndexProvider.GenerateManifestForDirectory(bundledDir, sameTorrent, isBundled: true);

        using var http = new HttpClient(new StubHttpHandler(sameTorrent));
        var prov = new SdiDriverIndexProvider(cacheRoot: cacheRoot, httpClient: http, bundledIndexDirectory: bundledDir);

        var first = await prov.CheckForDailyIndexUpdateAsync(TimeSpan.FromHours(24));
        Assert.True(first.CheckedNow);
        Assert.False(first.UpdateAvailable);
        Assert.False(prov.IsTorrentEngineInitialized);

        // Second check immediately after must be throttled (CheckedNow == false)
        var second = await prov.CheckForDailyIndexUpdateAsync(TimeSpan.FromHours(24));
        Assert.False(second.CheckedNow);
        Assert.False(second.UpdateAvailable);
    }

    private sealed class StubFailingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Simulated offline network.");
    }

    private sealed class StubFailingTorrentService : ISdiTorrentDownloadService
    {
        public SdiTorrentSelectivePlan PlanSelectiveDownload(byte[] torrentBytes, Func<string, bool> fileSelector)
            => new("SDI", "00", 0, 0, 0, 16384, 0, 0, 0, []);

        public Task<SdiTorrentDownloadResult> DownloadSelectedFilesAsync(
            byte[] torrentBytes, string destinationDirectory, Func<string, bool> fileSelector,
            SdiTorrentDownloadOptions options, IProgress<SdiTorrentTransferProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new SdiTorrentDownloadResult(false, false, "SDI", [], 0, 0, 0, TimeSpan.Zero, "Simulated P2P failure.", "No peers"));

        public Task PauseActiveTransferAsync() => Task.CompletedTask;
        public Task ResumeActiveTransferAsync() => Task.CompletedTask;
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

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.Suite;
using SystemPulsePro.Infrastructure.System;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V122Phase6AuditAndComplianceTests
{
    [Fact]
    public void Aud027_BootShutdownXPath_ScopesByOfficialProviders_AndExcludesExternalUsbDrives()
    {
        string xpath = ComputerAgeAndUsageService.BootShutdownXPath;
        Assert.Contains("Microsoft-Windows-Kernel-General", xpath, StringComparison.Ordinal);
        Assert.Contains("Microsoft-Windows-Kernel-Power", xpath, StringComparison.Ordinal);
        Assert.Contains("User32", xpath, StringComparison.Ordinal);
        Assert.Contains("EventLog", xpath, StringComparison.Ordinal);

        var usbDrive = new StorageDriveInfo
        {
            Model = "External USB Backup HDD",
            InterfaceBus = "USB",
            MediaKind = StorageMediaKind.Removable,
            PowerOnHours = 40000
        };
        var internalSsd = new StorageDriveInfo
        {
            Model = "Internal NVMe SSD",
            InterfaceBus = "NVMe",
            MediaKind = StorageMediaKind.NvmeSsd,
            PowerOnHours = 1200
        };

        Assert.True(ComputerAgeEstimator.IsExternalOrRemovableDrive(usbDrive));
        Assert.False(ComputerAgeEstimator.IsExternalOrRemovableDrive(internalSsd));

        var estimate = ComputerAgeEstimator.Estimate(
            biosReleaseDateUtc: DateTime.UtcNow.AddYears(-2),
            windowsInstallDateUtc: DateTime.UtcNow.AddMonths(-6),
            lastBootTimeUtc: DateTime.UtcNow.AddHours(-2),
            currentUptime: TimeSpan.FromHours(2),
            bootMode: FirmwareBootMode.Uefi,
            hardwareDates: [],
            recentEvents: [],
            recordedBootCount: 10,
            recordedCleanShutdownCount: 9,
            recordedUnexpectedShutdownCount: 0,
            earliestEventLogDateUtc: null,
            eventLogStatusNote: "OK",
            drives: [usbDrive, internalSsd]);

        Assert.Contains(estimate.EvidenceItems, e => e.Source.Contains("Primary Storage", StringComparison.OrdinalIgnoreCase) && e.DisplayValue.Contains("1,200"));
        Assert.DoesNotContain(estimate.EvidenceItems, e => e.DisplayValue.Contains("40,000"));
    }

    [Fact]
    public void Aud028_SmbiosMemoryType_Maps29ToLpddr3And30ToLpddr4()
    {
        Assert.Equal("DDR3", WindowsHardwareTopologyService.MapSmbiosMemoryType(24));
        Assert.Equal("DDR4", WindowsHardwareTopologyService.MapSmbiosMemoryType(26));
        Assert.Equal("LPDDR3", WindowsHardwareTopologyService.MapSmbiosMemoryType(29));
        Assert.Equal("LPDDR4", WindowsHardwareTopologyService.MapSmbiosMemoryType(30));
        Assert.Equal("DDR5", WindowsHardwareTopologyService.MapSmbiosMemoryType(34));
        Assert.Equal("LPDDR5", WindowsHardwareTopologyService.MapSmbiosMemoryType(35));
    }

    [Theory]
    [InlineData("fi-FI")]
    [InlineData("it-IT")]
    [InlineData("th-TH")]
    [InlineData("bn-BD")]
    public void Aud030_WheaEventMonitor_FormatsUtcIsoWithInvariantCultureAcrossNonUsLocales(string cultureName)
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var dt = new DateTime(2026, 12, 19, 14, 5, 9, 123, DateTimeKind.Utc);
            string formatted = WheaEventMonitorService.FormatWheaUtcIso(dt);
            Assert.Equal("2026-12-19T14:05:09.123Z", formatted);
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Fact]
    public void Aud033_CycloneDxSbom_ContainsAllCriticalShippedComponentsAndValidSmartCtlHash()
    {
        string repoRoot = LocateRepoRoot();
        string sbomPath = Path.Combine(repoRoot, "docs", "compliance", "SBOM_v1.2.2.cdx.json");
        Assert.True(File.Exists(sbomPath), $"Missing CycloneDX SBOM at {sbomPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(sbomPath));
        var root = doc.RootElement;
        Assert.Equal("CycloneDX", root.GetProperty("bomFormat").GetString());
        Assert.Equal("1.5", root.GetProperty("specVersion").GetString());

        var names = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in root.GetProperty("components").EnumerateArray())
        {
            var n = comp.GetProperty("name").GetString() ?? "";
            names[n] = comp;
        }

        Assert.True(names.ContainsKey("LibreHardwareMonitorLib"));
        Assert.True(names.ContainsKey("SharpGen.Runtime"));
        Assert.True(names.ContainsKey("SharpGen.Runtime.COM"));
        Assert.True(names.ContainsKey("Vortice.Direct3D11"));
        Assert.True(names.ContainsKey("Vortice.Mathematics"));
        Assert.True(names.ContainsKey("SQLitePCLRaw.bundle_e_sqlite3"));
        Assert.True(names.ContainsKey("HidSharp"));
        Assert.True(names.ContainsKey("DiskInfoToolkit"));
        Assert.True(names.ContainsKey("smartmontools (smartctl.exe)"));

        var smartSha = names["smartmontools (smartctl.exe)"]
            .GetProperty("hashes")[0]
            .GetProperty("content")
            .GetString() ?? "";
        Assert.Matches("^[0-9a-f]{64}$", smartSha);

        string licensesText = File.ReadAllText(Path.Combine(repoRoot, "THIRD_PARTY_LICENSES.txt"));
        Assert.Contains("SharpGen.Runtime", licensesText, StringComparison.Ordinal);
        Assert.Contains("Vortice.Direct3D11", licensesText, StringComparison.Ordinal);
    }

    [Fact]
    public void Aud036_OfficialUrlAllowlist_ValidatesExactHostAndRejectsPrefixSpoofing()
    {
        Assert.True(SystemPrivilegeService.IsAllowedOfficialUrl("https://github.com/arafatislam41/SystemPulse-Pro"));
        Assert.True(SystemPrivilegeService.IsAllowedOfficialUrl("https://pawnio.eu/"));
        Assert.True(SystemPrivilegeService.IsAllowedOfficialUrl("https://www.smartmontools.org/"));

        Assert.False(SystemPrivilegeService.IsAllowedOfficialUrl("https://pawnio.eu.evil.com/payload.exe"));
        Assert.False(SystemPrivilegeService.IsAllowedOfficialUrl("https://github.com.attacker.org/repo"));
        Assert.False(SystemPrivilegeService.IsAllowedOfficialUrl("http://github.com/arafatislam41/SystemPulse-Pro"));
        Assert.False(SystemPrivilegeService.IsAllowedOfficialUrl("javascript:alert(1)"));
        Assert.False(SystemPrivilegeService.IsAllowedOfficialUrl(""));
    }

    [Fact]
    public void Aud037_NvmePayloadBounds_RejectsIntOverflowAndOutOfRangeOffsets()
    {
        // Valid 512-byte NVMe SMART payload starting at offset 40 (+ 8 header = 48) inside 4144-byte buffer
        Assert.True(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(40, 512, 40, 4144, out int start, out int copyLen));
        Assert.Equal(48, start);
        Assert.Equal(512, copyLen);

        // Malformed int-overflowing offset must be rejected safely (never wrap negative!)
        Assert.False(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(int.MaxValue, 512, 40, 4144, out _, out _));
        Assert.False(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(int.MaxValue - 4, 512, 40, 4144, out _, out _));
        Assert.False(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(40, 0, 40, 4144, out _, out _));
        Assert.False(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(40, -100, 40, 4144, out _, out _));
        Assert.False(CrystalDiskStorageProbeService.TryComputeSafeNvmePayloadBounds(4000, 512, 40, 4144, out _, out _));
    }

    [Fact]
    public void Aud020_LocalizationCatalog_Maintains100PercentEnBnParity_AndXamlCoverageDoesNotRegress()
    {
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");
        Assert.Equal(en.Count, bn.Count);
        foreach (var key in en.Keys)
        {
            Assert.True(bn.ContainsKey(key), $"Missing Bengali key: {key}");
            Assert.False(string.IsNullOrWhiteSpace(bn[key]), $"Blank Bengali translation for key: {key}");
        }

        string viewsDir = Path.Combine(LocateRepoRoot(), "src", "SystemPulsePro.App", "Views");
        var xamlFiles = Directory.GetFiles(viewsDir, "*.xaml", SearchOption.AllDirectories);
        int locBindings = 0;
        foreach (var file in xamlFiles)
        {
            locBindings += Regex.Matches(File.ReadAllText(file), @"\{DynamicResource\s+Loc\.[^}]+\}").Count;
        }
        Assert.True(locBindings >= 233, $"Expected >= 233 DynamicResource Loc.* bindings across XAML views, found {locBindings}");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SystemPulsePro.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SystemPulsePro.sln above test output directory.");
    }
}

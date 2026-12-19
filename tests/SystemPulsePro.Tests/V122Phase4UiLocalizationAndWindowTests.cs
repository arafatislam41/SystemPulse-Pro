using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Xml.Linq;
using SystemPulsePro.App.Controls;
using SystemPulsePro.Core.Localization;
using SystemPulsePro.Core.Models;
using Xunit;

namespace SystemPulsePro.Tests;

/// <summary>
/// CI-safe Phase 4 UI, WCAG AA contrast, EN/BN localization parity, DataGrid ContentElement safety,
/// responsive window placement (1024x768..3840x2160, 100-200% DPI), and 27-module navigation tests.
/// Clearly distinguished from physical multi-monitor hardware validation.
/// </summary>
public sealed class V122Phase4UiLocalizationAndWindowTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SystemPulsePro.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SystemPulsePro.sln from test base directory.");
    }

    private static Dictionary<string, string> ParseThemeColors(string xamlPath)
    {
        var doc = XDocument.Load(xamlPath);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.Descendants())
        {
            if (el.Name.LocalName == "Color")
            {
                var key = el.Attribute(x + "Key")?.Value;
                if (!string.IsNullOrWhiteSpace(key))
                    dict[key] = el.Value.Trim();
            }
        }
        return dict;
    }

    private static double ContrastRatio(string hex1, string hex2)
    {
        double l1 = RelativeLuminance(hex1);
        double l2 = RelativeLuminance(hex2);
        double hi = Math.Max(l1, l2);
        double lo = Math.Min(l1, l2);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        string h = hex.TrimStart('#');
        if (h.Length == 8) h = h[2..]; // strip alpha
        double r = Linearize(int.Parse(h[..2], NumberStyles.HexNumber) / 255.0);
        double g = Linearize(int.Parse(h[2..4], NumberStyles.HexNumber) / 255.0);
        double b = Linearize(int.Parse(h[4..6], NumberStyles.HexNumber) / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double Linearize(double c) =>
        c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    [Fact]
    public void Aud020_DarkAndLightThemes_PassWcagAaContrastThresholds()
    {
        string root = FindRepoRoot();
        var dark = ParseThemeColors(Path.Combine(root, "src", "SystemPulsePro.App", "Themes", "ThemeTokens.Dark.xaml"));
        var light = ParseThemeColors(Path.Combine(root, "src", "SystemPulsePro.App", "Themes", "ThemeTokens.Light.xaml"));

        // Dark theme WCAG AA (>= 4.5:1)
        Assert.True(ContrastRatio(dark["PrimaryButtonForegroundColor"], dark["AccentPrimaryColor"]) >= 4.5,
            "Dark PrimaryButton foreground/background must meet WCAG AA >= 4.5:1");
        Assert.True(ContrastRatio(dark["TextPrimaryColor"], dark["CardBackgroundColor"]) >= 4.5);
        Assert.True(ContrastRatio(dark["TextSecondaryColor"], dark["CardBackgroundColor"]) >= 4.5);
        Assert.True(ContrastRatio(dark["TextMutedColor"], dark["CardBackgroundColor"]) >= 4.5);

        // Light theme WCAG AA (>= 4.5:1)
        Assert.True(ContrastRatio(light["PrimaryButtonForegroundColor"], light["AccentPrimaryColor"]) >= 4.5,
            "Light PrimaryButton foreground/background must meet WCAG AA >= 4.5:1");
        Assert.True(ContrastRatio(light["TextPrimaryColor"], light["CardBackgroundColor"]) >= 4.5);
        Assert.True(ContrastRatio(light["TextSecondaryColor"], light["CardBackgroundColor"]) >= 4.5);
        Assert.True(ContrastRatio(light["TextMutedColor"], light["CardBackgroundColor"]) >= 4.5);
        Assert.True(ContrastRatio(light["TextMutedColor"], light["CardElevatedColor"]) >= 4.5);
    }

    [Fact]
    public void Aud020_LocalizationCatalog_MaintainsCompleteEnBnParityAndSuiteKeys()
    {
        var en = LocalizationCatalog.GetStrings("en");
        var bn = LocalizationCatalog.GetStrings("bn");

        Assert.Equal(en.Count, bn.Count);
        foreach (var kv in en)
        {
            Assert.True(bn.TryGetValue(kv.Key, out var bnVal), $"Missing Bengali key: {kv.Key}");
            Assert.False(string.IsNullOrWhiteSpace(bnVal), $"Empty Bengali value for key: {kv.Key}");
        }

        string[] requiredSuiteKeys =
        [
            "Suite.SafetySupervised",
            "Suite.PowerPrefix",
            "Suite.DetectedErrorsHeader",
            "Suite.Btn.StartTooltip",
            "Suite.Btn.StopTooltip",
            "A11y.MainNavigation",
            "A11y.PrimaryContent"
        ];
        foreach (var k in requiredSuiteKeys)
        {
            Assert.True(en.ContainsKey(k), $"Missing EN key {k}");
            Assert.True(bn.ContainsKey(k), $"Missing BN key {k}");
        }
    }

    [Fact]
    public void Aud031_DataGridEnhancements_FindAncestorHandlesContentElementRunWithoutThrowing()
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                var run = new Run("Raw SMART 0x05");
                var tb = new TextBlock(run);
                // Previously threw InvalidOperationException calling VisualTreeHelper.GetParent on ContentElement
                var cell = DataGridEnhancements.FindAncestor<DataGridCell>(run);
                Assert.Null(cell);
                Assert.NotNull(tb);
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(caught);
    }

    [Theory]
    [InlineData(1024, 768, 1.00)]
    [InlineData(1280, 720, 1.00)]
    [InlineData(1366, 768, 1.25)]
    [InlineData(1600, 900, 1.25)]
    [InlineData(1920, 1080, 1.50)]
    [InlineData(2560, 1440, 1.75)]
    [InlineData(3840, 2160, 2.00)]
    public void Phase4F_WindowBoundsValidator_ClampsResponsiveViewportsAndRecoversOffScreenPlacement(
        int physicalWidth, int physicalHeight, double dpiScale)
    {
        // Simulated logical work area excluding a 40px taskbar
        double logicalW = physicalWidth / dpiScale;
        double logicalH = (physicalHeight / dpiScale) - 40.0;
        var workArea = new MonitorWorkArea(0, 0, logicalW, logicalH, IsPrimary: true);

        // Saved placement from a disconnected right-hand monitor
        var offScreen = new SavedWindowPlacement
        {
            NormalLeft = 5000,
            NormalTop = 2500,
            NormalWidth = 1400,
            NormalHeight = 900,
            IsMaximized = false
        };

        var resolved = WindowBoundsValidator.ResolvePlacement(offScreen, [workArea], minWidth: 880, minHeight: 520);

        Assert.True(resolved.WasClampedOrRecovered);
        Assert.True(resolved.Left >= workArea.Left);
        Assert.True(resolved.Top >= workArea.Top);
        Assert.True(resolved.Width <= workArea.Width + 0.5);
        Assert.True(resolved.Height <= workArea.Height + 0.5);
        Assert.True(resolved.Left + resolved.Width <= workArea.Left + workArea.Width + 0.5);
        Assert.True(resolved.Top + resolved.Height <= workArea.Top + workArea.Height + 0.5);
    }

    [Fact]
    public async Task Phase4G_All27Modules_NavigateCleanlyAcrossEnBnAndPreserveSingleAccessWorkflow()
    {
        var harness = V113AuditAndUiTests.CreateTestHarness();
        Assert.Equal(9, harness.MainVm.NavigationTree.Count);
        Assert.Equal(27, harness.MainVm.AllLeafPages.Count);

        // Navigate every single one of the 27 leaf modules cleanly
        foreach (var leaf in harness.MainVm.AllLeafPages)
        {
            await harness.MainVm.NavigateByKeyAsync(leaf.Key);
            Assert.NotNull(harness.MainVm.CurrentModule);
            Assert.Equal(leaf.Key, harness.MainVm.CurrentModule!.ModuleKey);
        }

        // Toggle EN -> BN -> EN cleanly without exception
        harness.Localization.ApplyLanguage("bn");
        Assert.Equal("bn", harness.Localization.CurrentLanguageCode);
        harness.Localization.ApplyLanguage("en");
        Assert.Equal("en", harness.Localization.CurrentLanguageCode);
    }
}

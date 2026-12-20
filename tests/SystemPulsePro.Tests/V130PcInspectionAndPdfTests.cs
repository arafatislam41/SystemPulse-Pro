using System.Text;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Export;
using SystemPulsePro.Core.Models;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class V130PcInspectionAndPdfTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"sp_v130_insp_{Guid.NewGuid():N}");

    public V130PcInspectionAndPdfTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void PcInspection_DesktopWithoutBattery_AndCriticalStorageBlocksHealthyVerdict()
    {
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "AMD Ryzen 5 5600", PhysicalCores = 6, LogicalProcessors = 12, TotalLoadPercent = 12, PackageTemperatureC = 45 },
            Gpus = [new GpuMetrics { Name = "NVIDIA GeForce GTX 960", VramTotalMb = 2048, TemperatureC = 32 }],
            Ram = new RamMetrics { TotalPhysicalGb = 32, UsedPhysicalGb = 10, UsagePercent = 31.2 },
            Battery = new BatteryMetrics { HasBattery = false },
            StorageDrives =
            [
                new StorageDriveInfo { Model = "Healthy NVMe", SerialNumber = "SN_NVME_1", MediaKind = StorageMediaKind.NvmeSsd, HealthState = HealthState.Healthy, HealthRemainingPercent = 92 },
                new StorageDriveInfo { Model = "Failing HDD", SerialNumber = "SN_HDD_SECRET", MediaKind = StorageMediaKind.Hdd, HealthState = HealthState.Critical, ReallocatedSectors = 256, PendingSectors = 8 }
            ]
        };
        var inv = new HardwareInventory { ComputerName = "PRIVATE-HOST-99", Manufacturer = "ASUS", Model = "B550M", OsName = "Windows 11" };

        var report = PcInspectionEvaluator.Evaluate(snap, inv);

        // Critical storage MUST prevent healthy Pass overall verdict
        Assert.Equal(InspectionComponentStatus.Critical, report.OverallStatus);
        Assert.NotEmpty(report.CriticalProblems);

        // Desktop without battery MUST be NotApplicable (never Warning/Critical)
        var batteryComp = Assert.Single(report.Components, c => c.Category == "Battery");
        Assert.Equal(InspectionComponentStatus.NotApplicable, batteryComp.Status);

        // Manual tests MUST stay NotTested until explicitly confirmed
        Assert.All(report.Components.Where(c => c.RequiresManualConfirmation), c => Assert.Equal(InspectionComponentStatus.NotTested, c.Status));

        // Privacy redaction ON by default
        Assert.DoesNotContain("PRIVATE-HOST-99", report.Components.First(c => c.Category == "System Identity").Details.First(d => d.Property == "Computer Name").Value);
        Assert.DoesNotContain("SN_HDD_SECRET", report.Components.Last(c => c.Category == "Storage Drive").Details.First(d => d.Property == "Serial Number").Value);
    }

    [Fact]
    public async Task PcInspection_LaptopWithDegradedBattery_GeneratesValidA4PdfAndRedactedExports()
    {
        var snap = new HardwareSnapshot
        {
            Cpu = new CpuMetrics { Name = "Intel Core i7-1360P", PhysicalCores = 12, LogicalProcessors = 16, TotalLoadPercent = 15, PackageTemperatureC = 51 },
            Gpus =
            [
                new GpuMetrics { Name = "Intel Iris Xe", VramTotalMb = 128, TemperatureC = 45 },
                new GpuMetrics { Name = "NVIDIA RTX 4050 Laptop", VramTotalMb = 6144, TemperatureC = 48 }
            ],
            Ram = new RamMetrics { TotalPhysicalGb = 16, UsedPhysicalGb = 8, UsagePercent = 50 },
            Battery = new BatteryMetrics { HasBattery = true, Name = "Li-Ion Pack", DesignCapacityMwh = 60000, FullChargeCapacityMwh = 27000, HealthPercent = 45, WearLevelPercent = 55, ChargePercent = 80 },
            StorageDrives = [new StorageDriveInfo { Model = "NVMe SSD", SerialNumber = "SECRET_SER_999", MediaKind = StorageMediaKind.NvmeSsd, HealthState = HealthState.Healthy, HealthRemainingPercent = 96 }]
        };
        var inv = new HardwareInventory { ComputerName = "LAPTOP-ALICE", Manufacturer = "Lenovo", Model = "ThinkPad", OsName = "Windows 11 Pro" };
        var manual = new ManualHardwareCheckState { Keyboard = InspectionComponentStatus.Pass, KeyboardNotes = "All keys verified." };

        var report = PcInspectionEvaluator.Evaluate(snap, inv, manualChecks: manual, mode: InspectionMode.DetailedReadOnlyAndInteractive);
        Assert.Equal(InspectionComponentStatus.Warning, report.OverallStatus); // Degraded 45% battery health
        Assert.Equal(2, report.Components.Count(c => c.Category == "Graphics (GPU)"));
        Assert.Equal(InspectionComponentStatus.Pass, report.Components.First(c => c.ComponentName == "Keyboard Test").Status);

        string pdfPath = Path.Combine(_tempDir, "inspection.pdf");
        string htmlPath = Path.Combine(_tempDir, "inspection.html");
        string jsonPath = Path.Combine(_tempDir, "inspection.json");
        string csvPath = Path.Combine(_tempDir, "inspection.csv");

        await InspectionPdfReportWriter.ExportPdfAsync(pdfPath, report);
        await InspectionPdfReportWriter.ExportHtmlAsync(htmlPath, report);
        await InspectionPdfReportWriter.ExportJsonAsync(jsonPath, report);
        await InspectionPdfReportWriter.ExportCsvAsync(csvPath, report);

        byte[] pdf = await File.ReadAllBytesAsync(pdfPath);
        string pdfAscii = Encoding.ASCII.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", pdfAscii, StringComparison.Ordinal);
        Assert.Contains("xref", pdfAscii, StringComparison.Ordinal);
        Assert.Contains("%%EOF", pdfAscii, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_SER_999", pdfAscii, StringComparison.Ordinal);
        Assert.DoesNotContain("LAPTOP-ALICE", pdfAscii, StringComparison.Ordinal);

        Assert.True(File.Exists(htmlPath) && new FileInfo(htmlPath).Length > 200);
        Assert.True(File.Exists(jsonPath) && new FileInfo(jsonPath).Length > 200);
        Assert.True(File.Exists(csvPath) && new FileInfo(csvPath).Length > 100);
    }
}

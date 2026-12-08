using System.Runtime.InteropServices;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Evaluates automatic hardware & OS capability compatibility for any user's Windows computer
/// without hardcoding specific vendors, models, or developer-machine assumptions.
/// </summary>
public static class SystemCompatibilityEvaluator
{
    public static IReadOnlyList<OsCompatibilityMatrixRow> GetVerifiedOsCompatibilityMatrix() =>
    [
        new OsCompatibilityMatrixRow(
            "Windows 11 (21H2 – 25H2+)",
            "x64 (AMD64)",
            "Officially Supported (Primary)",
            "Full Standard Mode + Optional Advanced Mode (Admin + Signed PawnIO 2.2.0)",
            "Verified on physical Windows 11 Pro x64 with HVCI Memory Integrity enabled. Bundled smartctl 7.5 x64, NVML, WMI, and DiskSpd fallback supported."),
        new OsCompatibilityMatrixRow(
            "Windows 10 (1809 – 22H2)",
            "x64 (AMD64)",
            "Officially Supported",
            "Full Standard Mode + Optional Advanced Mode (Admin + Signed PawnIO 2.2.0)",
            "Compatible via .NET 10 Desktop Runtime (win-x64), Win32/WMI APIs, Smartmontools 7.5 x64, and PawnIO 2.2.0. Physical Windows 10 verification depends on target system."),
        new OsCompatibilityMatrixRow(
            "Windows 11",
            "ARM64",
            "Experimental / Partial (Not Physically Verified)",
            "Standard Mode via x64 emulation or native .NET 10 ARM64 (WMI, RAM, Storage, Battery); x86 MSR/SuperIO N/A",
            "Windows kernel does not emulate x64 kernel drivers; ARM64 SoCs lack x86 Intel/AMD MSR & SuperIO registers. Bundled smartctl.exe is x64 (runs via Prism emulation). Not advertised as full Advanced Mode."),
        new OsCompatibilityMatrixRow(
            "Windows 10 / 11",
            "x86 (32-bit)",
            "Unsupported for Official Distribution",
            "Not Distributed",
            "Modern PawnIO kernel driver and bundled 64-bit smartctl.exe require 64-bit Windows. Official releases target win-x64 only."),
        new OsCompatibilityMatrixRow(
            "Linux & macOS",
            "x64 / ARM64",
            "Architecture-Ready Core HAL (Not Yet Released)",
            "SystemPulsePro.Core targets platform-agnostic net10.0 (zero WPF/Windows dependencies)",
            "Future Linux (sysfs/hwmon/lm-sensors/smartctl) and macOS (IOKit/SMC) backends can implement Core HAL interfaces without rewriting analytics, parsers, or exporters. Not advertised as available today.")
    ];

    public static string FormatFormFactor(SystemFormFactor formFactor) => formFactor switch
    {
        SystemFormFactor.Desktop => "Desktop PC",
        SystemFormFactor.Laptop => "Laptop / Notebook",
        SystemFormFactor.Workstation => "Workstation",
        SystemFormFactor.MiniPc => "Mini PC / Compact",
        SystemFormFactor.AllInOne => "All-in-One PC",
        SystemFormFactor.Server => "Server",
        SystemFormFactor.Tablet => "Tablet / Convertible",
        _ => "PC (Form Factor Undetected)"
    };

    public static SystemCompatibilityReport Evaluate(
        HardwareSnapshot snapshot,
        HardwareInventory inventory,
        EnvironmentDiagnosticStatus env,
        string? osDescriptionOverride = null,
        string? osArchOverride = null,
        string? procArchOverride = null)
    {
        var osDesc = osDescriptionOverride ?? (!string.IsNullOrWhiteSpace(inventory.OsName) && inventory.OsName != "N/A"
            ? $"{inventory.OsName} (Build {inventory.OsBuild})"
            : RuntimeInformation.OSDescription);
        var osArch = osArchOverride ?? RuntimeInformation.OSArchitecture.ToString();
        var procArch = procArchOverride ?? RuntimeInformation.ProcessArchitecture.ToString();

        var items = new List<SubsystemCompatibilityItem>();

        // 1. OS & Architecture
        bool isX64 = osArch.Contains("X64", StringComparison.OrdinalIgnoreCase) || osArch.Contains("64", StringComparison.OrdinalIgnoreCase) && !osArch.Contains("Arm", StringComparison.OrdinalIgnoreCase);
        bool isArm64 = osArch.Contains("Arm64", StringComparison.OrdinalIgnoreCase);
        items.Add(new SubsystemCompatibilityItem(
            "Operating System & Architecture",
            $"{osDesc} · {osArch}",
            isX64 ? CompatibilitySupportLevel.FullySupported : (isArm64 ? CompatibilitySupportLevel.ExperimentalPartial : CompatibilitySupportLevel.NotPresentOrUnsupported),
            isX64
                ? "64-bit Windows x64 fully supported for Standard Mode and optional Advanced Hardware Mode."
                : (isArm64
                    ? "Windows ARM64 detected: Standard Mode WMI/Storage/Battery telemetry works, but x86 MSR/SuperIO kernel sensors do not apply to ARM64 SoCs."
                    : "32-bit x86 Windows is not supported by official 64-bit packages or modern 64-bit kernel drivers."),
            isX64 ? "No action needed." : "Use 64-bit Windows 10/11 (x64) for full hardware sensor coverage."));

        // 2. Processor (Intel / AMD / Other)
        bool hasCpuKernelSensors = snapshot.Cpu.PackageTemperatureC.HasValue || snapshot.Cpu.PackagePowerWatts.HasValue;
        string cpuVendor = snapshot.Cpu.Vendor;
        items.Add(new SubsystemCompatibilityItem(
            "Processor (CPU)",
            $"{snapshot.Cpu.Name} ({snapshot.Cpu.PhysicalCores?.ToString() ?? "?"}C/{snapshot.Cpu.LogicalProcessors?.ToString() ?? "?"}T)",
            hasCpuKernelSensors
                ? CompatibilitySupportLevel.FullySupported
                : (isArm64 ? CompatibilitySupportLevel.ExperimentalPartial : CompatibilitySupportLevel.RequiresAdvancedMode),
            hasCpuKernelSensors
                ? $"Direct hardware CPU thermal, clock, and power telemetry active ({cpuVendor})."
                : $"Utilization and WMI specs active in Standard Mode. Thermal (Tctl/Tdie or Intel DTS), clocks, voltages, and RAPL/SMU power require optional Advanced Mode (Admin + signed PawnIO).",
            hasCpuKernelSensors ? "No action needed." : "Optional: Install signed PawnIO 2.2.0 and click Restart as Administrator in Sensor Diagnostics."));

        // 3. Graphics (Single & Multi-GPU: NVIDIA / AMD / Intel)
        if (snapshot.Gpus.Count == 0)
        {
            items.Add(new SubsystemCompatibilityItem(
                "Graphics (GPU)",
                "No GPU detected",
                CompatibilitySupportLevel.NotPresentOrUnsupported,
                "No display adapter sensors were enumerated.",
                "Install official NVIDIA, AMD, or Intel display drivers."));
        }
        else
        {
            var gpuNames = string.Join(" + ", snapshot.Gpus.Select(g => g.Name));
            bool anyGpuTelemetry = snapshot.Gpus.Any(g => g.TemperatureC.HasValue || g.PowerWatts.HasValue || g.CoreLoadPercent.HasValue);
            bool anyNvml = snapshot.Gpus.Any(g => g.TelemetrySource.Contains("NVML", StringComparison.OrdinalIgnoreCase));
            items.Add(new SubsystemCompatibilityItem(
                $"Graphics ({snapshot.Gpus.Count} GPU{(snapshot.Gpus.Count > 1 ? "s" : "")})",
                gpuNames,
                anyGpuTelemetry ? CompatibilitySupportLevel.FullySupported : CompatibilitySupportLevel.StandardModeSupported,
                anyGpuTelemetry
                    ? $"Live vendor GPU telemetry active in Standard Mode{(anyNvml ? " with native NVML power limit, PCIe link & throttling" : "")}."
                    : "Detected via Windows WMI; live vendor thermal/power sensors are not exposed by the active display driver.",
                anyGpuTelemetry ? "No action needed." : "Ensure latest vendor GPU driver is installed."));
        }

        // 4. Motherboard & Cooling (ASUS, MSI, Gigabyte, ASRock, OEM)
        string boardLabel = !string.IsNullOrWhiteSpace(inventory.MotherboardProduct) && inventory.MotherboardProduct != "N/A"
            ? $"{inventory.MotherboardManufacturer} {inventory.MotherboardProduct}"
            : snapshot.Motherboard.BoardName;
        bool hasSuperIo = snapshot.Motherboard.IsSuperIoDetected &&
                          (snapshot.Motherboard.Temperatures.Count > 0 || snapshot.Motherboard.Fans.Count > 0 || snapshot.Motherboard.Voltages.Count > 0);
        items.Add(new SubsystemCompatibilityItem(
            "Motherboard & SuperIO Cooling",
            hasSuperIo ? $"{boardLabel} ({snapshot.Motherboard.SuperIoChipName})" : boardLabel,
            hasSuperIo ? CompatibilitySupportLevel.FullySupported : CompatibilitySupportLevel.RequiresAdvancedMode,
            hasSuperIo
                ? $"Read-only SuperIO/EC sensors active ({snapshot.Motherboard.Temperatures.Count} temp, {snapshot.Motherboard.Fans.Count} fan, {snapshot.Motherboard.Voltages.Count} voltage)."
                : "SuperIO/EC motherboard temperatures, case/CPU fans, and voltage rails require optional Advanced Mode (Admin + PawnIO), subject to OEM/EC wiring.",
            hasSuperIo ? "Read-only monitoring active." : "Optional: Enable Advanced Hardware Mode. Note: Some OEM laptops/mini-PCs restrict EC register access."));

        // 5. System Memory (DDR3 / DDR4 / DDR5 / LPDDR)
        var memGen = snapshot.Ram.Modules.FirstOrDefault()?.MemoryType ?? "RAM";
        items.Add(new SubsystemCompatibilityItem(
            "System Memory (RAM)",
            $"{snapshot.Ram.TotalPhysicalGb:F1} GB ({snapshot.Ram.Modules.Count} module(s) · {memGen})",
            CompatibilitySupportLevel.FullySupported,
            "Live usage via Win32 GlobalMemoryStatusEx and SMBIOS module inventory works on DDR3, DDR4, DDR5, and LPDDR without elevation.",
            snapshot.Ram.TemperatureC.HasValue ? "DIMM thermal sensor active." : "DIMM thermal diodes depend on physical module SPD support."));

        // 6. Storage & Partitioning (NVMe, SATA, SAS, USB, GPT/MBR)
        int driveCount = snapshot.StorageDrives.Count;
        int smartCount = snapshot.StorageDrives.Count(d => d.SmartSource.Contains("smartctl", StringComparison.OrdinalIgnoreCase));
        var busSummary = driveCount > 0
            ? string.Join(", ", snapshot.StorageDrives.Select(d => $"{d.MediaKindLabel}/{d.PartitionStyleDisplay}").Distinct())
            : "None detected";
        items.Add(new SubsystemCompatibilityItem(
            "Storage & Partitioning",
            $"{driveCount} drive(s) ({busSummary})",
            smartCount > 0 ? CompatibilitySupportLevel.FullySupported : (driveCount > 0 ? CompatibilitySupportLevel.StandardModeSupported : CompatibilitySupportLevel.NotPresentOrUnsupported),
            smartCount > 0
                ? $"Full SMART health, lifetime stats, and read-only GPT/MBR partition maps active via Smartmontools ({smartCount}/{driveCount} drive(s))."
                : "Windows Storage API fallback active. Bundled smartctl.exe enables full NVMe/SATA/SAS/SAT-USB SMART attributes.",
            smartCount == driveCount ? "No action needed." : "USB enclosures without SAT pass-through or RAID arrays may require vendor storage drivers or Admin elevation."));

        // 7. Firmware & Boot Mode (UEFI / Legacy BIOS)
        items.Add(new SubsystemCompatibilityItem(
            "Firmware & Boot Mode",
            $"{snapshot.ComputerAge.FirmwareBootModeLabel} · BIOS {inventory.BiosVendor} {inventory.BiosVersion}",
            CompatibilitySupportLevel.FullySupported,
            "Supports both UEFI and Legacy BIOS systems with read-only GPT and MBR partition inspection.",
            "No action needed."));

        // 8. Battery & External UPS
        items.Add(new SubsystemCompatibilityItem(
            "Battery / UPS Backup",
            snapshot.Battery.HasBattery
                ? $"{snapshot.Battery.Name} ({(snapshot.Battery.IsUpsDevice ? "External UPS" : "Internal ACPI Battery")})"
                : "AC Power Only (No Battery or UPS Detected)",
            snapshot.Battery.HasBattery ? CompatibilitySupportLevel.FullySupported : CompatibilitySupportLevel.NotPresentOrUnsupported,
            snapshot.Battery.HasBattery
                ? "Live charge, status, health/wear, and runtime telemetry active."
                : "Normal for desktop/workstation PCs without a connected HID/USB UPS. Metrics cleanly show N/A.",
            "No action needed."));

        bool pawnRunning = env.PawnIoDiagnostics?.State == PawnIoDriverState.RunningAccessible;
        bool nvmlActive = snapshot.Gpus.Any(g => g.TelemetrySource.Contains("NVML", StringComparison.OrdinalIgnoreCase));

        string verdict = isX64
            ? (snapshot.ActiveAccessMode == HardwareAccessMode.Advanced
                ? "Compatible — Advanced Hardware Mode active with full kernel & standard telemetry."
                : "Compatible — Standard Mode fully operational. Optional Advanced Hardware Mode available via Admin + signed PawnIO 2.2.0.")
            : (isArm64
                ? "Partially Compatible — Windows ARM64 Standard Mode telemetry supported; x86 kernel sensors unavailable."
                : "Unsupported Architecture — 64-bit Windows 10/11 (x64) is required for official packages.");

        return new SystemCompatibilityReport(
            DateTime.UtcNow,
            AppIdentity.Version,
            osDesc,
            procArch,
            osArch,
            inventory.FormFactor,
            FormatFormFactor(inventory.FormFactor),
            snapshot.ComputerAge.FirmwareBootMode,
            snapshot.ActiveAccessMode,
            env.IsAdministrator,
            pawnRunning,
            env.IsSmartCtlAvailable,
            nvmlActive,
            env.IsHvciEnabled,
            env.IsSecureBootEnabled,
            verdict,
            items,
            GetVerifiedOsCompatibilityMatrix());
    }
}

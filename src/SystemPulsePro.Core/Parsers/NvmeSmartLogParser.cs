// Derived from official CrystalDiskInfo v9.9.5 (https://github.com/hiyohiyo/CrystalDiskInfo)
// NVMeInterpreter.cpp (Copyright Minkyu Kim, MIT License) & AtaSmart.cpp (Copyright 2008-2026 hiyohiyo, MIT License).
// Clean-room C# implementation for SystemPulse Pro (MIT License).

using System.Buffers.Binary;
using System.Text;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Parsers;

public sealed record NvmeIdentifyControllerInfo(
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    string StandardVersion,
    bool SupportsTrim,
    bool SupportsVolatileWriteCache,
    bool HasTemperatureThresholds,
    bool HasThermalManagement);

public sealed record NvmeParsedSmartLog(
    int CriticalWarningFlags,
    double? CompositeTemperatureC,
    double AvailableSparePercent,
    double AvailableSpareThresholdPercent,
    double PercentageUsed,
    double HealthRemainingPercent,
    long DataUnitsRead,
    long DataUnitsWritten,
    long TotalBytesRead,
    long TotalBytesWritten,
    long HostReadCommands,
    long HostWriteCommands,
    long ControllerBusyMinutes,
    long PowerCycles,
    long PowerOnHours,
    long UnsafeShutdowns,
    long MediaErrors,
    long ErrorLogEntries,
    long WarningCompositeTempMinutes,
    long CriticalCompositeTempMinutes,
    IReadOnlyList<double> AdditionalTemperaturesC,
    IReadOnlyList<SmartAttribute> Attributes);

/// <summary>
/// Parses raw 512-byte NVMe SMART / Health Information Log (Log Identifier 0x02) and
/// 4096-byte NVMe Identify Controller (CNS 0x01) buffers identically to CrystalDiskInfo v9.9.5.
/// </summary>
public static class NvmeSmartLogParser
{
    public const int SmartLogLength = 512;
    public const int IdentifyControllerLength = 4096;

    /// <summary>
    /// Parses a 4096-byte NVMe Identify Controller structure per NVMe 1.3/1.4/2.0 &amp; CrystalDiskInfo AtaSmart.cpp.
    /// </summary>
    public static NvmeIdentifyControllerInfo? ParseIdentifyController(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 530)
            return null;

        bool anyNonZero = false;
        for (int i = 0; i < 128; i++)
        {
            if (buffer[i] != 0)
            {
                anyNonZero = true;
                break;
            }
        }
        if (!anyNonZero)
            return null;

        // Offsets per NVMe spec Figure 109 / AtaSmart.h NVME_IDENTIFY_DEVICE:
        // [4..23] Serial Number (20 ASCII), [24..63] Model Number (40 ASCII), [64..71] Firmware Revision (8 ASCII)
        string serial = DecodeAsciiField(buffer.Slice(4, 20));
        string model = DecodeAsciiField(buffer.Slice(24, 40));
        string firmware = DecodeAsciiField(buffer.Slice(64, 8));

        // VER (bytes 80..83): MJR [31:16], MNR [15:8], TER [7:0]
        uint ver = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(80, 4));
        string standardVersion = "NVM Express";
        if (ver != 0)
        {
            uint major = (ver >> 16) & 0xFFFF;
            uint minor = (ver >> 8) & 0xFF;
            uint tertiary = ver & 0xFF;
            standardVersion = tertiary > 0
                ? $"NVM Express {major}.{minor}.{tertiary}"
                : $"NVM Express {major}.{minor}";
        }

        // WCTEMP (266..267), CCTEMP (268..269), MNTMT (324..325), MXTMT (326..327)
        ushort wcTemp = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(266, 2));
        ushort ccTemp = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(268, 2));
        ushort minTmt = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(324, 2));
        ushort maxTmt = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(326, 2));

        // ONCS (520..521): bit 2 = Dataset Management (TRIM/Deallocate)
        ushort oncs = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(520, 2));
        bool supportsTrim = (oncs & (1 << 2)) != 0;

        // VWC (525): bit 0 = Volatile Write Cache present
        bool supportsVwc = (buffer[525] & 0x01) != 0;

        return new NvmeIdentifyControllerInfo(
            Model: string.IsNullOrWhiteSpace(model) ? "NVMe SSD" : model,
            SerialNumber: string.IsNullOrWhiteSpace(serial) ? "N/A" : serial,
            FirmwareVersion: string.IsNullOrWhiteSpace(firmware) ? "N/A" : firmware,
            StandardVersion: standardVersion,
            SupportsTrim: supportsTrim,
            SupportsVolatileWriteCache: supportsVwc,
            HasTemperatureThresholds: wcTemp != 0 || ccTemp != 0,
            HasThermalManagement: minTmt != 0 || maxTmt != 0);
    }

    /// <summary>
    /// Parses a 512-byte NVMe SMART / Health Information Log (LID=0x02) identically to
    /// CrystalDiskInfo NVMeInterpreter.cpp &amp; AtaSmart.cpp lines 133-197.
    /// </summary>
    public static NvmeParsedSmartLog? ParseSmartLog(
        ReadOnlySpan<byte> log,
        bool includeCompositeTempTime = true)
    {
        if (log.Length < SmartLogLength)
            return null;

        bool anyNonZero = false;
        for (int i = 0; i < 200; i++)
        {
            if (log[i] != 0)
            {
                anyNonZero = true;
                break;
            }
        }
        if (!anyNonZero)
            return null;

        int criticalWarning = log[0x00];

        // Composite Temperature in Kelvin (bytes 1..2 LE) -> Celsius = K - 273 (CDI AtaSmart.cpp line 133)
        int rawTempK = BinaryPrimitives.ReadUInt16LittleEndian(log.Slice(0x01, 2));
        double? tempC = (rawTempK > 0 && (rawTempK - 273) is > -40 and <= 200)
            ? rawTempK - 273
            : null;

        double availableSpare = log[0x03];
        double availableSpareThresh = log[0x04];
        double percentageUsed = log[0x05];
        double healthRemaining = Math.Clamp(100.0 - percentageUsed, 0.0, 100.0);

        // Low 64 bits of 128-bit LE NVMe SMART counters (matches CrystalDiskInfo B8toB64le_ptr)
        long dataUnitsRead = ReadClampedInt64Le(log.Slice(0x20, 8));
        long dataUnitsWritten = ReadClampedInt64Le(log.Slice(0x30, 8));
        long hostReadCommands = ReadClampedInt64Le(log.Slice(0x40, 8));
        long hostWriteCommands = ReadClampedInt64Le(log.Slice(0x50, 8));
        long controllerBusyMinutes = ReadClampedInt64Le(log.Slice(0x60, 8));
        long powerCycles = ReadClampedInt64Le(log.Slice(0x70, 8));
        long powerOnHours = ReadClampedInt64Le(log.Slice(0x80, 8));
        long unsafeShutdowns = ReadClampedInt64Le(log.Slice(0x90, 8));
        long mediaErrors = ReadClampedInt64Le(log.Slice(0xA0, 8));
        long errorLogEntries = ReadClampedInt64Le(log.Slice(0xB0, 8));

        long warningTempMinutes = BinaryPrimitives.ReadUInt32LittleEndian(log.Slice(0xC0, 4));
        long criticalTempMinutes = BinaryPrimitives.ReadUInt32LittleEndian(log.Slice(0xC4, 4));

        // 1 Data Unit = 1,000 * 512 bytes = 512,000 bytes (NVMe Spec 5.14.1.2 & CDI AtaSmart.cpp line 154)
        long totalBytesRead = SafeMultiplyBytes(dataUnitsRead, 512_000L);
        long totalBytesWritten = SafeMultiplyBytes(dataUnitsWritten, 512_000L);

        // Temperature Sensors 1..8 (bytes 200..215, 2 bytes each LE Kelvin)
        var extraTemps = new List<double>();
        for (int i = 0; i < 8; i++)
        {
            int k = BinaryPrimitives.ReadUInt16LittleEndian(log.Slice(200 + (i * 2), 2));
            if (k > 0)
            {
                int c = k - 273;
                if (c is > -40 and <= 200)
                    extraTemps.Add(c);
            }
        }

        // Build CrystalDiskInfo-compatible attribute rows (IDs 0x01..0x0F + composite temp time + temp sensors)
        var attrs = new List<SmartAttribute>(20)
        {
            new(0x01, "Critical Warning", null, null, null, criticalWarning, $"0x{criticalWarning:X2}",
                criticalWarning > 0 ? HealthState.Critical : HealthState.Healthy),
            new(0x02, "Composite Temperature", null, null, null, tempC.HasValue ? (long)tempC.Value : null,
                tempC.HasValue ? $"{tempC.Value:F0} °C" : "N/A",
                tempC is >= 75 ? HealthState.Critical : (tempC is >= 62 ? HealthState.Warning : HealthState.Healthy)),
            new(0x03, "Available Spare", null, null, null, (long)availableSpare, $"{availableSpare:F0}%",
                (availableSpareThresh is > 0 and <= 100 && availableSpare < availableSpareThresh)
                    ? HealthState.Critical
                    : (availableSpareThresh is > 0 and < 100 && availableSpare <= availableSpareThresh ? HealthState.Warning : HealthState.Healthy)),
            new(0x04, "Available Spare Threshold", null, null, null, (long)availableSpareThresh, $"{availableSpareThresh:F0}%", HealthState.Healthy),
            new(0x05, "Percentage Used", null, null, null, (long)percentageUsed, $"{percentageUsed:F0}%",
                percentageUsed >= 92 ? HealthState.Critical : (percentageUsed >= 80 ? HealthState.Warning : HealthState.Healthy)),
            new(0x06, "Data Units Read", null, null, null, dataUnitsRead,
                $"{dataUnitsRead:N0} ({MetricFormatter.FormatBytes(totalBytesRead)})", HealthState.Healthy),
            new(0x07, "Data Units Written", null, null, null, dataUnitsWritten,
                $"{dataUnitsWritten:N0} ({MetricFormatter.FormatBytes(totalBytesWritten)})", HealthState.Healthy),
            new(0x08, "Host Read Commands", null, null, null, hostReadCommands, hostReadCommands.ToString("N0"), HealthState.Healthy),
            new(0x09, "Host Write Commands", null, null, null, hostWriteCommands, hostWriteCommands.ToString("N0"), HealthState.Healthy),
            new(0x0A, "Controller Busy Time", null, null, null, controllerBusyMinutes, $"{controllerBusyMinutes:N0} min", HealthState.Healthy),
            new(0x0B, "Power Cycles", null, null, null, powerCycles, powerCycles.ToString("N0"), HealthState.Healthy),
            new(0x0C, "Power-On Hours", null, null, null, powerOnHours, $"{powerOnHours:N0} hrs", HealthState.Healthy),
            new(0x0D, "Unsafe Shutdowns", null, null, null, unsafeShutdowns, unsafeShutdowns.ToString("N0"), HealthState.Healthy),
            new(0x0E, "Media and Data Integrity Errors", null, null, null, mediaErrors, mediaErrors.ToString("N0"),
                mediaErrors > 0 ? HealthState.Critical : HealthState.Healthy),
            new(0x0F, "Number of Error Information Log Entries", null, null, null, errorLogEntries, errorLogEntries.ToString("N0"),
                errorLogEntries > 10 ? HealthState.Warning : HealthState.Healthy)
        };

        if (includeCompositeTempTime)
        {
            attrs.Add(new(0x10, "Warning Composite Temperature Time", null, null, null, warningTempMinutes, $"{warningTempMinutes:N0} min",
                warningTempMinutes > 0 ? HealthState.Warning : HealthState.Healthy));
            attrs.Add(new(0x11, "Critical Composite Temperature Time", null, null, null, criticalTempMinutes, $"{criticalTempMinutes:N0} min",
                criticalTempMinutes > 0 ? HealthState.Critical : HealthState.Healthy));
        }

        for (int i = 0; i < extraTemps.Count; i++)
        {
            double tv = extraTemps[i];
            attrs.Add(new(0x12 + i, $"Temperature Sensor {i + 1}", null, null, null, (long)tv, $"{tv:F0} °C",
                tv >= 75 ? HealthState.Critical : (tv >= 62 ? HealthState.Warning : HealthState.Healthy)));
        }

        return new NvmeParsedSmartLog(
            criticalWarning,
            tempC,
            availableSpare,
            availableSpareThresh,
            percentageUsed,
            healthRemaining,
            dataUnitsRead,
            dataUnitsWritten,
            totalBytesRead,
            totalBytesWritten,
            hostReadCommands,
            hostWriteCommands,
            controllerBusyMinutes,
            powerCycles,
            powerOnHours,
            unsafeShutdowns,
            mediaErrors,
            errorLogEntries,
            warningTempMinutes,
            criticalTempMinutes,
            extraTemps,
            attrs);
    }

    /// <summary>
    /// Builds a complete CrystalDiskInfo-equivalent StorageDriveInfo directly from native Windows
    /// IOCTL_STORAGE_QUERY_PROPERTY NVMe buffers without requiring an external CLI binary.
    /// </summary>
    public static StorageDriveInfo BuildDriveInfo(
        int diskIndex,
        NvmeParsedSmartLog smart,
        NvmeIdentifyControllerInfo? identify = null,
        string? currentTransferMode = null,
        string? maxTransferMode = null,
        long? capacityBytes = null)
    {
        string model = identify?.Model ?? $"NVMe PhysicalDrive{diskIndex}";
        string manufacturer = SmartCtlJsonParser.InferManufacturerFromModel(model);

        var features = new List<string> { "S.M.A.R.T." };
        if (identify?.SupportsTrim == true) features.Add("TRIM");
        if (identify?.SupportsVolatileWriteCache == true) features.Add("VolatileWriteCache");

        var (overallHealth, healthSummary) = SmartCtlJsonParser.EvaluateDriveHealth(
            smartPassed: smart.CriticalWarningFlags == 0 && smart.MediaErrors == 0,
            criticalWarning: smart.CriticalWarningFlags,
            mediaErrors: smart.MediaErrors,
            reallocated: null,
            pending: null,
            uncorrectable: null,
            wearUsed: smart.PercentageUsed,
            tempC: smart.CompositeTemperatureC,
            mediaKind: StorageMediaKind.NvmeSsd);

        var warnings = SmartCtlJsonParser.BuildSmartWarnings(
            smartPassed: smart.CriticalWarningFlags == 0,
            criticalWarning: smart.CriticalWarningFlags,
            mediaErrors: smart.MediaErrors,
            reallocated: null,
            pending: null,
            uncorrectable: null,
            wearUsed: smart.PercentageUsed,
            tempC: smart.CompositeTemperatureC,
            mediaKind: StorageMediaKind.NvmeSsd,
            attributes: smart.Attributes);

        var drive = new StorageDriveInfo
        {
            DiskIndex = diskIndex,
            DeviceId = $@"\\.\PhysicalDrive{diskIndex}",
            Manufacturer = manufacturer,
            Model = model,
            SerialNumber = identify?.SerialNumber ?? "N/A",
            FirmwareVersion = identify?.FirmwareVersion ?? "N/A",
            InterfaceBus = "NVM Express",
            MediaKind = StorageMediaKind.NvmeSsd,
            CapacityBytes = capacityBytes,
            TemperatureC = smart.CompositeTemperatureC,
            AdditionalTemperaturesC = smart.AdditionalTemperaturesC,
            WearLevelUsedPercent = smart.PercentageUsed,
            HealthRemainingPercent = smart.HealthRemainingPercent,
            AvailableSparePercent = smart.AvailableSparePercent,
            AvailableSpareThresholdPercent = smart.AvailableSpareThresholdPercent,
            PowerOnHours = smart.PowerOnHours,
            PowerCycleCount = smart.PowerCycles,
            UnsafeShutdowns = smart.UnsafeShutdowns,
            TotalBytesRead = smart.TotalBytesRead,
            TotalBytesWritten = smart.TotalBytesWritten,
            HostReadCommands = smart.HostReadCommands,
            HostWriteCommands = smart.HostWriteCommands,
            ControllerBusyMinutes = smart.ControllerBusyMinutes,
            WarningCompositeTempMinutes = smart.WarningCompositeTempMinutes,
            CriticalCompositeTempMinutes = smart.CriticalCompositeTempMinutes,
            MediaErrors = smart.MediaErrors,
            ErrorLogEntries = smart.ErrorLogEntries,
            CriticalWarningFlags = smart.CriticalWarningFlags,
            SmartOverallPassed = smart.CriticalWarningFlags == 0,
            CurrentTransferMode = string.IsNullOrWhiteSpace(currentTransferMode) ? "N/A" : currentTransferMode,
            MaxTransferMode = string.IsNullOrWhiteSpace(maxTransferMode) ? "N/A" : maxTransferMode,
            StandardVersion = identify?.StandardVersion ?? "NVM Express",
            SupportedFeatures = string.Join(", ", features),
            SmartSource = "Native NVMe StorageQuery (CrystalDiskInfo-compatible)",
            HealthState = overallHealth,
            HealthSummary = healthSummary,
            SmartWarnings = warnings,
            SmartAttributes = smart.Attributes
        };

        return CrystalDiskInfoSmartEvaluator.EnrichDrive(drive);
    }

    private static string DecodeAsciiField(ReadOnlySpan<byte> slice)
    {
        var sb = new StringBuilder(slice.Length);
        foreach (byte b in slice)
        {
            if (b == 0) break;
            if (b is >= 0x20 and <= 0x7E)
                sb.Append((char)b);
        }
        return sb.ToString().Trim();
    }

    private static long ReadClampedInt64Le(ReadOnlySpan<byte> slice)
    {
        ulong raw = BinaryPrimitives.ReadUInt64LittleEndian(slice);
        return raw > long.MaxValue ? long.MaxValue : (long)raw;
    }

    private static long SafeMultiplyBytes(long units, long multiplier)
    {
        if (units <= 0) return 0;
        try { return checked(units * multiplier); }
        catch (OverflowException) { return long.MaxValue; }
    }
}

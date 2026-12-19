// Derived from official CrystalDiskInfo v9.9.5 (https://github.com/hiyohiyo/CrystalDiskInfo)
// AtaSmart.cpp (Copyright 2008-2026 hiyohiyo / Noriyuki Miyazaki, MIT License)
// & SlotSpeedGetter.cpp (Copyright Minkyu Kim, MIT License).
// Clean-room C# implementation for SystemPulse Pro (MIT License).

using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

public sealed record CrystalDiskHealthEvaluation(
    CrystalDiskHealthStatus Status,
    string Label,
    CrystalDiskSsdVendor VendorSchema,
    double? CalibratedLifePercent,
    double? CalibratedWearPercent,
    long? CalibratedBytesWritten,
    long? CalibratedBytesRead,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Upstream CrystalDiskInfo v9.9.5-equivalent SMART vendor classifier, vendor-specific SSD life /
/// host data volume interpreter, Power-On Hours time-unit normalizer, transfer-mode formatter,
/// and disk health status evaluator (CAtaSmart::CheckDiskStatus).
/// </summary>
public static class CrystalDiskInfoSmartEvaluator
{
    public const int DefaultThreshold05 = 1;
    public const int DefaultThresholdC5 = 1;
    public const int DefaultThresholdC6 = 1;
    public const int DefaultThresholdFf = 10;

    /// <summary>
    /// Classifies a physical drive into CrystalDiskInfo's vendor SMART schema table
    /// (AtaSmart.cpp lines 4147-4367) so vendor-specific SSD Life and Host Read/Write counters
    /// are decoded with matching units.
    /// </summary>
    public static CrystalDiskSsdVendor ClassifyVendor(
        StorageMediaKind mediaKind,
        string? model,
        IReadOnlyList<SmartAttribute>? attributes = null)
    {
        if (mediaKind == StorageMediaKind.NvmeSsd)
            return CrystalDiskSsdVendor.Nvme;

        if (mediaKind != StorageMediaKind.SataSsd)
            return CrystalDiskSsdVendor.HddGeneral;

        string m = (model ?? string.Empty).Trim().ToUpperInvariant();
        if (m.Contains("SAMSUNG") || m.StartsWith("MZ")) return CrystalDiskSsdVendor.Samsung;
        if (m.Contains("INTEL") && (m.Contains("SSDSC2B") || m.Contains("SSDSC2K") || m.Contains("DC "))) return CrystalDiskSsdVendor.IntelDc;
        if (m.Contains("INTEL") || m.Contains("SOLIDIGM")) return CrystalDiskSsdVendor.Intel;
        if (m.Contains("CRUCIAL") || m.Contains("MICRON") || (m.StartsWith("CT") && m.Length > 2 && char.IsDigit(m[2])))
            return CrystalDiskSsdVendor.Micron;
        if (m.Contains("SANDISK")) return CrystalDiskSsdVendor.SanDisk;
        if (m.Contains("WDC") || m.StartsWith("WD ") || m.StartsWith("WD_")) return CrystalDiskSsdVendor.Wdc;
        if (m.Contains("KINGSTON")) return CrystalDiskSsdVendor.Kingston;
        if (m.Contains("HYNIX") || m.StartsWith("HFS") || m.StartsWith("SC3") || m.StartsWith("SH9")) return CrystalDiskSsdVendor.SKhynix;
        if (m.Contains("KIOXIA")) return CrystalDiskSsdVendor.Kioxia;
        if (m.Contains("TOSHIBA")) return CrystalDiskSsdVendor.Toshiba;
        if (m.Contains("CORSAIR")) return CrystalDiskSsdVendor.Corsair;
        if (m.Contains("PLEXTOR")) return CrystalDiskSsdVendor.Plextor;
        if (m.Contains("OCZ")) return m.Contains("VECTOR") ? CrystalDiskSsdVendor.OczVector : CrystalDiskSsdVendor.Ocz;
        if (m.Contains("SEAGATE") || (m.StartsWith("ST") && m.Length > 2 && char.IsDigit(m[2])) || m.StartsWith("ZA"))
            return CrystalDiskSsdVendor.Seagate;
        if (m.Contains("ADATA") && m.Contains("INDUSTRIAL")) return CrystalDiskSsdVendor.AdataIndustrial;
        if (m.Contains("PHISON")) return CrystalDiskSsdVendor.Phison;
        if (m.Contains("REALTEK")) return CrystalDiskSsdVendor.Realtek;
        if (m.Contains("APACER")) return CrystalDiskSsdVendor.Apacer;
        if (m.Contains("YMTC")) return CrystalDiskSsdVendor.Ymtc;
        if (m.Contains("SSSTC")) return CrystalDiskSsdVendor.Ssstc;
        if (m.Contains("MARVELL")) return CrystalDiskSsdVendor.Marvell;
        if (m.Contains("JMICRON")) return CrystalDiskSsdVendor.JMicron;
        if (m.Contains("MAXIOTEK")) return CrystalDiskSsdVendor.Maxiotek;
        if (m.Contains("MTRON")) return CrystalDiskSsdVendor.Mtron;
        if (m.Contains("INDILINX")) return CrystalDiskSsdVendor.Indilinx;

        // Infer SiliconMotion / SandForce / Phison from characteristic SMART attribute signatures
        if (attributes is { Count: > 0 })
        {
            bool hasA9 = attributes.Any(a => a.Id == 0xA9);
            bool hasE7 = attributes.Any(a => a.Id == 0xE7);
            bool hasCA = attributes.Any(a => a.Id == 0xCA);
            bool hasE9 = attributes.Any(a => a.Id == 0xE9);
            if (hasCA) return CrystalDiskSsdVendor.Micron;
            if (hasE7) return CrystalDiskSsdVendor.SandForce;
            if (hasA9) return CrystalDiskSsdVendor.SiliconMotion;
            if (hasE9) return CrystalDiskSsdVendor.Intel;
        }

        return CrystalDiskSsdVendor.SsdGeneral;
    }

    public static bool IsSamsungEnterpriseModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;
        string m = model.ToUpperInvariant();
        return m.Contains("PM863") || m.Contains("SM863") || m.Contains("PM883") ||
               m.Contains("PM893") || m.Contains("SM883") || m.Contains("DCT");
    }

    /// <summary>
    /// Extracts vendor-calibrated SSD remaining life (0..100%) matching CrystalDiskInfo AtaSmart.cpp lines 4370-4480.
    /// </summary>
    public static double? ExtractVendorCalibratedLifePercent(
        CrystalDiskSsdVendor vendor,
        string? model,
        IReadOnlyList<SmartAttribute> attributes,
        double? existingHealthRemaining = null)
    {
        // Mechanical HDDs do not have a standardized manufacturer-supported endurance percentage;
        // never fabricate or pass through an arbitrary HDD health percentage.
        if (vendor == CrystalDiskSsdVendor.HddGeneral)
            return null;
        if (vendor == CrystalDiskSsdVendor.Unknown)
            return existingHealthRemaining;

        if (vendor == CrystalDiskSsdVendor.Nvme)
        {
            if (existingHealthRemaining.HasValue)
                return Math.Clamp(existingHealthRemaining.Value, 0, 100);
            var pctUsed = attributes.FirstOrDefault(a => a.Id == 0x05)?.RawValue;
            return pctUsed.HasValue ? Math.Clamp(100.0 - pctUsed.Value, 0, 100) : null;
        }

        foreach (var attr in attributes)
        {
            int id = attr.Id;
            if (id == 0xB1 && vendor == CrystalDiskSsdVendor.Samsung && !IsSamsungEnterpriseModel(model) && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xE9 && (vendor is CrystalDiskSsdVendor.Intel or CrystalDiskSsdVendor.Ocz or CrystalDiskSsdVendor.OczVector or CrystalDiskSsdVendor.SKhynix
                               || (vendor == CrystalDiskSsdVendor.Samsung && IsSamsungEnterpriseModel(model)))
                && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xCA && vendor is CrystalDiskSsdVendor.Micron or CrystalDiskSsdVendor.MicronMu03 or CrystalDiskSsdVendor.IntelDc or CrystalDiskSsdVendor.SiliconMotionCvc)
            {
                if (attr.Name.Contains("Used", StringComparison.OrdinalIgnoreCase) && attr.RawValue is >= 0 and <= 255)
                    return Math.Clamp(100.0 - (attr.RawValue.Value & 0xFF), 0, 100);
                if (attr.CurrentValue is >= 0 and <= 100)
                    return attr.CurrentValue.Value;
            }

            if (id == 0xE7 && vendor is CrystalDiskSsdVendor.SandForce or CrystalDiskSsdVendor.Corsair or CrystalDiskSsdVendor.Kingston
                    or CrystalDiskSsdVendor.SKhynix or CrystalDiskSsdVendor.Realtek or CrystalDiskSsdVendor.SanDisk or CrystalDiskSsdVendor.Ssstc
                    or CrystalDiskSsdVendor.Apacer or CrystalDiskSsdVendor.Phison or CrystalDiskSsdVendor.JMicron or CrystalDiskSsdVendor.Maxiotek
                    or CrystalDiskSsdVendor.Ymtc or CrystalDiskSsdVendor.AdataIndustrial
                && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xA9 && vendor is CrystalDiskSsdVendor.Realtek or CrystalDiskSsdVendor.SiliconMotion or CrystalDiskSsdVendor.Kingston
                && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xAD && vendor == CrystalDiskSsdVendor.Kioxia && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xE8 && vendor == CrystalDiskSsdVendor.Plextor && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xD1 && vendor == CrystalDiskSsdVendor.Indilinx && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            if (id == 0xBB && vendor == CrystalDiskSsdVendor.Mtron && attr.CurrentValue is >= 0 and <= 100)
                return attr.CurrentValue.Value;

            // WDC / SanDisk 0xE6 raw-byte wear decoding (AtaSmart.cpp lines 4405-4434 & 5648-5688)
            if (id == 0xE6 && vendor is CrystalDiskSsdVendor.Wdc or CrystalDiskSsdVendor.SanDisk && attr.RawValue.HasValue)
            {
                long raw = attr.RawValue.Value;
                int rawByte0 = (int)(raw & 0xFF);
                int rawByte1 = (int)((raw >> 8) & 0xFF);
                string upperModel = (model ?? string.Empty).ToUpperInvariant();
                bool isSanDisk01Model = upperModel.Contains("SDSSDP") || upperModel.Contains("SDSSDRC");

                int life = isSanDisk01Model
                    ? 100 - ((rawByte1 * 256 + rawByte0) / 100)
                    : 100 - rawByte1;
                return Math.Clamp(life, 0, 100);
            }
        }

        return existingHealthRemaining;
    }

    /// <summary>
    /// Decodes vendor-specific ATA Host Writes (0xF1/0xE1/0xEB) and Host Reads (0xF2) into bytes
    /// per CrystalDiskInfo AtaSmart.cpp lines 4518-4700 when smartctl omitted an explicit unit token.
    /// </summary>
    public static (long? BytesWritten, long? BytesRead) ExtractVendorCalibratedHostDataBytes(
        CrystalDiskSsdVendor vendor,
        IReadOnlyList<SmartAttribute> attributes,
        long? existingWritten = null,
        long? existingRead = null)
    {
        if (vendor is CrystalDiskSsdVendor.Nvme or CrystalDiskSsdVendor.HddGeneral or CrystalDiskSsdVendor.Unknown)
            return (existingWritten, existingRead);

        long? written = existingWritten;
        long? read = existingRead;

        const long GiB = 1024L * 1024L * 1024L;
        const long MiB32 = 32L * 1024L * 1024L;

        foreach (var attr in attributes)
        {
            if (attr.RawValue is not > 0) continue;
            long raw = attr.RawValue.Value;

            if (!written.HasValue && attr.Id is 0xE1 or 0xEB && vendor is CrystalDiskSsdVendor.Intel or CrystalDiskSsdVendor.IntelDc)
            {
                written = SafeMul(raw, MiB32);
            }
            else if (!written.HasValue && attr.Id == 0xF1)
            {
                written = vendor switch
                {
                    CrystalDiskSsdVendor.Intel or CrystalDiskSsdVendor.Toshiba or CrystalDiskSsdVendor.Kioxia
                        or CrystalDiskSsdVendor.SiliconMotion or CrystalDiskSsdVendor.Plextor => SafeMul(raw, MiB32),
                    CrystalDiskSsdVendor.Samsung or CrystalDiskSsdVendor.Apacer or CrystalDiskSsdVendor.JMicron
                        or CrystalDiskSsdVendor.SanDisk => SafeMul(raw, 512L),
                    CrystalDiskSsdVendor.SandForce or CrystalDiskSsdVendor.Kingston or CrystalDiskSsdVendor.Corsair
                        or CrystalDiskSsdVendor.Wdc or CrystalDiskSsdVendor.SKhynix or CrystalDiskSsdVendor.Phison
                        or CrystalDiskSsdVendor.Realtek or CrystalDiskSsdVendor.Seagate or CrystalDiskSsdVendor.Marvell
                        or CrystalDiskSsdVendor.Maxiotek or CrystalDiskSsdVendor.Ymtc or CrystalDiskSsdVendor.MicronMu03
                        or CrystalDiskSsdVendor.Ssstc => SafeMul(raw, GiB),
                    _ => null
                };
            }
            else if (!read.HasValue && attr.Id == 0xF2)
            {
                read = vendor switch
                {
                    CrystalDiskSsdVendor.Intel or CrystalDiskSsdVendor.Toshiba or CrystalDiskSsdVendor.Kioxia
                        or CrystalDiskSsdVendor.SiliconMotion or CrystalDiskSsdVendor.Plextor => SafeMul(raw, MiB32),
                    CrystalDiskSsdVendor.Samsung or CrystalDiskSsdVendor.Apacer or CrystalDiskSsdVendor.JMicron
                        or CrystalDiskSsdVendor.SanDisk => SafeMul(raw, 512L),
                    CrystalDiskSsdVendor.SandForce or CrystalDiskSsdVendor.Kingston or CrystalDiskSsdVendor.Corsair
                        or CrystalDiskSsdVendor.Wdc or CrystalDiskSsdVendor.SKhynix or CrystalDiskSsdVendor.Phison
                        or CrystalDiskSsdVendor.Realtek or CrystalDiskSsdVendor.Seagate or CrystalDiskSsdVendor.Marvell
                        or CrystalDiskSsdVendor.Maxiotek or CrystalDiskSsdVendor.Ymtc or CrystalDiskSsdVendor.MicronMu03
                        or CrystalDiskSsdVendor.Ssstc => SafeMul(raw, GiB),
                    _ => null
                };
            }
        }

        return (written, read);
    }

    /// <summary>
    /// Normalizes raw ATA Attribute 0x09 Power-On counter using CrystalDiskInfo's model/firmware
    /// time-unit rules (AtaSmart.cpp::GetTimeUnitType &amp; GetPowerOnHours lines 12862-13050).
    /// </summary>
    public static long NormalizeAtaPowerOnHours(long rawValue, string? model, string? firmware, string? transferMode = null)
    {
        if (rawValue <= 0) return rawValue;
        string m = (model ?? string.Empty).Trim().ToUpperInvariant();
        bool isSata300OrFaster = transferMode is not null &&
            (transferMode.Contains("SATA/300", StringComparison.OrdinalIgnoreCase) ||
             transferMode.Contains("SATA/600", StringComparison.OrdinalIgnoreCase) ||
             transferMode.Contains("PCIe", StringComparison.OrdinalIgnoreCase));

        if (m.StartsWith("HITACHI_DK"))
            return rawValue / 60;

        if (m.StartsWith("MAXTOR") && !isSata300OrFaster &&
            !m.StartsWith("MAXTOR 6H") && !m.StartsWith("MAXTOR 7H500") &&
            !m.StartsWith("MAXTOR 6L0") && !m.StartsWith("MAXTOR 4K"))
            return rawValue / 60;

        if (m.StartsWith("SAMSUNG") && !isSata300OrFaster &&
            (m.StartsWith("SAMSUNG SV") || m.StartsWith("SAMSUNG SP") ||
             m.StartsWith("SAMSUNG HM") || m.StartsWith("SAMSUNG MP")))
            return rawValue / 120;

        if (m.StartsWith("FUJITSU") && !isSata300OrFaster && rawValue > 500_000)
            return rawValue / 3600;

        return rawValue;
    }

    /// <summary>
    /// Formats PCIe link generation and lane width identically to CrystalDiskInfo SlotSpeedGetter.cpp.
    /// </summary>
    public static string FormatPcieLink(int? specVersion, int? linkWidth) =>
        (specVersion is > 0 && linkWidth is > 0)
            ? $"PCIe {specVersion.Value}.0 x{linkWidth.Value}"
            : "----";

    /// <summary>
    /// Maps smartctl / ATA SATA speed strings (e.g. "6.0 Gb/s", "3.0 Gb/s", "1.5 Gb/s") to
    /// CrystalDiskInfo transfer mode labels ("SATA/600", "SATA/300", "SATA/150").
    /// </summary>
    public static string FormatSataSpeed(string? speedText)
    {
        if (string.IsNullOrWhiteSpace(speedText)) return "N/A";
        if (speedText.Contains("6.0", StringComparison.OrdinalIgnoreCase) || speedText.Contains("600", StringComparison.OrdinalIgnoreCase))
            return "SATA/600";
        if (speedText.Contains("3.0", StringComparison.OrdinalIgnoreCase) || speedText.Contains("300", StringComparison.OrdinalIgnoreCase))
            return "SATA/300";
        if (speedText.Contains("1.5", StringComparison.OrdinalIgnoreCase) || speedText.Contains("150", StringComparison.OrdinalIgnoreCase))
            return "SATA/150";
        return speedText.Trim();
    }

    /// <summary>
    /// Exact C# implementation of CrystalDiskInfo v9.9.5 CAtaSmart::CheckDiskStatus (AtaSmart.cpp lines 12522-12830).
    /// </summary>
    public static CrystalDiskHealthEvaluation Evaluate(
        StorageDriveInfo drive,
        int threshold05 = DefaultThreshold05,
        int thresholdC5 = DefaultThresholdC5,
        int thresholdC6 = DefaultThresholdC6,
        int thresholdFf = DefaultThresholdFf)
    {
        var vendor = ClassifyVendor(drive.MediaKind, drive.Model, drive.SmartAttributes);
        var calibratedLife = ExtractVendorCalibratedLifePercent(vendor, drive.Model, drive.SmartAttributes, drive.HealthRemainingPercent);
        double? calibratedWear = calibratedLife.HasValue ? Math.Clamp(100.0 - calibratedLife.Value, 0, 100) : drive.WearLevelUsedPercent;
        var (calWritten, calRead) = ExtractVendorCalibratedHostDataBytes(vendor, drive.SmartAttributes, drive.TotalBytesWritten, drive.TotalBytesRead);
        var reasons = new List<string>();

        // 1. NVMe Health Logic (AtaSmart.cpp lines 12530-12566)
        if (vendor == CrystalDiskSsdVendor.Nvme)
        {
            string m = drive.Model ?? string.Empty;
            if (m.StartsWith("Parallels", StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith("VMware", StringComparison.OrdinalIgnoreCase) ||
                m.StartsWith("QEMU", StringComparison.OrdinalIgnoreCase))
            {
                return BuildEval(CrystalDiskHealthStatus.Unknown, vendor, calibratedLife, calibratedWear, calWritten, calRead,
                    ["Virtual NVMe controller does not expose physical NAND health."]);
            }

            if (drive.CriticalWarningFlags is > 0)
            {
                reasons.Add($"NVMe Critical Warning active (0x{drive.CriticalWarningFlags:X2})");
                return BuildEval(CrystalDiskHealthStatus.Bad, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
            }

            if (drive.AvailableSparePercent.HasValue &&
                drive.AvailableSpareThresholdPercent is > 0 and <= 100)
            {
                if (drive.AvailableSparePercent.Value < drive.AvailableSpareThresholdPercent.Value)
                {
                    reasons.Add($"Available Spare ({drive.AvailableSparePercent:F0}%) below threshold ({drive.AvailableSpareThresholdPercent:F0}%)");
                    return BuildEval(CrystalDiskHealthStatus.Bad, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
                }
                if (Math.Abs(drive.AvailableSparePercent.Value - drive.AvailableSpareThresholdPercent.Value) < 0.01 &&
                    drive.AvailableSpareThresholdPercent.Value < 100)
                {
                    reasons.Add($"Available Spare ({drive.AvailableSparePercent:F0}%) reached threshold ({drive.AvailableSpareThresholdPercent:F0}%)");
                    return BuildEval(CrystalDiskHealthStatus.Caution, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
                }
            }

            if (calibratedLife.HasValue)
            {
                if (calibratedLife.Value <= 0)
                {
                    reasons.Add("NVMe endurance exhausted (0% remaining)");
                    return BuildEval(CrystalDiskHealthStatus.Bad, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
                }
                if (calibratedLife.Value <= thresholdFf)
                {
                    reasons.Add($"NVMe remaining life ({calibratedLife.Value:F0}%) <= caution threshold ({thresholdFf}%)");
                    return BuildEval(CrystalDiskHealthStatus.Caution, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
                }
                return BuildEval(CrystalDiskHealthStatus.Good, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
            }

            return BuildEval(
                drive.SmartOverallPassed == true ? CrystalDiskHealthStatus.Good :
                drive.SmartOverallPassed == false ? CrystalDiskHealthStatus.Bad : CrystalDiskHealthStatus.Unknown,
                vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
        }

        // 2. ATA / SATA HDD & SSD Logic (AtaSmart.cpp lines 12568-12830)
        if (drive.SmartAttributes.Count == 0)
        {
            var fallbackStatus = drive.SmartOverallPassed == false
                ? CrystalDiskHealthStatus.Bad
                : CrystalDiskHealthStatus.Unknown;
            return BuildEval(fallbackStatus, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
        }

        bool isSsd = drive.MediaKind is StorageMediaKind.SataSsd or StorageMediaKind.NvmeSsd;
        int errorCount = 0;
        int cautionCount = 0;
        bool flagUnknown = true;
        var seenIds = new HashSet<int>();

        foreach (var attr in drive.SmartAttributes)
        {
            // Duplicate attribute ID guard (AtaSmart.cpp line 12593)
            if (attr.Id != 0 && !seenIds.Add(attr.Id))
            {
                return BuildEval(CrystalDiskHealthStatus.Unknown, vendor, calibratedLife, calibratedWear, calWritten, calRead,
                    [$"Duplicate SMART attribute ID 0x{attr.Id:X2}"]);
            }

            // Workarounds from AtaSmart.cpp lines 12599-12612
            bool isSandForceReadErrBug = vendor == CrystalDiskSsdVendor.SandForce && attr.Id == 0x01 &&
                                         attr.CurrentValue == 0 && (attr.RawValue ?? 0) == 0;
            bool isTempThresholdBug = attr.Id == 0xC2;

            if (!isSandForceReadErrBug && !isTempThresholdBug &&
                attr.Threshold is > 0 && attr.CurrentValue.HasValue && attr.CurrentValue.Value < attr.Threshold.Value)
            {
                if (isSsd || IsCrystalDiskCriticalHddAttribute(attr.Id))
                {
                    errorCount++;
                    reasons.Add($"SMART 0x{attr.Id:X2} ({attr.Name}) below threshold ({attr.CurrentValue} < {attr.Threshold})");
                }
            }

            if (isSsd && attr.Threshold is > 0)
                flagUnknown = false;

            // HDD Caution Sectors: 0x05 Reallocated, 0xC5 Pending, 0xC6 Offline Uncorrectable (AtaSmart.cpp lines 12646-12682)
            if (attr.Id is 0x05 or 0xC5 or 0xC6)
            {
                if (!isSsd)
                {
                    flagUnknown = false;
                    if (attr.RawValue.HasValue)
                    {
                        uint low32 = unchecked((uint)(attr.RawValue.Value & 0xFFFFFFFFL));
                        if (low32 != 0xFFFFFFFFu)
                        {
                            int raw16 = (int)(low32 & 0xFFFFu);
                            int th = attr.Id switch
                            {
                                0x05 => threshold05,
                                0xC5 => thresholdC5,
                                _ => thresholdC6
                            };
                            if (th > 0 && raw16 >= th)
                            {
                                cautionCount++;
                                reasons.Add($"SMART 0x{attr.Id:X2} ({attr.Name}) raw={raw16} >= caution threshold ({th})");
                            }
                        }
                    }
                }
            }
        }

        // SSD Remaining Life evaluation (AtaSmart.cpp lines 12684-12792)
        if (isSsd && calibratedLife.HasValue)
        {
            flagUnknown = false;
            if (calibratedLife.Value <= 0)
            {
                errorCount++;
                reasons.Add("SSD remaining endurance reached 0%");
            }
            else if (calibratedLife.Value <= thresholdFf)
            {
                cautionCount++;
                reasons.Add($"SSD remaining life ({calibratedLife.Value:F0}%) <= caution threshold ({thresholdFf}%)");
            }
        }

        if (drive.SmartOverallPassed == false)
        {
            errorCount++;
            reasons.Add("Drive overall SMART self-assessment FAILED");
        }

        CrystalDiskHealthStatus finalStatus = errorCount > 0
            ? CrystalDiskHealthStatus.Bad
            : flagUnknown
                ? (drive.SmartOverallPassed == true ? CrystalDiskHealthStatus.Good : CrystalDiskHealthStatus.Unknown)
                : cautionCount > 0
                    ? CrystalDiskHealthStatus.Caution
                    : CrystalDiskHealthStatus.Good;

        return BuildEval(finalStatus, vendor, calibratedLife, calibratedWear, calWritten, calRead, reasons);
    }

    /// <summary>
    /// Enriches a parsed StorageDriveInfo with CrystalDiskInfo-equivalent health classification,
    /// vendor schema, calibrated SSD life %, and calibrated host read/write totals while preserving
    /// SystemPulse Pro's strict benchmark-safety health escalation (e.g. critical 0xBB media errors).
    /// </summary>
    public static StorageDriveInfo EnrichDrive(StorageDriveInfo drive)
    {
        var eval = Evaluate(drive);

        var updatedHealth = drive.HealthState;
        if (eval.Status == CrystalDiskHealthStatus.Bad)
            updatedHealth = HealthState.Critical;
        else if (eval.Status == CrystalDiskHealthStatus.Caution && updatedHealth is HealthState.Healthy or HealthState.Unknown)
            updatedHealth = HealthState.Warning;
        else if (eval.Status == CrystalDiskHealthStatus.Good && updatedHealth == HealthState.Unknown)
            updatedHealth = HealthState.Healthy;

        bool isGeneralHdd = eval.VendorSchema == CrystalDiskSsdVendor.HddGeneral || drive.MediaKind == StorageMediaKind.Hdd;

        return drive with
        {
            CrystalHealthStatus = eval.Status,
            CrystalHealthLabel = eval.Label,
            VendorSchema = eval.VendorSchema,
            // Never leak fabricated 100% endurance / 0% wear from WMI ReliabilityCounter on mechanical HDDs
            HealthRemainingPercent = isGeneralHdd ? null : (eval.CalibratedLifePercent ?? drive.HealthRemainingPercent),
            WearLevelUsedPercent = isGeneralHdd ? null : (eval.CalibratedWearPercent ?? drive.WearLevelUsedPercent),
            TotalBytesWritten = eval.CalibratedBytesWritten ?? drive.TotalBytesWritten,
            TotalBytesRead = eval.CalibratedBytesRead ?? drive.TotalBytesRead,
            HealthState = updatedHealth
        };
    }

    /// <summary>
    /// Exact critical ATA attribute ID set checked for pre-fail threshold violations on HDDs
    /// (CrystalDiskInfo AtaSmart.cpp lines 12622-12634).
    /// </summary>
    public static bool IsCrystalDiskCriticalHddAttribute(int id) =>
        (id is >= 0x01 and <= 0x0D) ||
        id == 0x16 ||
        (id is >= 0xBB and <= 0xBD) ||
        (id is >= 0xBF and <= 0xC1) ||
        (id is >= 0xC3 and <= 0xD1) ||
        (id is >= 0xD3 and <= 0xD4) ||
        (id is >= 0xDC and <= 0xE4) ||
        (id is >= 0xE6 and <= 0xE7) ||
        id == 0xF0 ||
        id == 0xFA ||
        id == 0xFE;

    private static CrystalDiskHealthEvaluation BuildEval(
        CrystalDiskHealthStatus status,
        CrystalDiskSsdVendor vendor,
        double? life,
        double? wear,
        long? written,
        long? read,
        List<string> reasons)
    {
        string label = status switch
        {
            CrystalDiskHealthStatus.Good when life.HasValue => $"Good ({life.Value:F0}%)",
            CrystalDiskHealthStatus.Good => "Good",
            CrystalDiskHealthStatus.Caution when life.HasValue => $"Caution ({life.Value:F0}%)",
            CrystalDiskHealthStatus.Caution => "Caution",
            CrystalDiskHealthStatus.Bad when life.HasValue => $"Bad ({life.Value:F0}%)",
            CrystalDiskHealthStatus.Bad => "Bad",
            _ => "Unknown"
        };

        return new CrystalDiskHealthEvaluation(status, label, vendor, life, wear, written, read, reasons);
    }

    private static long? SafeMul(long a, long b)
    {
        try { return checked(a * b); }
        catch (OverflowException) { return null; }
    }
}

using System.Text.Json;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Parsers;

public sealed record SmartCtlScannedDevice(string Name, string Type, string Protocol);

public sealed record SmartCtlJsonDiagnosticMeta(
    string? VersionString,
    int? ExitStatus,
    bool IsPermissionDenied,
    bool IsStandbySkipped,
    IReadOnlyList<string> Messages);

public static class SmartCtlJsonParser
{
    public static SmartCtlJsonDiagnosticMeta ParseDiagnosticMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new SmartCtlJsonDiagnosticMeta(null, null, false, false, []);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? version = null;
            int? exitStatus = null;
            bool permDenied = false;
            bool standbySkipped = false;
            var messages = new List<string>();

            if (root.TryGetProperty("smartctl", out var sc))
            {
                exitStatus = GetInt(sc, "exit_status");
                if (sc.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.Array)
                {
                    var parts = verEl.EnumerateArray().Select(x => x.ToString()).ToList();
                    var rev = GetString(sc, "svn_revision");
                    if (parts.Count > 0)
                        version = string.IsNullOrWhiteSpace(rev)
                            ? $"smartctl {string.Join('.', parts)}"
                            : $"smartctl {string.Join('.', parts)} (r{rev})";
                }

                if (sc.TryGetProperty("messages", out var msgEl) && msgEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in msgEl.EnumerateArray())
                    {
                        var text = GetString(m, "string");
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        messages.Add(text);
                        if (text.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("requires administrator", StringComparison.OrdinalIgnoreCase))
                        {
                            permDenied = true;
                        }
                        if (text.Contains("STANDBY", StringComparison.OrdinalIgnoreCase) ||
                            text.Contains("SLEEP", StringComparison.OrdinalIgnoreCase))
                        {
                            standbySkipped = true;
                        }
                    }
                }
            }

            if (exitStatus == 2 && messages.Any(m => m.Contains("STANDBY", StringComparison.OrdinalIgnoreCase)))
                standbySkipped = true;

            return new SmartCtlJsonDiagnosticMeta(version, exitStatus, permDenied, standbySkipped, messages);
        }
        catch (JsonException)
        {
            return new SmartCtlJsonDiagnosticMeta(null, null, false, false, []);
        }
    }
    public static IReadOnlyList<SmartCtlScannedDevice> ParseScanOutput(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("devices", out var devicesEl) ||
                devicesEl.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<SmartCtlScannedDevice>();
            foreach (var item in devicesEl.EnumerateArray())
            {
                var name = GetString(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var type = GetString(item, "type") ?? "auto";
                var protocol = GetString(item, "protocol") ?? "Unknown";
                list.Add(new SmartCtlScannedDevice(name, type, protocol));
            }

            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static StorageDriveInfo? ParseDriveInfo(string json, int diskIndex = 0, string? fallbackDevicePath = null)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var deviceName = root.TryGetProperty("device", out var devEl)
                ? GetString(devEl, "name") ?? fallbackDevicePath ?? $"/dev/pd{diskIndex}"
                : fallbackDevicePath ?? $"/dev/pd{diskIndex}";

            var protocol = root.TryGetProperty("device", out var devEl2)
                ? GetString(devEl2, "protocol") ?? "Unknown"
                : "Unknown";

            var model = GetString(root, "model_name")
                        ?? GetString(root, "scsi_model_name")
                        ?? GetString(root, "model_family")
                        ?? "Unknown Drive";

            var manufacturer = GetString(root, "vendor")
                               ?? GetString(root, "scsi_vendor")
                               ?? InferManufacturerFromModel(model);

            var serial = GetString(root, "serial_number") ?? "N/A";
            var firmware = GetString(root, "firmware_version") ?? "N/A";

            long? capacityBytes = null;
            if (root.TryGetProperty("user_capacity", out var capEl))
                capacityBytes = GetLong(capEl, "bytes");
            if (!capacityBytes.HasValue && root.TryGetProperty("nvme_total_capacity", out var nvmeCapEl) &&
                nvmeCapEl.TryGetInt64(out var nc))
                capacityBytes = nc;

            int? rotationRate = GetInt(root, "rotation_rate");

            bool? smartPassed = null;
            if (root.TryGetProperty("smart_status", out var statusEl))
                smartPassed = GetBool(statusEl, "passed");

            double? tempC = null;
            if (root.TryGetProperty("temperature", out var tempEl))
                tempC = GetDouble(tempEl, "current");

            long? powerOnHours = null;
            if (root.TryGetProperty("power_on_time", out var pohEl))
                powerOnHours = GetLong(pohEl, "hours");

            long? powerCycles = GetLong(root, "power_cycle_count");

            var attributes = new List<SmartAttribute>();
            var extraTemps = new List<double>();
            double? wearUsed = null;
            double? healthRemaining = null;
            double? availableSpare = null;
            double? availableSpareThresh = null;
            long? unsafeShutdowns = null;
            long? startStopCount = null;
            long? loadUnloadCycleCount = null;
            long? totalBytesRead = null;
            long? totalBytesWritten = null;
            long? mediaErrors = null;
            long? errorLogEntries = null;
            long? reallocated = null;
            long? pending = null;
            long? uncorrectable = null;
            int? criticalWarning = null;
            long? hostReadCmds = null;
            long? hostWriteCmds = null;
            long? controllerBusyMin = null;
            long? warnCompTempMin = null;
            long? critCompTempMin = null;

            string standardVer = "N/A";
            if (root.TryGetProperty("nvme_version", out var nvmeVerEl))
                standardVer = $"NVM Express {GetString(nvmeVerEl, "string") ?? ""}".Trim();
            else if (root.TryGetProperty("ata_version", out var ataVerEl))
                standardVer = GetString(ataVerEl, "string") ?? "ATA";

            string currentTransferMode = "N/A";
            string maxTransferMode = "N/A";
            if (root.TryGetProperty("interface_speed", out var ifSpeedEl) && ifSpeedEl.ValueKind == JsonValueKind.Object)
            {
                if (ifSpeedEl.TryGetProperty("current", out var curSp))
                    currentTransferMode = CrystalDiskInfoSmartEvaluator.FormatSataSpeed(GetString(curSp, "string"));
                if (ifSpeedEl.TryGetProperty("max", out var maxSp))
                    maxTransferMode = CrystalDiskInfoSmartEvaluator.FormatSataSpeed(GetString(maxSp, "string"));
            }
            if (maxTransferMode == "N/A" && root.TryGetProperty("sata_version", out var sataVerEl))
                maxTransferMode = CrystalDiskInfoSmartEvaluator.FormatSataSpeed(GetString(sataVerEl, "string"));

            var featuresList = new List<string>();
            if (root.TryGetProperty("smart_support", out var ssEl) && GetBool(ssEl, "available") == true)
                featuresList.Add("S.M.A.R.T.");
            if (root.TryGetProperty("trim", out var trimEl) && GetBool(trimEl, "supported") == true)
                featuresList.Add("TRIM");
            if (root.TryGetProperty("sata_version", out _))
                featuresList.Add("NCQ");
            if (root.TryGetProperty("ata_security", out _))
                featuresList.Add("LBA48");

            bool isNvme = protocol.Equals("NVMe", StringComparison.OrdinalIgnoreCase)
                          || root.TryGetProperty("nvme_smart_health_information_log", out _);
            var mediaKind = ClassifyMediaKind(isNvme, rotationRate, model, protocol);
            bool isSsd = mediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd;

            if (root.TryGetProperty("nvme_smart_health_information_log", out var nvmeEl) &&
                nvmeEl.ValueKind == JsonValueKind.Object)
            {
                criticalWarning = GetInt(nvmeEl, "critical_warning");
                tempC ??= GetDouble(nvmeEl, "temperature");
                availableSpare = GetDouble(nvmeEl, "available_spare");
                availableSpareThresh = GetDouble(nvmeEl, "available_spare_threshold");
                wearUsed = GetDouble(nvmeEl, "percentage_used");
                if (wearUsed.HasValue)
                    healthRemaining = Math.Clamp(100.0 - wearUsed.Value, 0.0, 100.0);

                var dataUnitsRead = GetLong(nvmeEl, "data_units_read");
                var dataUnitsWritten = GetLong(nvmeEl, "data_units_written");
                if (dataUnitsRead.HasValue)
                    totalBytesRead = dataUnitsRead.Value * 512_000L;
                if (dataUnitsWritten.HasValue)
                    totalBytesWritten = dataUnitsWritten.Value * 512_000L;

                powerCycles ??= GetLong(nvmeEl, "power_cycles");
                powerOnHours ??= GetLong(nvmeEl, "power_on_hours");
                unsafeShutdowns = GetLong(nvmeEl, "unsafe_shutdowns");
                mediaErrors = GetLong(nvmeEl, "media_errors");
                errorLogEntries = GetLong(nvmeEl, "num_err_log_entries");
                hostReadCmds = GetLong(nvmeEl, "host_reads");
                hostWriteCmds = GetLong(nvmeEl, "host_writes");
                controllerBusyMin = GetLong(nvmeEl, "controller_busy_time");
                warnCompTempMin = GetLong(nvmeEl, "warning_temp_time");
                critCompTempMin = GetLong(nvmeEl, "critical_comp_time");
                if (featuresList.Count == 0)
                    featuresList.Add("S.M.A.R.T.");

                if (nvmeEl.TryGetProperty("temperature_sensors", out var tsEl) && tsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in tsEl.EnumerateArray())
                    {
                        if (s.TryGetDouble(out var tv) && tv > -40 && tv < 150)
                            extraTemps.Add(tv);
                    }
                }

                // Populate normalized attribute list for unified SMART diagnostic grid
                AddNvmeAttr(attributes, 0x01, "Critical Warning Flags", criticalWarning,
                    criticalWarning is > 0 ? HealthState.Critical : HealthState.Healthy);
                AddNvmeAttr(attributes, 0x02, "Composite Temperature (°C)", tempC.HasValue ? (long)Math.Round(tempC.Value) : null,
                    ClassifyDriveTemp(tempC, true));
                AddNvmeAttr(attributes, 0x03, "Available Spare (%)", availableSpare.HasValue ? (long)Math.Round(availableSpare.Value) : null,
                    (availableSpare.HasValue && availableSpareThresh.HasValue && availableSpare <= availableSpareThresh)
                        ? HealthState.Critical
                        : (availableSpare is < 25 ? HealthState.Warning : HealthState.Healthy));
                AddNvmeAttr(attributes, 0x04, "Available Spare Threshold (%)",
                    availableSpareThresh.HasValue ? (long)Math.Round(availableSpareThresh.Value) : null, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x05, "Percentage Used (%)", wearUsed.HasValue ? (long)Math.Round(wearUsed.Value) : null,
                    wearUsed is >= 90 ? HealthState.Critical : (wearUsed is >= 75 ? HealthState.Warning : HealthState.Healthy));
                AddNvmeAttr(attributes, 0x06, "Data Units Read", dataUnitsRead, HealthState.Healthy,
                    totalBytesRead.HasValue ? MetricFormatter.FormatBytes(totalBytesRead) : "N/A");
                AddNvmeAttr(attributes, 0x07, "Data Units Written", dataUnitsWritten, HealthState.Healthy,
                    totalBytesWritten.HasValue ? MetricFormatter.FormatBytes(totalBytesWritten) : "N/A");
                AddNvmeAttr(attributes, 0x08, "Host Read Commands", hostReadCmds, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x09, "Host Write Commands", hostWriteCmds, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x0A, "Controller Busy Time (min)", controllerBusyMin, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x0C, "Power Cycles", powerCycles, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x0D, "Power-On Hours", powerOnHours, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x0E, "Unsafe Shutdowns", unsafeShutdowns, HealthState.Healthy);
                AddNvmeAttr(attributes, 0x0F, "Media & Data Integrity Errors", mediaErrors,
                    mediaErrors is > 0 ? HealthState.Critical : HealthState.Healthy);
                AddNvmeAttr(attributes, 0x10, "Error Information Log Entries", errorLogEntries,
                    errorLogEntries is > 10 ? HealthState.Warning : HealthState.Healthy);
                if (warnCompTempMin.HasValue)
                    AddNvmeAttr(attributes, 0x11, "Warning Composite Temp Time (min)", warnCompTempMin,
                        warnCompTempMin > 0 ? HealthState.Warning : HealthState.Healthy);
                if (critCompTempMin.HasValue)
                    AddNvmeAttr(attributes, 0x12, "Critical Composite Temp Time (min)", critCompTempMin,
                        critCompTempMin > 0 ? HealthState.Critical : HealthState.Healthy);
            }

            if (root.TryGetProperty("ata_smart_attributes", out var ataEl) &&
                ataEl.TryGetProperty("table", out var tableEl) &&
                tableEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var attr in tableEl.EnumerateArray())
                {
                    var id = GetInt(attr, "id") ?? 0;
                    var name = GetString(attr, "name") ?? $"Attribute_{id}";
                    var val = GetInt(attr, "value");
                    var worst = GetInt(attr, "worst");
                    var thresh = GetInt(attr, "thresh");
                    var whenFailed = GetString(attr, "when_failed");

                    long? rawVal = null;
                    string rawStr = "N/A";
                    if (attr.TryGetProperty("raw", out var rawEl))
                    {
                        rawVal = GetLong(rawEl, "value");
                        rawStr = GetString(rawEl, "string") ?? (rawVal?.ToString() ?? "N/A");
                    }

                    var status = EvaluateAtaAttributeHealth(id, val, thresh, rawVal, whenFailed, isSsd);
                    attributes.Add(new SmartAttribute(id, name, val, worst, thresh, rawVal, rawStr, status, whenFailed));

                    switch (id)
                    {
                        case 4: // Start/Stop Count (HDD spindle)
                            startStopCount = rawVal;
                            break;
                        case 5: // Reallocated Sector Count (mask low 32-bit for vendor packed flags)
                            reallocated = rawVal.HasValue ? (rawVal.Value & 0xFFFFFFFFL) : null;
                            break;
                        case 9: // Power-On Hours (prefer smartctl normalized power_on_time.hours; safely parse raw string)
                            if (!powerOnHours.HasValue)
                            {
                                var parsedHours = ParseSafePowerOnHours(rawVal, rawStr);
                                if (parsedHours.HasValue) powerOnHours = parsedHours;
                            }
                            break;
                        case 12: // Power Cycle Count
                            powerCycles ??= rawVal;
                            break;
                        case 174: // Unexpected Power Loss Count (SSD)
                        case 192: // Power-Off Retract Count / Unsafe Shutdowns
                            unsafeShutdowns ??= rawVal;
                            break;
                        case 187: // Reported Uncorrectable Errors
                            if (rawVal.HasValue)
                                mediaErrors = (mediaErrors ?? 0) + rawVal.Value;
                            break;
                        case 190: // Airflow Temperature
                        case 194: // Temperature Celsius
                            if (!tempC.HasValue && rawVal.HasValue)
                            {
                                var lowByte = rawVal.Value & 0xFF;
                                if (lowByte is > 0 and < 120)
                                    tempC = lowByte;
                            }
                            break;
                        case 193: // Load/Unload Cycle Count (HDD head park cycles)
                            loadUnloadCycleCount = rawVal;
                            break;
                        case 197: // Current Pending Sector
                            pending = rawVal.HasValue ? (rawVal.Value & 0xFFFFFFFFL) : null;
                            break;
                        case 198: // Offline Uncorrectable
                            uncorrectable = rawVal.HasValue ? (rawVal.Value & 0xFFFFFFFFL) : null;
                            break;
                        case 202: // Crucial/Micron Percent Lifetime Remaining or Used (SSD only!)
                            if (isSsd && !healthRemaining.HasValue)
                            {
                                if (name.Contains("Used", StringComparison.OrdinalIgnoreCase) && rawVal is >= 0 and <= 255)
                                {
                                    wearUsed = rawVal.Value;
                                    healthRemaining = Math.Clamp(100.0 - rawVal.Value, 0, 100);
                                }
                                else if (val is >= 0 and <= 100)
                                {
                                    healthRemaining = val.Value;
                                    wearUsed = Math.Clamp(100.0 - val.Value, 0, 100);
                                }
                            }
                            break;
                        case 225: // Host Writes (Intel/Micron 32 MiB units)
                            if (isSsd && rawVal is > 0 && !totalBytesWritten.HasValue)
                                totalBytesWritten = ConvertAtaDataUnitsToBytes(name, rawVal.Value, defaultUnitBytes: 32L * 1024L * 1024L);
                            break;
                        case 231: // SSD Life Left (Kingston / SandForce / Samsung)
                        case 233: // Media Wearout Indicator (Intel / WD / SanDisk)
                        case 173: // Wear Leveling Count (WD / SanDisk SSD)
                        case 177: // Wear Leveling Count (Samsung SATA SSD — normalized value counts 100 -> 1)
                            if (isSsd && val is >= 0 and <= 100 && !healthRemaining.HasValue)
                            {
                                healthRemaining = val.Value;
                                wearUsed = Math.Clamp(100.0 - val.Value, 0, 100);
                            }
                            break;
                        case 241: // Total Host Writes (unit varies by manufacturer: GiB vs 32MiB vs LBA 512B!)
                        case 246: // Total Host Sector Writes
                            if (rawVal is > 0 && !totalBytesWritten.HasValue)
                                totalBytesWritten = ConvertAtaDataUnitsToBytes(name, rawVal.Value, defaultUnitBytes: null);
                            break;
                        case 242: // Total Host Reads (unit varies by manufacturer)
                            if (rawVal is > 0 && !totalBytesRead.HasValue)
                                totalBytesRead = ConvertAtaDataUnitsToBytes(name, rawVal.Value, defaultUnitBytes: null);
                            break;
                    }
                }
            }

            if (root.TryGetProperty("scsi_error_counter_log", out var scsiErrEl) && scsiErrEl.ValueKind == JsonValueKind.Object)
            {
                long scsiUncorr = 0;
                foreach (var bucket in new[] { "read", "write", "verify" })
                {
                    if (scsiErrEl.TryGetProperty(bucket, out var bEl))
                    {
                        var u = GetLong(bEl, "total_uncorrected_errors");
                        if (u is > 0) scsiUncorr += u.Value;
                        var gb = GetString(bEl, "gigabytes_processed");
                        if (double.TryParse(gb, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gbVal) && gbVal > 0)
                        {
                            long bytes = (long)(gbVal * 1_000_000_000.0);
                            if (bucket == "read") totalBytesRead ??= bytes;
                            else if (bucket == "write") totalBytesWritten ??= bytes;
                        }
                    }
                }
                if (scsiUncorr > 0 || mediaErrors is null)
                    mediaErrors = (mediaErrors ?? 0) + scsiUncorr;
                AddNvmeAttr(attributes, 0x80, "SCSI Uncorrected Errors (R/W/V)", scsiUncorr,
                    scsiUncorr > 0 ? HealthState.Critical : HealthState.Healthy);
            }

            if (root.TryGetProperty("scsi_grown_defect_list", out var grownEl) && grownEl.TryGetInt64(out var grownDefects))
            {
                reallocated ??= grownDefects;
                AddNvmeAttr(attributes, 0x81, "SCSI Grown Defect List", grownDefects,
                    grownDefects > 10 ? HealthState.Critical : (grownDefects > 0 ? HealthState.Warning : HealthState.Healthy));
            }

            if (root.TryGetProperty("scsi_start_stop_cycle_counter", out var scsiSscEl) && scsiSscEl.ValueKind == JsonValueKind.Object)
            {
                startStopCount ??= GetLong(scsiSscEl, "accumulated_start_stop_cycles");
                loadUnloadCycleCount ??= GetLong(scsiSscEl, "accumulated_load_unload_cycles");
                AddNvmeAttr(attributes, 0x82, "SCSI Start/Stop Cycles", startStopCount, HealthState.Healthy);
            }

            if (root.TryGetProperty("scsi_percentage_used_endurance_indicator", out var scsiWearEl) && scsiWearEl.TryGetDouble(out var scsiWear) && isSsd)
            {
                wearUsed ??= scsiWear;
                healthRemaining ??= Math.Clamp(100.0 - scsiWear, 0, 100);
                AddNvmeAttr(attributes, 0x83, "SAS SSD Percentage Used (%)", (long)Math.Round(scsiWear),
                    scsiWear >= 90 ? HealthState.Critical : (scsiWear >= 75 ? HealthState.Warning : HealthState.Healthy));
            }

            var bus = isNvme
                ? "NVMe"
                : protocol.Contains("SCSI", StringComparison.OrdinalIgnoreCase)
                    ? "SAS / SCSI"
                    : protocol.Contains("USB", StringComparison.OrdinalIgnoreCase)
                        ? "USB (SAT)"
                        : (protocol.Contains("ATA", StringComparison.OrdinalIgnoreCase) ? "SATA" : protocol);

            var (overallHealth, healthSummary) = EvaluateDriveHealth(
                smartPassed, criticalWarning, mediaErrors, reallocated, pending, uncorrectable, wearUsed, tempC, mediaKind);

            var smartWarnings = BuildSmartWarnings(
                smartPassed, criticalWarning, mediaErrors, reallocated, pending, uncorrectable, wearUsed, tempC, mediaKind, attributes);

            var parsedDrive = new StorageDriveInfo
            {
                DiskIndex = diskIndex,
                DeviceId = $@"\\.\PhysicalDrive{diskIndex}",
                SmartCtlDevicePath = deviceName,
                Manufacturer = manufacturer,
                Model = model.Trim(),
                SerialNumber = serial.Trim(),
                FirmwareVersion = firmware.Trim(),
                InterfaceBus = bus,
                MediaKind = mediaKind,
                CapacityBytes = capacityBytes,
                RotationRateRpm = rotationRate is > 0 ? rotationRate : null,
                TemperatureC = tempC,
                AdditionalTemperaturesC = extraTemps,
                WearLevelUsedPercent = wearUsed,
                HealthRemainingPercent = healthRemaining,
                AvailableSparePercent = availableSpare,
                AvailableSpareThresholdPercent = availableSpareThresh,
                PowerOnHours = powerOnHours,
                PowerCycleCount = powerCycles,
                UnsafeShutdowns = unsafeShutdowns,
                StartStopCount = startStopCount,
                LoadUnloadCycleCount = loadUnloadCycleCount,
                TotalBytesWritten = totalBytesWritten,
                TotalBytesRead = totalBytesRead,
                HostReadCommands = hostReadCmds,
                HostWriteCommands = hostWriteCmds,
                ControllerBusyMinutes = controllerBusyMin,
                WarningCompositeTempMinutes = warnCompTempMin,
                CriticalCompositeTempMinutes = critCompTempMin,
                CurrentTransferMode = currentTransferMode,
                MaxTransferMode = maxTransferMode,
                StandardVersion = standardVer,
                SupportedFeatures = featuresList.Count > 0 ? string.Join(", ", featuresList) : "N/A",
                MediaErrors = mediaErrors,
                ErrorLogEntries = errorLogEntries,
                ReallocatedSectors = reallocated,
                PendingSectors = pending,
                UncorrectableSectors = uncorrectable,
                CriticalWarningFlags = criticalWarning,
                SmartOverallPassed = smartPassed,
                SmartSource = "Smartmontools (smartctl)",
                HealthState = overallHealth,
                HealthSummary = healthSummary,
                SmartWarnings = smartWarnings,
                SmartAttributes = attributes
            };

            return CrystalDiskInfoSmartEvaluator.EnrichDrive(parsedDrive);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Converts manufacturer-specific ATA data volume SMART attributes to bytes ONLY when the unit is unambiguous.
    /// Avoids falsely multiplying GiB/32MiB counters by 512 bytes.
    /// </summary>
    internal static long? ConvertAtaDataUnitsToBytes(string attrName, long rawVal, long? defaultUnitBytes)
    {
        if (rawVal <= 0) return null;
        if (attrName.Contains("32MiB", StringComparison.OrdinalIgnoreCase))
            return SafeMultiply(rawVal, 32L * 1024L * 1024L);
        if (attrName.Contains("GiB", StringComparison.OrdinalIgnoreCase) || attrName.Contains("_GB", StringComparison.OrdinalIgnoreCase))
            return SafeMultiply(rawVal, 1024L * 1024L * 1024L);
        if (attrName.Contains("MiB", StringComparison.OrdinalIgnoreCase) || attrName.Contains("_MB", StringComparison.OrdinalIgnoreCase))
            return SafeMultiply(rawVal, 1024L * 1024L);
        if (attrName.Contains("LBA", StringComparison.OrdinalIgnoreCase) || attrName.Contains("Sector", StringComparison.OrdinalIgnoreCase))
            return SafeMultiply(rawVal, 512L);
        if (defaultUnitBytes.HasValue)
            return SafeMultiply(rawVal, defaultUnitBytes.Value);

        return null; // Unknown vendor unit — display N/A rather than fabricating wrong GB/TB!
    }

    internal static long? ParseSafePowerOnHours(long? rawVal, string? rawStr)
    {
        // Prefer leading integer from smartctl formatted raw string (e.g. "8500 (12 34 0)") which strips packed minutes/flags
        if (!string.IsNullOrWhiteSpace(rawStr))
        {
            var token = rawStr.Split([' ', '(', 'h'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (long.TryParse(token, out var parsed) && parsed is >= 0 and <= 500_000)
                return parsed;
        }

        if (rawVal.HasValue)
        {
            if (rawVal.Value is >= 0 and <= 500_000)
                return rawVal.Value;
            // Some drives pack minutes/seconds into high bytes; check low 24-bit hours only if plausible
            var low24 = rawVal.Value & 0xFFFFFFL;
            if (low24 is > 0 and <= 300_000)
                return low24;
        }

        return null;
    }

    private static long? SafeMultiply(long a, long b)
    {
        try { return checked(a * b); }
        catch (OverflowException) { return null; }
    }

    public static string InferManufacturerFromModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "N/A";
        var m = model.Trim();
        (string Token, string Brand)[] known =
        [
            ("SAMSUNG", "Samsung"),
            ("MZVL", "Samsung"),
            ("MZVLB", "Samsung"),
            ("WDC", "Western Digital"),
            ("WD ", "Western Digital"),
            ("WD_", "Western Digital"),
            ("WD1", "Western Digital"),
            ("WD2", "Western Digital"),
            ("WD4", "Western Digital"),
            ("ST", "Seagate"),
            ("SEAGATE", "Seagate"),
            ("CRUCIAL", "Crucial (Micron)"),
            ("CT", "Crucial (Micron)"),
            ("MICRON", "Micron"),
            ("KINGSTON", "Kingston"),
            ("SK HYNIX", "SK hynix"),
            ("HYNIX", "SK hynix"),
            ("HFS", "SK hynix"),
            ("KIOXIA", "KIOXIA"),
            ("TOSHIBA", "Toshiba"),
            ("INTEL", "Intel"),
            ("SOLIDIGM", "Solidigm"),
            ("SABRENT", "Sabrent"),
            ("SANDISK", "SanDisk"),
            ("CORSAIR", "Corsair"),
            ("LEXAR", "Lexar"),
            ("ADATA", "ADATA"),
            ("XPG", "ADATA XPG"),
            ("HGST", "HGST (Western Digital)"),
            ("HITACHI", "Hitachi / HGST"),
            ("PNY", "PNY"),
            ("TEAM", "TeamGroup"),
            ("PATRIOT", "Patriot"),
            ("PHISON", "Phison")
        ];

        foreach (var (token, brand) in known)
        {
            if (token.Length <= 2)
            {
                // Avoid false positives for short prefixes like "ST" / "CT" — require prefix + digit
                if (m.StartsWith(token, StringComparison.OrdinalIgnoreCase) && m.Length > token.Length && char.IsDigit(m[token.Length]))
                    return brand;
            }
            else if (m.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return brand;
            }
        }

        return "N/A";
    }

    public static IReadOnlyList<string> BuildSmartWarnings(
        bool? smartPassed,
        int? criticalWarning,
        long? mediaErrors,
        long? reallocated,
        long? pending,
        long? uncorrectable,
        double? wearUsed,
        double? tempC,
        StorageMediaKind mediaKind,
        IReadOnlyList<SmartAttribute> attributes)
    {
        var warnings = new List<string>();
        if (smartPassed == false) warnings.Add("CRITICAL: Drive SMART overall self-assessment FAILED.");
        if (criticalWarning is > 0) warnings.Add($"CRITICAL: NVMe critical warning bitmask active (0x{criticalWarning:X2}).");
        if (mediaErrors is > 0)
        {
            if (mediaKind == StorageMediaKind.NvmeSsd || mediaErrors > 10)
                warnings.Add($"CRITICAL: {mediaErrors:N0} unrecovered media / data integrity error(s).");
            else
                warnings.Add($"WARNING: {mediaErrors:N0} reported uncorrectable media read error(s) (SMART 0xBB) — back up data and monitor.");
        }
        if (uncorrectable is > 0) warnings.Add($"CRITICAL: {uncorrectable:N0} offline uncorrectable sector(s).");
        if (pending is > 0) warnings.Add($"WARNING: {pending:N0} current pending sector(s) awaiting reallocation.");
        if (reallocated is > 0) warnings.Add($"{(reallocated > 10 ? "CRITICAL" : "WARNING")}: {reallocated:N0} reallocated sector(s).");
        if (wearUsed is >= 80) warnings.Add($"{(wearUsed >= 92 ? "CRITICAL" : "WARNING")}: SSD rated wear at {wearUsed:F0}%.");

        bool isSsd = mediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd;
        if (tempC is >= 62 && isSsd) warnings.Add($"WARNING: Elevated SSD operating temperature ({tempC:F0} °C).");
        else if (tempC is >= 48 && !isSsd) warnings.Add($"WARNING: Elevated HDD operating temperature ({tempC:F0} °C).");

        foreach (var attr in attributes)
        {
            if (attr.Status is HealthState.Critical or HealthState.Warning)
            {
                var line = $"{attr.Status.ToString().ToUpperInvariant()}: SMART {attr.IdHex} {attr.Name} = {attr.RawDisplay}";
                if (!warnings.Any(w => w.Contains(attr.Name, StringComparison.OrdinalIgnoreCase)))
                    warnings.Add(line);
            }
        }

        return warnings;
    }

    public static StorageMediaKind ClassifyMediaKind(bool isNvme, int? rotationRate, string model, string protocol)
    {
        if (isNvme || protocol.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
        {
            return StorageMediaKind.NvmeSsd;
        }

        if (rotationRate.HasValue)
        {
            return rotationRate.Value == 0 ? StorageMediaKind.SataSsd : StorageMediaKind.Hdd;
        }

        if (model.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("Solid State", StringComparison.OrdinalIgnoreCase))
        {
            return StorageMediaKind.SataSsd;
        }

        if (protocol.Contains("USB", StringComparison.OrdinalIgnoreCase))
            return StorageMediaKind.Removable;

        return StorageMediaKind.Hdd;
    }

    public static (HealthState State, string Summary) EvaluateDriveHealth(
        bool? smartPassed,
        int? criticalWarning,
        long? mediaErrors,
        long? reallocated,
        long? pending,
        long? uncorrectable,
        double? wearUsed,
        double? tempC,
        StorageMediaKind mediaKind)
    {
        var issues = new List<string>();
        var worst = HealthState.Healthy;

        void Escalate(HealthState candidate, string reason)
        {
            issues.Add(reason);
            if (candidate == HealthState.Critical || worst == HealthState.Unknown)
                worst = candidate;
            else if (candidate == HealthState.Warning && worst == HealthState.Healthy)
                worst = HealthState.Warning;
        }

        if (smartPassed == false)
            Escalate(HealthState.Critical, "SMART self-assessment FAILED");
        if (criticalWarning is > 0)
            Escalate(HealthState.Critical, $"NVMe critical warning flags active (0x{criticalWarning:X2})");
        if (mediaErrors is > 0)
        {
            if (mediaKind == StorageMediaKind.NvmeSsd || mediaErrors > 10)
                Escalate(HealthState.Critical, $"{mediaErrors} unrecovered media integrity errors");
            else
                Escalate(HealthState.Warning, $"{mediaErrors} reported uncorrectable read error(s) (SMART 0xBB)");
        }
        if (uncorrectable is > 0)
            Escalate(HealthState.Critical, $"{uncorrectable} offline uncorrectable sectors");
        if (pending is > 0)
            Escalate(HealthState.Warning, $"{pending} pending sectors awaiting reallocation");
        if (reallocated is > 10)
            Escalate(HealthState.Critical, $"{reallocated} reallocated sectors");
        else if (reallocated is > 0)
            Escalate(HealthState.Warning, $"{reallocated} reallocated sector(s)");

        if (wearUsed is >= 92)
            Escalate(HealthState.Critical, $"SSD wear critical ({wearUsed:F0}% used)");
        else if (wearUsed is >= 75)
            Escalate(HealthState.Warning, $"Elevated SSD wear ({wearUsed:F0}% used)");

        var isSsd = mediaKind is StorageMediaKind.NvmeSsd or StorageMediaKind.SataSsd;
        if (tempC.HasValue)
        {
            var critTemp = isSsd ? 75.0 : 58.0;
            var warnTemp = isSsd ? 62.0 : 48.0;
            if (tempC.Value >= critTemp)
                Escalate(HealthState.Critical, $"Drive temperature critical ({tempC:F0} °C)");
            else if (tempC.Value >= warnTemp)
                Escalate(HealthState.Warning, $"Drive temperature elevated ({tempC:F0} °C)");
        }

        if (issues.Count > 0)
            return (worst, string.Join("; ", issues));

        if (smartPassed == true || tempC.HasValue || wearUsed.HasValue || reallocated.HasValue)
            return (HealthState.Healthy, "SMART healthy — no anomalies detected");

        return (HealthState.Unknown, "Limited SMART telemetry available");
    }

    private static HealthState ClassifyDriveTemp(double? tempC, bool isSsd)
    {
        if (!tempC.HasValue) return HealthState.Unknown;
        if (tempC >= (isSsd ? 75 : 58)) return HealthState.Critical;
        if (tempC >= (isSsd ? 62 : 48)) return HealthState.Warning;
        return HealthState.Healthy;
    }

    private static HealthState EvaluateAtaAttributeHealth(int id, int? value, int? thresh, long? rawVal, string? whenFailed, bool isSsd = false)
    {
        if (!string.IsNullOrWhiteSpace(whenFailed) && whenFailed != "-")
            return HealthState.Critical;
        if (value.HasValue && thresh.HasValue && thresh.Value > 0 && value.Value <= thresh.Value)
            return HealthState.Critical;

        long? low32 = rawVal.HasValue ? (rawVal.Value & 0xFFFFFFFFL) : null;
        long? tempByte = rawVal.HasValue ? (rawVal.Value & 0xFFL) : null;
        int critTemp = isSsd ? 75 : 58;
        int warnTemp = isSsd ? 62 : 48;

        return id switch
        {
            5 or 197 or 198 when low32 is > 0 => low32 > 10 || id == 198 ? HealthState.Critical : HealthState.Warning,
            187 when low32 is > 0 => low32 > 10 ? HealthState.Critical : HealthState.Warning,
            190 or 194 when tempByte is >= 0 and < 120 && tempByte >= critTemp => HealthState.Critical,
            190 or 194 when tempByte is >= 0 and < 120 && tempByte >= warnTemp => HealthState.Warning,
            _ => HealthState.Healthy
        };
    }

    private static void AddNvmeAttr(List<SmartAttribute> list, int id, string name, long? rawVal, HealthState state, string? display = null)
    {
        if (!rawVal.HasValue)
            return;

        list.Add(new SmartAttribute(
            id,
            name,
            null,
            null,
            null,
            rawVal,
            display ?? rawVal.Value.ToString("N0"),
            state));
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.TryGetInt32(out var v) ? v : null;

    private static long? GetLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.TryGetInt64(out var v) ? v : null;

    private static double? GetDouble(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.TryGetDouble(out var v) ? v : null;

    private static bool? GetBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? p.GetBoolean()
            : null;
}

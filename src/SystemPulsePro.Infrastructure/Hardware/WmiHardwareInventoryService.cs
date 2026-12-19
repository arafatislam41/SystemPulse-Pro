using System.Management;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;
using SystemPulsePro.Infrastructure.Diagnostics;
using SystemPulsePro.Infrastructure.System;

namespace SystemPulsePro.Infrastructure.Hardware;

public sealed record WmiCachedMetadata
{
    public string CpuName { get; init; } = "Unknown Processor";
    public string CpuVendor { get; init; } = "N/A";
    public int? PhysicalCores { get; init; }
    public int? LogicalProcessors { get; init; }
    public double? MaxClockMhz { get; init; }
    public string? L2CacheKb { get; init; }
    public string? L3CacheKb { get; init; }
    public string? Architecture { get; init; }
    public IReadOnlyList<MemoryModuleInfo> MemoryModules { get; init; } = [];
    public Dictionary<string, string> GpuDriversByName { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> GpuVramMbByName { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<int, IReadOnlyList<LogicalVolumeInfo>> VolumesByDiskIndex { get; init; } = new();
    public string? BatteryName { get; init; }
    public string? BatteryManufacturer { get; init; }
    public string? BatteryChemistry { get; init; }
    public double? BatteryDesignCapacityMwh { get; init; }
    public double? BatteryFullChargeCapacityMwh { get; init; }
    public int? BatteryCycleCount { get; init; }
    public bool HasExternalUps { get; init; }
    public string? UpsName { get; init; }
    public SystemFormFactor FormFactor { get; init; } = SystemFormFactor.Unknown;
}

public sealed class WmiHardwareInventoryService : IHardwareInventoryService
{
    private readonly ComputerAgeAndUsageService _ageService;
    private readonly DiskPartitionService _partitionService;
    private readonly object _metaCacheLock = new();
    private IReadOnlyList<MemoryModuleInfo>? _cachedMemoryModules;
    private WmiCachedMetadata? _cachedMetadata;
    private DateTime _cachedMetadataUtc = DateTime.MinValue;

    public WmiHardwareInventoryService(
        ComputerAgeAndUsageService? ageService = null,
        DiskPartitionService? partitionService = null)
    {
        _ageService = ageService ?? new ComputerAgeAndUsageService();
        _partitionService = partitionService ?? new DiskPartitionService();
    }

    public Task<HardwareInventory> CollectInventoryAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CollectInventoryCore(), cancellationToken);
    }

    public Task<WmiCachedMetadata> CollectMetadataAsync(CancellationToken cancellationToken = default)
    {
        lock (_metaCacheLock)
        {
            if (_cachedMetadata is not null && (DateTime.UtcNow - _cachedMetadataUtc).TotalSeconds < 60)
                return Task.FromResult(_cachedMetadata);
        }

        return Task.Run(() =>
        {
            var meta = CollectMetadataCore();
            lock (_metaCacheLock)
            {
                _cachedMetadata = meta;
                _cachedMetadataUtc = DateTime.UtcNow;
            }
            return meta;
        }, cancellationToken);
    }

    public static (double? VoltageV, double? RemainingMwh, double? ChargeRateW, double? DischargeRateW, bool? IsCharging, bool? IsDischarging)
        QueryLiveWmiBatteryStatus()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT Voltage, RemainingCapacity, ChargeRate, DischargeRate, Charging, Discharging FROM BatteryStatus");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    double? voltageMv = TryGetDouble(obj, "Voltage");
                    double? remainingMwh = TryGetDouble(obj, "RemainingCapacity");
                    double? chargeMw = TryGetDouble(obj, "ChargeRate");
                    double? dischargeMw = TryGetDouble(obj, "DischargeRate");
                    bool? charging = TryGetBool(obj, "Charging");
                    bool? discharging = TryGetBool(obj, "Discharging");

                    return (
                        voltageMv is > 0 and < 100_000 ? Math.Round(voltageMv.Value / 1000.0, 2) : null,
                        remainingMwh is > 0 and < 10_000_000 ? remainingMwh : null,
                        chargeMw is > 0 and < 500_000 ? Math.Round(chargeMw.Value / 1000.0, 2) : null,
                        dischargeMw is > 0 and < 500_000 ? Math.Round(dischargeMw.Value / 1000.0, 2) : null,
                        charging,
                        discharging);
                }
            }
        }
        catch
        {
            // WMI root\WMI battery classes unavailable on desktop or restricted host
        }

        return (null, null, null, null, null, null);
    }

    private HardwareInventory CollectInventoryCore()
    {
        var entries = new List<HardwareInfoEntry>();
        string manufacturer = "N/A", model = "N/A", osName = "Windows", osBuild = Environment.OSVersion.Version.Build.ToString();
        string mbMan = "N/A", mbProd = "N/A", mbVer = "N/A";
        string biosVendor = "N/A", biosVer = "N/A", biosDate = "N/A";

        // Computer System
        QueryWmi("root\\CIMV2", "SELECT Manufacturer, Model, SystemType, TotalPhysicalMemory, NumberOfLogicalProcessors FROM Win32_ComputerSystem", obj =>
        {
            manufacturer = Clean(obj["Manufacturer"]) ?? "N/A";
            model = Clean(obj["Model"]) ?? "N/A";
            entries.Add(new("System", "Computer Name", Environment.MachineName));
            entries.Add(new("System", "Manufacturer", manufacturer));
            entries.Add(new("System", "Model", model));
            entries.Add(new("System", "System Type", Clean(obj["SystemType"]) ?? "N/A"));
            var totalMem = TryGetLong(obj, "TotalPhysicalMemory");
            entries.Add(new("System", "Total Physical Memory", MetricFormatter.FormatBytes(totalMem)));
        });

        // Operating System
        QueryWmi("root\\CIMV2", "SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate FROM Win32_OperatingSystem", obj =>
        {
            osName = Clean(obj["Caption"]) ?? "Windows";
            osBuild = Clean(obj["BuildNumber"]) ?? osBuild;
            entries.Add(new("Operating System", "Edition", osName));
            entries.Add(new("Operating System", "Version", Clean(obj["Version"]) ?? Environment.OSVersion.VersionString));
            entries.Add(new("Operating System", "Build Number", osBuild));
            entries.Add(new("Operating System", "Architecture", Clean(obj["OSArchitecture"]) ?? "x64"));
        });

        // Motherboard
        QueryWmi("root\\CIMV2", "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard", obj =>
        {
            mbMan = Clean(obj["Manufacturer"]) ?? "N/A";
            mbProd = Clean(obj["Product"]) ?? "N/A";
            mbVer = Clean(obj["Version"]) ?? "N/A";
            entries.Add(new("Motherboard", "Manufacturer", mbMan));
            entries.Add(new("Motherboard", "Product", mbProd));
            entries.Add(new("Motherboard", "Revision", mbVer));
        });

        // BIOS
        QueryWmi("root\\CIMV2", "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", obj =>
        {
            biosVendor = Clean(obj["Manufacturer"]) ?? "N/A";
            biosVer = Clean(obj["SMBIOSBIOSVersion"]) ?? "N/A";
            biosDate = FormatWmiDate(Clean(obj["ReleaseDate"]));
            entries.Add(new("BIOS / UEFI", "Vendor", biosVendor));
            entries.Add(new("BIOS / UEFI", "Version", biosVer));
            entries.Add(new("BIOS / UEFI", "Release Date", biosDate));
        });

        // Processors
        QueryWmi("root\\CIMV2", "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation FROM Win32_Processor", obj =>
        {
            entries.Add(new("Processor", "Name", Clean(obj["Name"]) ?? "N/A"));
            entries.Add(new("Processor", "Vendor", Clean(obj["Manufacturer"]) ?? "N/A"));
            entries.Add(new("Processor", "Cores / Threads", $"{Clean(obj["NumberOfCores"]) ?? "N/A"} / {Clean(obj["NumberOfLogicalProcessors"]) ?? "N/A"}"));
            entries.Add(new("Processor", "Max Base Clock", $"{Clean(obj["MaxClockSpeed"]) ?? "N/A"} MHz"));
            entries.Add(new("Processor", "Socket", Clean(obj["SocketDesignation"]) ?? "N/A"));
            entries.Add(new("Processor", "L2 / L3 Cache", $"{Clean(obj["L2CacheSize"]) ?? "N/A"} KB / {Clean(obj["L3CacheSize"]) ?? "N/A"} KB"));
        });

        // Physical Memory Modules (reused across Inventory & Metadata scans)
        var memModules = GetOrQueryMemoryModules();
        foreach (var m in memModules)
        {
            entries.Add(new("Memory Module", m.DeviceLocator,
                $"{MetricFormatter.FormatBytes(m.CapacityBytes)} {m.MemoryType} @ {(m.ConfiguredSpeedMhz ?? m.SpeedMhz)?.ToString() ?? "N/A"} MHz ({m.Manufacturer} {m.PartNumber})"));
        }

        // Video Controllers
        int gpuIdx = 0;
        QueryWmi("root\\CIMV2", "SELECT Name, AdapterCompatibility, DriverVersion, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController", obj =>
        {
            gpuIdx++;
            var name = Clean(obj["Name"]) ?? $"GPU #{gpuIdx}";
            entries.Add(new("Graphics", $"GPU #{gpuIdx}", name));
            entries.Add(new("Graphics", $"GPU #{gpuIdx} Driver", Clean(obj["DriverVersion"]) ?? "N/A"));
            var w = Clean(obj["CurrentHorizontalResolution"]);
            var h = Clean(obj["CurrentVerticalResolution"]);
            var hz = Clean(obj["CurrentRefreshRate"]);
            if (w != null && h != null)
                entries.Add(new("Graphics", $"GPU #{gpuIdx} Display Mode", $"{w}x{h} @ {hz ?? "N/A"} Hz"));
        });

        // Storage Drives
        QueryWmi("root\\CIMV2", "SELECT Index, Model, InterfaceType, MediaType, Size, SerialNumber, FirmwareRevision FROM Win32_DiskDrive", obj =>
        {
            var idx = Clean(obj["Index"]) ?? "?";
            var size = TryGetLong(obj, "Size");
            entries.Add(new("Storage", $"Disk #{idx}",
                $"{Clean(obj["Model"]) ?? "Unknown"} · {MetricFormatter.FormatBytes(size)} · {Clean(obj["InterfaceType"]) ?? "N/A"} · FW {Clean(obj["FirmwareRevision"]) ?? "N/A"}"));
        });

        // Network Adapters
        QueryWmi("root\\CIMV2", "SELECT Name, NetConnectionID, MACAddress, Speed, PhysicalAdapter FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE", obj =>
        {
            var name = Clean(obj["Name"]);
            if (string.IsNullOrWhiteSpace(name)) return;
            var speed = TryGetLong(obj, "Speed");
            var speedStr = speed is > 0 and < 1_000_000_000_000 ? $"{speed.Value / 1_000_000} Mbps" : "N/A";
            entries.Add(new("Network", Clean(obj["NetConnectionID"]) ?? "Adapter", $"{name} · MAC {Clean(obj["MACAddress"]) ?? "N/A"} · {speedStr}"));
        });

        if (entries.Count == 0)
        {
            entries.Add(new("System", "Computer Name", Environment.MachineName));
            entries.Add(new("Operating System", "OS Version", Environment.OSVersion.VersionString));
            entries.Add(new("Processor", "Logical Processors", Environment.ProcessorCount.ToString()));
            entries.Add(new("Notice", "WMI Access", "Limited WMI inventory access in current security context."));
        }

        _ageService.RefreshStaticData();
        var bootMode = _ageService.GetBootMode();
        var ageInfo = _ageService.BuildCurrentInfo();
        var layouts = _partitionService.ProbeAllDiskLayouts().OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();

        entries.Add(new("Firmware & Age", "Boot Mode", ageInfo.FirmwareBootModeLabel));
        entries.Add(new("Firmware & Age", "Estimated Computer Age", $"{ageInfo.EstimatedAgeDisplay} (Confidence: {ageInfo.ConfidenceLabel})"));
        entries.Add(new("Firmware & Age", "Windows Installation Date", ageInfo.WindowsInstallDateDisplay));
        entries.Add(new("Firmware & Age", "Last Boot Time", ageInfo.LastBootTimeDisplay));

        foreach (var layout in layouts)
        {
            entries.Add(new("Disk Partitioning", $"Disk #{layout.DiskIndex}",
                $"{layout.PartitionStyleLabel} · {layout.CapacityDisplay} ({layout.PartitionCount} partition(s)) · Sector: {layout.SectorSizeDisplay}"));
        }

        var formFactor = DetectSystemFormFactor();
        entries.Add(new("System", "Form Factor", Core.Analytics.SystemCompatibilityEvaluator.FormatFormFactor(formFactor)));

        return new HardwareInventory
        {
            CollectedAtUtc = DateTime.UtcNow,
            ComputerName = Environment.MachineName,
            Manufacturer = manufacturer,
            Model = model,
            OsName = osName,
            OsVersion = Environment.OSVersion.VersionString,
            OsBuild = osBuild,
            MotherboardManufacturer = mbMan,
            MotherboardProduct = mbProd,
            MotherboardVersion = mbVer,
            BiosVendor = biosVendor,
            BiosVersion = biosVer,
            BiosReleaseDate = biosDate,
            FormFactor = formFactor,
            FirmwareBootMode = bootMode,
            ComputerAge = ageInfo,
            AllEntries = entries,
            MemoryModules = memModules,
            DiskPartitionLayouts = layouts
        };
    }

    private WmiCachedMetadata CollectMetadataCore()
    {
        string cpuName = "Unknown Processor", cpuVendor = "N/A";
        int? cores = null, logical = Environment.ProcessorCount;
        double? maxClock = null;
        string? l2 = null, l3 = null, arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";

        QueryWmi("root\\CIMV2", "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize FROM Win32_Processor", obj =>
        {
            cpuName = Clean(obj["Name"]) ?? cpuName;
            cpuVendor = Clean(obj["Manufacturer"]) ?? cpuVendor;
            cores = TryGetInt(obj, "NumberOfCores") ?? cores;
            logical = TryGetInt(obj, "NumberOfLogicalProcessors") ?? logical;
            maxClock = TryGetDouble(obj, "MaxClockSpeed") ?? maxClock;
            var l2v = TryGetInt(obj, "L2CacheSize");
            var l3v = TryGetInt(obj, "L3CacheSize");
            if (l2v.HasValue) l2 = $"{l2v.Value:N0} KB";
            if (l3v.HasValue) l3 = $"{l3v.Value:N0} KB";
        });

        var gpuDrivers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var gpuVram = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        QueryWmi("root\\CIMV2", "SELECT Name, DriverVersion, AdapterRAM FROM Win32_VideoController", obj =>
        {
            var name = Clean(obj["Name"]);
            if (string.IsNullOrWhiteSpace(name)) return;
            var drv = Clean(obj["DriverVersion"]);
            if (!string.IsNullOrWhiteSpace(drv)) gpuDrivers[name] = drv;
            var ramBytes = TryGetLong(obj, "AdapterRAM");
            if (ramBytes is > 0) gpuVram[name] = Math.Round(ramBytes.Value / (1024.0 * 1024.0), 0);
        });

        string? batName = null, batMan = null, batChem = null;
        double? designCap = null, fullCap = null;
        int? cycleCount = null;
        bool hasExternalUps = false;
        string? upsName = null;

        QueryWmi("root\\CIMV2", "SELECT Name, Caption, Description, Chemistry, DesignCapacity FROM Win32_Battery", obj =>
        {
            var candidateName = Clean(obj["Name"]) ?? Clean(obj["Caption"]);
            var desc = Clean(obj["Description"]) ?? string.Empty;
            if ((candidateName is not null && IsUpsIndicator(candidateName)) || IsUpsIndicator(desc))
            {
                hasExternalUps = true;
                upsName ??= candidateName ?? desc;
            }
            batName ??= candidateName;
            var chemCode = TryGetInt(obj, "Chemistry");
            batChem ??= chemCode switch
            {
                3 => "Lead Acid",
                4 => "Nickel Cadmium",
                5 => "Nickel Metal Hydride",
                6 => "Lithium-ion",
                7 => "Zinc Air",
                8 => "Lithium Polymer",
                _ => null
            };
            var dc = TryGetDouble(obj, "DesignCapacity");
            if (dc is > 0) designCap ??= dc;
        });

        QueryWmi("root\\CIMV2", "SELECT Name, Caption FROM Win32_UninterruptiblePowerSupply", obj =>
        {
            var name = Clean(obj["Name"]) ?? Clean(obj["Caption"]);
            if (!string.IsNullOrWhiteSpace(name))
            {
                hasExternalUps = true;
                upsName ??= name;
                batName ??= name;
            }
        });

        QueryWmi("root\\WMI", "SELECT DeviceName, ManufactureName, DesignedCapacity FROM BatteryStaticData", obj =>
        {
            batName = Clean(obj["DeviceName"]) ?? batName;
            batMan = Clean(obj["ManufactureName"]) ?? batMan;
            var dc = TryGetDouble(obj, "DesignedCapacity");
            if (dc is > 0) designCap = dc;
        });

        QueryWmi("root\\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", obj =>
        {
            var fc = TryGetDouble(obj, "FullChargedCapacity");
            if (fc is > 0) fullCap = fc;
        });

        QueryWmi("root\\WMI", "SELECT CycleCount FROM BatteryCycleCount", obj =>
        {
            var cc = TryGetInt(obj, "CycleCount");
            if (cc is > 0) cycleCount = cc;
        });

        return new WmiCachedMetadata
        {
            CpuName = cpuName,
            CpuVendor = cpuVendor,
            PhysicalCores = cores,
            LogicalProcessors = logical,
            MaxClockMhz = maxClock,
            L2CacheKb = l2,
            L3CacheKb = l3,
            Architecture = arch,
            MemoryModules = GetOrQueryMemoryModules(),
            GpuDriversByName = gpuDrivers,
            GpuVramMbByName = gpuVram,
            VolumesByDiskIndex = new Dictionary<int, IReadOnlyList<LogicalVolumeInfo>>(),
            BatteryName = batName,
            BatteryManufacturer = batMan,
            BatteryChemistry = batChem,
            BatteryDesignCapacityMwh = designCap,
            BatteryFullChargeCapacityMwh = fullCap,
            BatteryCycleCount = cycleCount,
            HasExternalUps = hasExternalUps,
            UpsName = upsName,
            FormFactor = DetectSystemFormFactor()
        };
    }

    private IReadOnlyList<MemoryModuleInfo> GetOrQueryMemoryModules()
    {
        lock (_metaCacheLock)
        {
            if (_cachedMemoryModules is not null && _cachedMemoryModules.Count > 0)
                return _cachedMemoryModules;
        }

        var queried = QueryMemoryModules();
        lock (_metaCacheLock)
        {
            if (queried.Count > 0)
                _cachedMemoryModules = queried;
        }
        return queried;
    }

    private static IReadOnlyList<MemoryModuleInfo> QueryMemoryModules()
    {
        var list = new List<MemoryModuleInfo>();
        QueryWmi("root\\CIMV2", "SELECT DeviceLocator, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, FormFactor FROM Win32_PhysicalMemory", obj =>
        {
            var cap = TryGetLong(obj, "Capacity") ?? 0;
            var memTypeCode = TryGetInt(obj, "SMBIOSMemoryType") ?? 0;
            var ffCode = TryGetInt(obj, "FormFactor") ?? 0;

            list.Add(new MemoryModuleInfo(
                Clean(obj["DeviceLocator"]) ?? "DIMM",
                Clean(obj["Manufacturer"]) ?? "Unknown",
                Clean(obj["PartNumber"]) ?? "N/A",
                cap,
                TryGetInt(obj, "Speed"),
                TryGetInt(obj, "ConfiguredClockSpeed"),
                DecodeSmbiosMemoryType(memTypeCode),
                DecodeFormFactor(ffCode)));
        });

        return list;
    }

    internal static void QueryWmi(string scope, string query, Action<ManagementObject> handle)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = TimeSpan.FromSeconds(4);
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                using (obj)
                {
                    handle(obj);
                }
            }
        }
        catch
        {
            // Gracefully ignore missing/restricted WMI namespaces
        }
    }

    internal static string? Clean(object? val)
    {
        var s = val?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    internal static int? TryGetInt(ManagementObject obj, string prop)
    {
        try
        {
            var v = obj[prop];
            return v is null ? null : Convert.ToInt32(v);
        }
        catch { return null; }
    }

    internal static long? TryGetLong(ManagementObject obj, string prop)
    {
        try
        {
            var v = obj[prop];
            return v is null ? null : Convert.ToInt64(v);
        }
        catch { return null; }
    }

    internal static double? TryGetDouble(ManagementObject obj, string prop)
    {
        try
        {
            var v = obj[prop];
            return v is null ? null : Convert.ToDouble(v);
        }
        catch { return null; }
    }

    internal static bool? TryGetBool(ManagementObject obj, string prop)
    {
        try
        {
            var v = obj[prop];
            return v is null ? null : Convert.ToBoolean(v);
        }
        catch { return null; }
    }

    private static string FormatWmiDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length < 8) return "N/A";
        return $"{raw[..4]}-{raw[4..6]}-{raw[6..8]}";
    }

    private static string DecodeSmbiosMemoryType(int code) => code switch
    {
        18 or 20 => "DDR",
        19 or 21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => "RAM"
    };

    private static string DecodeFormFactor(int code) => code switch
    {
        8 => "DIMM",
        12 => "SO-DIMM",
        13 => "Soldered (Row of Chips)",
        _ => "Module"
    };

    public static bool IsUpsIndicator(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (text.Contains("UPS", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Back-UPS", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Smart-UPS", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("CyberPower", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Eaton", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Tripp Lite", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("Uninterruptible", StringComparison.OrdinalIgnoreCase));

    private static SystemFormFactor DetectSystemFormFactor()
    {
        SystemFormFactor detected = SystemFormFactor.Unknown;
        QueryWmi("root\\CIMV2", "SELECT ChassisTypes FROM Win32_SystemEnclosure", obj =>
        {
            if (obj["ChassisTypes"] is Array arr)
            {
                foreach (var item in arr)
                {
                    if (item is null) continue;
                    int code = Convert.ToInt32(item);
                    detected = ClassifyChassisType(code);
                    if (detected != SystemFormFactor.Unknown) break;
                }
            }
        });
        return detected;
    }

    public static SystemFormFactor ClassifyChassisType(int smbiosChassisType) => smbiosChassisType switch
    {
        3 or 4 or 5 or 6 or 7 or 15 => SystemFormFactor.Desktop,
        8 or 9 or 10 or 11 or 14 or 31 or 32 => SystemFormFactor.Laptop,
        13 => SystemFormFactor.AllInOne,
        16 or 35 or 36 => SystemFormFactor.MiniPc,
        17 or 23 or 25 or 28 or 29 => SystemFormFactor.Server,
        24 or 30 => SystemFormFactor.Tablet,
        34 => SystemFormFactor.MiniPc,
        _ => SystemFormFactor.Unknown
    };
}

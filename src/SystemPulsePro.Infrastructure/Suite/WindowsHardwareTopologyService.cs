using System.Management;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using SystemPulsePro.Core.Diagnostics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Suite;

/// <summary>
/// Read-only hierarchical hardware topology explorer.
/// Windows logical processor, cache, NUMA, processor-group, and hybrid efficiency-class discovery
/// is adapted from open-mpi/hwloc (hwloc/topology-windows.c, BSD-3-Clause, commit 560beb35f5a5bda36d6e2de383ce8d750fc3f071).
/// Complemented by .NET Runtime Intrinsics ISA detection, WMI SMBIOS memory discovery, and
/// Windows CfgMgr32 DEVPKEY_PciDevice_* link-capability queries.
/// </summary>
public sealed class WindowsHardwareTopologyService : IHardwareTopologyService
{
    public Task<HardwareTopologySnapshot> CaptureTopologyAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CaptureTopologyCore(cancellationToken), cancellationToken);
    }

    private static HardwareTopologySnapshot CaptureTopologyCore(CancellationToken ct)
    {
        var cpuName = QueryCpuBrandName();
        var isaList = DetectInstructionSets();
        var procTopology = QueryProcessorTopology();
        ct.ThrowIfCancellationRequested();

        var (memoryNode, memorySummary) = BuildMemoryTopologyNode();
        ct.ThrowIfCancellationRequested();

        var (pcieNode, pcieCount) = BuildPcieTopologyNode();
        ct.ThrowIfCancellationRequested();

        var (usbNode, usbCount) = BuildUsbTopologyNode();
        ct.ThrowIfCancellationRequested();

        var cpuRoot = BuildCpuHierarchyNode(cpuName, procTopology, isaList);
        var roots = new List<HardwareTopologyNode>
        {
            cpuRoot,
            memoryNode,
            pcieNode,
            usbNode
        };

        return new HardwareTopologySnapshot
        {
            CapturedAtUtc = DateTime.UtcNow,
            UpstreamAttribution = "CPU/Cache/NUMA Win32 topology logic adapted from open-mpi/hwloc (BSD-3-Clause, commit 560beb3); PCIe link capabilities via Windows CfgMgr32 DEVPKEY_PciDevice APIs; Memory/USB via WMI/SMBIOS.",
            CpuName = cpuName,
            PackageCount = Math.Max(1, procTopology.Packages.Count),
            PhysicalCoreCount = Math.Max(1, procTopology.Cores.Count),
            LogicalProcessorCount = Math.Max(Environment.ProcessorCount, procTopology.TotalLogicalProcessors),
            PerformanceCoreCount = procTopology.PerformanceCoreCount,
            EfficiencyCoreCount = procTopology.EfficiencyCoreCount,
            HasHybridCores = procTopology.HasHybridCores,
            SmtEnabled = procTopology.SmtEnabled,
            NumaNodeCount = Math.Max(1, procTopology.NumaNodes.Count),
            ProcessorGroupCount = Math.Max(1, procTopology.ProcessorGroups.Count),
            InstructionSets = isaList,
            CacheSummary = procTopology.CacheSummary,
            MemorySummary = memorySummary,
            PcieDeviceCount = pcieCount,
            UsbDeviceCount = usbCount,
            RootNodes = roots
        };
    }

    private static string QueryCpuBrandName()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch { }

        return $"{RuntimeInformation.ProcessArchitecture} Processor";
    }

    private static IReadOnlyList<string> DetectInstructionSets()
    {
        var list = new List<string>();
        if (X86Base.IsSupported)
        {
            if (Sse.IsSupported) list.Add("SSE");
            if (Sse2.IsSupported) list.Add("SSE2");
            if (Sse3.IsSupported) list.Add("SSE3");
            if (Ssse3.IsSupported) list.Add("SSSE3");
            if (Sse41.IsSupported) list.Add("SSE4.1");
            if (Sse42.IsSupported) list.Add("SSE4.2");
            if (Popcnt.IsSupported) list.Add("POPCNT");
            if (Lzcnt.IsSupported) list.Add("LZCNT");
            if (Bmi1.IsSupported) list.Add("BMI1");
            if (Bmi2.IsSupported) list.Add("BMI2");
            if (Pclmulqdq.IsSupported) list.Add("PCLMULQDQ");
            if (global::System.Runtime.Intrinsics.X86.Aes.IsSupported) list.Add("AES-NI");
            if (Avx.IsSupported) list.Add("AVX");
            if (Avx2.IsSupported) list.Add("AVX2");
            if (Fma.IsSupported) list.Add("FMA3");
            if (AvxVnni.IsSupported) list.Add("AVX-VNNI");
            if (Avx512F.IsSupported) list.Add("AVX-512F");
            if (Avx512BW.IsSupported) list.Add("AVX-512BW");
            if (Avx512CD.IsSupported) list.Add("AVX-512CD");
            if (Avx512DQ.IsSupported) list.Add("AVX-512DQ");
            if (Avx512F.VL.IsSupported) list.Add("AVX-512VL");
            if (Avx512Vbmi.IsSupported) list.Add("AVX-512VBMI");
            if (X86Serialize.IsSupported) list.Add("SERIALIZE");
        }
        else if (ArmBase.IsSupported)
        {
            list.Add("ARM64");
            if (AdvSimd.IsSupported) list.Add("NEON/AdvSIMD");
            if (global::System.Runtime.Intrinsics.Arm.Aes.IsSupported) list.Add("ARM-AES");
            if (Sha1.IsSupported) list.Add("SHA1");
            if (Sha256.IsSupported) list.Add("SHA256");
            if (Crc32.IsSupported) list.Add("CRC32");
            if (Dp.IsSupported) list.Add("DotProd");
        }
        return list;
    }

    private sealed record CoreInfo(int Index, ushort Group, ulong Mask, byte EfficiencyClass, bool IsSmt, int LogicalCount);
    private sealed record CacheInfo(byte Level, string CacheType, uint SizeBytes, byte Associativity, ushort LineSize, ushort Group, ulong Mask);
    private sealed record NumaInfo(uint NodeNumber, ushort Group, ulong Mask);
    private sealed record GroupInfo(ushort GroupIndex, byte MaxProcessors, byte ActiveProcessors, ulong ActiveMask);
    private sealed record PackageInfo(int Index, ushort Group, ulong Mask);

    private sealed class ProcessorTopologyData
    {
        public List<PackageInfo> Packages { get; } = [];
        public List<CoreInfo> Cores { get; } = [];
        public List<CacheInfo> Caches { get; } = [];
        public List<NumaInfo> NumaNodes { get; } = [];
        public List<GroupInfo> ProcessorGroups { get; } = [];
        public int TotalLogicalProcessors { get; set; }
        public int PerformanceCoreCount { get; set; }
        public int EfficiencyCoreCount { get; set; }
        public bool HasHybridCores { get; set; }
        public bool SmtEnabled { get; set; }
        public string CacheSummary { get; set; } = "N/A";
    }

    /// <summary>
    /// Queries Win32 GetLogicalProcessorInformationEx(RelationAll) following the hwloc Windows backend
    /// record-walking strategy (open-mpi/hwloc topology-windows.c, BSD-3-Clause).
    /// </summary>
    private static ProcessorTopologyData QueryProcessorTopology()
    {
        var data = new ProcessorTopologyData();
        uint length = 0;
        GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationAll, 0, ref length);
        if (length == 0)
        {
            data.TotalLogicalProcessors = Environment.ProcessorCount;
            return data;
        }

        nint buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationAll, buffer, ref length))
            {
                data.TotalLogicalProcessors = Environment.ProcessorCount;
                return data;
            }

            long offset = 0;
            int coreIdx = 0;
            int pkgIdx = 0;

            while (offset < length)
            {
                nint entryPtr = nint.Add(buffer, (int)offset);
                var relationship = (LOGICAL_PROCESSOR_RELATIONSHIP)Marshal.ReadInt32(entryPtr, 0);
                uint size = (uint)Marshal.ReadInt32(entryPtr, 4);
                if (size == 0) break;

                // Union payload begins at offset 8 on x64 and x86
                nint payloadPtr = nint.Add(entryPtr, 8);

                switch (relationship)
                {
                    case LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore:
                    {
                        byte flags = Marshal.ReadByte(payloadPtr, 0);
                        byte effClass = Marshal.ReadByte(payloadPtr, 1);
                        ushort groupCount = (ushort)Marshal.ReadInt16(payloadPtr, 22);
                        ulong mask = 0;
                        ushort group = 0;
                        if (groupCount > 0)
                        {
                            // GROUP_AFFINITY starts at payload offset 24 (Flags[1]+EffClass[1]+Reserved[20]+GroupCount[2])
                            mask = (ulong)Marshal.ReadInt64(payloadPtr, 24);
                            group = (ushort)Marshal.ReadInt16(payloadPtr, 32);
                        }
                        int logicalCount = Math.Max(1, BitOperations.PopCount(mask));
                        bool isSmt = (flags & 1) != 0 || logicalCount > 1;
                        data.Cores.Add(new CoreInfo(coreIdx++, group, mask, effClass, isSmt, logicalCount));
                        break;
                    }
                    case LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorPackage:
                    {
                        ushort groupCount = (ushort)Marshal.ReadInt16(payloadPtr, 22);
                        ulong mask = groupCount > 0 ? (ulong)Marshal.ReadInt64(payloadPtr, 24) : 0;
                        ushort group = groupCount > 0 ? (ushort)Marshal.ReadInt16(payloadPtr, 32) : (ushort)0;
                        data.Packages.Add(new PackageInfo(pkgIdx++, group, mask));
                        break;
                    }
                    case LOGICAL_PROCESSOR_RELATIONSHIP.RelationCache:
                    {
                        byte level = Marshal.ReadByte(payloadPtr, 0);
                        byte assoc = Marshal.ReadByte(payloadPtr, 1);
                        ushort lineSize = (ushort)Marshal.ReadInt16(payloadPtr, 2);
                        uint cacheSize = (uint)Marshal.ReadInt32(payloadPtr, 4);
                        int cacheTypeInt = Marshal.ReadInt32(payloadPtr, 8);
                        string cacheType = cacheTypeInt switch
                        {
                            0 => "Unified",
                            1 => "Instruction",
                            2 => "Data",
                            3 => "Trace",
                            _ => "Other"
                        };
                        // Reserved[18] + GroupCount[2] => GroupMask at payload offset 32 (12 + 20)
                        ulong mask = (ulong)Marshal.ReadInt64(payloadPtr, 32);
                        ushort group = (ushort)Marshal.ReadInt16(payloadPtr, 40);
                        data.Caches.Add(new CacheInfo(level, cacheType, cacheSize, assoc, lineSize, group, mask));
                        break;
                    }
                    case LOGICAL_PROCESSOR_RELATIONSHIP.RelationNumaNode:
                    {
                        uint nodeNum = (uint)Marshal.ReadInt32(payloadPtr, 0);
                        // NodeNumber[4] + Reserved[18] + GroupCount[2] = 24
                        ulong mask = (ulong)Marshal.ReadInt64(payloadPtr, 24);
                        ushort group = (ushort)Marshal.ReadInt16(payloadPtr, 32);
                        data.NumaNodes.Add(new NumaInfo(nodeNum, group, mask));
                        break;
                    }
                    case LOGICAL_PROCESSOR_RELATIONSHIP.RelationGroup:
                    {
                        ushort activeGroupCount = (ushort)Marshal.ReadInt16(payloadPtr, 2);
                        // MaxGroupCount[2] + ActiveGroupCount[2] + Reserved[20] = 24
                        // Each PROCESSOR_GROUP_INFO is 48 bytes on x64 (Max[1]+Active[1]+Res[38]+ActiveMask[8])
                        for (ushort g = 0; g < activeGroupCount; g++)
                        {
                            int gOffset = 24 + g * 48;
                            if (offset + 8 + gOffset + 48 > length) break;
                            byte maxP = Marshal.ReadByte(payloadPtr, gOffset);
                            byte actP = Marshal.ReadByte(payloadPtr, gOffset + 1);
                            ulong actMask = (ulong)Marshal.ReadInt64(payloadPtr, gOffset + 40);
                            data.ProcessorGroups.Add(new GroupInfo(g, maxP, actP, actMask));
                        }
                        break;
                    }
                }

                offset += size;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        data.TotalLogicalProcessors = data.Cores.Sum(c => c.LogicalCount);
        if (data.TotalLogicalProcessors == 0)
            data.TotalLogicalProcessors = Environment.ProcessorCount;

        data.SmtEnabled = data.Cores.Any(c => c.IsSmt);

        var distinctEff = data.Cores.Select(c => c.EfficiencyClass).Distinct().OrderBy(v => v).ToList();
        if (distinctEff.Count > 1)
        {
            byte maxEff = distinctEff[^1];
            data.HasHybridCores = true;
            data.PerformanceCoreCount = data.Cores.Count(c => c.EfficiencyClass == maxEff);
            data.EfficiencyCoreCount = data.Cores.Count(c => c.EfficiencyClass < maxEff);
        }
        else
        {
            data.HasHybridCores = false;
            data.PerformanceCoreCount = data.Cores.Count;
            data.EfficiencyCoreCount = 0;
        }

        // Summarize caches cleanly (L1d, L1i, L2, L3)
        var cacheParts = new List<string>();
        foreach (var grp in data.Caches
                     .GroupBy(c => (c.Level, c.CacheType))
                     .OrderBy(g => g.Key.Level)
                     .ThenBy(g => g.Key.CacheType))
        {
            long totalBytes = grp.Sum(x => (long)x.SizeBytes);
            string label = grp.Key.Level == 1
                ? (grp.Key.CacheType == "Data" ? "L1d" : grp.Key.CacheType == "Instruction" ? "L1i" : "L1")
                : $"L{grp.Key.Level}";
            cacheParts.Add($"{label}: {FormatBytes(totalBytes)} ({grp.Count()}× {FormatBytes(grp.First().SizeBytes)})");
        }
        data.CacheSummary = cacheParts.Count > 0 ? string.Join(" · ", cacheParts) : "N/A";
        return data;
    }

    private static HardwareTopologyNode BuildCpuHierarchyNode(string cpuName, ProcessorTopologyData topo, IReadOnlyList<string> isaList)
    {
        var packageChildren = new List<HardwareTopologyNode>();
        var packages = topo.Packages.Count > 0
            ? topo.Packages
            : [new PackageInfo(0, 0, topo.Cores.Aggregate(0UL, (a, c) => a | c.Mask))];

        byte maxEff = topo.Cores.Count > 0 ? topo.Cores.Max(c => c.EfficiencyClass) : (byte)0;

        foreach (var pkg in packages)
        {
            var pkgCores = topo.Cores.Where(c => c.Group == pkg.Group && (pkg.Mask == 0 || (c.Mask & pkg.Mask) != 0)).ToList();
            if (pkgCores.Count == 0 && packages.Count == 1) pkgCores = topo.Cores;

            var coreNodes = new List<HardwareTopologyNode>();
            foreach (var core in pkgCores)
            {
                string coreKind = topo.HasHybridCores
                    ? (core.EfficiencyClass == maxEff ? "P-Core (Performance)" : "E-Core (Efficiency)")
                    : "Standard Core";
                var logicalIds = ExpandMaskBitIndices(core.Mask);
                var coreCaches = topo.Caches
                    .Where(ca => ca.Group == core.Group && (ca.Mask & core.Mask) != 0)
                    .OrderBy(ca => ca.Level)
                    .ToList();

                var logicalNodes = logicalIds.Select(lp => new HardwareTopologyNode
                {
                    Id = $"cpu-pkg{pkg.Index}-core{core.Index}-lp{lp}",
                    Category = "Logical Processor",
                    Name = $"Logical Processor #{lp} (Group {core.Group})",
                    Summary = $"Affinity Bit 0x{(1UL << (lp % 64)):X}",
                    IconGlyph = "\uE950",
                    Properties =
                    [
                        new KeyValueRow("Logical Processor Index", lp.ToString()),
                        new KeyValueRow("Processor Group", core.Group.ToString()),
                        new KeyValueRow("Parent Physical Core", $"Core #{core.Index}"),
                        new KeyValueRow("Core Class", coreKind)
                    ]
                }).ToList();

                var props = new List<KeyValueRow>
                {
                    new("Physical Core Index", $"Core #{core.Index}"),
                    new("Core Architecture Class", coreKind),
                    new("EfficiencyClass Raw", core.EfficiencyClass.ToString()),
                    new("SMT / Hyper-Threading", core.IsSmt ? $"Enabled ({core.LogicalCount} threads)" : "Disabled (1 thread)"),
                    new("Logical Processor IDs", string.Join(", ", logicalIds.Select(i => $"#{i}"))),
                    new("Affinity Mask", $"Group {core.Group} · 0x{core.Mask:X}")
                };

                foreach (var ca in coreCaches)
                {
                    props.Add(new KeyValueRow(
                        $"L{ca.Level} {ca.CacheType} Cache",
                        $"{FormatBytes(ca.SizeBytes)} · Line {ca.LineSize} B · {(ca.Associativity == 0xFF ? "Fully Associative" : $"{ca.Associativity}-way")}"));
                }

                coreNodes.Add(new HardwareTopologyNode
                {
                    Id = $"cpu-pkg{pkg.Index}-core{core.Index}",
                    Category = "Physical Core",
                    Name = $"Core #{core.Index} · {(topo.HasHybridCores ? (core.EfficiencyClass == maxEff ? "P-Core" : "E-Core") : "Core")} ({core.LogicalCount}T)",
                    Summary = $"Logical CPUs: {string.Join(", ", logicalIds.Select(i => $"#{i}"))}",
                    IconGlyph = "\uE950",
                    Properties = props,
                    Children = logicalNodes
                });
            }

            // Cache summary child group
            var cacheNodes = topo.Caches
                .GroupBy(c => (c.Level, c.CacheType, c.SizeBytes, c.Associativity, c.LineSize))
                .OrderBy(g => g.Key.Level)
                .Select((g, i) => new HardwareTopologyNode
                {
                    Id = $"cache-pkg{pkg.Index}-{i}",
                    Category = "Cache",
                    Name = $"L{g.Key.Level} {g.Key.CacheType} Cache — {g.Count()}× {FormatBytes(g.Key.SizeBytes)}",
                    Summary = $"Total {FormatBytes(g.Count() * (long)g.Key.SizeBytes)} · {g.Key.LineSize} B line",
                    IconGlyph = "\uE964",
                    Properties =
                    [
                        new KeyValueRow("Level", $"L{g.Key.Level}"),
                        new KeyValueRow("Type", g.Key.CacheType),
                        new KeyValueRow("Instance Count", g.Count().ToString()),
                        new KeyValueRow("Size Per Instance", FormatBytes(g.Key.SizeBytes)),
                        new KeyValueRow("Total Combined Size", FormatBytes(g.Count() * (long)g.Key.SizeBytes)),
                        new KeyValueRow("Associativity", g.Key.Associativity == 0xFF ? "Fully Associative" : $"{g.Key.Associativity}-way"),
                        new KeyValueRow("Cache Line Size", $"{g.Key.LineSize} bytes")
                    ]
                }).ToList();

            var pkgChildren = new List<HardwareTopologyNode>
            {
                new()
                {
                    Id = $"pkg{pkg.Index}-cores",
                    Category = "Core Cluster",
                    Name = $"Physical Cores ({pkgCores.Count}C / {pkgCores.Sum(c => c.LogicalCount)}T)",
                    Summary = topo.HasHybridCores
                        ? $"{topo.PerformanceCoreCount} P-Cores + {topo.EfficiencyCoreCount} E-Cores"
                        : (topo.SmtEnabled ? "SMT / Hyper-Threading Active" : "1 Thread per Core"),
                    IconGlyph = "\uE950",
                    Properties =
                    [
                        new KeyValueRow("Physical Cores", pkgCores.Count.ToString()),
                        new KeyValueRow("Logical Processors", pkgCores.Sum(c => c.LogicalCount).ToString()),
                        new KeyValueRow("Hybrid P/E Topology", topo.HasHybridCores ? $"Yes ({topo.PerformanceCoreCount} P + {topo.EfficiencyCoreCount} E)" : "Homogeneous Cores"),
                        new KeyValueRow("SMT / Hyper-Threading", topo.SmtEnabled ? "Enabled" : "Disabled")
                    ],
                    Children = coreNodes
                },
                new()
                {
                    Id = $"pkg{pkg.Index}-caches",
                    Category = "Cache Hierarchy",
                    Name = $"Cache Hierarchy ({cacheNodes.Count} levels/types)",
                    Summary = topo.CacheSummary,
                    IconGlyph = "\uE964",
                    Properties = [new KeyValueRow("Cache Summary", topo.CacheSummary)],
                    Children = cacheNodes
                }
            };

            if (topo.NumaNodes.Count > 0)
            {
                pkgChildren.Add(new HardwareTopologyNode
                {
                    Id = $"pkg{pkg.Index}-numa",
                    Category = "NUMA",
                    Name = $"NUMA Nodes ({topo.NumaNodes.Count})",
                    Summary = topo.NumaNodes.Count == 1 ? "Unified Memory Access (Single NUMA Node)" : $"{topo.NumaNodes.Count} NUMA Domains",
                    IconGlyph = "\uE839",
                    Properties = topo.NumaNodes.Select(n => new KeyValueRow($"NUMA Node #{n.NodeNumber}", $"Group {n.Group} · Mask 0x{n.Mask:X} ({BitOperations.PopCount(n.Mask)} logical CPUs)")).ToList()
                });
            }

            if (topo.ProcessorGroups.Count > 0)
            {
                pkgChildren.Add(new HardwareTopologyNode
                {
                    Id = $"pkg{pkg.Index}-groups",
                    Category = "Processor Groups",
                    Name = $"Windows Processor Groups ({topo.ProcessorGroups.Count})",
                    Summary = string.Join(", ", topo.ProcessorGroups.Select(g => $"Group {g.GroupIndex}: {g.ActiveProcessors}/{g.MaxProcessors}")),
                    IconGlyph = "\uE770",
                    Properties = topo.ProcessorGroups.Select(g => new KeyValueRow($"Group {g.GroupIndex}", $"Active: {g.ActiveProcessors} / Max: {g.MaxProcessors} · Mask 0x{g.ActiveMask:X}")).ToList()
                });
            }

            packageChildren.Add(new HardwareTopologyNode
            {
                Id = $"cpu-pkg-{pkg.Index}",
                Category = "CPU Socket / Package",
                Name = $"Socket / Package #{pkg.Index} — {cpuName}",
                Summary = $"{pkgCores.Count} Cores / {pkgCores.Sum(c => c.LogicalCount)} Threads",
                IconGlyph = "\uE950",
                Properties =
                [
                    new KeyValueRow("Processor Model", cpuName),
                    new KeyValueRow("Socket / Package Index", pkg.Index.ToString()),
                    new KeyValueRow("Physical / Logical", $"{pkgCores.Count} / {pkgCores.Sum(c => c.LogicalCount)}"),
                    new KeyValueRow("SMT / Hyper-Threading", topo.SmtEnabled ? "Enabled" : "Disabled"),
                    new KeyValueRow("Instruction Sets", isaList.Count > 0 ? string.Join(", ", isaList) : "Unknown")
                ],
                Children = pkgChildren
            });
        }

        return new HardwareTopologyNode
        {
            Id = "root-cpu",
            Category = "Processor Subsystem",
            Name = $"Processors & Cache Topology ({packages.Count} Package, {topo.Cores.Count}C/{topo.TotalLogicalProcessors}T)",
            Summary = cpuName,
            IconGlyph = "\uE950",
            Properties =
            [
                new KeyValueRow("Processor", cpuName),
                new KeyValueRow("Packages / Sockets", packages.Count.ToString()),
                new KeyValueRow("Physical Cores", topo.Cores.Count.ToString()),
                new KeyValueRow("Logical Processors", topo.TotalLogicalProcessors.ToString()),
                new KeyValueRow("Hybrid Core Layout", topo.HasHybridCores ? $"{topo.PerformanceCoreCount} P-Cores + {topo.EfficiencyCoreCount} E-Cores" : "Uniform"),
                new KeyValueRow("NUMA Nodes / Groups", $"{Math.Max(1, topo.NumaNodes.Count)} NUMA / {Math.Max(1, topo.ProcessorGroups.Count)} Group(s)"),
                new KeyValueRow("Cache Summary", topo.CacheSummary),
                new KeyValueRow("Supported ISA Extensions", isaList.Count > 0 ? string.Join(", ", isaList) : "N/A")
            ],
            Children = packageChildren
        };
    }

    private static (HardwareTopologyNode Node, string Summary) BuildMemoryTopologyNode()
    {
        var dimmNodes = new List<HardwareTopologyNode>();
        long totalBytes = 0;
        int slotsTotal = 0;
        string eccStatus = "Non-ECC / Standard";

        try
        {
            using var arrSearcher = new ManagementObjectSearcher("SELECT MemoryDevices, MemoryErrorCorrection FROM Win32_PhysicalMemoryArray");
            foreach (ManagementObject arr in arrSearcher.Get())
            {
                if (arr["MemoryDevices"] is not null)
                    slotsTotal += Convert.ToInt32(arr["MemoryDevices"]);
                int ecc = arr["MemoryErrorCorrection"] is not null ? Convert.ToInt32(arr["MemoryErrorCorrection"]) : 0;
                eccStatus = ecc switch
                {
                    5 => "Single-bit ECC",
                    6 => "Multi-bit ECC",
                    7 => "CRC",
                    3 => "None (Non-ECC)",
                    _ => "Not Reported"
                };
            }
        }
        catch { }

        var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SMBIOSMemoryType, DataWidth, TotalWidth, FormFactor FROM Win32_PhysicalMemory");
            int idx = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                ulong cap = obj["Capacity"] is not null ? Convert.ToUInt64(obj["Capacity"]) : 0;
                totalBytes += (long)cap;
                string bank = obj["BankLabel"]?.ToString()?.Trim() ?? "Unknown Bank";
                string locator = obj["DeviceLocator"]?.ToString()?.Trim() ?? $"DIMM #{idx}";
                channels.Add(bank);
                uint speed = obj["ConfiguredClockSpeed"] is not null ? Convert.ToUInt32(obj["ConfiguredClockSpeed"]) :
                             (obj["Speed"] is not null ? Convert.ToUInt32(obj["Speed"]) : 0);
                string vendor = obj["Manufacturer"]?.ToString()?.Trim() ?? "Unknown";
                string part = obj["PartNumber"]?.ToString()?.Trim() ?? "N/A";
                int memTypeCode = obj["SMBIOSMemoryType"] is not null ? Convert.ToInt32(obj["SMBIOSMemoryType"]) : 0;
                string memType = MapSmbiosMemoryType(memTypeCode);
                int dataWidth = obj["DataWidth"] is not null ? Convert.ToInt32(obj["DataWidth"]) : 0;
                int totalWidth = obj["TotalWidth"] is not null ? Convert.ToInt32(obj["TotalWidth"]) : 0;
                bool dimmEcc = totalWidth > dataWidth && dataWidth > 0;
                if (dimmEcc) eccStatus = $"ECC Active ({totalWidth}-bit / {dataWidth}-bit data)";

                dimmNodes.Add(new HardwareTopologyNode
                {
                    Id = $"dimm-{idx++}",
                    Category = "DIMM Module",
                    Name = $"{locator} — {FormatBytes((long)cap)} {memType} @ {(speed > 0 ? $"{speed} MT/s" : "N/A")}",
                    Summary = $"{bank} · {vendor}",
                    IconGlyph = "\uE964",
                    Properties =
                    [
                        new KeyValueRow("Slot / Device Locator", locator),
                        new KeyValueRow("Channel / Bank Label", bank),
                        new KeyValueRow("Capacity", FormatBytes((long)cap)),
                        new KeyValueRow("Memory Type", memType),
                        new KeyValueRow("Configured Speed", speed > 0 ? $"{speed} MT/s" : "N/A"),
                        new KeyValueRow("Manufacturer", vendor),
                        new KeyValueRow("Part Number", part),
                        new KeyValueRow("Bus Width / ECC", totalWidth > 0 ? $"{totalWidth}-bit total / {dataWidth}-bit data ({(dimmEcc ? "ECC" : "Non-ECC")})" : "N/A")
                    ]
                });
            }
        }
        catch { }

        string summary = totalBytes > 0
            ? $"{FormatBytes(totalBytes)} across {dimmNodes.Count}/{(slotsTotal > 0 ? slotsTotal : dimmNodes.Count)} slots · {eccStatus}"
            : "SMBIOS DIMM telemetry unavailable";

        var node = new HardwareTopologyNode
        {
            Id = "root-memory",
            Category = "Memory Subsystem",
            Name = $"System Memory & DIMM Topology ({dimmNodes.Count} populated)",
            Summary = summary,
            IconGlyph = "\uE964",
            Properties =
            [
                new KeyValueRow("Total Installed Capacity", totalBytes > 0 ? FormatBytes(totalBytes) : "N/A"),
                new KeyValueRow("Populated / Total DIMM Slots", $"{dimmNodes.Count} / {(slotsTotal > 0 ? slotsTotal.ToString() : "N/A")}"),
                new KeyValueRow("Observed Memory Banks", channels.Count > 0 ? string.Join(", ", channels) : "N/A"),
                new KeyValueRow("ECC Support Status", eccStatus)
            ],
            Children = dimmNodes
        };

        return (node, summary);
    }

    public static string MapSmbiosMemoryType(int memTypeCode) => memTypeCode switch
    {
        24 => "DDR3",
        26 => "DDR4",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => memTypeCode > 0 ? $"SMBIOS Type {memTypeCode}" : "DDR"
    };

    private sealed class PciRawDevice
    {
        public required string InstanceId { get; init; }
        public required string Name { get; init; }
        public string PnpClass { get; init; } = "System";
        public string Manufacturer { get; init; } = "Unknown";
        public string? ParentInstanceId { get; set; }
        public uint? BusNumber { get; set; }
        public uint? Address { get; set; }
        public uint? CurrentLinkSpeed { get; set; }
        public uint? CurrentLinkWidth { get; set; }
        public uint? MaxLinkSpeed { get; set; }
        public uint? MaxLinkWidth { get; set; }
    }

    private static (HardwareTopologyNode Node, int Count) BuildPcieTopologyNode()
    {
        var devices = new Dictionary<string, PciRawDevice>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, Name, PNPClass, Manufacturer FROM Win32_PnPEntity WHERE DeviceID LIKE 'PCI\\\\%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                var id = obj["DeviceID"]?.ToString();
                if (string.IsNullOrWhiteSpace(id)) continue;
                var dev = new PciRawDevice
                {
                    InstanceId = id,
                    Name = obj["Name"]?.ToString()?.Trim() ?? id,
                    PnpClass = obj["PNPClass"]?.ToString()?.Trim() ?? "PCI Device",
                    Manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? "Unknown"
                };

                EnrichPciPropertiesViaCfgMgr(dev);
                devices[id] = dev;
            }
        }
        catch { }

        // Build parent -> child map among discovered PCI devices
        var childrenMap = new Dictionary<string, List<PciRawDevice>>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<PciRawDevice>();

        foreach (var dev in devices.Values)
        {
            if (!string.IsNullOrWhiteSpace(dev.ParentInstanceId) && devices.ContainsKey(dev.ParentInstanceId))
            {
                if (!childrenMap.TryGetValue(dev.ParentInstanceId, out var list))
                {
                    list = [];
                    childrenMap[dev.ParentInstanceId] = list;
                }
                list.Add(dev);
            }
            else
            {
                roots.Add(dev);
            }
        }

        HardwareTopologyNode ConvertPci(PciRawDevice d, int depth)
        {
            var kids = depth < 6 && childrenMap.TryGetValue(d.InstanceId, out var cList)
                ? cList.OrderBy(c => c.BusNumber ?? 999).ThenBy(c => c.Name).Select(c => ConvertPci(c, depth + 1)).ToList()
                : [];

            string linkSummary = FormatPcieLink(d.CurrentLinkSpeed, d.CurrentLinkWidth, d.MaxLinkSpeed, d.MaxLinkWidth);
            string bdf = d.BusNumber.HasValue && d.Address.HasValue
                ? $"Bus {d.BusNumber.Value:X2}:Dev {(d.Address.Value >> 16) & 0x1F:X2}.Fn {d.Address.Value & 0x7}"
                : "N/A";

            string glyph = d.PnpClass.Equals("Display", StringComparison.OrdinalIgnoreCase) ? "\uE7F4"
                : d.PnpClass.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) ? "\uEDA2"
                : "\uE964";

            var props = new List<KeyValueRow>
            {
                new("Device Name", d.Name),
                new("Device Class", d.PnpClass),
                new("Manufacturer", d.Manufacturer),
                new("PCI Bus / Device / Function", bdf),
                new("Negotiated PCIe Link", FormatSinglePcieLink(d.CurrentLinkSpeed, d.CurrentLinkWidth)),
                new("Maximum PCIe Capability", FormatSinglePcieLink(d.MaxLinkSpeed, d.MaxLinkWidth)),
                new("Hardware Instance ID", RedactInstanceSerial(d.InstanceId))
            };

            return new HardwareTopologyNode
            {
                Id = $"pci-{d.InstanceId.GetHashCode():X}",
                Category = d.PnpClass,
                Name = d.Name,
                Summary = string.IsNullOrEmpty(linkSummary) ? $"{d.PnpClass} · {bdf}" : $"{linkSummary} · {bdf}",
                IconGlyph = glyph,
                Properties = props,
                Children = kids
            };
        }

        var rootNodes = roots
            .OrderByDescending(r => childrenMap.ContainsKey(r.InstanceId))
            .ThenBy(r => r.BusNumber ?? 999)
            .ThenBy(r => r.Name)
            .Select(r => ConvertPci(r, 0))
            .ToList();

        var root = new HardwareTopologyNode
        {
            Id = "root-pcie",
            Category = "PCIe Fabric",
            Name = $"PCI / PCIe Root Complex & Endpoints ({devices.Count} devices)",
            Summary = "Root complexes, PCIe bridges, GPUs, NVMe controllers & link widths",
            IconGlyph = "\uE7F4",
            Properties =
            [
                new KeyValueRow("Total PCI / PCIe Devices", devices.Count.ToString()),
                new KeyValueRow("Devices Reporting Link Speed", devices.Values.Count(d => d.CurrentLinkSpeed.HasValue).ToString()),
                new KeyValueRow("Discovery API", "Windows PnP + CfgMgr32 DEVPKEY_PciDevice_* (Read-only)")
            ],
            Children = rootNodes
        };

        return (root, devices.Count);
    }

    private static (HardwareTopologyNode Node, int Count) BuildUsbTopologyNode()
    {
        var controllerNodes = new List<HardwareTopologyNode>();
        int totalDevices = 0;

        try
        {
            var controllers = new Dictionary<string, (string Name, List<HardwareTopologyNode> Children)>(StringComparer.OrdinalIgnoreCase);
            using (var ctrlSearcher = new ManagementObjectSearcher("SELECT DeviceID, Name FROM Win32_USBController"))
            {
                foreach (ManagementObject obj in ctrlSearcher.Get())
                {
                    var id = obj["DeviceID"]?.ToString();
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    controllers[id] = (obj["Name"]?.ToString()?.Trim() ?? id, []);
                }
            }

            var orphanUsb = new List<HardwareTopologyNode>();
            using (var usbSearcher = new ManagementObjectSearcher(
                       "SELECT DeviceID, Name, Manufacturer, PNPClass FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\%'"))
            {
                int idx = 0;
                foreach (ManagementObject obj in usbSearcher.Get())
                {
                    var id = obj["DeviceID"]?.ToString();
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var name = obj["Name"]?.ToString()?.Trim() ?? id;
                    var mfg = obj["Manufacturer"]?.ToString()?.Trim() ?? "Unknown";
                    var cls = obj["PNPClass"]?.ToString()?.Trim() ?? "USB";

                    totalDevices++;
                    var childNode = new HardwareTopologyNode
                    {
                        Id = $"usb-{idx++}",
                        Category = cls,
                        Name = name,
                        Summary = $"{cls} · {mfg}",
                        IconGlyph = "\uE88E",
                        Properties =
                        [
                            new KeyValueRow("Device Name", name),
                            new KeyValueRow("Class", cls),
                            new KeyValueRow("Manufacturer", mfg),
                            new KeyValueRow("USB Path", RedactInstanceSerial(id))
                        ]
                    };

                    // Walk up CfgMgr parent chain to associate with USB host controller
                    string? matchedCtrl = FindAncestorController(id, controllers.Keys);
                    if (matchedCtrl is not null)
                        controllers[matchedCtrl].Children.Add(childNode);
                    else
                        orphanUsb.Add(childNode);
                }
            }

            foreach (var kv in controllers)
            {
                controllerNodes.Add(new HardwareTopologyNode
                {
                    Id = $"usbctrl-{kv.Key.GetHashCode():X}",
                    Category = "USB Host Controller",
                    Name = $"{kv.Value.Name} ({kv.Value.Children.Count} devices)",
                    Summary = RedactInstanceSerial(kv.Key),
                    IconGlyph = "\uE88E",
                    Properties =
                    [
                        new KeyValueRow("Controller Name", kv.Value.Name),
                        new KeyValueRow("Connected USB Devices", kv.Value.Children.Count.ToString()),
                        new KeyValueRow("Controller ID", RedactInstanceSerial(kv.Key))
                    ],
                    Children = kv.Value.Children
                });
            }

            if (orphanUsb.Count > 0)
            {
                controllerNodes.Add(new HardwareTopologyNode
                {
                    Id = "usb-other",
                    Category = "USB Devices",
                    Name = $"Other Enumerated USB Devices ({orphanUsb.Count})",
                    Summary = "Composite / virtual USB endpoints",
                    IconGlyph = "\uE88E",
                    Children = orphanUsb
                });
            }
        }
        catch { }

        var root = new HardwareTopologyNode
        {
            Id = "root-usb",
            Category = "USB Subsystem",
            Name = $"USB Controllers & Connected Devices ({totalDevices} devices)",
            Summary = $"{controllerNodes.Count} USB host controller group(s)",
            IconGlyph = "\uE88E",
            Properties =
            [
                new KeyValueRow("USB Host Controllers", controllerNodes.Count.ToString()),
                new KeyValueRow("Connected USB Endpoints", totalDevices.ToString())
            ],
            Children = controllerNodes
        };

        return (root, totalDevices);
    }

    private static string? FindAncestorController(string instanceId, IEnumerable<string> controllerIds)
    {
        var set = new HashSet<string>(controllerIds, StringComparer.OrdinalIgnoreCase);
        string? cur = instanceId;
        for (int hop = 0; hop < 8 && !string.IsNullOrWhiteSpace(cur); hop++)
        {
            if (CM_Locate_DevNodeW(out uint devInst, cur, 0) != 0) break;
            var parent = GetDevNodeStringProperty(devInst, in DEVPKEY_Device_Parent);
            if (string.IsNullOrWhiteSpace(parent)) break;
            if (set.Contains(parent)) return parent;
            cur = parent;
        }
        return null;
    }

    private static void EnrichPciPropertiesViaCfgMgr(PciRawDevice dev)
    {
        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, dev.InstanceId, 0) != 0)
                return;

            dev.ParentInstanceId = GetDevNodeStringProperty(devInst, in DEVPKEY_Device_Parent);
            dev.BusNumber = GetDevNodeUInt32Property(devInst, in DEVPKEY_Device_BusNumber);
            dev.Address = GetDevNodeUInt32Property(devInst, in DEVPKEY_Device_Address);
            dev.CurrentLinkSpeed = GetDevNodeUInt32Property(devInst, in DEVPKEY_PciDevice_CurrentLinkSpeed);
            dev.CurrentLinkWidth = GetDevNodeUInt32Property(devInst, in DEVPKEY_PciDevice_CurrentLinkWidth);
            dev.MaxLinkSpeed = GetDevNodeUInt32Property(devInst, in DEVPKEY_PciDevice_MaxLinkSpeed);
            dev.MaxLinkWidth = GetDevNodeUInt32Property(devInst, in DEVPKEY_PciDevice_MaxLinkWidth);
        }
        catch { }
    }

    private static string FormatSinglePcieLink(uint? speed, uint? width)
    {
        if (!speed.HasValue && !width.HasValue) return "Not Reported";
        string gen = speed switch
        {
            1 => "PCIe Gen1 (2.5 GT/s)",
            2 => "PCIe Gen2 (5.0 GT/s)",
            3 => "PCIe Gen3 (8.0 GT/s)",
            4 => "PCIe Gen4 (16.0 GT/s)",
            5 => "PCIe Gen5 (32.0 GT/s)",
            6 => "PCIe Gen6 (64.0 GT/s)",
            > 0 => $"PCIe Speed Code {speed}",
            _ => "PCIe"
        };
        return width is > 0 ? $"{gen} x{width.Value}" : gen;
    }

    private static string FormatPcieLink(uint? curSpeed, uint? curWidth, uint? maxSpeed, uint? maxWidth)
    {
        if (!curSpeed.HasValue && !curWidth.HasValue) return string.Empty;
        string cur = $"Gen{curSpeed?.ToString() ?? "?"} x{curWidth?.ToString() ?? "?"}";
        if (maxSpeed.HasValue || maxWidth.HasValue)
            return $"PCIe {cur} (Max Gen{maxSpeed?.ToString() ?? "?"} x{maxWidth?.ToString() ?? "?"})";
        return $"PCIe {cur}";
    }

    private static string RedactInstanceSerial(string instanceId)
    {
        // Keep Vendor/Device/Subsys IDs intact; mask long trailing instance tokens
        var parts = instanceId.Split('\\');
        if (parts.Length >= 3 && parts[2].Length > 10)
            parts[2] = parts[2][..6] + "…";
        return string.Join('\\', parts);
    }

    private static List<int> ExpandMaskBitIndices(ulong mask)
    {
        var result = new List<int>();
        for (int b = 0; b < 64; b++)
        {
            if ((mask & (1UL << b)) != 0) result.Add(b);
        }
        return result;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F1} GiB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):F1} MiB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KiB";
        return $"{bytes} B";
    }

    // ---------- Win32 P/Invoke (kernel32.dll + cfgmgr32.dll) ----------

    private enum LOGICAL_PROCESSOR_RELATIONSHIP
    {
        RelationProcessorCore = 0,
        RelationNumaNode = 1,
        RelationCache = 2,
        RelationProcessorPackage = 3,
        RelationGroup = 4,
        RelationAll = 0xffff
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(
        LOGICAL_PROCESSOR_RELATIONSHIP relationshipType,
        nint buffer,
        ref uint returnedLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private static readonly DEVPROPKEY DEVPKEY_Device_Parent = new() { fmtid = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), pid = 8 };
    private static readonly DEVPROPKEY DEVPKEY_Device_BusNumber = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 23 };
    private static readonly DEVPROPKEY DEVPKEY_Device_Address = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 30 };
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkSpeed = new() { fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), pid = 9 };
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkWidth = new() { fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), pid = 10 };
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkSpeed = new() { fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), pid = 11 };
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkWidth = new() { fmtid = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62"), pid = 12 };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    private static uint? GetDevNodeUInt32Property(uint devInst, in DEVPROPKEY key)
    {
        uint size = 4;
        var buf = new byte[4];
        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out _, buf, ref size, 0);
        if (cr == 0 && size >= 4)
            return BitConverter.ToUInt32(buf, 0);
        return null;
    }

    private static string? GetDevNodeStringProperty(uint devInst, in DEVPROPKEY key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(devInst, in key, out _, null, ref size, 0);
        if (size == 0 || size > 4096) return null;
        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, in key, out _, buf, ref size, 0) != 0) return null;
        return global::System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }
}

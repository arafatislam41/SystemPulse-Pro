// Derived from official CrystalDiskInfo v9.9.5 (https://github.com/hiyohiyo/CrystalDiskInfo):
// - StorageQuery.h & AtaSmart.cpp::GetSmartAttributeNVMeStorageQuery / GetNvMeIdentifyControllerData (MIT License, hiyohiyo)
// - SlotSpeedGetter.cpp (MIT License, Minkyu Kim)
// Clean-room C# Win32 P/Invoke implementation for SystemPulse Pro (MIT License).

using System.Management;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;
using SystemPulsePro.Core.Parsers;
using SystemPulsePro.Infrastructure.Hardware;

namespace SystemPulsePro.Infrastructure.Diagnostics;

public sealed record PcieSlotSpeedInfo(
    int? CurrentGen,
    int? CurrentWidth,
    int? MaxGen,
    int? MaxWidth)
{
    public string CurrentDisplay => CrystalDiskInfoSmartEvaluator.FormatPcieLink(CurrentGen, CurrentWidth);
    public string MaxDisplay => CrystalDiskInfoSmartEvaluator.FormatPcieLink(MaxGen, MaxWidth);
    public bool HasAnyData => (CurrentGen is > 0 && CurrentWidth is > 0) || (MaxGen is > 0 && MaxWidth is > 0);
}

/// <summary>
/// Strictly read-only native Windows storage probe ported from CrystalDiskInfo v9.9.5:
/// 1) Queries NVMe SMART Health Log (LID=0x02) &amp; Identify Controller (CNS=0x01) directly via
///    IOCTL_STORAGE_QUERY_PROPERTY (zero child-process overhead; works even without smartctl).
/// 2) Queries NVMe PCIe controller current/maximum link generation &amp; lane width via
///    SetupDiGetDevicePropertyW (DEVPKEY_PciDevice_Current/MaxLinkSpeed &amp; LinkWidth).
/// Never modifies drive state and never wakes idle mechanical HDDs.
/// </summary>
public sealed class CrystalDiskStorageProbeService
{
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    // StorageQuery.h enums
    private const int StorageAdapterProtocolSpecificProperty = 49;
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int PropertyStandardQuery = 0;
    private const int ProtocolTypeNvme = 3;
    private const int NVMeDataTypeIdentify = 1;
    private const int NVMeDataTypeLogPage = 2;

    // SetupAPI / PCIe DEVPROPKEY constants (SlotSpeedGetter.cpp)
    private static readonly Guid GUID_DEVCLASS_SCSIADAPTER = new("4D36E97B-E325-11CE-BFC1-08002BE10318");
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DEVPROP_TYPE_UINT32 = 7;
    private const uint CR_SUCCESS = 0;

    private static readonly Guid PciDevicePropFmtId = new("3AB22E31-8264-4B4E-9AF5-A8D2D8E33E62");
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkSpeed = new(PciDevicePropFmtId, 9);
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_CurrentLinkWidth = new(PciDevicePropFmtId, 10);
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkSpeed = new(PciDevicePropFmtId, 11);
    private static readonly DEVPROPKEY DEVPKEY_PciDevice_MaxLinkWidth = new(PciDevicePropFmtId, 12);

    /// <summary>
    /// Exposes the canonical WDK pciprop.h DEVPROPKEY PIDs (Current=9/10, Max=11/12) for unit verification (AUD-013).
    /// </summary>
    public static (uint CurrentSpeedPid, uint CurrentWidthPid, uint MaxSpeedPid, uint MaxWidthPid) GetPcieDevPropKeyPids() =>
        (DEVPKEY_PciDevice_CurrentLinkSpeed.pid,
         DEVPKEY_PciDevice_CurrentLinkWidth.pid,
         DEVPKEY_PciDevice_MaxLinkSpeed.pid,
         DEVPKEY_PciDevice_MaxLinkWidth.pid);

    private readonly object _cacheLock = new();
    private readonly Dictionary<int, PcieSlotSpeedInfo> _pcieCache = new();
    private readonly Dictionary<int, NvmeIdentifyControllerInfo?> _identifyCache = new();

    public void ClearCaches()
    {
        lock (_cacheLock)
        {
            _pcieCache.Clear();
            _identifyCache.Clear();
        }
    }

    /// <summary>
    /// Probes an NVMe physical disk natively via IOCTL_STORAGE_QUERY_PROPERTY (CrystalDiskInfo StorageQuery method).
    /// Returns null cleanly on non-NVMe drives or when Windows refuses the IOCTL in the current security context.
    /// </summary>
    public StorageDriveInfo? TryProbeNvmeDriveNative(int physicalDriveId, long? capacityBytes = null)
    {
        if (!OperatingSystem.IsWindows() || physicalDriveId < 0)
            return null;

        var smartBytes = QueryNvmeSmartLogBytes(physicalDriveId);
        if (smartBytes is null)
            return null;

        NvmeIdentifyControllerInfo? identify;
        lock (_cacheLock)
        {
            if (!_identifyCache.TryGetValue(physicalDriveId, out identify))
            {
                var idBytes = QueryNvmeIdentifyControllerBytes(physicalDriveId);
                identify = idBytes is not null ? NvmeSmartLogParser.ParseIdentifyController(idBytes) : null;
                _identifyCache[physicalDriveId] = identify;
            }
        }

        var parsedSmart = NvmeSmartLogParser.ParseSmartLog(
            smartBytes,
            includeCompositeTempTime: identify?.HasTemperatureThresholds ?? true);
        if (parsedSmart is null)
            return null;

        var slot = GetPcieSlotSpeedCached(physicalDriveId);
        return NvmeSmartLogParser.BuildDriveInfo(
            physicalDriveId,
            parsedSmart,
            identify,
            currentTransferMode: slot.HasAnyData ? slot.CurrentDisplay : null,
            maxTransferMode: slot.HasAnyData ? slot.MaxDisplay : null,
            capacityBytes: capacityBytes);
    }

    /// <summary>
    /// Enriches an existing StorageDriveInfo (e.g., from smartctl or WMI) with CrystalDiskInfo-equivalent
    /// PCIe current/max link speeds and NVMe Identify Controller features/standard version when applicable.
    /// Never probes or wakes mechanical HDDs.
    /// </summary>
    public StorageDriveInfo EnrichDriveWithNativeMetadata(StorageDriveInfo drive)
    {
        if (!OperatingSystem.IsWindows() || drive.DiskIndex < 0)
            return CrystalDiskInfoSmartEvaluator.EnrichDrive(drive);

        var updated = drive;

        if (drive.MediaKind == StorageMediaKind.NvmeSsd)
        {
            var slot = GetPcieSlotSpeedCached(drive.DiskIndex);
            if (slot.HasAnyData)
            {
                updated = updated with
                {
                    InterfaceBus = "NVM Express",
                    CurrentTransferMode = slot.CurrentDisplay,
                    MaxTransferMode = slot.MaxDisplay
                };
            }

            // Enrich NVMe standard & features (TRIM, VolatileWriteCache) from cached Identify Controller if missing
            NvmeIdentifyControllerInfo? identify;
            lock (_cacheLock)
            {
                if (!_identifyCache.TryGetValue(drive.DiskIndex, out identify))
                {
                    var idBytes = QueryNvmeIdentifyControllerBytes(drive.DiskIndex);
                    identify = idBytes is not null ? NvmeSmartLogParser.ParseIdentifyController(idBytes) : null;
                    _identifyCache[drive.DiskIndex] = identify;
                }
            }

            if (identify is not null)
            {
                var featList = new List<string> { "S.M.A.R.T." };
                if (identify.SupportsTrim) featList.Add("TRIM");
                if (identify.SupportsVolatileWriteCache) featList.Add("VolatileWriteCache");

                updated = updated with
                {
                    StandardVersion = updated.StandardVersion is "N/A" or "NVM Express" ? identify.StandardVersion : updated.StandardVersion,
                    SupportedFeatures = updated.SupportedFeatures is "N/A" or "S.M.A.R.T." ? string.Join(", ", featList) : updated.SupportedFeatures
                };
            }
        }

        return CrystalDiskInfoSmartEvaluator.EnrichDrive(updated);
    }

    public PcieSlotSpeedInfo GetPcieSlotSpeedCached(int physicalDriveId)
    {
        lock (_cacheLock)
        {
            if (_pcieCache.TryGetValue(physicalDriveId, out var cached))
                return cached;
        }

        var info = QueryPcieSlotSpeed(physicalDriveId);
        lock (_cacheLock)
        {
            _pcieCache[physicalDriveId] = info;
        }
        return info;
    }

    private static byte[]? QueryNvmeSmartLogBytes(int physicalDriveId)
    {
        // Try read-only handle first (works on many Windows 11 NVMe miniports without elevation),
        // then standard read/write IOCTL handle (as used by CrystalDiskInfo when elevated).
        IntPtr handle = OpenPhysicalDriveForQuery(physicalDriveId);
        if (handle == INVALID_HANDLE_VALUE || handle == IntPtr.Zero)
            return null;

        try
        {
            // Try StorageAdapterProtocolSpecificProperty first (CrystalDiskInfo AtaSmart.cpp line 9028),
            // with subvalue 0 then 0xFFFFFFFF, then StorageDeviceProtocolSpecificProperty.
            int[] propertyIds = [StorageAdapterProtocolSpecificProperty, StorageDeviceProtocolSpecificProperty];
            uint[] subValues = [0x00000000u, 0xFFFFFFFFu];

            foreach (int propId in propertyIds)
            {
                foreach (uint subVal in subValues)
                {
                    var buf = ExecuteNvmeStorageQuery(handle, propId, NVMeDataTypeLogPage, requestValue: 2, requestSubValue: subVal, dataLength: 4096);
                    if (buf is not null && buf.Length >= 512)
                    {
                        var smart512 = new byte[512];
                        Buffer.BlockCopy(buf, 0, smart512, 0, 512);
                        return smart512;
                    }
                }
            }
        }
        finally
        {
            CloseHandle(handle);
        }

        return null;
    }

    private static byte[]? QueryNvmeIdentifyControllerBytes(int physicalDriveId)
    {
        IntPtr handle = OpenPhysicalDriveForQuery(physicalDriveId);
        if (handle == INVALID_HANDLE_VALUE || handle == IntPtr.Zero)
            return null;

        try
        {
            int[] propertyIds = [StorageAdapterProtocolSpecificProperty, StorageDeviceProtocolSpecificProperty];
            foreach (int propId in propertyIds)
            {
                var buf = ExecuteNvmeStorageQuery(handle, propId, NVMeDataTypeIdentify, requestValue: 1, requestSubValue: 0, dataLength: 4096);
                if (buf is not null && buf.Length >= 530)
                    return buf;
            }
        }
        finally
        {
            CloseHandle(handle);
        }

        return null;
    }

    private static IntPtr OpenPhysicalDriveForQuery(int physicalDriveId)
    {
        string path = $@"\\.\PhysicalDrive{physicalDriveId}";
        // Try GENERIC_READ | GENERIC_WRITE first (needed by storport NVMe IOCTL), fall back to GENERIC_READ, then 0
        IntPtr h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
        if (h != INVALID_HANDLE_VALUE && h != IntPtr.Zero)
            return h;

        h = CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
        if (h != INVALID_HANDLE_VALUE && h != IntPtr.Zero)
            return h;

        return CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
    }

    private static byte[]? ExecuteNvmeStorageQuery(
        IntPtr handle,
        int propertyId,
        int nvmeDataType,
        uint requestValue,
        uint requestSubValue,
        int dataLength)
    {
        int querySize = Marshal.SizeOf<STORAGE_PROPERTY_QUERY>();
        int protoSize = Marshal.SizeOf<STORAGE_PROTOCOL_SPECIFIC_DATA>();
        int headerOffset = querySize; // 8 bytes (PropertyId + QueryType); AdditionalParameters is overlaid by ProtocolSpecific
        int totalSize = headerOffset + protoSize + dataLength;

        var rawBuf = new byte[totalSize];
        // Write STORAGE_PROPERTY_QUERY (PropertyId, QueryType)
        BitConverter.TryWriteBytes(rawBuf.AsSpan(0, 4), propertyId);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(4, 4), PropertyStandardQuery);

        // Write STORAGE_PROTOCOL_SPECIFIC_DATA immediately at offset 8
        // Layout: ProtocolType(4), DataType(4), ProtocolDataRequestValue(4), ProtocolDataRequestSubValue(4),
        //         ProtocolDataOffset(4), ProtocolDataLength(4), FixedProtocolReturnData(4), Reserved[3](12) = 40 bytes
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 0, 4), ProtocolTypeNvme);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 4, 4), nvmeDataType);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 8, 4), requestValue);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 12, 4), requestSubValue);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 16, 4), (uint)protoSize);
        BitConverter.TryWriteBytes(rawBuf.AsSpan(headerOffset + 20, 4), (uint)dataLength);

        GCHandle pin = GCHandle.Alloc(rawBuf, GCHandleType.Pinned);
        try
        {
            IntPtr ptr = pin.AddrOfPinnedObject();
            bool ok = DeviceIoControl(
                handle,
                IOCTL_STORAGE_QUERY_PROPERTY,
                ptr,
                (uint)totalSize,
                ptr,
                (uint)totalSize,
                out uint bytesReturned,
                IntPtr.Zero);

            if (!ok || bytesReturned < (uint)(headerOffset + protoSize + 512))
                return null;

            // Output buffer begins with STORAGE_PROTOCOL_DATA_DESCRIPTOR:
            // Version(4), Size(4), STORAGE_PROTOCOL_SPECIFIC_DATA(40), then payload at (8 + ProtocolDataOffset)
            int outOffset = BitConverter.ToInt32(rawBuf, 8 + 16);
            int outLen = BitConverter.ToInt32(rawBuf, 8 + 20);
            if (!TryComputeSafeNvmePayloadBounds(outOffset, outLen, protoSize, rawBuf.Length, out int payloadStart, out int copyLen))
                return null;
            bool anyNonZero = false;
            for (int i = 0; i < Math.Min(copyLen, 512); i++)
            {
                if (rawBuf[payloadStart + i] != 0)
                {
                    anyNonZero = true;
                    break;
                }
            }
            if (!anyNonZero)
                return null;

            var payload = new byte[copyLen];
            Buffer.BlockCopy(rawBuf, payloadStart, payload, 0, copyLen);
            return payload;
        }
        finally
        {
            pin.Free();
        }
    }

    public static bool TryComputeSafeNvmePayloadBounds(
        int outOffset,
        int outLen,
        int protoSize,
        int bufferLength,
        out int payloadStart,
        out int copyLen)
    {
        payloadStart = 0;
        copyLen = 0;

        if (outLen <= 0 || bufferLength <= 0 || protoSize < 0)
            return false;

        long effectiveOffset = outOffset > 0 ? outOffset : protoSize;
        long start64 = 8L + effectiveOffset;
        if (start64 < 8L || start64 >= bufferLength)
            return false;

        long requiredMin = Math.Min((long)outLen, 512L);
        if (start64 + requiredMin > bufferLength)
            return false;

        long available = bufferLength - start64;
        long copy64 = Math.Min((long)outLen, available);
        if (copy64 <= 0 || copy64 > int.MaxValue)
            return false;

        payloadStart = (int)start64;
        copyLen = (int)copy64;
        return true;
    }

    private static PcieSlotSpeedInfo QueryPcieSlotSpeed(int physicalDriveId)
    {
        try
        {
            string? controllerDeviceId = GetControllerDeviceIdFromPhysicalDrive(physicalDriveId);
            if (string.IsNullOrWhiteSpace(controllerDeviceId))
                return new PcieSlotSpeedInfo(null, null, null, null);

            Guid scsiClass = GUID_DEVCLASS_SCSIADAPTER;
            IntPtr devInfoSet = SetupDiGetClassDevs(ref scsiClass, null, IntPtr.Zero, DIGCF_PRESENT);
            if (devInfoSet == INVALID_HANDLE_VALUE || devInfoSet == IntPtr.Zero)
                return new PcieSlotSpeedInfo(null, null, null, null);

            try
            {
                var idBuf = new char[512];
                for (uint i = 0; ; i++)
                {
                    var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(devInfoSet, i, ref devInfoData))
                        break;

                    if (CM_Get_Device_ID(devInfoData.DevInst, idBuf, idBuf.Length, 0) != CR_SUCCESS)
                        continue;

                    int nullIdx = Array.IndexOf(idBuf, '\0');
                    string currentId = new(idBuf, 0, nullIdx >= 0 ? nullIdx : idBuf.Length);
                    if (!string.Equals(currentId, controllerDeviceId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    int? maxSpeed = TryGetPciByteProp(devInfoSet, ref devInfoData, DEVPKEY_PciDevice_MaxLinkSpeed);
                    int? maxWidth = TryGetPciByteProp(devInfoSet, ref devInfoData, DEVPKEY_PciDevice_MaxLinkWidth);
                    int? curSpeed = TryGetPciByteProp(devInfoSet, ref devInfoData, DEVPKEY_PciDevice_CurrentLinkSpeed);
                    int? curWidth = TryGetPciByteProp(devInfoSet, ref devInfoData, DEVPKEY_PciDevice_CurrentLinkWidth);
                    return new PcieSlotSpeedInfo(curSpeed, curWidth, maxSpeed, maxWidth);
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfoSet);
            }
        }
        catch
        {
            // Gracefully ignore on non-PCIe / virtualized / restricted systems
        }

        return new PcieSlotSpeedInfo(null, null, null, null);
    }

    private static string? GetControllerDeviceIdFromPhysicalDrive(int physicalDriveId)
    {
        // Query Win32_DiskDrive by numeric Index (case-independent & immune to \\.\PHYSICALDRIVE escaping),
        // then walk the Windows PnP device tree via CfgMgr32 (CM_Locate_DevNode -> CM_Get_Parent) to locate
        // the owning PCIe/SCSI storage controller node (works in Standard User mode without WMI associator issues).
        string? pnpStorageId = null;
        WmiHardwareInventoryService.QueryWmi(
            @"root\CIMV2",
            $"SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index = {physicalDriveId}",
            obj => pnpStorageId ??= WmiHardwareInventoryService.Clean(obj["PNPDeviceID"]));

        if (string.IsNullOrWhiteSpace(pnpStorageId))
            return null;

        try
        {
            if (CM_Locate_DevNode(out uint devInst, pnpStorageId, 0) == CR_SUCCESS)
            {
                string? immediateParent = null;
                uint current = devInst;
                var buf = new char[512];

                for (int depth = 0; depth < 4; depth++)
                {
                    if (CM_Get_Parent(out uint parent, current, 0) != CR_SUCCESS || parent == 0)
                        break;

                    if (CM_Get_Device_ID(parent, buf, buf.Length, 0) == CR_SUCCESS)
                    {
                        int nullIdx = Array.IndexOf(buf, '\0');
                        string parentId = new(buf, 0, nullIdx >= 0 ? nullIdx : buf.Length);
                        immediateParent ??= parentId;
                        if (parentId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                            return parentId;
                    }

                    current = parent;
                }

                if (!string.IsNullOrWhiteSpace(immediateParent))
                    return immediateParent;
            }
        }
        catch { }

        return null;
    }

    private static int? TryGetPciByteProp(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        uint propType = 0;
        uint value = 0;
        uint reqSize = 0;
        bool ok = SetupDiGetDeviceProperty(
            devInfoSet,
            ref devInfoData,
            ref key,
            out propType,
            out value,
            sizeof(uint),
            out reqSize,
            0);

        if (!ok || propType != DEVPROP_TYPE_UINT32 || reqSize != sizeof(uint) || value == 0 || value > 0xFF)
            return null;

        return (int)value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROTOCOL_SPECIFIC_DATA
    {
        public int ProtocolType;
        public int DataType;
        public uint ProtocolDataRequestValue;
        public uint ProtocolDataRequestSubValue;
        public uint ProtocolDataOffset;
        public uint ProtocolDataLength;
        public uint FixedProtocolReturnData;
        public uint Reserved0;
        public uint Reserved1;
        public uint Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceProperty(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        out uint propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNode(
        out uint pdnDevInst,
        string pDeviceID,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(
        out uint pdnDevInst,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID(
        uint dnDevInst,
        [Out] char[] buffer,
        int bufferLen,
        uint ulFlags);
}

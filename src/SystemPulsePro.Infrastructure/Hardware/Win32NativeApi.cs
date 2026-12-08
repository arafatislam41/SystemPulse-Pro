using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Infrastructure.Hardware;

internal static partial class Win32NativeApi
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    internal struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte ACLineStatus;        // 0=Offline, 1=Online, 255=Unknown
        public byte BatteryFlag;         // 128=No system battery, 8=Charging
        public byte BatteryLifePercent;  // 0..100, 255=Unknown
        public byte SystemStatusFlag;
        public int BatteryLifeTime;      // seconds, -1=Unknown
        public int BatteryFullLifeTime;  // seconds, -1=Unknown
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll")]
    internal static extern ulong GetTickCount64();

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFirmwareType(out uint firmwareType);

    // Read-only Windows Event Log API (wevtapi.dll)
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtQuery(IntPtr session, string path, string query, uint flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(IntPtr resultSet, int eventArraySize, [Out] IntPtr[] eventArray, uint timeout, uint flags, out int returned);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(IntPtr context, IntPtr fragment, uint flags, int bufferSize, StringBuilder? buffer, out int bufferUsed, out int propertyCount);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(IntPtr handle);

    public static FirmwareBootMode GetFirmwareBootMode()
    {
        try
        {
            if (GetFirmwareType(out uint fw))
            {
                return fw switch
                {
                    1 => FirmwareBootMode.LegacyBios,
                    2 => FirmwareBootMode.Uefi,
                    _ => FirmwareBootMode.Unknown
                };
            }
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control");
            if (key?.GetValue("PEFirmwareType") is int peFw)
            {
                return peFw switch
                {
                    1 => FirmwareBootMode.LegacyBios,
                    2 => FirmwareBootMode.Uefi,
                    _ => FirmwareBootMode.Unknown
                };
            }
        }
        catch { }

        return FirmwareBootMode.Unknown;
    }

    public static DateTime? TryGetWindowsInstallDateFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is null) return null;

            if (key.GetValue("InstallTime") is long ft && ft > 0)
                return DateTime.FromFileTimeUtc(ft);

            if (key.GetValue("InstallDate") is int unixSec && unixSec > 0)
                return DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
        }
        catch { }

        return null;
    }

    public static IReadOnlyList<string> TryReadSystemEventLogXml(string xpathQuery, int maxEvents = 600)
    {
        var results = new List<string>();
        IntPtr queryHandle = IntPtr.Zero;
        try
        {
            queryHandle = EvtQuery(IntPtr.Zero, "System", xpathQuery, EvtQueryChannelPath | EvtQueryReverseDirection);
            if (queryHandle == IntPtr.Zero)
                return results;

            const int batchSize = 32;
            var handles = new IntPtr[batchSize];
            var sb = new StringBuilder(4096);

            while (results.Count < maxEvents)
            {
                if (!EvtNext(queryHandle, Math.Min(batchSize, maxEvents - results.Count), handles, 1500, 0, out int returned) || returned <= 0)
                    break;

                for (int i = 0; i < returned; i++)
                {
                    IntPtr ev = handles[i];
                    if (ev == IntPtr.Zero) continue;
                    try
                    {
                        sb.Clear();
                        if (!EvtRender(IntPtr.Zero, ev, EvtRenderEventXml, sb.Capacity * 2, sb, out int usedBytes, out _))
                        {
                            if (usedBytes > sb.Capacity * 2 && usedBytes <= 65536)
                            {
                                sb.EnsureCapacity(usedBytes / 2 + 16);
                                if (EvtRender(IntPtr.Zero, ev, EvtRenderEventXml, sb.Capacity * 2, sb, out _, out _))
                                    results.Add(sb.ToString());
                            }
                        }
                        else
                        {
                            results.Add(sb.ToString());
                        }
                    }
                    finally
                    {
                        EvtClose(ev);
                        handles[i] = IntPtr.Zero;
                    }
                }
            }
        }
        catch
        {
            // Event log may be restricted in sandboxed contexts; return partial/empty cleanly
        }
        finally
        {
            if (queryHandle != IntPtr.Zero) EvtClose(queryHandle);
        }

        return results;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PerformanceInformation
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation pPerformanceInformation, uint cb);

    public static PerformanceInformation? TryGetPerformanceInfo()
    {
        try
        {
            uint size = (uint)Marshal.SizeOf<PerformanceInformation>();
            return GetPerformanceInfo(out var info, size) ? info : null;
        }
        catch
        {
            return null;
        }
    }

    public static MemoryStatusEx? TryGetMemoryStatus()
    {
        try
        {
            var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref mem) ? mem : null;
        }
        catch
        {
            return null;
        }
    }

    public static SystemPowerStatus? TryGetPowerStatus()
    {
        try
        {
            return GetSystemPowerStatus(out var status) ? status : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? TryGetActivePowerPlanName()
    {
        IntPtr pGuid = IntPtr.Zero;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out pGuid) != 0 || pGuid == IntPtr.Zero)
                return null;

            var schemeGuid = Marshal.PtrToStructure<Guid>(pGuid);
            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
            if (size == 0 || size > 4096)
                return schemeGuid.ToString();

            buffer = Marshal.AllocHGlobal((int)size);
            if (PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0)
                return Marshal.PtrToStringUni(buffer);

            return schemeGuid.ToString();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (pGuid != IntPtr.Zero) LocalFree(pGuid);
        }
    }
}

internal sealed class CpuLoadDeltaTracker
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasBaseline;

    public double? SampleTotalCpuLoadPercent()
    {
        if (!Win32NativeApi.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return null;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasBaseline = true;
            return null;
        }

        ulong idleDiff = idle - _prevIdle;
        ulong kernelDiff = kernel - _prevKernel;
        ulong userDiff = user - _prevUser;
        ulong total = kernelDiff + userDiff;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        if (total == 0)
            return null;

        double busy = total > idleDiff ? (double)(total - idleDiff) / total * 100.0 : 0.0;
        return Math.Clamp(Math.Round(busy, 1), 0.0, 100.0);
    }
}

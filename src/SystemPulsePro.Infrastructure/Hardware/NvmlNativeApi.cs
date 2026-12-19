using System.Runtime.InteropServices;
using System.Text;

namespace SystemPulsePro.Infrastructure.Hardware;

internal sealed record NvmlGpuExtraInfo(
    string Name,
    double? PowerLimitWatts,
    int? PcieGenCurrent,
    int? PcieGenMax,
    int? PcieWidthCurrent,
    int? PcieWidthMax,
    bool? IsThermalThrottling,
    bool? IsPowerThrottling,
    string ThrottleSummary);

/// <summary>
/// Read-only native wrapper around the official NVIDIA Management Library (nvml.dll)
/// shipped with NVIDIA display drivers. Fails gracefully with zero exceptions on AMD/Intel systems.
/// </summary>
internal sealed class NvmlNativeApi : IDisposable
{
    private const int NvmlSuccess = 0;

    // NVML clock throttle reason bitmasks (official nvml.h specification)
    private const ulong ReasonGpuIdle = 0x0000000000000001UL;
    private const ulong ReasonSwPowerCap = 0x0000000000000004UL;
    private const ulong ReasonHwSlowdown = 0x0000000000000008UL;
    private const ulong ReasonSwThermalSlowdown = 0x0000000000000020UL;
    private const ulong ReasonHwThermalSlowdown = 0x0000000000000040UL;
    private const ulong ReasonHwPowerBrakeSlowdown = 0x0000000000000080UL;

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint limitMw);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint currLinkGen);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint maxLinkGen);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint currLinkWidth);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr device, out uint maxLinkWidth);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong clocksThrottleReasons);

    private IntPtr _libHandle;
    private bool _initialized;
    private bool _disposed;

    public bool IsAvailable => _initialized;

    public bool TryInitialize()
    {
        if (_initialized) return true;
        if (_disposed) return false;

        try
        {
            bool loaded = NativeLibrary.TryLoad("nvml.dll", typeof(NvmlNativeApi).Assembly, DllImportSearchPath.System32, out _libHandle);
            if (!loaded)
            {
                string nvsmiPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll");
                if (File.Exists(nvsmiPath))
                    loaded = NativeLibrary.TryLoad(nvsmiPath, out _libHandle);
            }

            if (!loaded)
                return false;

            if (nvmlInit_v2() == NvmlSuccess)
            {
                _initialized = true;
                return true;
            }

            // Free native handle cleanly if initialization returned a non-success status
            if (_libHandle != IntPtr.Zero)
            {
                NativeLibrary.Free(_libHandle);
                _libHandle = IntPtr.Zero;
            }
        }
        catch
        {
            // NVIDIA driver / NVML unavailable on non-NVIDIA hardware
        }

        return false;
    }

    public IReadOnlyList<NvmlGpuExtraInfo> QueryAllGpus()
    {
        if (!_initialized) return [];
        var list = new List<NvmlGpuExtraInfo>();

        try
        {
            if (nvmlDeviceGetCount_v2(out uint count) != NvmlSuccess || count == 0)
                return list;

            var nameSb = new StringBuilder(128);
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out IntPtr dev) != NvmlSuccess || dev == IntPtr.Zero)
                    continue;

                nameSb.Clear();
                string name = nvmlDeviceGetName(dev, nameSb, (uint)nameSb.Capacity) == NvmlSuccess
                    ? nameSb.ToString().Trim()
                    : $"NVIDIA GPU #{i}";

                double? powerLimitW = null;
                if (nvmlDeviceGetEnforcedPowerLimit(dev, out uint enforcedMw) == NvmlSuccess && enforcedMw > 0)
                    powerLimitW = Math.Round(enforcedMw / 1000.0, 1);
                else if (nvmlDeviceGetPowerManagementLimit(dev, out uint limitMw) == NvmlSuccess && limitMw > 0)
                    powerLimitW = Math.Round(limitMw / 1000.0, 1);

                int? genCur = nvmlDeviceGetCurrPcieLinkGeneration(dev, out uint cg) == NvmlSuccess && cg > 0 ? (int)cg : null;
                int? genMax = nvmlDeviceGetMaxPcieLinkGeneration(dev, out uint mg) == NvmlSuccess && mg > 0 ? (int)mg : null;
                int? widCur = nvmlDeviceGetCurrPcieLinkWidth(dev, out uint cw) == NvmlSuccess && cw > 0 ? (int)cw : null;
                int? widMax = nvmlDeviceGetMaxPcieLinkWidth(dev, out uint mw) == NvmlSuccess && mw > 0 ? (int)mw : null;

                bool? thermalThrot = null;
                bool? powerThrot = null;
                string throttleSummary = "N/A";
                if (nvmlDeviceGetCurrentClocksThrottleReasons(dev, out ulong reasons) == NvmlSuccess)
                {
                    bool swTherm = (reasons & ReasonSwThermalSlowdown) != 0;
                    bool hwTherm = (reasons & ReasonHwThermalSlowdown) != 0;
                    bool swPwr = (reasons & ReasonSwPowerCap) != 0;
                    bool hwPwr = (reasons & ReasonHwPowerBrakeSlowdown) != 0;
                    bool hwSlow = (reasons & ReasonHwSlowdown) != 0;

                    thermalThrot = swTherm || hwTherm;
                    powerThrot = swPwr || hwPwr;

                    var active = new List<string>();
                    if (hwTherm) active.Add("HW Thermal");
                    if (swTherm) active.Add("SW Thermal");
                    if (swPwr) active.Add("Power Cap");
                    if (hwPwr) active.Add("Power Brake");
                    if (hwSlow && !hwTherm && !hwPwr) active.Add("HW Slowdown");

                    throttleSummary = active.Count > 0
                        ? $"ACTIVE: {string.Join(", ", active)}"
                        : ((reasons & ReasonGpuIdle) != 0 ? "None (GPU Idle)" : "None (Nominal)");
                }

                list.Add(new NvmlGpuExtraInfo(
                    name, powerLimitW, genCur, genMax, widCur, widMax,
                    thermalThrot, powerThrot, throttleSummary));
            }
        }
        catch
        {
            // Ignore transient NVML driver errors
        }

        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_initialized)
                nvmlShutdown();
        }
        catch { }
        _initialized = false;

        try
        {
            if (_libHandle != IntPtr.Zero)
                NativeLibrary.Free(_libHandle);
        }
        catch { }
        _libHandle = IntPtr.Zero;
    }
}

using System.Globalization;
using System.Runtime.InteropServices;
using SystemPulsePro.Core.Services;

namespace SystemPulsePro.Infrastructure.Suite;

/// <summary>
/// Read-only Windows Hardware Error Architecture (WHEA) Event Log observer via native wevtapi.dll
/// for correlating hardware errors during CPU/RAM/GPU stability testing. Gracefully returns 0 if
/// log access is restricted in Standard Mode.
/// </summary>
public sealed class WheaEventMonitorService : IWheaMonitorService
{
    private const uint EvtQueryChannelPath = 0x1;

    public static string FormatWheaUtcIso(DateTime sinceUtc) =>
        sinceUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public int CountRecentWheaEvents(DateTime sinceUtc)
    {
        int total = 0;
        var utcIso = FormatWheaUtcIso(sinceUtc);

        total += QueryLogCount(
            "System",
            $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and TimeCreated[@SystemTime>='{utcIso}']]]");

        total += QueryLogCount(
            "Microsoft-Windows-Kernel-WHEA/Errors",
            $"*[System[TimeCreated[@SystemTime>='{utcIso}']]]");

        return total;
    }

    private static int QueryLogCount(string channelPath, string xPathQuery)
    {
        nint hQuery = 0;
        try
        {
            hQuery = EvtQuery(0, channelPath, xPathQuery, EvtQueryChannelPath);
            if (hQuery == 0) return 0;

            var events = new nint[16];
            int total = 0;
            while (EvtNext(hQuery, (uint)events.Length, events, 500, 0, out uint returned) && returned > 0)
            {
                for (int i = 0; i < returned; i++)
                {
                    if (events[i] != 0) EvtClose(events[i]);
                }
                total += (int)returned;
                if (total >= 100) break;
            }
            return total;
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (hQuery != 0)
            {
                try { EvtClose(hQuery); } catch { }
            }
        }
    }

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint EvtQuery(nint session, string path, string query, uint flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(nint resultSet, uint eventsSize, [Out] nint[] events, uint timeout, uint flags, out uint returned);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(nint handle);
}

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using SystemPulsePro.Core.Analytics;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Infrastructure.System;

/// <summary>
/// Read-only native wevtapi.dll Windows Event Log &amp; Minidump metadata collector for Crash Analyzer.
/// Zero external NuGet dependencies, never uploads memory dumps, and degrades gracefully in Standard Mode.
/// </summary>
public sealed class WindowsCrashEventCorrelator
{
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;

    private const string SystemCrashXPath =
        "*[System[" +
        "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
        "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
        "(Provider[@Name='BugCheck'] and EventID=1001) or " +
        "(Provider[@Name='Microsoft-Windows-WHEA-Logger']) or " +
        "(Provider[@Name='Display'] and EventID=4101) or " +
        "((Provider[@Name='Disk'] or Provider[@Name='Ntfs'] or Provider[@Name='StorPort'] or Provider[@Name='stornvme']) and (EventID=7 or EventID=11 or EventID=51 or EventID=55 or EventID=129 or EventID=153))" +
        "]]";

    public IReadOnlyList<CrashIncidentRecord> CollectRecentIncidents(
        BlackBoxRecorderService blackBox,
        int lookbackDays = 14,
        int maxEvents = 40)
    {
        ArgumentNullException.ThrowIfNull(blackBox);
        var incidents = new Dictionary<string, CrashIncidentRecord>(StringComparer.Ordinal);
        DateTime cutoffUtc = DateTime.UtcNow.AddDays(-Math.Clamp(lookbackDays, 1, 90));
        var minidumps = ReadLocalMinidumpMetadata();

        nint hQuery = 0;
        try
        {
            hQuery = EvtQuery(0, "System", SystemCrashXPath, EvtQueryChannelPath | EvtQueryReverseDirection);
            if (hQuery == 0) return [];

            var handles = new nint[16];
            int collected = 0;
            while (collected < maxEvents && EvtNext(hQuery, (uint)handles.Length, handles, 1000, 0, out uint returned) && returned > 0)
            {
                for (int i = 0; i < returned; i++)
                {
                    nint hEvt = handles[i];
                    if (hEvt == 0) continue;
                    try
                    {
                        if (collected >= maxEvents) continue;
                        string? xml = RenderEventXml(hEvt);
                        if (string.IsNullOrWhiteSpace(xml)) continue;

                        var parsed = ParseEventXml(xml);
                        if (parsed is null || parsed.Value.OccurredUtc < cutoffUtc) continue;

                        string? matchedDump = minidumps.FirstOrDefault(d => Math.Abs((d.LastWriteUtc - parsed.Value.OccurredUtc).TotalMinutes) <= 5.0)?.Summary;
                        var correlated = blackBox.CorrelateEvent(
                            parsed.Value.Provider,
                            "System",
                            parsed.Value.EventId,
                            parsed.Value.OccurredUtc,
                            parsed.Value.RawText,
                            matchedDump);
                        if (correlated is not null)
                        {
                            incidents[correlated.Id] = correlated;
                            collected++;
                        }
                    }
                    finally
                    {
                        EvtClose(hEvt);
                    }
                }
            }
        }
        catch
        {
            // Graceful fallback in restricted environments
        }
        finally
        {
            if (hQuery != 0) EvtClose(hQuery);
        }

        return incidents.Values.OrderByDescending(i => i.OccurredUtc).ToList();
    }

    private static (string Provider, int EventId, DateTime OccurredUtc, string RawText)? ParseEventXml(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var sys = doc.Root?.Element(ns + "System");
            if (sys is null) return null;

            string provider = sys.Element(ns + "Provider")?.Attribute("Name")?.Value ?? string.Empty;
            int eventId = int.TryParse(sys.Element(ns + "EventID")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? id : 0;
            string? timeStr = sys.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            DateTime ts = DateTime.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedTs)
                ? parsedTs
                : DateTime.UtcNow;

            string rawData = string.Join(" ", doc.Root?.Element(ns + "EventData")?.Elements().Select(e => e.Value) ?? []);
            return (provider, eventId, ts, rawData);
        }
        catch
        {
            return null;
        }
    }

    private static string? RenderEventXml(nint hEvent)
    {
        EvtRender(0, hEvent, EvtRenderEventXml, 0, null, out uint bufferUsed, out _);
        if (bufferUsed == 0 || bufferUsed > 128 * 1024) return null;

        var buf = new byte[bufferUsed];
        if (!EvtRender(0, hEvent, EvtRenderEventXml, bufferUsed, buf, out uint actualUsed, out _))
            return null;

        int len = (int)Math.Min(actualUsed, bufferUsed);
        return Encoding.Unicode.GetString(buf, 0, len).TrimEnd('\0');
    }

    private sealed record MinidumpInfo(DateTime LastWriteUtc, string Summary);

    private static List<MinidumpInfo> ReadLocalMinidumpMetadata()
    {
        var list = new List<MinidumpInfo>();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.GetFiles(dir, "*.dmp").Take(20))
            {
                var fi = new FileInfo(f);
                list.Add(new MinidumpInfo(
                    fi.LastWriteTimeUtc,
                    $"{fi.Name} ({fi.Length / 1024.0:F0} KB, {fi.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC)"));
            }
        }
        catch { }
        return list;
    }

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint EvtQuery(nint session, string path, string query, uint flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(nint resultSet, uint eventsSize, [Out] nint[] events, uint timeout, uint flags, out uint returned);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(nint context, nint fragment, uint flags, uint bufferSize, [Out] byte[]? buffer, out uint bufferUsed, out uint propertyCount);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(nint handle);
}

using System.Globalization;
using System.Xml.Linq;
using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Parsers;

public static class DiskSpdXmlParser
{
    public static BenchmarkPhaseResult? ParsePhaseResult(
        string xmlContent,
        string phaseName,
        string accessPattern,
        int blockSizeKb,
        int queueDepth,
        int threads,
        bool isWriteWorkload,
        bool useDecimalMegabytes = false)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
            return null;

        try
        {
            var doc = XDocument.Parse(xmlContent);
            // Microsoft DiskSpd v2.0-v2.3 emits <Results><Profile><TimeSpans><TimeSpan> (configuration)
            // BEFORE <Results><TimeSpan> (measured output containing <TestTimeSeconds>).
            var timeSpan = doc.Root?.Elements("TimeSpan").FirstOrDefault(ts => ts.Element("TestTimeSeconds") is not null)
                           ?? doc.Descendants("TimeSpan").FirstOrDefault(ts => ts.Element("TestTimeSeconds") is not null);
            if (timeSpan is null)
                return null;

            double testSeconds = ParseDouble(timeSpan.Element("TestTimeSeconds")?.Value) ?? 0;
            if (testSeconds <= 0)
                return null;

            var targets = timeSpan.Descendants("Target").ToList();
            if (targets.Count == 0)
                return null;

            long totalReadBytes = 0;
            long totalWriteBytes = 0;
            long totalReadOps = 0;
            long totalWriteOps = 0;

            foreach (var target in targets)
            {
                totalReadBytes += ParseLong(target.Element("ReadBytes")?.Value) ?? 0;
                totalWriteBytes += ParseLong(target.Element("WriteBytes")?.Value) ?? 0;
                totalReadOps += ParseLong(target.Element("ReadCount")?.Value) ?? 0;
                totalWriteOps += ParseLong(target.Element("WriteCount")?.Value) ?? 0;
            }

            long relevantBytes = isWriteWorkload ? totalWriteBytes : totalReadBytes;
            long relevantOps = isWriteWorkload ? totalWriteOps : totalReadOps;

            // Fall back to total combined if workload was mixed or single-counter reported
            if (relevantBytes == 0)
                relevantBytes = totalReadBytes + totalWriteBytes;
            if (relevantOps == 0)
                relevantOps = totalReadOps + totalWriteOps;

            double throughputMbPerSec = Analytics.CrystalDiskMarkMethodology.ComputeThroughputMbPerSec(
                relevantBytes, testSeconds, useDecimalMegabytes);
            double iops = relevantOps / testSeconds;

            double? avgLatency = null;
            double? p50Latency = null;
            double? p99Latency = null;

            var latencyEl = timeSpan.Element("Latency");
            if (latencyEl is not null)
            {
                var avgTag = isWriteWorkload ? "AverageWriteMilliseconds" : "AverageReadMilliseconds";
                avgLatency = ParseDouble(latencyEl.Element(avgTag)?.Value)
                             ?? ParseDouble(latencyEl.Element("AverageTotalMilliseconds")?.Value);

                var msTag = isWriteWorkload ? "WriteMilliseconds" : "ReadMilliseconds";
                foreach (var bucket in latencyEl.Elements("Bucket"))
                {
                    var pct = ParseDouble(bucket.Element("Percentile")?.Value);
                    if (!pct.HasValue)
                        continue;

                    var ms = ParseDouble(bucket.Element(msTag)?.Value)
                             ?? ParseDouble(bucket.Element("TotalMilliseconds")?.Value);

                    if (Math.Abs(pct.Value - 50.0) < 0.01)
                        p50Latency = ms;
                    else if (Math.Abs(pct.Value - 99.0) < 0.01)
                        p99Latency = ms;
                }
            }

            return new BenchmarkPhaseResult(
                phaseName,
                accessPattern,
                blockSizeKb,
                queueDepth,
                threads,
                Math.Round(throughputMbPerSec, 2),
                Math.Round(iops, 1),
                avgLatency.HasValue ? Math.Round(avgLatency.Value, 3) : null,
                p50Latency.HasValue ? Math.Round(p50Latency.Value, 3) : null,
                p99Latency.HasValue ? Math.Round(p99Latency.Value, 3) : null,
                "Microsoft DiskSpd");
        }
        catch
        {
            return null;
        }
    }

    private static double? ParseDouble(string? s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static long? ParseLong(string? s) =>
        long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}

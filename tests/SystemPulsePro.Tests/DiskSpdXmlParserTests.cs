using SystemPulsePro.Core.Parsers;
using Xunit;

namespace SystemPulsePro.Tests;

public sealed class DiskSpdXmlParserTests
{
    [Fact]
    public void ParsePhaseResult_AggregatesMultiThreadTargetsAndLatencyPercentiles()
    {
        const string xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Results>
          <TimeSpan>
            <TestTimeSeconds>10.00</TestTimeSeconds>
            <Thread>
              <Target>
                <ReadBytes>1048576000</ReadBytes>
                <WriteBytes>0</WriteBytes>
                <ReadCount>256000</ReadCount>
                <WriteCount>0</WriteCount>
              </Target>
            </Thread>
            <Thread>
              <Target>
                <ReadBytes>1048576000</ReadBytes>
                <WriteBytes>0</WriteBytes>
                <ReadCount>256000</ReadCount>
                <WriteCount>0</WriteCount>
              </Target>
            </Thread>
            <Latency>
              <AverageReadMilliseconds>0.412</AverageReadMilliseconds>
              <Bucket><Percentile>50.000</Percentile><ReadMilliseconds>0.350</ReadMilliseconds></Bucket>
              <Bucket><Percentile>99.000</Percentile><ReadMilliseconds>1.845</ReadMilliseconds></Bucket>
            </Latency>
          </TimeSpan>
        </Results>
        """;

        var res = DiskSpdXmlParser.ParsePhaseResult(xml, "Random 4K Q32T2 Read", "Random", 4, 32, 2, isWriteWorkload: false);
        Assert.NotNull(res);
        Assert.Equal(200.0, res.ThroughputMbPerSec, precision: 1); // 2000 MiB / 10s = 200 MiB/s
        Assert.Equal(51200.0, res.Iops, precision: 1);
        Assert.Equal(0.412, res.AverageLatencyMs);
        Assert.Equal(0.350, res.P50LatencyMs);
        Assert.Equal(1.845, res.P99LatencyMs);
        Assert.Equal("Microsoft DiskSpd", res.EngineUsed);
    }

    [Fact]
    public void ParsePhaseResult_ReturnsNullOnMalformedXml()
    {
        var res = DiskSpdXmlParser.ParsePhaseResult("<broken", "Phase", "Seq", 1024, 8, 1, false);
        Assert.Null(res);
    }
}

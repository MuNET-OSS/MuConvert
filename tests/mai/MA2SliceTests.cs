using MuConvert.mai;
using Rationals;

namespace MuConvert.Tests.mai;

public sealed class MA2SliceTests
{
    private const string Source = "VERSION\t0.00.00\t1.05.00\nFES_MODE\t0\nRESOLUTION\t768\nMET_DEF\t4\t5\nCLK_DEF\t0\n"
        + "BPM\t0\t0\t120\nBPM\t1\t0\t83.750\nBPM\t2\t0\t137.125\nMET\t1\t0\t8\t3\nMET\t2\t0\t8\t7\n"
        + "CLK\t0\t0\nCLK\t1\t1\nCLK\t3\t0\nNMTAP\t0\t0\t0\nNMHLD\t1\t1\t3\t384\n"
        + "NMSTR\t1\t384\t0\nNMSI_\t1\t384\t0\t20\t100\t2\nCNSCR\t1\t504\t2\t0\t151\t4\nNMSI_\t1\t384\t0\t20\t90\t5\n"
        + "NMTAP\t2\t1\t6\nNMTAP\t3\t0\t7\nT_NUM_ALL\t999\n";

    [Fact]
    public void SlicePreservesIndependentTimingAndWritesNativeStatistics()
    {
        var parser = new MA2Parser(preserveSlideSegmentDurations: true);
        var (source, _) = parser.Parse(Source);
        var lead = new Rational(1, 4);
        var segment = source.Slice(1, 3, lead);
        Assert.Equal(768, parser.Resolution);
        Assert.Equal(83.750m, segment.StartBpm);
        Assert.Equal(3, segment.MetList[0].Numerator);
        Assert.Single(segment.ExplicitClocks!);
        Assert.Equal(lead + new Rational(1, 768), segment.ExplicitClocks![0]);
        Assert.Equal(source.ToSecond(2) - source.ToSecond(1), segment.ToSecond(1 + lead) - segment.ToSecond(lead));
        var sourceSlides = source.Notes.OfType<Slide>().ToArray();
        var copied = segment.Notes.OfType<Slide>().ToArray();
        Assert.Same(copied[0], copied[1].SharedHeadWith);
        Assert.NotSame(sourceSlides[0].OwnHead, copied[0].OwnHead);
        Assert.NotSame(sourceSlides[0].segments[0], copied[0].segments[0]);
        Assert.Equal(new Rational(100, 768), copied[0].segments[0].Duration!.Bar);
        var (text, alerts) = new MA2Generator { RSL = parser.Resolution }.Generate(segment);
        Assert.Empty(alerts);
        Assert.Contains("MET\t1\t192\t8\t7", text);
        Assert.Contains("CLK\t0\t193", text);
        Assert.Contains("CNSCR\t0\t696\t2\t0\t151\t4", text);
        // 一个 HOLD、一个星头、两条滑星和一个 TAP。
        Assert.Equal("T_NUM_ALL\t5", Assert.Single(text.Split('\n').Select(line => line.TrimEnd('\r')),
            line => line.StartsWith("T_NUM_ALL\t", StringComparison.Ordinal)));
        var (roundtrip, _) = new MA2Parser().Parse(text);
        Assert.Equal(segment.Notes.Select(n => (n.Time, n.EndTime)), roundtrip.Notes.Select(n => (n.Time, n.EndTime)));
        Assert.Equal(segment.TotalNotes, roundtrip.TotalNotes);
        copied[0].segments[0].Duration!.Bar = 0;
        copied[0].OwnHead!.Key = 8;
        Assert.Equal(new Rational(100, 768), sourceSlides[0].segments[0].Duration!.Bar);
        Assert.Equal(1, sourceSlides[0].OwnHead!.Key);
    }

    [Fact]
    public void RoundTripKeepsMeterIndependentOfCountdown()
    {
        var (chart, _) = new MA2Parser().Parse(Source.Replace("CLK_DEF\t0", "CLK_DEF\t576")
            .Replace("CLK\t0\t0\nCLK\t1\t1\nCLK\t3\t0\n", ""));
        var (explicitMeter, _) = new MA2Generator { RSL = 768 }.Generate(chart);
        var (roundTrip, _) = new MA2Parser().Parse(explicitMeter);
        Assert.Equal(chart.MetList.ToArray(), roundTrip.MetList.ToArray());
        Assert.Equal(3, roundTrip.ClockCount);
        chart.MetList.Clear();
        var (defaultMeter, _) = new MA2Generator { RSL = 768 }.Generate(chart);
        var (defaults, _) = new MA2Parser().Parse(defaultMeter);
        var meter = Assert.Single(defaults.MetList);
        Assert.Equal(4, meter.Numerator);
        Assert.Equal(4, meter.Denominator);
        Assert.Equal(3, defaults.ClockCount);
    }

    [Theory]
    [InlineData("MET\t0\t0\t4")]
    [InlineData("CLK\t0\t0\t7")]
    [InlineData("CLK\t0\t-1")]
    public void SliceRejectsMalformedTimingRecordsBeforeBpm(string command)
    {
        var (chart, _) = new MA2Parser().Parse(Source.Replace("BPM\t0\t0\t120", command + "\nBPM\t0\t0\t120"));
        Assert.Throws<InvalidDataException>(() => chart.Slice(1, 3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SliceRejectsResolutionDependentFalseEachOffsets(bool onSlideHead)
    {
        var (chart, _) = new MA2Parser().Parse(Source);
        var note = onSlideHead ? chart.Notes.OfType<Slide>().First().OwnHead! : chart.Notes.First();
        note.FalseEachIdx = 1;
        var error = Assert.Throws<InvalidDataException>(() => chart.Slice(1, 3));
        Assert.Contains("伪双押", error.Message);
        Assert.Equal(1, note.FalseEachIdx);
    }

    [Fact]
    public void SliceReportsTheInvalidArgument()
    {
        var (source, _) = new MA2Parser().Parse(Source);
        Assert.Equal("start", Assert.Throws<ArgumentOutOfRangeException>(() => source.Slice(-1, 3)).ParamName);
        Assert.Equal("end", Assert.Throws<ArgumentOutOfRangeException>(() => source.Slice(1, 1)).ParamName);
        Assert.Equal("leadIn", Assert.Throws<ArgumentOutOfRangeException>(() => source.Slice(1, 3, -1)).ParamName);
    }

    [Fact]
    public void SliceRejectsCrossingEitherBoundaryAndSpecialMetadata()
    {
        var (source, _) = new MA2Parser().Parse(Source);
        Assert.Throws<InvalidDataException>(() => source.Slice(new Rational(5, 4), 3));
        Assert.Throws<InvalidDataException>(() => source.Slice(1, new Rational(7, 4)));
        foreach (var text in new[] { Source.Replace("FES_MODE\t0", "FES_MODE\t1"), Source.Replace("CLK\t0\t0", "SEF\t0\t0") })
        {
            var (unsupported, _) = new MA2Parser().Parse(text);
            Assert.Throws<InvalidDataException>(() => unsupported.Slice(1, 3));
        }
    }
}

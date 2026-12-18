using MuConvert.chart;
using MuConvert.mai;
using Rationals;

namespace MuConvert.Tests.mai;

public sealed class MA2SliceTests
{
    private const string Source = "VERSION\t0.00.00\t1.05.00\nFES_MODE\t0\nRESOLUTION\t384\nMET_DEF\t4\t4\nCLK_DEF\t288\n"
        + "BPM\t0\t0\t120\nBPM\t1\t0\t83.750\nBPM\t2\t0\t137.125\nMET\t0\t0\t8\t3\nMET\t2\t0\t8\t7\n"
        + "NMTAP\t0\t0\t0\nNMHLD\t1\t1\t3\t384\n"
        + "NMSTR\t1\t384\t0\nNMSI_\t1\t384\t0\t20\t100\t2\nCNSCR\t1\t504\t2\t0\t151\t4\nNMSI_\t1\t384\t0\t20\t90\t5\n"
        + "NMTAP\t2\t1\t6\nNMTAP\t3\t0\t7\nT_NUM_ALL\t999\n";

    [Fact]
    public void SlicePreservesIndependentTimingAndWritesNativeStatistics()
    {
        var parser = new MA2Parser { MergeSlideSegmentDurations = false };
        var (source, _) = parser.Parse(Source);
        var lead = new Rational(1, 4);
        var segment = source.Slice(1, 3, lead);
        Assert.Equal(83.750m, segment.StartBpm);
        Assert.Equal(83.750m, segment.BpmList.Find(lead).Bpm);
        Assert.Equal(3, segment.MetList[0].Numerator);
        Assert.Equal(source.ToSecond(2) - source.ToSecond(1), segment.ToSecond(1 + lead) - segment.ToSecond(lead));
        var sourceSlides = source.Notes.OfType<Slide>().ToArray();
        var copied = segment.Notes.OfType<Slide>().ToArray();
        Assert.Same(copied[0], copied[1].SharedHeadWith);
        Assert.NotSame(sourceSlides[0].OwnHead, copied[0].OwnHead);
        Assert.NotSame(sourceSlides[0].segments[0], copied[0].segments[0]);
        Assert.Equal(new Rational(100, 384), copied[0].segments[0].Duration!.Bar);
        var (text, alerts) = new MA2Generator().Generate(segment);
        Assert.Empty(alerts);
        Assert.Contains("MET\t0\t0\t8\t3", text);
        Assert.Contains("MET\t1\t96\t8\t7", text);
        Assert.Contains("CNSCR\t1\t216\t2\t0\t151\t4", text);
        // 一个 HOLD、一个星头、两条滑星和一个 TAP。
        Assert.Equal("T_NUM_ALL\t5", Assert.Single(text.Split('\n').Select(line => line.TrimEnd('\r')),
            line => line.StartsWith("T_NUM_ALL\t", StringComparison.Ordinal)));
        var (roundtrip, _) = new MA2Parser().Parse(text);
        Assert.Equal(segment.Notes.Select(n => (n.Time, n.EndTime)), roundtrip.Notes.Select(n => (n.Time, n.EndTime)));
        Assert.Equal(segment.TotalNotes, roundtrip.TotalNotes);
        copied[0].segments[0].Duration!.Bar = 0;
        copied[0].OwnHead!.Key = 8;
        Assert.Equal(new Rational(100, 384), sourceSlides[0].segments[0].Duration!.Bar);
        Assert.Equal(1, sourceSlides[0].OwnHead!.Key);
    }

    [Fact]
    public void SliceWithLeadInAcrossBpmChangeUsesBarPositionDelta()
    {
        var chart = new MaiChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.BpmList.Add(new BPM(1, 60));
        chart.BpmList.Add(new BPM(new Rational(5, 2), 180));
        chart.Notes.Add(new Tap(chart, 2));
        var leadIn = new Rational(1, 4);

        var slice = chart.Slice(2, 3, leadIn);

        Assert.Equal(leadIn, Assert.Single(slice.Notes).Time);
        Assert.Equal(60m, slice.StartBpm);
        Assert.Equal(new[] { new BPM(0, 60), new BPM(new Rational(3, 4), 180) }, slice.BpmList);
        Assert.Equal(new[] { new BPM(0, 120), new BPM(1, 60), new BPM(new Rational(5, 2), 180) },
            chart.BpmList);
        Assert.Equal(new Rational(2), Assert.Single(chart.Notes).Time);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SliceKeepsSlidesSharingAnEndpoint(bool connected)
    {
        const string source = "VERSION\t0.00.00\t1.05.00\nRESOLUTION\t384\nBPM\t0\t0\t85\n"
            + "NMSTR\t1\t192\t3\nNMSI_\t1\t192\t3\t96\t48\t0\n"
            + "NMSTR\t1\t192\t5\nNMSCR\t1\t192\t5\t96\t48\t0\n";
        var (chart, _) = new MA2Parser { MergeSlideSegmentDurations = false }
            .Parse(source + (connected ? "CNSCL\t1\t336\t0\t0\t48\t6\n" : ""));
        var slice = chart.Slice(1, 2, 0);
        var (text, alerts) = new MA2Generator().Generate(slice);
        Assert.Empty(alerts);
        var (roundTrip, _) = new MA2Parser { MergeSlideSegmentDurations = false }.Parse(text);
        foreach (var result in new[] { slice, roundTrip })
        {
            var slides = result.Notes.OfType<Slide>().OrderBy(s => s.Key).ToArray();
            Assert.Equal(new[] { 4, 6 }, slides.Select(s => s.Key));
            Assert.Equal(connected ? 2 : 1, slides[0].segments.Count);
            Assert.Equal(connected ? 7 : 1, slides[0].EndKey);
            Assert.Equal(connected ? new Rational(1, 1) : new Rational(7, 8), slides[0].EndTime);
            Assert.Single(slides[1].segments);
            Assert.Equal(1, slides[1].EndKey);
            Assert.Equal(new Rational(7, 8), slides[1].EndTime);
        }
    }
}

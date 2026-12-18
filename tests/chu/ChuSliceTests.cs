using MuConvert.chart;
using MuConvert.chu;
using Rationals;
using static MuConvert.utils.ChuUtils;

namespace MuConvert.Tests.chu;

public class ChuSliceTests
{
    private static readonly string Source = string.Join('\n',
        "BPM\t0\t0\t120",
        "CHR\t0\t0\t0\t4",
        "CHR\t0\t768\t0\t4",
        "AHD\t0\t768\t0\t4\tCHR\t96",
        "SLD\t0\t768\t0\t4\t96\t6\t4\tSLD",
        "CHR\t0\t1536\t0\t4",
        "CHR\t0\t1920\t0\t4");

    [Fact]
    public void SliceFiltersNotesAndDeepClones()
    {
        var (chart, alerts) = new C2sParser().Parse(Source);
        Assert.Empty(alerts);

        var slice = (ChuChart)chart.Slice(2, 5);

        Assert.Equal(4, slice.Notes.Count);
        Assert.All(slice.Notes, n => Assert.True(n.Time >= 2 && n.Time < 5));
        Assert.DoesNotContain(slice.Notes, n => n.Time >= 5);
        Assert.Contains(chart.Notes, n => n.Time == 5);

        var sourceSlide = chart.Notes.Single(n => n.Type == ChuNoteType.Slide);
        var sliceSlide = slice.Notes.Single(n => n.Type == ChuNoteType.Slide);
        Assert.NotSame(sourceSlide, sliceSlide);
        Assert.NotSame(sourceSlide.Segments[0], sliceSlide.Segments[0]);
        Assert.Same(sliceSlide, sliceSlide.Segments[0].Note);
        sliceSlide.Segments[0].EndCell = 9;
        Assert.Equal(6, sourceSlide.Segments[0].EndCell);

        var sliceAir = slice.Notes.Single(n => n.IsAir);
        var sliceChr = slice.Notes.Single(n => n.Type == ChuNoteType.Tap && n.Time == 2);
        var sourceChr = chart.Notes.Single(n => n.Type == ChuNoteType.Tap && n.Time == 2);
        Assert.Same(sliceChr, sliceAir.TargetNote);
        Assert.NotSame(sourceChr, sliceAir.TargetNote);
        sliceChr.Time = 5;
        Assert.Equal(new Rational(2), sourceChr.Time);

        Assert.NotSame(chart.SpeedGroups, slice.SpeedGroups);
        slice.SflList.Add((0, 0, 2m));
        Assert.Empty(chart.SflList);
    }

    [Fact]
    public void SliceWithLeadInShiftsCopyOnly()
    {
        var (chart, _) = new C2sParser().Parse(Source);

        var slice = chart.Slice(2, 5, new Rational(0));

        Assert.Equal(4, slice.Notes.Count);
        Assert.Equal(new Rational(0), slice.Notes.Min(n => n.Time));
        Assert.Equal(new Rational(2), slice.Notes.Where(n => n.Type == ChuNoteType.Tap).Max(n => n.Time));
        Assert.Equal(new Rational(0), chart.Notes.Min(n => n.Time));
        Assert.Contains(chart.Notes, n => n.Time == 4);
    }

    [Fact]
    public void SliceRemovesOrphanedAirAndAddsTargetsForAirHoldAndSlide()
    {
        var source = string.Join('\n',
            "BPM\t0\t0\t120",
            "HLD\t0\t0\t0\t1\t384",
            "HLD\t0\t0\t2\t1\t384",
            "HLD\t0\t0\t4\t1\t384",
            "AIR\t0\t384\t0\t1\tHLD",
            "AHD\t0\t384\t2\t1\tHLD\t96",
            "ASD\t0\t384\t4\t1\tHLD\t5.0\t96\t4\t1\t5.0\tDEF");
        var (chart, alerts) = new C2sParser().Parse(source);
        Assert.Empty(alerts);

        var slice = (ChuChart)chart.Slice(1, 3, 0);

        Assert.Equal(4, slice.Notes.Count);
        var dependentNotes = slice.Notes.Where(n => IsAirHold(n) || IsAirSlide(n)).ToArray();
        Assert.Equal(2, dependentNotes.Length);
        Assert.Contains(dependentNotes, IsAirHold);
        Assert.Contains(dependentNotes, IsAirSlide);
        Assert.DoesNotContain(slice.Notes, IsAir);
        foreach (var n in dependentNotes)
        {
            var target = Assert.IsType<ChuNote>(n.TargetNote);
            Assert.Equal(ChuNoteType.Tap, target.Type);
            Assert.False(target.IsAir);
            Assert.Equal(new Rational(0), n.Time);
            Assert.Equal(n.Time, target.Time);
            Assert.Equal(n.Cell, target.Cell);
            Assert.Equal(n.Width, target.Width);
            Assert.Contains(target, slice.Notes);
            Assert.True(slice.Notes.IndexOf(target) < slice.Notes.IndexOf(n));
        }
        Assert.Equal(6, chart.Notes.Count);
        Assert.All(chart.Notes.Where(NeedsTargetNote), n => Assert.NotNull(n.TargetNote));

        var (ugc, ugcAlerts) = new UgcGenerator().Generate(slice);
        Assert.Empty(ugcAlerts);
        Assert.Contains(":x", ugc);
        Assert.Contains(":H", ugc);
        Assert.Contains(":S", ugc);
        Assert.DoesNotContain(":a", ugc);

        var (c2s, c2sAlerts) = new C2sGenerator().Generate(slice);
        Assert.Empty(c2sAlerts);
        Assert.Contains("AHD\t0\t0\t2\t1\tCHR", c2s);
        Assert.Contains("ASD\t0\t0\t4\t1\tCHR", c2s);
    }

    [Fact]
    public void SliceWithLeadInAcrossBpmChangeUsesBarPositionDelta()
    {
        var chart = new ChuChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.BpmList.Add(new BPM(1, 60));
        chart.BpmList.Add(new BPM(new Rational(5, 2), 180));
        chart.Notes.Add(new ChuNote { Type = ChuNoteType.Tap, Time = 2 });
        var leadIn = new Rational(1, 4);

        var slice = chart.Slice(2, 3, leadIn);

        Assert.Equal(leadIn, Assert.Single(slice.Notes).Time);
        Assert.Equal(60m, slice.StartBpm);
        Assert.Equal(new[] { new BPM(0, 60), new BPM(new Rational(3, 4), 180) }, slice.BpmList);
        Assert.Equal(new[] { new BPM(0, 120), new BPM(1, 60), new BPM(new Rational(5, 2), 180) },
            chart.BpmList);
        Assert.Equal(new Rational(2), Assert.Single(chart.Notes).Time);
    }

    [Fact]
    public void SliceFiltersEverySpeedGroupByDurationOverlap()
    {
        var chart = new ChuChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.SflList = [(0, 1, 1m), (1, 3, 2m), (4, 1, 3m), (5, 1, 4m), (6, 1, 5m)];
        chart.SpeedGroups[1] = [(0, 1, 1m), (1, 3, 2m), (4, 1, 3m), (5, 1, 4m), (6, 1, 5m)];

        var slice = chart.Slice(2, 5);

        foreach (var records in new[] { slice.SflList, slice.SpeedGroups[1] })
        {
            Assert.Equal(new[] { new Rational(1), new Rational(4), new Rational(5) },
                records.Select(s => s.Time));
            Assert.Equal(new[] { new Rational(3), new Rational(1), new Rational(1) },
                records.Select(s => s.Duration));
            Assert.Equal(new[] { 2m, 3m, 4m }, records.Select(s => s.Multiplier));
        }
        Assert.Equal(5, chart.SflList.Count);
        Assert.Equal(5, chart.SpeedGroups[1].Count);
        Assert.Equal(new Rational(0), chart.SflList[0].Time);
        Assert.Equal(new Rational(0), chart.SpeedGroups[1][0].Time);
    }

    [Fact]
    public void SliceWithLeadInKeepsSpeedChangeActiveAtStart()
    {
        var chart = new ChuChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.SflList = [(0, 1, 0.5m), (0, 4, 1m), (1, 3, 2m), (4, 1, 3m)];
        chart.SpeedGroups[1] = [(0, 1, 0.5m), (0, 4, 1m), (1, 3, 2m), (4, 1, 3m)];

        var slice = chart.Slice(2, 5, 0);

        foreach (var records in new[] { slice.SflList, slice.SpeedGroups[1] })
        {
            Assert.Equal(new[] { new Rational(0), new Rational(0), new Rational(2) }, records.Select(s => s.Time));
            Assert.Equal(new[] { new Rational(2), new Rational(2), new Rational(1) }, records.Select(s => s.Duration));
            Assert.Equal(new[] { 1m, 2m, 3m }, records.Select(s => s.Multiplier));
        }
    }
}

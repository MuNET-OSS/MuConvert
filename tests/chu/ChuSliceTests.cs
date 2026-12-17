using MuConvert.chu;
using Rationals;

namespace MuConvert.Tests.chu;

public class ChuSliceTests
{
    private static readonly string Source = string.Join('\n',
        "BPM\t0\t0\t120",
        "CHR\t0\t0\t0\t4",
        "CHR\t0\t768\t0\t4",
        "AHD\t0\t768\t0\t4\tCHR\t96",
        "SLD\t0\t768\t0\t4\t96\t6\t4\tSLD",
        "CHR\t0\t1536\t0\t4");

    [Fact]
    public void SliceFiltersNotesAndDeepClones()
    {
        var (chart, alerts) = new C2sParser().Parse(Source);
        Assert.Empty(alerts);

        var slice = (ChuChart)chart.Slice(2, 5);

        Assert.Equal(4, slice.Notes.Count);
        Assert.All(slice.Notes, n => Assert.True(n.Time >= 2));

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
}

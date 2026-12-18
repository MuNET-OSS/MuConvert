using MuConvert.chart;
using MuConvert.chu;
using Rationals;

namespace MuConvert.Tests.chu;

public class ChuShiftTests
{
    [Fact]
    public void ShiftNegativeOffsetAcrossBpmChangeKeepsSpeedGroupsAligned()
    {
        var chart = new ChuChart();
        chart.BpmList.Add(new BPM(0, 120));
        chart.BpmList.Add(new BPM(1, 240));
        chart.Notes.Add(new ChuNote { Type = ChuNoteType.Tap, Time = 4 });
        chart.SflList = [(4, 1, 1m)];
        chart.SpeedGroups[1] = [(4, 1, 1m)];

        chart.Shift(-2);

        Assert.Equal(new[] { new BPM(0, 240) }, chart.BpmList);
        Assert.Equal(new Rational(1), Assert.Single(chart.Notes).Time);
        Assert.Equal(new Rational(1), Assert.Single(chart.SflList).Time);
        Assert.Equal(new Rational(1), Assert.Single(chart.SpeedGroups[1]).Time);
    }
}

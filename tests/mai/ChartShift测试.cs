using MuConvert.chart;
using MuConvert.mai;
using Rationals;
using static MuConvert.Tests.mai.TestUtils;

namespace MuConvert.Tests.mai;

/// <summary>
/// <see cref="MaiChart.Shift"/>：使用某官谱（SimaiParser 解析）作为真实谱面数据。
/// </summary>
public class ChartShift测试
{
    private static readonly Rational QuarterBar = new(1, 4);

    private static List<(Rational Time, int FalseEachIdx)> NotesInStableOrder(MaiChart c)
    {
        List<(Rational Time, int FalseEachIdx)> result = [];
        foreach (var n in c.Notes.OrderBy(n => n.Time).ThenBy(n => n.FalseEachIdx))
        {
            result.Add((n.Time, n.FalseEachIdx));
            if (n is Slide slide && slide.OwnHead != null)
            {
                result.Add((slide.OwnHead.Time, slide.OwnHead.FalseEachIdx));
            }
        }
        return result;
    }

    private static List<BPM> BpmInOrder(MaiChart c) => c.BpmList.OrderBy(x => x.Time).ToList();

    private static void AssertShiftResultTimelineValid(MaiChart c)
    {
        Assert.True(c.BpmList[0].Time == 0, "BPM 起点应在 0");
        foreach (var b in c.BpmList)
            Assert.True(b.Time >= 0);
        foreach (var n in c.Notes)
            Assert.True(n.Time >= 0);
    }

    /// <summary>
    /// 断言：after 是 before 经过 Shift 的正确结果。
    /// 自 after 列表末尾向前与 before 尾部逐对比较；before 多出的前缀不参与成对比较，且其中每一项平移后须为负时刻。
    /// 成对段：after 首项时刻恒为 0（Shift 强制归零），其余 BPM 与各 note 时刻为对齐项加实际偏移。
    /// 负的传入偏移会经 BPM 轴换算，实际小节偏移可能不等于传入值，故用双方末项（必然被保留的同一条记录）反推实际偏移。
    /// </summary>
    private static void AssertBpmAndNotesMatchPositiveShiftOffset(
        IReadOnlyList<BPM> bpmsBefore,
        IReadOnlyList<BPM> bpmsAfter,
        IReadOnlyList<(Rational Time, int FalseEachIdx)> notesBefore,
        IReadOnlyList<(Rational Time, int FalseEachIdx)> notesAfter,
        Rational offset)
    {
        // after只剩首项时无法反推，退化为传入offset（单条BPM记录时换算恒等，仍然正确）
        var actualOffset = bpmsAfter.Count > 1
            ? bpmsAfter[^1].Time - bpmsBefore[^1].Time
            : offset;

        // Shift必须丢弃平移后的多余非正BPM项：至多保留一个非正项作为首项并归零，其余全部舍弃。
        // 因此after的项数是确定的，既不允许"多保留"（旧bug行为），也不允许"多丢弃"。
        var nonPositiveBpmCount = bpmsBefore.Count(b => b.Time + actualOffset <= 0);
        Assert.Equal(bpmsBefore.Count - Math.Max(0, nonPositiveBpmCount - 1), bpmsAfter.Count);
        Assert.Equal(notesBefore.Count(n => n.Time + actualOffset >= 0), notesAfter.Count);

        for (var t = 0; t < bpmsAfter.Count; t++)
        {
            var iA = bpmsAfter.Count - 1 - t;
            var iB = bpmsBefore.Count - 1 - t;
            var bAfter = bpmsAfter[iA];
            var bBefore = bpmsBefore[iB];
            Assert.Equal(bBefore.Bpm, bAfter.Bpm);
            // 首项时刻被Shift强制归零（无论它对应before中的哪一项），其余项为原时刻加实际偏移
            var expectedBpmTime = iA == 0 ? Rational.Zero : (bBefore.Time + actualOffset).CanonicalForm;
            Assert.Equal(expectedBpmTime, bAfter.Time);
        }

        for (var t = 0; t < notesAfter.Count; t++)
        {
            var iA = notesAfter.Count - 1 - t;
            var iB = notesBefore.Count - 1 - t;
            var nAfter = notesAfter[iA];
            var nBefore = notesBefore[iB];
            Assert.Equal(nBefore.FalseEachIdx, nAfter.FalseEachIdx);
            Assert.Equal((nBefore.Time + actualOffset).CanonicalForm, nAfter.Time);
        }

        var bpmPrefixLen = bpmsBefore.Count - bpmsAfter.Count;
        for (var i = 0; i < bpmPrefixLen; i++)
        {
            var shifted = (bpmsBefore[i].Time + actualOffset).CanonicalForm;
            Assert.True(shifted < Rational.Zero,
                $"BPM 未对齐前缀下标 {i}: 要求 Time+offset&lt;0，实际为 {shifted}（Time={bpmsBefore[i].Time}, offset={actualOffset}）。");
        }

        var notePrefixLen = notesBefore.Count - notesAfter.Count;
        for (var i = 0; i < notePrefixLen; i++)
        {
            var shifted = (notesBefore[i].Time + actualOffset).CanonicalForm;
            Assert.True(shifted < Rational.Zero,
                $"Note 未对齐前缀下标 {i}: 要求 Time+offset&lt;0，实际为 {shifted}（Time={notesBefore[i].Time}, offset={actualOffset}）。");
        }
    }

    [Fact]
    public void Shift_Zero()
    {
        var chart = LoadOneChart(out _);
        var notesBefore = NotesInStableOrder(chart);
        var bpmsBefore = BpmInOrder(chart);
        var startBpm = chart.StartBpm;

        chart.Shift(0);

        Assert.Equal(startBpm, chart.StartBpm);
        Assert.True(chart.BpmList[0].Time == 0, "BPM 起点应在 0");
        Assert.Equal(notesBefore, NotesInStableOrder(chart));
        Assert.Equal(bpmsBefore, BpmInOrder(chart));
    }

    [Fact]
    public void Shift_PositiveQuarterBar()
    {
        var chart = LoadOneChart(out _);
        var notesBefore = NotesInStableOrder(chart);
        var bpmsBefore = BpmInOrder(chart);

        chart.Shift(QuarterBar);

        AssertShiftResultTimelineValid(chart);
        AssertBpmAndNotesMatchPositiveShiftOffset(bpmsBefore, BpmInOrder(chart), notesBefore, NotesInStableOrder(chart), QuarterBar);
    }

    /// <summary>
    /// 负向 Shift：传入的 offset 为负（不变小节，以谱面开头 BPM 为基准），内部会先换成可变小节偏移再平移。
    /// </summary>
    [Fact]
    public void Shift_NegativeQuarterBar()
    {
        var chart = LoadOneChart(out _);
        var notesBefore = NotesInStableOrder(chart);
        var bpmsBefore = BpmInOrder(chart);
        var userOffset = -QuarterBar;

        chart.Shift(userOffset);

        AssertShiftResultTimelineValid(chart);
        AssertBpmAndNotesMatchPositiveShiftOffset(bpmsBefore, BpmInOrder(chart), notesBefore, NotesInStableOrder(chart), userOffset);
    }

    [Fact]
    public void Shift_PositiveThenNegativeQuarterBar_RoundTrip()
    {
        var chart = LoadOneChart(out _);
        var notesBefore = NotesInStableOrder(chart);
        var bpmsBefore = BpmInOrder(chart);

        chart.Shift(QuarterBar);
        AssertShiftResultTimelineValid(chart);
        chart.Shift(-QuarterBar);
        AssertShiftResultTimelineValid(chart);

        Assert.Equal(bpmsBefore, BpmInOrder(chart));
        Assert.Equal(notesBefore, NotesInStableOrder(chart));
    }

    [Fact]
    public void Shift_NegativeOffsetAcrossTimingChanges_DropsExtraNonPositiveRecords()
    {
        var chart = LoadOneChart(out _);
        var notesBefore = NotesInStableOrder(chart);
        var bpmsBefore = BpmInOrder(chart);
        Assert.True(bpmsBefore.Count > 1, "fixture应包含BPM变化，才能覆盖非正项丢弃路径");

        // 负向平移一个很大的量，跨过多个BPM变化点：平移后非正的BPM声明除最后一项外都必须丢弃。
        // 旧bug（Skip计数基于原列表）会保留全部项，辅助断言的项数等式可将其暴露。
        // 注意此时实际小节偏移经BPM轴换算后不等于传入值，辅助断言内部会反推实际偏移。
        Rational offset = new(-25, 2);
        chart.Shift(offset);

        AssertShiftResultTimelineValid(chart);
        AssertBpmAndNotesMatchPositiveShiftOffset(bpmsBefore, BpmInOrder(chart), notesBefore, NotesInStableOrder(chart), offset);
    }

    [Fact]
    public void Shift_WithExplicitBpm_ScalesPositiveOffsetInBarSpace()
    {
        var chart = LoadOneChart(out _);
        var startBpm = chart.StartBpm;
        var halfBar = new Rational(1, 2);

        var firstBefore = chart.Notes.OrderBy(n => n.Time).ThenBy(n => n.FalseEachIdx).First().Time;

        chart.Shift(halfBar);
        var shiftedDefaultBpm = chart.Notes.OrderBy(n => n.Time).ThenBy(n => n.FalseEachIdx).First().Time;

        var chartScaled = LoadOneChart(out _);
        chartScaled.Shift(halfBar, bpm: startBpm * 2);
        var shiftedDoubleBpmArg = chartScaled.Notes.OrderBy(n => n.Time).ThenBy(n => n.FalseEachIdx).First().Time;

        Assert.Equal((firstBefore + halfBar).CanonicalForm, shiftedDefaultBpm);
        Assert.Equal((firstBefore + new Rational(1, 4)).CanonicalForm, shiftedDoubleBpmArg);
    }
}

using MuConvert.chart;
using Rationals;

namespace MuConvert.mai;

public class MaiChart: BaseChart<Note>
{
    public string DefaultTouchSize = "M1";

    /**
     * 获得谱面开始的时刻（即谱面中第一个音符的开始时刻）。
     * 
     * 返回的Duration可以理解成“从谱面开头到出现第一个音符所经过的时长”。
     * 所以同样的，它也有Bar、InvariantBar、Seconds的不同形态，因此使用Duration的形式存储。
     */
    public new Duration StartTime => new(new PseudoNote(this)) {Bar = Notes[0].Time};

    public override int TotalNotes => Statistics.Total;

    public bool IsDxChart => Notes.Any(note => // 判定DX谱的标准：存在
        note is Touch || note.IsEx || (note.IsBreak && note is not Tap) || // Touch 或者 保护套 或者 非Tap/Star的绝赞
        note is Slide { segments.Count: > 1 }); // 星星段数大于1（fes星星）

    public Statistics Statistics => new(this);

    protected override IEnumerable<Note> SortNotes()
    {
        return Notes.OrderBy(note => note.Time).ThenBy(n=>n.FalseEachIdx);
    }

    public override MaiChart Slice(Rational start, Rational end, Rational? leadIn = null) 
        => (MaiChart)base.Slice(start, end, leadIn); // 只是重置一下返回类型为具体类，实现上没有要补充的
}

using MuConvert.chart;
using MuConvert.utils;
using Rationals;

namespace MuConvert.chu;

public class ChuChart : BaseChart<ChuNote>
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Designer { get; set; } = ""; // 谱师
    public int Difficulty { get; set; } = 3; // 难度，0-basic, 1-advanced, 2-expert, 3-master, 4-ultima, 5-world's end。
    public string DisplayLevel { get; set; } = ""; // 显示等级，字符串
    public decimal Level { get; set; } // 定数，小数
    public string MusicId { get; set; } = "0";
    
    /**
     * 新版本中二支持指定多个变速组，对音符按照分组进行变速。
     * 这里的key即为变速组id；key=0时，即为全局默认的sflList。
     */
    public Dictionary<int, List<SFL>> SpeedGroups = new()
    {
        [0] = [],
    };

    public override List<SFL> SflList
    {
        get => SpeedGroups[0];
        set => SpeedGroups[0] = value;
    }

    public override ChuChart Slice(Rational start, Rational end, Rational? leadIn = null)
    {
        var copy = (ChuChart)base.Slice(start, end, leadIn != null ? start : null); // leadIn传入start，实质上等于应用基类方法里leadIn!=null分支下的BPM列表裁剪，但是Shift(0)；传入null，那更是Shift(0)。
        
        _fixTargetNoteRemovalAfterSlice(copy);
        
        foreach (var id in copy.SpeedGroups.Keys.Where(id => id != 0).ToList())
        {
            copy.SpeedGroups[id] = copy.SpeedGroups[id] // 与base中对SflList的处理相同
                .Where(x => x.Time <= end && x.Time + x.Duration >= start).ToList();
        }

        copy.Shift((leadIn ?? start) - start); // leadIn为null时等价于Shift(0)
        return copy;
    }

    private static void _fixTargetNoteRemovalAfterSlice(ChuChart copy)
    {
        // 需要遍历一遍Notes，解决“某个留下的音符、但是TargetNote已经被删了”的问题。
        var retainedNotes = copy.Notes.ToHashSet(); // base函数操作后，留下的所有音符
        var notes = new List<ChuNote>(copy.Notes.Count);
        foreach (var n in copy.Notes)
        {
            if (n.TargetNote != null && !retainedNotes.Contains(n.TargetNote))
            { // 需要特殊处理的正是这种情况：音符n仍在，但n.TargetNote被删了。现行ChuNote结构中，可能带TargetNote字段的只有Air、Air Hold和Air Slide
                if (ChuUtils.IsAir(n)) continue; // 对单点Air，直接删掉它，不把它加进结果数组了。
                else if (ChuUtils.IsAirHold(n) || ChuUtils.IsAirSlide(n))
                { // 对持续性Air，策略有所不同，是在起点处伪造一个ExTap(CHR)给它作为targetNote。
                    var tap = new ChuNote { Type = ChuNoteType.Tap, Ex = ExDirection.CE, Time = n.Time, Cell = n.Cell, Width = n.Width, SpeedGroup = n.SpeedGroup};
                    n.TargetNote = tap;
                    notes.Add(tap);
                }
            }
            notes.Add(n); // 一般处理，把n保留下来，加进结果数组
        }
        copy.Notes = notes;
    }

    public override void Shift(Rational offset, decimal? bpm = null)
    {
        bpm ??= StartBpm;
        var actualOffset = _calcOffsetForShift(offset, bpm.Value);
        base.Shift(offset, bpm);
        offset = actualOffset;
        
        foreach (var (id, sflList) in SpeedGroups)
        {
            if (id == 0) continue; // 在base.Shift里处理过了
            SpeedGroups[id] = _shiftSflRecords(sflList, offset).ToList();
        }
    }
}

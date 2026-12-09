using System.Globalization;
using System.Text;
using MuConvert.generator;
using MuConvert.utils;
using Rationals;
using static MuConvert.utils.Alert.LEVEL;

namespace MuConvert.mai;

public class MA2Generator : IGenerator<MaiChart>
{
    protected record MA2Line(string Name, int Bar, int Tick, int Key, string Extra = "")
    {
        public override string ToString()
        {
            var extra = !string.IsNullOrEmpty(Extra) ? "\t" + Extra : "";
            return $"{Name}\t{Bar}\t{Tick}\t{Key}{extra}";
        }
    };
    
#pragma warning disable CS8618
    public MA2Generator(bool isUtage = false)
#pragma warning restore CS8618
    {
        IsUtage = isUtage;
    }

    // 除非你知道你在做什么，不然以下两个变量请勿修改！
    public bool IsUtage;
    public int MA2Version = 105;
    public int RSL = 384;
    
    protected MaiChart chart;
    protected List<MA2Line> lines = [];
    protected readonly List<Alert> alerts = [];
    
    private string headTemplate = @"VERSION	0.00.00	{0}
FES_MODE	{1}
BPM_DEF	{2:F3}	{3:F3}	{4:F3}	{5:F3}
MET_DEF	{9}	{10}
RESOLUTION	{6}
CLK_DEF	{7}
COMPATIBLE_CODE	MA2
GENERATED_BY	MuConvert v{8}

";

    private Rational __1_384 = new(1, 384);

    /**
     * 把Rational的时间近似到RESOLUTION允许的最接近tick上
     */
    private (int, int) BT(Rational r, int offset = 0) => Utils.BarAndTick(r, RSL, offset);

    // 持续时间/等待时间，使用"总tick数"（可超过1小节），不是小节内tick
    protected int T(Rational r, int offset = 0) => Utils.Tick(r, RSL, offset, r > 0 ? 1 : 0);
    protected int T(int bar, int tick) => bar * RSL + tick;
    protected int T(MA2Line ma2Line) => T(ma2Line.Bar, ma2Line.Tick);

    protected void Warn(string description, Note note)
    {
        alerts.Add(new Alert(Warning, description, (chart, note.Time), null, note.DebuggerDisplay()));
    }
    
    protected virtual MA2Line? AddTap(Tap tap, int bar, int tick)
    {
        var prefix = "NM";
        if (tap.IsBreak && tap.IsEx) prefix = "BX";
        else if (tap.IsBreak) prefix = "BR";
        else if (tap.IsEx) prefix = "EX";
        var name = tap is Star ? "STR" : "TAP";
                
        string extra = "";
        if (tap is Hold hold)
        {
            name = "HLD";
            extra = T(hold.Duration.Bar, -hold.FalseEachIdx).ToString();
        } 
        return new MA2Line(prefix + name, bar, tick, tap.Key - 1, extra);
    }

    private HashSet<string> _broadTap = ["TAP", "HLD", "STR", "BRK", "XTP", "XHO", "BST", "XST"];
    protected bool hasSameTimeTap(MA2Line ma2Line)
    {
        var curT = T(ma2Line);
        for (int i = lines.Count - 1; i >=0 ; i--)
        {
            var l = lines[i];
            if (T(l) < curT) break;
            if (T(l) == curT && l.Key == ma2Line.Key && // 同一时间、同一键位、都是广义tap
                _broadTap.Contains(l.Name[^3..]) && _broadTap.Contains(ma2Line.Name[^3..])) return true;
        }
        return false;
    }

    protected virtual List<MA2Line> AddSlide(Slide slide, int bar, int tick)
    {
        List<MA2Line> result = [];
        if (slide.OwnHead != null)
        {
            var headTap = AddTap(slide.OwnHead, bar, tick);
            if (headTap != null)
            {
                if (hasSameTimeTap(headTap)) Warn(Locale.SimultaneousSlideHead, slide);
                else result.Add(headTap);
            }
        }
        
        // 首先很重要的一点是，详见 https://github.com/Neskol/MaiLib/issues/46#issuecomment-3301893924 ，
        // 官机现在对于多段星星，是会无视掉每一段分别指定的时长，把总时长加和然后全程匀速处理的。
        // 至少在我上述测试的版本是这样；但为了防止万一我测试错了、或者将来相关的行为改变，这里还是尊重chart原始记法、分两类处理。
        var totalLen = T(slide.Duration.Bar);
        
        # region 把时长平均分配给所有没有显式写出时长的段
        List<int?> segmentValue = [];
        var unassignedValue = totalLen;
        var unassignedCount = 0;
        for (int i = 0; i < slide.segments.Count - 1; i++)
        {
            var seg = slide.segments[i];
            if (seg.Duration != null)
            {
                var t = T(seg.Duration.Bar);
                segmentValue.Add(t);
                unassignedValue -= t;
            }
            else
            {
                segmentValue.Add(null);
                unassignedCount++;
            }
        }
        unassignedCount++; // 对应于最后一段
        var toAssignValue = unassignedValue / unassignedCount; // 未分配的时间分配给所有未分配段，每段分配到的量
        # endregion
        
        int segIdx;
        for (segIdx = 0; segIdx < slide.segments.Count; segIdx++)
        {
            var seg = slide.segments[segIdx];
            var len = segIdx == slide.segments.Count - 1 ? 
                totalLen : // 对于最后一段，剩的时间全给它。以保证总长是正确的。
                segmentValue[segIdx] ?? toAssignValue; // 除此之外，则是优先使用显式分配的时间、没有则使用平均时间
            totalLen -= len;
            int waitTime = 0;
            
            var prefix = "NM";
            if (segIdx == 0)
            {
                if (slide.IsBreak) prefix = "BR";
                waitTime = T(slide.WaitTime.Bar, -slide.FalseEachIdx);
            }
            else prefix = "CN";

            var name = seg.Type.ToString();
            
            result.Add(new MA2Line(prefix + name, bar, tick, seg.StartKey - 1,
                string.Join("\t", [waitTime, len, seg.EndKey - 1])));
            tick += waitTime + len;
            while (tick >= RSL) { tick -= RSL; bar++; }
        }

        if (slide.IsEx) Warn(Locale.ExSlideIn105, slide);
        return result;
    }

    protected virtual MA2Line? AddTouch(Touch touch, int bar, int tick)
    {
        const string prefix = "NM"; // touch目前只有normal的
        var name = "TTP";
        List<string> extras = [];
        if (touch is TouchHold th)
        {
            name = "THO";
            extras.Add(T(th.Duration.Bar, -th.FalseEachIdx).ToString());
        }

        var area = touch.TouchArea[0];
        var key = area != 'C' ? touch.Key - 1 : 0; // 目前，官机还不支持C1和C2分别写touch
        extras.Add(area.ToString());
        extras.Add(touch.IsFirework ? "1" : "0");
        extras.Add(touch.TouchSize);
        
        if (touch.IsBreak || touch.IsEx) Warn(Locale.SpecialTouchIn105, touch);
        return new MA2Line(prefix + name, bar, tick, key, string.Join("\t", extras));
    }

    // 生成文件头
    protected void GenerateFileHead(StringBuilder result)
    {
        var bpmStatistics = chart.BpmList.BPM_DEF();
        var meter = chart.MetList.FirstOrDefault(m => m.Time == 0);
        string head = string.Format(CultureInfo.InvariantCulture, headTemplate, 
            $"{MA2Version / 100}.{MA2Version % 100:D2}.00", IsUtage?1:0, 
            bpmStatistics.Item1, bpmStatistics.Item2,  bpmStatistics.Item3, bpmStatistics.Item4,
            RSL, chart.ExplicitClocks == null ? RSL/4 * chart.ClockCount : 0, Utils.AppVersion,
            meter?.Denominator ?? 4, meter?.Numerator ?? 4);
        result.Append(head);
    }

    // 生成BPM段
    protected void GenerateBPM(StringBuilder result)
    {
        foreach (var bpm in chart.BpmList)
        {
            var (bar, tick) = BT(bpm.Time);
            result.AppendLine(FormattableString.Invariant($"BPM\t{bar}\t{tick}\t{bpm.Bpm:F3}"));
        }
        if (chart.MetList.Count == 0) result.AppendLine($"MET\t0\t0\t4\t{chart.ClockCount}");
        foreach (var met in chart.MetList)
        {
            var (bar, tick) = BT(met.Time);
            result.AppendLine($"MET\t{bar}\t{tick}\t{met.Denominator}\t{met.Numerator}");
        }
        if (chart.ExplicitClocks != null)
            foreach (var clock in chart.ExplicitClocks)
            {
                var (bar, tick) = BT(clock);
                result.AppendLine($"CLK\t{bar}\t{tick}");
            }
        result.AppendLine();
    }

    // 生成主体音符段
    protected void GenerateNotes(StringBuilder result)
    {
        // 由于fes星星涉及一个重排序的问题，同时也为了后面统计方便，我们先调用GenerateMA2Lines、把音符转为适合直接写入的表示并放进lines数组中，最后再一块写入StringBuilder。
        for (int noteIdx = 0; noteIdx < chart.Notes.Count; noteIdx++)
        {
            var note = chart.Notes[noteIdx];
            if (noteIdx > 0)
            {
                var distToPrev = note.Time - chart.Notes[noteIdx - 1].Time;
                if (distToPrev > 0 && distToPrev < __1_384) Warn(Locale.NoteTooNear, note);
            }
            
            var (bar, tick) = BT(note.Time, note.FalseEachIdx);
            if (note is Tap tap)
            {
                var l = AddTap(tap, bar, tick);
                if (l != null) lines.Add(l);
            }
            else if (note is Touch touch)
            {
                var l = AddTouch(touch, bar, tick);
                if (l != null) lines.Add(l);
            }
            else if (note is Slide slide)
            {
                var ls = AddSlide(slide, bar, tick);
                foreach (var l in ls) lines.Add(l);
            }
        }
        
        lines = lines.OrderBy(x => x.Bar * RSL + x.Tick).ToList();
        foreach (var l in lines) result.AppendLine(l.ToString());
        result.AppendLine();
    }

    protected void GenerateStatistics(StringBuilder result, Statistics stats)
    {
        // 首先，把MA2中不合规的音符进行转写
        foreach (var (k, v) in statsRewrite())
        {
            if (!stats.Data.ContainsKey(k)) continue;
            stats.Data[v] = stats.Data.GetValueOrDefault(v) + stats.Data.GetValueOrDefault(k);
            stats.Data.Remove(k);
        }
        
        // 统计段
        foreach (var (k, v) in statsNameConversion())
        {
            result.AppendLine($"T_REC_{k}\t{stats.Data.GetValueOrDefault(v)}");
        }
        var totalNum = stats.Total;
        result.AppendLine($"T_REC_ALL\t{totalNum}");

        var statsScoring = stats.ByScoring;
        result.AppendLine($"T_NUM_TAP\t{statsScoring["TAP"] + statsScoring["TOUCH"]}");
        result.AppendLine($"T_NUM_BRK\t{statsScoring["BREAK"]}");
        result.AppendLine($"T_NUM_HLD\t{statsScoring["HOLD"]}");
        result.AppendLine($"T_NUM_SLD\t{statsScoring["SLIDE"]}");
        result.AppendLine($"T_NUM_ALL\t{totalNum}");

        var statsNoteType = stats.ByNoteType;
        var stats_judge = new Dictionary<string, int>
        {
            ["TAP"] = statsNoteType["TAP"] + statsNoteType["STR"] + statsNoteType["TTP"],
            ["HLD"] = stats.T_JUDGE_HLD,
            ["SLD"] = statsNoteType["SLD"],
        };
        foreach (var (k, v) in stats_judge)
        {
            result.AppendLine($"T_JUDGE_{k}\t{v}");
        }
        result.AppendLine($"T_JUDGE_ALL\t{stats_judge.Sum(x=>x.Value)}");
        
        result.AppendLine($"TTM_EACHPAIRS\t{stats.TTM_EACHPAIRS}");
        
        result.AppendLine($"TTM_SCR_TAP\t{(statsScoring["TAP"] + statsScoring["TOUCH"]) * 500}");
        result.AppendLine($"TTM_SCR_BRK\t{statsScoring["BREAK"] * 2600}");
        result.AppendLine($"TTM_SCR_HLD\t{statsScoring["HOLD"] * 1000}");
        result.AppendLine($"TTM_SCR_SLD\t{statsScoring["SLIDE"] * 1500}");
        var theoryScore = stats.OldScore;
        result.AppendLine($"TTM_SCR_ALL\t{theoryScore}");
        
        var score_sss = stats.WeightedNoteCount * 500; // 旧框扣除额外分
        result.AppendLine(FormattableString.Invariant($"TTM_SCR_S\t{Math.Ceiling(score_sss * 0.97 / 50) * 50}"));
        result.AppendLine($"TTM_SCR_SS\t{score_sss}");
        result.AppendLine($"TTM_RAT_ACV\t{(long)theoryScore * 10000 / score_sss }"); // 用long避免溢出
        result.AppendLine();
    }
    
    public (string, List<Alert>) Generate(MaiChart _chart)
    {
        if (chart != null) throw new Exception(Locale.InstanceMultipleUsage);
        chart = _chart;
        if (chart.Notes.Count == 0)
        {
            alerts.Add(new Alert(Error, Locale.NoNotesInChart));
            throw new ConversionException(alerts);
        }
        chart.Sort();
        StringBuilder result = new StringBuilder();
        
        GenerateFileHead(result);
        GenerateBPM(result);
        GenerateNotes(result);
        GenerateStatistics(result, chart.Statistics);
        
        return (result.ToString(), alerts);
    }

    protected virtual Dictionary<string, string> statsRewrite() => new()
    {
        ["BRTTP"] = "NMTTP", ["EXTTP"] = "NMTTP", ["BXTTP"] = "NMTTP",
        ["BRTHO"] = "NMTHO", ["EXTHO"] = "NMTHO", ["BXTHO"] = "NMTHO",
        ["EXSLD"] = "NMSLD", ["BXSLD"] = "BRSLD",
    };

    protected virtual Dictionary<string, string> statsNameConversion() => new()
    {
        ["TAP"] = "NMTAP", ["BRK"] = "BRTAP", ["XTP"] = "EXTAP", ["BXX"] = "BXTAP",
        ["HLD"] = "NMHLD", ["XHO"] = "EXHLD", ["BHO"] = "BRHLD", ["BXH"] = "BXHLD",
        ["STR"] = "NMSTR", ["BST"] = "BRSTR", ["XST"] = "EXSTR", ["XBS"] = "BXSTR",
        ["TTP"] = "NMTTP", ["THO"] = "NMTHO", 
        ["SLD"] = "NMSLD", ["BSL"] = "BRSLD",
    };
}
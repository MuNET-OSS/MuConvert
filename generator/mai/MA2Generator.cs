using System.Globalization;
using System.Text;
using MuConvert.generator;
using MuConvert.utils;
using Rationals;
using static MuConvert.utils.Alert.LEVEL;

namespace MuConvert.mai;

public class MA2Generator : IGenerator<MaiChart>
{
    protected record MA2Line(string Name, int Tick, int Key, int? Len = null, int? WaitTime = null, int? EndKey = null, string Extra = "", MA2Line? Previous = null)
    {
        public string ToString(int RSL)
        {
            var (b, t) = (Tick / RSL, Tick % RSL);
            var res = $"{Name}\t{b}\t{t}\t{Key}";
            if (WaitTime != null) res += $"\t{WaitTime}";
            if (Len != null) res += $"\t{Len}";
            if (EndKey != null) res += $"\t{EndKey}";
            if (!string.IsNullOrEmpty(Extra)) res += "\t" + Extra;
            return res;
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
MET_DEF	4	4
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

        int? len = null;
        if (tap is Hold hold)
        {
            name = "HLD";
            len = T(hold.Duration.Bar, -hold.FalseEachIdx);
        } 
        return new MA2Line(prefix + name, T(bar, tick), tap.Key - 1, len);
    }

    private HashSet<string> _broadTap = ["TAP", "HLD", "STR", "BRK", "XTP", "XHO", "BST", "XST"];
    protected bool hasSameTimeTap(MA2Line ma2Line)
    {
        var curT = ma2Line.Tick;
        for (int i = lines.Count - 1; i >=0 ; i--)
        {
            var l = lines[i];
            if (l.Tick < curT) break;
            if (l.Tick == curT && l.Key == ma2Line.Key && // 同一时间、同一键位、都是广义tap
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
        
        int totalTick = bar * RSL + tick;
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
            result.Add(new MA2Line(prefix + name, totalTick, seg.StartKey - 1, len, waitTime, 
                seg.EndKey - 1, Previous: result.Count > 0 ? result.Last() : null));
            totalTick += waitTime + len;
        }

        if (slide.IsEx) Warn(Locale.ExSlideIn105, slide);
        return result;
    }

    protected virtual MA2Line? AddTouch(Touch touch, int bar, int tick)
    {
        const string prefix = "NM"; // touch目前只有normal的
        var name = "TTP";
        List<string> extras = [];
        int? len = null;
        if (touch is TouchHold th)
        {
            name = "THO";
            len = T(th.Duration.Bar, -th.FalseEachIdx);
        }

        var area = touch.TouchArea[0];
        var key = area != 'C' ? touch.Key - 1 : 0; // 目前，官机还不支持C1和C2分别写touch
        extras.Add(area.ToString());
        extras.Add(touch.IsFirework ? "1" : "0");
        extras.Add(touch.TouchSize);
        
        if (touch.IsBreak || touch.IsEx) Warn(Locale.SpecialTouchIn105, touch);
        return new MA2Line(prefix + name, T(bar, tick), key, len, Extra: string.Join("\t", extras));
    }

    // 生成文件头
    protected void GenerateFileHead(StringBuilder result)
    {
        var bpmStatistics = chart.BpmList.BPM_DEF();
        string head = string.Format(CultureInfo.InvariantCulture, headTemplate, 
            $"{MA2Version / 100}.{MA2Version % 100:D2}.00", IsUtage?1:0, 
            bpmStatistics.Item1, bpmStatistics.Item2,  bpmStatistics.Item3, bpmStatistics.Item4,
            RSL, RSL/4 * chart.ClockCount, Utils.AppVersion);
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
        result.AppendLine($"MET\t0\t0\t4\t{chart.ClockCount}");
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
        
        lines = lines.OrderBy(x => x.Tick).ToList();
        SolveAmbiguousCNSlideConnection();
        foreach (var l in lines) result.AppendLine(l.ToString(RSL));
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

    /**
     * 修复“在同一时刻、同一位置有两段星星结束，导致后续的CN星星，该连接在哪一段上出现歧义的情况”。
     * 测试样例详见 tests/mai/testset/片段/多段星星CN连接的歧义.yaml；以及PR #8中的图片展示。
     */
    protected virtual void SolveAmbiguousCNSlideConnection()
    {
        var claimedBy = new MA2Line?[lines.Count]; // 对每个CN段，记录“它已被谁认领走了”的数组。一开始默认初始化为全null，也就是无人认领
        List<(MA2Line, MA2Line)> connectionErrors = []; // 记录哪些地方发生了认领错误
        
        // 模拟HDD的规则，让每段星星段，认领自己的下一段。
        // 我知道这里的逻辑大概有比两重循环更好的写法，但一方面，根据对HDD源码的反编译，HDD实现的就是两重循环逻辑，我们这里试图尽量模拟HDD官方的行为；另一方面，鉴于lines已经按Tick排过序了，而我们在内层循环里有着早停机制、发现大于endTick的直接continue，所以平均每次外层循环调用外层循环的次数是相当少的，因此整个代码的复杂度还是 O(n)，不是n^2。
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!SlideTypeTool.IsSlide(line.Name[2..5])) continue;
            var endTick = line.Tick + line.WaitTime!.Value + line.Len!.Value;
            for (int j = i + 1; j < lines.Count; j++)
            {
                var line2 = lines[j];
                if (line2.Tick > endTick) break;
                if (SlideTypeTool.IsSlide(line2.Name[2..5]) && line2.Name[..2] == "CN" && 
                    line2.Tick == endTick && line2.Key == line.EndKey && claimedBy[j] == null)
                { // 根据规则，此CN段应该被认领。
                    claimedBy[j] = line;
                    // 实时检查是否已发生认领错误，是的话实时记录。避免后面第二步需要完整遍历一次lines和flags数组。
                    if (line2.Previous != line) connectionErrors.Add((line2, line)); // 发现了认领错误，记录之
                    break;
                }
            }
        }
        
        // 回顾上述认领结果，对于发生认领错误的地方，进行星星顺序的调整。
        foreach (var (errorLine, errorPrevious) in connectionErrors)
        {
            // 说明找到了，那么应该进行的是，把correctPrevious行，以及递归查找correctPrevious行的所有Previous链，都移动到errorPrevious行的前面。
            // 这里注意，在移动“correctPrevious行的Previous链上元素”时，应当依次前移、仍然保证链的前后位置关系（间距不重要）；
            // 上述递归的前移仅在必要（先前执行的行动破坏了Previous链关系、导致某个元素被移动到了它的Previous的前面）时才执行，且只能向前移动，不能向后移动。
            var rearLine = indexOf(errorPrevious);
            var toMoveLine = indexOf(errorLine.Previous);
            while (toMoveLine != -1)
            {
                if (toMoveLine > rearLine) // toMoveLine 在 rearLine 的后面了
                { // 需要进行移动
                    // 把 toMoveLine 移动到 rearLine 的前一行
                    var item = lines[toMoveLine];
                    lines.RemoveAt(toMoveLine);
                    lines.Insert(rearLine, item); // toMoveIdx > rearIdx，Remove 不影响 rearIdx
                    toMoveLine = rearLine; // 更新为新的下标
                }
                else break; // 如果在某个环节已经有序了，那么更前面的子链也必定有序，不必再做尝试了（因为每次尝试其实都是 O(n) 的复杂度，开销还是有点大的）
                rearLine = toMoveLine;
                toMoveLine = indexOf(lines[rearLine].Previous);
            }
        }

        int indexOf(MA2Line? line) => line != null ? lines.FindIndex(x => ReferenceEquals(x, line)) : -1;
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
using System.Globalization;
using System.Text;
using MuConvert.generator;
using MuConvert.utils;
using Rationals;
using static MuConvert.utils.Alert.LEVEL;

namespace MuConvert.mai;

public class MA2Generator : IGenerator<MaiChart>
{
    protected record MA2Line(string Name, int Tick, int Key, int? Len = null, int? WaitTime = null, int? EndKey = null, string Extra = "")
    {
        public MA2Line? Previous;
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

    /**
     * 判断星星是否被HDD支持。比如1-2这种，也许在第三方制谱器中可以用，但HDD中是显示不出来的，甚至有的还会造成游戏崩溃。
     */
    protected static bool IsSupportedSlide(SlideType type, int startKey, int endKey)
    {
        var distance = (endKey - startKey + 8) % 8;
        if (type is SlideType.SXR or SlideType.SCR or SlideType.SUR or SlideType.SLR or SlideType.SSR)
            distance = (8 - distance) % 8;
        return type switch
        {
            SlideType.SI_ => distance is >= 2 and <= 6,
            SlideType.SV_ => distance is not (0 or 4),
            SlideType.SSL or SlideType.SSR => distance == 4,
            SlideType.SLL or SlideType.SLR => distance is >= 1 and <= 4,
            SlideType.SF_ => distance is >= 3 and <= 5,
            SlideType.SCL or SlideType.SCR or SlideType.SUL or SlideType.SUR or SlideType.SXL or SlideType.SXR => true,
            _ => false,
        };
    }

    protected void WarnIfUnsupportedSlide(Slide slide, SlideSegment seg)
    {
        if (IsSupportedSlide(seg.Type, seg.StartKey, seg.EndKey)) return;
        var notation = $"{seg.StartKey}{seg.Type.ToSimai(seg.StartKey)}{seg.EndKey}";
        var description = seg.Type switch
        {
            SlideType.SI_ => string.Format(Locale.InvalidStraightSlideInMA2, notation),
            SlideType.SV_ => string.Format(Locale.InvalidVSlideInMA2, notation),
            SlideType.SSL or SlideType.SSR or SlideType.SF_ => string.Format(Locale.InvalidThunderSlideInMA2, notation),
            SlideType.SLL or SlideType.SLR => string.Format(Locale.InvalidLSlideInMA2, notation),
            _ => throw Utils.Fail(),
        };
        Warn(description, slide);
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
            WarnIfUnsupportedSlide(slide, seg);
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
            var ma2Line = new MA2Line(prefix + name, totalTick, seg.StartKey - 1, len, waitTime, seg.EndKey - 1);
            if (segIdx > 0) ma2Line.Previous = result.Last();
            result.Add(ma2Line);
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
        foreach (var met in chart.MetList)
        {
            var (bar, tick) = BT(met.Time);
            result.AppendLine($"MET\t{bar}\t{tick}\t{met.Denominator}\t{met.Numerator}");
        }
        if (chart.MetList.Count == 0) result.AppendLine($"MET\t0\t0\t4\t{chart.ClockCount}"); // 如果MetList为空（比如SimaiParser转出的谱面），则基于ClockCount构造一个全局的MET语句出来，不能没有MET语句。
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
        var claimedBy = new Dictionary<MA2Line, MA2Line>(ReferenceEqualityComparer.Instance); // 对每个CN段，记录“它已被谁认领走了”的字典
        
        // 模拟HDD的规则，让每段星星段，认领自己的下一段。
        // 我知道这里的逻辑大概有比两重循环更好的写法，但一方面，根据对HDD源码的反编译，HDD实现的就是两重循环逻辑，我们这里试图尽量模拟HDD官方的行为；另一方面，鉴于lines已经按Tick排过序了，而我们在内层循环里有着早停机制、发现大于endTick的直接continue，所以平均每次外层循环调用外层循环的次数是相当少的，因此整个代码的复杂度还是 O(n)，不是n^2。
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!SlideTypeTool.IsSlide(line.Name[2..5])) continue;
            var endTick = line.Tick + line.WaitTime!.Value + line.Len!.Value;
            
            // 当运行到第i个、尝试为lines[i]寻找后继时，我们整个循环所隐含的假设就是，i需要已经被它的Previous（如有）正确的认领了。只有这样才能保证下面的逻辑是完善的。
            // 因此我们这里要断言一下这件事。
#pragma warning disable CS8620
            if (!ReferenceEquals(line.Previous, claimedBy.GetValueOrDefault(line, null)))
#pragma warning restore CS8620
            {
                // 一般来讲，这意味着失败，除了一个特例：line.Previous，可能由于在下方的“自身没有后继、错误认领”的处理分支中被后移了，导致line没有认领到。
                if (line.Previous != null && !claimedBy.ContainsKey(line))
                {
                    var m = lines.FindIndex(x => ReferenceEquals(x, line.Previous));
                    // 此时，应该把i后移到m后面。
                    // 只移这一个就可以，不需要考虑同时刻的其他段，因为下面考虑同时刻的其他段是在防止“我被移走后，我的Previous认领了其他同时刻的未被移走的段”。
                    // 而在我们现在的情况里，i的Previous就是m，且m>i，我就是为了让m能连接到我才选择后移的。所以不存在这样的情况。
                    if (m > i)
                    {
                        _moveLines([i], m + 1);
                        i--;  // 本轮的lines[i]被后移走了，还未处理的lines[i+1]变成i了。所以要i--和循环结束时的i++抵消
                        continue;
                    }
                }
                throw Utils.Fail("SolveAmbiguousCNSlideConnection"); // 除去上述特例的特殊处理外，都是失败
            }
            
            for (int j = i + 1; j < lines.Count; j++)
            {
                var line2 = lines[j];
                if (line2.Tick > endTick) break;
                if (SlideTypeTool.IsSlide(line2.Name[2..5]) && line2.Name[..2] == "CN" && 
                    line2.Tick == endTick && line2.Key == line.EndKey && !claimedBy.ContainsKey(line2))
                { // 根据规则，此CN段应该被认领。
                    if (ReferenceEquals(line2.Previous, line)) claimedBy[line2] = line; // 认领正确，line2的前段正是line，正常认领即可
                    else
                    { // 否则，说明发生了认领错误。
                        // 认领错误只可能是提早认领，不可能是延后认领，所以真正的后段肯定在后面，故继续往后寻找
                        int k;
                        for (k = j + 1; k < lines.Count; k++)
                        {
                            if (ReferenceEquals(lines[k].Previous, line)) break;
                        }
                        if (k >= lines.Count) k = -1; // 直到最后都没找到，说明lines[i]根本没有后段，此时k记为-1。

                        if (k != -1)
                        { // 如果找到了那个k，那就直接把k提到j的前面，然后让i认领k
                            var line3 = lines[k];
                            lines.RemoveAt(k);
                            lines.Insert(j, line3);
                            Utils.Assert(!claimedBy.ContainsKey(line3)); // 断言一下lines[k]应该还没被认领
                            claimedBy[line3] = line;
                        }
                        else
                        { // 但如果i根本不该有后继，此时事情就要麻烦一点了。
                            // 基本的思路是把i延后到j.Previous的后面，这样i就认领不到j了。
                            
                            // 首先，查找j.Previous的位置，记作m。
                            int m;
                            for (m = j - 1; m > i; m--)
                            {
                                if (ReferenceEquals(line2.Previous, lines[m])) break;
                            }
                            Utils.Assert(m > i && m < j);
                            
                            // 接下来，把i移动到m的后面
                            List<int> toMove = [i];
                            if (claimedBy.ContainsKey(line))
                            {
                                // 但在i本身也是某个更早的段（记为s）的后继的情况下，这样操作可能导致改变s认领i的关系，也就是让s错误认领到位于i到m之间的某个别人l身上。
                                // 注意到如果上面的情况发生，一定是因为l的起始点和i相同，且位置在i和m之间。
                                // 所以解决方案是，把i到m之间所有和i具有相同起始点的段，一起推到m后面去。
                                for (int l = i + 1; l < m; l++)
                                {
                                    var line4 = lines[l];
                                    if (SlideTypeTool.IsSlide(line4.Name[2..5]) && line4.Name[..2] == "CN" && 
                                        line4.Tick == line.Tick && line4.Key == line.Key) toMove.Add(l);
                                }
                            }
                            _moveLines(toMove, m + 1);
                            
                            i--; // 本轮的lines[i]被后移走了，还未处理的lines[i+1]变成i了。所以要i--和循环结束时的i++抵消
                        }
                    }
                    // 以上逻辑足以保证，凡是发生了（写入了claimedBy字典中）的认领，都一定是正确的认领，不正确的认领根本不会发生
                    break;
                }
            }
        }
    }

    // 注意，此函数要求传入的toMove列表，必须是有序的，且均小于aim。仅限本类内部使用，不是通用方法逻辑没做通用适配。
    private void _moveLines(List<int> toMove, int aim)
    {
        List<MA2Line> toAdd = [];
        foreach (var idx in toMove.Reverse<int>())
        { // 倒序移除，不然正序移除后后面元素下标就变了
            toAdd.Add(lines[idx]);
            lines.RemoveAt(idx);
        }
        lines.InsertRange(aim - toMove.Count, toAdd.Reverse<MA2Line>());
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
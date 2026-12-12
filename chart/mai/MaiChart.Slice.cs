using MuConvert.chart;
using Rationals;

namespace MuConvert.mai;

public partial class MaiChart
{
    internal bool HasUnsupportedSliceMetadata { get; set; }

    /// <summary>
    /// 复制 [start, end) 内开始的音符，并将 start 平移到 leadIn。
    /// 参数以小节为单位，前导留白使用切点的 BPM，切点不可穿过持续音符。
    /// 不支持伪双押延迟，因为它的有效时间取决于输出分辨率。
    /// </summary>
    public MaiChart Slice(Rational start, Rational end, Rational? leadIn = null)
    {
        var lead = leadIn ?? 0;
        if (start < 0)
            throw new ArgumentOutOfRangeException(nameof(start), start, "起点不能为负数。");
        if (end <= start)
            throw new ArgumentOutOfRangeException(nameof(end), end, "终点必须大于起点。");
        if (lead < 0)
            throw new ArgumentOutOfRangeException(nameof(leadIn), lead, "前导留白不能为负数。");
        if (HasUnsupportedSliceMetadata || SflList.Count > 0)
            throw new InvalidDataException("当前谱面的特殊模式或时间指令无法在切片中保留。");
        if (BpmList.Count == 0 || BpmList[0].Time != 0 || BpmList.Any(b => b.Bpm <= 0) ||
            BpmList.Zip(BpmList.Skip(1)).Any(p => p.First.Time >= p.Second.Time))
            throw new InvalidDataException("切片需要从零开始、严格递增的有效 BPM 时间轴。");

        if (Notes.Any(n => n.FalseEachIdx != 0 || n is Slide { OwnHead.FalseEachIdx: not 0 }))
            throw new InvalidDataException("切片不支持伪双押延迟；其有效时间取决于输出分辨率。");

        var offset = lead - start;
        var slice = new MaiChart { DefaultTouchSize = DefaultTouchSize, ClockCount = ClockCount };
        slice.BpmList.Add(BpmList.Last(b => b.Time <= start) with { Time = 0 });
        slice.BpmList.AddRange(BpmList.Where(b => b.Time > start && b.Time < end)
            .Select(b => b with { Time = b.Time + offset }));
        if (MetList.Count > 0)
        {
            var meter = MetList.OrderBy(m => m.Time).ToArray();
            slice.MetList.Add((meter.LastOrDefault(m => m.Time <= start) ?? new MET(0, 4, 4)) with { Time = 0 });
            slice.MetList.AddRange(meter.Where(m => m.Time > start && m.Time < end)
                .Select(m => m with { Time = m.Time + offset }));
        }
        if (ExplicitClocks != null)
        {
            // 显式 CLK 模式即使当前区间没有提示音，也不会退回隐式倒数。
            slice.ClockCount = 0;
            slice.ExplicitClocks = ExplicitClocks.Where(t => t >= start && t < end).Select(t => t + offset).ToList();
        }

        var selected = new Dictionary<Note, Note>(ReferenceEqualityComparer.Instance);
        foreach (var source in Notes)
        {
            if ((source.Time < start && source.EndTime > start) ||
                (source.Time < end && source.EndTime > end))
                throw new InvalidDataException("切点穿过了持续音符，不能截断 HOLD 或滑星。");
            if (source.Time >= start && source.Time < end)
            {
                var copy = CloneNote(source);
                selected.Add(source, copy);
                slice.Notes.Add(copy);
            }
        }
        if (slice.Notes.Count == 0) throw new InvalidDataException("该区间没有音符。");
        foreach (var (source, copy) in selected)
        {
            if (source is not Slide slide) continue;
            var target = (Slide)copy;
            if (slide.SharedHeadWith is { } owner)
            {
                if (!selected.TryGetValue(owner, out var head) || head is not Slide paired || owner.Time != slide.Time)
                    throw new InvalidDataException("切片未能保留同头滑星关系。");
                target.SharedHeadWith = paired;
            }
        }
        slice.Sort();
        return slice;

        Note CloneNote(Note note)
        {
            if (note.Children.Count != (note is Slide { OwnHead: not null } ? 1 : 0))
                throw new InvalidDataException("当前音符有无法复制的子音符。");
            var time = note.Time + offset;
            Note copy = note switch
            {
                Hold h => new Hold(slice, time) { Key = h.Key },
                Star s => new Star(slice, time) { Key = s.Key },
                Tap t => new Tap(slice, time) { Key = t.Key },
                TouchHold t => new TouchHold(slice, time) { TouchArea = t.TouchArea, TouchSize = t.TouchSize, IsFirework = t.IsFirework },
                Touch t => new Touch(slice, time) { TouchArea = t.TouchArea, TouchSize = t.TouchSize, IsFirework = t.IsFirework },
                Slide s => CloneSlide(s),
                _ => throw new InvalidDataException("无法复制此音符类型。"),
            };
            copy.IsBreak = note.IsBreak;
            copy.IsEx = note.IsEx;
            copy.FalseEachIdx = note.FalseEachIdx;
            if (note is Hold or TouchHold) copy.Duration.Bar = note.Duration.Bar;
            return copy;
        }

        Slide CloneSlide(Slide slide)
        {
            if (slide.segments.Count == 0) throw new InvalidDataException("滑星缺少路径。");
            var copy = new Slide(slice, slide.Time + offset);
            if (slide.OwnHead is { } head)
            {
                if (head.Time != slide.Time || head is Hold || slide.SharedHeadWith != null)
                    throw new InvalidDataException("无法保留此滑星的星头。");
                copy.OwnHead = (Tap)CloneNote(head);
            }
            else if (slide.SharedHeadWith == null) copy.Key = slide.Key;
            copy.WaitTime.Bar = slide.WaitTime.Bar;
            foreach (var seg in slide.segments)
                copy.segments.Add(new SlideSegment(copy)
                {
                    Type = seg.Type, EndKey = seg.EndKey,
                    Duration = seg.Duration == null ? null : new Duration(copy) { Bar = seg.Duration.Bar },
                });
            return copy;
        }
    }
}

global using SFL = (Rationals.Rational Time, Rationals.Rational Duration, decimal Multiplier);
using Force.DeepCloner;
using MuConvert.utils;
using Rationals;

namespace MuConvert.chart;

// 这个接口其实没什么实际作用，因为绝大多数情况下用的都是具体的Chart或下面的带泛型的BaseChart。
// 只有极个别的情况：不依赖Notes等BaseChart内部的属性，只是希望有个类名表示Chart；而且不希望用泛型（写起来太复杂/构造函数无法使用泛型等情况），才会改为使用IBaseChart。
// 这个接口应尽量保持简洁、尽量不声明东西，声明都放在抽象类BaseChart里面去。
public interface IBaseChart
{
    // 如上所说这个接口应尽量保持简洁。但为什么要在这放这样一个声明呢，因为Alert的二号构造函数内需要用到ToSecond方法，而构造函数是不允许泛型的、只能使用IBaseChart。所以只好把ToSecond的声明加到接口里。
    public Rational ToSecond(Rational barTime);
}

/**
 * 所有的谱面均应该继承自此类。
 * 此类中提供了Notes列表，作为存储音符的核心列表；存储的音符类型是特定于谱面的（继承时传入泛型）
 * 此外，应当重写以下四个抽象的getter。
 */
public abstract class BaseChart<TNote>: IBaseChart where TNote: BaseNote
{
    /**
     * 所有音符构成的列表
     */
    public List<TNote> Notes = [];
    
    /**
     * 所有BPM构成的列表
     */
    public BPMList BpmList = [];
    
    /**
     * 所有拍号声明构成的列表。
     *
     * 已知该内容，目前在游戏内暂无实质性的效果。maimai中无任何效果，chunithm则会把这个作为显示小节和拍子参考线时候额依据、但也仅影响显示效果，对游戏本身无影响。
     */
    public List<MET> MetList = [];
    
    /**
     * 所有变速声明构成的列表。
     *
     * maimai不会用到，ongeki和chunithm才会用到。
     */
    public virtual List<SFL> SflList { get; set; } = [];
    
    /**
     * 谱面开头的“哒哒哒哒”声音的个数。
     *
     * 具体而言，有两种指定方式：
     * 1. 直接设置本属性。则会利用游戏内部自带的CLK_DEF机制，会按每拍一次的频率生成指定个数的"哒"声。
     * 2. 设置ExplicitClocks属性。这个直接对应于谱面中的CLK语句，有几行就是几声。
     */
    public int ClockCount
    {
        get => ExplicitClocks?.Count ?? field;
        set
        {
            field = value;
            ExplicitClocks = null;
        }
    } = 4;
    
    /**
     * 这是MA2/OGKR语句中，通过CLK指令所显式指定的哒哒哒哒的时刻。
     * 除去极个别官谱外，一般来说极少会用到。详见ClockCount属性上的注释。
     */
    public List<Rational>? ExplicitClocks;
    
    /**
     * 根据BPMList中的声明，将小节时间转换为秒。
     */
    public Rational ToSecond(Rational barTime) => BpmList.ToSecond(barTime);
    
    /**
     * 谱面开头的BPM
     */
    public virtual decimal StartBpm {
        get
        {
            Utils.Assert(BpmList[0].Time == 0, "BPM列表的开头必须为0时刻");
            return BpmList[0].Bpm;
        }
    }
    
    /**
     * 获得谱面开始的时刻（即谱面中第一个音符的开始时刻）。单位为秒（注意单位与Note的Time不同！）
     */
    public virtual decimal StartTime => (decimal)ToSecond(Notes.First().Time);

    /**
     * 获得谱面结束的时刻（即谱面中最后一个音符的完成时刻）。单位为秒（注意单位与Note的EndTime不同！）
     */
    public virtual decimal EndTime => (decimal)ToSecond(Notes.Max(x=>x.EndTime));
    
    /**
     * 总音符数量（物量）。
     *
     * 注：具体实现很可能会需要重写此方法，因为对绝大多数的游戏，“物量”都不是简单的等于Note数量的加和的，很可能会和判定等有关
     */
    public virtual int TotalNotes => Notes.Count;

    // 内部使用，供子类重写，实现比只用Time更复杂的排序逻辑
    protected virtual IEnumerable<TNote> SortNotes()
    {
        return Notes.OrderBy(n => n.Time); // 默认按照Time排序，子类可以重写此方法实现更复杂的排序逻辑
    }
    
    public virtual void Sort()
    {
        // 分别把BpmList和Notes，依照Time做稳定排序。排序务必要稳定！
        var sortedBpms = BpmList.OrderBy(b => b.Time).ToList(); // LINQ OrderBy 是稳定排序
        BpmList.Clear();
        BpmList.AddRange(sortedBpms);

        MetList = MetList.OrderBy(x => x.Time).ToList();
        SflList = SflList.OrderBy(x => x.Time).ToList();
        if (ExplicitClocks != null) ExplicitClocks = ExplicitClocks.Order().ToList();
        
        Notes = SortNotes().ToList(); // LINQ OrderBy 是稳定排序
    }
    
    /**
     * 对整首歌曲，应用一个偏移量进行整体平移。
     * <param name="offset">偏移量，正数表示歌曲整体向后，负数表示歌曲整体向前。</param>
     * <param name="bpm">上述偏移量所对应的Bpm。若不传，默认使用歌曲开头的BPM（即chart.StartBpm）。</param>
     */
    public virtual void Shift(Rational offset, decimal? bpm = null)
    {
        bpm ??= StartBpm;
        offset = _calcOffsetForShift(offset, bpm.Value);

        // 对BpmList和MetList的处理：需要确保首项为0
        var shiftedBpms = BpmList.Select(x => x with { Time = x.Time + offset }).ToList();
        BpmList = new BPMList(shiftedBpms.Skip(shiftedBpms.Count(x => x.Time <= 0) - 1) // 至多只保留一个非正项，其他的舍弃。直接Count-1这么写是没有问题的，因为Skip传入-1等价于传入0。
            .WithFirstTimeZero(x => x with { Time = 0 })); // 把第一项（唯一的可能非正项）强制设为0
        var shiftedMets = MetList.Select(x => x with { Time = x.Time + offset }).ToList();
        MetList = shiftedMets.Skip(shiftedMets.Count(x => x.Time <= 0) - 1)
            .WithFirstTimeZero(x => x with { Time = 0 }).ToList();
        
        SflList = _shiftSflRecords(SflList, offset).ToList();
        // 对ExplicitClocks的处理：加上offset后，只保留>=0的项
        if (ExplicitClocks != null) 
            ExplicitClocks = ExplicitClocks.Select(x => x + offset).Where(x => x >= 0).ToList();
        
        // Notes，时间加上offset，但注意需要对children进行递归操作
        HashSet<BaseNote> processed = [];
        Notes = Notes.Where(x => addOffset(x).Time >= 0).ToList();
        
        BaseNote addOffset(BaseNote note)
        {
            if (!processed.Contains(note))
            {
                note.Time += offset;
                processed.Add(note);
                foreach (var child in note.Children) addOffset(child);
            }
            return note;
        }
    }
    
    /**
     * 对谱面进行切片，取出指定时间区间内的谱面片段。
     * 只有完整落在该区间内的音符才会被保留，否则会被删除；此外，时刻恰好 ==end 的非持续性音符也不会保留（相当于左闭右开区间）。
     * 切片后，可使用leadIn参数可选地将切片开头平移到某个时刻。
     * <param name="start">区间开始点。</param>
     * <param name="end">区间结束点。恰好位于该点上的非持续性音符也不会保留。</param>
     * <param name="leadIn">将切片的开头（即start参数对应的时刻），平移到leadIn的位置。若不指定此参数，则不会进行音符时刻的调整，切片中的音符仍然是它在原来谱面中的时刻。</param>
     */
    public virtual BaseChart<TNote> Slice(Rational start, Rational end, Rational? leadIn = null)
    {
        // DeepCloner深拷贝整个对象图：音符、Children及音符间的交叉引用（如ChuNote.TargetNote）都会克隆并保持引用一致性，
        // 因此后续filter和Shift只影响切片，不影响原谱面。
        var copy = this.DeepClone();
        copy.Notes = copy.Notes.Where(n => n.Time >= start && n.Time < end && n.EndTime <= end).ToList();

        // MET是“关键帧形式的量”，即表示从此刻起、后面的拍号都是什么样，直到被下一条MET指令覆盖为止。
        // 因此，应该进行的操作是，start之前仅保留最后一条（区间起点处生效的状态），start~end（含=end）全部保留
        copy.MetList = SliceKeyframeRecords(copy.MetList, m => m.Time, start, end);
        // BPM也是“关键帧形式的量”，但与上不同的是，start之前的也要保留，否则整曲的小节与秒数换算关系会丢失。
        copy.BpmList = new BPMList(SliceKeyframeRecords(copy.BpmList, m => m.Time, 0, end)); // 通过指定start参数为0，来实现任何元素均被保留。
        // SFL自带Duration，类似于持续性音符的感觉了。不同的是，只要持续范围与区间有交就保留，而不是要持续范围全部落在区间里面才保留。
        copy.SflList = copy.SflList.Where(n => n.Time <= end && n.Time + n.Duration >= start).ToList();
        // ExplicitClocks：由于事关clock个数，不能做裁剪。所以决定是，删除所有的ExplicitClocks(通过ClockCount的setter实现)，用数字形式的非具体ClockCount即可。
        copy.ClockCount = copy.ClockCount;

        if (leadIn != null)
        { // 当指定leadIn时，我们认为用户的期望其实是，让leadIn前面的部分全都保持start时刻的BPM；并且也只有这样，才能让下面Shift函数，在0时刻InvarientBar的语义下正确。
            // 因此凡是指定了leadIn的情况，我们还要对BpmList做一下处理，只保留一个time<=start的项，并把这项拉到0。
            var startBpmIdx = copy.BpmList.FindLastIndex(x => x.Time <= start);
            copy.BpmList = new BPMList(copy.BpmList.Skip(startBpmIdx)
                .WithFirstTimeZero(x => x with { Time = 0 }));
            copy.Shift(leadIn.Value - start);
        }
        else copy.Shift(0); // 即便没指定leadIn，也要做一次Shift(0)，以把MET等的首句归零。
        return copy;
    }

    protected static IEnumerable<SFL> _shiftSflRecords(IEnumerable<SFL> records, Rational offset)
    {
        // SFL是持续性区间，所以：
        return records.Select(x => x with { Time = x.Time + offset }) // 平移后：
            .Where(x => x.Time + x.Duration > 0) // 舍弃结束时间<=0的项
            .Select(x => x.Time < 0 ? x with { Time = 0, Duration = x.Duration + x.Time } : x); // 跨过0的项，则截去负时间部分，保持结束时间不变。
    }

    protected static List<T> SliceKeyframeRecords<T>(IEnumerable<T> records, Func<T, Rational> time, Rational start, Rational end)
    {
        var ordered = records.OrderBy(time).ToList();
        return ordered.Where(r => time(r) < start).TakeLast(1)
            .Concat(ordered.Where(r => time(r) >= start && time(r) <= end)).ToList();
    }

    protected Rational _calcOffsetForShift(Rational offset, decimal bpm)
    {
        if (offset < 0)
        { // 向前平移。此时存在的一种极端情况就是指定的区间跨过了多个BPM区间。
            // 传入的bpm参数本质是一种写死的InvariantBar，因此要把它转为可变Bar，才是真正的要去应用的offset。
            offset = -BpmList.ConvertTime(0, -offset, bpm, null);
        }
        else if (offset > 0)
        { // 向后平移。需要把传入的offset的量换算到乐曲开头BPM下，才是真正的量。
            offset = offset * (Rational)StartBpm / (Rational)bpm;
        }
        return offset;
    }
}
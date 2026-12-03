namespace EsportsDirector.Core;

/// <summary>
/// 阶段切换的**淡入淡出**（用户 2026-10-23 需求：约 300ms，按帧步进）。
///
/// <para><b>为什么不是"换一套可视树"</b>：overlay 位图由 <see cref="Output.OverlayRenderer"/> 缓存，
/// 阶段切换**只改每层的合成 alpha**（0 ↔ 1），不重建任何 WPF 可视树、也不让缓存失效 ——
/// 所以切换期间 <c>OverlayRenderer.RenderCount</c> 保持不动（自检里有"重渲染次数 = 0"的断言）。</para>
///
/// <para><b>语义</b>：目标 alpha = <c>layer.Visible &amp;&amp; phase ∈ layer.Phases</c> ? 1 : 0。
/// 每次 <see cref="Advance"/> 按 <c>delta / DurationMilliseconds</c> 把 alpha 往目标推一步；
/// 走完 300ms（60fps 下 18 帧）刚好到 1 / 0。线性插值（不做缓动）是为了让"逐帧 alpha 曲线"
/// 可以被确定性地断言。</para>
///
/// <para><b>线程</b>：只在 UI 线程调用（和 <see cref="Output.OverlayRenderer"/> 一样）。
/// 本类型不碰 WPF，是纯状态机；自检里可以手工按帧步进。</para>
/// </summary>
public sealed class OverlayPhaseTransition
{
    /// <summary>一次完整淡入 / 淡出的时长（毫秒）。</summary>
    public const int DurationMilliseconds = 300;

    /// <summary>60fps 下一帧的毫秒数（自检按它逐帧步进，18 帧走完 300ms）。</summary>
    public const double FrameMilliseconds = 1000.0 / 60.0;

    /// <summary>300ms 在 60fps 下是多少帧（18）。</summary>
    public const int FramesAt60Fps = 18;

    /// <summary>单次 <see cref="Advance"/> 最多前进多少毫秒（避免窗口卡顿后一帧直接跳到终点）。</summary>
    public const double MaxStepMilliseconds = 100;

    /// <summary>alpha 的比较容差（浮点步进不会精确落在 1.0 上）。</summary>
    private const double AlphaEpsilon = 1e-9;

    // 1.0.32：alpha 按**图层稳定 id** 索引（可以有多个同种类的自定义图片层）。
    // _kindIds 只给老的 AlphaFor(kind) 兼容入口用（内置层每种只有一个）。
    private readonly Dictionary<string, double> _alpha = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<OverlayLayerKind, string> _kindIds = new();

    /// <summary>当前生效的阶段（自动模式 = 快照阶段；手动模式 = 用户选的阶段）。</summary>
    public OverlayPhase Phase { get; private set; } = OverlayPhase.Idle;

    /// <summary>还有没有层在动（true = 调用方要继续逐帧推进）。</summary>
    public bool IsAnimating { get; private set; }

    /// <summary>累计启动过多少次阶段过渡（诊断用）。</summary>
    public int TransitionCount { get; private set; }

    /// <summary>最近一次过渡已经用了多少帧（诊断 / 自检用；每次 <see cref="Advance"/> 更新）。</summary>
    public int LastTransitionFrames { get; private set; }

    /// <summary>当前这次过渡已经推进了几帧（停止后保留最后一次的值）。</summary>
    public int FrameIndex { get; private set; }

    /// <summary>累计 <see cref="Advance"/> 调用次数（诊断用）。</summary>
    public int AdvanceCount { get; private set; }

    /// <summary>某个种类当前的合成 alpha（0..1；同种类有多个自定义层时取最后一个登记的那个）。</summary>
    public double AlphaFor(OverlayLayerKind kind)
        => _kindIds.TryGetValue(kind, out string? id) ? AlphaForId(id) : 0;

    /// <summary>某一层（按稳定 id）当前的合成 alpha（0..1；没登记过返回 0）。</summary>
    public double AlphaForId(string? id)
        => !string.IsNullOrWhiteSpace(id) && _alpha.TryGetValue(id, out double alpha) ? alpha : 0;

    /// <summary>按当前阶段，这个图层**应该**是可见还是隐藏（= Visible &amp;&amp; 阶段命中）。</summary>
    public bool IsTargetVisible(OverlayConfig config, OverlayLayerKind kind)
    {
        var layer = config.For(kind);
        return layer is { Visible: true } && layer.AllowsPhase(Phase);
    }

    /// <summary>
    /// 硬切到目标（启动 / 换工程 / 快照首次到达时用）：所有层的 alpha 直接落在目标上，不播过渡。
    /// </summary>
    public void Reset(OverlayConfig config, OverlayPhase phase)
    {
        Phase = phase;
        IsAnimating = false;
        FrameIndex = 0;
        LastTransitionFrames = 0;
        _alpha.Clear();
        _kindIds.Clear();

        foreach (var layer in config.Layers)
        {
            _alpha[layer.Id] = layer.Visible && layer.AllowsPhase(phase) ? 1.0 : 0.0;
            _kindIds[layer.Kind] = layer.Id;
        }
    }

    /// <summary>
    /// 阶段变了就开始过渡；没变则只补齐新出现的图层（新层直接落在目标上，不淡入）。
    /// 返回 true = 这次调用真的启动了过渡。
    /// </summary>
    public bool SetPhase(OverlayConfig config, OverlayPhase phase)
    {
        if (phase == Phase)
        {
            Sync(config);
            return false;
        }

        Phase = phase;
        TransitionCount++;
        FrameIndex = 0;
        LastTransitionFrames = 0;
        Sync(config);

        bool anyMoving = false;
        foreach (var layer in config.Layers)
        {
            double target = layer.Visible && layer.AllowsPhase(phase) ? 1.0 : 0.0;
            if (Math.Abs(AlphaForId(layer.Id) - target) > AlphaEpsilon) anyMoving = true;
        }

        IsAnimating = anyMoving;
        return true;
    }

    /// <summary>把配置里新增的图层登记进来（直接落在目标 alpha 上），并清掉已经删掉的图层。</summary>
    public void Sync(OverlayConfig config)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in config.Layers)
        {
            present.Add(layer.Id);
            _kindIds[layer.Kind] = layer.Id;
            if (_alpha.ContainsKey(layer.Id)) continue;
            _alpha[layer.Id] = layer.Visible && layer.AllowsPhase(Phase) ? 1.0 : 0.0;
        }

        foreach (var id in _alpha.Keys.Where(id => !present.Contains(id)).ToList())
        {
            _alpha.Remove(id);
        }

        foreach (var kind in _kindIds.Keys.Where(kind => config.For(kind) is null).ToList())
        {
            _kindIds.Remove(kind);
        }
    }

    /// <summary>
    /// 往前推一帧（<paramref name="deltaMilliseconds"/> = 距离上一帧的毫秒数）。
    /// 返回 true = 还在动（调用方要继续逐帧调用并把新帧交给合成线程）。
    /// </summary>
    public bool Advance(OverlayConfig config, double deltaMilliseconds)
    {
        AdvanceCount++;

        if (!IsAnimating)
        {
            // 不在过渡中时也把新图层补齐，避免"新加的层永远 alpha = 0"。
            Sync(config);
            return false;
        }

        double delta = double.IsFinite(deltaMilliseconds)
            ? Math.Clamp(deltaMilliseconds, 0, MaxStepMilliseconds)
            : 0;
        if (delta <= 0) return true;

        FrameIndex++;
        Sync(config);
        LastTransitionFrames = FrameIndex;

        double step = delta / DurationMilliseconds;
        bool moving = false;
        foreach (var layer in config.Layers)
        {
            double target = layer.Visible && layer.AllowsPhase(Phase) ? 1.0 : 0.0;
            double alpha = _alpha.TryGetValue(layer.Id, out double current) ? current : target;
            if (alpha < target) alpha = Math.Min(target, alpha + step);
            else if (alpha > target) alpha = Math.Max(target, alpha - step);
            _alpha[layer.Id] = alpha;
            if (Math.Abs(alpha - target) > AlphaEpsilon) moving = true;
        }

        IsAnimating = moving;
        return moving;
    }


}

/// <summary>
/// **pick 逐槽交叉淡化**（1.0.45 用户要求：分配完成点确认后，旧顺序 → 新顺序做一次 260–300ms 的渐隐渐显；
/// **1.0.48 只淡"角色变了"的那几格**；**1.0.52 首次出现**（空 → 有角色）也用同一状态机做立绘渐显）。
///
/// <para><b>为什么单独一个状态机</b>：阶段过渡（<see cref="OverlayPhaseTransition"/>）改的是"整层画不画"，
/// 而这里是**同一层里两份位图**的交叉淡化。确认过渡 = 新位图整张、旧位图只在变化槽内淡出；
/// 首次出现（<see cref="Reveal"/>）= 旧位图当底、新位图只在变化槽内按进度渐入。
/// 两份位图都是**过渡前后各渲染一次的缓存**（<see cref="Outgoing"/> + 渲染器缓存里的新位图），
/// 过渡期间只按帧改合成 alpha，**绝不逐帧重建位图**（自检断言 <c>RenderCount</c> 不增长）。</para>
///
/// <para><b>逐槽判定</b>：确认前后 <see cref="OverlaySnapshotData.SurvivorPickSlots"/> 的
/// <c>CharacterName</c> 逐格比较（选手 ID 恒定、不参与判断）：
/// 角色相同的槽完全不参与过渡（保持新位图、不变暗）；只有角色不同的槽做交叉淡化。
/// <see cref="ChangedSlotIndices"/> = 内容变了的槽；<see cref="FadeSlotIndices"/> = 其中矩形可见、
/// 真正参与淡化的槽（元素被隐藏 / 矩形为空时跳过）。</para>
///
/// <para><b>曲线</b>：线性交叉淡化 —— out = 1 − t（t = 已过时间 / 280ms，60fps 下 17 帧走完）。
/// 确认过渡：新位图先整张画（alpha = 1），再把旧位图按变化槽矩形裁剪、以 out 叠加，
/// 变化区域 = old×(1−t) + new×t，未变化区域 = new（零闪烁）。</para>
///
/// <para><b>1.0.52 首次出现（<see cref="Reveal"/>）</b>：pick 槽从"空"变成"有角色"时，旧位图里该槽没有立绘、
/// 新位图里有 —— 用"旧位图当底、新位图只在变化槽内按 <see cref="Progress"/> 叠加"得到真·交叉淡化
/// （t=0 完全=旧、t=1 完全=新），不会出现旧位图的半透明底色叠在新立绘上、导致一上来就露个暗立绘。
/// 确认过渡仍走上面的原有路径，既有断言不变。</para>
///
/// <para><b>线程</b>：只在 UI 线程调用（与 <see cref="Output.OverlayRenderer"/> 一致），不碰 WPF。</para>
/// </summary>
public sealed class OverlayAssignmentFade
{
    /// <summary>一次交叉淡化的时长（毫秒）。用户要求 260–300ms，这里取 280。</summary>
    public const int DurationMilliseconds = 280;

    /// <summary>60fps 下一帧的毫秒数。</summary>
    public const double FrameMilliseconds = 1000.0 / 60.0;

    /// <summary>280ms 在 60fps 下要几帧（17 帧 ≈ 283ms）。</summary>
    public const int FramesAt60Fps = 17;

    /// <summary>单次 <see cref="Advance"/> 最多前进多少毫秒（窗口卡顿后不直接跳到终点）。</summary>
    public const double MaxStepMilliseconds = 100;

    /// <summary>是否正在淡化。</summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// 这次过渡是不是 **首次出现渐显**（1.0.52）：true = 渲染器把旧位图当底、新位图只在变化槽内按
    /// <see cref="Progress"/> 叠加（真·交叉淡化）；false = 既有的确认顺序过渡（新位图整张、旧位图淡出）。
    /// </summary>
    public bool Reveal { get; private set; }

    /// <summary>过渡前那次渲染的旧 BpPanel 位图（确认前 / 首次出现前）；没在淡化时保留最后一次的引用（诊断用）。</summary>
    public OverlayBitmap? Outgoing { get; private set; }

    /// <summary>
    /// 本次过渡涉及的槽索引：0..3 = 求生 4 格、4 = 监管 1 格（1.0.52 起监管立绘首次出现也走这里）。
    /// 确认过渡时 = 角色变了的求生槽；首次出现时 = 空 → 有角色的槽；两种同时命中 = 并集。
    /// 数量 0 → 不触发；2 → 只有这 2 格淡化。
    /// </summary>
    public IReadOnlyList<int> ChangedSlotIndices { get; private set; } = Array.Empty<int>();

    /// <summary>变化槽里**矩形可见、真正参与淡化**的槽索引（不可见 / 空矩形会被跳过）。</summary>
    public IReadOnlyList<int> FadeSlotIndices { get; private set; } = Array.Empty<int>();

    /// <summary>内容变了的槽数（= <see cref="ChangedSlotIndices"/>.Count）。</summary>
    public int ChangedSlotCount => ChangedSlotIndices.Count;

    /// <summary>真正参与淡化的槽数（= <see cref="FadeSlotIndices"/>.Count）。</summary>
    public int FadeSlotCount => FadeSlotIndices.Count;

    /// <summary>过渡进度 0..1（0 = 全是旧顺序，1 = 全是新顺序）。</summary>
    public double Progress { get; private set; }

    /// <summary>旧顺序位图的合成 alpha（1 − Progress）。</summary>
    public double OutgoingAlpha => 1.0 - Progress;

    /// <summary>新顺序位图的合成 alpha（Progress）。</summary>
    public double IncomingAlpha => Progress;

    /// <summary>累计启动过多少次过渡（确认有变化 / 首次出现 / 两者合并，每次 +1；诊断 / 自检用）。</summary>
    public int TriggerCount { get; private set; }

    /// <summary>当前这一次过渡已经推进了几帧。</summary>
    public int FrameIndex { get; private set; }

    /// <summary>当前这一次过渡累计推进的毫秒数。</summary>
    public double ElapsedMilliseconds { get; private set; }

    /// <summary>最近一次过渡的总帧数（走完 / 被打断后保留）。</summary>
    public int LastFrames { get; private set; }

    /// <summary>
    /// 开始一次交叉淡化：<paramref name="outgoing"/> = 过渡前那次渲染的旧位图，
    /// <paramref name="changedSlots"/> = 角色变了 / 首次出现的槽，<paramref name="fadeSlots"/> = 其中矩形可见、
    /// 真正要叠加的槽；<paramref name="reveal"/> = true 时走 1.0.52 的"旧位图当底、新位图渐入"模式。
    /// 已经在过渡中也允许重新开始（用新的旧位图覆盖，进度归零）。
    /// </summary>
    public void Begin(OverlayBitmap outgoing, IReadOnlyList<int> changedSlots, IReadOnlyList<int> fadeSlots,
        bool reveal = false)
    {
        Outgoing = outgoing ?? throw new ArgumentNullException(nameof(outgoing));
        Reveal = reveal;
        ChangedSlotIndices = SnapshotSlots(changedSlots, nameof(changedSlots));
        FadeSlotIndices = SnapshotSlots(fadeSlots, nameof(fadeSlots));
        Progress = 0;
        ElapsedMilliseconds = 0;
        FrameIndex = 0;
        LastFrames = 0;
        IsActive = true;
        TriggerCount++;
    }

    private static int[] SnapshotSlots(IReadOnlyList<int> slots, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(slots, parameterName);
        var copy = new int[slots.Count];
        for (int i = 0; i < slots.Count; i++) copy[i] = slots[i];
        return copy;
    }

    /// <summary>
    /// 往前推一帧（<paramref name="deltaMilliseconds"/> = 距上一帧的毫秒数）。
    /// 返回 true = 还在动（调用方要继续逐帧 Render 并把新帧交给合成线程）。
    /// </summary>
    public bool Advance(double deltaMilliseconds)
    {
        if (!IsActive) return false;

        double delta = double.IsFinite(deltaMilliseconds)
            ? Math.Clamp(deltaMilliseconds, 0, MaxStepMilliseconds)
            : 0;
        if (delta <= 0) return true;

        FrameIndex++;
        LastFrames = FrameIndex;
        ElapsedMilliseconds += delta;
        Progress = Math.Clamp(ElapsedMilliseconds / DurationMilliseconds, 0, 1);

        if (Progress >= 1.0)
        {
            IsActive = false;
            Progress = 1.0;
        }

        return IsActive;
    }

    /// <summary>取消过渡（换工程 / 换半场 / Invalidate 时用），不改变 <see cref="TriggerCount"/>。</summary>
    public void Reset()
    {
        IsActive = false;
        Reveal = false;
        Outgoing = null;
        ChangedSlotIndices = Array.Empty<int>();
        FadeSlotIndices = Array.Empty<int>();
        Progress = 0;
        ElapsedMilliseconds = 0;
        FrameIndex = 0;
        LastFrames = 0;
    }
}

/// <summary>
/// **当前待选高亮框的呼吸动画**（1.0.61，用户反馈「白框呼吸没变化」）。
///
/// <para>参考 neo 原项目的 <c>DoubleAnimation From=0.25 To=1 Duration=0:0:1 AutoReverse RepeatBehavior=Forever</c>：
/// **线性三角波**，半周期 1000ms（0.25 → 1.0）、一个完整周期 2000ms（1.0 → 0.25）。
/// 用线性三角波而不是正弦，是为了让逐帧 alpha 可以被确定性断言：
/// <c>t=0 → 0.25、t=500 → 0.625、t=1000 → 1.0、t=1500 → 0.625、t=2000 → 0.25</c>。</para>
///
/// <para><b>相位重置</b>：渲染器每帧把"当前呼吸框集合"（图层 id + 槽位键 + 矩形）算成一个 key 交给
/// <see cref="SetTargets"/>；key 变了（切换待选槽 / 图层显隐 / 位置尺寸变化）就从 <c>t=0</c> 重新开始 ——
/// 新出现的待选框从最暗的 0.25 亮起，不会"半亮着突然出现"。没有任何呼吸框时 <see cref="Reset"/>，
/// <see cref="IsActive"/> = false，<c>IsAnimating</c> 不会因此为 true。</para>
///
/// <para><b>线程</b>：只在 UI 线程调用（与 <see cref="Output.OverlayRenderer"/> 一致），纯状态机、不碰 WPF。</para>
/// </summary>
public sealed class OverlayPulseAnimation
{
    /// <summary>半周期 = 1000ms（0.25 → 1.0；反向也是 1000ms）。</summary>
    public const int HalfPeriodMilliseconds = 1000;

    /// <summary>完整周期 = 2000ms（与 DoubleAnimation Duration=1s + AutoReverse 一致）。</summary>
    public const int PeriodMilliseconds = HalfPeriodMilliseconds * 2;

    /// <summary>最暗 alpha（用户给的参考曲线起点）。</summary>
    public const double MinAlpha = 0.25;

    /// <summary>最亮 alpha（= 完全不透明的原素材）。</summary>
    public const double MaxAlpha = 1.0;

    /// <summary>60fps 下一帧的毫秒数。</summary>
    public const double FrameMilliseconds = 1000.0 / 60.0;

    /// <summary>半周期在 60fps 下是多少帧。</summary>
    public const int FramesPerHalfCycleAt60Fps = 60;

    /// <summary>累计动画时间（毫秒，只增不减；相位由它对周期取模算）。</summary>
    public double ElapsedMilliseconds { get; private set; }

    /// <summary>当前呼吸框数量（0 = 不呼吸）。</summary>
    public int TargetCount { get; private set; }

    /// <summary>当前呼吸框集合的 key（渲染器每帧提供；变了就重置相位）。</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>有没有呼吸目标（true = 帧定时器要持续 tick）。</summary>
    public bool IsActive => TargetCount > 0;

    /// <summary>当前 alpha（0.25..1.0，连续变化）。</summary>
    public double Alpha => AlphaAt(ElapsedMilliseconds);

    /// <summary>累计重置过多少次相位（诊断 / 自检用）。</summary>
    public int ResetCount { get; private set; }

    /// <summary>
    /// 更新"这一帧有哪些呼吸框"：key / 数量都没变时**保留累计时间**（相位连续）；
    /// 变了（切换待选槽 / 显隐 / 矩形变化）就从 t=0 重新开始；数量 0 时 Reset。
    /// </summary>
    public void SetTargets(string? key, int count)
    {
        if (count <= 0)
        {
            Reset();
            return;
        }

        string normalized = key ?? string.Empty;
        if (TargetCount == count && string.Equals(Key, normalized, StringComparison.Ordinal)) return;

        Key = normalized;
        TargetCount = count;
        ElapsedMilliseconds = 0;
        ResetCount++;
    }

    /// <summary>
    /// 往前推进一帧（毫秒）。返回 true = 仍有呼吸目标（调用方要继续 tick）。
    /// 不做步长上限：这是周期函数，卡顿后只是跳过若干周期，alpha 仍然连续、可确定性断言。
    /// </summary>
    public bool Advance(double deltaMilliseconds)
    {
        if (!IsActive) return false;
        if (double.IsFinite(deltaMilliseconds) && deltaMilliseconds > 0)
            ElapsedMilliseconds += deltaMilliseconds;
        return true;
    }

    /// <summary>清空呼吸目标（没有待选框 / 非 BanPick 阶段 / 换工程时用）。</summary>
    public void Reset()
    {
        ElapsedMilliseconds = 0;
        TargetCount = 0;
        Key = string.Empty;
    }

    /// <summary>
    /// 三角波 alpha：<c>t=0 → 0.25、500 → 0.625、1000 → 1.0、1500 → 0.625、2000 → 0.25</c>。
    /// 负值 / 非有限值按 0 处理（返回 <see cref="MinAlpha"/>）。
    /// </summary>
    public static double AlphaAt(double elapsedMilliseconds)
    {
        if (!double.IsFinite(elapsedMilliseconds) || elapsedMilliseconds <= 0) return MinAlpha;

        double phase = elapsedMilliseconds % PeriodMilliseconds;
        if (phase < 0) phase += PeriodMilliseconds;
        double t = phase <= HalfPeriodMilliseconds
            ? phase / HalfPeriodMilliseconds
            : (PeriodMilliseconds - phase) / HalfPeriodMilliseconds;
        return MinAlpha + (MaxAlpha - MinAlpha) * t;
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsportsDirector.Core;

/// <summary>
/// **「流与控件控制」的状态**（1.0.96，用户需求）：把整场直播拆成
/// 开场 → 等待 → BP → 游戏内 → 赛后 五段，每段有固定的「控件序列」（overlay 图层）与一路「流」（视频源）。
///
/// <para><b>什么是"流"</b>：视频流列表里的一路源（窗口捕捉 / 显示器 / 媒体文件…）。同一时刻输出只走一路，
/// 由 <see cref="CurrentStreamRole"/> 决定取哪一路；没绑定的角色回落到场景合成（照旧）。</para>
///
/// <para><b>什么是"控件"</b>：就是原来的 overlay 图层（地图 BP / 角色 BP / 转场 / 队伍一二得分 /
/// 赛后数据 / BO 比分），外加两个只在直播流程里出现的合成控件（开场倒计时 / 技术暂停中）。</para>
///
/// <para>本类型只存"选到哪了 + 绑定关系"，不做任何渲染 / 切流动作 —— 那些由主窗口按本状态去驱动
/// overlay 与 OutputHub。</para>
/// </summary>
public sealed class LiveControlState : ObservableObject
{
    private LiveSegment _segment = LiveSegment.Opening;
    private int _stepIndex;
    private bool _auto = true;
    private bool _emergencyPaused;
    private int _countdownRemainingSeconds;
    private string? _openingStreamId;
    private string? _backgroundStreamId;
    private string? _transitionStreamId;
    private string? _gameplayStreamId;

    /// <summary>摸金模式（**运行态，不持久化**：{<c>LiveControl</c>} 段里没有这个键）。</summary>
    private bool _lootMode;

    // 紧急终止前的现场（只在内存里，恢复时用；不持久化）
    private LiveSegment _savedSegment = LiveSegment.Opening;
    private int _savedStepIndex;
    private bool _savedAuto = true;

    /// <summary>当前段（开场 / 等待 / BP / 游戏内 / 赛后）。</summary>
    public LiveSegment Segment
    {
        get => _segment;
        set
        {
            if (!Set(ref _segment, value)) return;
            Raise(nameof(Steps));
            Raise(nameof(CurrentStep));
            Raise(nameof(NextStep));
            Raise(nameof(SegmentLabel));
            Raise(nameof(NextSegmentLabel));
            Raise(nameof(CountdownActive));
        }
    }

    /// <summary>段内第几个控件（0 起；段里没有控件时恒为 0）。</summary>
    public int StepIndex
    {
        get => _stepIndex;
        set
        {
            int max = Math.Max(0, Steps.Count - 1);
            if (!Set(ref _stepIndex, Math.Clamp(value, 0, max))) return;
            Raise(nameof(CurrentStep));
            Raise(nameof(NextStep));
        }
    }

    /// <summary>自动：阶段间跟随赛程（BP / 游戏内 / 赛后）；关掉后只能手动切。</summary>
    public bool Auto
    {
        get => _auto;
        set => Set(ref _auto, value);
    }

    /// <summary>紧急终止中（显示「技术暂停中」+ 背景流，按钮变「恢复」）。</summary>
    public bool EmergencyPaused
    {
        get => _emergencyPaused;
        private set
        {
            if (!Set(ref _emergencyPaused, value)) return;
            Raise(nameof(CountdownActive));
            Raise(nameof(CurrentStreamRole));
            Raise(nameof(CurrentStreamLabel));
        }
    }

    /// <summary>开场倒计时剩余秒数（运行时；0 = 不显示）。</summary>
    public int CountdownRemainingSeconds
    {
        get => _countdownRemainingSeconds;
        set => Set(ref _countdownRemainingSeconds, Math.Max(0, value));
    }

    /// <summary>开场倒计时是否正在走（= 当前段是开场且没被紧急终止）。</summary>
    public bool CountdownActive => Segment == LiveSegment.Opening && !EmergencyPaused;

    /// <summary>
    /// **摸金模式**（2026-11-01，**运行态、不持久化**）：true = 流程只有 赛前 → 等待 → 游戏中 三段，
    /// 「游戏中」只有「当前上场选手」一个控件；段名也叫「赛前 / 等待 / 游戏中」。
    ///
    /// <para>切模式时如果当前段不在新状态链里（例如普通模式的「BP」），自动回到
    /// <see cref="LiveSegment.Opening"/> 的第一个控件 —— 否则会停在一段摸金流程里根本没有的控件上。</para>
    /// <para>紧急终止 / 技术暂停（<see cref="EmergencyPaused"/>）不受模式影响，仍然显示「技术暂停中」。</para>
    /// </summary>
    public bool LootMode
    {
        get => _lootMode;
        set
        {
            if (!Set(ref _lootMode, value)) return;

            // 当前段不在新流程里 → 回到第一段（赛前 / 开场）的第一个控件。
            if (!LiveFlow.OrderFor(_lootMode).Contains(Segment))
            {
                Segment = LiveSegment.Opening;
                StepIndex = 0;
            }

            Raise(nameof(Steps));
            Raise(nameof(CurrentStep));
            Raise(nameof(NextStep));
            Raise(nameof(SegmentLabel));
            Raise(nameof(NextSegmentLabel));
            Raise(nameof(JumpTargets));
            Raise(nameof(CurrentStreamRole));
            Raise(nameof(CurrentStreamLabel));
        }
    }

    /// <summary>当前段的控件序列（派生；摸金模式下「游戏中」只有「当前上场选手」一步）。</summary>
    public IReadOnlyList<LiveControlStep> Steps => LiveFlow.StepsFor(Segment, _lootMode);

    /// <summary>当前控件（段里没控件、或正在紧急终止时 null —— 紧急终止只显示背景流 + 技术暂停中）。</summary>
    public LiveControlStep? CurrentStep
    {
        get
        {
            if (EmergencyPaused) return null;
            var steps = Steps;
            if (steps.Count == 0) return null;
            return steps[Math.Clamp(StepIndex, 0, steps.Count - 1)];
        }
    }

    /// <summary>
    /// **下一次要准备的流与控件**：段内还有下一个就取它；已经是本段最后一个 → 取下一段的第一控件
    /// （界面靠它提前准备素材 / 绑定）。
    /// </summary>
    public LiveControlStep? NextStep
    {
        get
        {
            var steps = Steps;
            if (StepIndex + 1 < steps.Count) return steps[StepIndex + 1];

            if (LiveFlow.NextSegment(Segment, _lootMode) is not { } segment) return null;
            var nextSteps = LiveFlow.StepsFor(segment, _lootMode);
            return nextSteps.Count > 0 ? nextSteps[0] : null;
        }
    }

    public string SegmentLabel => Segment.Label(_lootMode);

    public string NextSegmentLabel => LiveFlow.NextSegment(Segment, _lootMode)?.Label(_lootMode) ?? string.Empty;

    /// <summary>当前这一段该走哪一路流。</summary>
    public LiveStreamRole CurrentStreamRole
        => EmergencyPaused ? LiveStreamRole.Background : (CurrentStep?.Role ?? LiveFlow.DefaultRole(Segment));

    /// <summary>界面 / 探针用：当前流的角色名（"背景流"…）。</summary>
    public string CurrentStreamLabel => CurrentStreamRole.Label();

    /// <summary>某个角色绑定的视频源 Id（null = 没绑）。</summary>
    public string? StreamIdFor(LiveStreamRole role) => role switch
    {
        LiveStreamRole.Opening => _openingStreamId,
        LiveStreamRole.Background => _backgroundStreamId,
        LiveStreamRole.Transition => _transitionStreamId,
        LiveStreamRole.Gameplay => _gameplayStreamId,
        _ => null,
    };

    /// <summary>绑定（传 null = 解绑）。存的是视频源的 <see cref="DirectorSource.Id"/>。</summary>
    public void BindStream(LiveStreamRole role, Guid? sourceId)
    {
        string? value = sourceId?.ToString("N");
        switch (role)
        {
            case LiveStreamRole.Opening:
                Set(ref _openingStreamId, value, nameof(OpeningStreamId));
                break;
            case LiveStreamRole.Background:
                Set(ref _backgroundStreamId, value, nameof(BackgroundStreamId));
                break;
            case LiveStreamRole.Transition:
                Set(ref _transitionStreamId, value, nameof(TransitionStreamId));
                break;
            case LiveStreamRole.Gameplay:
                Set(ref _gameplayStreamId, value, nameof(GameplayStreamId));
                break;
        }

        Raise(nameof(CurrentStreamRole));
        Raise(nameof(CurrentStreamLabel));
    }

    public string? OpeningStreamId => _openingStreamId;

    public string? BackgroundStreamId => _backgroundStreamId;

    public string? TransitionStreamId => _transitionStreamId;

    public string? GameplayStreamId => _gameplayStreamId;

    /// <summary>紧急终止时显示的那一层（「技术暂停中」用的就是「即将开始」那张板，2.1.6 起是正式图层）。</summary>
    private static readonly string[] TechPauseLayerIds = [LiveFlow.OpeningPanelLayerId];

    /// <summary>当前帧应该显示的控件图层 Id（2.1.6 起「即将开始 / 技术暂停中」也在这里，不再是渲染器直绘）。</summary>
    public IReadOnlyList<string> ActiveLayerIds
        => EmergencyPaused ? TechPauseLayerIds : (CurrentStep?.LayerIds ?? Array.Empty<string>());

    /// <summary>当前帧是「开场倒计时」这个控件吗（快照据此画倒计时）。</summary>
    public bool ShowsOpeningCountdown
        => !EmergencyPaused && CurrentStep?.Synthetic == LiveControlSynthetic.OpeningCountdown;

    /// <summary>当前帧是「技术暂停中」这个控件吗。</summary>
    public bool ShowsTechPause => EmergencyPaused;

    /// <summary>
    /// 手动模式下下拉框可选的全部「流和控件组」（2.1.3，用户要求）。
    /// 顺序 = <see cref="LiveFlow.OrderFor"/>(<see cref="LootMode"/>)；「等待」这种没有控件的段
    /// 也列一条（只有流、没有控件）。
    /// </summary>
    public IReadOnlyList<LiveJumpTarget> JumpTargets
    {
        get
        {
            var targets = new List<LiveJumpTarget>();
            foreach (LiveSegment segment in LiveFlow.OrderFor(_lootMode))
            {
                IReadOnlyList<LiveControlStep> steps = LiveFlow.StepsFor(segment, _lootMode);
                if (steps.Count == 0)
                {
                    targets.Add(new LiveJumpTarget(
                        segment,
                        0,
                        $"{LiveFlow.DefaultRole(segment).Label()} / {segment.Label(_lootMode)}（无控件：只有流）"));
                    continue;
                }

                for (int i = 0; i < steps.Count; i++)
                {
                    targets.Add(new LiveJumpTarget(segment, i, $"{steps[i].Role.Label()} / {steps[i].Name}"));
                }
            }

            return targets;
        }
    }

    /// <summary>
    /// 手动跳转到指定的「流和控件组」（2.1.3，用户要求）：直接落到该段该控件。
    /// 紧急终止中先恢复；**不改变 Auto 开关** —— 这个入口只在手动模式下出现，跳完仍是手动。
    /// </summary>
    public void JumpTo(LiveSegment segment, int stepIndex)
    {
        if (EmergencyPaused) EmergencyPaused = false;
        Segment = segment;
        StepIndex = stepIndex;
    }

    /// <summary>推进到段内下一个控件（到最后一个就停住，由用户切段）。</summary>
    public bool AdvanceStep()
    {
        if (StepIndex + 1 >= Steps.Count) return false;
        StepIndex++;
        return true;
    }

    /// <summary>退回到段内上一个控件。</summary>
    public bool RetreatStep()
    {
        if (StepIndex <= 0) return false;
        StepIndex--;
        return true;
    }

    /// <summary>切段（进入该段时回到第一个控件）。</summary>
    public void EnterSegment(LiveSegment segment)
    {
        Segment = segment;
        StepIndex = 0;
    }

    /// <summary>推进到下一段（没有下一段就停在最后；摸金模式按 赛前 → 等待 → 游戏中 走）。</summary>
    public bool AdvanceSegment()
    {
        if (LiveFlow.NextSegment(Segment, _lootMode) is not { } next) return false;
        EnterSegment(next);
        return true;
    }

    /// <summary>紧急终止：记下现场 → 切「技术暂停中」+ 背景流。</summary>
    public void EmergencyStop()
    {
        if (EmergencyPaused) return;
        _savedSegment = Segment;
        _savedStepIndex = StepIndex;
        _savedAuto = Auto;
        EmergencyPaused = true;
    }

    /// <summary>恢复：回到紧急终止前的段 / 控件 / 自动开关。</summary>
    public void ResumeFromEmergency()
    {
        if (!EmergencyPaused) return;
        EmergencyPaused = false;
        Segment = _savedSegment;
        StepIndex = _savedStepIndex;
        Auto = _savedAuto;
    }

    // ---------------------------------------------------------------- 持久化

    /// <summary>写进 project.json 的 <c>liveControl</c> 段。</summary>
    public JsonElement ToJsonElement()
    {
        var root = new JsonObject
        {
            ["segment"] = Segment.JsonName(),
            ["stepIndex"] = StepIndex,
            ["auto"] = Auto,
            ["openingStream"] = _openingStreamId,
            ["backgroundStream"] = _backgroundStreamId,
            ["transitionStream"] = _transitionStreamId,
            ["gameplayStream"] = _gameplayStreamId,
        };

        return JsonDocument.Parse(root.ToJsonString()).RootElement.Clone();
    }

    /// <summary>从工程文件的 <c>liveControl</c> 段恢复。**不抛异常**：坏值逐项回默认 + 可读警告。</summary>
    public void CopyFrom(JsonElement? element, ICollection<string> warnings)
    {
        if (element is not { } section) return;
        if (section.ValueKind != JsonValueKind.Object)
        {
            warnings.Add("liveControl 段不是对象，已用默认值");
            return;
        }

        if (section.TryGetProperty("segment", out var segmentNode)
            && segmentNode.ValueKind == JsonValueKind.String)
        {
            string raw = segmentNode.GetString() ?? string.Empty;
            if (LiveFlow.TryParseSegment(raw, out LiveSegment segment))
                Segment = segment;
            else
                warnings.Add($"liveControl.segment「{raw}」无法识别，已用默认 {Segment.Label()}");
        }

        if (ReadInt(section, "stepIndex") is int step) StepIndex = step;

        if (section.TryGetProperty("auto", out var autoNode)
            && autoNode.ValueKind is JsonValueKind.True or JsonValueKind.False)
            Auto = autoNode.GetBoolean();

        _openingStreamId = ReadString(section, "openingStream");
        _backgroundStreamId = ReadString(section, "backgroundStream");
        _transitionStreamId = ReadString(section, "transitionStream");
        _gameplayStreamId = ReadString(section, "gameplayStream");
    }

    private static int? ReadInt(JsonElement section, string name)
        => section.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.Number
           && node.TryGetInt32(out int value)
            ? value
            : null;

    private static string? ReadString(JsonElement section, string name)
        => section.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.String
            ? NullIfEmpty(node.GetString())
            : null;

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>直播的五个状态（用户定的链：开场 → 等待 → BP → 游戏内 → 赛后）。</summary>
public enum LiveSegment
{
    /// <summary>开场：只有「开场倒计时」控件，流 = 开场视频。</summary>
    Opening,

    /// <summary>等待：**没有控件**，只有背景流（进入 / 离开都只能手动）。</summary>
    Waiting,

    /// <summary>BP：地图 BP → 角色 BP，流 = 背景流。</summary>
    BanPick,

    /// <summary>
    /// 游戏内（2.1.0 起，用户 m13695 定）：选点（流 = 游戏画面 + 队伍一二比分）→ 转场（**只出转场控件、无视频流**）
    /// → 转场视频（**无控件、流 = 转场视频**）→ 队伍一二得分（流 = 游戏画面）。
    /// </summary>
    InGame,

    /// <summary>赛后：赛后数据 → BO 比分，流 = 背景流。</summary>
    PostGame,
}

/// <summary>流角色（= 视频流绑定槽）。</summary>
public enum LiveStreamRole
{
    /// <summary>开场视频。</summary>
    Opening,

    /// <summary>背景流（等待 / BP / 赛后 / 技术暂停）。</summary>
    Background,

    /// <summary>转场视频（「转场视频」控件用）。</summary>
    Transition,

    /// <summary>游戏画面（「选点」「队伍一二得分」用）。</summary>
    Gameplay,

    /// <summary>
    /// 无视频流（2.1.0 起）：「转场」状态只出转场控件，画面是黑场 —— 它**不是**可绑定槽，
    /// 不出现在流选择对话框里（见 <see cref="LiveFlow.Roles"/>）。
    /// </summary>
    None,
}

/// <summary>段内一个控件：显示名 + 走哪一路流 + 对应的 overlay 图层 Id（合成控件没有图层 Id）。</summary>
public sealed record LiveControlStep(string Name, LiveStreamRole Role, string[] LayerIds)
{
    /// <summary>合成控件（不由 overlay 图层渲染，而是渲染器按快照开关直接画）。None = 普通图层控件。</summary>
    public LiveControlSynthetic Synthetic { get; init; } = LiveControlSynthetic.None;
}

/// <summary>
/// 手动跳转的目标（2.1.3，用户要求）：一个「流和控件组」= 段 + 段内第几个控件。
/// <see cref="Label"/> 是下拉框里显示的文字，形如「游戏画面 / 选点」「无视频流 / 转场」。
/// </summary>
public sealed record LiveJumpTarget(LiveSegment Segment, int StepIndex, string Label);

/// <summary>由渲染器直接画在画布上的合成控件（不是 overlay 图层，所以编辑器里不出现）。</summary>
public enum LiveControlSynthetic
{
    None,

    /// <summary>「即将开始 + MM:SS」。</summary>
    OpeningCountdown,

    /// <summary>「技术暂停中」。</summary>
    TechPause,
}

/// <summary>五个状态 × 控件序列的**唯一**定义（界面文案与渲染都读这里）。</summary>
public static class LiveFlow
{
    /// <summary>
    /// 「即将开始 / 技术暂停中」这个控件对应的图层 Id（2.1.6，用户 m15059 要求把它做成正式图层，
    /// 好在「控件编辑」里拖位置 / 改大小 / 换底图）。默认层 Id = 种类名的 camelCase。
    /// </summary>
    public const string OpeningPanelLayerId = "openingPanel";

    private static readonly LiveControlStep[] OpeningSteps =
    [
        new("开场倒计时", LiveStreamRole.Opening, [OpeningPanelLayerId])
        {
            Synthetic = LiveControlSynthetic.OpeningCountdown,
        },
    ];

    private static readonly LiveControlStep[] WaitingSteps = [];

    private static readonly LiveControlStep[] BanPickSteps =
    [
        new("地图 BP", LiveStreamRole.Background, ["mapPanel"]),
        new("角色 BP", LiveStreamRole.Background, ["bpPanel"]),
    ];

    // 2.1.0（m13695）：选点 → 转场（无视频流）→ 转场视频（无控件）→ 队伍一二得分。
    private static readonly LiveControlStep[] InGameSteps =
    [
        new("选点", LiveStreamRole.Gameplay, ["scoreSur", "scoreHun"]),
        new("转场", LiveStreamRole.None, ["cutScene"]),
        new("转场视频", LiveStreamRole.Transition, []),
        new("队伍一二得分", LiveStreamRole.Gameplay, ["scoreSur", "scoreHun"]),
    ];

    /// <summary>
    /// **摸金模式的「游戏中」只有一步**（2026-11-01，用户需求）：显示「当前上场选手（摸金）」那一层，
    /// 流仍然是游戏画面。摸金模式没有 BP / 转场 / 赛后，所以整条流程只有 赛前 → 等待 → 游戏中 三段。
    /// </summary>
    private static readonly LiveControlStep[] LootInGameSteps =
    [
        new("当前上场选手", LiveStreamRole.Gameplay, ["currentPlayerPanel"]),
    ];

    private static readonly LiveControlStep[] LootPostGameSteps =
    [
        new("摸金得分", LiveStreamRole.Background, ["lootScorePanel"]),
    ];

    private static readonly LiveControlStep[] PostGameSteps =
    [
        new("赛后数据", LiveStreamRole.Background, ["bpOverview"]),
        new("BO 比分", LiveStreamRole.Background, ["scoreGlobal"]),
    ];

    /// <summary>状态链的顺序（NextSegment 用）。</summary>
    public static readonly LiveSegment[] Order =
    [
        LiveSegment.Opening, LiveSegment.Waiting, LiveSegment.BanPick, LiveSegment.InGame, LiveSegment.PostGame,
    ];

    /// <summary>
    /// **摸金模式的状态链**（2026-11-01）：只有 赛前（= <see cref="LiveSegment.Opening"/>）→ 等待 → 游戏中。
    /// 没有 BP / 赛后半场，所以摸金模式下「下一段」到游戏中就到底了。
    /// </summary>
    public static readonly LiveSegment[] LootOrder =
    [
        LiveSegment.Opening, LiveSegment.Waiting, LiveSegment.InGame,
    ];

    /// <summary>按模式取状态链：摸金 = <see cref="LootOrder"/>，普通 = <see cref="Order"/>。</summary>
    public static IReadOnlyList<LiveSegment> OrderFor(bool lootMode = false)
        => lootMode ? LootOrder : Order;

    /// <summary>四个流角色的固定顺序（流选择对话框 / 保存都按它）。</summary>
    public static readonly LiveStreamRole[] Roles =
    [
        LiveStreamRole.Opening, LiveStreamRole.Background, LiveStreamRole.Transition, LiveStreamRole.Gameplay,
    ];

    /// <summary>
    /// 某个状态的控件序列。<paramref name="lootMode"/> = true 时**只有「游戏中」不一样**
    /// （摸金模式那一步 = 「当前上场选手」），其它段照旧（摸金流程里根本不会走到 BP / 赛后）。
    /// </summary>
    public static IReadOnlyList<LiveControlStep> StepsFor(LiveSegment segment, bool lootMode = false)
        => lootMode
            ? segment switch
            {
                LiveSegment.InGame => LootInGameSteps,
                LiveSegment.PostGame => LootPostGameSteps,
                _ => BaseStepsFor(segment),
            }
            : BaseStepsFor(segment);

    /// <summary>普通模式（五段）的控件序列（<see cref="StepsFor"/>(<see cref="LiveSegment"/>, <c>false</c>) 的实体）。</summary>
    private static IReadOnlyList<LiveControlStep> BaseStepsFor(LiveSegment segment) => segment switch
    {
        LiveSegment.Opening => OpeningSteps,
        LiveSegment.Waiting => WaitingSteps,
        LiveSegment.BanPick => BanPickSteps,
        LiveSegment.InGame => InGameSteps,
        LiveSegment.PostGame => PostGameSteps,
        _ => Array.Empty<LiveControlStep>(),
    };

    /// <summary>某个状态默认走哪一路流（段里没有控件时用，如「等待」）。</summary>
    public static LiveStreamRole DefaultRole(LiveSegment segment) => segment switch
    {
        LiveSegment.Opening => LiveStreamRole.Opening,
        LiveSegment.InGame => LiveStreamRole.Gameplay,
        _ => LiveStreamRole.Background,
    };

    /// <summary>
    /// 下一个状态（最后一站返回 null）。<paramref name="lootMode"/> = true 时按
    /// <see cref="LootOrder"/> 走（赛前 → 等待 → 游戏中，游戏中之后没有下一段）。
    /// </summary>
    public static LiveSegment? NextSegment(LiveSegment segment, bool lootMode = false)
    {
        IReadOnlyList<LiveSegment> order = OrderFor(lootMode);
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] != segment) continue;
            return i + 1 < order.Count ? order[i + 1] : null;
        }

        return null;
    }

    /// <summary>
    /// 状态的中文名。<paramref name="lootMode"/> = true 时摸金那套叫法：
    /// 赛前 / 等待 / 游戏中（<see cref="LiveSegment.Opening"/> 在普通模式叫「开场」）。
    /// </summary>
    public static string Label(this LiveSegment segment, bool lootMode = false)
    {
        if (lootMode)
        {
            switch (segment)
            {
                case LiveSegment.Opening:
                    return "赛前";
                case LiveSegment.Waiting:
                    return "等待";
                case LiveSegment.InGame:
                    return "游戏中";
            }
        }

        return segment switch
        {
            LiveSegment.Opening => "开场",
            LiveSegment.Waiting => "等待",
            LiveSegment.BanPick => "BP",
            LiveSegment.InGame => "游戏内",
            LiveSegment.PostGame => "赛后",
            _ => segment.ToString(),
        };
    }

    /// <summary>状态在工程文件里的键名。</summary>
    public static string JsonName(this LiveSegment segment) => segment switch
    {
        LiveSegment.Opening => "opening",
        LiveSegment.Waiting => "waiting",
        LiveSegment.BanPick => "banPick",
        LiveSegment.InGame => "inGame",
        LiveSegment.PostGame => "postGame",
        _ => segment.ToString().ToLowerInvariant(),
    };

    /// <summary>从工程文件读回状态（大小写不敏感；也认中文名）。</summary>
    public static bool TryParseSegment(string? raw, out LiveSegment segment)
    {
        foreach (LiveSegment candidate in Order)
        {
            if (string.Equals(candidate.JsonName(), raw, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Label(), raw, StringComparison.OrdinalIgnoreCase))
            {
                segment = candidate;
                return true;
            }
        }

        segment = LiveSegment.Opening;
        return false;
    }

    /// <summary>流角色的中文名。</summary>
    public static string Label(this LiveStreamRole role) => role switch
    {
        LiveStreamRole.Opening => "开场视频",
        LiveStreamRole.Background => "背景流",
        LiveStreamRole.Transition => "转场视频",
        LiveStreamRole.Gameplay => "游戏画面",
        LiveStreamRole.None => "无视频流",
        _ => role.ToString(),
    };
}

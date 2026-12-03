using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace EsportsDirector.Core;

/// <summary>
/// 一个引导步骤的行为。**取值与顺序与 neo-bpsys-wpf 的
/// <c>neo_bpsys_wpf.Core.Enums.GameAction</c> 完全一致**
/// （<c>None / BanMap / PickMap / PickCamp / BanSur / BanHun / PickSur / PickHun / PickSurTalent /
/// PickHunTalent / DistributeChara / EndGuidance</c>）——
/// 用户明确要求"名称与 neo-bpsys 的 Action 枚举对齐，便于互通"，所以**不要**改这个顺序。
/// </summary>
public enum MatchStepAction
{
    /// <summary>空步骤（默认值；读取外部规则时认不出来的写法也退回它）。</summary>
    None,

    /// <summary>
    /// 禁用地图（一张一步，见 <see cref="MatchRuleSet"/> 的说明）。
    /// **不单独存队伍**（1.0.63）：ban 图队伍 = **选图队伍的对方**，由
    /// <see cref="MatchBoDefinition.MapBanActor"/> 从 <see cref="PickMap"/> 步骤派生；
    /// 这一步自己的 <see cref="MatchStep.Actor"/> 必须是 <see cref="MatchActor.None"/>，
    /// 手写成队伍1/队伍2 会被 <see cref="MatchRuleSet.Validate"/> 判出。
    /// </summary>
    BanMap,

    /// <summary>
    /// 选择地图（1.0.63 起**带队伍归属**）：<see cref="MatchStep.Actor"/> 必须写明
    /// 由**哪支队伍选图** —— <see cref="MatchActor.Home"/>（队伍1）或 <see cref="MatchActor.Away"/>（队伍2）；
    /// "不指定 / 由阵营决定"（<see cref="MatchActor.None"/> / <see cref="MatchActor.Any"/>）都会被
    /// <see cref="MatchRuleSet.Validate"/> 判出。ban 图队伍由这一步派生（对方）。
    /// </summary>
    PickMap,

    /// <summary>选择阵营（对阵双方谁打求生、谁打监管）。</summary>
    PickCamp,

    /// <summary>禁用求生角色（由**监管方**执行）。</summary>
    BanSur,

    /// <summary>禁用监管角色（由**求生方**执行）。</summary>
    BanHun,

    /// <summary>选择求生角色（由求生方执行，每个求生者一名）。</summary>
    PickSur,

    /// <summary>选择监管角色（由监管方执行）。</summary>
    PickHun,

    /// <summary>求生者选择天赋。</summary>
    PickSurTalent,

    /// <summary>监管者选择天赋。</summary>
    PickHunTalent,

    /// <summary>分配角色（求生者选择"谁用哪个角色"）。</summary>
    DistributeChara,

    /// <summary>结束引导（neo-bpsys 里有这一步；默认规则里不用）。</summary>
    EndGuidance,
}

/// <summary>步骤 / 记录属于哪个半场。</summary>
public enum MatchHalf
{
    /// <summary>上半场（地图相关步骤只在这里，见 <see cref="MatchRuleSet.Validate"/>）。</summary>
    Upper,

    /// <summary>下半场（与上半场同一张地图，所以没有地图步骤）。</summary>
    Lower,
}

/// <summary>
/// 一个步骤的执行方。用户要求的"操作方（队伍1/队伍2；求生方/监管方）"就是
/// <see cref="MatchStep.Actor"/>（队伍1/队伍2）**加上** <see cref="MatchStep.Camp"/>（求生方/监管方）。
/// </summary>
public enum MatchActor
{
    /// <summary>本步不指定某一支队伍（例如"选择阵营"这一步本身就是给两队分阵营的）。</summary>
    None,

    /// <summary>
    /// 由**当前处于 <see cref="MatchStep.Camp"/> 阵营的那支队伍**执行。
    /// 默认规则里的角色 BP 步骤都是这一种：每个 BO 谁打求生、谁打监管由"选择阵营"那一步决定
    /// （阵营每个 BO 都会换，所以规则里不能写死队伍1/队伍2）。
    /// </summary>
    Any,

    /// <summary>队伍1（<see cref="PreMatchInfo.Team1"/>）。</summary>
    Home,

    /// <summary>队伍2（<see cref="PreMatchInfo.Team2"/>）。</summary>
    Away,
}

/// <summary>枚举的中文说法（界面 / 提示文字用）。</summary>
public static class MatchLabels
{
    /// <summary>步骤行为的中文名。</summary>
    public static string Label(this MatchStepAction action) => action switch
    {
        MatchStepAction.None => "空步骤",
        MatchStepAction.BanMap => "禁用地图",
        MatchStepAction.PickMap => "选择地图",
        MatchStepAction.PickCamp => "选择阵营",
        MatchStepAction.BanSur => "禁用求生角色",
        MatchStepAction.BanHun => "禁用监管角色",
        MatchStepAction.PickSur => "选择求生角色",
        MatchStepAction.PickHun => "选择监管角色",
        MatchStepAction.PickSurTalent => "求生者选择天赋",
        MatchStepAction.PickHunTalent => "监管者选择天赋",
        MatchStepAction.DistributeChara => "分配角色",
        _ => "结束引导",
    };

    /// <summary>这一种步骤是不是"地图步骤"（只允许出现在上半场）。</summary>
    public static bool IsMapAction(this MatchStepAction action)
        => action is MatchStepAction.BanMap or MatchStepAction.PickMap;

    /// <summary>这一种步骤是不是"ban 角色的动作"。</summary>
    public static bool IsCharacterBan(this MatchStepAction action)
        => action is MatchStepAction.BanSur or MatchStepAction.BanHun;

    /// <summary>这一种步骤是不是"选择角色"（会进全局禁用的就是这些，见 <see cref="MatchStep.CountsToGlobalBan"/>）。</summary>
    public static bool IsCharacterPick(this MatchStepAction action)
        => action is MatchStepAction.PickSur or MatchStepAction.PickHun;

    /// <summary>这一种步骤涉及的角色属于哪个阵营（<c>null</c> = 不针对某个阵营，例如地图与选阵营）。</summary>
    public static PlayerCamp? CharacterCamp(this MatchStepAction action) => action switch
    {
        MatchStepAction.BanSur or MatchStepAction.PickSur or MatchStepAction.PickSurTalent => PlayerCamp.Sur,
        MatchStepAction.BanHun or MatchStepAction.PickHun or MatchStepAction.PickHunTalent => PlayerCamp.Hun,
        _ => null,
    };

    /// <summary>半场的中文名。</summary>
    public static string Label(this MatchHalf half) => half == MatchHalf.Upper ? "上半场" : "下半场";

    /// <summary>执行方的中文名。</summary>
    public static string Label(this MatchActor actor) => actor switch
    {
        MatchActor.Home => "队伍1",
        MatchActor.Away => "队伍2",
        MatchActor.Any => "该阵营队伍",
        _ => "不指定队伍",
    };

    /// <summary>阵营的中文名。</summary>
    public static string Label(this PlayerCamp camp) => camp == PlayerCamp.Sur ? "求生方" : "监管方";

    /// <summary>被 ban/pick 的角色属于哪个阵营时的说法（"求生角色" / "监管角色"）。</summary>
    public static string CharacterLabel(this PlayerCamp camp) => camp == PlayerCamp.Sur ? "求生角色" : "监管角色";

    /// <summary>overlay 地图卡底部的说法（1.0.63 起卡片仍写"求生者 / 监管者"）。</summary>
    public static string MapCardCampLabel(this PlayerCamp camp) => camp == PlayerCamp.Sur ? "求生者" : "监管者";

    /// <summary>选图 / ban 图队伍的中文说法（"队伍1" / "队伍2"；没指定时"未指定"）。</summary>
    public static string OwnerLabel(this MatchActor actor) => actor switch
    {
        MatchActor.Home => "队伍1",
        MatchActor.Away => "队伍2",
        _ => "未指定",
    };
}

/// <summary>
/// **地图 BP 的队伍归属派生（1.0.63）**：选图步骤带队伍（<see cref="MatchStepAction.PickMap"/> 的
/// <see cref="MatchStep.Actor"/> = 队伍1 / 队伍2），**ban 图队伍 = 选图队伍的对方**（不单独存）。
///
/// <para>派生链：规则（<see cref="MatchBoDefinition.MapPickActor"/> / <see cref="MatchBoDefinition.MapBanActor"/>）
/// → 队伍序号（<see cref="TeamIndexOf"/>：0 = 队伍1、1 = 队伍2）
/// → 本半场阵营（<see cref="CampOf(MatchHalfRecord?, int)"/>：读 <see cref="MatchHalfRecord.Home"/> /
/// <see cref="MatchHalfRecord.Away"/> 的 <see cref="MatchTeamHalf.Camp"/>）→ 求生者 / 监管者归属。
/// overlay 地图卡与主窗口「选图 / 禁用地图」按钮都用这一套，**不再按"pick = 队伍1、ban = 队伍2"近似**。</para>
/// </summary>
public static class MapBpOwnership
{
    /// <summary>对方队伍：队伍1 ↔ 队伍2；未指定 / 由阵营决定原样返回（派生不出对方）。</summary>
    public static MatchActor Opponent(this MatchActor actor) => actor switch
    {
        MatchActor.Home => MatchActor.Away,
        MatchActor.Away => MatchActor.Home,
        _ => MatchActor.None,
    };

    /// <summary>队伍序号：队伍1 = 0、队伍2 = 1；派生不出队伍时 -1。</summary>
    public static int TeamIndexOf(this MatchActor actor) => actor switch
    {
        MatchActor.Home => 0,
        MatchActor.Away => 1,
        _ => -1,
    };

    /// <summary>队伍序号 → 操作方（0 = 队伍1、1 = 队伍2；其它 → 未指定）。</summary>
    public static MatchActor ActorForTeamIndex(int teamIndex) => teamIndex switch
    {
        0 => MatchActor.Home,
        1 => MatchActor.Away,
        _ => MatchActor.None,
    };

    /// <summary>
    /// 某支队伍在**本半场**打哪个阵营（0 = 队伍1 / 1 = 队伍2）。<paramref name="record"/> 为 null
    /// （赛程还没有这个半场）或序号非法时返回 <c>null</c> —— 调用方据此退回"只写队伍名、不写阵营"。
    /// </summary>
    public static PlayerCamp? CampOf(MatchHalfRecord? record, int teamIndex) => record == null
        ? null
        : teamIndex == 0 ? record.Home.Camp
        : teamIndex == 1 ? record.Away.Camp
        : null;

    /// <summary>操作方 → 本半场阵营（同上，按 <see cref="MatchActor"/> 取）。</summary>
    public static PlayerCamp? CampOf(MatchHalfRecord? record, MatchActor actor)
        => CampOf(record, actor.TeamIndexOf());

    /// <summary>
    /// 一句话归属："队伍1 选图 / 队伍2 禁用"（派生不出队伍时是空串）。
    /// 主窗口按钮状态栏、自检探针共用。
    /// </summary>
    public static string OwnershipText(MatchActor pickActor)
    {
        MatchActor banActor = pickActor.Opponent();
        if (pickActor.TeamIndexOf() < 0 || banActor.TeamIndexOf() < 0) return string.Empty;
        return $"{pickActor.OwnerLabel()} 选图 / {banActor.OwnerLabel()} 禁用";
    }
}

/// <summary>
/// 引导流程里的一个步骤。
///
/// <para>**它要能表达**（用户逐条要求）：执行顺序（= 它在 <see cref="MatchBoDefinition.Steps"/> 里的下标）、
/// 操作方（<see cref="Actor"/> 队伍1/队伍2 + <see cref="Camp"/> 求生方/监管方）、数量/槽位数
/// （<see cref="Count"/>）、计时秒数（<see cref="Seconds"/>，<c>null</c> = 不计时）、
/// 是否进入全局禁用（<see cref="CountsToGlobalBan"/>）。</para>
///
/// <para>**顺序 = 数组顺序**，界面拖动卡片改的就是数组顺序（<see cref="MatchBoDefinition.MoveStep"/>）。</para>
/// </summary>
public sealed class MatchStep : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private MatchStepAction _action;
    private MatchHalf _half = MatchHalf.Upper;
    private MatchActor _actor = MatchActor.Any;
    private PlayerCamp? _camp;
    private int _count = 1;
    private int? _seconds;
    private bool _countsToGlobalBan;

    /// <summary>稳定 id（拖顺序 / 改名都不变；界面用它做选中与拖动的标识）。</summary>
    public string Id
    {
        get => _id;
        set => Set(ref _id, value ?? string.Empty);
    }

    /// <summary>步骤行为（与 neo-bpsys 的 <c>GameAction</c> 同名同序）。</summary>
    public MatchStepAction Action
    {
        get => _action;
        set
        {
            if (!Set(ref _action, value)) return;
            Raise(nameof(IsMapStep));
            Raise(nameof(Display));
        }
    }

    /// <summary>属于上半场还是下半场。**地图步骤只允许在上半场**（下半场与上半场同图）。</summary>
    public MatchHalf Half
    {
        get => _half;
        set
        {
            if (Set(ref _half, value)) Raise(nameof(Display));
        }
    }

    /// <summary>
    /// 操作方是哪一支队伍（队伍1 / 队伍2 / 由阵营决定 / 不指定）。
    /// **地图步骤的写法（1.0.63）**：<see cref="MatchStepAction.PickMap"/> 必须写队伍1 / 队伍2
    /// （= **哪支队伍选图**）；<see cref="MatchStepAction.BanMap"/> 保持 <see cref="MatchActor.None"/>
    /// —— ban 图队伍由"选图队伍的对方"派生（见 <see cref="MapBpOwnership.Opponent"/>），不再单独存。
    /// 两者的 <see cref="Camp"/> 都必须是 <c>null</c>；写法不对由 <see cref="MatchRuleSet.Validate"/> 兜住。
    /// </summary>
    public MatchActor Actor
    {
        get => _actor;
        set
        {
            if (Set(ref _actor, value)) Raise(nameof(Display));
        }
    }

    /// <summary>
    /// 操作方处于哪个阵营：<see cref="PlayerCamp.Hun"/> = "监管方"（<see cref="MatchStepAction.BanSur"/> 就是监管方 ban 求生角色），
    /// <see cref="PlayerCamp.Sur"/> = "求生方"；<c>null</c> = 本步不针对某个阵营（地图 / 选阵营）。
    /// </summary>
    public PlayerCamp? Camp
    {
        get => _camp;
        set
        {
            if (Set(ref _camp, value)) Raise(nameof(Display));
        }
    }

    /// <summary>数量 / 槽位数（例如"监管者 ban 两名求生"就是 <c>Count = 2</c>）。</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (Set(ref _count, value)) Raise(nameof(Display));
        }
    }

    /// <summary>计时秒数；<c>null</c> = 不计时（沿用 neo-bpsys 的写法：地图与选阵营那几步的 Time 就是 null）。</summary>
    public int? Seconds
    {
        get => _seconds;
        set
        {
            if (Set(ref _seconds, value)) Raise(nameof(Display));
        }
    }

    /// <summary>
    /// 这一步选中的角色是否进入"选择它的那支队伍的该阵营全局禁用"（RULE：前四个 BO 双方所选的角色都进）。
    /// 默认规则里只有 <see cref="MatchStepAction.PickSur"/> / <see cref="MatchStepAction.PickHun"/> 是 <c>true</c>。
    /// </summary>
    public bool CountsToGlobalBan
    {
        get => _countsToGlobalBan;
        set
        {
            if (Set(ref _countsToGlobalBan, value)) Raise(nameof(Display));
        }
    }

    /// <summary>是不是地图步骤（界面据此把"地图"那一栏置灰，见 <see cref="MatchRuleSet.Validate"/>）。</summary>
    [JsonIgnore]
    public bool IsMapStep => Action.IsMapAction();

    /// <summary>界面卡片上的一行说明。</summary>
    [JsonIgnore]
    public string Display
    {
        get
        {
            var parts = new List<string> { Half.Label(), Actor.Label(), Action.Label() };

            if (Camp.HasValue) parts.Add($"（{Camp.Value.Label()}）");
            parts.Add($"×{Count}");
            parts.Add(Seconds.HasValue ? $"· {Seconds.Value} 秒" : "· 不计时");
            if (CountsToGlobalBan) parts.Add("· 计入全局禁用");

            return string.Join(" ", parts);
        }
    }

    public override string ToString() => Display;

    /// <summary>拷一份（id 一起拷）。</summary>
    public MatchStep Clone() => new()
    {
        Id = Id,
        Action = Action,
        Half = Half,
        Actor = Actor,
        Camp = Camp,
        Count = Count,
        Seconds = Seconds,
        CountsToGlobalBan = CountsToGlobalBan,
    };
}

/// <summary>
/// 一份 BO 定义：一个 BO（一局）的引导步骤，**上半场与下半场的步骤都在同一个数组里**，
/// 靠每个步骤的 <see cref="MatchStep.Half"/> 区分（数组顺序 = 整个 BO 的执行顺序）。
///
/// <para>**每 BO 的地图 ban 数量 = 这个 BO 里 <see cref="MatchStepAction.BanMap"/> 步骤的个数**
/// （用户已确认：不引入"张数"字段；所以 BO1 放 2 个 BanMap 步骤，BO4/BO5/BO6 一个都不放）。
/// **选图步骤带队伍归属（1.0.63）**：<see cref="MatchStepAction.PickMap"/> 的
/// <see cref="MatchStep.Actor"/> = 队伍1 / 队伍2（归属取赛前信息的「地图选图方」；内置默认规则是队伍1），ban 图队伍 = 选图队伍的对方
/// （见 <see cref="MapPickActor"/> / <see cref="MapBanActor"/>）；地图步骤的 <see cref="MatchStep.Camp"/>
/// 一律是 <c>null</c>，ban 步骤自己**不存队伍**。</para>
/// </summary>
public sealed class MatchBoDefinition : ObservableObject
{
    public MatchBoDefinition(int number = 1)
    {
        _number = number;

        // 步骤增删、以及**某一步自己被改**（换类型、改数量…）都要让 BO 的推导属性
        // （步骤数、地图 ban 步骤数）重新抛一次通知 —— 界面上显示的"地图 ban 数"才不会停在旧值。
        Steps.CollectionChanged += OnStepsChanged;
    }

    private int _number;

    /// <summary>第几个 BO（1 起；界面上显示为 <c>BO1</c>…）。</summary>
    public int Number
    {
        get => _number;
        set
        {
            if (Set(ref _number, value)) Raise(nameof(Name));
        }
    }

    /// <summary>引导步骤，**数组顺序就是执行顺序**（上半场 / 下半场混在一起，按 <see cref="MatchStep.Half"/> 区分）。</summary>
    public ObservableCollection<MatchStep> Steps { get; } = new();

    /// <summary>BO 的名字（<c>BO1</c>…）。</summary>
    [JsonIgnore]
    public string Name => $"BO{Number}";

    /// <summary>步骤总数。</summary>
    [JsonIgnore]
    public int StepCount => Steps.Count;

    /// <summary>上半场的地图 ban 步骤个数（= 这个 BO 的地图 ban 数量）。</summary>
    [JsonIgnore]
    public int MapBanStepCount => StepsOf(MatchHalf.Upper).Count(s => s.Action == MatchStepAction.BanMap);

    /// <summary>
    /// 这个 BO 的**选图步骤**（上半场第一个 <see cref="MatchStepAction.PickMap"/>；没有 = null）。
    /// 选图队伍的归属就写在它的 <see cref="MatchStep.Actor"/> 上。
    /// </summary>
    [JsonIgnore]
    public MatchStep? MapPickStep
        => StepsOf(MatchHalf.Upper).FirstOrDefault(s => s.Action == MatchStepAction.PickMap);

    /// <summary>
    /// **哪支队伍选图**（1.0.63）：取选图步骤的 <see cref="MatchStep.Actor"/>（队伍1 / 队伍2）。
    /// 没有选图步骤的 BO（例如手删了这一步）按默认**队伍1**处理 —— ban 图仍有归属、界面不空转；
    /// 选图步骤写了"不指定 / 由阵营决定"（非法写法）时原样返回，由 <see cref="MatchRuleSet.Validate"/> 判错。
    /// </summary>
    [JsonIgnore]
    public MatchActor MapPickActor => MapPickStep is { } step ? step.Actor : MatchActor.Home;

    /// <summary>
    /// **哪支队伍 ban 图**（1.0.63）：= 选图队伍的对方（<see cref="MapBpOwnership.Opponent"/>）。
    /// ban 步骤自己**不存队伍**，所以这是唯一来源。
    /// </summary>
    [JsonIgnore]
    public MatchActor MapBanActor => MapPickActor.Opponent();

    /// <summary>某个半场的步骤（按执行顺序）。</summary>
    public IEnumerable<MatchStep> StepsOf(MatchHalf half) => Steps.Where(s => s.Half == half);

    /// <summary>某个半场里某一种步骤的个数。</summary>
    public int CountSteps(MatchStepAction action, MatchHalf half)
        => StepsOf(half).Count(s => s.Action == action);

    /// <summary>某个半场里某一种步骤的 <see cref="MatchStep.Count"/> 之和（例：求生方一共选了几个角色）。</summary>
    public int SumCount(MatchStepAction action, MatchHalf half)
        => StepsOf(half).Where(s => s.Action == action).Sum(s => Math.Max(0, s.Count));

    /// <summary>某个步骤在数组里的下标（找不到 = -1）。**顺序就是数组顺序**，界面拖动改的就是它。</summary>
    public int IndexOf(MatchStep? step) => step == null ? -1 : Steps.IndexOf(step);

    /// <summary>拖动排序：把第 <paramref name="fromIndex"/> 个挪到 <paramref name="toIndex"/>。</summary>
    public bool MoveStep(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Steps.Count) return false;
        toIndex = Math.Clamp(toIndex, 0, Steps.Count - 1);
        if (fromIndex == toIndex) return false;

        Steps.Move(fromIndex, toIndex);
        return true;
    }

    /// <summary>拖动排序：把某个步骤上移 / 下移 <paramref name="delta"/> 位（界面上的"上移/下移"按钮）。</summary>
    public bool MoveStep(MatchStep? step, int delta)
    {
        int index = IndexOf(step);
        return index >= 0 && MoveStep(index, index + delta);
    }

    /// <summary>加一步（返回加进去的那一步，便于链式设置）。</summary>
    public MatchStep Add(
        MatchStepAction action,
        MatchHalf half,
        MatchActor actor = MatchActor.Any,
        PlayerCamp? camp = null,
        int count = 1,
        int? seconds = null,
        bool countsToGlobalBan = false)
    {
        var step = new MatchStep
        {
            Action = action,
            Half = half,
            Actor = actor,
            Camp = camp,
            Count = count,
            Seconds = seconds,
            CountsToGlobalBan = countsToGlobalBan,
        };

        Steps.Add(step);
        return step;
    }

    /// <summary>逐条可读的问题（空列表 = 没问题）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        foreach (var step in Steps)
        {
            if (step.Count < 0) errors.Add($"{Name} 的「{step.Display}」数量为负");
            if (step.Seconds is < 0) errors.Add($"{Name} 的「{step.Display}」计时为负");
        }

        return errors;
    }

    /// <summary>拷一份（深拷步骤）。</summary>
    public MatchBoDefinition Clone()
    {
        var copy = new MatchBoDefinition(Number);
        foreach (var step in Steps) copy.Steps.Add(step.Clone());
        return copy;
    }

    public override string ToString() => $"{Name}（{StepCount} 步，地图 ban {MapBanStepCount}）";

    /// <summary>步骤数量之类是由 <see cref="Steps"/> 推出来的，改了就得让订阅者知道。</summary>
    private void RaiseDerived()
    {
        Raise(nameof(StepCount));
        Raise(nameof(MapBanStepCount));
        Raise(nameof(MapPickStep));
        Raise(nameof(MapPickActor));
        Raise(nameof(MapBanActor));
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (MatchStep step in e.OldItems) step.PropertyChanged -= OnStepChanged;

        if (e.NewItems != null)
            foreach (MatchStep step in e.NewItems) step.PropertyChanged += OnStepChanged;

        RaiseDerived();
    }

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e) => RaiseDerived();
}

/// <summary>
/// "这个 BO 定义在第几局用到、是不是加赛"。
/// 由 <see cref="MatchRuleSet.BuildUsage"/> 按 <see cref="PreMatchInfo.BestOf"/> 裁出来，**不落盘**
/// （它是赛制推导的结果，不是规则本身）。
/// </summary>
public sealed class MatchBoUsage
{
    public MatchBoUsage(MatchBoDefinition bo, int gameNumber, bool isTiebreak)
    {
        Bo = bo;
        GameNumber = gameNumber;
        IsTiebreak = isTiebreak;
    }

    /// <summary>用到的 BO 定义。</summary>
    public MatchBoDefinition Bo { get; }

    /// <summary>第几局（1 起）。</summary>
    public int GameNumber { get; }

    /// <summary>这一局是不是加赛（RULE：BO 数 ≤ 5 时按数量删除，多出来的那份定义当加赛）。</summary>
    public bool IsTiebreak { get; }

    /// <summary>界面文案："第 4 局（BO4 · 加赛）"。</summary>
    public string Label => $"第{GameNumber}局（{Bo.Name}{(IsTiebreak ? " · 加赛" : string.Empty)}）";

    public override string ToString() => Label;
}

/// <summary>
/// 规则：一串 <see cref="MatchBoDefinition"/>（每个 BO 的引导步骤），存在
/// <c>%APPDATA%\AiD\rules.json</c>（见 <see cref="MatchRulesFile"/>）。
///
/// <para>**1.0.17 起与角色 / 地图池解耦**：池子单独存在 <see cref="AppPaths.GamePoolsPath"/>
/// （<c>pools.json</c>，见 <see cref="MatchPoolsFile"/>），本类不再持有 <see cref="GamePools"/>。
/// 两个文件各自独立读写：只改规则不会碰 pools.json，只改池子也不会碰 rules.json。</para>
///
/// <para>**这是给其它组件读的单一来源**：界面上的编辑动作只是往这里写值，别的组件读模型属性即可
/// （与 <see cref="PreMatchInfo.BestOf"/> 同一套做法）；
/// 所有状态都在模型上、都会抛 <c>PropertyChanged</c>，**不存在"只放在界面控件里"的状态**。</para>
///
/// <para>**BO 数裁剪**（用户已确认，沿用 RULE）：<see cref="PreMatchInfo.BestOf"/> = 1/3/5 决定实际用几个 BO 定义 ——
/// BO1 用前 2 个（第 2 个当加赛）、BO3 用前 4 个（第 4 个当加赛）、**BO5 用前 6 个（第 6 份当加赛）**。
/// 理由（RULE 原文）："如果 BO 数 ≤ 5，则按照数量删除，如 BO3 则只应用到前四个 BO，因为可能有加赛"。
/// 所以内置默认规则的定义池是 **BO1…BO6**（BO6 = BO5 赛制的加赛局）。见 <see cref="CreateDefault"/> /
/// <see cref="BuildUsage"/>。</para>
/// </summary>
public sealed class MatchRuleSet : ObservableObject
{
    /// <summary>算全局禁用容量时看前几个 BO（RULE："前四个 BO 所有角色都进入…全局禁用"）。</summary>
    public const int GlobalBanBoSpan = 4;

    /// <summary>
    /// 一个 BO 里"每个阵营的槽位数" —— 也就是全局禁用条目排序键
    /// <c>BO序号 × 4 + 槽位号</c> 里的那个 4（用户明确给出的公式，见 <see cref="GlobalBanBucket.Insert"/>）。
    /// </summary>
    public const int SlotsPerBo = 4;

    /// <summary>2.2.8：默认地图全局禁用容量（= 默认地图池数量；实际重建时按池子里的地图数对齐）。</summary>
    public const int DefaultMapGlobalBanCapacity = 9;

    /// <summary>全局禁用容量的默认值（RULE 前四个 BO 算出来的，见 <see cref="GlobalBanCapacity"/> 的算式）。</summary>
    public const int DefaultGlobalBanSurvivors = 16;

    /// <summary>监管方全局禁用容量的默认值。</summary>
    public const int DefaultGlobalBanHunters = 4;

    private string _name;

    public MatchRuleSet(string? name = null)
    {
        _name = string.IsNullOrWhiteSpace(name) ? "未命名规则" : name!;

        // 某个 BO 变了，就在规则这一层再抛一次通知：订阅 MatchRuleSet 的组件（状态栏、顶栏）
        // 不用逐个去订阅六个 BO。**池子不在这里**（1.0.17 起由 GamePools 自己抛）。
        Bos.CollectionChanged += OnBosChanged;
    }

    /// <summary>规则名（界面上显示，例如"默认规则（RULE.docx）"）。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    /// <summary>每个 BO 的引导步骤定义（**数组顺序 = BO 的顺序**，裁剪时按顺序取前几个）。</summary>
    public ObservableCollection<MatchBoDefinition> Bos { get; } = new();

    /// <summary>BO 定义的个数。</summary>
    [JsonIgnore]
    public int BoCount => Bos.Count;

    // ---------------------------------------------------------------- 默认规则（按 RULE.docx 生成）

    /// <summary>
    /// 内置默认规则：**按 <c>RULE.docx</c> 的逐 BO 描述生成 BO1…BO6**（定义池 6 份，
    /// BO6 = BO5 赛制的加赛局；BO2 = BO1 赛制的加赛、BO4 = BO3 赛制的加赛）。
    /// **不含池子**（1.0.17 起池子由 <see cref="GamePools.CreateDefault"/> 单独提供，落 pools.json）。
    /// </summary>
    public static MatchRuleSet CreateDefault()
    {
        var rules = new MatchRuleSet("默认规则（RULE.docx）");

        // RULE.docx 的逐 BO 描述（原文见该文档的"以下是一份默认的规则"一节）：
        //   BO1：禁用 2 张地图，选择一张地图；监管者 ban 两名，然后求生者选择两名，
        //        监管 ban 一名求生角色，求生选择一名角色，监管 ban 一名求生角色，求生选择一名角色。
        //   BO2：禁用 1 张地图，选择一张地图；……求生者 ban 一名监管者角色，……
        //   BO3：禁用 1 张地图，选择一张地图；……求生者 ban 两名监管者角色，……
        //   BO4：不禁用地图，选择一张地图；……（其余同 BO3）
        //   BO5：不禁用地图，选择一张地图；……（其余同 BO3）
        //   BO6：**BO5 赛制的加赛局**（RULE："BO 数 ≤ 5 时按数量删除…因为可能有加赛" →
        //        BO3 用前 4 份、BO5 用前 6 份），与 BO4/BO5 同族：不用 ban 地图、
        //        求生方 ban 两名监管者角色、每个半场求生选 4 个 + 监管选 1 个。
        // 地图步骤（1.0.63）：**选图带队伍、ban 图由选图对方派生**。内置默认规则统一给"队伍1 选图"
        // （ban 图 = 队伍2），所以这里只描述"几张地图 ban"；真正的归属由赛前信息的「地图选图方」决定
        // （1.0.65），BuildDefaultBo 只写一个合法的初值。
        (int MapBans, int HunBans)[] specs =
        [
            (2, 0),   // BO1
            (1, 1),   // BO2
            (1, 2),   // BO3
            (0, 2),   // BO4：不禁用地图
            (0, 2),   // BO5：不禁用地图
            (0, 2),   // BO6：BO5 赛制的加赛局（与 BO4/BO5 同族）
        ];

        for (int i = 0; i < specs.Length; i++)
            rules.Bos.Add(BuildDefaultBo(i + 1, specs[i].MapBans, specs[i].HunBans));

        return rules;
    }

    /// <summary>
    /// 造一个 BO 的默认步骤（上半场 / 下半场都造，下半场没有地图步骤）。
    /// **默认地图归属：队伍1 选图、队伍2 ban 图**（ban 图由"选图队伍的对方"派生，
    /// ban 步骤本身保持 <see cref="MatchActor.None"/>）；1.0.65 起归属由**赛前信息**的
    /// 「地图选图方」互斥选项决定（这里只是内置默认值的初值）；角色步骤的顺序里
    /// **求生者选择天赋在监管选择角色之前** —— 按 neo-bpsys 顺序（用户指定）。
    /// </summary>
    private static MatchBoDefinition BuildDefaultBo(int number, int mapBans, int hunBans)
    {
        var bo = new MatchBoDefinition(number);

        foreach (var half in new[] { MatchHalf.Upper, MatchHalf.Lower })
        {
            // RULE 第 0 步：对阵双方选择（谁打求生、谁打监管）。下半场也要选 —— 阵营轮换是手动的，
            // 程序不会自动换边（用户已确认），所以每个半场都有这一步让用户自己定。
            bo.Add(MatchStepAction.PickCamp, half, MatchActor.None, null, 1, null, false);

            // RULE 第 1 步：地图。**只在上半场**（下半场与上半场同一张图，用户已确认）。
            // **1.0.63：选图带队伍、ban 图由选图对方派生** —— 默认规则里选图队伍 = 队伍1，
            // 所以 ban 图队伍 = 队伍2（BanMap 自己不存队伍，Actor 保持 None；Camp 也是 null）。
            if (half == MatchHalf.Upper)
            {
                for (int i = 0; i < mapBans; i++)
                    bo.Add(MatchStepAction.BanMap, half, MatchActor.None, null, 1, null, false);

                // 1.0.65（用户要求）：**规则里不再有"默认选图方"** —— 内置默认一律写队伍1
                // （ban 图 = 队伍2）。真正的归属由**赛前信息**的「地图选图方」互斥选项决定：
                // 打开工程 / 切换选项时由 MatchRuleSet.ApplyMapPickTeam 同步到每个 BO 的这一步。
                bo.Add(MatchStepAction.PickMap, half, MatchActor.Home, null, 1, null, false);
            }

            // RULE 第 2 步：角色选择。顺序照抄 RULE 原文：
            //   监管者 ban 两名 → 求生者 ban N 名监管者角色 → 求生者选择两名 → 监管 ban 一名 → 求生选一名
            //   → 监管 ban 一名 → 求生选一名 → 求生选择使用角色的选手。
            bo.Add(MatchStepAction.BanSur, half, MatchActor.Any, PlayerCamp.Hun, 2, 60, false);
            if (hunBans > 0)
                bo.Add(MatchStepAction.BanHun, half, MatchActor.Any, PlayerCamp.Sur, hunBans, 60, false);
            bo.Add(MatchStepAction.PickSur, half, MatchActor.Any, PlayerCamp.Sur, 2, 60, true);
            bo.Add(MatchStepAction.BanSur, half, MatchActor.Any, PlayerCamp.Hun, 1, 30, false);
            bo.Add(MatchStepAction.PickSur, half, MatchActor.Any, PlayerCamp.Sur, 1, 30, true);
            bo.Add(MatchStepAction.BanSur, half, MatchActor.Any, PlayerCamp.Hun, 1, 30, false);
            bo.Add(MatchStepAction.PickSur, half, MatchActor.Any, PlayerCamp.Sur, 1, 30, true);
            bo.Add(MatchStepAction.DistributeChara, half, MatchActor.Any, PlayerCamp.Sur, 4, 30, false);

            // 第 3 步：天赋与监管角色的顺序 —— **按 neo-bpsys 顺序（用户指定）**：
            //   分配角色 → 求生者选择天赋 → 选择监管角色 → 监管者选择天赋
            //   （与 neo-bpsys-wpf 的 GameRule.json 的 WorkFlow 一致：PickSurTalent 在 PickHun 之前）。
            // 天赋：每名求生者 / 监管者四个天赋里最多携带两个 → Count = 2。
            bo.Add(MatchStepAction.PickSurTalent, half, MatchActor.Any, PlayerCamp.Sur, 2, 60, false);

            // 「监管选择角色」（PickHun）**保留**（用户明确要求不要删）。
            bo.Add(MatchStepAction.PickHun, half, MatchActor.Any, PlayerCamp.Hun, 1, 30, true);

            bo.Add(MatchStepAction.PickHunTalent, half, MatchActor.Any, PlayerCamp.Hun, 2, 40, false);
        }

        return bo;
    }

    // ---------------------------------------------------------------- 查询

    /// <summary>按 BO 序号（1 起）取定义；找不到返回 null。</summary>
    public MatchBoDefinition? Bo(int number) => Bos.FirstOrDefault(b => b.Number == number);

    /// <summary>某个 BO 的某一个半场的步骤（按执行顺序）。</summary>
    public IEnumerable<MatchStep> StepsOf(int boNumber, MatchHalf half)
        => Bo(boNumber)?.StepsOf(half) ?? [];

    /// <summary>
    /// 第 <paramref name="boNumber"/> 局**哪支队伍选图**（1.0.63；找不到这个 BO 定义时 =
    /// <see cref="MatchActor.None"/>）。overlay 快照与主窗口按钮都从这里取，不自己猜队伍。
    /// </summary>
    public MatchActor MapPickActor(int boNumber) => Bo(boNumber)?.MapPickActor ?? MatchActor.None;

    /// <summary>第 <paramref name="boNumber"/> 局**哪支队伍 ban 图** = 选图队伍的对方（1.0.63）。</summary>
    public MatchActor MapBanActor(int boNumber) => Bo(boNumber)?.MapBanActor ?? MatchActor.None;

    /// <summary>
    /// **把所有 BO 的选图步骤统一成同一支队伍**（1.0.65）：赛前信息的「地图选图方」是唯一来源，
    /// 切换选项 / 打开工程时由调用方同步一次。ban 图步骤**不写队伍**（= 选图对方，派生）。
    ///
    /// <para>返回真正改动过的选图步骤数（没有选图步骤的 BO 跳过；<paramref name="actor"/> 不是
    /// 队伍1/队伍2 时什么都不改、返回 0）。**只改内存**，不读写任何文件。</para>
    /// </summary>
    public int ApplyMapPickTeam(MatchActor actor)
    {
        if (actor is not (MatchActor.Home or MatchActor.Away)) return 0;

        int changed = 0;
        foreach (var bo in Bos)
        {
            var step = bo.MapPickStep;
            if (step == null || step.Actor == actor) continue;

            step.Actor = actor;
            changed++;
        }

        return changed;
    }

    /// <summary>只改某一个 BO 的选图步骤（赛前准备按 BO 分别设置）。</summary>
    public bool ApplyMapPickTeamToBo(int boNumber, MatchActor actor)
    {
        if (actor is not (MatchActor.Home or MatchActor.Away)) return false;
        var step = Bo(boNumber)?.MapPickStep;
        if (step == null || step.Actor == actor) return false;
        step.Actor = actor;
        Raise(nameof(MapPickActor));
        return true;
    }

    // ---------------------------------------------------------------- BO 数裁剪（加赛）

    /// <summary>把 <paramref name="bestOf"/> 夹到合法值（1/3/5，居中向大取），与 <see cref="PreMatchInfo.BestOf"/> 同一套规则。</summary>
    public static int ClampBestOf(int bestOf)
        => PreMatchInfo.LegalBestOfValues.Where(v => v >= bestOf).DefaultIfEmpty(PreMatchInfo.LegalBestOfValues[^1]).First();

    /// <summary>
    /// 实际要用几个 BO 定义：<c>BestOf + 1</c>（多出来的那一局是加赛），但没有那么多定义时就用满为止。
    /// 于是（内置默认规则的定义池有 BO1…BO6）：BO1 → 2 个、BO3 → 4 个、**BO5 → 6 个**。
    /// </summary>
    public int UsedBoCount(int bestOf)
        => Bos.Count == 0 ? 0 : Math.Min(ClampBestOf(bestOf) + 1, Bos.Count);

    /// <summary>第 <paramref name="gameNumber"/> 局（1 起）是不是加赛。</summary>
    public bool IsTiebreakGame(int bestOf, int gameNumber)
        => gameNumber > 0 && gameNumber > ClampBestOf(bestOf);

    /// <summary>
    /// 按 <see cref="PreMatchInfo.BestOf"/> 裁出"这次比赛用到哪些 BO 定义、第几个是加赛"。
    /// 例：BO3 → 4 项，第 4 项 <see cref="MatchBoUsage.IsTiebreak"/> = <c>true</c>（RULE 的"相当于 BO4"）；
    /// BO5 → 6 项，第 6 项（BO6）是加赛。
    /// </summary>
    public IReadOnlyList<MatchBoUsage> BuildUsage(int bestOf)
    {
        var usages = new List<MatchBoUsage>();
        int games = UsedBoCount(bestOf);
        for (int i = 0; i < games; i++)
            usages.Add(new MatchBoUsage(Bos[i], i + 1, IsTiebreakGame(bestOf, i + 1)));

        return usages;
    }

    // ---------------------------------------------------------------- 全局禁用容量

    /// <summary>
    /// 某个阵营的全局禁用容量。
    ///
    /// <para>**1.0.17 起名额（16 / 4 这种覆盖值）属于池子那份内容数据**，存在 <c>pools.json</c>
    /// （见 <see cref="GamePools.GlobalBanSurvivorsOverride"/>）。所以传了 <paramref name="pools"/> 时优先用它；
    /// 不传（或没有覆盖）就按下面的算式推导。</para>
    ///
    /// <para>**算式（写清楚，免得以后有人以为是拍脑袋定的数）**：一支队伍在一个 BO 里只打**一个**半场，
    /// 所以它在某个阵营里能"用掉"的角色数 = 该半场里这个阵营的选择次数（<see cref="MatchStepAction.PickSur"/> /
    /// <see cref="MatchStepAction.PickHun"/> 的 <see cref="MatchStep.Count"/> 之和，上/下半场取较大的那个），
    /// 再按 RULE 累加**前四个 BO**：</para>
    /// <list type="bullet">
    ///   <item>求生：每个半场 4 名求生者各选 1 个角色 → 4 × 4 个 BO = **16**；</item>
    ///   <item>监管：每个半场 1 名监管者选 1 个角色 → 1 × 4 个 BO = **4**。</item>
    /// </list>
    /// <para>规则被清空（没有任何选择步骤）时退回文档里的默认容量 <see cref="DefaultGlobalBanSurvivors"/> /
    /// <see cref="DefaultGlobalBanHunters"/>，免得容量变成 0。</para>
    /// </summary>
    public int GlobalBanCapacity(PlayerCamp camp, GamePools? pools = null)
    {
        // 界面上的「全局禁用数量」可以覆盖下面的算式结果（用户要求那两个数字可编辑）。
        // 覆盖值只改"容量"，不改"哪些角色进了禁用"（那由步骤决定）；null = 没覆盖 = 按算式推导。
        int? overridden = pools?.GlobalBanCapacityOverride(camp);
        if (overridden.HasValue) return Math.Max(0, overridden.Value);

        return DerivedGlobalBanCapacity(camp);
    }

    /// <summary>
    /// **只按规则步骤算式推导**的全局禁用容量（不读 pools.json 的覆盖值）。
    /// 默认规则：求生 16 / 监管 4。
    /// </summary>
    public int DerivedGlobalBanCapacity(PlayerCamp camp)
    {
        var action = camp == PlayerCamp.Sur ? MatchStepAction.PickSur : MatchStepAction.PickHun;

        int total = 0;
        for (int i = 0; i < GlobalBanBoSpan && i < Bos.Count; i++)
        {
            int upper = Bos[i].SumCount(action, MatchHalf.Upper);
            int lower = Bos[i].SumCount(action, MatchHalf.Lower);
            total += Math.Max(upper, lower);
        }

        if (total > 0) return total;
        return camp == PlayerCamp.Sur ? DefaultGlobalBanSurvivors : DefaultGlobalBanHunters;
    }

    /// <summary>求生角色的（按步骤推导的）全局禁用容量（默认规则 = 16）。</summary>
    [JsonIgnore]
    public int GlobalBanSurvivors => DerivedGlobalBanCapacity(PlayerCamp.Sur);

    /// <summary>监管角色的（按步骤推导的）全局禁用容量（默认规则 = 4）。</summary>
    [JsonIgnore]
    public int GlobalBanHunters => DerivedGlobalBanCapacity(PlayerCamp.Hun);

    /// <summary>
    /// 规则里这一种步骤选中的角色是不是要进全局禁用（取规则里第一个这种步骤的
    /// <see cref="MatchStep.CountsToGlobalBan"/>；规则里没有这种步骤时按"不进"处理）。
    /// 赛程重建全局禁用列表时用它（见 <see cref="MatchSchedule.RebuildGlobalBans"/>）。
    /// </summary>
    public bool StepCountsToGlobalBan(MatchStepAction action)
        => Bos.SelectMany(b => b.Steps).FirstOrDefault(s => s.Action == action)?.CountsToGlobalBan ?? false;

    // ---------------------------------------------------------------- 校验 / 摘要 / 拷贝

    /// <summary>
    /// 逐条可读的问题（空列表 = 没问题）。**只返回文字，绝不抛异常**。
    /// 现在检查的是用户明确确认过的几条：地图步骤只在上半场、每个半场最多一个选图步骤、
    /// **选图必须指定队伍1/队伍2**（1.0.63；None / Any 都报错）、
    /// **ban 图步骤不单独存队伍**（手写成队伍1/队伍2 会报"ban 图队伍由选图对方派生"）、
    /// 地图步骤的阵营必须是空、数量/计时不能为负。
    /// **池子的校验不在这里**（1.0.17 起池子独立，见 <see cref="GamePools.Validate"/> / pools.json）。
    /// **角色步骤的团队校验也不在这里**（一个半场里两队必须分处不同阵营由 <c>MatchSchedule.Validate</c> 管），
    /// 地图步骤不参与任何团队校验。
    /// </summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        if (Bos.Count == 0) errors.Add("没有任何 BO 定义");

        foreach (var bo in Bos)
        {
            errors.AddRange(bo.Validate());

            int lowerMapSteps = bo.StepsOf(MatchHalf.Lower).Count(s => s.Action.IsMapAction());
            if (lowerMapSteps > 0)
                errors.Add($"{bo.Name} 下半场有 {lowerMapSteps} 个地图步骤（地图只在上半场，下半场与上半场同图）");

            int upperMapPicks = bo.CountSteps(MatchStepAction.PickMap, MatchHalf.Upper);
            if (upperMapPicks > 1) errors.Add($"{bo.Name} 上半场有 {upperMapPicks} 个选图步骤（每个半场最多 1 个）");

            // 地图步骤的队伍归属（1.0.63）：**选图步骤必须写队伍1 / 队伍2**（= 哪支队伍选图）；
            // **ban 图步骤不单独存队伍**（= 选图队伍的对方，派生），手写成队伍会在这里报错；
            // 两者的阵营都必须是空（地图 BP 的阵营由"这个半场这支队打什么"决定，不是步骤字段）。
            foreach (var step in bo.Steps.Where(s => s.Action.IsMapAction()))
            {
                if (step.Action == MatchStepAction.PickMap)
                {
                    if (step.Actor is not (MatchActor.Home or MatchActor.Away))
                        errors.Add($"{bo.Name} 的「{step.Display}」是选图步骤却没有指定选图队伍" +
                                   $"（当前 {step.Actor.Label()}）—— 选图必须指定队伍1/队伍2");
                }
                else if (step.Actor != MatchActor.None)
                {
                    errors.Add($"{bo.Name} 的「{step.Display}」是禁用地图步骤却指定了执行队伍" +
                               $"（{step.Actor.Label()}）—— ban 图队伍由选图对方派生，不单独指定");
                }

                if (step.Camp.HasValue)
                    errors.Add($"{bo.Name} 的「{step.Display}」是地图步骤却指定了阵营（{step.Camp.Value.Label()}）" +
                               "—— 地图步骤的阵营由本半场两队的阵营决定，不写在步骤上");
            }
        }

        return errors;
    }

    /// <summary>是否通过全部检查。</summary>
    [JsonIgnore]
    public bool IsValid => Validate().Count == 0;

    /// <summary>一句话摘要（状态栏用）。池子的摘要在 <see cref="GamePools.Describe"/>。</summary>
    public string Describe()
        => $"{Name} · {Bos.Count} 个 BO · 全局禁用容量 {GlobalBanSurvivors} 求生 / {GlobalBanHunters} 监管";

    /// <summary>拷一份（深拷所有步骤；不含池子 —— 池子由 <see cref="GamePools"/> 自己管）。</summary>
    public MatchRuleSet Clone()
    {
        var copy = new MatchRuleSet(Name);
        foreach (var bo in Bos) copy.Bos.Add(bo.Clone());
        return copy;
    }

    /// <summary>BO 定义或步骤变了 → 规则这一层的推导属性（BO 数、全局禁用容量）要重新通知。</summary>
    private void OnBosChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (MatchBoDefinition bo in e.OldItems) bo.PropertyChanged -= OnBoChanged;

        if (e.NewItems != null)
            foreach (MatchBoDefinition bo in e.NewItems) bo.PropertyChanged += OnBoChanged;

        RaiseDerived();
    }

    private void OnBoChanged(object? sender, PropertyChangedEventArgs e) => RaiseDerived();

    private void RaiseDerived()
    {
        Raise(nameof(BoCount));
        Raise(nameof(GlobalBanSurvivors));
        Raise(nameof(GlobalBanHunters));
    }

    /// <summary>把另一份规则的内容拷进本对象（保持 <see cref="Bos"/> 实例不变，便于界面绑定）。</summary>
    public void CopyFrom(MatchRuleSet other)
    {
        if (other == null) return;

        Name = other.Name;

        Bos.Clear();
        foreach (var bo in other.Bos) Bos.Add(bo.Clone());

        Raise(nameof(BoCount));
    }
}

/// <summary>
/// <c>rules.json</c> 的读写：**1.0.17 起这里只装赛制规则**（BO 定义 / 步骤 / 全局禁用规则）。
/// 角色与地图池拆到 <see cref="MatchPoolsFile"/>（<c>%APPDATA%\AiD\pools.json</c>）。
///
/// <para>**本程序独立实现**：这个文件既不是 neo-bpsys 的 <c>GameRule.json</c>，也不去读写 neo-bpsys 的任何文件。
/// 只是步骤枚举的名字与它的 <c>GameAction</c> 对齐，方便人工对照。</para>
///
/// <para>**读写都不抛异常**：文件不存在 / 内容坏了 / 是空文件 → 用内置默认规则并把可读原因写进
/// <c>notes</c>（用户明确要求"文件不存在时用默认值、不要崩"）。</para>
///
/// <para>**缺字段 ≠ 空值**（沿用本项目的既有做法，见 <c>docs/DEVELOPMENT.md</c> §14 的 0.4.4/0.4.5）：
/// DTO 里所有"文件里可能没有"的字段都用可空类型 —— 例如 <c>count</c> 缺失时保持步骤默认值，
/// 而不是被读成 0；<c>bos</c> 整个缺失时保留内置的 BO1…BO6，而不是把规则清空。</para>
///
/// <para>**老文件兼容**：老 rules.json 顶层还有 <c>pools</c>、<c>rules</c> 里还有全局禁用名额；
/// <see cref="Load(string?, out List{string}, out GamePools?)"/> 会把它们解析到 <c>legacyPools</c>，
/// 由 <see cref="DirectorProject.LoadGameRules"/> 首次加载时自动拆分落盘（原文件随后改写成"只有规则"）。</para>
/// </summary>
public static class MatchRulesFile
{
    /// <summary>默认文件名（与 <see cref="AppPaths.GameRulesPath"/> 拼在一起构成默认落点）。</summary>
    public const string DefaultFileName = "rules.json";

    /// <summary>默认落点：<c>%APPDATA%\AiD\rules.json</c>。</summary>
    public static string DefaultPath => AppPaths.GameRulesPath;

    /// <summary>
    /// 把**规则**写到 <paramref name="path"/>（默认 <see cref="DefaultPath"/>）。
    /// 1.0.17 起这里不再写 <c>pools</c>（池子在 <see cref="MatchPoolsFile"/> 里，独立文件、独立读写）。
    /// 目录不存在会自动创建；**任何失败都返回 false + 可读原因，不抛异常**。
    /// </summary>
    public static bool Save(MatchRuleSet rules, string? path, out string? error)
    {
        error = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        try
        {
            var dto = new RulesFileDto
            {
                Rules = new RuleSetDto
                {
                    Name = rules.Name,
                    Bos = rules.Bos.Select(BoDto.From).ToList(),
                },
            };

            string json = JsonSerializer.Serialize(dto, WriteOptions);
            string? directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(target, json);   // UTF-8 无 BOM
            return true;
        }
        catch (Exception ex)
        {
            error = $"写规则文件失败：{ex.Message}（{target}）";
            return false;
        }
    }

    /// <summary>写到默认落点。</summary>
    public static bool Save(MatchRuleSet rules, out string? error) => Save(rules, null, out error);

    /// <summary>
    /// 读规则。**永远返回一个可用的 <see cref="MatchRuleSet"/>**：
    /// 文件不存在 / 读坏了 → 返回内置默认规则，原因写进 <paramref name="notes"/>。
    /// </summary>
    public static MatchRuleSet Load(string? path, out List<string> notes)
        => Load(path, out notes, out _);

    /// <summary>
    /// 读规则；如果文件是**老格式**（顶层还带着 <c>pools</c>，或 <c>rules</c> 里还有全局禁用名额），
    /// 把池子解析到 <paramref name="legacyPools"/> 交给调用方（<see cref="DirectorProject"/> 首次加载时
    /// 自动拆分并落盘）。**永远返回一个可用的 <see cref="MatchRuleSet"/>**，不抛异常。
    /// </summary>
    public static MatchRuleSet Load(string? path, out List<string> notes, out GamePools? legacyPools)
    {
        notes = new List<string>();
        legacyPools = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        if (!File.Exists(target))
        {
            notes.Add($"规则文件不存在，用内置默认规则：{target}");
            return MatchRuleSet.CreateDefault();
        }

        try
        {
            string json = File.ReadAllText(target);
            var dto = JsonSerializer.Deserialize<RulesFileDto>(json, ReadOptions);
            if (dto == null)
            {
                notes.Add($"规则文件内容为空，用内置默认规则：{target}");
                return MatchRuleSet.CreateDefault();
            }

            var rules = MatchRuleSet.CreateDefault();   // 先铺默认值：文件里没写的部分就保持默认
            ApplyTo(dto, rules, notes, out legacyPools);
            return rules;
        }
        catch (Exception ex)
        {
            notes.Add($"读规则文件失败（已用内置默认规则）：{ex.Message}");
            return MatchRuleSet.CreateDefault();
        }
    }

    /// <summary>读默认落点。</summary>
    public static MatchRuleSet Load(out List<string> notes) => Load(null, out notes);

    // ---------------------------------------------------------------- 应用

    private static void ApplyTo(RulesFileDto dto, MatchRuleSet rules, List<string> notes, out GamePools? legacyPools)
    {
        legacyPools = null;

        if (!string.IsNullOrWhiteSpace(dto.Rules?.Name)) rules.Name = dto.Rules!.Name!;

        // 老格式：pools 在老 rules.json 的顶层；全局禁用名额在老文件的 rules 里。
        // 1.0.17 起这两样都属于 pools.json（名额 = 内容数据），这里先解析出来交给调用方拆分。
        bool hasLegacyQuota = dto.Rules?.GlobalBanSurvivors != null || dto.Rules?.GlobalBanHunters != null;
        if (dto.Pools != null || hasLegacyQuota)
        {
            var pools = GamePools.CreateDefault();
            dto.Pools?.ApplyTo(pools);

            if (dto.Rules?.GlobalBanSurvivors is int survivorCapacity) pools.GlobalBanSurvivorsOverride = survivorCapacity;
            if (dto.Rules?.GlobalBanHunters is int hunterCapacity) pools.GlobalBanHuntersOverride = hunterCapacity;

            legacyPools = pools;
            notes.Add("rules.json 里发现旧的 pools / 全局禁用名额；首次加载会拆分到 pools.json");
        }

        // bos 整个缺失（老文件 / 手写文件）→ 保留内置的 BO1…BO6；给了数组就整份替换（哪怕是空数组）
        if (dto.Rules?.Bos != null)
        {
            rules.Bos.Clear();
            for (int i = 0; i < dto.Rules.Bos.Count; i++)
            {
                var boDto = dto.Rules.Bos[i];
                var bo = new MatchBoDefinition(boDto.Number ?? i + 1);

                foreach (var stepDto in boDto.Steps)
                {
                    if (stepDto.Action is null or MatchStepAction.None)
                    {
                        notes.Add($"{bo.Name} 里有一个认不出来的步骤（action 缺失或为 None），已跳过");
                        continue;
                    }

                    var action = stepDto.Action.Value;

                    // 地图步骤的队伍归属（1.0.63）：**选图步骤必须带队伍**；缺字段 / 老文件里写的 None
                    // （1.0.63 之前地图步骤不存队伍）读入时**迁移成默认队伍1**并记一条 warning。
                    // ban 步骤缺字段按"不指定队伍"（None）补。文件里写明了队伍 / 阵营的**原样保留**，
                    // 交给 Validate 把"ban 图步骤塞队伍""选图写成 Any"这类手改错误判出来。
                    bool isMapStep = action.IsMapAction();
                    bool isPickMap = action == MatchStepAction.PickMap;
                    MatchActor actor = stepDto.Actor ?? (isPickMap ? MatchActor.Home
                        : isMapStep ? MatchActor.None : MatchActor.Any);

                    // 选图步骤：缺字段（旧文件 / 手写）或 1.0.63 之前存的 None 都迁移成**队伍1**，
                    // 并且**留一条可读 warning**（不静默改）。1.0.65 起规则里不再按 BO 奇偶交替：
                    // 实际选图方由赛前信息决定（打开工程时 DirectorProject.Load 会再同步一次）。
                    if (isPickMap && (stepDto.Actor is null || actor == MatchActor.None))
                    {
                        actor = MatchActor.Home;
                        notes.Add($"{bo.Name} 的选图步骤没有指定选图队伍（旧版 rules.json），" +
                                  "已按默认迁移成队伍1（ban 图 = 队伍2）；实际选图方以赛前信息为准");
                    }

                    bo.Steps.Add(new MatchStep
                    {
                        Id = string.IsNullOrWhiteSpace(stepDto.Id) ? Guid.NewGuid().ToString("N") : stepDto.Id!,
                        Action = action,
                        Half = stepDto.Half ?? MatchHalf.Upper,
                        Actor = actor,
                        Camp = stepDto.Camp,
                        Count = Math.Max(0, stepDto.Count ?? 1),
                        Seconds = stepDto.Seconds,
                        CountsToGlobalBan = stepDto.CountsToGlobalBan ?? false,
                    });
                }

                rules.Bos.Add(bo);
            }
        }

        // 读完之后把可读的问题（地图步骤跑到下半场…）一起报出来，界面直接显示
        notes.AddRange(rules.Validate().Select(e => "规则文件：" + e));
        if (legacyPools != null)
            notes.AddRange(legacyPools.Validate().Select(e => "旧 pools：" + e));
    }

    // ---------------------------------------------------------------- 序列化设置 / DTO

    private static JsonSerializerOptions WriteOptions => MatchJsonOptions.Write;

    private static JsonSerializerOptions ReadOptions => MatchJsonOptions.Read;

    /// <summary>rules.json 的顶层（新格式只写 <c>version</c> + <c>rules</c>）。</summary>
    private sealed class RulesFileDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("rules")] public RuleSetDto? Rules { get; set; }

        /// <summary>**只读**：老 rules.json 顶层的池子。新格式保存时永远为 null，不会写出去。</summary>
        [JsonPropertyName("pools")] public PoolsDto? Pools { get; set; }
    }

    private sealed class RuleSetDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }

        /// <summary>null = 文件里没有这个键（保留默认的 BO 定义）；空数组 = 用户真的把 BO 都删了。</summary>
        [JsonPropertyName("bos")] public List<BoDto>? Bos { get; set; }

        /// <summary>**只读**：老 rules.json 里的全局禁用名额，1.0.17 起迁到 pools.json。新格式不写。</summary>
        [JsonPropertyName("globalBanSurvivors")] public int? GlobalBanSurvivors { get; set; }

        /// <summary>**只读**：老 rules.json 里的监管方名额（同 <see cref="GlobalBanSurvivors"/>）。</summary>
        [JsonPropertyName("globalBanHunters")] public int? GlobalBanHunters { get; set; }
    }

    private sealed class BoDto
    {
        /// <summary>可空：缺字段时按它在数组里的位置补号（不写死成 1）。</summary>
        [JsonPropertyName("number")] public int? Number { get; set; }

        [JsonPropertyName("steps")] public List<StepDto> Steps { get; set; } = new();

        public static BoDto From(MatchBoDefinition bo) => new()
        {
            Number = bo.Number,
            Steps = bo.Steps.Select(StepDto.From).ToList(),
        };
    }

    private sealed class StepDto
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("action")] public MatchStepAction? Action { get; set; }
        [JsonPropertyName("half")] public MatchHalf? Half { get; set; }
        [JsonPropertyName("actor")] public MatchActor? Actor { get; set; }
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }

        /// <summary>可空：缺字段时保持步骤默认值（1），而不是被读成 0。</summary>
        [JsonPropertyName("count")] public int? Count { get; set; }

        /// <summary>可空：null = 不计时（地图 / 选阵营那几步本来就没有计时）。</summary>
        [JsonPropertyName("seconds")] public int? Seconds { get; set; }

        [JsonPropertyName("globalBan")] public bool? CountsToGlobalBan { get; set; }

        public static StepDto From(MatchStep step) => new()
        {
            Id = step.Id,
            Action = step.Action,
            Half = step.Half,
            Actor = step.Actor,
            Camp = step.Camp,
            Count = step.Count,
            Seconds = step.Seconds,
            CountsToGlobalBan = step.CountsToGlobalBan,
        };
    }
}
/// <summary>
/// 规则文件 / 赛程文件共用的 JSON 设置。
/// 枚举**写出去是枚举名**（"BanMap" 这种，与 neo-bpsys 的 GameRule.json 写法一致）；
/// 读进来时认不出来的写法不抛异常（见 <see cref="TolerantEnumConverter{T}"/>），
/// 容错设置让"手改文件打错一个逗号"这种小事不至于整份读不动。
/// </summary>
internal static class MatchJsonOptions
{
    /// <summary>
    /// 写出去的设置：缩进 + 不写 null + **中文不转义**。
    /// 最后一条是刻意的：这份文件里全是角色名与地图名（中文），用默认编码器会全变成
    /// <c>\u8C03\u9999\u5E08</c> 这种，人根本没法看，而这个文件是给人看、可能还要手改的。
    /// 用 <see cref="JavaScriptEncoder.Create(UnicodeRanges.All)"/> 只是"不转义非 ASCII"，
    /// 引号 / 反斜杠 / 控制字符仍然按 JSON 规则转义，所以文件依然是合法 JSON。
    /// </summary>
    public static JsonSerializerOptions Write { get; } = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new TolerantEnumConverter<MatchStepAction>(), new TolerantEnumConverter<MatchHalf>(), new TolerantEnumConverter<MatchActor>(), new TolerantEnumConverter<PlayerCamp>() },
    };

    /// <summary>读进来的设置（大小写不敏感、允许尾逗号与注释）。</summary>
    public static JsonSerializerOptions Read { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new TolerantEnumConverter<MatchStepAction>(), new TolerantEnumConverter<MatchHalf>(), new TolerantEnumConverter<MatchActor>(), new TolerantEnumConverter<PlayerCamp>() },
    };
}

/// <summary>
/// 枚举转换器：**写出去是枚举名（"BanMap" 这种，和 neo-bpsys 的写法一致），读进来认不出来不抛异常**
/// —— 手改 rules.json 打错一个字母只会让那一步退回默认值，不会整份文件读不动。
/// </summary>
internal sealed class TolerantEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;

            case JsonTokenType.String:
                return Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var parsed) ? parsed : null;

            case JsonTokenType.Number:
                return reader.TryGetInt32(out int value) && Enum.IsDefined(typeof(T), value) ? (T)(object)value : null;

            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteStringValue(value.Value.ToString());
        else writer.WriteNullValue();
    }
}

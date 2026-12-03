using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;

namespace EsportsDirector.Core;

/// <summary>
/// 一个半场里被 ban / 被选的一个角色。
/// <see cref="Camp"/> 是**这个角色本身**属于哪个阵营（求生角色 / 监管角色），
/// <see cref="Action"/> 是产生它的那种步骤（<see cref="MatchStepAction.BanSur"/> 这种），
/// 两者分开记：例如此刻"监管方 ban 掉一个求生角色"= <c>Action = BanSur</c>、<c>Camp = Sur</c>。
/// </summary>
public sealed class CharacterChoice : ObservableObject
{
    private string _name = string.Empty;
    private PlayerCamp _camp;
    private MatchStepAction _action;

    public CharacterChoice() { }

    public CharacterChoice(string? name, PlayerCamp camp, MatchStepAction action)
    {
        _name = name ?? string.Empty;
        _camp = camp;
        _action = action;
    }

    /// <summary>角色名（与角色池里的名称对应；池子被改名时这里留着当时的名字快照）。</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value ?? string.Empty)) Raise(nameof(Display));
        }
    }

    /// <summary>这个角色属于哪个阵营。</summary>
    public PlayerCamp Camp
    {
        get => _camp;
        set
        {
            if (Set(ref _camp, value)) Raise(nameof(Display));
        }
    }

    /// <summary>由哪种步骤产生（BanSur / PickSur / BanHun / PickHun / …）。</summary>
    public MatchStepAction Action
    {
        get => _action;
        set
        {
            if (Set(ref _action, value)) Raise(nameof(Display));
        }
    }

    /// <summary>是不是"被 ban 掉的角色"。</summary>
    [JsonIgnore]
    public bool IsBan => Action.IsCharacterBan();

    /// <summary>界面 / Excel 里的一格文字："调香师（求生角色）"。</summary>
    [JsonIgnore]
    public string Display => $"{Name}（{Camp.CharacterLabel()}）";

    public override string ToString() => Display;

    /// <summary>拷一份。</summary>
    public CharacterChoice Clone() => new(Name, Camp, Action);
}

/// <summary>
/// 一个半场里**某一支队伍**的 ban / pick 记录。两份（队伍1、队伍2）合成一条
/// <see cref="MatchHalfRecord"/>。
/// <para><see cref="Bans"/> 与 <see cref="Picks"/> **都是有序列表**（用户明确要求"有序"），
/// 顺序 = 该半场里这支队伍执行这些动作的先后。</para>
/// </summary>
public sealed class MatchTeamHalf : ObservableObject
{
    private PlayerCamp _camp = PlayerCamp.Sur;

    /// <summary>这个半场这一队打的是哪个阵营（用户手动设置，程序不做自动换边）。</summary>
    public PlayerCamp Camp
    {
        get => _camp;
        set
        {
            if (Set(ref _camp, value)) Raise(nameof(CampLabel));
        }
    }

    /// <summary>该队在本半场 ban 掉的角色（有序）。</summary>
    public List<CharacterChoice> Bans { get; } = new();

    /// <summary>该队在本半场选中的角色（有序）。进全局禁用的就是这些（见 <see cref="MatchSchedule.RebuildGlobalBans"/>）。</summary>
    public List<CharacterChoice> Picks { get; } = new();

    /// <summary>阵营的中文名。</summary>
    [JsonIgnore]
    public string CampLabel => Camp.Label();

    /// <summary>ban 掉的角色名（按顺序）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> BanNames => Bans.Select(b => b.Name).ToList();

    /// <summary>选中的角色名（按顺序）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> PickNames => Picks.Select(p => p.Name).ToList();

    /// <summary>加一个 ban 记录（<paramref name="action"/> 默认按角色阵营推断 BanSur / BanHun）。</summary>
    public CharacterChoice AddBan(string? name, PlayerCamp camp, MatchStepAction? action = null)
    {
        var entry = new CharacterChoice(name, camp, action ?? (camp == PlayerCamp.Sur ? MatchStepAction.BanSur : MatchStepAction.BanHun));
        Bans.Add(entry);
        Raise(nameof(BanNames));
        return entry;
    }

    /// <summary>加一个 pick 记录（<paramref name="action"/> 默认按角色阵营推断 PickSur / PickHun）。</summary>
    public CharacterChoice AddPick(string? name, PlayerCamp camp, MatchStepAction? action = null)
    {
        var entry = new CharacterChoice(name, camp, action ?? (camp == PlayerCamp.Sur ? MatchStepAction.PickSur : MatchStepAction.PickHun));
        Picks.Add(entry);
        Raise(nameof(PickNames));
        return entry;
    }

    /// <summary>某个阵营的角色选择记录（界面按阵营分列显示用）。</summary>
    public IEnumerable<CharacterChoice> PicksOf(PlayerCamp camp) => Picks.Where(p => p.Camp == camp);

    /// <summary>某个阵营的角色 ban 记录。</summary>
    public IEnumerable<CharacterChoice> BansOf(PlayerCamp camp) => Bans.Where(b => b.Camp == camp);

    /// <summary>清空 ban 与 pick（重填一个半场用）。</summary>
    public void Clear()
    {
        Bans.Clear();
        Picks.Clear();
        Raise(nameof(BanNames));
        Raise(nameof(PickNames));
    }

    /// <summary>拷一份。</summary>
    public MatchTeamHalf Clone()
    {
        var copy = new MatchTeamHalf { Camp = Camp };
        foreach (var ban in Bans) copy.Bans.Add(ban.Clone());
        foreach (var pick in Picks) copy.Picks.Add(pick.Clone());
        return copy;
    }
}

/// <summary>
/// 一个半场里**某个上场选手用哪个角色**（RULE 第 2 条的"求生选择使用角色的选手"）。
///
/// <para>**选手用稳定标识关联**（<see cref="PlayerId"/> = 赛前信息里那个选手 ID 字符串），
/// **不是名单里的行号** —— 行号会随增删选手而变，ID 不会。队伍归属由
/// <see cref="Camp"/> 决定（同一支队伍在不同半场可能打不同阵营，所以这里记的是"打这个阵营的那支队"）。</para>
///
/// <para>**纯新增**：既有字段语义一个字都没改；表为空时导出 JSON **不写这个键**，
/// 所以老赛程文件读进来再写出去仍然字节一致。</para>
/// </summary>
public sealed class CharacterAssignment : ObservableObject
{
    private string _playerId = string.Empty;
    private PlayerCamp _camp = PlayerCamp.Sur;
    private string _characterName = string.Empty;

    public CharacterAssignment() { }

    public CharacterAssignment(string? playerId, PlayerCamp camp, string? characterName)
    {
        _playerId = playerId ?? string.Empty;
        _camp = camp;
        _characterName = characterName ?? string.Empty;
    }

    /// <summary>上场选手的稳定标识（= 赛前信息里的选手 ID）。**不用行号**。</summary>
    public string PlayerId
    {
        get => _playerId;
        set
        {
            if (Set(ref _playerId, value ?? string.Empty)) Raise(nameof(Display));
        }
    }

    /// <summary>这名选手在本半场打哪个阵营（用于区分同名选手属于哪支队）。</summary>
    public PlayerCamp Camp
    {
        get => _camp;
        set
        {
            if (Set(ref _camp, value)) Raise(nameof(Display));
        }
    }

    /// <summary>分到的角色名（与角色池里的名称对应）。</summary>
    public string CharacterName
    {
        get => _characterName;
        set
        {
            if (Set(ref _characterName, value ?? string.Empty)) Raise(nameof(Display));
        }
    }

    /// <summary>界面上的一格文字："EDG_Sur1 → 调香师"。</summary>
    [JsonIgnore]
    public string Display => $"{(_playerId.Length == 0 ? "（未填 ID）" : _playerId)} → {(_characterName.Length == 0 ? "未分配" : _characterName)}";

    public override string ToString() => Display;

    /// <summary>拷一份。</summary>
    public CharacterAssignment Clone() => new(_playerId, _camp, _characterName);
}

/// <summary>
/// 一名上场选手在某个半场里的**天赋选择：4 个勾选位**。
///
/// <para>RULE 第 3 条原文："每名求生者和监管者都有四个天赋可以选择，用天赋1-4占位，
/// 最多携带两个，最少携带0个。" 所以这里存的是"选了第几号天赋"（1 起，最多两个、
/// 允许一个都不选），不是 4 个布尔值 —— 模型的 <see cref="HasTalent"/> 按它算界面上的勾。
/// 数量校验见 <see cref="MatchHalfRecord.ValidateTalents"/>（**只返回文字，不抛异常**）。</para>
///
/// <para>**纯新增**：表为空时导出 JSON 不写这个键（老赛程文件往返字节一致）。</para>
/// </summary>
public sealed class TalentSelection : ObservableObject
{
    /// <summary>RULE：每名选手有四个天赋可选。</summary>
    public const int SlotCount = 4;

    /// <summary>RULE：最多携带两个。</summary>
    public const int MaxSelected = 2;

    /// <summary>RULE：最少携带 0 个。</summary>
    public const int MinSelected = 0;

    private string _playerId = string.Empty;
    private PlayerCamp _camp = PlayerCamp.Sur;

    public TalentSelection() { }

    public TalentSelection(string? playerId, PlayerCamp camp)
    {
        _playerId = playerId ?? string.Empty;
        _camp = camp;
    }

    /// <summary>上场选手的稳定标识（= 赛前信息里的选手 ID）。</summary>
    public string PlayerId
    {
        get => _playerId;
        set
        {
            if (Set(ref _playerId, value ?? string.Empty)) Raise(nameof(Display));
        }
    }

    /// <summary>这名选手在本半场打哪个阵营。</summary>
    public PlayerCamp Camp
    {
        get => _camp;
        set
        {
            if (Set(ref _camp, value)) Raise(nameof(Display));
        }
    }

    /// <summary>选中的天赋号（1..4，最多两个；**顺序 = 勾选顺序**）。</summary>
    public List<int> Slots { get; } = new();

    /// <summary>选了几个。</summary>
    [JsonIgnore]
    public int Count => Slots.Count;

    /// <summary>界面上那一行四个勾里，第 <paramref name="slot"/> 号（1 起）勾没勾上。</summary>
    public bool HasTalent(int slot) => Slots.Contains(slot);

    /// <summary>
    /// 换掉整个选择（界面每勾一下就整份重写，保持"模型只有一处状态"）。
    /// 非 1..4 的号被忽略、去重、按升序排好；**不做数量校验**（超出上限由
    /// <see cref="MatchHalfRecord.ValidateTalents"/> 报出来，界面自己先拦）。
    /// </summary>
    public void SetSlots(IEnumerable<int>? slots)
    {
        Slots.Clear();
        if (slots != null)
        {
            foreach (int slot in slots.Where(s => s is >= 1 and <= SlotCount).Distinct().OrderBy(s => s))
                Slots.Add(slot);
        }

        Raise(nameof(Count));
        Raise(nameof(Display));
    }

    /// <summary>界面上的一格文字："EDG_Sur1 天赋1、天赋2"（没选就是"未选天赋"）。</summary>
    [JsonIgnore]
    public string Display => $"{(_playerId.Length == 0 ? "（未填 ID）" : _playerId)} " +
                             (Slots.Count == 0 ? "未选天赋" : string.Join("、", Slots.Select(s => $"天赋{s}")));

    public override string ToString() => Display;

    /// <summary>拷一份。</summary>
    public TalentSelection Clone()
    {
        var copy = new TalentSelection(_playerId, _camp);
        copy.SetSlots(Slots);
        return copy;
    }
}

/// <summary>
/// 赛程里的一条记录 = **一个半场**（用户明确要求：每个半场一条）。
/// 字段就是用户列的那几样：BO 序号、半场（上/下）、地图、队伍1 ban/pick 角色（有序）、
/// 队伍2 ban/pick 角色（有序）、各方阵营、队伍1得分、队伍2得分、对局用时。
/// </summary>
public sealed class MatchHalfRecord : ObservableObject
{
    private int _boNumber = 1;
    private bool _isTiebreak;
    private MatchHalf _half;
    private string? _mapId;
    private string _mapName = string.Empty;
    private int _homeScore;
    private int _awayScore;
    private int _durationSeconds;
    private int? _survivorEscapes;

    // 2.1.8（用户 m15588 第 3/7/8 条）：本半场是否「已确认结算」—— 得分录入卡点「确认」时置 true。
    // 只有已确认半场才进：赛后数据控件 / 队伍得分控件 / 全局禁用。老工程缺这个键 = 未确认（不会凭空多出数据）。
    private bool _settled;

    public MatchHalfRecord()
    {
        HookSides();
    }

    public MatchHalfRecord(int boNumber, MatchHalf half, bool isTiebreak = false)
    {
        _boNumber = Math.Max(1, boNumber);
        _half = half;
        _isTiebreak = isTiebreak;

        // 默认阵营：队伍1求生、队伍2监管。**下半场不改这两个值** —— 阵营轮换是手动的
        // （用户明确要求不做自动换边），换边由用户在界面上改这两个属性。
        Home.Camp = PlayerCamp.Sur;
        Away.Camp = PlayerCamp.Hun;

        HookSides();
    }

    /// <summary>
    /// 阵营一变就按"打求生方的那支队拿求生分"重算 <see cref="HomeScore"/> / <see cref="AwayScore"/>。
    /// 换边（<see cref="AutoSwapSides"/>）、手动改阵营都会走到这里；没有逃出人数时什么都不做
    /// （老赛程文件里的分数原样保留）。
    /// </summary>
    private void HookSides()
    {
        Home.PropertyChanged += OnSidePropertyChanged;
        Away.PropertyChanged += OnSidePropertyChanged;
    }

    private void OnSidePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MatchTeamHalf.Camp)) ApplySurvivorEscapes();
    }

    /// <summary>BO 序号（1 起；"第几局"）。</summary>
    public int BoNumber
    {
        get => _boNumber;
        set
        {
            if (Set(ref _boNumber, Math.Max(1, value))) Raise(nameof(Title));
        }
    }

    /// <summary>这一局是不是加赛（由 <see cref="MatchRuleSet.BuildUsage"/> 按赛制裁出来）。</summary>
    public bool IsTiebreak
    {
        get => _isTiebreak;
        set
        {
            if (Set(ref _isTiebreak, value)) Raise(nameof(Title));
        }
    }

    /// <summary>上半场还是下半场。</summary>
    public MatchHalf Half
    {
        get => _half;
        set
        {
            if (Set(ref _half, value)) Raise(nameof(Title));
        }
    }

    /// <summary>地图 id（对应地图池里的稳定 id；可以是空的旧数据）。</summary>
    public string? MapId
    {
        get => _mapId;
        set
        {
            if (Set(ref _mapId, value)) Raise(nameof(MapText));
        }
    }

    /// <summary>地图名（下半场与上半场同图，见 <see cref="MatchSchedule.GetOrCreate"/>）。</summary>
    public string MapName
    {
        get => _mapName;
        set
        {
            if (Set(ref _mapName, value ?? string.Empty)) Raise(nameof(MapText));
        }
    }

    /// <summary>
    /// 本半场**被禁用的地图名（有序）**。
    ///
    /// <para>**为什么要有这个字段**：规则里"禁用地图"是<see cref="MatchStepAction.BanMap"/> 步骤
    /// （每 BO 的数量 = 这种步骤的个数），赛程界面要按规则把这些槽位画出来并让用户填，
    /// 而原来的记录只存了"选中的那一张"（<see cref="MapName"/>）。</para>
    ///
    /// <para>**这是纯新增字段**：既有字段的语义一个字都没改；空表时导出 JSON **不写这个键**
    /// （见 <c>MatchScheduleJson</c>），所以老赛程文件读进来再写出去仍然字节一致。</para>
    /// </summary>
    public List<string> MapBans { get; } = new();

    /// <summary>被禁用的地图名（按顺序，界面与摘要用）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> MapBanNames => MapBans;

    // ================================================================ 2.3.1 本局 BP 禁用设置（每半场覆盖）
    // 用户需求：每半场在第一次禁用求生者之前有一张「本局BP设置」卡，可覆盖规则里
    // BanSur / BanHun 的轮次数与每轮数量；只对当前半场生效，优先级高于规则；
    // 不影响选用角色，也不影响全局禁用容量。
    // 存法：null = 沿用规则；空列表 = 明确设置成本半场 0 轮（没有该阵营的 ban）。

    private List<int>? _banSurCounts;
    private List<int>? _banHunCounts;
    // 2.3.1（用户）：新的「BP 顺序」覆盖 —— 每个元素 = 一个独立槽位的动作（BanSur/BanHun/PickSur/PickHun），
    // 顺序就是 BP 主界面编号 1..N 的顺序；null = 沿用规则。它比旧的 ban 轮次覆盖优先。
    private List<MatchStepAction>? _bpSlots;

    /// <summary>求生禁用（监管 ban 求生）的轮次数量覆盖；null = 沿用规则。</summary>
    [JsonIgnore]
    public IReadOnlyList<int>? BanSurCountsOverride => _banSurCounts;

    /// <summary>监管禁用（求生 ban 监管）的轮次数量覆盖；null = 沿用规则。</summary>
    [JsonIgnore]
    public IReadOnlyList<int>? BanHunCountsOverride => _banHunCounts;

    /// <summary>本半场的 BP 顺序覆盖（每个元素一个槽位）；null = 沿用规则。</summary>
    [JsonIgnore]
    public IReadOnlyList<MatchStepAction>? BpSlotsOverride => _bpSlots;

    /// <summary>本半场 BP 槽位是否允许（ban / 选用都属于 BP 槽）。</summary>
    public static bool IsBpSlotAction(MatchStepAction action)
        => action is MatchStepAction.BanSur or MatchStepAction.BanHun
            or MatchStepAction.PickSur or MatchStepAction.PickHun;

    /// <summary>
    /// 设置本半场 BP 顺序（每个元素一个槽位）。null = 清掉覆盖、回规则；
    /// 空列表 = 本半场没有 ban/pick 槽。只接受 <see cref="IsBpSlotAction"/> 的动作。
    /// </summary>
    public void SetBpSlots(IEnumerable<MatchStepAction>? slots)
    {
        _bpSlots = slots?.Where(IsBpSlotAction).ToList();
        Raise(nameof(BpSlotsOverride));
        Raise(nameof(EffectiveBanSetupText));
    }

    /// <summary>本半场生效的 BP 顺序（每个元素一个槽位；默认从规则 / 旧 ban 覆盖展开）。</summary>
    public List<MatchStepAction> EffectiveBpSlots(MatchRuleSet? rules)
    {
        if (_bpSlots != null) return _bpSlots.ToList();

        var slots = new List<MatchStepAction>();
        foreach (var step in EffectiveSteps(rules))
        {
            if (!IsBpSlotAction(step.Action)) continue;
            for (int i = 0; i < Math.Max(0, step.Count); i++) slots.Add(step.Action);
        }
        return slots;
    }

    /// <summary>
    /// 把「BP 槽位顺序」合并回完整步骤：非槽位步骤（地图/天赋/分配等）保持原来的先后，
    /// 所有 ban/pick 槽位按 <see cref="_bpSlots"/> 的顺序插在第一个槽位原来所在的位置。
    /// </summary>
    private List<(MatchStepAction Action, int Count)> BuildStepsFromBpSlots(MatchRuleSet rules)
    {
        var steps = rules.StepsOf(BoNumber, Half).ToList();
        var prefix = new List<(MatchStepAction Action, int Count)>();
        var suffix = new List<(MatchStepAction Action, int Count)>();
        int firstSlot = steps.FindIndex(step => IsBpSlotAction(step.Action));
        if (firstSlot < 0) firstSlot = steps.Count;

        for (int i = 0; i < steps.Count; i++)
        {
            if (i < firstSlot) prefix.Add((steps[i].Action, Math.Max(0, steps[i].Count)));
            else if (!IsBpSlotAction(steps[i].Action)) suffix.Add((steps[i].Action, Math.Max(0, steps[i].Count)));
        }

        var output = new List<(MatchStepAction Action, int Count)>(prefix.Count + suffix.Count + (_bpSlots?.Count ?? 0));
        output.AddRange(prefix);
        foreach (var action in _bpSlots ?? []) output.Add((action, 1));
        output.AddRange(suffix);
        return output;
    }

    /// <summary>
    /// 设置某一阵营的 ban 轮次数量（覆盖规则）。<paramref name="counts"/> = null 清除覆盖（回到规则默认）；
    /// 传空列表 = 明确设置 0 轮。每轮数量夹到 0..99。
    /// </summary>
    public void SetBanCounts(MatchStepAction action, IEnumerable<int>? counts)
    {
        // 旧接口：使用后回到旧的 ban 轮次覆盖，清掉新的完整顺序覆盖。
        _bpSlots = null;
        List<int>? list = counts?.Select(count => Math.Clamp(count, 0, 99)).ToList();
        if (action == MatchStepAction.BanSur)
        {
            _banSurCounts = list;
            Raise(nameof(BanSurCountsOverride));
            Raise(nameof(BpSlotsOverride));
            Raise(nameof(EffectiveBanSetupText));
        }
        else if (action == MatchStepAction.BanHun)
        {
            _banHunCounts = list;
            Raise(nameof(BanHunCountsOverride));
            Raise(nameof(BpSlotsOverride));
            Raise(nameof(EffectiveBanSetupText));
        }
    }

    /// <summary>某一阵营本半场生效的 ban 轮次数量：有覆盖用覆盖，否则从规则步骤读默认值。</summary>
    public List<int> EffectiveBanCounts(MatchRuleSet? rules, MatchStepAction action)
    {
        if (_bpSlots != null)
        {
            int count = action is MatchStepAction.BanSur or MatchStepAction.BanHun
                ? _bpSlots.Count(slot => slot == action)
                : 0;
            return Enumerable.Repeat(1, count).ToList();
        }

        IReadOnlyList<int>? over = action switch
        {
            MatchStepAction.BanSur => _banSurCounts,
            MatchStepAction.BanHun => _banHunCounts,
            _ => null,
        };
        if (over != null) return over.ToList();

        var counts = new List<int>();
        if (rules != null && action is MatchStepAction.BanSur or MatchStepAction.BanHun)
        {
            foreach (var step in rules.StepsOf(BoNumber, Half))
            {
                if (step.Action != action) continue;
                counts.Add(Math.Max(0, step.Count));
            }
        }

        return counts;
    }

    /// <summary>本半场生效的全部步骤（规则步骤 + 本局 BP 设置覆盖；ban 数量按轮次替换）。</summary>
    public List<(MatchStepAction Action, int Count)> EffectiveSteps(MatchRuleSet? rules)
    {
        var output = new List<(MatchStepAction Action, int Count)>();
        if (rules == null) return output;
        if (_bpSlots != null) return BuildStepsFromBpSlots(rules);

        int surIndex = 0, hunIndex = 0;
        int surLast = -1, hunLast = -1;

        foreach (var step in rules.StepsOf(BoNumber, Half))
        {
            if (step.Action == MatchStepAction.BanSur && _banSurCounts != null)
            {
                if (surIndex < _banSurCounts.Count)
                {
                    output.Add((step.Action, Math.Clamp(_banSurCounts[surIndex], 0, 99)));
                    surLast = output.Count - 1;
                }
                surIndex++;
                continue;
            }

            if (step.Action == MatchStepAction.BanHun && _banHunCounts != null)
            {
                if (hunIndex < _banHunCounts.Count)
                {
                    output.Add((step.Action, Math.Clamp(_banHunCounts[hunIndex], 0, 99)));
                    hunLast = output.Count - 1;
                }
                hunIndex++;
                continue;
            }

            output.Add((step.Action, Math.Max(0, step.Count)));
            if (step.Action == MatchStepAction.BanSur) surLast = output.Count - 1;
            if (step.Action == MatchStepAction.BanHun) hunLast = output.Count - 1;
        }

        // 覆盖里多出来的轮次：统一补在该动作最后一轮的**右边（后面）**。
        if (_banSurCounts != null)
        {
            for (int i = surIndex; i < _banSurCounts.Count; i++)
            {
                int value = Math.Clamp(_banSurCounts[i], 0, 99);
                surLast = surLast < 0 ? output.Count : surLast + 1;
                output.Insert(surLast, (MatchStepAction.BanSur, value));
            }
        }

        if (_banHunCounts != null)
        {
            for (int i = hunIndex; i < _banHunCounts.Count; i++)
            {
                int value = Math.Clamp(_banHunCounts[i], 0, 99);
                int at = hunLast < 0 ? output.Count : Math.Min(output.Count, hunLast + 1);
                output.Insert(at, (MatchStepAction.BanHun, value));
                hunLast = at;
            }
        }

        return output;
    }

    /// <summary>本局 BP 设置的摘要（卡片 / 诊断用）。</summary>
    [JsonIgnore]
    public string EffectiveBanSetupText
    {
        get
        {
            string sur = _bpSlots != null
                ? $"求生槽 {_bpSlots.Count(slot => slot == MatchStepAction.BanSur)}"
                : _banSurCounts == null
                    ? "求生沿用规则"
                    : $"求生 [{string.Join(",", _banSurCounts)}]";
            string hun = _bpSlots != null
                ? $"监管槽 {_bpSlots.Count(slot => slot == MatchStepAction.BanHun)}"
                : _banHunCounts == null
                    ? "监管沿用规则"
                    : $"监管 [{string.Join(",", _banHunCounts)}]";
            return $"{sur} · {hun}";
        }
    }

    /// <summary>
    /// 写第 <paramref name="index"/> 个地图禁用槽（0 起）。
    /// 中间的槽（还没填的）用空名字补出来 —— 与角色槽位同一套做法：
    /// **位置 = 槽位号**，所以先填第 3 个槽时前两个槽会留成空位，而不是把第 3 个槽挤到第 1 位。
    /// </summary>
    public void SetMapBan(int index, string? name)
    {
        if (index < 0) return;
        while (MapBans.Count <= index) MapBans.Add(string.Empty);
        MapBans[index] = name ?? string.Empty;
    }

    /// <summary>
    /// 本半场**角色 → 选手归属**（4 名求生者各自的角色 + 监管者的角色，选手按稳定 ID 关联）。
    /// 空表 = 还没分配；导出 JSON 时空表**不写键**（老赛程文件往返字节一致）。
    /// </summary>
    public List<CharacterAssignment> Assignments { get; } = new();

    /// <summary>本半场每个上场选手的天赋选择（0..2 个/人）。空表 = 还没填；导出 JSON 时空表不写键。</summary>
    public List<TalentSelection> Talents { get; } = new();

    // ---------------------------------------------------------------- 求生角色分配的"确认"（1.0.45 渲染联动）
    //
    // 用户需求：求生 pick 在**分配完成且点过确认**之后改按"上场选手的位置"显示；
    // 确认之前按"选择顺序"显示。这里只存一个只增的版本号（0 = 没确认过）：
    //   * 渲染器比较版本号变化 → 判断"这是一次确认点击"（不因无关重绘重复触发渐隐渐显）；
    //   * 具体显示顺序由 OverlaySnapshot 投影（还要看 4 个角色归属是否真的填满）；
    //   * 版本号会持久化（project.json 的 assignmentConfirm），重开工程后仍然按位置显示。

    private int _assignmentConfirmVersion;

    /// <summary>点确认那一刻的求生归属指纹（"上场选手=角色"按选手 ID 排序拼串）。</summary>
    /// <remarks>
    /// 1.0.51（用户反馈）：确认状态不能"粘住" —— 确认过一次之后再改分配，
    /// 画面不能立刻按新位置排（那样用户还没点确定就换了）；必须**当前分配与确认时一致**才算已确认。
    /// </remarks>
    private string _assignmentConfirmSignature = string.Empty;

    /// <summary>
    /// 求生角色分配的确认版本号：0 = 还没确认过，每次点「求生角色分配」卡的确认 +1。
    /// 只由 <see cref="ConfirmSurvivorAssignment"/> 递增（界面在确认时调用）。
    /// </summary>
    [JsonIgnore]
    public int AssignmentConfirmVersion
    {
        get => _assignmentConfirmVersion;
        set
        {
            if (Set(ref _assignmentConfirmVersion, Math.Max(0, value))) Raise(nameof(AssignmentConfirmed));
        }
    }

    /// <summary>本半场的求生角色分配**确认过**（版本号 &gt; 0）。</summary>
    [JsonIgnore]
    public bool AssignmentConfirmed => _assignmentConfirmVersion > 0;

    /// <summary>确认那一刻的求生归属指纹（空 = 没确认过）。</summary>
    public string AssignmentConfirmSignature
    {
        get => _assignmentConfirmSignature;
        set => Set(ref _assignmentConfirmSignature, (value ?? string.Empty).Trim());
    }

    /// <summary>
    /// **当前这套求生归属是否已经确认过**：确认过、且归属指纹与确认时一致。
    /// 改过任何一个"角色→选手"之后就回到 false（overlay 退回选择顺序），要点确定才生效。
    /// </summary>
    public bool AssignmentConfirmedForCurrent
        => AssignmentConfirmed
           && _assignmentConfirmSignature.Length > 0
           && string.Equals(_assignmentConfirmSignature, CurrentSurvivorAssignmentSignature(), StringComparison.Ordinal);

    /// <summary>当前求生归属的指纹：`选手ID=角色名` 按选手 ID 排序后用 '|' 拼接（只算角色非空的条目）。</summary>
    public string CurrentSurvivorAssignmentSignature()
        => string.Join("|", Assignments
            .Where(a => a.Camp == PlayerCamp.Sur && !string.IsNullOrWhiteSpace(a.CharacterName))
            .Select(a => $"{a.PlayerId.Trim()}={a.CharacterName.Trim()}")
            .OrderBy(text => text, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// 求生侧 4 个角色归属是不是都填了角色（= 可以按"上场选手的位置"显示）。
    /// 与 <see cref="OverlaySnapshot"/> 里 <c>AssignmentComplete</c> 同一口径：只看求生侧有角色名的归属条数。
    /// </summary>
    [JsonIgnore]
    public bool IsSurvivorAssignmentComplete
        => Assignments.Count(assignment => assignment.Camp == PlayerCamp.Sur
                                           && !string.IsNullOrWhiteSpace(assignment.CharacterName)) >= 4;

    /// <summary>
    /// 记一次「求生角色分配」确认（版本号 +1）。**不校验是否填满** ——
    /// 填没填满由调用方 / 投影判断；没填满时显示顺序不会变（见 <see cref="OverlaySnapshot"/>）。
    /// </summary>
    public void ConfirmSurvivorAssignment()
    {
        AssignmentConfirmSignature = CurrentSurvivorAssignmentSignature();
        AssignmentConfirmVersion = _assignmentConfirmVersion + 1;
    }

    /// <summary>
    /// 2.1.8：本半场是否**已确认结算**（得分录入卡点「确认」）。
    /// 会持久化到 project.json 的 <c>settled</c> 键；缺键 = false（老工程 / 还没确认）。
    /// </summary>
    [JsonIgnore]
    public bool Settled
    {
        get => _settled;
        set
        {
            if (Set(ref _settled, value)) Raise(nameof(Settled));
        }
    }

    /// <summary>确认本半场（得分录入卡点「确认」时调用）。</summary>
    public void Settle() => Settled = true;

    /// <summary>撤销确认（「上一步」回到得分录入卡重新录入时调用）。</summary>
    public void Unsettle() => Settled = false;

    /// <summary>队伍1在本半场的 ban / pick 与阵营。</summary>
    public MatchTeamHalf Home { get; } = new();

    /// <summary>队伍2在本半场的 ban / pick 与阵营。</summary>
    public MatchTeamHalf Away { get; } = new();

    // ---------------------------------------------------------------- 当前上场（1.0.0 第二段）

    /// <summary>本半场求生侧要选几名上场选手（评论 #12 / #8：恰好 4 名）。</summary>
    public const int OnFieldSurvivorCount = 4;

    /// <summary>求生侧 4 个位置的上场选手 ID（稳定选手 ID；空串 = 这个位置还没选）。</summary>
    private readonly string[] _onFieldSurvivors = [string.Empty, string.Empty, string.Empty, string.Empty];

    private string _onFieldHunterId = string.Empty;

    /// <summary>求生侧 4 个位置的上场选手 ID（只读；写入走 <see cref="TrySetOnFieldSurvivor"/>）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> OnFieldSurvivorIds => _onFieldSurvivors;

    /// <summary>监管侧 1 名上场选手 ID（空串 = 还没选）。</summary>
    public string OnFieldHunterId
    {
        get => _onFieldHunterId;
        set
        {
            if (Set(ref _onFieldHunterId, (value ?? string.Empty).Trim()))
            {
                Raise(nameof(OnFieldSummary));
                Raise(nameof(HasOnFieldSelection));
                Raise(nameof(IsOnFieldComplete));
            }
        }
    }

    /// <summary>第 <paramref name="index"/> 个求生位上是谁（0..3；越界返回空串）。</summary>
    public string OnFieldSurvivorAt(int index)
        => index >= 0 && index < OnFieldSurvivorCount ? _onFieldSurvivors[index] : string.Empty;

    /// <summary>本半场有没有任何一个「当前上场」的选择。</summary>
    [JsonIgnore]
    public bool HasOnFieldSelection
        => _onFieldHunterId.Length > 0 || _onFieldSurvivors.Any(id => id.Length > 0);

    /// <summary>本半场的「当前上场」是不是填完了（求生 4 名 + 监管 1 名，且互不重复）。</summary>
    [JsonIgnore]
    public bool IsOnFieldComplete
        => _onFieldSurvivors.All(id => id.Length > 0)
           && _onFieldHunterId.Length > 0
           && _onFieldSurvivors.Distinct(StringComparer.OrdinalIgnoreCase).Count() == OnFieldSurvivorCount;

    /// <summary>
    /// 写求生侧第 <paramref name="index"/> 个位置的上场选手（<c>null</c> / 空串 = 清空这个位置）。
    /// **求生侧 4 个位置互斥**（同一个 ID 不能占两个位置），并且与监管侧也互斥。
    /// 被拦掉时返回 false 并给出可读原因，**不抛异常、不改模型**。
    /// </summary>
    public bool TrySetOnFieldSurvivor(int index, string? playerId, out string error)
    {
        error = string.Empty;
        if (index < 0 || index >= OnFieldSurvivorCount)
        {
            error = $"求生侧位置只能是 1..{OnFieldSurvivorCount}";
            return false;
        }

        string id = (playerId ?? string.Empty).Trim();

        for (int i = 0; i < OnFieldSurvivorCount; i++)
        {
            if (i == index || !SameId(_onFieldSurvivors[i], id) || id.Length == 0) continue;
            error = $"{id} 已经占了求生侧第 {i + 1} 个位置";
            return false;
        }

        if (id.Length > 0 && SameId(_onFieldHunterId, id))
        {
            error = $"{id} 已经被监管侧选了";
            return false;
        }

        if (SameId(_onFieldSurvivors[index], id)) return true;

        _onFieldSurvivors[index] = id;
        Raise(nameof(OnFieldSurvivorIds));
        Raise(nameof(OnFieldSummary));
        Raise(nameof(HasOnFieldSelection));
        Raise(nameof(IsOnFieldComplete));
        return true;
    }

    /// <summary>
    /// 写监管侧那 1 名上场选手（<c>null</c> / 空串 = 清空）。
    /// **与求生侧 4 个位置互斥**；被拦掉时返回 false + 可读原因，不改模型。
    /// </summary>
    public bool TrySetOnFieldHunter(string? playerId, out string error)
    {
        error = string.Empty;
        string id = (playerId ?? string.Empty).Trim();

        if (id.Length > 0)
        {
            for (int i = 0; i < OnFieldSurvivorCount; i++)
            {
                if (!SameId(_onFieldSurvivors[i], id)) continue;
                error = $"{id} 已经被求生侧第 {i + 1} 个位置选了";
                return false;
            }
        }

        if (SameId(_onFieldHunterId, id)) return true;

        OnFieldHunterId = id;
        return true;
    }

    /// <summary>清空本半场的「当前上场」（只清这 5 个选择，不动别的字段）。</summary>
    public void ClearOnField()
    {
        bool changed = _onFieldHunterId.Length > 0;
        _onFieldHunterId = string.Empty;

        for (int i = 0; i < OnFieldSurvivorCount; i++)
        {
            if (_onFieldSurvivors[i].Length == 0) continue;
            _onFieldSurvivors[i] = string.Empty;
            changed = true;
        }

        if (!changed) return;

        Raise(nameof(OnFieldSurvivorIds));
        Raise(nameof(OnFieldHunterId));
        Raise(nameof(OnFieldSummary));
        Raise(nameof(HasOnFieldSelection));
        Raise(nameof(IsOnFieldComplete));
    }

    /// <summary>
    /// 打某个阵营的是哪支队伍：**由本半场的阵营决定**（<see cref="Home"/> / <see cref="Away"/> 的 Camp）。
    /// 两队阵营相同（非法数据）时返回 null。
    /// </summary>
    public PreMatchTeam? TeamForCamp(PreMatchInfo? info, PlayerCamp camp)
    {
        if (info == null || Home.Camp == Away.Camp) return null;
        return Home.Camp == camp ? info.Team1 : info.Team2;
    }

    /// <summary>
    /// **本半场「当前上场」对应的选手对象**（求生侧按 4 个位置的顺序；监管侧 1 名）。
    /// 只认半场记录里存的稳定 ID：没选的空位直接跳过；名单里找不到的 ID 不返回（校验会给出可读原因）。
    /// </summary>
    public List<PreMatchPlayer> OnFieldRoster(PreMatchInfo? info, PlayerCamp camp)
    {
        var team = TeamForCamp(info, camp);
        var roster = new List<PreMatchPlayer>();
        if (team == null) return roster;

        if (camp == PlayerCamp.Hun)
        {
            if (_onFieldHunterId.Length == 0) return roster;
            var hunter = team.Hunters.FirstOrDefault(p => SameId(p.Name, _onFieldHunterId));
            if (hunter != null) roster.Add(hunter);
            return roster;
        }

        foreach (string id in _onFieldSurvivors)
        {
            if (id.Length == 0) continue;
            var player = team.Survivors.FirstOrDefault(p => SameId(p.Name, id));
            if (player != null) roster.Add(player);
        }

        return roster;
    }

    /// <summary>
    /// **「当前上场」的可读校验**（评论 #12 / 用户确认）：求生侧 4 名 + 监管侧 1 名，
    /// 两侧必须来自不同队伍、5 个 ID 互不重复、ID 必须在对应队伍的赛前名单里。
    /// 没选满时**该半场视为未填完**，返回的就是给人看的中文原因（空列表 = 填完且合规）。
    /// </summary>
    public List<string> ValidateOnField(PreMatchInfo? info)
    {
        var errors = new List<string>();
        string title = Title;

        if (info == null)
        {
            errors.Add($"{title}：没有赛前名单，没法确定当前上场");
            return errors;
        }

        if (Home.Camp == Away.Camp)
        {
            errors.Add($"{title}：两队阵营相同，分不出求生方与监管方");
            return errors;
        }

        var surTeam = TeamForCamp(info, PlayerCamp.Sur);
        var hunTeam = TeamForCamp(info, PlayerCamp.Hun);

        int chosen = _onFieldSurvivors.Count(id => id.Length > 0);
        if (chosen < OnFieldSurvivorCount)
            errors.Add($"{title}：求生侧还差 {OnFieldSurvivorCount - chosen} 名（已选 {chosen}/{OnFieldSurvivorCount}）");

        foreach (var duplicate in _onFieldSurvivors.Where(id => id.Length > 0)
                     .GroupBy(id => id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add($"{title}：求生侧「{duplicate.Key}」被选了 {duplicate.Count()} 次");
        }

        if (surTeam != null)
        {
            foreach (string id in _onFieldSurvivors.Where(id => id.Length > 0))
            {
                if (surTeam.Survivors.Any(p => SameId(p.Name, id))) continue;
                errors.Add($"{title}：{id} 不在求生方队伍「{surTeam.DisplayName}」的求生者名单里");
            }
        }

        if (_onFieldHunterId.Length == 0)
            errors.Add($"{title}：监管侧还没选");
        else if (hunTeam != null && !hunTeam.Hunters.Any(p => SameId(p.Name, _onFieldHunterId)))
            errors.Add($"{title}：{_onFieldHunterId} 不在监管方队伍「{hunTeam.DisplayName}」的监管者名单里");

        if (surTeam != null && hunTeam != null && ReferenceEquals(surTeam, hunTeam))
            errors.Add($"{title}：求生侧与监管侧来自同一支队伍「{surTeam.DisplayName}」");

        if (_onFieldHunterId.Length > 0 && _onFieldSurvivors.Any(id => SameId(id, _onFieldHunterId)))
            errors.Add($"{title}：{_onFieldHunterId} 同时出现在求生侧与监管侧");

        return errors;
    }

    /// <summary>「当前上场」的一句话摘要（界面区标题下面那一行 / 状态栏用）。</summary>
    [JsonIgnore]
    public string OnFieldSummary
    {
        get
        {
            int survivors = _onFieldSurvivors.Count(id => id.Length > 0);
            int hunters = _onFieldHunterId.Length > 0 ? 1 : 0;
            return $"求生者 {survivors}/{OnFieldSurvivorCount} · 监管者 {hunters}/1";
        }
    }

    /// <summary>
    /// 某个角色（本半场选中的角色）现在分给了谁（稳定选手 ID；没分返回空串）。
    /// 「求生角色分配」卡按**角色**排列，下拉选的是上场选手，所以需要这个反查。
    /// </summary>
    public string PlayerForCharacter(PlayerCamp camp, string? characterName)
        => Assignments.FirstOrDefault(a => a.Camp == camp && SameId(a.CharacterName, characterName))?.PlayerId ?? string.Empty;

    /// <summary>
    /// **按角色写选手**：「求生角色分配」卡上第 N 个角色选了哪名上场选手。
    /// 一名选手在本半场同一阵营里只能占一个角色 —— 改成另一个角色时，原来那条自动清掉；
    /// <paramref name="playerId"/> 为空 = 这个角色不分配。**不抛异常。**
    /// </summary>
    public void SetCharacterPlayer(PlayerCamp camp, string? characterName, string? playerId)
    {
        string character = (characterName ?? string.Empty).Trim();
        string id = (playerId ?? string.Empty).Trim();
        if (character.Length == 0) return;

        // 同一个角色原来分给谁：先按角色把旧的那条清掉（改选 / 置空都走这里）
        foreach (var stale in Assignments.Where(a => a.Camp == camp && SameId(a.CharacterName, character)).ToList())
            Assignments.Remove(stale);

        if (id.Length == 0)
        {
            Raise(nameof(AssignmentSummary));
            return;
        }

        // 一名选手只能占一个角色：把他在同阵营的其它角色清掉（等价于"换到新角色"）
        foreach (var other in Assignments.Where(a => a.Camp == camp && SameId(a.PlayerId, id)).ToList())
            Assignments.Remove(other);

        Assignments.Add(new CharacterAssignment(id, camp, character));
        Raise(nameof(AssignmentSummary));
    }

    /// <summary>
    /// **求生者逃出人数 0..4**（可空 = 还没填）。这是新赛程小分的唯一入口：
    /// 小分由它按 <see cref="MinorScores"/> 的五选一映射推导（0/1/2/3/4 → 0:5 / 1:3 / 2:2 / 3:1 / 5:0），
    /// 再按本半场两队各自的阵营写进 <see cref="HomeScore"/> / <see cref="AwayScore"/>。
    ///
    /// <para>**保留旧字段兼容**：老赛程文件里只有 <c>homeScore/awayScore</c> 时，这个属性保持 null，
    /// 两个分数原样显示（当作"已知小分"），不会因为新增字段被清空。</para>
    /// </summary>
    public int? SurvivorEscapes
    {
        get => _survivorEscapes;
        set
        {
            if (!Set(ref _survivorEscapes, value)) return;

            ApplySurvivorEscapes();
            Raise(nameof(EscapeText));
            Raise(nameof(MinorText));
        }
    }

    /// <summary>把逃出人数换算成两队分数（阵营决定谁是求生方；分不出阵营时按队伍1求生处理）。</summary>
    private void ApplySurvivorEscapes()
    {
        if (_survivorEscapes is not int escapes) return;
        if (!MinorScores.TryFromEscapes(escapes, out int survivor, out int hunter)) return;

        if (Home.Camp == PlayerCamp.Hun)
        {
            HomeScore = hunter;
            AwayScore = survivor;
        }
        else
        {
            HomeScore = survivor;
            AwayScore = hunter;
        }

        Raise(nameof(MinorText));
    }

    /// <summary>逃出人数的界面文字（"3" / "未填"）。</summary>
    [JsonIgnore]
    public string EscapeText => _survivorEscapes?.ToString() ?? "未填";

    /// <summary>
    /// 本半场小分（求生方:监管方；没填 / 非法时是"未填"）。
    /// **老赛程文件**只有两个分数时，按当时的阵营把它折成求生:监管；阵营分不出来就按队伍1:队伍2显示。
    /// </summary>
    [JsonIgnore]
    public string MinorText
    {
        get
        {
            if (TryGetSurvivorMinor(out int survivor, out int hunter)) return $"{survivor}:{hunter}";
            if (!_survivorEscapes.HasValue && (HomeScore != 0 || AwayScore != 0)) return $"{HomeScore}:{AwayScore}";
            return "未填";
        }
    }

    /// <summary>没填 / 非法的可读原因（"未填" / "逃出人数 7 非法" / "小分 4:1 非法"）。</summary>
    [JsonIgnore]
    public string MinorIssueText
    {
        get
        {
            if (_survivorEscapes is int escapes)
                return MinorScores.IsLegalEscapes(escapes) ? string.Empty : $"逃出人数 {escapes} 非法";

            if (HomeScore == 0 && AwayScore == 0) return "未填";
            if (!TryGetSurvivorMinor(out _, out _)) return $"小分 {HomeScore}:{AwayScore} 非法";
            return string.Empty;
        }
    }

    /// <summary>本半场算不算"小分已填"（老赛程文件的两个分数也算）。</summary>
    [JsonIgnore]
    public bool HasMinor => TryGetTeamMinor(out _, out _);

    /// <summary>按本半场阵营把分数折成求生方 / 监管方。非法或未填返回 false。</summary>
    public bool TryGetSurvivorMinor(out int survivorScore, out int hunterScore)
    {
        survivorScore = 0;
        hunterScore = 0;

        if (_survivorEscapes is int escapes)
            return MinorScores.TryFromEscapes(escapes, out survivorScore, out hunterScore);

        if (Home.Camp == Away.Camp) return false;

        if (Home.Camp == PlayerCamp.Sur)
        {
            survivorScore = HomeScore;
            hunterScore = AwayScore;
        }
        else
        {
            survivorScore = AwayScore;
            hunterScore = HomeScore;
        }

        return MinorScores.IsLegalPair(survivorScore, hunterScore);
    }

    /// <summary>
    /// 队伍1 / 队伍2 各自的小分（两半场相加用）。老赛程文件的两个分数直接算；
    /// 新赛程由逃出人数 + 阵营换算。未填 / 非法返回 false（**不抛异常**）。
    /// </summary>
    public bool TryGetTeamMinor(out int homeScore, out int awayScore)
    {
        homeScore = HomeScore;
        awayScore = AwayScore;

        if (_survivorEscapes is int escapes)
        {
            if (!MinorScores.TryFromEscapes(escapes, out int survivor, out int hunter)) return false;

            if (Home.Camp == PlayerCamp.Hun)
            {
                homeScore = hunter;
                awayScore = survivor;
            }
            else
            {
                homeScore = survivor;
                awayScore = hunter;
            }

            return true;
        }

        if (HomeScore == 0 && AwayScore == 0) return false;
        return MinorScores.IsLegalPair(HomeScore, AwayScore);
    }

    /// <summary>反推逃出人数（老赛程文件只有分数时给加赛判定 / 导出用）；非法返回 false。</summary>
    public bool TryGetEscapes(out int escapes)
    {
        if (_survivorEscapes is int value)
        {
            escapes = value;
            return MinorScores.IsLegalEscapes(value);
        }

        escapes = -1;
        return TryGetSurvivorMinor(out int survivor, out int hunter)
               && MinorScores.TryEscapesFromPair(survivor, hunter, out escapes);
    }

    /// <summary>
    /// 用户手填两个分数时的入口（两个数字框用）。先清掉旧的逃出人数，再写两个分数；
    /// 这一对**在五种合法组合之内**时反推出逃出人数（求生方由本半场阵营决定），
    /// 不合法时保持 <see cref="SurvivorEscapes"/> = null（由校验给出可读文字，不抛异常）。
    /// </summary>
    public void SetTeamScores(int homeScore, int awayScore)
    {
        HomeScore = Math.Max(0, homeScore);
        AwayScore = Math.Max(0, awayScore);

        if (_survivorEscapes.HasValue) SurvivorEscapes = null;

        if (TryGetSurvivorMinor(out int survivor, out int hunter)
            && MinorScores.TryEscapesFromPair(survivor, hunter, out int escapes))
        {
            SurvivorEscapes = escapes;   // 按阵营写回同样的两个分数，并让逃出人数成为已知值
        }

        Raise(nameof(ScoreText));
        Raise(nameof(MinorText));
        Raise(nameof(EscapeText));
    }

    /// <summary>本半场小分的可读问题（**只返回文字，不抛异常**）。</summary>
    public List<string> ValidateMinorScore()
    {
        var errors = new List<string>();

        if (_survivorEscapes is int escapes && !MinorScores.IsLegalEscapes(escapes))
            errors.Add($"{Title}：求生者逃出人数 {escapes} 超出 {MinorScores.MinEscapes}..{MinorScores.MaxEscapes}");

        // 两个分数都是 0 = 还没填，不报；填了就必须落在五种合法组合里（老赛程文件同样按这条查）。
        if ((HomeScore != 0 || AwayScore != 0) && !MinorScores.IsLegalPair(HomeScore, AwayScore))
            errors.Add($"{Title}：小分 {HomeScore}:{AwayScore} 不在 {MinorScores.LegalListText} 里");

        return errors;
    }

    /// <summary>队伍1得分（得分粒度 = 每半场一次，用户已确认）。</summary>
    public int HomeScore
    {
        get => _homeScore;
        set
        {
            if (Set(ref _homeScore, value))
            {
                Raise(nameof(ScoreText));
                Raise(nameof(MinorText));
            }
        }
    }

    /// <summary>队伍2得分。</summary>
    public int AwayScore
    {
        get => _awayScore;
        set
        {
            if (Set(ref _awayScore, value))
            {
                Raise(nameof(ScoreText));
                Raise(nameof(MinorText));
            }
        }
    }

    /// <summary>对局用时（秒；RULE 第 7 条：加赛的结算数据要多一个"对局用时"）。</summary>
    public int DurationSeconds
    {
        get => _durationSeconds;
        set
        {
            if (Set(ref _durationSeconds, Math.Max(0, value))) Raise(nameof(DurationText));
        }
    }

    /// <summary>标题："第 3 局下半场"（加赛会带上标注）。</summary>
    [JsonIgnore]
    public string Title => $"第{BoNumber}局{Half.Label()}{(IsTiebreak ? "（加赛）" : string.Empty)}";

    /// <summary>地图文字（没填时给个占位）。</summary>
    [JsonIgnore]
    public string MapText => string.IsNullOrWhiteSpace(MapName) ? "（未选地图）" : MapName;

    /// <summary>比分文字。</summary>
    [JsonIgnore]
    public string ScoreText => $"{HomeScore}:{AwayScore}";

    /// <summary>用时文字（分:秒）。</summary>
    [JsonIgnore]
    public string DurationText
    {
        get
        {
            var span = TimeSpan.FromSeconds(Math.Max(0, DurationSeconds));
            return $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }
    }

    // ---------------------------------------------------------------- 角色归属 / 天赋（纯新增）

    /// <summary>
    /// 写一名选手分到的角色（<paramref name="playerId"/> 是**稳定标识**，不是行号）。
    /// <paramref name="characterName"/> 为空 = 取消这名选手的分配（条目删掉，不留空壳）。
    /// 找不到就新建；找到就改。**不抛异常**。
    /// </summary>
    public CharacterAssignment SetAssignment(string? playerId, PlayerCamp camp, string? characterName)
    {
        string id = (playerId ?? string.Empty).Trim();
        string name = (characterName ?? string.Empty).Trim();

        var existing = Assignments.FirstOrDefault(a => a.Camp == camp && SameId(a.PlayerId, id));

        if (name.Length == 0)
        {
            if (existing != null) Assignments.Remove(existing);
            Raise(nameof(AssignmentSummary));
            return existing ?? new CharacterAssignment(id, camp, string.Empty);
        }

        if (existing == null)
        {
            existing = new CharacterAssignment(id, camp, name);
            Assignments.Add(existing);
        }
        else
        {
            existing.CharacterName = name;
        }

        Raise(nameof(AssignmentSummary));
        return existing;
    }

    /// <summary>某名选手（按稳定 ID + 阵营）分到的角色名；没分配返回空串。</summary>
    public string AssignmentFor(string? playerId, PlayerCamp camp)
        => Assignments.FirstOrDefault(a => a.Camp == camp && SameId(a.PlayerId, playerId))?.CharacterName ?? string.Empty;

    /// <summary>
    /// **「求生角色分配」卡点上一步**：把本半场的**求生归属**和**确认状态**一起清掉，
    /// 回到"还没分配"（overlay 的 pick 顺序也随之退回选择顺序）。只动求生侧，监管归属不受影响。
    /// </summary>
    public void ClearSurvivorAssignments()
    {
        Assignments.RemoveAll(a => a.Camp == PlayerCamp.Sur);
        AssignmentConfirmSignature = string.Empty;
        AssignmentConfirmVersion = 0;
        Raise(nameof(AssignmentSummary));
    }

    /// <summary>删掉本半场全部角色归属（**只删归属，不动 ban/pick**）。</summary>
    public void ClearAssignments()
    {
        Assignments.Clear();
        Raise(nameof(AssignmentSummary));
    }

    /// <summary>
    /// 把某个阵营的选手整批重设归属（按本半场「当前上场」的选择依次对应，多余的归属删掉）。
    /// <paramref name="info"/> 给了就用**半场记录里的上场 ID**（1.0.0 第二段的唯一来源）；
    /// 只有 <c>null</c> 时才退回赛前信息里的 <see cref="PreMatchPlayer.OnFieldOrder"/>（老调用点的兼容路径）。
    /// </summary>
    public void SyncAssignments(PreMatchTeam? team, PlayerCamp camp, PreMatchInfo? info = null)
    {
        var roster = info != null
            ? OnFieldRoster(info, camp)
            : team == null ? new List<PreMatchPlayer>() : RosterFor(team, camp).ToList();

        Assignments.RemoveAll(a => a.Camp == camp && !roster.Any(p => SameId(p.Name, a.PlayerId)));

        foreach (var player in roster)
        {
            if (Assignments.Any(a => a.Camp == camp && SameId(a.PlayerId, player.Name))) continue;
            Assignments.Add(new CharacterAssignment(player.Name, camp, string.Empty));
        }

        Raise(nameof(AssignmentSummary));
    }

    /// <summary>
    /// 本半场打某个阵营的那支队**选中的第一个角色名**（没有就空串）。
    /// 「监管角色 ↔ 监管选手」的自动 1:1 归属取的就是它 —— 默认规则里每个半场只有 1 次
    /// 「选择监管角色」，所以第一个就是那一个；自定义规则里多于 1 次时同样按第一个算。
    /// </summary>
    public string FirstPickedCharacter(PlayerCamp camp)
    {
        var side = Home.Camp == camp ? Home : Away.Camp == camp ? Away : null;

        return side?.Picks
            .Where(p => p.Camp == camp && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => p.Name.Trim())
            .FirstOrDefault() ?? string.Empty;
    }

    /// <summary>
    /// **监管的角色 ↔ 选手归属（自动 1:1）** —— 1.0.0 第三段 C1 起界面上没有监管那一格：
    /// 归属 = 本半场「当前上场」选的监管选手（<see cref="OnFieldHunterId"/>）+
    /// 「选择监管角色」卡里选中的监管角色（<see cref="FirstPickedCharacter"/>）。
    ///
    /// <para>写进模型的就是普通的一条 <see cref="CharacterAssignment"/>（Camp = 监管），
    /// 所以导出 JSON 的 <c>assignments</c> 与 Excel 第 15 列「角色归属」里照样有它 ——
    /// **界面不再让人手动分配，导出仍然完整**。同一时刻监管阵营只有一条（1:1，不会出现两条）。</para>
    ///
    /// <para><b>没有选上场监管时什么都不做</b>：老赛程 / 手改文件里可能本来就有监管归属，
    /// 不能因为"这个半场还没选当前上场"就把它顺手删掉（导出里那一条要一直在）。</para>
    /// </summary>
    public void SyncHunterAssignment()
    {
        string hunter = _onFieldHunterId.Trim();
        if (hunter.Length == 0) return;

        string character = FirstPickedCharacter(PlayerCamp.Hun);

        // 已经是"这名上场监管 + 这个监管角色"就什么都不改（幂等：每次刷新都会调，不制造无谓的通知）
        var current = Assignments.Where(a => a.Camp == PlayerCamp.Hun).ToList();
        if (current.Count == 1 && SameId(current[0].PlayerId, hunter)
            && string.Equals(current[0].CharacterName.Trim(), character, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // 换人 / 换角色留下的旧条目一并清掉：自动得出 = **唯一**一条
        Assignments.RemoveAll(a => a.Camp == PlayerCamp.Hun);
        Assignments.Add(new CharacterAssignment(hunter, PlayerCamp.Hun, character));
        Raise(nameof(AssignmentSummary));
    }

    /// <summary>
    /// 按本半场的**当前上场**给某个阵营补一份初始归属（求生侧 4 名、监管侧 1 名），
    /// 每名选手分配一个不同的角色。**只补还没分配的**，已有归属一个都不改。返回补出来几个。
    /// </summary>
    public int AutoAssignCharacters(PreMatchTeam? team, PlayerCamp camp, IReadOnlyList<string> characters, PreMatchInfo? info = null)
    {
        if (team == null || characters.Count == 0) return 0;

        var roster = info != null ? OnFieldRoster(info, camp) : RosterFor(team, camp).ToList();
        if (roster.Count == 0) return 0;

        var used = new HashSet<string>(
            Assignments.Where(a => a.Camp == camp && a.CharacterName.Trim().Length > 0).Select(a => a.CharacterName.Trim()),
            StringComparer.OrdinalIgnoreCase);

        int added = 0;
        int index = 0;

        foreach (var player in roster)
        {
            // 已经分到角色的跳过；**空条目（只有 ID 还没角色）也算"还没分配"**，
            // 因为它就是界面切过来时建的那个占位（切回来 / 演示数据都靠这条把角色补上）
            var entry = Assignments.FirstOrDefault(a => a.Camp == camp && SameId(a.PlayerId, player.Name));
            if (entry != null && entry.CharacterName.Trim().Length > 0) continue;

            string? pick = null;
            for (int step = 0; step < characters.Count; step++)
            {
                string candidate = (characters[(index + step) % characters.Count] ?? string.Empty).Trim();
                if (candidate.Length == 0 || used.Contains(candidate)) continue;
                pick = candidate;
                index += step + 1;
                break;
            }

            if (pick == null) break;

            used.Add(pick);

            if (entry != null) entry.CharacterName = pick;
            else Assignments.Add(new CharacterAssignment(player.Name, camp, pick));

            added++;
        }

        if (added > 0) Raise(nameof(AssignmentSummary));
        return added;
    }

    /// <summary>
    /// **老口径**：某支队伍某个阵营「按 <see cref="PreMatchPlayer.OnFieldOrder"/> 推出来的上场选手」。
    /// 1.0.0 第二段起赛程只认半场记录里的「当前上场」（<see cref="OnFieldRoster"/>）；
    /// 这个方法保留下来只给"没有 <see cref="PreMatchInfo"/> 可用的老调用点 / 兼容路径"用。
    /// </summary>
    public static IEnumerable<PreMatchPlayer> RosterFor(PreMatchTeam team, PlayerCamp camp)
        => camp == PlayerCamp.Sur
            ? team.Survivors.Where(p => p.OnFieldOrder > 0).OrderBy(p => p.OnFieldOrder)
            : team.Hunters.Where(p => p.OnFieldOrder > 0).OrderBy(p => p.OnFieldOrder);

    /// <summary>写一名选手的天赋选择（<paramref name="slots"/> 里的号只保留 1..4）。</summary>
    public TalentSelection SetTalents(string? playerId, PlayerCamp camp, IEnumerable<int>? slots)
    {
        string id = (playerId ?? string.Empty).Trim();

        var existing = Talents.FirstOrDefault(t => t.Camp == camp && SameId(t.PlayerId, id));
        if (existing == null)
        {
            existing = new TalentSelection(id, camp);
            Talents.Add(existing);
        }

        existing.SetSlots(slots);
        Raise(nameof(TalentSummary));
        return existing;
    }

    /// <summary>某名选手（按稳定 ID + 阵营）选中的天赋号（1..4）。</summary>
    public IReadOnlyList<int> TalentsFor(string? playerId, PlayerCamp camp)
        => Talents.FirstOrDefault(t => t.Camp == camp && SameId(t.PlayerId, playerId))?.Slots ?? (IReadOnlyList<int>)[];

    /// <summary>
    /// 天赋数量校验（RULE 第 3 条："四个天赋可以选择…最多携带两个，最少携带0个"）。
    /// 检查：号必须在 1..4、不能重复、一名选手最多 2 个。**只返回可读文字，不抛异常**。
    /// </summary>
    public List<string> ValidateTalents()
    {
        var errors = new List<string>();

        foreach (var talent in Talents)
        {
            string who = talent.PlayerId.Length == 0 ? "（未填 ID 的选手）" : talent.PlayerId;

            if (talent.Slots.Count < TalentSelection.MinSelected || talent.Slots.Count > TalentSelection.MaxSelected)
            {
                errors.Add($"{Title}：{who} 选了 {talent.Slots.Count} 个天赋，" +
                           $"每人最多 {TalentSelection.MaxSelected} 个、最少 {TalentSelection.MinSelected} 个");
            }

            foreach (int slot in talent.Slots.Where(s => s is < 1 or > TalentSelection.SlotCount))
                errors.Add($"{Title}：{who} 的天赋号 {slot} 超出 1..{TalentSelection.SlotCount}");

            foreach (var group in talent.Slots.GroupBy(s => s).Where(g => g.Count() > 1))
                errors.Add($"{Title}：{who} 的天赋{group.Key} 重复选了 {group.Count()} 次");
        }

        return errors;
    }

    /// <summary>角色归属的可读问题：同一个角色在同一阵营里被分给两个人（只返回文字，不抛异常）。</summary>
    public List<string> ValidateAssignments()
    {
        var errors = new List<string>();

        foreach (var group in Assignments.Where(a => a.CharacterName.Trim().Length > 0)
                     .GroupBy(a => (a.Camp, Name: a.CharacterName.Trim()), new CampNameComparer())
                     .Where(g => g.Select(a => a.PlayerId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            errors.Add($"{Title}：{group.Key.Camp.CharacterLabel()}「{group.Key.Name}」同时分给了 " +
                       string.Join("、", group.Select(a => a.PlayerId)));
        }

        foreach (var blank in Assignments.Where(a => a.PlayerId.Trim().Length == 0))
            errors.Add($"{Title}：有一条角色归属没有选手 ID（{blank.Display}）");

        return errors;
    }

    /// <summary>角色归属的摘要（状态栏 / 工具提示用）。</summary>
    [JsonIgnore]
    public string AssignmentSummary
        => Assignments.Count == 0
            ? "未分配"
            : string.Join(" · ", Assignments.OrderBy(a => a.Camp).ThenBy(a => a.PlayerId).Select(a => a.Display));

    /// <summary>天赋摘要（状态栏 / 工具提示用）。</summary>
    [JsonIgnore]
    public string TalentSummary
        => Talents.Count == 0
            ? "未选"
            : string.Join(" · ", Talents.OrderBy(t => t.Camp).ThenBy(t => t.PlayerId).Select(t => t.Display));

    /// <summary>把两个有序列表的内容对调（换边时 ban / pick 跟着阵营走）。</summary>
    private static void SwapEntries(List<CharacterChoice> a, List<CharacterChoice> b)
    {
        var copyA = a.ToList();
        var copyB = b.ToList();

        a.Clear();
        a.AddRange(copyB);
        b.Clear();
        b.AddRange(copyA);
    }

    /// <summary>打某个阵营的是哪支队伍（0 队伍1 / 1 队伍2 / -1 = 两队阵营相同，分不出来）。</summary>
    public int TeamIndexOf(PlayerCamp? camp)
    {
        if (!camp.HasValue) return -1;
        if (Home.Camp == camp.Value) return 0;
        if (Away.Camp == camp.Value) return 1;
        return -1;
    }

    /// <summary>稳定 ID 比较：去首尾空白 + 忽略大小写。</summary>
    internal static bool SameId(string? a, string? b)
        => string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>让"角色归属 / 天赋摘要"这两个派生属性重抛一次通知。</summary>
    internal void RaiseAllocationChanged()
    {
        Raise(nameof(AssignmentSummary));
        Raise(nameof(TalentSummary));
    }

    /// <summary>
    /// **本半场自动换边**：两队的阵营对调，**ban / pick 名单与"角色→选手归属"、天赋都跟着阵营走**
    /// （它们属于"打这个阵营的那支队"）。返回是否真的换了。
    /// </summary>
    public bool AutoSwapSides()
    {
        if (Home.Camp == Away.Camp) return false;   // 同阵营没有"对调"可言（Validate 会报这种半场）

        (Home.Camp, Away.Camp) = (Away.Camp, Home.Camp);
        SwapEntries(Home.Bans, Away.Bans);
        SwapEntries(Home.Picks, Away.Picks);

        // 角色归属与天赋的阵营标记跟着队伍走（记录属于"打这个阵营的那支队"）
        foreach (var assignment in Assignments) assignment.Camp = assignment.Camp == PlayerCamp.Sur ? PlayerCamp.Hun : PlayerCamp.Sur;
        foreach (var talent in Talents) talent.Camp = talent.Camp == PlayerCamp.Sur ? PlayerCamp.Hun : PlayerCamp.Sur;

        // 「当前上场」是按**队伍名单**选的（求生方那支队的 4 名 + 监管方那支队的 1 名）：
        // 换边之后求生方 / 监管方换成了另一支队，原来的 ID 不再对得上 → 清掉，由用户重新选。
        // 清空之后这个半场就是"未填完"，校验会给出可读文字（不会把旧名单当成新队伍的人）。
        ClearOnField();

        RaiseAllocationChanged();
        return true;
    }

    /// <summary>拷一份。</summary>
    public MatchHalfRecord Clone()
    {
        var copy = new MatchHalfRecord(BoNumber, Half, IsTiebreak)
        {
            MapId = MapId,
            MapName = MapName,
            DurationSeconds = DurationSeconds,
        };

        ReplaceTeamHalf(copy.Home, Home);
        ReplaceTeamHalf(copy.Away, Away);

        // 先搬阵营、再搬小分：SurvivorEscapes 的 setter 要按阵营换算队伍1/队伍2分数。
        // 老赛程（只有分数）原样搬两个分数，不因为新增字段被清空。
        if (SurvivorEscapes.HasValue)
            copy.SurvivorEscapes = SurvivorEscapes;
        else
        {
            copy.HomeScore = HomeScore;
            copy.AwayScore = AwayScore;
        }

        foreach (var map in MapBans) copy.MapBans.Add(map);
        copy._banSurCounts = _banSurCounts?.ToList();
        copy._banHunCounts = _banHunCounts?.ToList();
        copy._bpSlots = _bpSlots?.ToList();
        foreach (var assignment in Assignments) copy.Assignments.Add(assignment.Clone());
        foreach (var talent in Talents) copy.Talents.Add(talent.Clone());

        // 当前上场：按半场记录一起拷（拷的是稳定选手 ID，不是 PreMatchTeam 的引用）
        for (int i = 0; i < OnFieldSurvivorCount; i++) copy._onFieldSurvivors[i] = _onFieldSurvivors[i];
        copy._onFieldHunterId = _onFieldHunterId;

        // 1.0.45：角色分配确认版本也一起拷（拷工程 / 撤回赛程之后显示顺序保持一致）。
        copy._assignmentConfirmVersion = _assignmentConfirmVersion;
        copy._assignmentConfirmSignature = _assignmentConfirmSignature;

        return copy;
    }

    public override string ToString() => $"{Title} · {MapText} · {ScoreText} · {DurationText}";

    private static void ReplaceTeamHalf(MatchTeamHalf target, MatchTeamHalf source)
    {
        target.Camp = source.Camp;
        target.Bans.Clear();
        target.Picks.Clear();
        foreach (var ban in source.Bans) target.Bans.Add(ban.Clone());
        foreach (var pick in source.Picks) target.Picks.Add(pick.Clone());
    }
}

/// <summary>按 (阵营, 角色名) 分组用的比较器（去首尾空白 + 忽略大小写）。</summary>
internal sealed class CampNameComparer : IEqualityComparer<(PlayerCamp Camp, string Name)>
{
    public bool Equals((PlayerCamp Camp, string Name) x, (PlayerCamp Camp, string Name) y)
        => x.Camp == y.Camp && string.Equals(x.Name.Trim(), y.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    public int GetHashCode((PlayerCamp Camp, string Name) obj)
        => HashCode.Combine(obj.Camp, obj.Name.Trim().ToUpperInvariant());
}

/// <summary>
/// 全局禁用列表里的一条。
/// <para><b>排序键 = <c>BO序号 × 4 + 槽位号</c></b>（用户给出的公式）：
/// "4" 是每个 BO 每个阵营的槽位数（<see cref="MatchRuleSet.SlotsPerBo"/>）。
/// <b>它既不是点击时刻顺序、也不是选手顺序</b> —— 详见 <see cref="GlobalBanBucket.Insert"/>。</para>
/// </summary>
public sealed class GlobalBanEntry
{
    public GlobalBanEntry(string? name, int boNumber, int slotNumber)
    {
        Name = name ?? string.Empty;
        BoNumber = Math.Max(1, boNumber);
        SlotNumber = Math.Max(0, slotNumber);
    }

    /// <summary>角色名。</summary>
    public string Name { get; set; }

    /// <summary>在第几个 BO 被选中（1 起）。</summary>
    public int BoNumber { get; set; }

    /// <summary>那一个半场里的第几个槽位（0 起）。</summary>
    public int SlotNumber { get; set; }

    /// <summary>排序键：<c>BO序号 × 每 BO 槽位数 + 槽位号</c>。</summary>
    [JsonIgnore]
    public int SortKey => BoNumber * MatchRuleSet.SlotsPerBo + SlotNumber;

    public override string ToString() => $"BO{BoNumber} 槽位{SlotNumber + 1} {Name}";
}

/// <summary>
/// 一个"队伍 × 阵营"的全局禁用桶。
///
/// <para>**条目一律按槽位顺序排列**（用户明确要求）：插入时按
/// <c>BO序号 × 4 + 槽位号</c> 插到有序位置，**跟调用方什么时候点的、选手是谁都没关系**。
/// 这就是"拖动只改步骤执行顺序、全局禁用列表仍按槽位顺序排"这条已确认决定在数据上的落法。</para>
/// </summary>
public sealed class GlobalBanBucket : ObservableObject
{
    private int _capacity;

    public GlobalBanBucket(int teamIndex, PlayerCamp camp, int capacity)
    {
        TeamIndex = teamIndex;
        Camp = camp;
        _capacity = Math.Max(0, capacity);
    }

    /// <summary>0 = 队伍1、1 = 队伍2。</summary>
    public int TeamIndex { get; }

    /// <summary>桶里装的是哪个阵营的角色（求生角色 / 监管角色）。</summary>
    public PlayerCamp Camp { get; }

    /// <summary>容量（默认规则：求生 16、监管 4，见 <see cref="MatchRuleSet.GlobalBanCapacity"/>）。</summary>
    public int Capacity
    {
        get => _capacity;
        set
        {
            if (Set(ref _capacity, Math.Max(0, value))) Raise(nameof(IsFull));
        }
    }

    /// <summary>桶里的条目，**恒按 <see cref="GlobalBanEntry.SortKey"/> 升序**（不要直接排序 / 打乱它）。</summary>
    public List<GlobalBanEntry> Entries { get; } = new();

    /// <summary>已经装了几条。</summary>
    [JsonIgnore]
    public int Count => Entries.Count;

    /// <summary>满了（再装就超容量，<see cref="Validate"/> 会报出来）。</summary>
    [JsonIgnore]
    public bool IsFull => Entries.Count >= Capacity;

    /// <summary>桶里的角色名（按槽位顺序）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Names => Entries.Select(e => e.Name).ToList();

    /// <summary>队伍的说法。</summary>
    [JsonIgnore]
    public string TeamLabel => TeamIndex == 0 ? "队伍1" : "队伍2";

    /// <summary>界面 / Excel 里的桶名："队伍1 · 求生角色"。</summary>
    [JsonIgnore]
    public string Label => $"{TeamLabel} · {Camp.CharacterLabel()}";

    /// <summary>
    /// 按槽位顺序插一条：位置 = 第一个 <c>SortKey</c> 比它大的条目前面
    /// （同一槽位的重复条目按插入先后排在后面）。
    /// **结果只取决于 (BO序号, 槽位号)，与调用顺序无关** —— 这条是用户明确要求的。
    /// </summary>
    public GlobalBanEntry Insert(string? name, int boNumber, int slotNumber)
    {
        var entry = new GlobalBanEntry(name, boNumber, slotNumber);

        int index = Entries.Count;
        for (int i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].SortKey > entry.SortKey)
            {
                index = i;
                break;
            }
        }

        Entries.Insert(index, entry);
        Raise(nameof(Count));
        Raise(nameof(Names));
        Raise(nameof(IsFull));
        return entry;
    }

    /// <summary>按角色名删一条（全删掉同名的）。</summary>
    public int Remove(string? name)
    {
        int removed = Entries.RemoveAll(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            Raise(nameof(Count));
            Raise(nameof(Names));
            Raise(nameof(IsFull));
        }

        return removed;
    }

    /// <summary>清空。</summary>
    public void Clear()
    {
        Entries.Clear();
        Raise(nameof(Count));
        Raise(nameof(Names));
        Raise(nameof(IsFull));
    }

    /// <summary>逐条可读的问题（超容量之类）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (Entries.Count > Capacity) errors.Add($"{Label}全局禁用装了 {Entries.Count} 条，超过容量 {Capacity}");

        foreach (var group in Entries.GroupBy(e => e.SortKey).Where(g => g.Count() > 1))
            errors.Add($"{Label}全局禁用在 BO{group.First().BoNumber} 槽位{group.First().SlotNumber + 1} 有 {group.Count()} 条");

        return errors;
    }

    /// <summary>摘要（状态栏用）。</summary>
    public string Describe() => $"{Label} {Entries.Count}/{Capacity}";

    public override string ToString() => Describe();
}

/// <summary>
/// 全局禁用列表：**按"队伍 × 阵营"分桶**（用户明确要求）= 4 个桶
/// （队伍1求生 / 队伍1监管 / 队伍2求生 / 队伍2监管）。RULE："前四个 BO 双方所选的角色均进入
/// 选择此角色的此队伍的此阵营全局禁用，不可选用，另一队同一阵营不受影响。"
/// </summary>
public sealed class GlobalBanBoard : ObservableObject
{
    public GlobalBanBoard(
        int survivorCapacity = MatchRuleSet.DefaultGlobalBanSurvivors,
        int hunterCapacity = MatchRuleSet.DefaultGlobalBanHunters)
    {
        HomeSurvivors = new GlobalBanBucket(0, PlayerCamp.Sur, survivorCapacity);
        HomeHunters = new GlobalBanBucket(0, PlayerCamp.Hun, hunterCapacity);
        AwaySurvivors = new GlobalBanBucket(1, PlayerCamp.Sur, survivorCapacity);
        AwayHunters = new GlobalBanBucket(1, PlayerCamp.Hun, hunterCapacity);
    }

    /// <summary>队伍1 · 求生角色。</summary>
    public GlobalBanBucket HomeSurvivors { get; }

    /// <summary>队伍1 · 监管角色。</summary>
    public GlobalBanBucket HomeHunters { get; }

    /// <summary>队伍2 · 求生角色。</summary>
    public GlobalBanBucket AwaySurvivors { get; }

    /// <summary>队伍2 · 监管角色。</summary>
    public GlobalBanBucket AwayHunters { get; }

    /// <summary>四个桶。</summary>
    [JsonIgnore]
    public IReadOnlyList<GlobalBanBucket> All => [HomeSurvivors, HomeHunters, AwaySurvivors, AwayHunters];

    /// <summary>按队伍下标（0 主 / 1 客）与阵营取桶。</summary>
    public GlobalBanBucket For(int teamIndex, PlayerCamp camp) => (teamIndex, camp) switch
    {
        (0, PlayerCamp.Sur) => HomeSurvivors,
        (0, PlayerCamp.Hun) => HomeHunters,
        (1, PlayerCamp.Sur) => AwaySurvivors,
        _ => AwayHunters,
    };

    /// <summary>按槽位顺序插一条到对应的桶里。</summary>
    public GlobalBanEntry Insert(int teamIndex, PlayerCamp camp, int boNumber, int slotNumber, string? name)
    {
        var entry = For(teamIndex, camp).Insert(name, boNumber, slotNumber);
        Raise(nameof(TotalCount));
        return entry;
    }

    /// <summary>
    /// 和规则 / 池子对齐容量（默认规则 → 求生 16 / 监管 4）。
    /// 1.0.17 起「全局禁用名额」的覆盖值属于池子（pools.json），所以有 <paramref name="pools"/> 时优先用它。
    /// </summary>
    public void ApplyCapacities(MatchRuleSet? rules, GamePools? pools = null)
    {
        int sur = pools?.GlobalBanCapacityOverride(PlayerCamp.Sur) ?? rules?.GlobalBanSurvivors ?? MatchRuleSet.DefaultGlobalBanSurvivors;
        int hun = pools?.GlobalBanCapacityOverride(PlayerCamp.Hun) ?? rules?.GlobalBanHunters ?? MatchRuleSet.DefaultGlobalBanHunters;

        foreach (var bucket in All)
            bucket.Capacity = bucket.Camp == PlayerCamp.Sur ? sur : hun;

        Raise(nameof(TotalCount));
    }

    /// <summary>四个桶一共装了多少条。</summary>
    [JsonIgnore]
    public int TotalCount => All.Sum(b => b.Count);

    /// <summary>清空四个桶。</summary>
    public void Clear()
    {
        foreach (var bucket in All) bucket.Clear();
        Raise(nameof(TotalCount));
    }

    /// <summary>逐条可读的问题。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        foreach (var bucket in All) errors.AddRange(bucket.Validate());
        return errors;
    }

    /// <summary>摘要（状态栏用）："队伍1·求生 16/16 · 队伍1·监管 4/4 · 队伍2·求生 0/16 · 队伍2·监管 0/4"。</summary>
    public string Describe() => string.Join(" · ", All.Select(b => b.Describe()));
}

/// <summary>
/// 2.2.8（用户规则）：**地图全局禁用池** —— 与角色全局禁用**完全分开**，且**两队共享一份**（不分队伍 / 阵营）。
/// <para>进入条件：**已确认半场**里「选择地图」选中的图（被「禁用地图」ban 掉的不算）；
/// 容量 = 地图池总数（重建时按池子对齐）。老工程一次都没确认过半场时沿用旧口径（所有已填半场都算）。</para>
/// </summary>
public sealed class MapGlobalBanBoard : ObservableObject
{
    private int _capacity;

    public MapGlobalBanBoard(int capacity = MatchRuleSet.DefaultMapGlobalBanCapacity)
    {
        _capacity = Math.Max(0, capacity);
        Entries = new List<GlobalBanEntry>();
    }

    /// <summary>容量（= 地图池总数；地图一局只能被选中一次）。</summary>
    public int Capacity
    {
        get => _capacity;
        set
        {
            if (Set(ref _capacity, Math.Max(0, value))) Raise(nameof(IsFull));
        }
    }

    /// <summary>条目（按进入顺序；同一张图只留第一条）。</summary>
    public List<GlobalBanEntry> Entries { get; }

    /// <summary>已经禁了几张图。</summary>
    [JsonIgnore]
    public int Count => Entries.Count;

    /// <summary>满了。</summary>
    [JsonIgnore]
    public bool IsFull => Entries.Count >= Capacity;

    /// <summary>已禁用的地图名（按进入顺序）。</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Names => Entries.Select(entry => entry.Name).ToList();

    /// <summary>清空。</summary>
    public void Clear()
    {
        if (Entries.Count == 0) return;
        Entries.Clear();
        Raise(nameof(Count));
        Raise(nameof(IsFull));
        Raise(nameof(Names));
    }

    /// <summary>这张图是不是已经在池子里（忽略大小写 / 首尾空白）。</summary>
    public bool Contains(string? name)
    {
        string target = (name ?? string.Empty).Trim();
        return target.Length > 0
               && Entries.Any(entry => string.Equals(entry.Name.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>插一条（同名的忽略；超容量也照插，<see cref="Validate"/> 会报出来）。</summary>
    public GlobalBanEntry? Insert(int boNumber, int slotNumber, string? name)
    {
        string value = (name ?? string.Empty).Trim();
        if (value.Length == 0) return null;
        if (Contains(value)) return null;

        var entry = new GlobalBanEntry(value, boNumber, slotNumber);
        Entries.Add(entry);
        Raise(nameof(Count));
        Raise(nameof(IsFull));
        Raise(nameof(Names));
        return entry;
    }

    /// <summary>按地图池数量对齐容量。</summary>
    public void ApplyCapacity(int capacity) => Capacity = capacity;

    /// <summary>逐条可读的问题（超容量之类）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (Entries.Count > Capacity)
            errors.Add($"地图全局禁用装了 {Entries.Count} 条，超过容量 {Capacity}");
        foreach (var group in Entries.GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"地图全局禁用里「{group.Key}」重复了 {group.Count()} 次");
        return errors;
    }

    /// <summary>摘要（状态栏 / 导出用）。</summary>
    public string Describe() => $"地图全局禁用 {Entries.Count}/{Capacity}";

    public override string ToString() => Describe();
}

/// <summary>
/// 赛程 / 对局记录：**每个半场一条** <see cref="MatchHalfRecord"/> + 一份
/// <see cref="GlobalBanBoard"/>（按队伍 × 阵营分桶的全局禁用）+ 一份 <see cref="MapGlobalBanBoard"/>（地图，两队共享）。
///
/// <para>所有状态都在模型上（都会抛 <c>PropertyChanged</c>），界面与其它组件只订阅它 ——
/// 用户反复强调"不要只放在界面控件里"。</para>
///
/// <para>导出：<see cref="MatchScheduleJson"/>（本程序可再读回，往返一致）与
/// <see cref="MatchScheduleExcel"/>（ClosedXML，给人看 / 发别人）。落点由
/// <see cref="AppPaths.ScheduleDirectory"/> 集中管理。</para>
/// </summary>
public sealed class MatchSchedule : ObservableObject
{
    private string _homeTeamName = string.Empty;
    private string _awayTeamName = string.Empty;
    private int _bestOf = PreMatchInfo.DefaultBestOf;

    /// <summary>队伍1 的监管辅助特质（2.2.0；值 = <see cref="TraitCatalog.Key"/>；null = 未选）。</summary>
    private string? _homeTeamTrait;

    /// <summary>队伍2 的监管辅助特质（2.2.0；值 = <see cref="TraitCatalog.Key"/>；null = 未选）。</summary>
    private string? _awayTeamTrait;

    /// <summary>界面光标：当前正在编辑 / 展示的是第几局（1 起；null = 没设置）。**不是业务数据，不写进 project.json**。</summary>
    private int? _activeBoNumber;

    /// <summary>界面光标：当前正在编辑 / 展示的是哪个半场（null = 没设置）。**不是业务数据**。</summary>
    private MatchHalf? _activeHalf;

    /// <summary>队伍1 队名快照（**只给导出看**；顺序固定取 <c>Teams[0]</c>，没有主客语义）。</summary>
    public string HomeTeamName
    {
        get => _homeTeamName;
        set
        {
            if (Set(ref _homeTeamName, value ?? string.Empty)) Raise(nameof(Describe));
        }
    }

    /// <summary>队伍2 队名快照。</summary>
    public string AwayTeamName
    {
        get => _awayTeamName;
        set
        {
            if (Set(ref _awayTeamName, value ?? string.Empty)) Raise(nameof(Describe));
        }
    }

    /// <summary>赛制（BO1 / BO3 / BO5），与 <see cref="PreMatchInfo.BestOf"/> 同一个单一来源；导出时一并写清。</summary>
    public int BestOf
    {
        get => _bestOf;
        set
        {
            if (Set(ref _bestOf, MatchRuleSet.ClampBestOf(value))) Raise(nameof(Describe));
        }
    }

    /// <summary>
    /// 取某支队伍（0 = 队伍1，1 = 队伍2）的监管辅助特质（2.2.0）。
    /// 值 = <see cref="TraitCatalog.Key"/>；<c>null</c> = 还没选。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="teamIndex"/> 不是 0 / 1。</exception>
    public string? TraitForTeam(int teamIndex) => teamIndex switch
    {
        0 => _homeTeamTrait,
        1 => _awayTeamTrait,
        _ => throw new ArgumentOutOfRangeException(nameof(teamIndex), teamIndex,
            "队伍序号只能是 0（队伍1）或 1（队伍2）"),
    };

    /// <summary>
    /// 设置某支队伍（0 = 队伍1，1 = 队伍2）的监管辅助特质（2.2.0）。
    /// <paramref name="traitKey"/> 可以是 <see cref="TraitCatalog.Key"/> 或中文名
    /// （见 <see cref="TraitCatalog.TryGetKey"/>）；传 <c>null</c> / 空串 = 清空（未选）。
    /// 值没变不发通知。**变更通知**的 PropertyName 是 <c>TraitForTeam</c>
    /// （工程保存 / 渲染侧按它重新读两队的特质）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="teamIndex"/> 不是 0 / 1。</exception>
    public void SetTraitForTeam(int teamIndex, string? traitKey)
    {
        if (teamIndex is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(teamIndex), teamIndex,
                "队伍序号只能是 0（队伍1）或 1（队伍2）");
        }

        // 认不出来的一律按"未选"处理（老文件 / 手改文件里的未知 Key 不会让界面卡住）。
        string? value = TraitCatalog.TryGetKey(traitKey, out string key) ? key : null;

        if (teamIndex == 0)
        {
            Set(ref _homeTeamTrait, value, nameof(TraitForTeam));
        }
        else
        {
            Set(ref _awayTeamTrait, value, nameof(TraitForTeam));
        }
    }

    // ---------------------------------------------------------------- 摸金模式（2026-11-01，纯新增）

    private string _lootPlayerName = string.Empty;
    private LootPlayerPlatform _lootPlayerPlatform = LootPlayerPlatform.Phone;
    private int? _lootScore;

    /// <summary>
    /// **摸金模式的「当前上场选手」名字**（普通模式不用它，默认空串）。
    ///
    /// <para>它写在**赛程记录**上而不是工程顶层：摸金模式只关心"这一场谁上场"，
    /// 所以 <see cref="MatchScheduleJson"/> 把它写进 schedule 段（键 <c>lootPlayer</c>），
    /// 空串时**不写这个键**，老赛程文件读进来再写出去仍然字节一致。</para>
    ///
    /// <para>有名字时 <c>DirectorProject.IsScheduleEmpty</c> 不算空赛程 —— 否则只有摸金数据的
    /// 工程保存一次就会把这行数据丢掉。</para>
    /// </summary>
    public string LootPlayerName
    {
        get => _lootPlayerName;
        set
        {
            if (Set(ref _lootPlayerName, value ?? string.Empty)) Raise(nameof(Describe));
        }
    }

    /// <summary>
    /// 摸金模式「当前上场选手」用的**设备平台**（手机 / PC，默认 <see cref="LootPlayerPlatform.Phone"/>）。
    /// 与 <see cref="LootPlayerName"/> 成对使用：只有名字非空时才写进赛程 JSON（键 <c>lootPlatform</c>）。
    /// </summary>
    public LootPlayerPlatform LootPlayerPlatform
    {
        get => _lootPlayerPlatform;
        set
        {
            // 非法值（手改文件写进来的数字）一律按默认平台处理，永远不处于未定义状态。
            var normalized = Enum.IsDefined(value) ? value : LootPlayerPlatform.Phone;
            if (Set(ref _lootPlayerPlatform, normalized)) Raise(nameof(Describe));
        }
    }

    /// <summary>摸金模式的「本场得分」；null = 还没填。写进赛程 JSON 的 <c>lootScore</c>。</summary>
    public int? LootScore
    {
        get => _lootScore;
        set
        {
            int? normalized = value.HasValue ? Math.Max(0, value.Value) : null;
            if (Set(ref _lootScore, normalized)) Raise(nameof(Describe));
        }
    }

    /// <summary>每个半场一条记录（数组顺序 = 录入顺序；要看比赛顺序请用 <see cref="InOrder"/>）。</summary>
    public ObservableCollection<MatchHalfRecord> Halves { get; } = new();

    /// <summary>全局禁用（队伍 × 阵营 分桶，条目按槽位顺序）。</summary>
    public GlobalBanBoard GlobalBans { get; } = new();

    /// <summary>2.2.8（用户规则）：**地图全局禁用**（与角色分开；两队共享一份）。</summary>
    public MapGlobalBanBoard GlobalMapBans { get; } = new();

    /// <summary>按 BO 序号 + 上半场/下半场排序的记录（导出、重建全局禁用都用这个顺序）。</summary>
    public IEnumerable<MatchHalfRecord> InOrder() => Halves.OrderBy(h => h.BoNumber).ThenBy(h => h.Half);

    // ---------------------------------------------------------------- 界面光标（UI 光标，不是业务数据）

    /// <summary>
    /// **界面光标**：当前正在编辑 / 展示的是第几局（1 起；<c>null</c> = 还没设置）。
    ///
    /// <para>它只表示"界面停在哪一个半场"，**不是业务数据**：<see cref="MatchScheduleJson"/> 的 DTO 里
    /// 没有这两个键，所以不写进 project.json / 导出文件，也不会改动任何半场记录。overlay 快照优先按它
    /// 选当前半场（与主窗口顶栏那句「当前填写 第X局X半场」一致）；没设置时仍按旧规则回退到
    /// "最后一个有数据的半场"。</para>
    /// </summary>
    public int? ActiveBoNumber => _activeBoNumber;

    /// <summary>**界面光标**：当前正在编辑 / 展示的是哪个半场（<c>null</c> = 还没设置）。见 <see cref="ActiveBoNumber"/>。</summary>
    public MatchHalf? ActiveHalf => _activeHalf;

    /// <summary>界面光标的一句话（"第2局下半场" / "未设置"），诊断 / 自检用。</summary>
    [JsonIgnore]
    public string ActiveHalfTitle
        => _activeBoNumber is int bo && _activeHalf is MatchHalf half ? $"第{bo}局{half.Label()}" : "未设置";

    /// <summary>
    /// 设置界面光标（当前半场）。**只影响 overlay 投影 / 重渲染，不改任何业务数据**：
    /// 同一对 (局号, 半场) 重复设置不发通知（避免 overlay 无谓重建）；指向的半场还没有记录时
    /// <see cref="Find"/> 返回 null，overlay 按旧规则回退。
    /// </summary>
    public void SetActiveHalf(int boNumber, MatchHalf half)
    {
        int bo = Math.Max(1, boNumber);
        if (_activeBoNumber == bo && _activeHalf == half) return;

        _activeBoNumber = bo;
        _activeHalf = half;
        Raise(nameof(ActiveBoNumber));
        Raise(nameof(ActiveHalf));
        Raise(nameof(ActiveHalfTitle));
    }

    /// <summary>清掉界面光标（回到"没设置" → overlay 按旧规则回退）。重复清空不发通知。</summary>
    public void ClearActiveHalf()
    {
        if (!_activeBoNumber.HasValue && !_activeHalf.HasValue) return;

        _activeBoNumber = null;
        _activeHalf = null;
        Raise(nameof(ActiveBoNumber));
        Raise(nameof(ActiveHalf));
        Raise(nameof(ActiveHalfTitle));
    }

    /// <summary>找某个 BO 的某个半场（没有就返回 null）。</summary>
    public MatchHalfRecord? Find(int boNumber, MatchHalf half)
        => Halves.FirstOrDefault(h => h.BoNumber == boNumber && h.Half == half);

    /// <summary>
    /// 取（没有就建）某个 BO 的某个半场。
    /// **下半场会自动沿用上半场的地图**（用户已确认"下半场同图"）；阵营**不会**自动换边（手动）。
    /// </summary>
    public MatchHalfRecord GetOrCreate(int boNumber, MatchHalf half, bool isTiebreak = false)
    {
        var existing = Find(boNumber, half);
        if (existing != null) return existing;

        var record = new MatchHalfRecord(boNumber, half, isTiebreak);

        // 上下场轮换：奇数 BO 的队伍1打求生、偶数 BO 的队伍1打监管；
        // 下半场仍由进入半场时的 AutoSwapSides 再换一次，所以同一个 BO 的上下半场阵营相反。
        bool homeIsSurvivor = boNumber % 2 == 1;
        record.Home.Camp = homeIsSurvivor ? PlayerCamp.Sur : PlayerCamp.Hun;
        record.Away.Camp = homeIsSurvivor ? PlayerCamp.Hun : PlayerCamp.Sur;

        if (half == MatchHalf.Lower && Find(boNumber, MatchHalf.Upper) is { } upper)
        {
            record.MapId = upper.MapId;
            record.MapName = upper.MapName;
        }

        Halves.Add(record);
        return record;
    }

    /// <summary>
    /// **这个半场是不是加赛半场**（用户要求：「用时」只在加赛半场录入 / 导出）。
    ///
    /// <para>判定 = 半场记录自己的 <see cref="MatchHalfRecord.IsTiebreak"/>（由
    /// <see cref="MatchRuleSet.BuildUsage"/> 的加赛标记写进来：BO1/BO3/BO5 对应的加赛局是 BO2/BO4/BO6）
    /// **或**局序号超过名义局数（BO3 的第 4 局、BO5 的第 6 局）—— 后者兜住"老赛程 / 手改文件里
    /// 没有 tiebreak 标记"的情况：局序号本身就说明它是加赛。</para>
    ///
    /// <para>**界面与导出（JSON / Excel）共用这一处判定**，所以界面上看不见的用时不会从文件里冒出来。</para>
    /// </summary>
    public bool IsTiebreakHalf(MatchHalfRecord record)
        => record.IsTiebreak || record.BoNumber > BestOf;

    /// <summary>删掉一条记录。</summary>
    public bool Remove(MatchHalfRecord? record) => record != null && Halves.Remove(record);

    /// <summary>清空赛程、全局禁用与两队监管辅助特质。</summary>
    public void Clear()
    {
        Halves.Clear();
        GlobalBans.Clear();
        GlobalMapBans.Clear();
        SetTraitForTeam(0, null);   // 2.2.0：特质也算赛程内容，清空赛程一并清掉
        SetTraitForTeam(1, null);
        LootPlayerName = string.Empty;                                   // 摸金模式的当前上场选手也属于赛程内容
        LootPlayerPlatform = LootPlayerPlatform.Phone;
        LootScore = null;
        ClearActiveHalf();   // 撤回 / 清空后不该残留旧半场的界面光标
        Raise(nameof(Describe));
    }

    /// <summary>把赛前信息的队名与赛制抄进来（只抄这两样，不碰赛程内容）。</summary>
    public void SyncFromPreMatch(PreMatchInfo? info)
    {
        if (info == null) return;
        HomeTeamName = info.Team1.Name;
        AwayTeamName = info.Team2.Name;
        BestOf = info.BestOf;
    }

    /// <summary>按规则 / 池子对齐全局禁用的容量。</summary>
    public void ApplyRules(MatchRuleSet? rules, GamePools? pools = null) => GlobalBans.ApplyCapacities(rules, pools);

    /// <summary>
    /// 把某个 BO 上半场的地图抄给下半场（"下半场与上半场同图"这条决定的现成入口，界面选完图调一下即可）。
    /// 返回是否抄了（上半场还没选图 / 找不到下半场 → false）。
    /// </summary>
    public bool CopyUpperMapToLower(int boNumber)
    {
        if (Find(boNumber, MatchHalf.Upper) is not { } upper || Find(boNumber, MatchHalf.Lower) is not { } lower) return false;

        lower.MapId = upper.MapId;
        lower.MapName = upper.MapName;
        return true;
    }

    /// <summary>
    /// 给**每一个半场**重算「监管的角色 ↔ 选手」的自动 1:1 归属。
    /// 导出前调一次：界面没有监管那一格之后，导出里的那条监管归属也就不会因为"没走过那张卡"而缺席。
    /// 没有选当前上场监管的半场保持原样（老赛程 / 手改文件里的归属不会被顺手删掉）。
    /// </summary>
    public void SyncHunterAssignments()
    {
        foreach (var record in InOrder()) record.SyncHunterAssignment();
    }

    /// <summary>
    /// 把"角色 → 选手归属"（以及由它推出的天赋）**按每个半场自己的「当前上场」**补齐：
    /// 每个半场先看两队各打哪个阵营，再把该阵营"已经选中的角色"按上场顺序分给
    /// 4 名上场求生者 / 1 名上场监管者（<see cref="MatchHalfRecord.AutoAssignCharacters"/>，**只补还没分配的**）。
    ///
    /// <para>1.0.0 第二段起上场名单来自半场记录（<see cref="MatchHalfRecord.OnFieldRoster"/>），
    /// 不再从赛前信息的 <see cref="PreMatchPlayer.OnFieldOrder"/> 猜；没有选当前上场的半场什么都不补 ——
    /// 这正是"没有选择时该半场视为未填完"的落地。</para>
    /// </summary>
    public int DeriveAssignments(PreMatchInfo? preMatch)
    {
        if (preMatch == null) return 0;

        int added = 0;
        foreach (var record in InOrder())
        {
            foreach (var camp in new[] { PlayerCamp.Sur, PlayerCamp.Hun })
            {
                int teamIndex = record.TeamIndexOf(camp);
                if (teamIndex < 0) continue;

                // 监管：角色 ↔ 选手**自动 1:1**（第三段 C1）—— 当前上场的监管选手 + 选中的监管角色，
                // 没有"往哪个格子里分"这一步，所以走专门那一条。
                if (camp == PlayerCamp.Hun)
                {
                    record.SyncHunterAssignment();
                    continue;
                }

                var team = teamIndex == 0 ? preMatch.Team1 : preMatch.Team2;
                var side = teamIndex == 0 ? record.Home : record.Away;

                var characters = side.Picks
                    .Where(p => p.Camp == camp && !string.IsNullOrWhiteSpace(p.Name))
                    .Select(p => p.Name.Trim())
                    .ToList();

                record.SyncAssignments(team, camp, preMatch);
                added += record.AutoAssignCharacters(team, camp, characters, preMatch);
            }
        }

        return added;
    }

    /// <summary>
    /// 按赛程记录重建全局禁用列表：**只统计规则里标了 <see cref="MatchStep.CountsToGlobalBan"/> 的那种选择步骤**
    /// （默认规则里 = <see cref="MatchStepAction.PickSur"/> / <see cref="MatchStepAction.PickHun"/>），
    /// 进"选择它的那支队伍的该阵营"桶，槽位号 = 那个半场里同阵营第几个被选中，于是条目自然按槽位顺序排好。
    /// 返回重建出来的条目数。
    /// </summary>
    public int RebuildGlobalBans(MatchRuleSet? rules, GamePools? pools = null)
    {
        GlobalBans.Clear();
        GlobalBans.ApplyCapacities(rules, pools);

        int added = 0;
        // 2.1.8 兼容：整个赛程一次都没确认过（老工程 / 自检场景）→ 沿用旧口径，避免全局禁用凭空清空。
        bool hasSettled = InOrder().Any(record => record.Settled);
        foreach (var record in InOrder())
        {
            // 2.1.8（用户第 2/3 条）：只统计**已确认**的半场 —— 本局两个半场都确认后，
            // 这一局选过的角色才进入下一局的全局禁用；同局上下半场之间不追加。
            if (hasSettled && !record.Settled) continue;

            foreach (var (teamIndex, side) in new[] { (0, record.Home), (1, record.Away) })
            {
                var slots = new Dictionary<PlayerCamp, int>();
                foreach (var pick in side.Picks)
                {
                    if (rules != null && !rules.StepCountsToGlobalBan(pick.Action)) continue;

                    // 2.2.8 修复（用户：上一步撤回一个求生选择重新选择后，呼吸/待选没了）：
                    // 上一步清空选择写入的是**空名字记录**（按槽位定位、记录保留）——它不能进全局禁用，
                    // 但仍要占住自己的槽位号，否则后面已选角色的槽位号会整体错位。
                    int slot = slots.TryGetValue(pick.Camp, out int used) ? used : 0;
                    slots[pick.Camp] = slot + 1;
                    if (string.IsNullOrWhiteSpace(pick.Name)) continue;

                    GlobalBans.Insert(teamIndex, pick.Camp, record.BoNumber, slot, pick.Name);
                    added++;
                }
            }
        }

        // 2.2.8（用户规则）：地图全局禁用 —— **两队共享一份**，容量 = 地图池总数；
        // 只统计**已确认半场**里「选择地图」选中的图（被 ban 掉的不算）；同图只留第一条。
        GlobalMapBans.Clear();
        GlobalMapBans.ApplyCapacity(pools?.Maps.Items.Count ?? MatchRuleSet.DefaultMapGlobalBanCapacity);
        var seenMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int mapSlot = 0;
        foreach (var record in InOrder())
        {
            if (hasSettled && !record.Settled) continue;
            if (string.IsNullOrWhiteSpace(record.MapName)) continue;
            string mapName = record.MapName.Trim();
            if (!seenMaps.Add(mapName)) continue;
            GlobalMapBans.Insert(record.BoNumber, mapSlot++, mapName);
        }

        Raise(nameof(Describe));
        return added;
    }

    /// <summary>
    /// **只读地**算出"某支队伍某个阵营此刻已经背着哪些全局禁用"，供界面在角色槽里标出并拦掉不可选的角色。
    ///
    /// <para>与 <see cref="RebuildGlobalBans"/> 用同一套判定（规则里标了
    /// <see cref="MatchStep.CountsToGlobalBan"/> 的选择步骤、按赛程顺序、同阵营的槽位号递增），
    /// 但有两点不同：</para>
    /// <list type="bullet">
    ///   <item>**不改动 <see cref="GlobalBans"/>**（纯读取，想在状态栏显示装了多少条请用
    ///         <see cref="RebuildGlobalBans"/>）；</item>
    ///   <item><paramref name="excludeHalf"/> 用来**排除正在填的那个半场自己**：
    ///         一个半场里刚选中的角色当然会进全局禁用，但它不该把自己拦掉，
    ///         也不该把同半场的另一个槽位拦掉 —— 同半场不重复由界面单独拦（用一个半场内的已用名单）。</item>
    /// </list>
    ///
    /// <para>空名字（还没填的槽位占位）不计入；同名只留第一条（按赛程顺序）。</para>
    /// </summary>
    public List<GlobalBanEntry> GlobalBanEntriesFor(
        int teamIndex,
        PlayerCamp camp,
        MatchRuleSet? rules,
        MatchHalfRecord? excludeHalf = null)
    {
        var entries = new List<GlobalBanEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool hasSettled = InOrder().Any(record => record.Settled);
        foreach (var record in InOrder())
        {
            if (excludeHalf != null && ReferenceEquals(record, excludeHalf)) continue;
            // 2.1.8：未确认的半场不算全局禁用（与 RebuildGlobalBans 同口径；
            // 整个赛程一次都没确认过时沿用旧口径，与 RebuildGlobalBans 的兼容分支一致）。
            if (hasSettled && !record.Settled) continue;

            var side = teamIndex == 0 ? record.Home : record.Away;
            int slot = 0;

            foreach (var pick in side.Picks)
            {
                if (pick.Camp != camp) continue;
                if (rules != null && !rules.StepCountsToGlobalBan(pick.Action)) continue;

                int slotNumber = slot++;
                if (string.IsNullOrWhiteSpace(pick.Name)) continue;   // 空槽位不是"禁用了某个角色"（槽位号仍占着）
                if (!seen.Add(pick.Name.Trim())) continue;

                entries.Add(new GlobalBanEntry(pick.Name.Trim(), record.BoNumber, slotNumber));
            }
        }

        return entries;
    }

    /// <summary>同 <see cref="GlobalBanEntriesFor"/>，只要角色名（界面判定"能不能选"用）。</summary>
    public List<string> GlobalBanNamesFor(int teamIndex, PlayerCamp camp, MatchRuleSet? rules, MatchHalfRecord? excludeHalf = null)
        => GlobalBanEntriesFor(teamIndex, camp, rules, excludeHalf).Select(e => e.Name).ToList();

    /// <summary>
    /// 2.2.8（用户规则）：只读算出"地图全局禁用了哪些图"（供界面把候选变灰）——
    /// 与 <see cref="RebuildGlobalBans"/> 的地图池同一套口径：只算**已确认半场**里「选择地图」选中的图
    ///（整个赛程一次都没确认过时沿用旧口径 = 所有已填半场都算），同图只留第一条，<paramref name="excludeHalf"/> 排除正在填的半场。
    /// </summary>
    public List<GlobalBanEntry> GlobalMapBanEntriesFor(MatchHalfRecord? excludeHalf = null,
        int? excludeBoNumber = null)
    {
        var entries = new List<GlobalBanEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasSettled = InOrder().Any(record => record.Settled);
        int slot = 0;

        foreach (var record in InOrder())
        {
            if (excludeHalf != null && ReferenceEquals(record, excludeHalf)) continue;
            // 同 BO 上下半场是同一张图（下半场自动继承上半场）——本 BO 的选图不拦本 BO 自己的候选。
            if (excludeBoNumber is int excludedBo && record.BoNumber == excludedBo) continue;
            if (hasSettled && !record.Settled) continue;
            if (string.IsNullOrWhiteSpace(record.MapName)) continue;
            string name = record.MapName.Trim();
            if (!seen.Add(name)) continue;
            entries.Add(new GlobalBanEntry(name, record.BoNumber, slot++));
        }

        return entries;
    }

    /// <summary>同 <see cref="GlobalMapBanEntriesFor"/>，只要地图名。</summary>
    public List<string> GlobalMapBanNamesFor(MatchHalfRecord? excludeHalf = null, int? excludeBoNumber = null)
        => GlobalMapBanEntriesFor(excludeHalf, excludeBoNumber).Select(entry => entry.Name).ToList();

    /// <summary>逐条可读的问题（空列表 = 没问题）。**只返回文字，不抛异常**。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        foreach (var record in InOrder())
        {
            if (record.Home.Camp == record.Away.Camp)
                errors.Add($"{record.Title}：队伍1与队伍2的阵营都是{record.Home.CampLabel}（一个半场里两队必须分处不同阵营）");

            if (record.HomeScore < 0 || record.AwayScore < 0)
                errors.Add($"{record.Title}：得分为负（队伍1 {record.HomeScore}、队伍2 {record.AwayScore}）");

            if (record.DurationSeconds < 0) errors.Add($"{record.Title}：对局用时为负");

            // 小分只允许五种（老赛程文件里的分数也按这五种查；越界的逃出人数同样只给文字）
            errors.AddRange(record.ValidateMinorScore());

            // 本轮新增的两样（角色归属 / 天赋）也进同一份可读问题清单：
            // 校验一律**只返回文字、不抛异常**（这是本项目从 0.4.6 起就定下的做法）。
            errors.AddRange(record.ValidateAssignments());
            errors.AddRange(record.ValidateTalents());

            if (record.Half == MatchHalf.Lower && Find(record.BoNumber, MatchHalf.Upper) is { } upper
                && !string.IsNullOrWhiteSpace(upper.MapName) && !string.IsNullOrWhiteSpace(record.MapName)
                && !string.Equals(upper.MapName, record.MapName, StringComparison.Ordinal))
            {
                errors.Add($"{record.Title}的地图「{record.MapName}」与上半场的「{upper.MapName}」不一致（下半场与上半场同图）");
            }
        }

        foreach (var group in Halves.GroupBy(h => (h.BoNumber, h.Half)).Where(g => g.Count() > 1))
            errors.Add($"第{group.Key.BoNumber}局{group.Key.Half.Label()}有 {group.Count()} 条重复记录");

        errors.AddRange(GlobalBans.Validate());
        errors.AddRange(GlobalMapBans.Validate());
        return errors;
    }

    /// <summary>
    /// 带赛前名单的完整校验：在 <see cref="Validate()"/> 之外，再逐半场检查**「当前上场」**
    /// （4 求生 + 1 监管、两侧不同队、ID 在对应队伍名单里 —— 见 <see cref="MatchHalfRecord.ValidateOnField"/>）。
    /// 没有选择当前上场的半场会被判成"未填完"并给出可读文字。**只返回文字，不抛异常。**
    /// </summary>
    public List<string> Validate(PreMatchInfo? preMatch)
    {
        var errors = Validate();
        if (preMatch == null) return errors;

        foreach (var record in InOrder()) errors.AddRange(record.ValidateOnField(preMatch));
        return errors;
    }

    /// <summary>一句话摘要（状态栏用）。</summary>
    public string Describe()
        => $"{TeamText()} · BO{BestOf} · {Halves.Count} 个半场 · 全局禁用 {GlobalBans.TotalCount} 条";

    /// <summary>拷一份。</summary>
    public MatchSchedule Clone()
    {
        var copy = new MatchSchedule
        {
            HomeTeamName = HomeTeamName,
            AwayTeamName = AwayTeamName,
            BestOf = BestOf,
            LootPlayerName = LootPlayerName,               // 摸金模式的当前上场选手跟着走
            LootPlayerPlatform = LootPlayerPlatform,
            LootScore = LootScore,
        };

        copy.SetTraitForTeam(0, _homeTeamTrait);   // 2.2.0：两队特质跟着走
        copy.SetTraitForTeam(1, _awayTeamTrait);

        foreach (var record in Halves) copy.Halves.Add(record.Clone());

        copy.GlobalBans.ApplyCapacities(null);
        foreach (var bucket in GlobalBans.All)
        {
            copy.GlobalBans.For(bucket.TeamIndex, bucket.Camp).Capacity = bucket.Capacity;   // 容量也照抄
            foreach (var entry in bucket.Entries)
                copy.GlobalBans.Insert(bucket.TeamIndex, bucket.Camp, entry.BoNumber, entry.SlotNumber, entry.Name);
        }

        copy.GlobalMapBans.ApplyCapacity(GlobalMapBans.Capacity);
        foreach (var entry in GlobalMapBans.Entries)
            copy.GlobalMapBans.Insert(entry.BoNumber, entry.SlotNumber, entry.Name);

        return copy;
    }

    /// <summary>
    /// 把另一份赛程的内容拷进**当前实例**（界面绑定不会断）。返回 this，便于链式使用。
    /// 工程加载时 <see cref="DirectorProject.Schedule"/> 是只读属性，不能整份替换，所以走这里。
    /// </summary>
    public MatchSchedule CopyFrom(MatchSchedule source)
    {
        if (ReferenceEquals(this, source)) return this;

        HomeTeamName = source.HomeTeamName;
        AwayTeamName = source.AwayTeamName;
        BestOf = source.BestOf;
        LootPlayerName = source.LootPlayerName;               // 摸金模式的当前上场选手（工程 Load 走这里）
        LootPlayerPlatform = source.LootPlayerPlatform;
        LootScore = source.LootScore;
        SetTraitForTeam(0, source._homeTeamTrait);   // 2.2.0：工程 Load 走这里，特质必须跟着拷
        SetTraitForTeam(1, source._awayTeamTrait);

        Halves.Clear();
        foreach (var record in source.Halves) Halves.Add(record.Clone());

        GlobalBans.Clear();
        foreach (var bucket in source.GlobalBans.All)
        {
            var target = GlobalBans.For(bucket.TeamIndex, bucket.Camp);
            target.Capacity = bucket.Capacity;
            foreach (var entry in bucket.Entries)
                GlobalBans.Insert(bucket.TeamIndex, bucket.Camp, entry.BoNumber, entry.SlotNumber, entry.Name);
        }

        GlobalMapBans.Clear();
        GlobalMapBans.ApplyCapacity(source.GlobalMapBans.Capacity);
        foreach (var entry in source.GlobalMapBans.Entries)
            GlobalMapBans.Insert(entry.BoNumber, entry.SlotNumber, entry.Name);

        ClearActiveHalf();   // 工程是换一份进来：界面光标属于上一份工程，不跟着走
        Raise(nameof(Describe));
        return this;
    }

    private string TeamText()
    {
        string home = string.IsNullOrWhiteSpace(HomeTeamName) ? "队伍1" : HomeTeamName;
        string away = string.IsNullOrWhiteSpace(AwayTeamName) ? "队伍2" : AwayTeamName;
        return $"{home} vs {away}";
    }
}

/// <summary>
/// 赛程的 JSON 导出 / 读回。**本程序可再读回且往返一致**（用户要求）；
/// 与规则文件共用一套 JSON 设置（枚举写成名字、认不出来的写法不抛异常）。
///
/// <para>与 <see cref="MatchRulesFile"/> 同样的"缺字段 ≠ 空值"做法：所有数字字段在 DTO 里都是
/// 可空类型，文件里没有这个键时保持模型默认值（例如得分缺失是"还没填"，不是"0 分"）。</para>
/// </summary>
public static class MatchScheduleJson
{
    /// <summary>默认文件名。</summary>
    public const string DefaultFileName = "赛程.json";

    /// <summary>默认落点：<c>&lt;程序目录&gt;\schedule\赛程.json</c>。</summary>
    public static string DefaultPath => Path.Combine(AppPaths.ScheduleDirectory, DefaultFileName);

    /// <summary>写到 JSON。目录不存在会自动创建；失败返回 false + 可读原因（不抛异常）。</summary>
    public static bool Save(MatchSchedule schedule, string? path, out string? error)
    {
        error = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        try
        {
            string json = JsonSerializer.Serialize(ScheduleDto.From(schedule), MatchJsonOptions.Write);
            string? directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(target, json);   // UTF-8 无 BOM
            return true;
        }
        catch (Exception ex)
        {
            error = $"写赛程文件失败：{ex.Message}（{target}）";
            return false;
        }
    }

    /// <summary>写到默认落点。</summary>
    public static bool Save(MatchSchedule schedule, out string? error) => Save(schedule, null, out error);

    /// <summary>
    /// 读回来。**永远返回一个可用的 <see cref="MatchSchedule"/>**（文件不存在 / 读坏了 → 空赛程 + 可读原因）。
    /// </summary>
    public static MatchSchedule Load(string? path, out string? error)
    {
        error = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        if (!File.Exists(target))
        {
            error = $"找不到赛程文件：{target}";
            return new MatchSchedule();
        }

        try
        {
            var dto = JsonSerializer.Deserialize<ScheduleDto>(File.ReadAllText(target), MatchJsonOptions.Read);
            if (dto == null)
            {
                error = $"赛程文件内容为空：{target}";
                return new MatchSchedule();
            }

            return dto.ToModel();
        }
        catch (Exception ex)
        {
            error = $"读赛程文件失败：{ex.Message}（{target}）";
            return new MatchSchedule();
        }
    }

    /// <summary>读默认落点。</summary>
    public static MatchSchedule Load(out string? error) => Load(null, out error);

    /// <summary>
    /// 序列化成可直接嵌入 <c>project.json</c> 的 JSON 对象。**复用同一套
    /// <see cref="ScheduleDto"/> / <see cref="MatchJsonOptions"/>**，所以工程内嵌的 schedule
    /// 与「导出赛程」是同一个格式，不另造一套。
    /// </summary>
    public static JsonElement ToJsonElement(MatchSchedule schedule)
        => JsonSerializer.SerializeToElement(ScheduleDto.From(schedule), MatchJsonOptions.Write);

    /// <summary>
    /// 从 <c>project.json</c> 的 <c>schedule</c> 段读回。**不抛异常**：不是对象 / 字段类型错 →
    /// 空赛程 + 可读原因（只影响赛程，工程其它段照常）。与 <see cref="Load(string?, out string?)"/>
    /// 共用 <see cref="ScheduleDto"/> 与读设置。
    /// </summary>
    public static MatchSchedule FromJsonElement(JsonElement element, out string? error)
    {
        error = null;

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            error = "schedule 段为空";
            return new MatchSchedule();
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = $"schedule 段类型不对：应为对象，实际是 {element.ValueKind}";
            return new MatchSchedule();
        }

        try
        {
            var dto = element.Deserialize<ScheduleDto>(MatchJsonOptions.Read);
            if (dto == null)
            {
                error = "schedule 段内容为空";
                return new MatchSchedule();
            }

            return dto.ToModel();
        }
        catch (Exception ex)
        {
            error = "schedule 段读不回来：" + ex.Message;
            return new MatchSchedule();
        }
    }

    // ---------------------------------------------------------------- DTO

    private sealed class ScheduleDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;

        /// <summary>可空：缺字段时保持默认赛制（BO3），而不是被读成 BO1。</summary>
        [JsonPropertyName("bestOf")] public int? BestOf { get; set; }

        [JsonPropertyName("homeTeam")] public string? HomeTeam { get; set; }
        [JsonPropertyName("awayTeam")] public string? AwayTeam { get; set; }

        /// <summary>
        /// 两队各自的监管辅助特质（2.2.0）。值 = <see cref="TraitCatalog.Key"/>；
        /// **缺字段 = null = 未选**（老赛程文件 / 老工程读进来不会因为没这个键而报错）。
        /// </summary>
        [JsonPropertyName("homeTeamTrait")] public string? HomeTeamTrait { get; set; }

        [JsonPropertyName("awayTeamTrait")] public string? AwayTeamTrait { get; set; }

        /// <summary>
        /// **摸金模式的当前上场选手名字**（2026-11-01，纯新增）。选填：空 / 没填时
        /// <see cref="From"/> 留 <c>null</c>，<see cref="MatchJsonOptions.Write"/> 的"不写 null"
        /// 会让这个键直接省略 —— 普通赛程文件（包括加这个字段之前的老文件）往返**字节不变**。
        /// </summary>
        [JsonPropertyName("lootPlayer")] public string? LootPlayer { get; set; }

        /// <summary>
        /// 摸金模式的上场选手平台（<c>phone</c> / <c>pc</c>）。**只在 <see cref="LootPlayer"/> 非空时写出**，
        /// 缺键 / 认不出来的值 = 默认 <see cref="LootPlayerPlatform.Phone"/>（读回兼容）。
        /// </summary>
        [JsonPropertyName("lootPlatform")] public string? LootPlatform { get; set; }

        /// <summary>摸金模式本场得分；null = 未填，不写键。</summary>
        [JsonPropertyName("lootScore")] public int? LootScore { get; set; }

        [JsonPropertyName("halves")] public List<HalfDto> Halves { get; set; } = new();
        [JsonPropertyName("globalBans")] public List<BucketDto> GlobalBans { get; set; } = new();

        /// <summary>2.2.8：地图全局禁用（两队共享）。**空时留 null（不写这个键）**，老赛程文件往返字节不变。</summary>
        [JsonPropertyName("globalMapBans")] public List<EntryDto>? GlobalMapBans { get; set; }

        /// <summary>2.2.8：地图全局禁用容量（= 地图池数）。空池 / 老文件时 null。</summary>
        [JsonPropertyName("globalMapBanCapacity")] public int? GlobalMapBanCapacity { get; set; }

        /// <summary>
        /// 每个 BO 的大分 / 小分合计。**派生字段，只写不读**（读回来一律由
        /// <see cref="SeriesScore.Compute(MatchSchedule)"/> 按半场重算，绝不信任文件里的旧结果）。
        /// </summary>
        [JsonPropertyName("boScores")] public List<BoScoreDto>? BoScores { get; set; }

        /// <summary>系列总大分 / 总小分 / 状态 / 胜者。同样是派生字段，只写不读。</summary>
        [JsonPropertyName("series")] public SeriesDto? Series { get; set; }

        public static ScheduleDto From(MatchSchedule schedule)
        {
            var series = SeriesScore.Compute(schedule);

            return new ScheduleDto
            {
                BestOf = schedule.BestOf,
                HomeTeam = schedule.HomeTeamName,
                AwayTeam = schedule.AwayTeamName,
                HomeTeamTrait = schedule.TraitForTeam(0),
                AwayTeamTrait = schedule.TraitForTeam(1),
                // 摸金模式：只在有选手名字时才写这两个键（老赛程 / 普通赛程文件字节不变）。
                LootPlayer = string.IsNullOrWhiteSpace(schedule.LootPlayerName) ? null : schedule.LootPlayerName,
                LootPlatform = string.IsNullOrWhiteSpace(schedule.LootPlayerName)
                    ? null
                    : schedule.LootPlayerPlatform.JsonName(),
                LootScore = schedule.LootScore,
                Halves = schedule.InOrder().Select(r => HalfDto.From(r, schedule.IsTiebreakHalf(r))).ToList(),
                GlobalBans = schedule.GlobalBans.All.Select(BucketDto.From).ToList(),
                GlobalMapBans = schedule.GlobalMapBans.Count == 0
                    ? null
                    : schedule.GlobalMapBans.Entries.Select(EntryDto.From).ToList(),
                GlobalMapBanCapacity = schedule.GlobalMapBans.Count == 0 ? null : schedule.GlobalMapBans.Capacity,
                BoScores = series.Bos.Append(series.Tiebreak).Select(BoScoreDto.From).ToList(),
                Series = SeriesDto.From(series),
            };
        }

        public MatchSchedule ToModel()
        {
            var schedule = new MatchSchedule
            {
                BestOf = BestOf ?? PreMatchInfo.DefaultBestOf,
                HomeTeamName = HomeTeam ?? string.Empty,
                AwayTeamName = AwayTeam ?? string.Empty,
            };

            // 2.2.0：缺字段 = null = 未选；认不出来的 Key 由 SetTraitForTeam 统一按"未选"处理。
            schedule.SetTraitForTeam(0, HomeTeamTrait);
            schedule.SetTraitForTeam(1, AwayTeamTrait);

            // 摸金模式（2026-11-01）：缺键 = 空名字（普通赛程）；平台缺键 / 认不出来 = 默认「手机」。
            schedule.LootPlayerName = LootPlayer ?? string.Empty;
            if (LootPlayerPlatformLabels.TryParse(LootPlatform, out var lootPlatform))
                schedule.LootPlayerPlatform = lootPlatform;
            schedule.LootScore = LootScore;

            foreach (var half in Halves)
            {
                var record = new MatchHalfRecord(half.Bo ?? 1, half.Half ?? MatchHalf.Upper, half.Tiebreak)
                {
                    MapId = half.MapId,
                    MapName = half.Map ?? string.Empty,
                    HomeScore = half.HomeScore ?? 0,
                    AwayScore = half.AwayScore ?? 0,
                    DurationSeconds = half.DurationSeconds ?? 0,
                };

                ApplySide(record.Home, half.Home);
                ApplySide(record.Away, half.Away);

                // 新字段：老赛程文件没有这个键（= null）时两个分数原样保留，不清空。
                if (half.SurvivorEscapes.HasValue) record.SurvivorEscapes = half.SurvivorEscapes;

                foreach (var mapBan in half.MapBans ?? []) record.MapBans.Add(mapBan);
                record.SetBanCounts(MatchStepAction.BanSur, half.BanSurCounts);
                record.SetBanCounts(MatchStepAction.BanHun, half.BanHunCounts);
                if (half.BpSlots is { Count: > 0 } bpSlots)
                {
                    record.SetBpSlots(bpSlots
                        .Select(text => Enum.TryParse<MatchStepAction>(text, ignoreCase: true, out var action)
                            ? action
                            : MatchStepAction.None)
                        .Where(MatchHalfRecord.IsBpSlotAction));
                }

                foreach (var assignment in half.Assignments ?? [])
                    record.Assignments.Add(new CharacterAssignment(assignment.Player, assignment.Camp ?? PlayerCamp.Sur, assignment.Character));

                foreach (var talent in half.Talents ?? [])
                {
                    var selection = new TalentSelection(talent.Player, talent.Camp ?? PlayerCamp.Sur);
                    selection.SetSlots(talent.Slots ?? []);
                    record.Talents.Add(selection);
                }

                // 当前上场（1.0.0 第二段）：老赛程没有这个键 = null → 半场记录保持"没选"（未填完）
                if (half.OnField is { } onField)
                {
                    var survivors = onField.Survivors ?? [];
                    for (int i = 0; i < MatchHalfRecord.OnFieldSurvivorCount; i++)
                    {
                        string id = i < survivors.Count ? survivors[i] : string.Empty;
                        record.TrySetOnFieldSurvivor(i, id, out _);
                    }

                    record.TrySetOnFieldHunter(onField.Hunter, out _);
                }

                // 1.0.45：角色分配确认版本（老赛程没有这个键 = null → 版本 0 = 没确认过）。
                if (half.AssignmentConfirm is int confirmVersion)
                    record.AssignmentConfirmVersion = confirmVersion;

                if (half.Settled == true) record.Settle();

            if (!string.IsNullOrWhiteSpace(half.AssignmentConfirmSig))
                record.AssignmentConfirmSignature = half.AssignmentConfirmSig;

                schedule.Halves.Add(record);
            }

            // 全局禁用：**不照文件里的顺序**，一律按 (BO序号, 槽位号) 重新插一遍，
            // 这样即使有人手改过文件里的顺序，装出来的也仍然是槽位顺序。
            foreach (var bucket in GlobalBans)
            {
                foreach (var entry in bucket.Entries)
                    schedule.GlobalBans.Insert(bucket.Team, bucket.Camp ?? PlayerCamp.Sur, entry.Bo ?? 1, entry.Slot ?? 0, entry.Name);
            }

            schedule.GlobalBans.ApplyCapacities(null);
            foreach (var bucket in GlobalBans)
            {
                if (bucket.Capacity.HasValue) schedule.GlobalBans.For(bucket.Team, bucket.Camp ?? PlayerCamp.Sur).Capacity = Math.Max(0, bucket.Capacity.Value);
            }

            // 2.2.8：地图全局禁用池（两队共享；按进入顺序插、同名忽略）
            foreach (var entry in GlobalMapBans ?? [])
                schedule.GlobalMapBans.Insert(entry.Bo ?? 1, entry.Slot ?? 0, entry.Name);
            schedule.GlobalMapBans.ApplyCapacity(
                GlobalMapBanCapacity ?? MatchRuleSet.DefaultMapGlobalBanCapacity);

            return schedule;
        }

        private static void ApplySide(MatchTeamHalf target, SideDto? source)
        {
            if (source == null) return;

            target.Camp = source.Camp ?? PlayerCamp.Sur;
            target.Bans.Clear();
            target.Picks.Clear();

            foreach (var ban in source.Bans) target.Bans.Add(new CharacterChoice(ban.Name, ban.Camp ?? PlayerCamp.Sur, ban.Action ?? MatchStepAction.BanSur));
            foreach (var pick in source.Picks) target.Picks.Add(new CharacterChoice(pick.Name, pick.Camp ?? PlayerCamp.Sur, pick.Action ?? MatchStepAction.PickSur));
        }
    }

    private sealed class HalfDto
    {
        [JsonPropertyName("bo")] public int? Bo { get; set; }
        [JsonPropertyName("tiebreak")] public bool Tiebreak { get; set; }
        [JsonPropertyName("half")] public MatchHalf? Half { get; set; }
        [JsonPropertyName("mapId")] public string? MapId { get; set; }
        [JsonPropertyName("map")] public string? Map { get; set; }

        /// <summary>
        /// 本半场被禁用的地图（有序）。**空表时留 null（= 不写这个键）**，
        /// 所以没有填过地图禁用的赛程文件与加这个字段之前**字节一致**（"缺字段 ≠ 空值"的同一套做法）。
        /// </summary>
        [JsonPropertyName("mapBans")] public List<string>? MapBans { get; set; }

        /// <summary>
        /// 本半场的**角色 → 选手归属**（选手用稳定 ID）。**空表时留 null（= 不写这个键）**，
        /// 所以没有分配过角色的老赛程文件与加这个字段之前**字节一致**。
        /// </summary>
        [JsonPropertyName("assignments")] public List<AssignmentDto>? Assignments { get; set; }

        /// <summary>本半场每名上场选手的天赋选择。**空表时留 null（不写键）**，理由同上。</summary>
        [JsonPropertyName("talents")] public List<TalentDto>? Talents { get; set; }

        /// <summary>
        /// 本半场的**当前上场**（求生侧 4 个位置 + 监管侧 1 名，稳定选手 ID）。
        /// 一个都没选时留 null（不写键），所以老赛程文件往返不多出这个键。
        /// </summary>
        [JsonPropertyName("onField")] public OnFieldDto? OnField { get; set; }

        /// <summary>
        /// 求生角色分配的确认版本号（1.0.45）。0 = 没确认过 → <see cref="From"/> 留 null（不写键），
        /// 老赛程文件往返仍然字节一致；读回后按版本号 &gt; 0 恢复"确认过"。
        /// </summary>
        [JsonPropertyName("assignmentConfirm")] public int? AssignmentConfirm { get; set; }

        /// <summary>2.1.8：本半场是否已确认结算。false 时不写这个键（老文件往返字节一致）。</summary>
        [JsonPropertyName("settled")] public bool? Settled { get; set; }

        /// <summary>2.3.1：本局 BP 设置 —— 求生禁用每轮数量覆盖。null = 沿用规则。</summary>
        [JsonPropertyName("banSurCounts")] public List<int>? BanSurCounts { get; set; }

        /// <summary>2.3.1：本局 BP 设置 —— 监管禁用每轮数量覆盖。null = 沿用规则。</summary>
        [JsonPropertyName("banHunCounts")] public List<int>? BanHunCounts { get; set; }

        /// <summary>2.3.1：本局 BP 槽位顺序（每个元素一个槽位，动作名）；null = 沿用规则。</summary>
        [JsonPropertyName("bpSlots")] public List<string>? BpSlots { get; set; }

        /// <summary>确认那一刻的求生归属指纹（1.0.51）；没确认过时 null（不写键，老文件往返不变）。
        /// </summary>
        [JsonPropertyName("assignmentConfirmSig")] public string? AssignmentConfirmSig { get; set; }

        [JsonPropertyName("home")] public SideDto? Home { get; set; }
        [JsonPropertyName("away")] public SideDto? Away { get; set; }
        [JsonPropertyName("homeScore")] public int? HomeScore { get; set; }
        [JsonPropertyName("awayScore")] public int? AwayScore { get; set; }
        [JsonPropertyName("durationSeconds")] public int? DurationSeconds { get; set; }

        /// <summary>
        /// 新赛程的求生者逃出人数 0..4。**null 时省略这个键**（老赛程文件往返不多出这个键）；
        /// 读回来按它 + 两队阵营重算 <see cref="HalfDto.HomeScore"/> / <see cref="HalfDto.AwayScore"/>。
        /// </summary>
        [JsonPropertyName("survivorEscapes")] public int? SurvivorEscapes { get; set; }

        /// <summary>本半场小分（求生方:监管方）的只读快照，给人看 / 给导出核对；读回时一律重算。</summary>
        [JsonPropertyName("minorScore")] public string? MinorScore { get; set; }

        /// <summary>
        /// 写一个半场。<paramref name="isTiebreakHalf"/> 为 false（非加赛）时**不写 durationSeconds**
        /// —— DTO 里是 <c>null</c>，<see cref="MatchJsonOptions.Write"/> 的"不写 null"会让这个键直接省略。
        /// 用户要求：用时只在加赛半场导出，非加赛半场留空。
        /// </summary>
        public static HalfDto From(MatchHalfRecord record, bool isTiebreakHalf) => new()
        {
            Bo = record.BoNumber,
            Tiebreak = record.IsTiebreak,
            Half = record.Half,
            MapId = record.MapId,
            Map = record.MapName,
            MapBans = record.MapBans.Count == 0 ? null : record.MapBans.ToList(),
            BanSurCounts = record.BanSurCountsOverride?.ToList(),
            BanHunCounts = record.BanHunCountsOverride?.ToList(),
            BpSlots = record.BpSlotsOverride?.Select(action => action.ToString()).ToList(),
            Assignments = record.Assignments.Count == 0 ? null : record.Assignments.Select(AssignmentDto.From).ToList(),
            Talents = record.Talents.Count == 0 ? null : record.Talents.Select(TalentDto.From).ToList(),
            OnField = OnFieldDto.From(record),
            AssignmentConfirm = record.AssignmentConfirmVersion > 0 ? record.AssignmentConfirmVersion : null,
            Settled = record.Settled ? true : null,

            AssignmentConfirmSig = record.AssignmentConfirmSignature.Length > 0 ? record.AssignmentConfirmSignature : null,
            Home = SideDto.From(record.Home),
            Away = SideDto.From(record.Away),
            HomeScore = record.HomeScore,
            AwayScore = record.AwayScore,
            DurationSeconds = isTiebreakHalf ? record.DurationSeconds : null,
            SurvivorEscapes = record.SurvivorEscapes,
            MinorScore = record.MinorText,
        };
    }

    private sealed class SideDto
    {
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }
        [JsonPropertyName("bans")] public List<ChoiceDto> Bans { get; set; } = new();
        [JsonPropertyName("picks")] public List<ChoiceDto> Picks { get; set; } = new();

        public static SideDto From(MatchTeamHalf side) => new()
        {
            Camp = side.Camp,
            Bans = side.Bans.Select(ChoiceDto.From).ToList(),
            Picks = side.Picks.Select(ChoiceDto.From).ToList(),
        };
    }

    private sealed class ChoiceDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }
        [JsonPropertyName("action")] public MatchStepAction? Action { get; set; }

        public static ChoiceDto From(CharacterChoice choice) => new()
        {
            Name = choice.Name,
            Camp = choice.Camp,
            Action = choice.Action,
        };
    }

    /// <summary>一个半场里的一条"角色 → 选手归属"（选手用稳定 ID）。</summary>
    private sealed class AssignmentDto
    {
        [JsonPropertyName("player")] public string? Player { get; set; }
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }
        [JsonPropertyName("character")] public string? Character { get; set; }

        public static AssignmentDto From(CharacterAssignment assignment) => new()
        {
            Player = assignment.PlayerId,
            Camp = assignment.Camp,
            Character = assignment.CharacterName,
        };
    }

    /// <summary>
    /// 本半场的**当前上场**（1.0.0 第二段）：求生侧 4 个位置 + 监管侧 1 名，都是稳定选手 ID。
    /// 一个都没选时 <see cref="From"/> 返回 null（不写键），老赛程文件往返不多出这个键。
    /// </summary>
    private sealed class OnFieldDto
    {
        [JsonPropertyName("survivors")] public List<string>? Survivors { get; set; }
        [JsonPropertyName("hunter")] public string? Hunter { get; set; }

        public static OnFieldDto? From(MatchHalfRecord record)
        {
            if (!record.HasOnFieldSelection) return null;

            return new OnFieldDto
            {
                Survivors = record.OnFieldSurvivorIds.ToList(),
                Hunter = record.OnFieldHunterId.Length == 0 ? null : record.OnFieldHunterId,
            };
        }
    }

    /// <summary>一名选手的天赋选择（只写选中的号，不写 4 个布尔值）。</summary>
    private sealed class TalentDto
    {
        [JsonPropertyName("player")] public string? Player { get; set; }
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }

        /// <summary>选中的天赋号（1..4，最多两个）。空表时留 null（不写键）。</summary>
        [JsonPropertyName("slots")] public List<int>? Slots { get; set; }

        public static TalentDto From(TalentSelection talent) => new()
        {
            Player = talent.PlayerId,
            Camp = talent.Camp,
            Slots = talent.Slots.Count == 0 ? null : talent.Slots.ToList(),
        };
    }

    /// <summary>一个 BO 的派生比分（大分 / 小分合计）。只写不读。</summary>
    private sealed class BoScoreDto
    {
        [JsonPropertyName("bo")] public int Bo { get; set; }
        [JsonPropertyName("tiebreak")] public bool Tiebreak { get; set; }
        [JsonPropertyName("complete")] public bool Complete { get; set; }
        [JsonPropertyName("counted")] public bool Counted { get; set; }
        [JsonPropertyName("homeMajor")] public int HomeMajor { get; set; }
        [JsonPropertyName("awayMajor")] public int AwayMajor { get; set; }
        [JsonPropertyName("homeMinor")] public int HomeMinor { get; set; }
        [JsonPropertyName("awayMinor")] public int AwayMinor { get; set; }

        public static BoScoreDto From(BoScore score) => new()
        {
            Bo = score.BoNumber,
            Tiebreak = score.IsTiebreak,
            Complete = score.IsComplete,
            Counted = score.Counted,
            HomeMajor = score.HomeMajor,
            AwayMajor = score.AwayMajor,
            HomeMinor = score.HomeMinor,
            AwayMinor = score.AwayMinor,
        };
    }

    /// <summary>系列的派生比分与状态（总大分 / 总小分 / 状态 / 胜者）。只写不读。</summary>
    private sealed class SeriesDto
    {
        [JsonPropertyName("bestOf")] public int BestOf { get; set; }
        [JsonPropertyName("totalMajorHome")] public int TotalMajorHome { get; set; }
        [JsonPropertyName("totalMajorAway")] public int TotalMajorAway { get; set; }
        [JsonPropertyName("totalMinorHome")] public int TotalMinorHome { get; set; }
        [JsonPropertyName("totalMinorAway")] public int TotalMinorAway { get; set; }
        [JsonPropertyName("status")] public string? Status { get; set; }
        [JsonPropertyName("winner")] public string? Winner { get; set; }
        [JsonPropertyName("text")] public string? Text { get; set; }
        [JsonPropertyName("issues")] public List<string>? Issues { get; set; }

        public static SeriesDto From(SeriesScore series) => new()
        {
            BestOf = series.BestOf,
            TotalMajorHome = series.TotalMajorHome,
            TotalMajorAway = series.TotalMajorAway,
            TotalMinorHome = series.TotalMinorHome,
            TotalMinorAway = series.TotalMinorAway,
            Status = series.StatusText,
            Winner = series.WinnerText,
            Text = series.SeriesText,
            Issues = series.Issues.Count == 0 ? null : series.Issues.ToList(),
        };
    }

    private sealed class BucketDto
    {
        [JsonPropertyName("team")] public int Team { get; set; }
        [JsonPropertyName("camp")] public PlayerCamp? Camp { get; set; }
        [JsonPropertyName("capacity")] public int? Capacity { get; set; }
        [JsonPropertyName("entries")] public List<EntryDto> Entries { get; set; } = new();

        public static BucketDto From(GlobalBanBucket bucket) => new()
        {
            Team = bucket.TeamIndex,
            Camp = bucket.Camp,
            Capacity = bucket.Capacity,
            Entries = bucket.Entries.Select(EntryDto.From).ToList(),
        };
    }

    private sealed class EntryDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("bo")] public int? Bo { get; set; }
        [JsonPropertyName("slot")] public int? Slot { get; set; }

        public static EntryDto From(GlobalBanEntry entry) => new()
        {
            Name = entry.Name,
            Bo = entry.BoNumber,
            Slot = entry.SlotNumber,
        };
    }
}

/// <summary>
/// 赛程的 Excel 导出（**用本项目已有的 ClosedXML**，给人看 / 发别人）。
/// 一个半场一行；另有一张「全局禁用」表列出四个桶（条目按槽位顺序）。
///
/// <para>列名刻意写清楚（用户要求"列名清楚"）：BO / 加赛 / 半场 / 地图 / 各方阵营 /
/// 队伍1 / 队伍2 各自的 ban 与 pick 角色 / 得分 / 对局用时，以及本轮新增的**角色归属**与**天赋**。
/// 角色格写成「角色名（求生角色）」这种，多个角色用「、」隔开并保留顺序。</para>
///
/// <para>**本轮新增的七列追加在末尾（第 17..23 列）**：逃出人数 / 小分 / 本 BO 大分 /
/// 系列大分 / 系列小分 / 系列状态 / 系列胜者。既有 16 列（含第 15/16 列的归属与天赋）的列号一个字都没动，
/// 所以自检里那三个硬编码列索引仍然指着队伍1得分 / 队伍2得分 / 对局用时（见 <see cref="Headers"/>）。</para>
/// </summary>
public static class MatchScheduleExcel
{
    /// <summary>默认文件名。</summary>
    public const string DefaultFileName = "赛程.xlsx";

    /// <summary>默认落点：<c>&lt;程序目录&gt;\schedule\赛程.xlsx</c>。</summary>
    public static string DefaultPath => Path.Combine(AppPaths.ScheduleDirectory, DefaultFileName);

    /// <summary>「赛程」表的列数。</summary>
    public const int ColumnCount = 23;

    /// <summary>
    /// 「赛程」表的表头（自检也会核对这几个名字）。
    /// **14 列是既有顺序，一个字都没动**；第 15/16 列是「角色归属」「天赋」，
    /// 本轮新增的**逃出人数 / 小分 / 每 BO 大分 / 系列比分 / 状态 / 胜者**一律**追加在末尾（17..23）**，
    /// 这样既有的列号全部不变（自检里那三个硬编码列索引仍然指着得分与用时）。
    /// </summary>
    public static readonly string[] Headers =
    [
        "BO", "加赛", "半场", "地图", "队伍1阵营", "队伍1 ban 角色", "队伍1 pick 角色",
        "队伍2阵营", "队伍2 ban 角色", "队伍2 pick 角色", "队伍1得分", "队伍2得分", "对局用时（秒）", "对局用时",
        "角色归属", "天赋",
        "逃出人数", "小分", "本 BO 大分", "系列大分", "系列小分", "系列状态", "系列胜者",
    ];

    private const string SheetName = "赛程";
    private const string GlobalBanSheetName = "全局禁用";
    private const string HelpSheetName = "说明";

    /// <summary>生成工作簿（内存里，不落盘）；导出与自检共用。</summary>
    public static XLWorkbook BuildWorkbook(MatchSchedule schedule)
    {
        var workbook = new XLWorkbook();
        BuildScheduleSheet(workbook, schedule);
        BuildGlobalBanSheet(workbook, schedule);
        BuildHelpSheet(workbook);
        return workbook;
    }

    /// <summary>导出到 <paramref name="path"/>（默认 = <see cref="DefaultPath"/>）。失败返回 false + 可读原因。</summary>
    public static bool Export(MatchSchedule schedule, string? path, out string? error)
    {
        error = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            using var workbook = BuildWorkbook(schedule);
            workbook.SaveAs(target);
            return true;
        }
        catch (Exception ex)
        {
            error = $"导出赛程 Excel 失败：{ex.Message}（{target}）";
            return false;
        }
    }

    /// <summary>导出到默认落点。</summary>
    public static bool Export(MatchSchedule schedule, out string? error) => Export(schedule, null, out error);

    // ---------------------------------------------------------------- 各张表

    private static void BuildScheduleSheet(XLWorkbook workbook, MatchSchedule schedule)
    {
        var sheet = workbook.Worksheets.Add(SheetName);

        string title = $"赛程与对局记录 · {TeamText(schedule)} · BO{schedule.BestOf} · 每半场一行";
        sheet.Cell(1, 1).Value = title;
        var titleRange = sheet.Range(1, 1, 1, ColumnCount);
        titleRange.Merge();
        titleRange.Style.Font.Bold = true;
        titleRange.Style.Font.FontSize = 12;
        titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        titleRange.Style.Fill.BackgroundColor = XLColor.FromArgb(0x2B, 0x2B, 0x2B);
        titleRange.Style.Font.FontColor = XLColor.FromArgb(0xDC, 0xDC, 0xDC);
        sheet.Row(1).Height = 24;

        for (int i = 0; i < Headers.Length; i++) sheet.Cell(2, i + 1).Value = Headers[i];

        var header = sheet.Range(2, 1, 2, ColumnCount);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(0x3D, 0x8B, 0xB5);
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        // 系列比分只算一次：每行按 BO 序号取（提前结束后面的 BO 仍然显示自己的大分，
        // 但不算进系列总分 —— 是否算进总分由 SeriesScore 的 Counted 决定）。
        var series = SeriesScore.Compute(schedule);

        int row = 3;
        foreach (var record in schedule.InOrder())
        {
            sheet.Cell(row, 1).Value = record.BoNumber;
            sheet.Cell(row, 2).Value = record.IsTiebreak ? "是" : "否";
            sheet.Cell(row, 3).Value = record.Half.Label();
            sheet.Cell(row, 4).Value = record.MapName;
            sheet.Cell(row, 5).Value = record.Home.CampLabel;
            sheet.Cell(row, 6).Value = JoinChoices(record.Home.Bans);
            sheet.Cell(row, 7).Value = JoinChoices(record.Home.Picks);
            sheet.Cell(row, 8).Value = record.Away.CampLabel;
            sheet.Cell(row, 9).Value = JoinChoices(record.Away.Bans);
            sheet.Cell(row, 10).Value = JoinChoices(record.Away.Picks);
            sheet.Cell(row, 11).Value = record.HomeScore;
            sheet.Cell(row, 12).Value = record.AwayScore;
            // 用时**只在加赛半场导出**（用户要求）：非加赛半场的 13 / 14 两列**留空** ——
            // 就算老数据里存过用时也不写，这样"导出里没有值"与界面"不录用时"是同一条事实。
            if (schedule.IsTiebreakHalf(record))
            {
                sheet.Cell(row, 13).Value = record.DurationSeconds;
                sheet.Cell(row, 14).Value = record.DurationText;
            }
            sheet.Cell(row, 15).Value = AssignmentText(record);
            sheet.Cell(row, 16).Value = TalentText(record);

            // 本轮新增的 7 列**追加在末尾**（17..23）：半场逃出人数 / 小分、本 BO 大分、
            // 系列总大分 / 总小分 / 状态 / 胜者。既有 16 列的列号一个都没动。
            if (record.TryGetEscapes(out int escapes)) sheet.Cell(row, 17).Value = escapes;
            sheet.Cell(row, 18).Value = record.MinorText;

            var bo = series.BoFor(record.BoNumber);
            sheet.Cell(row, 19).Value = bo?.MajorText ?? "未定";
            sheet.Cell(row, 20).Value = $"{series.TotalMajorHome}:{series.TotalMajorAway}";
            sheet.Cell(row, 21).Value = $"{series.TotalMinorHome}:{series.TotalMinorAway}";
            sheet.Cell(row, 22).Value = series.StatusText;
            sheet.Cell(row, 23).Value = series.WinnerText;
            row++;
        }

        sheet.Column(1).Width = 6;
        sheet.Column(3).Width = 10;
        sheet.Column(4).Width = 16;
        for (int c = 5; c <= 10; c++) sheet.Column(c).Width = 26;
        sheet.Column(14).Width = 12;
        sheet.Column(15).Width = 40;
        sheet.Column(16).Width = 40;
        sheet.Column(17).Width = 10;
        sheet.Column(18).Width = 10;
        sheet.Column(19).Width = 12;
        sheet.Column(20).Width = 10;
        sheet.Column(21).Width = 10;
        sheet.Column(22).Width = 14;
        sheet.Column(23).Width = 10;
        sheet.SheetView.FreezeRows(2);
    }

    private static void BuildGlobalBanSheet(XLWorkbook workbook, MatchSchedule schedule)
    {
        var sheet = workbook.Worksheets.Add(GlobalBanSheetName);

        sheet.Cell(1, 1).Value = "全局禁用（按队伍 × 阵营分桶；条目按 BO序号×4+槽位号 的槽位顺序排，与点击顺序无关）";
        var titleRange = sheet.Range(1, 1, 1, 6);
        titleRange.Merge();
        titleRange.Style.Font.Bold = true;
        titleRange.Style.Fill.BackgroundColor = XLColor.FromArgb(0x2B, 0x2B, 0x2B);
        titleRange.Style.Font.FontColor = XLColor.FromArgb(0xDC, 0xDC, 0xDC);

        string[] headers = ["队伍", "阵营", "序号", "BO", "槽位号", "角色"];
        for (int i = 0; i < headers.Length; i++) sheet.Cell(2, i + 1).Value = headers[i];

        var header = sheet.Range(2, 1, 2, headers.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromArgb(0x3D, 0x8B, 0xB5);
        header.Style.Font.FontColor = XLColor.White;

        int row = 3;
        foreach (var bucket in schedule.GlobalBans.All)
        {
            sheet.Cell(row, 1).Value = bucket.TeamLabel;
            sheet.Cell(row, 2).Value = bucket.Camp.CharacterLabel();
            sheet.Cell(row, 3).Value = $"{bucket.Count}/{bucket.Capacity}";
            row++;

            for (int i = 0; i < bucket.Entries.Count; i++)
            {
                var entry = bucket.Entries[i];
                sheet.Cell(row, 1).Value = bucket.TeamLabel;
                sheet.Cell(row, 2).Value = bucket.Camp.CharacterLabel();
                sheet.Cell(row, 3).Value = i + 1;
                sheet.Cell(row, 4).Value = entry.BoNumber;
                sheet.Cell(row, 5).Value = entry.SlotNumber + 1;
                sheet.Cell(row, 6).Value = entry.Name;
                row++;
            }
        }

        sheet.Column(1).Width = 10;
        sheet.Column(2).Width = 14;
        sheet.Column(6).Width = 20;
    }

    private static void BuildHelpSheet(XLWorkbook workbook)
    {
        var sheet = workbook.Worksheets.Add(HelpSheetName);
        sheet.Column(1).Width = 100;

        string[] lines =
        [
            "填写说明（赛程与对局记录）",
            "",
            "1) 「赛程」表一个半场一行：BO 序号、是不是加赛、上/下半场、本半场的地图、",
            "   队伍1 / 队伍2 各自打什么阵营、各自 ban / pick 了哪些角色（按执行顺序，多个用「、」隔开）、双方得分、对局用时。",
            "   **对局用时只有加赛半场才录 / 才导出**：不是加赛的半场，「对局用时（秒）」/「对局用时」两列留空",
            "   （旧数据里存过的历史用时也不带出去）。",
            "2) 小分只有五种：0:5 / 1:3 / 2:2 / 3:1 / 5:0（求生方:监管方），对应求生者逃出人数 0/1/2/3/4。",
            "   每半场记一次逃出人数；每 BO 两半场小分相加，高者得 1 大分，相等则 0:0。",
            "   BO3 先到 2 大分、BO5 先到 3 大分、BO1 一局定胜负；到点即结束。",
            "   名义局数打完后依次比 大分、小分；都相同才加赛一次。加赛小分相同则看用时较短的半场：",
            "   该半场有求生者逃出 → 求生方所在队伍胜，没有逃出 → 监管方所在队伍胜；用时完全相等 → 需人工判定。",
            "3) 地图只在上半场选，下半场与上半场同一张图 —— 所以「地图」那一列两个半场应当一样。",
            "4) 阵营轮换是手动的：程序不会自动换边，两个半场的阵营由录入的人自己填。",
            "5) 「全局禁用」表按队伍 × 阵营分四个桶，条目一律按「BO序号 × 4 + 槽位号」的槽位顺序排，",
            "   与点击先后、选手是谁都无关；容量按规则算（默认规则：求生 16、监管 4）。",
            "",
            "本表由本程序导出（ClosedXML）。要再读回程序请用「导出 JSON」那一份文件。",
        ];

        for (int i = 0; i < lines.Length; i++)
        {
            sheet.Cell(i + 1, 1).Value = lines[i];
            if (i == 0) sheet.Cell(i + 1, 1).Style.Font.Bold = true;
        }
    }

    private static string TeamText(MatchSchedule schedule)
    {
        string home = string.IsNullOrWhiteSpace(schedule.HomeTeamName) ? "队伍1" : schedule.HomeTeamName;
        string away = string.IsNullOrWhiteSpace(schedule.AwayTeamName) ? "队伍2" : schedule.AwayTeamName;
        return $"{home} vs {away}";
    }

    /// <summary>把一个角色列表写成一格文字："调香师（求生角色）、前锋（求生角色）"。</summary>
    private static string JoinChoices(IEnumerable<CharacterChoice> choices)
        => string.Join("、", choices.Select(c => c.Display));

    /// <summary>新增列「角色归属」：求生者按阵营分组，写成 <c>求生：ID→角色、…</c>（没分配就写"未分配"）。</summary>
    private static string AssignmentText(MatchHalfRecord record)
    {
        if (record.Assignments.Count == 0) return "未分配";

        var parts = new List<string>();
        foreach (var camp in new[] { PlayerCamp.Sur, PlayerCamp.Hun })
        {
            var group = record.Assignments.Where(a => a.Camp == camp).OrderBy(a => a.PlayerId, StringComparer.OrdinalIgnoreCase).ToList();
            if (group.Count == 0) continue;

            parts.Add($"{camp.Label()}：" + string.Join("、", group.Select(a =>
                $"{a.PlayerId}→{(a.CharacterName.Length == 0 ? "未分配" : a.CharacterName)}")));
        }

        return parts.Count == 0 ? "未分配" : string.Join("；", parts);
    }

    /// <summary>新增列「天赋」：每名选手写成 <c>ID：天赋1、天赋2</c>（一个都没选就写"未选天赋"）。</summary>
    private static string TalentText(MatchHalfRecord record)
    {
        if (record.Talents.Count == 0) return "未选天赋";

        var parts = new List<string>();
        foreach (var camp in new[] { PlayerCamp.Sur, PlayerCamp.Hun })
        {
            var group = record.Talents.Where(t => t.Camp == camp).OrderBy(t => t.PlayerId, StringComparer.OrdinalIgnoreCase).ToList();
            if (group.Count == 0) continue;

            parts.Add($"{camp.Label()}：" + string.Join("、", group.Select(t =>
                $"{t.PlayerId}：" + (t.Slots.Count == 0
                    ? "未选天赋"
                    : string.Join("、", t.Slots.Select(s => $"天赋{s}"))))));
        }

        return parts.Count == 0 ? "未选天赋" : string.Join("；", parts);
    }
}

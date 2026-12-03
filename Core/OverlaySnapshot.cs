using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Threading;

namespace EsportsDirector.Core;

/// <summary>快照里的一支队伍：队名 / 主题色 / 本半场阵营 / 监管辅助特质。**不可变投影**。</summary>
public sealed record OverlayTeamInfo(
    int Index,
    string Name,
    string ThemeColor,
    PlayerCamp Camp)
{
    /// <summary>
    /// 2.2.0：这支队伍的**监管辅助特质 Key**（<see cref="TraitCatalog"/> 的英文名；null = 未选）。
    /// 转场控件画在监管大卡底部黑带最右侧；赛程卡的录入走 <see cref="MatchSchedule.TraitForTeam"/>。
    /// </summary>
    public string? TraitKey { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? (Index == 0 ? "队伍1" : "队伍2")
        : Name;

    public string CampLabel => Camp.Label();
}

/// <summary>快照里的一个 ban / pick 条目（名字 + 阵营 + 动作 + 属于哪支队伍）。</summary>
public sealed record OverlayChoiceInfo(
    int TeamIndex,
    string TeamName,
    PlayerCamp Camp,
    MatchStepAction Action,
    string Name,
    bool IsBan)
{
    public string Display => string.IsNullOrWhiteSpace(Name) ? "（未填）" : Name;
}

/// <summary>当前半场的只读投影：标题 / 阵营 / ban-pick / 地图 / 小分。</summary>
public sealed record OverlayHalfInfo(
    string Title,
    int BoNumber,
    MatchHalf Half,
    bool IsTiebreak,
    PlayerCamp HomeCamp,
    PlayerCamp AwayCamp,
    string MapName,
    IReadOnlyList<string> MapBans,
    int HomeScore,
    int AwayScore,
    int? SurvivorEscapes)
{
    public string HalfLabel => Half.Label();

    public string MapDisplay => string.IsNullOrWhiteSpace(MapName) ? "（未选地图）" : MapName;

    public string ScoreText => $"{HomeScore}:{AwayScore}";
}

/// <summary>
/// overlay 上的**槽位区域**（第 4 轮：BP 网格 / 地图 ban / 当前正在选的槽位高亮）。
/// 一个半场里每种动作对应一块槽位；<see cref="OverlaySlotPlan"/> 把"规则要求几个槽 + 已经填到第几个"
/// 一起投影出来，渲染器据此画图片、画 <c>pickingBorder.png</c> 高亮。
/// </summary>
public enum OverlaySlotArea
{
    None,

    /// <summary>禁用地图（上半场；数量按规则步骤）。</summary>
    MapBan,

    /// <summary>选择地图（上半场，1 个）。</summary>
    MapPick,

    /// <summary>禁用求生角色（监管方执行，默认规则每半场 4 个）。</summary>
    SurvivorBan,

    /// <summary>选择求生角色（求生方执行，默认规则每半场 4 个）。</summary>
    SurvivorPick,

    /// <summary>禁用监管角色（求生方执行，默认规则 BO2/BO3 各 1/2 个）。</summary>
    HunterBan,

    /// <summary>选择监管角色（监管方执行，每半场 1 个）。</summary>
    HunterPick,
}

/// <summary>
/// 一块槽位的**规则口径**：规则要求几个（<see cref="Count"/>）+ 已经填了几个（<see cref="Filled"/>）。
/// 两者都是只读投影；渲染器只显示 <see cref="Count"/> 个槽位，高亮第 <see cref="Filled"/> 个。
/// </summary>
public sealed record OverlaySlotAreaPlan(OverlaySlotArea Area, int Count, int Filled)
{
    public bool HasSlots => Count > 0;

    /// <summary>下一个待填槽（0 起；填满 / 没有槽位时是 -1）。</summary>
    public int NextIndex => Count > 0 && Filled < Count ? Filled : -1;

    public string Label => Area switch
    {
        OverlaySlotArea.MapBan => "禁用地图",
        OverlaySlotArea.MapPick => "选择地图",
        OverlaySlotArea.SurvivorBan => "禁用求生者",
        OverlaySlotArea.SurvivorPick => "选择求生者",
        OverlaySlotArea.HunterBan => "禁用监管者",
        OverlaySlotArea.HunterPick => "选择监管者",
        _ => string.Empty,
    };

    public override string ToString() => $"{Label} {Filled}/{Count}";
}

/// <summary>
/// 当前半场的槽位计划（第 4 轮 A1/A3）：每种动作的槽位数 + 当前正在填的槽位。
/// **槽位数来自 rules.json 当前 BO 的步骤**（相邻同动作合并后的 Count 之和），不是写死的常量。
/// </summary>
public sealed record OverlaySlotPlan(
    IReadOnlyList<OverlaySlotAreaPlan> Areas,
    OverlaySlotArea CurrentArea,
    int NextSlotIndex)
{
    public static OverlaySlotPlan Empty { get; } =
        new(Array.Empty<OverlaySlotAreaPlan>(), OverlaySlotArea.None, -1);

    public OverlaySlotAreaPlan For(OverlaySlotArea area)
        => Areas.FirstOrDefault(item => item.Area == area)
           ?? new OverlaySlotAreaPlan(area, 0, 0);

    public int CountOf(OverlaySlotArea area) => For(area).Count;

    /// <summary>正在填的那个槽位（没有 = -1）。</summary>
    public int NextIndexFor(OverlaySlotArea area) => CurrentArea == area ? NextSlotIndex : -1;

    public string Text => string.Join(" · ", Areas.Where(item => item.HasSlots).Select(item => item.ToString()));
}

/// <summary>
/// 全局禁用里的一条（只读投影）：在第几局被选中（<paramref name="BoNumber"/>，1 起）、
/// 那一局里的第几个槽（<paramref name="SlotNumber"/>，0 起）、角色名。
/// 1.0.34 起带上这两个坐标，BpPanel 才能像截图那样**按 GAME1/2/3 分行**画。
/// </summary>
public sealed record OverlayGlobalBanEntry(int BoNumber, int SlotNumber, string Name);

/// <summary>
/// 某支队伍 × 某个阵营的**全局禁用**投影（只读）：容量 / 已用名单（带局号与槽位号）。
/// 渲染器用它画 BpPanel 顶部两片全局禁用格 + <c>GlobalBanLock.png</c> 锁标记。
/// </summary>
public sealed record OverlayGlobalBanInfo(int TeamIndex, PlayerCamp Camp, int Capacity,
    IReadOnlyList<OverlayGlobalBanEntry> Entries)
{
    public int Used => Entries.Count;

    /// <summary>角色名（按槽位顺序；诊断 / 文字断言用）。</summary>
    public IReadOnlyList<string> Names => Entries.Select(entry => entry.Name).ToList();

    /// <summary>名额已满（= 不能再全局禁用新角色）。</summary>
    public bool IsFull => Capacity > 0 && Used >= Capacity;

    /// <summary>第 <paramref name="index"/> 个格子是不是**已经用掉**（有角色）。</summary>
    public bool IsUsed(int index) => index >= 0 && index < Entries.Count;

    public string? NameAt(int index) => index >= 0 && index < Entries.Count ? Entries[index].Name : null;

    /// <summary>这一局（1 起）的全局禁用条目，按槽位号升序。</summary>
    public IReadOnlyList<OverlayGlobalBanEntry> EntriesOfGame(int boNumber)
        => Entries.Where(entry => entry.BoNumber == boNumber)
            .OrderBy(entry => entry.SlotNumber)
            .ToList();

    /// <summary>第 <paramref name="boNumber"/> 局第 <paramref name="slotNumber"/> 个槽上的条目（没有 = null）。</summary>
    public OverlayGlobalBanEntry? EntryAt(int boNumber, int slotNumber)
        => Entries.FirstOrDefault(entry => entry.BoNumber == boNumber && entry.SlotNumber == slotNumber);

    public override string ToString() => $"队伍{TeamIndex + 1}/{Camp.Label()} {Used}/{Capacity}";
}

/// <summary>
/// 某一个半场的**只读汇总**（第 4 轮 A3：BpOverview 的"本 BO 各半场 ban/pick 汇总条"）。
/// 名字都按阵营归好；队伍归属分别记在两支队伍身上（地图步骤的归属另见
/// <see cref="OverlaySnapshotData.MapPickTeam"/> / <see cref="OverlaySnapshotData.MapBanTeam"/>）。
/// </summary>
public sealed record OverlayHalfSummary(
    string Title,
    int BoNumber,
    MatchHalf Half,
    bool IsTiebreak,
    PlayerCamp HomeCamp,
    PlayerCamp AwayCamp,
    string MapName,
    IReadOnlyList<string> MapBans,
    IReadOnlyList<string> SurvivorBans,
    IReadOnlyList<string> SurvivorPicks,
    IReadOnlyList<string> HunterBans,
    IReadOnlyList<string> HunterPicks,
    int SurvivorBanCount,
    int HunterBanCount,
    int HomeScore,
    int AwayScore,
    bool Settled)
{
    public string MapDisplay => string.IsNullOrWhiteSpace(MapName) ? "—" : MapName;

    /// <summary>半场标题（"第1局上半场"）。</summary>
    public string ShortTitle => $"第{BoNumber}局{Half.Label()}{(IsTiebreak ? "（加赛）" : string.Empty)}";

    /// <summary>一行字汇总（BpOverview 直接画；"能显示多少显示多少"由 TextTrimming 兜）。</summary>
    public string SummaryText
    {
        get
        {
            string bansText = MapBans.Count == 0 ? "无" : string.Join("/", MapBans);
            return $"{ShortTitle} · 地图 {MapDisplay}（ban {bansText}）· " +
                   $"求生 ban {SurvivorBans.Count} pick {SurvivorPicks.Count} · " +
                   $"监管 ban {HunterBans.Count} pick {HunterPicks.Count} · 小分 {HomeScore}:{AwayScore}";
        }
    }

    public string KindsText
        => $"求生 ban {SurvivorBans.Count} / pick {SurvivorPicks.Count} · " +
           $"监管 ban {HunterBans.Count} / pick {HunterPicks.Count}";
}

/// <summary>
/// **BpPanel 底栏的三组比分数字**（只读投影，全部由 <see cref="SeriesScore"/> + 半场记录派生，不写回赛程）：
/// <list type="bullet">
///   <item><b>行 2 两队总小分</b> = <see cref="TotalMinorHome"/> / <see cref="TotalMinorAway"/>：
///         **所有 BO** 的小分合计（含还没打完的当前 BO 里已经打完的半场；未填 / 非法的半场按 0）；</item>
///   <item><b>行 5 当前 BO 两队小分</b> = <see cref="CurrentBoMinorHome"/> / <see cref="CurrentBoMinorAway"/>：
///         当前半场所属 BO 内已经打完的半场合计（当前半场没填分时不计）；</item>
///   <item><b>行 6 过去 BO 战果</b> = <see cref="HomeWins"/> / <see cref="AwayWins"/> / <see cref="Draws"/>：
///         每个赢下的 BO 记 1 个 W、平局 BO 双方各记 1 个 D。</item>
/// </list>
/// <para>左右两列用 <see cref="TotalMinorFor"/> / <see cref="CurrentBoMinorFor"/> / <see cref="RecordTextFor"/>
/// 按**队伍序号**取各自的值 —— 两列是各自算出来的，不是同一份数据。</para>
/// </summary>
public sealed record OverlayBpScore(
    int TotalMinorHome,
    int TotalMinorAway,
    int CurrentBoMinorHome,
    int CurrentBoMinorAway,
    int HomeWins,
    int AwayWins,
    int Draws)
{
    /// <summary>2.1.8：已确认半场的队伍1小分累计（init 赋值，缺省 0 兼容旧构造）。</summary>
    public int SettledTotalHome { get; init; }

    /// <summary>2.1.8：已确认半场的队伍2小分累计。</summary>
    public int SettledTotalAway { get; init; }

    /// <summary>2.1.8：该队伍已确认半场的小分累计（队伍得分控件 / BO 比分 TOTAL 用）。</summary>
    public int SettledTotalMinorFor(int teamIndex) => teamIndex == 0 ? SettledTotalHome : SettledTotalAway;

    /// <summary>行 2：该队伍（0 = 队伍1 / 1 = 队伍2）的总小分。</summary>
    public int TotalMinorFor(int teamIndex) => teamIndex == 0 ? TotalMinorHome : TotalMinorAway;

    /// <summary>行 5：该队伍在当前 BO 内的小分合计。</summary>
    public int CurrentBoMinorFor(int teamIndex)
        => teamIndex == 0 ? CurrentBoMinorHome : CurrentBoMinorAway;

    /// <summary>行 6：该队伍已赢下的 BO 数（W）。</summary>
    public int WinsFor(int teamIndex) => teamIndex == 0 ? HomeWins : AwayWins;

    /// <summary>行 6 的文本：<c>W2  D1</c>（**两个空格**，与实拍 <c>W0  D0</c> 一致）。</summary>
    public string RecordTextFor(int teamIndex)
        => $"W{WinsFor(teamIndex).ToString(CultureInfo.InvariantCulture)}  D{Draws.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>一行字的诊断 / 日志摘要。</summary>
    public string SummaryText => $"总小分 {TotalMinorHome}:{TotalMinorAway} · " +
                                 $"当前 BO {CurrentBoMinorHome}:{CurrentBoMinorAway} · " +
                                 $"W {HomeWins}:{AwayWins} · 平 {Draws}";
}

/// <summary>
/// 阵容条目（转场层用）：选手 ID + 角色 + 天赋号（只读投影）。
/// </summary>
public sealed record OverlayLineupPlayer(
    string PlayerId,
    PlayerCamp Camp,
    string CharacterName,
    IReadOnlyList<int> Talents)
{
    public string DisplayId => string.IsNullOrWhiteSpace(PlayerId) ? "（未填）" : PlayerId;

    public string DisplayCharacter => string.IsNullOrWhiteSpace(CharacterName) ? "（未分配）" : CharacterName;

    public string TalentsText => Talents.Count == 0
        ? "天赋未选"
        : "天赋 " + string.Join("/", Talents);
}

/// <summary>
/// 一个求生 pick 槽的显示内容（1.0.47 定稿）：**格子位置 = 上场顺序**，立绘角色 + 该位置的上场选手 ID。
/// <list type="bullet">
///   <item><see cref="PlayerId"/> 是立绘下方**唯一**会画的文字 —— 从选人一开始就显示
///         （来源 = 本半场 on-field 名单，按上场顺序），确认前后不变；没选满的位置为空（不写占位文字）。</item>
///   <item><see cref="CharacterName"/> 只用来选立绘：未确认 / 归属没填满 = 选择顺序；确认且齐全 = 该位置选手分到的角色。</item>
///   <item>**不画角色名**（<see cref="DisplayCharacter"/> 仅供诊断 / 断言，渲染器不调用它）。</item>
/// </list>
/// </summary>
public sealed record OverlayPickSlot(string CharacterName, string PlayerId)
{
    /// <summary>角色名（诊断 / 断言用；**不画到 overlay 上**）；缺失时为空。</summary>
    public string DisplayCharacter => string.IsNullOrWhiteSpace(CharacterName) ? string.Empty : CharacterName.Trim();
}

/// <summary>
/// **overlay 的唯一数据源**：从 <see cref="DirectorProject"/> 的 PreMatch / Schedule / Rules
/// **只读**投影出一份不可变快照。
///
/// <para><b>只读红线</b>：本类型只读模型，任何地方都不写回 <see cref="MatchSchedule"/> /
/// <see cref="PreMatchInfo"/>（代码里没有对 Schedule.* 的赋值）。界面改赛程仍然只走主窗口的赛程卡。</para>
///
/// <para><b>变更事件</b>：订阅 PreMatch / Schedule / Rules 以及其下的队伍 / 选手 / 半场 / 步骤的
/// <c>PropertyChanged</c> 与集合变更；内部用 100ms 的 DispatcherTimer 合并变更（≤10Hz），
/// 且只有**投影内容真的变了**才递增版本并触发 <see cref="SnapshotChanged"/>。
/// 定时重算还兜住一个模型缺口：<see cref="MatchHalfRecord.SetMapBan"/> 不发 PropertyChanged
/// （纯 List 写入），但快照不能因此看不见地图禁用变化。</para>
///
/// <para>线程约定：在 UI 线程构造；<see cref="SnapshotChanged"/> 在 UI 线程触发，
/// 订阅者可以直接渲染 WPF 位图。</para>
/// </summary>
public sealed class OverlaySnapshot : IDisposable
{
    private const int ThrottleMilliseconds = 100;   // 10Hz 上限

    private readonly DirectorProject _project;
    private readonly DispatcherTimer _timer;
    private readonly List<(INotifyPropertyChanged Source, PropertyChangedEventHandler Handler)> _nestedProperties = new();
    private readonly List<(INotifyCollectionChanged Source, NotifyCollectionChangedEventHandler Handler)> _nestedCollections = new();

    private string _signature = string.Empty;
    private long _version = 1;
    private bool _disposed;
    private bool _attaching;

    public OverlaySnapshot(DirectorProject project)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));

        AttachRoot();
        AttachNested();

        Current = Build(_version);
        _signature = Signature(Current);

        var dispatcher = Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(ThrottleMilliseconds),
        };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    /// <summary>当前快照。版本只在内容变化时递增。</summary>
    public OverlaySnapshotData Current { get; private set; }

    /// <summary>快照内容真的变了（已在 UI 线程按 ≤10Hz 节流合并）。</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>累计重新投影的次数（内容变化才计数）。</summary>
    public long ChangeCount { get; private set; }

    /// <summary>最近一次投影发生变化的 UTC 时间（自检 / 诊断用）。</summary>
    public DateTime LastChangeUtc { get; private set; } = DateTime.UtcNow;

    /// <summary>最近一次投影失败的原因（正常情况下为空）。</summary>
    public string LastError { get; private set; } = string.Empty;

    /// <summary>自检 / 截图钩子：立即跑一次合并检查（不绕过 100ms 的节流窗口本身，只提前执行）。</summary>
    public void FlushPendingChanges()
    {
        if (_disposed) return;
        Poll();
    }

    private void Poll()
    {
        if (_disposed) return;

        try
        {
            var candidate = Build(_version + 1);
            string signature = Signature(candidate);
            if (string.Equals(signature, _signature, StringComparison.Ordinal)) return;

            _signature = signature;
            _version = candidate.Version;
            Current = candidate;
            ChangeCount++;
            LastChangeUtc = DateTime.UtcNow;
            LastError = string.Empty;
            SnapshotChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // overlay 是叠加层：投影失败不能拖垮主程序 / 合成线程。保留上一份快照。
            LastError = ex.Message;
        }
    }

    private void OnNestedPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 内容比较在 Poll 里做；这里只负责让订阅成立（也便于以后改成 dirty 驱动）。
    }

    private void OnNestedCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        AttachNested();
    }

    private void AttachRoot()
    {
        _project.PreMatch.PropertyChanged += OnNestedPropertyChanged;
        _project.Schedule.PropertyChanged += OnNestedPropertyChanged;
        _project.Rules.PropertyChanged += OnNestedPropertyChanged;

        _project.PreMatch.Teams.CollectionChanged += OnNestedCollectionChanged;
        _project.Schedule.Halves.CollectionChanged += OnNestedCollectionChanged;
        _project.Rules.Bos.CollectionChanged += OnNestedCollectionChanged;
    }

    private void DetachRoot()
    {
        _project.PreMatch.PropertyChanged -= OnNestedPropertyChanged;
        _project.Schedule.PropertyChanged -= OnNestedPropertyChanged;
        _project.Rules.PropertyChanged -= OnNestedPropertyChanged;

        _project.PreMatch.Teams.CollectionChanged -= OnNestedCollectionChanged;
        _project.Schedule.Halves.CollectionChanged -= OnNestedCollectionChanged;
        _project.Rules.Bos.CollectionChanged -= OnNestedCollectionChanged;
    }

    /// <summary>重建嵌套订阅（队伍 / 选手 / 半场 / 规则步骤）。集合一变就整批重订，避免悬挂或重复。</summary>
    private void AttachNested()
    {
        if (_disposed || _attaching) return;
        _attaching = true;

        try
        {
            foreach (var (source, handler) in _nestedProperties) source.PropertyChanged -= handler;
            foreach (var (source, handler) in _nestedCollections) source.CollectionChanged -= handler;
            _nestedProperties.Clear();
            _nestedCollections.Clear();

            foreach (var team in _project.PreMatch.Teams)
            {
                Subscribe(team);
                SubscribeCollection(team.Survivors);
                SubscribeCollection(team.Hunters);
                foreach (var player in team.Survivors) Subscribe(player);
                foreach (var player in team.Hunters) Subscribe(player);
            }

            foreach (var record in _project.Schedule.Halves)
            {
                Subscribe(record);
                Subscribe(record.Home);
                Subscribe(record.Away);
            }

            foreach (var bo in _project.Rules.Bos)
            {
                Subscribe(bo);
                SubscribeCollection(bo.Steps);
                foreach (var step in bo.Steps) Subscribe(step);
            }
        }
        finally
        {
            _attaching = false;
        }
    }

    private void Subscribe(INotifyPropertyChanged source)
    {
        PropertyChangedEventHandler handler = OnNestedPropertyChanged;
        source.PropertyChanged += handler;
        _nestedProperties.Add((source, handler));
    }

    private void SubscribeCollection(INotifyCollectionChanged source)
    {
        NotifyCollectionChangedEventHandler handler = OnNestedCollectionChanged;
        source.CollectionChanged += handler;
        _nestedCollections.Add((source, handler));
    }

    private OverlaySnapshotData Build(long version)
    {
        MatchSchedule schedule = _project.Schedule;
        PreMatchInfo preMatch = _project.PreMatch;
        int bestOf = preMatch.BestOf;

        var usages = _project.Rules.BuildUsage(bestOf);
        int totalGames = usages.Count > 0 ? usages.Count : Math.Max(1, bestOf);

        var ordered = schedule.InOrder().ToList();

        // 1.0.40（对齐 bug）：当前半场优先跟**界面光标**（主窗口顶栏「当前填写 第X局X半场」），
        // 而不是"最后一个有数据的半场"—— 用户在界面上回到第 1 局上半场编辑时，
        // 第 1 局下半场留着的旧数据不该把 overlay 的 GAME n 抢到下半场去。
        // 没有光标（自检 / --bp-shot / 直接构造工程）时保持旧规则：最后一个有数据的半场。
        MatchHalfRecord? activeRecord =
            schedule.ActiveBoNumber is int activeBo && schedule.ActiveHalf is MatchHalf activeHalf
                ? schedule.Find(activeBo, activeHalf)
                : null;
        MatchHalfRecord? record = activeRecord ?? ordered.LastOrDefault(HasProgress) ?? ordered.LastOrDefault();
        int currentGame = record?.BoNumber ?? 1;
        MatchHalf currentHalf = record?.Half ?? MatchHalf.Upper;
        bool isTiebreak = record?.IsTiebreak ?? _project.Rules.IsTiebreakGame(bestOf, currentGame);

        PlayerCamp homeCamp = record?.Home.Camp ?? PlayerCamp.Sur;
        PlayerCamp awayCamp = record?.Away.Camp ?? PlayerCamp.Hun;
        string currentHalfTitle = record?.Title
                                  ?? $"第{currentGame}局{currentHalf.Label()}{(isTiebreak ? "（加赛）" : string.Empty)}";

        var choices = new List<OverlayChoiceInfo>();
        if (record != null)
        {
            CollectChoices(record, record.Home, 0, preMatch.Team1.DisplayName, choices);
            CollectChoices(record, record.Away, 1, preMatch.Team2.DisplayName, choices);
        }

        var survivorBans = choices.Where(c => c.Camp == PlayerCamp.Sur && c.IsBan).ToList();
        var survivorPicks = choices.Where(c => c.Camp == PlayerCamp.Sur && !c.IsBan).ToList();
        var hunterBans = choices.Where(c => c.Camp == PlayerCamp.Hun && c.IsBan).ToList();
        var hunterPicks = choices.Where(c => c.Camp == PlayerCamp.Hun && !c.IsBan).ToList();
        var mapBans = record?.MapBans.Where(name => !string.IsNullOrWhiteSpace(name)).ToList()
                      ?? new List<string>();

        var halfInfo = new OverlayHalfInfo(
            currentHalfTitle,
            currentGame,
            currentHalf,
            isTiebreak,
            homeCamp,
            awayCamp,
            record?.MapName ?? string.Empty,
            mapBans,
            record?.HomeScore ?? 0,
            record?.AwayScore ?? 0,
            record?.SurvivorEscapes);

        // 用快照自己的 BestOf（PreMatch 是赛制单一来源）算系列比分，避免 schedule.BestOf 尚未同步时两处 BO 不一致。
        SeriesScore series = SeriesScore.Compute(schedule.Halves.ToList(), bestOf);
        (string cardTitle, string selectionText, MatchStepAction currentAction, int currentFilled) =
            InferCurrentCard(record, currentGame, currentHalf, bestOf);

        // BpPanel 底栏的三组数字（1.0.37）：总小分 / 当前 BO 小分 / 过去 BO 的 W·D —— 全部只读派生。
        // 2.2.1（用户：比分数据都要点确定才更新，总小分也要）：三组数字**全部只统计已确认半场**；
        // 未确认的输入不出现在任何比分显示上（BO 比分表的未确认格也留空）。
        int settledBoHome = 0;
        int settledBoAway = 0;
        foreach (var halfRecord in ordered)
        {
            if (!halfRecord.Settled || halfRecord.BoNumber != currentGame) continue;
            settledBoHome += halfRecord.HomeScore;
            settledBoAway += halfRecord.AwayScore;
        }

        int settledWinsHome = 0;
        int settledWinsAway = 0;
        int settledDraws = 0;
        foreach (BoScore bo in series.Bos)
        {
            if (!bo.Counted || !bo.IsComplete) continue;   // 与 W·D 旧口径一致：只算已计入的完整 BO
            var boHalves = ordered.Where(halfRecord => halfRecord.BoNumber == bo.BoNumber).ToArray();
            if (boHalves.Length == 0 || boHalves.Any(halfRecord => !halfRecord.Settled)) continue;
            int homeMinor = boHalves.Sum(halfRecord => halfRecord.HomeScore);
            int awayMinor = boHalves.Sum(halfRecord => halfRecord.AwayScore);
            if (homeMinor > awayMinor) settledWinsHome++;
            else if (awayMinor > homeMinor) settledWinsAway++;
            else settledDraws++;
        }

        // 加赛局（BO{n+1}）赢下的大分也计入 W/D —— 同样只认已确认的两个半场。
        if (series.Tiebreak.IsComplete)
        {
            var tiebreakHalves = ordered.Where(halfRecord => halfRecord.IsTiebreak).ToArray();
            if (tiebreakHalves.Length > 0 && tiebreakHalves.All(halfRecord => halfRecord.Settled))
            {
                int homeMinor = tiebreakHalves.Sum(halfRecord => halfRecord.HomeScore);
                int awayMinor = tiebreakHalves.Sum(halfRecord => halfRecord.AwayScore);
                if (homeMinor > awayMinor) settledWinsHome++;
                else if (awayMinor > homeMinor) settledWinsAway++;
                else settledDraws++;
            }
        }

        var bpScore = new OverlayBpScore(
            series.SettledTotalMinorHome,
            series.SettledTotalMinorAway,
            settledBoHome,
            settledBoAway,
            settledWinsHome,
            settledWinsAway,
            settledDraws)
        {
            SettledTotalHome = series.SettledTotalMinorHome,
            SettledTotalAway = series.SettledTotalMinorAway,
        };

        // 阶段 = 纯函数推导（只读投影；判定规则见 OverlayPhaseRules）。
        OverlayPhaseInput phaseInput = BuildPhaseInput(preMatch, ordered, series);
        OverlayPhase phase = OverlayPhaseRules.Derive(phaseInput);

        // 2.2.0：监管辅助特质（每队一个）随队伍投影进快照 —— 转场控件用（用户 q11：画在监管天赋右侧）。
        var team1 = new OverlayTeamInfo(0, preMatch.Team1.Name, preMatch.Team1.ThemeColor, homeCamp)
        {
            TraitKey = _project.Schedule.TraitForTeam(0),
        };
        var team2 = new OverlayTeamInfo(1, preMatch.Team2.Name, preMatch.Team2.ThemeColor, awayCamp)
        {
            TraitKey = _project.Schedule.TraitForTeam(1),
        };

        // 1.0.63：**本轮地图 BP 的队伍归属**由规则派生（这个 BO 的 PickMap 步骤 = 选图队伍；ban 图 = 对方），
        // 阵营再取本半场两队各自的 Camp（记录不存在时 null —— 渲染器退回队伍名、不猜阵营）。
        // overlay 地图卡与主窗口按钮共用同一套派生（见 MapBpOwnership），不再按"pick = 队伍1、ban = 队伍2"近似。
        MatchActor mapPickActor = _project.Rules.MapPickActor(currentGame);
        MatchActor mapBanActor = mapPickActor.Opponent();
        int mapPickTeamIndex = mapPickActor.TeamIndexOf();
        int mapBanTeamIndex = mapBanActor.TeamIndexOf();
        OverlayTeamInfo? mapPickTeam = mapPickTeamIndex switch { 0 => team1, 1 => team2, _ => null };
        OverlayTeamInfo? mapBanTeam = mapBanTeamIndex switch { 0 => team1, 1 => team2, _ => null };
        PlayerCamp? mapPickCamp = MapBpOwnership.CampOf(record, mapPickActor);
        PlayerCamp? mapBanCamp = MapBpOwnership.CampOf(record, mapBanActor);

        // ---- 第 4 轮：各层真实内容需要的投影（槽位 / 全局禁用 / 各半场汇总 / 阵容 / 角色·地图图）----
        OverlaySlotPlan slotPlan = BuildSlotPlan(record, currentGame, currentHalf, currentAction, currentFilled);
        var allHalves = new List<OverlayHalfSummary>(ordered.Count);
        foreach (var halfRecord in ordered) allHalves.Add(Summarize(halfRecord, _project.Rules));

        // 2.1.8（用户第 7 条）：赛后数据控件只读**最近一次被确认的半场**（没有确认过 = null → 渲染器退回当前半场）。
        MatchHalfRecord? lastSettledRecord = ordered.LastOrDefault(halfRecord => halfRecord.Settled);
        OverlayHalfSummary? settledHalf = lastSettledRecord == null ? null : Summarize(lastSettledRecord, _project.Rules);

        var globalBans = new List<OverlayGlobalBanInfo>(4);
        foreach (var bucket in _project.Schedule.GlobalBans.All)
            globalBans.Add(new OverlayGlobalBanInfo(bucket.TeamIndex, bucket.Camp, bucket.Capacity,
                bucket.Entries.Select(entry => new OverlayGlobalBanEntry(entry.BoNumber, entry.SlotNumber,
                    entry.Name)).ToList()));

        List<OverlayLineupPlayer> lineup = BuildLineup(record);

        // 1.0.47（用户澄清后定稿）：求生 pick 的**格子位置恒为上场顺序**、格子下方只画选手 ID（没有角色名）：
        //   * 选手 ID = 本半场 on-field 的 4 名求生者（按上场顺序；没选满的位置留空，不写占位文字）；
        //   * 立绘 = 未确认 / 归属没填满 → 选择顺序；确认且归属齐全 → 上场第 i 名选手分到的角色。
        bool assignmentComplete = record?.IsSurvivorAssignmentComplete ?? false;
        // 1.0.51：必须"当前这套归属"确认过才算 —— 改过分配就退回选择顺序，等用户点确定再切换（带淡化）。
        bool assignmentConfirmed = record?.AssignmentConfirmedForCurrent ?? false;
        var survivorLineup = lineup.Where(player => player.Camp == PlayerCamp.Sur).Take(4).ToList();
        List<OverlayPickSlot> survivorPickSlots = BuildSurvivorPickSlots(survivorPicks,
            record?.OnFieldSurvivorIds ?? Array.Empty<string>(), survivorLineup,
            assignmentConfirmed, assignmentComplete);

        var referencedSurvivors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedHunters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var choice in choices)
        {
            if (string.IsNullOrWhiteSpace(choice.Name)) continue;
            (choice.Camp == PlayerCamp.Sur ? referencedSurvivors : referencedHunters).Add(choice.Name.Trim());
        }

        foreach (var player in lineup)
        {
            if (string.IsNullOrWhiteSpace(player.CharacterName)) continue;
            (player.Camp == PlayerCamp.Sur ? referencedSurvivors : referencedHunters)
                .Add(player.CharacterName.Trim());
        }

        foreach (var info in globalBans)
        {
            var target = info.Camp == PlayerCamp.Sur ? referencedSurvivors : referencedHunters;
            foreach (string name in info.Names)
                if (!string.IsNullOrWhiteSpace(name)) target.Add(name.Trim());
        }

        // 2.3.0 修复（用户：赛后数据里上一半场被 ban 的角色部分加载不出来）：
        // 赛后数据读的是 SettledHalf（上一已确认半场），它的 ban / pick 角色不一定出现在**当前半场**的
        // choices / lineup / 全局禁用里；之前只收集当前半场的引用名 → 这些角色的 ImagePath 查不到 → 缺图。
        // 这里把 SettledHalf 的 ban / pick 角色也纳入图片引用集合。
        if (settledHalf != null)
        {
            foreach (string name in settledHalf.SurvivorBans.Concat(settledHalf.SurvivorPicks))
                if (!string.IsNullOrWhiteSpace(name)) referencedSurvivors.Add(name.Trim());
            foreach (string name in settledHalf.HunterBans.Concat(settledHalf.HunterPicks))
                if (!string.IsNullOrWhiteSpace(name)) referencedHunters.Add(name.Trim());
        }

        foreach (var halfRecord in ordered)
        {
            if (!string.IsNullOrWhiteSpace(halfRecord.MapName)) referencedMaps.Add(halfRecord.MapName.Trim());
            foreach (string mapBan in halfRecord.MapBans)
                if (!string.IsNullOrWhiteSpace(mapBan)) referencedMaps.Add(mapBan.Trim());
        }

        var survivorImages = CollectPoolImages(_project.Pools.Survivors, referencedSurvivors);
        var hunterImages = CollectPoolImages(_project.Pools.Hunters, referencedHunters);
        var mapImages = CollectPoolImages(_project.Pools.Maps, referencedMaps);
        // 1.0.61：MapPanel 的 9 张卡**每张都要有图**，所以另收一份“池子里所有真的存在的图”；
        // 只给 MapPanel 用，MapImages（只含被引用地图）对其它层的语义不变。
        var allMapImages = CollectAllPoolImages(_project.Pools.Maps);

        // 1.0.45：角色选择（pick）优先用**全身立绘**；这里同样只收文件真的存在的（缺文件 → 渲染器回退图标）。
        var survivorFullImages = CollectPoolFullImages(_project.Pools.Survivors, referencedSurvivors);
        var hunterFullImages = CollectPoolFullImages(_project.Pools.Hunters, referencedHunters);

        return new OverlaySnapshotData
        {
            Version = version,
            ActiveHalfKey = schedule.ActiveBoNumber is int activeBoNumber && schedule.ActiveHalf is MatchHalf activeHalfValue
                ? $"{activeBoNumber}:{activeHalfValue}"
                : string.Empty,
            // 摸金模式（2026-11-01）：当前上场选手的名字 / 平台直接从赛程记录投影（空名字 = 普通模式）。
            CurrentPlayerName = schedule.LootPlayerName,
            CurrentPlayerPlatform = schedule.LootPlayerPlatform,
            CurrentLootScore = schedule.LootScore,
            Phase = phase,
            BestOf = bestOf,
            TotalGames = totalGames,
            CurrentGame = currentGame,
            CurrentHalf = currentHalf,
            CurrentIsTiebreak = isTiebreak,
            CurrentHalfTitle = currentHalfTitle,
            CurrentCardTitle = cardTitle,
            CurrentAction = currentAction,
            CurrentSelectionText = selectionText,
            Team1 = team1,
            Team2 = team2,
            Series = series,
            SeriesScoreText = $"{series.TotalMajorHome} : {series.TotalMajorAway}",
            SeriesStatusText = series.StateText,
            SeriesSummaryText = $"BO{bestOf} · {series.TotalMajorHome}:{series.TotalMajorAway} · " +
                                $"小分 {series.TotalMinorHome}:{series.TotalMinorAway}",
            SeriesLineText = $"BO{bestOf} · {series.TotalMajorHome}:{series.TotalMajorAway} · " +
                             $"小分 {series.TotalMinorHome}:{series.TotalMinorAway} · {series.StateText}",
            BpScore = bpScore,
            SettledHalf = settledHalf,
            CurrentHalfInfo = halfInfo,
            MapName = record?.MapName ?? string.Empty,
            MapBans = mapBans,
            // 2.3.0（用户：地图全局禁用要在地图 BP 上灰掉 + 锁）：当前 BO 之前已确认半场里选过的地图。
            // 排除本 BO（上下半场同图，属于继承不是全局禁用），与 ScheduleSlotAvailability 的候选口径一致。
            GlobalMapBans = _project.Schedule.GlobalMapBanEntriesFor(excludeHalf: null, excludeBoNumber: currentGame)
                .Select(entry => entry.Name).ToList(),
            MapPickActor = mapPickActor,
            MapBanActor = mapBanActor,
            MapPickTeamIndex = mapPickTeamIndex,
            MapBanTeamIndex = mapBanTeamIndex,
            MapPickTeam = mapPickTeam,
            MapBanTeam = mapBanTeam,
            MapPickCamp = mapPickCamp,
            MapBanCamp = mapBanCamp,
            SurvivorBans = survivorBans,
            SurvivorPicks = survivorPicks,
            HunterBans = hunterBans,
            HunterPicks = hunterPicks,
            AllChoices = choices,
            SlotPlan = slotPlan,
            GlobalBans = globalBans,
            AllHalves = allHalves,
            Lineup = lineup,
            SurvivorPickSlots = survivorPickSlots,
            SurvivorAssignmentConfirmed = assignmentConfirmed,
            SurvivorAssignmentComplete = assignmentComplete,
            AssignmentConfirmVersion = record?.AssignmentConfirmVersion ?? 0,
            SurvivorImages = survivorImages,
            HunterImages = hunterImages,
            MapImages = mapImages,
            AllMapImages = allMapImages,
            SurvivorFullImages = survivorFullImages,
            HunterFullImages = hunterFullImages,
        };
    }

    /// <summary>
    /// 槽位计划：**槽位数 = 规则步骤（相邻同动作合并）的 Count 之和**，已填数按同一顺序累加。
    /// 当前卡的槽位号 = 这个动作已经填了几个（前面的同动作组必然已填满，见 InferCurrentCard）。
    /// </summary>
    private OverlaySlotPlan BuildSlotPlan(MatchHalfRecord? record, int boNumber, MatchHalf half,
        MatchStepAction currentAction, int currentFilled)
    {
        var areas = new List<OverlaySlotAreaPlan>();
        var filledByAction = new Dictionary<MatchStepAction, int>();

        foreach (var group in BuildSlotGroups(boNumber, half, record))
        {
            if (group.Count <= 0) continue;
            OverlaySlotArea area = AreaOf(group.Action);
            if (area == OverlaySlotArea.None) continue;

            int total = CountFilled(record, group.Action);
            filledByAction.TryGetValue(group.Action, out int used);
            int filledInGroup = Math.Clamp(total - used, 0, group.Count);
            filledByAction[group.Action] = used + filledInGroup;

            int index = areas.FindIndex(item => item.Area == area);
            if (index >= 0)
            {
                var existing = areas[index];
                areas[index] = existing with
                {
                    Count = existing.Count + group.Count,
                    Filled = existing.Filled + filledInGroup,
                };
            }
            else
            {
                areas.Add(new OverlaySlotAreaPlan(area, group.Count, filledInGroup));
            }
        }

        OverlaySlotArea currentArea = AreaOf(currentAction);
        int slotCount = areas.FirstOrDefault(item => item.Area == currentArea)?.Count ?? 0;
        int nextIndex = currentArea == OverlaySlotArea.None
            ? -1
            : Math.Clamp(FirstEmptySlotIndex(record, currentAction, currentFilled, slotCount),
                0, Math.Max(0, slotCount));

        return new OverlaySlotPlan(areas, currentArea, nextIndex);
    }

    /// <summary>
    /// 2.2.8 修复（用户：上一步撤回一个求生选择、重新选择后，预览里没有呼吸动画了）：
    /// 当前待选槽号 = **该动作里第一个空槽**，而不是"已填数量" —— 上一步清掉中间某一格时，
    /// 已填数量会比空槽位置小，按数量算会把高亮框落到已填的格子上甚至跳过整个动作。
    /// 记录顺序 = 槽位顺序（<c>ScheduleSlotStore.Write</c> 按槽位号定位），空名字记录保留在原位置，
    /// 所以直接在动作记录列表里找第一个空名字即可；记录还不够长时 = 下一个待追加的位置。
    /// </summary>
    private static int FirstEmptySlotIndex(MatchHalfRecord? record, MatchStepAction action,
        int fallbackIndex, int slotCount)
    {
        if (record == null || slotCount <= 0) return fallbackIndex;

        // 这个动作的记录全部落在执行它的那一侧（BanSur/PickHun 由监管方执行；BanHun/PickSur 由求生方执行）。
        MatchTeamHalf side = action is MatchStepAction.BanSur or MatchStepAction.PickHun
            ? (record.Home.Camp == PlayerCamp.Hun ? record.Home : record.Away)
            : (record.Home.Camp == PlayerCamp.Sur ? record.Home : record.Away);
        IReadOnlyList<CharacterChoice> entries = action is MatchStepAction.BanSur or MatchStepAction.BanHun
            ? side.Bans
            : side.Picks;

        int position = 0;
        foreach (CharacterChoice entry in entries)
        {
            if (entry.Action != action) continue;
            if (string.IsNullOrWhiteSpace(entry.Name)) return position;
            position++;
        }

        // 记录还没写满槽位数：下一个就是待追加的槽位。
        return Math.Min(position, slotCount);
    }

    private static OverlaySlotArea AreaOf(MatchStepAction action) => action switch
    {
        MatchStepAction.BanMap => OverlaySlotArea.MapBan,
        MatchStepAction.PickMap => OverlaySlotArea.MapPick,
        MatchStepAction.BanSur => OverlaySlotArea.SurvivorBan,
        MatchStepAction.PickSur => OverlaySlotArea.SurvivorPick,
        MatchStepAction.BanHun => OverlaySlotArea.HunterBan,
        MatchStepAction.PickHun => OverlaySlotArea.HunterPick,
        _ => OverlaySlotArea.None,
    };

    /// <summary>把一个半场记录压成只读汇总（BpOverview / ScoreGlobal 用）。</summary>
    private static OverlayHalfSummary Summarize(MatchHalfRecord record, MatchRuleSet rules) => new(
        record.Title,
        record.BoNumber,
        record.Half,
        record.IsTiebreak,
        record.Home.Camp,
        record.Away.Camp,
        record.MapName,
        record.MapBans.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToList(),
        ChoiceNames(record, PlayerCamp.Sur, bans: true),
        ChoiceNames(record, PlayerCamp.Sur, bans: false),
        ChoiceNames(record, PlayerCamp.Hun, bans: true),
        ChoiceNames(record, PlayerCamp.Hun, bans: false),
        record.EffectiveBanCounts(rules, MatchStepAction.BanSur).Sum(),
        record.EffectiveBanCounts(rules, MatchStepAction.BanHun).Sum(),
        record.HomeScore,
        record.AwayScore,
        record.Settled);

    /// <summary>某个半场里某个阵营的 ban / pick 名字（有序；空名字剔掉）。</summary>
    private static List<string> ChoiceNames(MatchHalfRecord record, PlayerCamp camp, bool bans)
    {
        var names = new List<string>();
        foreach (var side in new[] { record.Home, record.Away })
        {
            foreach (var choice in bans ? side.Bans : side.Picks)
            {
                if (choice.Camp != camp || string.IsNullOrWhiteSpace(choice.Name)) continue;
                names.Add(choice.Name.Trim());
            }
        }

        return names;
    }

    /// <summary>
    /// **求生 pick 的 4 个固定格子**（1.0.47 用户澄清后定稿）：
    /// <list type="bullet">
    ///   <item><b>格子位置恒定 = 上场顺序</b>：第 i 格 = 本半场 on-field 第 i 名求生者的位置
    ///         （<see cref="MatchHalfRecord.OnFieldSurvivorIds"/> 的下标顺序），不因"未确认"而挪格；</item>
    ///   <item><b>选手 ID 一开始就显示</b>：直接用 on-field 名单（没选满的位置留空，不写「未选」之类文字），
    ///         确认前后不变；</item>
    ///   <item><b>立绘</b>：未确认 / 归属没填满 → 第 i 格 = 第 i 个被选中的角色（选择顺序）；
    ///         确认且 4 条归属齐全 → 第 i 格 = 上场第 i 名选手分到的角色；</item>
    ///   <item><b>不产生任何角色名文字</b>（渲染器只画 <see cref="OverlayPickSlot.PlayerId"/>）。</item>
    /// </list>
    /// <para>切到"位置顺序"需要：已确认 + 4 条归属都有角色 + **4 个上场位置都有人** + 每个位置都查得到角色。
    /// 任一条件不满足就保持选择顺序 —— 宁可显示选择顺序，也不把某一格变成空白。</para>
    /// </summary>
    private static List<OverlayPickSlot> BuildSurvivorPickSlots(IReadOnlyList<OverlayChoiceInfo> picks,
        IReadOnlyList<string> onFieldIds, IReadOnlyList<OverlayLineupPlayer> lineup,
        bool confirmed, bool complete)
    {
        // ① 上场位置（固定 4 格）：空串 = 这个位置还没选人 → ID 文字留空。
        var positions = new string[MatchHalfRecord.OnFieldSurvivorCount];
        for (int i = 0; i < positions.Length; i++)
            positions[i] = i < onFieldIds.Count ? onFieldIds[i].Trim() : string.Empty;

        // ② 选择顺序：pick 记录里的先后（空名字不算一次选择）。
        var chosen = picks.Select(pick => pick.Name.Trim())
            .Where(name => name.Length > 0)
            .ToList();

        // ③ 位置 → 角色：只认"这个上场选手"自己的归属（按选手 ID 关联，不按 assignment 列表顺序）。
        var positionCharacters = new string[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            positionCharacters[i] = positions[i].Length == 0
                ? string.Empty
                : lineup.FirstOrDefault(player =>
                        string.Equals(player.PlayerId.Trim(), positions[i], StringComparison.OrdinalIgnoreCase))
                    ?.CharacterName.Trim() ?? string.Empty;
        }

        bool positional = confirmed && complete
                          && positions.All(id => id.Length > 0)
                          && positionCharacters.All(name => name.Length > 0);

        var slots = new List<OverlayPickSlot>(MatchHalfRecord.OnFieldSurvivorCount);
        for (int i = 0; i < positions.Length; i++)
        {
            slots.Add(new OverlayPickSlot(
                positional ? positionCharacters[i] : i < chosen.Count ? chosen[i] : string.Empty,
                positions[i]));
        }

        return slots;
    }

    /// <summary>
    /// 阵容：求生 4 名 + 监管 1 名，按「当前上场顺序 → 角色归属表」取 ID，
    /// 角色来自 <see cref="CharacterAssignment"/>，天赋来自 <see cref="TalentSelection"/>（按选手 ID 关联）。
    /// </summary>
    private static List<OverlayLineupPlayer> BuildLineup(MatchHalfRecord? record)
    {
        var lineup = new List<OverlayLineupPlayer>(5);
        if (record == null) return lineup;

        var talents = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var talent in record.Talents)
        {
            if (string.IsNullOrWhiteSpace(talent.PlayerId)) continue;
            talents[talent.PlayerId.Trim()] = talent.Slots.ToArray();
        }

        var survivorIds = new List<string>();
        foreach (string id in record.OnFieldSurvivorIds)
            if (!string.IsNullOrWhiteSpace(id)) survivorIds.Add(id.Trim());
        foreach (var assignment in record.Assignments.Where(item => item.Camp == PlayerCamp.Sur))
        {
            if (string.IsNullOrWhiteSpace(assignment.PlayerId)) continue;
            if (survivorIds.Any(id => string.Equals(id, assignment.PlayerId.Trim(), StringComparison.OrdinalIgnoreCase)))
                continue;
            survivorIds.Add(assignment.PlayerId.Trim());
        }

        foreach (string playerId in survivorIds.Take(PreMatchTeam.RequiredSurvivorsOnField))
        {
            string character = record.Assignments.FirstOrDefault(item =>
                item.Camp == PlayerCamp.Sur
                && string.Equals(item.PlayerId.Trim(), playerId, StringComparison.OrdinalIgnoreCase))?.CharacterName ?? string.Empty;
            lineup.Add(new OverlayLineupPlayer(playerId, PlayerCamp.Sur, character,
                talents.TryGetValue(playerId, out var slots) ? slots : Array.Empty<int>()));
        }

        string hunterId = record.OnFieldHunterId.Trim();
        if (hunterId.Length == 0)
        {
            hunterId = record.Assignments.FirstOrDefault(item => item.Camp == PlayerCamp.Hun)?.PlayerId.Trim()
                       ?? string.Empty;
        }

        if (hunterId.Length > 0)
        {
            string character = record.Assignments.FirstOrDefault(item =>
                item.Camp == PlayerCamp.Hun
                && string.Equals(item.PlayerId.Trim(), hunterId, StringComparison.OrdinalIgnoreCase))?.CharacterName
                ?? string.Empty;

            // 1.0.52（用户反馈）：「监管者点确认不显示角色立绘」——因为监管卡确认后归属条目存在但角色名为空，
            // `?? ` 只在 null 时回退，空串会把 pick 里的监管角色盖掉 → 立绘区整块变空。
            // 这里改成"空串也回退"：没安排到具体角色时，仍然显示本半场 pick 的监管角色。
            if (character.Length == 0)
            {
                character = record.Home.Picks.Concat(record.Away.Picks)
                    .FirstOrDefault(pick => pick.Camp == PlayerCamp.Hun)?.Name ?? string.Empty;
            }
            lineup.Add(new OverlayLineupPlayer(hunterId, PlayerCamp.Hun, character,
                talents.TryGetValue(hunterId, out var slots) ? slots : Array.Empty<int>()));
        }

        return lineup;
    }

    /// <summary>
    /// 从池子里取"当前真的会画到 overlay 上"的那些名字的图片绝对路径。
    /// **只收文件真的存在的**（缺图的名字不进表 → 渲染器留空，不写"缺图"）。
    /// </summary>
    private static Dictionary<string, string> CollectPoolImages(GamePool pool, HashSet<string> referenced)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (referenced.Count == 0) return result;

        foreach (var item in pool.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || !referenced.Contains(item.Name.Trim())) continue;
            string? path = item.ResolvedImagePath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (File.Exists(path)) result[item.Name.Trim()] = path;
            }
            catch
            {
                // 路径非法 / 无权限：当作没有图。
            }
        }

        return result;
    }

    /// <summary>
    /// **MapPanel 的 9 张卡用**（1.0.61）：把池子里所有**图片文件真的存在**的地图收进来
    /// （不要求被当前半场引用 —— 9 张卡每张都要显示缩略图）。缺图 / 无权限的条目照旧不进表，
    /// 渲染器留空、不写“缺图”。
    /// </summary>
    private static Dictionary<string, string> CollectAllPoolImages(GamePool pool)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in pool.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            string? path = item.ResolvedImagePath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (File.Exists(path)) result[item.Name.Trim()] = path;
            }
            catch
            {
                // 路径非法 / 无权限：当作没有图。
            }
        }

        return result;
    }

    /// <summary>
    /// 与 <see cref="CollectPoolImages"/> 同一套规则，取的是**全身立绘**路径
    /// （<see cref="GamePoolItem.ResolvedFullImagePath"/>；没填 / 文件不在的名字不进表）。
    /// </summary>
    private static Dictionary<string, string> CollectPoolFullImages(GamePool pool, HashSet<string> referenced)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (referenced.Count == 0) return result;

        foreach (var item in pool.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || !referenced.Contains(item.Name.Trim())) continue;
            string? path = item.ResolvedFullImagePath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (File.Exists(path)) result[item.Name.Trim()] = path;
            }
            catch
            {
                // 路径非法 / 无权限：当作没有立绘（渲染器回退图标）。
            }
        }

        return result;
    }

    private static bool HasProgress(MatchHalfRecord record)
        => record.Home.Bans.Count > 0 || record.Home.Picks.Count > 0
           || record.Away.Bans.Count > 0 || record.Away.Picks.Count > 0
           || record.MapBans.Count > 0 || !string.IsNullOrWhiteSpace(record.MapName)
           || record.HomeScore != 0 || record.AwayScore != 0 || record.SurvivorEscapes.HasValue
           || record.HasOnFieldSelection || record.Assignments.Count > 0 || record.Talents.Count > 0;

    /// <summary>
    /// 阶段判定的输入（**只读投影**）：每个半场的完成度 + 规则（BO 数）+ 系列分数。
    /// 判定本身在 <see cref="OverlayPhaseRules.Derive(OverlayPhaseInput)"/>（纯函数，可单测）。
    /// </summary>
    private OverlayPhaseInput BuildPhaseInput(PreMatchInfo preMatch, IReadOnlyList<MatchHalfRecord> ordered,
        SeriesScore series)
    {
        var halves = new List<OverlayHalfProgress>(ordered.Count);
        foreach (var record in ordered)
        {
            halves.Add(new OverlayHalfProgress(
                record.BoNumber,
                record.Half,
                HasProgress(record),
                SlotsComplete(record, record.BoNumber, record.Half),
                AssignmentComplete(record),
                TalentsComplete(record, record.BoNumber, record.Half),
                record.HasMinor));
        }

        // "无队伍"：两支队的队名都还是空的（赛前信息没填）。只要填了一边就当作有队伍。
        bool hasTeams = !string.IsNullOrWhiteSpace(preMatch.Team1.Name)
                        || !string.IsNullOrWhiteSpace(preMatch.Team2.Name);

        // BestOf 用 SeriesScore 里那份（构造时已夹到 1 / 3 / 5），避免两处 BO 不一致。
        return new OverlayPhaseInput(hasTeams, series.BestOf, halves, series);
    }

    /// <summary>
    /// 本半场的 ban / pick **槽位**是不是都填满了（角色分配 / 天赋 / 得分另算）。
    /// 规则按"相邻同动作合并成一组"来数（与 <see cref="InferCurrentCard"/> 同一套口径）。
    /// </summary>
    private bool SlotsComplete(MatchHalfRecord? record, int boNumber, MatchHalf half)
    {
        // 同一个动作在规则里可以出现多组（BanSur 2 → … → BanSur 1 → …），而记录里只有一个列表：
        // 必须按组的先后**依次分配**已填数，不能拿"这个动作的总数"去满足每一组（否则 2 个 ban 就被当成 4 个）。
        var consumed = new Dictionary<MatchStepAction, int>();
        foreach (var group in BuildSlotGroups(boNumber, half, record))
        {
            if (group.Count <= 0) continue;
            int filledInGroup = AllocateGroupFill(record, group.Action, group.Count, consumed);
            if (filledInGroup < group.Count) return false;
        }

        return true;
    }

    /// <summary>把某个动作"总共填了几个"按组顺序分配到当前组，返回本组填了几个（同时推进游标）。</summary>
    private int AllocateGroupFill(MatchHalfRecord? record, MatchStepAction action, int groupCount,
        IDictionary<MatchStepAction, int> consumed)
    {
        int total = CountFilled(record, action);
        consumed.TryGetValue(action, out int used);
        int filledInGroup = Math.Clamp(total - used, 0, groupCount);
        consumed[action] = used + filledInGroup;
        return filledInGroup;
    }

    /// <summary>规则里要求的天赋步骤是不是都有数据（规则里没有天赋步骤 = 不需要填）。</summary>
    private bool TalentsComplete(MatchHalfRecord? record, int boNumber, MatchHalf half)
    {
        bool needSurvivor = false;
        bool needHunter = false;
        foreach (var step in _project.Rules.StepsOf(boNumber, half))
        {
            if (step.Action == MatchStepAction.PickSurTalent) needSurvivor = true;
            else if (step.Action == MatchStepAction.PickHunTalent) needHunter = true;
        }

        if (!needSurvivor && !needHunter) return true;
        if (needSurvivor && !HasAnyTalent(record, PlayerCamp.Sur)) return false;
        if (needHunter && !HasAnyTalent(record, PlayerCamp.Hun)) return false;
        return true;
    }

    /// <summary>
    /// 规则的"槽位组"：只取 ban/pick 类步骤，**相邻同动作合并**（Count 相加）。
    /// <see cref="InferCurrentCard"/> 与 <see cref="SlotsComplete"/> 共用，避免两套口径。
    /// </summary>
    private List<(MatchStepAction Action, int Count)> BuildSlotGroups(int boNumber, MatchHalf half,
        MatchHalfRecord? record = null)
    {
        var groups = new List<(MatchStepAction Action, int Count)>();
        // 2.3.1：本局 BP 设置优先于规则（BanSur / BanHun 的轮次与数量）。
        var steps = record != null
            ? record.EffectiveSteps(_project.Rules)
            : _project.Rules.StepsOf(boNumber, half).Select(step => (step.Action, step.Count)).ToList();

        foreach (var step in steps)
        {
            if (!IsSlotAction(step.Action)) continue;

            if (groups.Count > 0 && groups[^1].Action == step.Action)
                groups[^1] = (step.Action, groups[^1].Count + Math.Max(0, step.Count));
            else
                groups.Add((step.Action, Math.Max(0, step.Count)));
        }

        return groups;
    }

    private static void CollectChoices(MatchHalfRecord record, MatchTeamHalf side, int teamIndex,
        string teamName, ICollection<OverlayChoiceInfo> target)
    {
        foreach (var ban in side.Bans)
            target.Add(new OverlayChoiceInfo(teamIndex, teamName, ban.Camp, ban.Action, ban.Name, true));

        foreach (var pick in side.Picks)
            target.Add(new OverlayChoiceInfo(teamIndex, teamName, pick.Camp, pick.Action, pick.Name, false));
    }

    /// <summary>
    /// 推断“当前正在填的那张卡”。模型没有“界面当前卡”这个状态（刻意不放在界面外），
    /// 所以按规则顺序 + 半场记录里的完成度推：第一张未填完的功能卡就是当前卡；
    /// 全部填完 = 结算数据。与 <c>ScheduleFlow.Group</c> 的标题口径保持一致。
    ///
    /// <para>第 4 轮起同时返回**当前动作**与**这个动作已经填了几个** —— BpPanel 的
    /// <c>pickingBorder.png</c> 高亮要框住“下一个待填槽”（见 <see cref="OverlaySlotPlan"/>）。</para>
    /// </summary>
    private (string CardTitle, string SelectionText, MatchStepAction Action, int Filled) InferCurrentCard(
        MatchHalfRecord? record, int boNumber, MatchHalf half, int bestOf)
    {
        var steps = _project.Rules.StepsOf(boNumber, half).ToList();
        if (steps.Count == 0)
            return ("等待开始", "等待规则 / 赛程", MatchStepAction.None, 0);

        var groups = BuildSlotGroups(boNumber, half, record);

        // 同一动作的多组按先后依次分配已填数（与 SlotsComplete / BuildSlotPlan 同一套口径）。
        var consumed = new Dictionary<MatchStepAction, int>();
        bool assignmentPlaced = false;
        foreach (var group in groups)
        {
            if (group.Count <= 0) continue;

            if (!assignmentPlaced && group.Action == MatchStepAction.PickHun)
            {
                assignmentPlaced = true;
                if (!AssignmentComplete(record))
                    return ("求生角色分配", "正在填写：求生角色分配", MatchStepAction.DistributeChara, 0);
            }

            int consumedBefore = consumed.TryGetValue(group.Action, out int used) ? used : 0;
            int filledInGroup = AllocateGroupFill(record, group.Action, group.Count, consumed);
            if (filledInGroup < group.Count)
                return (GroupTitle(group.Action, group.Count), $"正在填写：{GroupTitle(group.Action, group.Count)}",
                    group.Action, consumedBefore + filledInGroup);
        }

        if (!assignmentPlaced)
        {
            assignmentPlaced = true;
            if (!AssignmentComplete(record))
                return ("求生角色分配", "正在填写：求生角色分配", MatchStepAction.DistributeChara, 0);
        }

        // 规则里没有天赋步骤时不要硬卡在天赋卡上：只检查规则真的有的卡。
        bool hasSurTalentStep = steps.Any(s => s.Action == MatchStepAction.PickSurTalent);
        bool hasHunTalentStep = steps.Any(s => s.Action == MatchStepAction.PickHunTalent);

        if (hasSurTalentStep && !HasAnyTalent(record, PlayerCamp.Sur))
            return ("求生天赋选择", "正在填写：求生天赋选择", MatchStepAction.None, 0);
        if (hasHunTalentStep && !HasAnyTalent(record, PlayerCamp.Hun))
            return ("监管天赋", "正在填写：监管天赋", MatchStepAction.None, 0);

        return ("结算数据", "当前卡：结算数据", MatchStepAction.None, 0);
    }

    private static bool IsSlotAction(MatchStepAction action)
        => action is MatchStepAction.BanMap or MatchStepAction.PickMap
            or MatchStepAction.BanSur or MatchStepAction.BanHun
            or MatchStepAction.PickSur or MatchStepAction.PickHun;

    private static int CountFilled(MatchHalfRecord? record, MatchStepAction action)
    {
        if (record == null) return 0;

        return action switch
        {
            MatchStepAction.BanMap => record.MapBans.Count(name => !string.IsNullOrWhiteSpace(name)),
            MatchStepAction.PickMap => string.IsNullOrWhiteSpace(record.MapName) ? 0 : 1,
            MatchStepAction.BanSur => CountAction(record, action),
            MatchStepAction.BanHun => CountAction(record, action),
            MatchStepAction.PickSur => CountAction(record, action),
            MatchStepAction.PickHun => CountAction(record, action),
            _ => 0,
        };
    }

    private static int CountAction(MatchHalfRecord record, MatchStepAction action)
        => record.Home.Bans.Count(c => c.Action == action && !string.IsNullOrWhiteSpace(c.Name))
           + record.Home.Picks.Count(c => c.Action == action && !string.IsNullOrWhiteSpace(c.Name))
           + record.Away.Bans.Count(c => c.Action == action && !string.IsNullOrWhiteSpace(c.Name))
           + record.Away.Picks.Count(c => c.Action == action && !string.IsNullOrWhiteSpace(c.Name));

    private static bool AssignmentComplete(MatchHalfRecord? record)
        => record == null
            ? false
            : record.Assignments.Count(a => a.Camp == PlayerCamp.Sur
                                             && !string.IsNullOrWhiteSpace(a.CharacterName)) >= 4;

    private static bool HasAnyTalent(MatchHalfRecord? record, PlayerCamp camp)
        => record != null && record.Talents.Any(t => t.Camp == camp && t.Slots.Count > 0);

    private static string GroupTitle(MatchStepAction action, int count) => action switch
    {
        MatchStepAction.BanMap => count > 1 ? $"禁用地图 {count} 张" : "禁用地图",
        MatchStepAction.PickMap => "选择地图",
        MatchStepAction.BanSur => count > 1 ? $"禁用求生者 {count} 名" : "禁用求生者",
        MatchStepAction.BanHun => count > 1 ? $"禁用监管者 {count} 名" : "禁用监管者",
        MatchStepAction.PickSur => count > 1 ? $"选择求生者 {count} 名" : "选择求生者",
        MatchStepAction.PickHun => count > 1 ? $"选择监管者 {count} 名" : "选择监管者",
        _ => action.Label(),
    };

    /// <summary>内容签名：决定“真的变了没有”。包含所有会影响投影的字段 + 规则步骤形状。</summary>
    private string Signature(OverlaySnapshotData data)
    {
        var sb = new StringBuilder(1024);
        void Add(string? value) => sb.Append(value ?? string.Empty).Append('\u001f');

        Add("overlay-v3");
        // 界面光标也进签名：指针一变就让快照版本递增（BpPanel 的缓存 key 也含它 → 恰好重渲染 1 次）。
        Add("active:" + data.ActiveHalfKey);
        // 摸金模式（2026-11-01）：当前上场选手的名字 / 平台变了必须让「当前上场选手（摸金）」层重渲染。
        Add("lootplayer:" + data.CurrentPlayerName + ":" + data.CurrentPlayerPlatform);
        Add("lootscore:" + (data.CurrentLootScore?.ToString(CultureInfo.InvariantCulture) ?? "none"));
        Add(data.Phase.ToString());
        Add(data.BestOf.ToString(CultureInfo.InvariantCulture));
        Add(data.TotalGames.ToString(CultureInfo.InvariantCulture));
        Add(data.CurrentGame.ToString(CultureInfo.InvariantCulture));
        Add(data.CurrentHalf.ToString());
        Add(data.CurrentIsTiebreak.ToString());
        Add(data.CurrentHalfTitle);
        Add(data.CurrentCardTitle);
        Add("action:" + data.CurrentAction);
        Add(data.CurrentSelectionText);
        Add(data.Team1.Name); Add(data.Team1.ThemeColor); Add(data.Team1.Camp.ToString());
        Add(data.Team2.Name); Add(data.Team2.ThemeColor); Add(data.Team2.Camp.ToString());
        // 2.2.0：监管辅助特质（每队 1 个）也进签名 —— 改特质必须让转场页重渲染。
        Add("trait:" + (data.Team1.TraitKey ?? "-")); Add("trait:" + (data.Team2.TraitKey ?? "-"));
        // 1.0.63：地图 BP 的队伍归属进签名 —— 规则里改选图队伍 / 本半场换阵营时，MapPanel 必须重渲染。
        Add($"mapowner:{data.MapPickActor}:{data.MapBanActor}:{data.MapPickTeamIndex}:{data.MapBanTeamIndex}:" +
            $"{data.MapPickCamp}:{data.MapBanCamp}");
        Add(data.Series.TotalMajorHome.ToString(CultureInfo.InvariantCulture));
        Add(data.Series.TotalMajorAway.ToString(CultureInfo.InvariantCulture));
        Add(data.Series.TotalMinorHome.ToString(CultureInfo.InvariantCulture));
        Add(data.Series.TotalMinorAway.ToString(CultureInfo.InvariantCulture));
        Add(data.Series.Status.ToString());
        Add($"bps:{data.BpScore.TotalMinorHome}:{data.BpScore.TotalMinorAway}:" +
            $"{data.BpScore.CurrentBoMinorHome}:{data.BpScore.CurrentBoMinorAway}:" +
            $"{data.BpScore.HomeWins}:{data.BpScore.AwayWins}:{data.BpScore.Draws}");
        Add(data.CurrentHalfInfo.Title);
        Add(data.CurrentHalfInfo.MapName);
        Add(data.CurrentHalfInfo.HomeScore.ToString(CultureInfo.InvariantCulture));
        Add(data.CurrentHalfInfo.AwayScore.ToString(CultureInfo.InvariantCulture));
        Add(data.CurrentHalfInfo.SurvivorEscapes?.ToString(CultureInfo.InvariantCulture) ?? "null");

        foreach (string mapBan in data.MapBans) Add("mapban:" + mapBan);
        foreach (string globalMapBan in data.GlobalMapBans) Add("gmapban:" + globalMapBan);
        foreach (var choice in data.AllChoices)
        {
            Add(choice.TeamIndex.ToString(CultureInfo.InvariantCulture));
            Add(choice.Camp.ToString());
            Add(choice.Action.ToString());
            Add(choice.Name);
            Add(choice.IsBan ? "ban" : "pick");
        }

        // 第 4 轮：槽位计划（规则 → 槽位数）、全局禁用、各半场汇总、阵容、角色 / 地图图路径。
        foreach (var area in data.SlotPlan.Areas) Add($"slot:{area.Area}:{area.Count}:{area.Filled}");
        Add("curslot:" + data.SlotPlan.CurrentArea + ":" + data.SlotPlan.NextSlotIndex);
        foreach (var info in data.GlobalBans)
        {
            Add($"gb:{info.TeamIndex}:{info.Camp}:{info.Capacity}");
            foreach (var entry in info.Entries)
                Add($"gbn:{entry.BoNumber}:{entry.SlotNumber}:{entry.Name}");
        }

        foreach (var halfSummary in data.AllHalves)
        {
            Add($"half:{halfSummary.BoNumber}:{halfSummary.Half}:{halfSummary.IsTiebreak}");
            Add(halfSummary.MapName);
            Add($"h-bancount:{halfSummary.SurvivorBanCount}:{halfSummary.HunterBanCount}");
            foreach (string name in halfSummary.MapBans) Add("h-mb:" + name);
            foreach (string name in halfSummary.SurvivorBans) Add("h-sb:" + name);
            foreach (string name in halfSummary.SurvivorPicks) Add("h-sp:" + name);
            foreach (string name in halfSummary.HunterBans) Add("h-hb:" + name);
            foreach (string name in halfSummary.HunterPicks) Add("h-hp:" + name);
            Add($"{halfSummary.HomeScore}:{halfSummary.AwayScore}");
            // 2.1.8：半场「已确认」标记也是投影内容（赛后数据 = 最近一次已确认半场；得分控件 = 已确认累计）。
            Add(halfSummary.Settled ? "settled" : "open");
        }

        foreach (var player in data.Lineup)
            Add($"lineup:{player.PlayerId}:{player.Camp}:{player.CharacterName}:{string.Join(',', player.Talents)}");

        // 1.0.47：pick 槽内容（角色 + 选手 ID）+ 确认版本号 + 全身立绘路径都影响 BpPanel 的内容。
        foreach (var slot in data.SurvivorPickSlots)
            Add($"pickslot:{slot.CharacterName}:{slot.PlayerId}");
        Add("pickconfirm:" + data.AssignmentConfirmVersion.ToString(CultureInfo.InvariantCulture));

        foreach (var pair in data.SurvivorImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("img:sur:" + pair.Key + "=" + pair.Value);
        foreach (var pair in data.HunterImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("img:hun:" + pair.Key + "=" + pair.Value);
        foreach (var pair in data.MapImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("img:map:" + pair.Key + "=" + pair.Value);
        // 1.0.61：MapPanel 的 9 张卡用 AllMapImages（不只被引用的地图）—— 池子里任何一张地图图的
        // 增 / 删 / 换都要让快照版本变，地图层才会重渲染。
        foreach (var pair in data.AllMapImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("img:allmap:" + pair.Key + "=" + pair.Value);
        foreach (var pair in data.SurvivorFullImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("full:sur:" + pair.Key + "=" + pair.Value);
        foreach (var pair in data.HunterFullImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            Add("full:hun:" + pair.Key + "=" + pair.Value);

        foreach (var record in _project.Schedule.InOrder())
        {
            Add($"rec:{record.BoNumber}:{record.Half}:{record.IsTiebreak}");
            Add(record.MapName);
            Add(record.Home.Camp.ToString());
            Add(record.Away.Camp.ToString());
            foreach (string mapBan in record.MapBans) Add("rmb:" + mapBan);
            foreach (var assignment in record.Assignments)
                Add($"asg:{assignment.PlayerId}:{assignment.Camp}:{assignment.CharacterName}");
            foreach (var talent in record.Talents)
                Add($"tal:{talent.PlayerId}:{talent.Camp}:{string.Join(',', talent.Slots)}");
            foreach (string id in record.OnFieldSurvivorIds) Add("os:" + id);
            Add("oh:" + record.OnFieldHunterId);
        }

        foreach (var bo in _project.Rules.Bos)
        {
            Add($"bo:{bo.Number}");
            foreach (var step in bo.Steps)
                Add($"st:{step.Half}:{step.Action}:{step.Count}:{step.Actor}");
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        DetachRoot();
        foreach (var (source, handler) in _nestedProperties) source.PropertyChanged -= handler;
        foreach (var (source, handler) in _nestedCollections) source.CollectionChanged -= handler;
        _nestedProperties.Clear();
        _nestedCollections.Clear();
    }
}

/// <summary>
/// 一次 overlay 投影结果。**不可变**：所有列表都是新数组 / 新 List，构造后不再修改；
/// 界面和合成器可以跨线程安全读取（合成器只读）。
/// </summary>
public sealed class OverlaySnapshotData
{
    public long Version { get; init; }

    /// <summary>
    /// 当前赛程阶段（**只读推导**，判定规则见 <see cref="OverlayPhaseRules"/>）。
    /// 自动模式下图层可见性 = <c>Visible &amp;&amp; phase ∈ Phases</c>；手动模式不看它。
    /// </summary>
    public OverlayPhase Phase { get; init; } = OverlayPhase.Idle;

    /// <summary>阶段的中文名（界面状态小字 / 自检打印用）。</summary>
    public string PhaseLabel => Phase.Label();
    /// <summary>
    /// 界面光标（<c>"2:Lower"</c> / 空 = 未设置）。**只给缓存签名与诊断用**：
    /// 渲染内容仍由 <see cref="CurrentGame"/> / <see cref="CurrentHalf"/> 等跟随同一个半场记录得出。
    /// </summary>
    public string ActiveHalfKey { get; init; } = string.Empty;

    // ------------------------------------------------ 摸金模式（2026-11-01）

    /// <summary>
    /// **摸金模式「当前上场选手」的名字**（来自 <see cref="MatchSchedule.LootPlayerName"/>；普通模式为空串）。
    /// 「当前上场选手（摸金）」图层第二行左边画的就是它。
    /// </summary>
    public string CurrentPlayerName { get; init; } = string.Empty;

    /// <summary>
    /// 摸金模式「当前上场选手」用的**设备平台**（<see cref="MatchSchedule.LootPlayerPlatform"/>，
    /// 缺省「手机」）。渲染器按它取 <c>devicePhone.png</c> / <c>devicePc.png</c> 画第二行右侧的图标。
    /// </summary>
    public LootPlayerPlatform CurrentPlayerPlatform { get; init; } = LootPlayerPlatform.Phone;

    /// <summary>摸金模式本场得分（null = 未填）。</summary>
    public int? CurrentLootScore { get; init; }

    public int BestOf { get; init; }
    public int TotalGames { get; init; }
    public int CurrentGame { get; init; }
    public MatchHalf CurrentHalf { get; init; }
    public bool CurrentIsTiebreak { get; init; }
    public string CurrentHalfTitle { get; init; } = string.Empty;
    public string CurrentCardTitle { get; init; } = string.Empty;

    /// <summary>当前正在填写的步骤动作（渲染器判断「求生角色分配」等阶段用）。</summary>
    public MatchStepAction CurrentAction { get; init; }
    public string CurrentSelectionText { get; init; } = string.Empty;
    public OverlayTeamInfo Team1 { get; init; } = new(0, string.Empty, PreMatchTeam.DefaultThemeColors[0], PlayerCamp.Sur);
    public OverlayTeamInfo Team2 { get; init; } = new(1, string.Empty, PreMatchTeam.DefaultThemeColors[1], PlayerCamp.Hun);
    public SeriesScore Series { get; init; } = null!;
    public string SeriesScoreText { get; init; } = "0 : 0";
    public string SeriesStatusText { get; init; } = string.Empty;
    public string SeriesSummaryText { get; init; } = string.Empty;
    public string SeriesLineText { get; init; } = string.Empty;

    /// <summary>BpPanel 底栏的三组数字（总小分 / 当前 BO 小分 / 过去 BO 的 W·D）；只读派生。</summary>
    public OverlayBpScore BpScore { get; init; } = new(0, 0, 0, 0, 0, 0, 0);
    /// <summary>2.1.8：最近一次被确认的半场（赛后数据控件的数据源；null = 还没确认过任何半场）。</summary>
    public OverlayHalfSummary? SettledHalf { get; init; }

    public OverlayHalfInfo CurrentHalfInfo { get; init; } = new(string.Empty, 1, MatchHalf.Upper, false,
        PlayerCamp.Sur, PlayerCamp.Hun, string.Empty, Array.Empty<string>(), 0, 0, null);
    public string MapName { get; init; } = string.Empty;
    public IReadOnlyList<string> MapBans { get; init; } = Array.Empty<string>();

    /// <summary>地图全局禁用（当前 BO 之前已确认半场里选过的图；用于地图 BP 灰显 + 锁）。</summary>
    public IReadOnlyList<string> GlobalMapBans { get; init; } = Array.Empty<string>();

    // ------------------------------------------------ 1.0.63 地图 BP 的队伍归属

    /// <summary>本轮**选图队伍**（规则里这个 BO 的 PickMap 步骤；推不出时 <see cref="MatchActor.None"/>）。</summary>
    public MatchActor MapPickActor { get; init; } = MatchActor.None;

    /// <summary>本轮**ban 图队伍** = 选图队伍的对方（<see cref="MapPickActor"/> 派生）。</summary>
    public MatchActor MapBanActor { get; init; } = MatchActor.None;

    /// <summary>选图队伍序号（0 = 队伍1 / 1 = 队伍2 / -1 = 推不出）。</summary>
    public int MapPickTeamIndex { get; init; } = -1;

    /// <summary>ban 图队伍序号（0 / 1 / -1）。</summary>
    public int MapBanTeamIndex { get; init; } = -1;

    /// <summary>选图队伍（推不出时 null）。</summary>
    public OverlayTeamInfo? MapPickTeam { get; init; }

    /// <summary>ban 图队伍（= 选图队伍的对方；推不出时 null）。</summary>
    public OverlayTeamInfo? MapBanTeam { get; init; }

    /// <summary>选图队伍在本半场打什么阵营（赛程里还没有这个半场时 null）。</summary>
    public PlayerCamp? MapPickCamp { get; init; }

    /// <summary>ban 图队伍在本半场打什么阵营。</summary>
    public PlayerCamp? MapBanCamp { get; init; }

    /// <summary>选图队伍的一句话归属（"队伍1" / "队伍2"；推不出时"未指定"）—— 诊断 / 自检用。</summary>
    public string MapPickOwner => MapPickActor.OwnerLabel();

    /// <summary>ban 图队伍的一句话归属。</summary>
    public string MapBanOwner => MapBanActor.OwnerLabel();

    /// <summary>选图卡底部文字：有阵营 → "求生者"/"监管者"；阵营未知 → 队伍名；都没有 → 空串。</summary>
    public string MapPickCardLabel => MapPickCamp is { } camp
        ? camp.MapCardCampLabel()
        : MapPickTeam?.DisplayName ?? string.Empty;

    /// <summary>ban 图卡底部文字（同上，按 ban 图队伍）。</summary>
    public string MapBanCardLabel => MapBanCamp is { } camp
        ? camp.MapCardCampLabel()
        : MapBanTeam?.DisplayName ?? string.Empty;
    public IReadOnlyList<OverlayChoiceInfo> SurvivorBans { get; init; } = Array.Empty<OverlayChoiceInfo>();
    public IReadOnlyList<OverlayChoiceInfo> SurvivorPicks { get; init; } = Array.Empty<OverlayChoiceInfo>();
    public IReadOnlyList<OverlayChoiceInfo> HunterBans { get; init; } = Array.Empty<OverlayChoiceInfo>();
    public IReadOnlyList<OverlayChoiceInfo> HunterPicks { get; init; } = Array.Empty<OverlayChoiceInfo>();
    public IReadOnlyList<OverlayChoiceInfo> AllChoices { get; init; } = Array.Empty<OverlayChoiceInfo>();

    /// <summary>
    /// 当前半场的槽位计划（规则要求几个槽 + 填到第几个）。**第 4 轮 A1/A3** 的 BP 网格按它画。
    /// </summary>
    public OverlaySlotPlan SlotPlan { get; init; } = OverlaySlotPlan.Empty;

    /// <summary>四份全局禁用桶（队伍1/2 × 求生/监管），顺序固定。</summary>
    public IReadOnlyList<OverlayGlobalBanInfo> GlobalBans { get; init; } = Array.Empty<OverlayGlobalBanInfo>();

    /// <summary>全部半场的只读汇总（按 BO / 上半场→下半场排序；BpOverview / ScoreGlobal 用）。</summary>
    public IReadOnlyList<OverlayHalfSummary> AllHalves { get; init; } = Array.Empty<OverlayHalfSummary>();

    /// <summary>阵容（4 求生 + 1 监管；没有数据时是空表）。</summary>
    public IReadOnlyList<OverlayLineupPlayer> Lineup { get; init; } = Array.Empty<OverlayLineupPlayer>();

    /// <summary>
    /// 求生 pick 的 4 个固定槽（1.0.47）：**格子位置 = 上场顺序**，<see cref="OverlayPickSlot.PlayerId"/>
    /// 从一开始就来自 on-field 名单、确认前后不变；立绘角色未确认 = 选择顺序、确认后 = 位置顺序。
    /// 渲染器直接按这个列表画 4 个立绘 + 下方 ID（空槽不画文字），不再自己从 Lineup 推。
    /// </summary>
    public IReadOnlyList<OverlayPickSlot> SurvivorPickSlots { get; init; } = Array.Empty<OverlayPickSlot>();

    /// <summary>本半场的求生角色分配**确认过**（版本号 &gt; 0）。</summary>
    public bool SurvivorAssignmentConfirmed { get; init; }

    /// <summary>本半场 4 条求生角色归属是否都填了角色（决定确认后能否按位置显示）。</summary>
    public bool SurvivorAssignmentComplete { get; init; }

    /// <summary>确认版本号（0 = 没确认过；每次确认 +1，渲染器据此只播一次渐隐渐显）。</summary>
    public int AssignmentConfirmVersion { get; init; }

    /// <summary>求生 / 监管 / 地图名字 → 图片的**绝对路径**（来自 pools.json；缺图的名字不在表里）。</summary>
    public IReadOnlyDictionary<string, string> SurvivorImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> HunterImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> MapImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// **MapPanel 专用**（1.0.61）：地图池里所有有图的地图 → 绝对路径。
    /// 与 <see cref="MapImages"/> 的区别：这里**不要求被当前半场引用** —— 9 张固定卡每张都要有图。
    /// 其它图层仍走 <see cref="MapImages"/> / <see cref="MapImageFor"/>，语义不变。
    /// </summary>
    public IReadOnlyDictionary<string, string> AllMapImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 求生 / 监管角色的**全身立绘**名字 → 绝对路径（1.0.45；只收文件真的存在的）。
    /// 角色选择优先用它；没有 / 缺失时渲染器回退到 <see cref="SurvivorImages"/> / <see cref="HunterImages"/> 的图标。
    /// </summary>
    public IReadOnlyDictionary<string, string> SurvivorFullImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> HunterFullImages { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>某个阵营某支队伍对应的那份全局禁用桶（找不到返回 null）。</summary>
    public OverlayGlobalBanInfo? GlobalBansFor(int teamIndex, PlayerCamp camp)
        => GlobalBans.FirstOrDefault(item => item.TeamIndex == teamIndex && item.Camp == camp);

    /// <summary>本 BO 的各半场汇总（BpOverview 用；"本 BO" = 当前局号）。</summary>
    public IReadOnlyList<OverlayHalfSummary> CurrentBoHalves
        => AllHalves.Where(item => item.BoNumber == CurrentGame).ToList();

    /// <summary>角色名 → 图片绝对路径（按阵营查；没有图返回 null，**不是**"缺图"占位）。</summary>
    public string? ImageFor(PlayerCamp camp, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var table = camp == PlayerCamp.Sur ? SurvivorImages : HunterImages;
        return table.TryGetValue(name.Trim(), out string? path) ? path : null;
    }

    /// <summary>
    /// 角色名 → **全身立绘**绝对路径（1.0.45；按阵营查；没有 / 文件缺失返回 null，
    /// 调用方回退 <see cref="ImageFor"/> 的图标，**不是**"缺图"占位）。
    /// </summary>
    public string? FullImageFor(PlayerCamp camp, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var table = camp == PlayerCamp.Sur ? SurvivorFullImages : HunterFullImages;
        return table.TryGetValue(name.Trim(), out string? path) ? path : null;
    }

    /// <summary>地图名 → 图片绝对路径（没有图返回 null）。</summary>
    public string? MapImageFor(string? name)
        => string.IsNullOrWhiteSpace(name) ? null : MapImages.TryGetValue(name.Trim(), out string? path) ? path : null;

    /// <summary>
    /// 地图名 → 图片绝对路径（**MapPanel 专用**：池子里所有有图的地图都会命中，不只是被引用的；
    /// 没有图返回 null，渲染器留空、不写“缺图”）。
    /// </summary>
    public string? AllMapImageFor(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : AllMapImages.TryGetValue(name.Trim(), out string? path) ? path : null;

    public string GameProgressText => $"第 {CurrentGame} / {TotalGames} 局";

    public int SurvivorBanCount => SurvivorBans.Count;
    public int SurvivorPickCount => SurvivorPicks.Count;
    public int HunterBanCount => HunterBans.Count;
    public int HunterPickCount => HunterPicks.Count;
}
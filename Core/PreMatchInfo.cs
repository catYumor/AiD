using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace EsportsDirector.Core;

/// <summary>
/// 选手所属阵营。取值与 neo-bpsys-wpf 的 <c>neo_bpsys_wpf.Core.Enums.Camp</c> **同名同序**
/// （<c>Sur</c> = 求生者、<c>Hun</c> = 监管者），所以两边导出的队伍 JSON 可以直接互相导入。
/// </summary>
public enum PlayerCamp
{
    /// <summary>求生者（对应 neo-bpsys 的 <c>Camp.Sur</c>）。</summary>
    Sur,

    /// <summary>监管者（对应 neo-bpsys 的 <c>Camp.Hun</c>）。</summary>
    Hun,
}

/// <summary>
/// 一名参赛选手。
///
/// **与 neo-bpsys-wpf 的字段对应关系**（见 <c>neo-bpsys-wpf.Core\Models\Member</c>）：
/// <list type="table">
///   <item><term><see cref="Name"/></term><description>对应 <c>Member.Name</c>。本程序里它就是「选手 ID」。</description></item>
///   <item><term><see cref="Camp"/></term><description>对应 <c>Member.Camp</c>（同名枚举值 Sur/Hun）。</description></item>
///   <item><term><see cref="ImageUri"/></term><description>对应 <c>Member.ImageUri</c>（本程序暂不使用，保留字段以便原样往返）。</description></item>
///   <item><term><see cref="OnFieldOrder"/></term><description>**本程序扩展**。<c>0</c> = 未上场；求生者 <c>1..4</c> = 上场序号；
///       监管者只会是 <c>1</c>。导出成 neo-bpsys 的 JSON 时写成 <c>IsOnField</c>，导入时若只有 <c>IsOnField</c>
///       就按出现顺序补出 1..4（见 <see cref="PreMatchTeamJson"/>）。</description></item>
/// </list>
/// </summary>
public sealed class PreMatchPlayer : ObservableObject
{
    private string _name = string.Empty;
    private int _onFieldOrder;
    private string? _imageUri;

    /// <summary>选手 ID（= neo-bpsys 的 <c>Member.Name</c>）。空字符串表示这一行还没填。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    /// <summary>别名，让「选手 ID」这个说法在代码里更直观（读写的就是 <see cref="Name"/>）。</summary>
    [JsonIgnore]
    public string Id
    {
        get => Name;
        set => Name = value;
    }

    /// <summary>阵营（对应 neo-bpsys 的 <c>Member.Camp</c>）。</summary>
    public PlayerCamp Camp { get; set; }

    /// <summary>定妆照 Uri（对应 neo-bpsys 的 <c>Member.ImageUri</c>；本程序暂不显示，只为往返不丢字段）。</summary>
    public string? ImageUri
    {
        get => _imageUri;
        set => Set(ref _imageUri, value);
    }

    /// <summary>
    /// 上场序号。<c>0</c> = 未上场；求生者 <c>1..4</c>；监管者只可能是 <c>1</c>。
    /// 求生者的序号按**勾选顺序**发，取消一个之后由 <see cref="PreMatchTeam.RenumberOnField"/> 顺位前移。
    /// </summary>
    public int OnFieldOrder
    {
        get => _onFieldOrder;
        set
        {
            if (Set(ref _onFieldOrder, value)) Raise(nameof(IsOnField));
        }
    }

    /// <summary>
    /// 是否上场。对应 neo-bpsys 的 <c>Member.IsOnField</c>，
    /// 在本程序里就是「<see cref="OnFieldOrder"/> &gt; 0」。
    /// </summary>
    [JsonIgnore]
    public bool IsOnField
    {
        get => OnFieldOrder > 0;
        set => OnFieldOrder = value ? (OnFieldOrder > 0 ? OnFieldOrder : 1) : 0;
    }

    /// <summary>界面上直接绑定的序号文字：上场才显示数字（求生者），未上场留空。</summary>
    [JsonIgnore]
    public string OrderGlyph
    {
        get
        {
            if (Camp != PlayerCamp.Sur || OnFieldOrder <= 0) return string.Empty;
            return OnFieldOrder.ToString(CultureInfo.InvariantCulture);
        }
    }

    public override string ToString() => $"{Camp}:{Name}{(IsOnField ? $"#{OnFieldOrder}" : string.Empty)}";
}

/// <summary>
/// 一支队伍（赛前信息里固定两支：队伍1 / 队伍2，没有主客语义）。
///
/// **与 neo-bpsys-wpf 的字段对应关系**（见 <c>neo-bpsys-wpf.Core\Models\Team</c>、
/// <c>neo-bpsys-wpf.TeamJsonMaker\Team.cs</c>）：
/// <list type="table">
///   <item><term><see cref="Name"/></term><description>对应 <c>Team.Name</c>（TeamJsonMaker 里叫 <c>TeamName</c>，序列化时两个名字都写出、两个名字都能读）。</description></item>
///   <item><term><see cref="Survivors"/></term><description>对应 <c>Team.SurMemberList</c>（<c>ObservableCollection&lt;Member&gt;</c>）。</description></item>
///   <item><term><see cref="Hunters"/></term><description>对应 <c>Team.HunMemberList</c>。</description></item>
///   <item><term><see cref="ImageUri"/></term><description>对应 <c>Team.ImageUri</c>（队标 Uri，本程序暂不使用，保留以便往返）。</description></item>
///   <item><term><see cref="ThemeColor"/></term><description>**本程序扩展**：队伍主题色（<c>#RRGGBB</c>）。neo-bpsys 的队伍模型里没有这个字段。</description></item>
///   <item><term><see cref="Index"/></term><description>**本程序扩展**：<c>0</c> = 队伍1、<c>1</c> = 队伍2（对应 neo-bpsys 的 <c>TeamType.HomeTeam</c> / <c>TeamType.AwayTeam</c>，但本程序不再使用主客语义）。</description></item>
/// </list>
/// </summary>
public sealed class PreMatchTeam : ObservableObject
{
    /// <summary>求生者上场人数上限：**必须恰好 4 名**（第五人格规则）。</summary>
    public const int RequiredSurvivorsOnField = 4;

    /// <summary>监管者上场人数上限：**必须恰好 1 名**。</summary>
    public const int RequiredHuntersOnField = 1;

    private string _name = string.Empty;
    private string _themeColor = DefaultThemeColors[0];
    private string? _imageUri;

    /// <summary>本程序给两支队伍准备的默认主题色（队伍1 蓝、队伍2 红），互不相同。</summary>
    public static readonly string[] DefaultThemeColors = ["#3D8BB5", "#C0504D"];

    public PreMatchTeam() { }

    public PreMatchTeam(int index)
    {
        Index = Math.Clamp(index, 0, 1);
        _themeColor = DefaultThemeColors[Index];
        // 默认就给 4 个求生者空位 + 1 个监管者空位：用户最常做的就是直接填 ID
        for (int i = 0; i < RequiredSurvivorsOnField; i++) Survivors.Add(new PreMatchPlayer { Camp = PlayerCamp.Sur });
        for (int i = 0; i < RequiredHuntersOnField; i++) Hunters.Add(new PreMatchPlayer { Camp = PlayerCamp.Hun });
    }

    /// <summary>
    /// 第几支队伍（对应 neo-bpsys 的 <c>TeamType</c>）：<c>0</c> = 队伍1、<c>1</c> = 队伍2。
    /// **它只是"第几支"，没有主客语义** —— 显示 / 导出顺序就是 <c>Teams[0]</c> 再 <c>Teams[1]</c>。

    /// </summary>
    public int Index { get; set; }

    /// <summary>队名（对应 neo-bpsys 的 <c>Team.Name</c> / <c>TeamJsonMaker.Team.TeamName</c>）。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value ?? string.Empty);
    }

    /// <summary>队标 Uri（对应 neo-bpsys 的 <c>Team.ImageUri</c>）。</summary>
    public string? ImageUri
    {
        get => _imageUri;
        set => Set(ref _imageUri, value);
    }

    /// <summary>
    /// 队伍主题色，形如 <c>#RRGGBB</c>。
    /// **本程序扩展字段**（neo-bpsys 的队伍模型里没有主题色）；
    /// 校验规则要求两支队伍不能是**完全相同**的颜色（近似色不算重复）。
    /// </summary>
    public string ThemeColor
    {
        get => _themeColor;
        set
        {
            if (Set(ref _themeColor, NormalizeHex(value))) Raise(nameof(ThemeBrush));
        }
    }

    /// <summary>主题色的画刷（只给界面用，不参与序列化）。</summary>
    [JsonIgnore]
    public Brush ThemeBrush => PreMatchColor.ToBrush(ThemeColor);

    /// <summary>求生者名单（对应 neo-bpsys 的 <c>Team.SurMemberList</c>）。</summary>
    public ObservableCollection<PreMatchPlayer> Survivors { get; } = new();

    /// <summary>监管者名单（对应 neo-bpsys 的 <c>Team.HunMemberList</c>）。</summary>
    public ObservableCollection<PreMatchPlayer> Hunters { get; } = new();

    /// <summary>已经在场的求生者人数。</summary>
    [JsonIgnore]
    public int SurvivorsOnField => Survivors.Count(p => p.OnFieldOrder > 0);

    /// <summary>已经在场的监管者人数。</summary>
    [JsonIgnore]
    public int HuntersOnField => Hunters.Count(p => p.OnFieldOrder > 0);

    /// <summary>界面上的队伍标题（没填队名时给个占位，纯显示用）。</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? (Index == 0 ? "队伍1" : "队伍2") : Name;

    /// <summary>
    /// 勾选一名选手。求生者按**勾选顺序**发 1..4 的号；已经有 4 名在场时第 5 名勾不上（返回 false）。
    /// 监管者只允许 1 名在场，勾新的会把旧的挤下去（返回 true）。
    /// </summary>
    public bool SetOnField(PreMatchPlayer player, bool onField)
    {
        if (!onField)
        {
            player.OnFieldOrder = 0;
            RenumberOnField(player.Camp);
            return true;
        }

        if (player.OnFieldOrder > 0) return true;   // 已经上场，重复勾选不改变顺序

        if (player.Camp == PlayerCamp.Hun)
        {
            foreach (var other in Hunters)
            {
                if (!ReferenceEquals(other, player)) other.OnFieldOrder = 0;
            }

            player.OnFieldOrder = 1;
            return true;
        }

        if (SurvivorsOnField >= RequiredSurvivorsOnField) return false;

        player.OnFieldOrder = SurvivorsOnField + 1;
        RenumberOnField(PlayerCamp.Sur);
        return true;
    }

    /// <summary>
    /// 把某个阵营的上场序号**按勾选顺序重排成连续的 1..N**（去掉中间的空号）。
    /// 这就是"取消 2 号之后，原 3 号变 2 号、原 4 号变 3 号"这条硬性要求的实现。
    /// </summary>
    public void RenumberOnField(PlayerCamp camp)
    {
        var list = camp == PlayerCamp.Sur ? Survivors : Hunters;
        int order = 0;
        foreach (var player in list)
        {
            if (player.OnFieldOrder <= 0) continue;
            order++;
            if (player.OnFieldOrder != order) player.OnFieldOrder = order;
        }
    }

    /// <summary>
    /// 除了"人数是否够"以外的**单队**硬性问题：队名、主题色、阵营内 ID 重复（求生 / 监管分开判）。
    /// 跨队问题（队名重复、主题色重复）由 <see cref="PreMatchInfo.Validate"/> 负责。
    /// </summary>
    public List<string> ValidateTeamOnly()
    {
        var errors = new List<string>();
        string label = Index == 0 ? "队伍1" : "队伍2";

        if (string.IsNullOrWhiteSpace(Name)) errors.Add($"{label}队名不能为空");

        if (!PreMatchColor.TryParse(ThemeColor, out _)) errors.Add($"{label}主题色「{ThemeColor}」不是合法的 #RRGGBB");

        // 重名规则（用户 2026-10-28 确认）：**只在同一阵营内**不允许重复。
        // 同一支队伍的求生者与监管者之间**可以同名** —— 同名不同阵营在比赛里是两个不同的选手，
        // 之前把两边 ID 混在一起判重，会把这种正常名单误判成"重复"。
        // 空 ID 视为"未填写"，不参与判重（用户原话：空 ID 视为未填写）。
        AddDuplicateErrors(errors, label, "求生者", Survivors);
        AddDuplicateErrors(errors, label, "监管者", Hunters);

        return errors;
    }

    /// <summary>
    /// 一个阵营内的 ID 判重（比较时去首尾空白 + 忽略大小写；空 ID 视为未填写，不参与）。
    /// 阵营之间**刻意不跨着比**：同队的求生者与监管者允许同名（2.1.5 起）。
    /// </summary>
    private static void AddDuplicateErrors(
        List<string> errors, string label, string campLabel, IEnumerable<PreMatchPlayer> players)
    {
        var ids = players
            .Select(p => p.Name.Trim())
            .Where(id => id.Length > 0)
            .ToList();

        foreach (var duplicate in ids.GroupBy(id => id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"{label}{campLabel} ID「{duplicate.Key}」重复（{duplicate.Count()} 次）");
    }

    /// <summary>
    /// **只校验名单本身**（不要求已经勾好上场）：队名、主题色、队内 ID 重复，
    /// 外加"至少 4 名求生者 / 至少 1 名监管者、每一行都要填 ID"。
    ///
    /// <para>为什么需要它：1.0.0 起「首发」从赛前信息搬到赛程信息的「当前上场」（本段先不显示勾选），
    /// 赛前信息的「确认」只看**名单填完且合规**；旧 <see cref="Validate"/>
    /// （要求恰好 4 名 / 1 名上场）仍保留给模型自检与工程文件往返使用。</para>
    /// </summary>
    public List<string> ValidateRosterOnly()
    {
        var errors = new List<string>();
        string label = Index == 0 ? "队伍1" : "队伍2";

        if (Survivors.Count < RequiredSurvivorsOnField)
            errors.Add($"{label}求生者只有 {Survivors.Count} 名（至少 {RequiredSurvivorsOnField} 名）");
        if (Hunters.Count < RequiredHuntersOnField)
            errors.Add($"{label}监管者只有 {Hunters.Count} 名（至少 {RequiredHuntersOnField} 名）");

        for (int i = 0; i < Survivors.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Survivors[i].Name))
                errors.Add($"{label}第 {i + 1} 名求生者还没填 ID");
        }

        for (int i = 0; i < Hunters.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Hunters[i].Name))
                errors.Add($"{label}第 {i + 1} 名监管者还没填 ID");
        }

        errors.AddRange(ValidateTeamOnly());
        return errors;
    }

    /// <summary>
    /// **求生者 + 监管者的全部选手**（界面、校验、Excel 导出共用）。
    ///
    /// <para>1.0.0 第二段起，「当前上场」不再从赛前信息里补默认值（旧的
    /// <c>EnsureOnFieldDefaults</c> 已删除）：首发按半场记录在
    /// <see cref="MatchHalfRecord"/> 上（4 名求生 + 1 名监管，用稳定选手 ID），
    /// 赛前信息只负责名单本身。<see cref="PreMatchPlayer.OnFieldOrder"/> 保留下来只为
    /// neo-bpsys 的 JSON 字段往返（<c>IsOnField</c>），赛程不再读它。</para>
    /// </summary>
    public IEnumerable<PreMatchPlayer> AllPlayers()
    {
        foreach (var player in Survivors) yield return player;
        foreach (var player in Hunters) yield return player;
    }

    /// <summary>按上场序号排序的求生者（序号 0 的排在最后）。</summary>
    public IEnumerable<PreMatchPlayer> SurvivorsInFieldOrder()
        => Survivors.Where(p => p.OnFieldOrder > 0).OrderBy(p => p.OnFieldOrder);

    /// <summary>清空名单并留出默认空位（读取一对新队时用）。</summary>
    public void ResetRoster()
    {
        Survivors.Clear();
        Hunters.Clear();
        for (int i = 0; i < RequiredSurvivorsOnField; i++) Survivors.Add(new PreMatchPlayer { Camp = PlayerCamp.Sur });
        for (int i = 0; i < RequiredHuntersOnField; i++) Hunters.Add(new PreMatchPlayer { Camp = PlayerCamp.Hun });
    }

    /// <summary>
    /// 把前 <paramref name="count"/> 名求生者标为上场（序号 1..count）。
    /// **只给自检 / 反序列化用**：它不检查人数上限，好让"超过 4 名"这种非法数据也能被造出来验证校验逻辑。
    /// </summary>
    public void SetSurvivorOnFieldForTest(int count)
    {
        for (int i = 0; i < Survivors.Count; i++)
            Survivors[i].OnFieldOrder = i < count ? i + 1 : 0;
    }

    /// <summary>把前 <paramref name="count"/> 名监管者标为上场（序号 1..count）。**只给自检用**，同样不做上限检查。</summary>
    public void SetHunterOnFieldForTest(int count)
    {
        for (int i = 0; i < Hunters.Count; i++)
            Hunters[i].OnFieldOrder = i < count ? i + 1 : 0;
    }

    /// <summary>把 <c>#RGB</c>/<c>#RRGGBB</c>/<c>RRGGBB</c> 统一成 <c>#RRGGBB</c>（大写）；解析不了就沿用默认色。</summary>
    private static string NormalizeHex(string? value)
        => PreMatchColor.TryParse(value, out var color)
            ? PreMatchColor.ToHex(color)
            : DefaultThemeColors[0];
}

/// <summary>
/// 赛前信息：**固定 2 支队伍**（不是可增删的集合）+ **BO 数**（BO1 / BO3 / BO5），外加校验规则。
/// 这是本程序里唯一持有赛前数据的对象，界面只订阅它，工程文件存取也只走它。
/// **BO 数也放在这里（见 <see cref="BestOf"/>）**：它是给其它组件读的**单一来源** ——
/// 界面上的三个 BO 按钮只是往这里写值，别的组件要读赛制就读 <c>_project.PreMatch.BestOf</c>，
/// 不要去读界面控件的状态（控件上没有第二份状态）。
///
/// <para>**不记录主场**（用户 2026-10-20 确认彻底移除）：没有 <c>HomeIndex</c>、没有「主场」按钮，
/// 也没有哪一支是主队的语义；所有地方一律按 <see cref="Teams"/> 的顺序读
/// <see cref="Team1"/> / <see cref="Team2"/>。工程文件里老的 <c>homeIndex</c> 键读入时忽略。</para>
/// </summary>
public sealed class PreMatchInfo : ObservableObject
{
    public PreMatchInfo()
    {
        Teams = [new PreMatchTeam(0), new PreMatchTeam(1)];
    }

    /// <summary>
    /// 固定两支：<c>Teams[0]</c> = 队伍1（第一张卡片）、<c>Teams[1]</c> = 队伍2（第二张卡片）。
    /// **没有主客语义**，顺序就是显示 / 导出顺序。
    /// </summary>
    public ObservableCollection<PreMatchTeam> Teams { get; }

    /// <summary>队伍1（= <c>Teams[0]</c>）。**只是顺序说法，不是主队**。</summary>
    public PreMatchTeam Team1 => Teams[0];

    /// <summary>队伍2（= <c>Teams[1]</c>；数据异常时退回 <c>Teams[0]</c>，不抛异常）。</summary>
    public PreMatchTeam Team2 => Teams.Count > 1 ? Teams[1] : Teams[0];

    // ---------------------------------------------------------------- BO 数（赛制）

    /// <summary>合法的 BO 数：只有 1 / 3 / 5 三种（BO1 / BO3 / BO5）。界面按钮也照这个数组生成。</summary>
    public static readonly int[] LegalBestOfValues = [1, 3, 5];

    /// <summary>BO 数的默认值。**老工程文件里没有这个字段时用的就是它**（见 DirectorProject 的 preMatch DTO）。</summary>
    public const int DefaultBestOf = 3;

    private int _bestOf = DefaultBestOf;

    /// <summary>
    /// BO 数（赛制）：<c>1</c> = BO1、<c>3</c> = BO3、<c>5</c> = BO5，默认 <c>3</c>。
    ///
    /// **这是给其它组件读的单一来源**：界面上的 BO1/BO3/BO5 三个按钮只是往这里写值，
    /// 其它组件（顶栏、将来的 BP / 赛程逻辑、Excel / 诊断包导出…）一律读
    /// <c>_project.PreMatch.BestOf</c>，不要自己去读界面控件 —— 状态只在这一处。
    /// 赋值会走基类的 <see cref="ObservableObject.Set"/>，所以订阅
    /// <see cref="ObservableObject.PropertyChanged"/>（属性名 <c>BestOf</c> / <c>BestOfText</c>）就能收到变化。
    ///
    /// **非法值的处理策略：夹到最近的合法值**（<c>0</c>/<c>1</c> → <c>1</c>；<c>2</c> → <c>3</c>；
    /// <c>4</c> → <c>5</c>；<c>≥5</c> → <c>5</c>，也就是正好居中时向大取）。
    /// 这样这个属性**永远不会**处于非法状态：手改工程文件写进来的 <c>0</c> / <c>2</c> / <c>7</c>
    /// 会在读工程时被收敛成 <c>1</c> / <c>3</c> / <c>5</c>，调用方不需要自己防。
    /// 赋一个与当前值相同的合法值时不会重复发通知。
    /// </summary>
    public int BestOf
    {
        get => _bestOf;
        set
        {
            if (Set(ref _bestOf, ClampBestOf(value))) Raise(nameof(BestOfText));
        }
    }

    /// <summary>便于阅读的派生属性：<c>BO1</c> / <c>BO3</c> / <c>BO5</c>（界面按钮文字与状态栏文案用它）。</summary>
    [JsonIgnore]
    public string BestOfText => $"BO{BestOf}";

    /// <summary>把任意整数夹到最近的合法 BO 数（居中时向大取：2 → 3、4 → 5）。</summary>
    private static int ClampBestOf(int value) => value <= 1 ? 1 : value <= 3 ? 3 : 5;

    // ---------------------------------------------------------------- 地图选图方（1.0.65）

    private int _mapPickTeamIndex;

    /// <summary>
    /// **地图选图方**（1.0.65，用户要求）：<c>0</c> = 队伍1、<c>1</c> = 队伍2，默认 <c>0</c>（队伍1）。
    ///
    /// <para>这是"谁选图"的**唯一来源**，而且**互斥**（只能是一支队伍；界面上是赛前信息里的两个单选按钮）。
    /// ban 图队伍 = 选图队伍的对方（<see cref="MapBpOwnership.Opponent"/>），不单独存、也不单独选 ——
    /// 规则里每个 BO 的 <see cref="MatchStepAction.PickMap"/> 步骤只是它的投影
    /// （切换时由 <see cref="MatchRuleSet.ApplyMapPickTeam"/> 同步过去）。</para>
    ///
    /// <para>值会被夹到 0 / 1：手改工程文件写进来 7 或 -1 也只可能是这两支队伍之一。
    /// 老工程文件里没有这个键时读成 <c>0</c>（见 <c>DirectorProject</c> 的 preMatch DTO）。</para>
    /// </summary>
    public int MapPickTeamIndex
    {
        get => _mapPickTeamIndex;
        set
        {
            if (Set(ref _mapPickTeamIndex, Math.Clamp(value, 0, 1))) Raise(nameof(MapPickActor));
        }
    }

    /// <summary>地图选图方（<see cref="MatchActor.Home"/> = 队伍1 / <see cref="MatchActor.Away"/> = 队伍2）。</summary>
    [JsonIgnore]
    public MatchActor MapPickActor => MapBpOwnership.ActorForTeamIndex(MapPickTeamIndex);

    // ---------------------------------------------------------------- 每个 BO 的赛前设置（3.3）
    private const int BoSettingCount = 6;
    private readonly int[] _mapPickTeamByBo = [-1, -1, -1, -1, -1, -1];
    private readonly int[] _survivorTeamByBo = [-1, -1, -1, -1, -1, -1];

    private static int BoSlot(int boNumber) => Math.Clamp(boNumber, 1, BoSettingCount) - 1;

    /// <summary>某个 BO 的地图选图方；-1 = 跟随全局默认。</summary>
    public int MapPickTeamForBo(int boNumber)
    {
        int value = _mapPickTeamByBo[BoSlot(boNumber)];
        return value >= 0 ? value : MapPickTeamIndex;
    }

    public void SetMapPickTeamForBo(int boNumber, int teamIndex)
    {
        int slot = BoSlot(boNumber);
        _mapPickTeamByBo[slot] = Math.Clamp(teamIndex, 0, 1);
        Raise(nameof(MapPickTeamForBo));
    }

    /// <summary>某个 BO 的上半场哪支队打求生；对方自动打监管。</summary>
    public int SurvivorTeamForBo(int boNumber)
    {
        int value = _survivorTeamByBo[BoSlot(boNumber)];
        return value >= 0 ? value : (boNumber % 2 == 1 ? 0 : 1);
    }

    public void SetSurvivorTeamForBo(int boNumber, int teamIndex)
    {
        int slot = BoSlot(boNumber);
        _survivorTeamByBo[slot] = Math.Clamp(teamIndex, 0, 1);
        Raise(nameof(SurvivorTeamForBo));
    }

    internal void CopyBoSettingsFrom(PreMatchInfo other)
    {
        Array.Copy(other._mapPickTeamByBo, _mapPickTeamByBo, _mapPickTeamByBo.Length);
        Array.Copy(other._survivorTeamByBo, _survivorTeamByBo, _survivorTeamByBo.Length);
    }

    /// <summary>
    /// 队伍序号 → 界面显示用的队名（0 = 队伍1 / 1 = 队伍2；队名没填时退回「队伍1 / 队伍2」）。
    /// **1.0.73（用户要求）：赛前信息「地图选图方」按钮文案直接写队名，并随队名逐字实时同步**；
    /// 规则编辑里的只读归属行、状态栏文案也走它，所以同一份队名不会在两处对不上。
    /// </summary>
    public string TeamDisplayName(int teamIndex) => teamIndex switch
    {
        0 => Team1.DisplayName,
        1 => Team2.DisplayName,
        _ => string.Empty,
    };

    /// <summary>
    /// 一句话归属（"示例战队 A 选图 / 示例战队 B 禁用"；队名没填时是"队伍1 选图 / 队伍2 禁用"）。
    /// 界面状态栏、截图钩子与自检共用，队名改了这里也跟着变（不是写死的「队伍1 / 队伍2」）。
    /// </summary>
    [JsonIgnore]
    public string MapPickTeamText
    {
        get
        {
            int pickIndex = MapPickActor.TeamIndexOf();
            int banIndex = MapPickActor.Opponent().TeamIndexOf();
            if (pickIndex < 0 || banIndex < 0) return string.Empty;
            return $"{TeamDisplayName(pickIndex)} 选图 / {TeamDisplayName(banIndex)} 禁用";
        }
    }

    /// <summary>
    /// 校验全部规则，返回**可读的中文原因**（空列表 = 全部通过）。
    ///
    /// 规则（用户明确要求）：
    /// <list type="number">
    ///   <item>求生者上场必须恰好 4 名；</item>
    ///   <item>监管者上场必须恰好 1 名；</item>
    ///   <item>两个队名都不为空且不重复；</item>
    ///   <item>两支队伍的主题色不能**完全相同**（近似色不算重复）；</item>
    ///   <item>选手 ID 在**同一阵营内**不重复（同队的求生者与监管者允许同名；空 ID 视为未填写）。</item>
    /// </list>
    /// **注意：校验只返回文字，绝不抛异常** —— 界面直接把它写进状态栏。
    /// </summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        foreach (var team in Teams)
        {
            string label = team.Index == 0 ? "队伍1" : "队伍2";

            int sur = team.SurvivorsOnField;
            if (sur != PreMatchTeam.RequiredSurvivorsOnField)
                errors.Add($"{label}求生者上场 {sur} 名，必须恰好 {PreMatchTeam.RequiredSurvivorsOnField} 名");

            int hun = team.HuntersOnField;
            if (hun != PreMatchTeam.RequiredHuntersOnField)
                errors.Add($"{label}监管者上场 {hun} 名，必须恰好 {PreMatchTeam.RequiredHuntersOnField} 名");

            errors.AddRange(team.ValidateTeamOnly());
        }

        if (Teams.Count > 1)
        {
            string first = Team1.Name.Trim();
            string second = Team2.Name.Trim();
            if (first.Length > 0 && second.Length > 0 && string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
                errors.Add($"两队队名重复：「{first}」");

            // 主题色：**精确相同**才算重复（用户确认；近似色不算）
            if (PreMatchColor.TryParse(Team1.ThemeColor, out var firstColor)
                && PreMatchColor.TryParse(Team2.ThemeColor, out var secondColor)
                && firstColor == secondColor)
            {
                errors.Add($"两队主题色相同（{PreMatchColor.ToHex(firstColor)}），请改用不同的颜色");
            }
        }

        return errors;
    }

    /// <summary>是否通过全部规则。</summary>
    public bool IsValid => Validate().Count == 0;

    /// <summary>
    /// **赛前信息「确认」按钮的合规判定（1.0.0 起）**：只看名单与两队信息，不看"首发"。
    ///
    /// <list type="bullet">
    ///   <item>两队队名都不为空、不重复；</item>
    ///   <item>主题色合法且两队不完全相同；</item>
    ///   <item>每队至少 4 名求生者、至少 1 名监管者，且**每一行都填了 ID**；</item>
    ///   <item>选手 ID 在**同一阵营内**不重复（同队的求生者与监管者允许同名；空 ID 已经按"没填"报错）。</item>
    /// </list>
    /// 返回可读中文原因（空列表 = 全部通过）。**不抛异常。**
    /// </summary>
    public List<string> ValidateRoster()
    {
        var errors = new List<string>();

        foreach (var team in Teams) errors.AddRange(team.ValidateRosterOnly());

        if (Teams.Count > 1)
        {
            string first = Team1.Name.Trim();
            string second = Team2.Name.Trim();
            if (first.Length > 0 && second.Length > 0 && string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
                errors.Add($"两队队名重复：「{first}」");

            if (PreMatchColor.TryParse(Team1.ThemeColor, out var firstColor)
                && PreMatchColor.TryParse(Team2.ThemeColor, out var secondColor)
                && firstColor == secondColor)
            {
                errors.Add($"两队主题色相同（{PreMatchColor.ToHex(firstColor)}），请改用不同的颜色");
            }
        }

        return errors;
    }

    /// <summary>赛前信息是否已经"填完且合规"（= 界面「确认」按钮可点）。</summary>
    [JsonIgnore]
    public bool IsRosterValid => ValidateRoster().Count == 0;

    /// <summary>
    /// 一句话摘要（界面标题栏 / 状态栏用）。
    /// **不再有「按名单补齐首发」**：首发是每个半场自己的
    /// <see cref="MatchHalfRecord"/> 上的「当前上场」选择（4 求生 + 1 监管，稳定选手 ID）。
    /// </summary>
    public string Describe()
        => $"{Team1.DisplayName} vs {Team2.DisplayName} · 求生者 {Team1.SurvivorsOnField}/{Team2.SurvivorsOnField} · 监管者 {Team1.HuntersOnField}/{Team2.HuntersOnField}";

    /// <summary>拷一份（读取工程 / 导入 Excel 前的暂存用）。**连 BO 数一起拷**（见 <see cref="CopyFrom"/> 的说明）。</summary>
    public PreMatchInfo Clone()
    {
        var copy = new PreMatchInfo();
        copy.CopyFrom(this);
        copy.MapPickTeamIndex = MapPickTeamIndex;   // 1.0.65：选图方也是工程级设置，"克隆"必须连它一起拷
        copy.CopyBoSettingsFrom(this);
        copy.BestOf = BestOf;         // CopyFrom 刻意不碰 BO 数（见那里的原因），"克隆"要连它一起拷，否则赛制会悄悄退回默认值
        return copy;
    }

    /// <summary>
    /// 把另一份赛前信息的**队伍内容**拷进本对象（保持 <see cref="Teams"/> 实例不变，便于绑定）。
    ///
    /// ⚠️ **刻意不拷 <see cref="BestOf"/>（BO 数）**：界面上的调用方只有 Excel 导入
    /// （<c>MainWindow.ImportPreMatchFromFile</c>；<see cref="Clone"/> 也用它，但 Clone 会自己把 BO 数补上），
    /// 而 Excel 模板里根本没有赛制信息 —— 要是连它一起拷，用户选好的 BO5 会被一次导入动作悄悄改掉。
    /// 赛制属于"工程级设置"，不是队伍名单的一部分，所以导入只换队名与 ID。
    /// **1.0.65 起「地图选图方」（<see cref="MapPickTeamIndex"/>）同理不拷**：它也是工程级设置，
    /// Excel 模板里没有这个东西，导入不该悄悄改掉用户选好的选图方（要拷请用 <see cref="Clone"/>）。
    /// </summary>
    public void CopyFrom(PreMatchInfo other)
    {
        for (int i = 0; i < Teams.Count && i < other.Teams.Count; i++)
        {
            var target = Teams[i];
            var source = other.Teams[i];
            target.Name = source.Name;
            target.ImageUri = source.ImageUri;
            target.ThemeColor = source.ThemeColor;

            target.Survivors.Clear();
            foreach (var player in source.Survivors)
                target.Survivors.Add(new PreMatchPlayer { Name = player.Name, Camp = PlayerCamp.Sur, ImageUri = player.ImageUri, OnFieldOrder = player.OnFieldOrder });

            target.Hunters.Clear();
            foreach (var player in source.Hunters)
                target.Hunters.Add(new PreMatchPlayer { Name = player.Name, Camp = PlayerCamp.Hun, ImageUri = player.ImageUri, OnFieldOrder = player.OnFieldOrder });
        }

        Raise(nameof(Teams));
        CopyBoSettingsFrom(other);
        Raise(nameof(MapPickTeamForBo));
        Raise(nameof(SurvivorTeamForBo));
    }

    // ---------------------------------------------------------------- 摸金模式：一键清空赛前信息（2026-11-01）

    /// <summary>
    /// **把赛前信息恢复成"刚新建工程"的空状态**（摸金模式进入 / 退出时用）：
    /// <list type="bullet">
    ///   <item>两队 <see cref="PreMatchTeam.Name"/> / <see cref="PreMatchTeam.ImageUri"/> 清空；</item>
    ///   <item>两队 <see cref="PreMatchTeam.ThemeColor"/> 恢复各自的
    ///         <see cref="PreMatchTeam.DefaultThemeColors"/>（队伍1 蓝 / 队伍2 红）；</item>
    ///   <item>两队名单恢复默认空位：求生者 4 个、监管者 1 个（<see cref="PreMatchTeam.ResetRoster"/>，
    ///         Camp 正确、没有任何上场序号）；</item>
    ///   <item><see cref="BestOf"/> 回 <see cref="DefaultBestOf"/>、<see cref="MapPickTeamIndex"/> 回 0（队伍1）。</item>
    /// </list>
    /// <para>**刻意不碰**规则（<see cref="DirectorProject.Rules"/>）、池子（<see cref="DirectorProject.Pools"/>）
    /// 与 overlay 配置 —— 那三份是独立文件 / 独立段，清赛前信息不该顺手动它们。</para>
    /// </summary>
    public void ResetToEmpty()
    {
        for (int i = 0; i < Teams.Count; i++)
        {
            PreMatchTeam team = Teams[i];
            team.Name = string.Empty;
            team.ImageUri = null;
            team.ThemeColor = PreMatchTeam.DefaultThemeColors[
                Math.Clamp(team.Index, 0, PreMatchTeam.DefaultThemeColors.Length - 1)];
            team.ResetRoster();   // 求生 4 空位 + 监管 1 空位（Camp 正确）
        }

        BestOf = DefaultBestOf;
        MapPickTeamIndex = 0;
        Array.Fill(_mapPickTeamByBo, -1);
        Array.Fill(_survivorTeamByBo, -1);

        // 逐个属性 Raise：界面 / 状态栏 / 快照都按这些名字刷新（子对象的 Name / ThemeColor 由它们自己 Raise）。
        Raise(nameof(Teams));
        Raise(nameof(Team1));
        Raise(nameof(Team2));
        Raise(nameof(BestOfText));
        Raise(nameof(MapPickActor));
        Raise(nameof(MapPickTeamText));
        Raise(nameof(IsValid));
        Raise(nameof(IsRosterValid));
    }
}

/// <summary>
/// 颜色小工具：<c>#RRGGBB</c> ↔ <see cref="Color"/> ↔ HSV。
/// 色板对话框（<see cref="UI.ColorPickerDialog"/>）与队伍主题色校验都走这里，避免两处各写一套解析。
/// </summary>
public static class PreMatchColor
{
    /// <summary>解析 <c>#RGB</c> / <c>#RRGGBB</c> / <c>RRGGBB</c>；失败返回 false（不抛异常）。</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = Colors.Black;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string value = text.Trim().TrimStart('#');
        if (value.Length == 3)
            value = string.Concat(value.Select(c => new string(c, 2)));

        if (value.Length != 6) return false;
        if (!byte.TryParse(value.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)) return false;
        if (!byte.TryParse(value.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)) return false;
        if (!byte.TryParse(value.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return false;

        color = Color.FromRgb(r, g, b);
        return true;
    }

    /// <summary>格式化成 <c>#RRGGBB</c>（大写）。</summary>
    public static string ToHex(Color color)
        => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static SolidColorBrush ToBrush(string? hex)
        => new(TryParse(hex, out var color) ? color : Colors.Black);

    /// <summary>RGB → HSV（H 0..360，S/V 0..1）。</summary>
    public static (double H, double S, double V) ToHsv(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double hue;
        if (delta <= double.Epsilon) hue = 0;
        else if (max == r) hue = 60 * (((g - b) / delta) % 6);
        else if (max == g) hue = 60 * (((b - r) / delta) + 2);
        else hue = 60 * (((r - g) / delta) + 4);

        if (hue < 0) hue += 360;
        double saturation = max <= double.Epsilon ? 0 : delta / max;
        return (hue, saturation, max);
    }

    /// <summary>HSV → RGB（输入会被夹到合法区间）。</summary>
    public static Color FromHsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);

        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60 % 2) - 1));
        double m = value - c;

        (double r, double g, double b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }
}

/// <summary>
/// 队伍 JSON 的读写：**与 neo-bpsys-wpf 的 TeamJsonMaker 插件格式兼容**。
///
/// 兼容点（对齐 <c>neo-bpsys-wpf.TeamJsonMaker\Team.cs</c> 的序列化结果）：
/// <code>
/// {
///   "TeamName": "队伍一",            // 同时接受 neo-bpsys.Core 的 "Name"
///   "ImageUri": "",
///   "SurMemberList": [ { "Name": "ID1", "Camp": "Sur", "ImageUri": null } ],
///   "HunMemberList": [ { "Name": "ID5", "Camp": "Hun", "ImageUri": null } ]
/// }
/// </code>
/// 差异点（进来时容错、出去时不写）：
/// - 本程序额外有「上场情况」「上场序号」与「主题色」三个概念。写 JSON 时上场情况以 <c>IsOnField</c>、
///   精确序号以 <c>OnFieldOrder</c> 写在每个成员上（<c>IsOnField</c> 与 neo-bpsys 的 <c>Member.IsOnField</c> 同名同义），
///   主题色写在 <c>ThemeColor</c>；
/// - 读 JSON 时：有 <c>OnFieldOrder</c> 就照用；只有 <c>IsOnField</c> 就按出现顺序补 1..4；
///   两个字段都没有（纯 neo-bpsys 的队伍文件）时全部视为未上场 —— 因为那种文件本来就不含上场信息。
/// </summary>
public static class PreMatchTeamJson
{
    /// <summary>序列化成 neo-bpsys 兼容 JSON（两名成员列表都用 neo-bpsys 的字段名）。</summary>
    public static string Serialize(PreMatchTeam team, bool indented = true)
    {
        var dto = new TeamJsonDto
        {
            TeamName = team.Name,
            Name = team.Name,
            ImageUri = team.ImageUri ?? string.Empty,
            ThemeColor = team.ThemeColor,
            SurMemberList = team.Survivors.Select(ToMemberDto).ToList(),
            HunMemberList = team.Hunters.Select(ToMemberDto).ToList(),
        };

        return JsonSerializer.Serialize(dto, indented ? Indented : Compact);
    }

    /// <summary>从 JSON 反序列化一支队伍；解析不了时返回 null（不抛异常）。</summary>
    public static PreMatchTeam? Deserialize(string json, int index = 0)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        TeamJsonDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<TeamJsonDto>(json, Compact);
        }
        catch (JsonException)
        {
            return null;
        }

        if (dto == null) return null;

        var team = new PreMatchTeam(index)
        {
            Name = dto.TeamName ?? dto.Name ?? string.Empty,
            ImageUri = string.IsNullOrWhiteSpace(dto.ImageUri) || dto.ImageUri == "null" ? null : dto.ImageUri,
            ThemeColor = string.IsNullOrWhiteSpace(dto.ThemeColor) ? PreMatchTeam.DefaultThemeColors[index] : dto.ThemeColor,
        };

        team.Survivors.Clear();
        foreach (var member in dto.SurMemberList ?? []) team.Survivors.Add(FromMemberDto(member, PlayerCamp.Sur));

        team.Hunters.Clear();
        foreach (var member in dto.HunMemberList ?? []) team.Hunters.Add(FromMemberDto(member, PlayerCamp.Hun));

        // 精确的序号（本程序自己写出的 OnFieldOrder）优先保留；只有 neo-bpsys 的 IsOnField 时，
        // 退化成"按出现顺序补 1..N"（这正是 neo-bpsys 自己的语义：它在 MemberOnField 里按空位顺序填）。
        bool hasExplicitOrder = (dto.SurMemberList ?? []).Any(m => m.OnFieldOrder.HasValue)
                                || (dto.HunMemberList ?? []).Any(m => m.OnFieldOrder.HasValue);

        if (hasExplicitOrder)
        {
            foreach (var player in team.Survivors) player.OnFieldOrder = Math.Max(0, player.OnFieldOrder);
            foreach (var player in team.Hunters) player.OnFieldOrder = Math.Max(0, player.OnFieldOrder);
        }
        else
        {
            team.RenumberOnField(PlayerCamp.Sur);
            team.RenumberOnField(PlayerCamp.Hun);
        }

        return team;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    private static MemberJsonDto ToMemberDto(PreMatchPlayer player) => new()
    {
        Name = player.Name,
        Camp = player.Camp.ToString(),
        ImageUri = player.ImageUri,
        IsOnField = player.IsOnField,
        OnFieldOrder = player.OnFieldOrder,
    };

    private static PreMatchPlayer FromMemberDto(MemberJsonDto member, PlayerCamp defaultCamp)
    {
        // Camp 缺失（或写的是别的值）时以"它在哪个列表里"为准 —— 列表本身已经表达了阵营
        var camp = Enum.TryParse<PlayerCamp>(member.Camp, ignoreCase: true, out var parsed) ? parsed : defaultCamp;
        return new PreMatchPlayer
        {
            Name = member.Name ?? string.Empty,
            Camp = camp,
            ImageUri = member.ImageUri,
            OnFieldOrder = member.OnFieldOrder ?? (member.IsOnField ? 1 : 0),
        };
    }

    // 字段名与 neo-bpsys 保持一致；TeamName 与 Name 都写，读的时候任一存在即可。
    private sealed class TeamJsonDto
    {
        [JsonPropertyName("TeamName")] public string? TeamName { get; set; }
        [JsonPropertyName("Name")] public string? Name { get; set; }
        [JsonPropertyName("ImageUri")] public string? ImageUri { get; set; }
        [JsonPropertyName("ThemeColor")] public string? ThemeColor { get; set; }
        [JsonPropertyName("SurMemberList")] public List<MemberJsonDto>? SurMemberList { get; set; }
        [JsonPropertyName("HunMemberList")] public List<MemberJsonDto>? HunMemberList { get; set; }
    }

    private sealed class MemberJsonDto
    {
        [JsonPropertyName("Name")] public string? Name { get; set; }
        [JsonPropertyName("Camp")] public string? Camp { get; set; }
        [JsonPropertyName("ImageUri")] public string? ImageUri { get; set; }
        [JsonPropertyName("IsOnField")] public bool IsOnField { get; set; }

        /// <summary>本程序的扩展字段：精确的上场序号（null = 没有这个字段）。</summary>
        [JsonPropertyName("OnFieldOrder")] public int? OnFieldOrder { get; set; }
    }
}

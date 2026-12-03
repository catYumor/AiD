using System.Text.Json;

namespace EsportsDirector.Core;

/// <summary>
/// overlay 的**直播阶段**（用户 2026-10-23 追加需求：overlay 随赛程进度自动变化）。
///
/// <para>来源是**只读投影**：由 <see cref="OverlaySnapshot"/> 从赛程 / 规则 / 系列比分算出来写进
/// <see cref="OverlaySnapshotData.Phase"/>；判定函数在 <see cref="OverlayPhaseRules"/>（纯函数，可单测）。</para>
///
/// <list type="bullet">
///   <item><see cref="Idle"/> 无赛程：没有队伍 / 没有任何赛程记录（或系列还没开始）；</item>
///   <item><see cref="BanPick"/> BP 阶段：当前半场还有没填完的选择（ban / pick / 角色分配 / 天赋 / 得分）；</item>
///   <item><see cref="InMatch"/> 比赛中：当前半场已录完、但这个 BO 还没打完（展示比分）；</item>
///   <item><see cref="Intermission"/> 局间：一个 BO 打完、下一 BO 还没开始；</item>
///   <item><see cref="Result"/> 结束：系列已决出胜者 / 已结束。</item>
/// </list>
/// </summary>
public enum OverlayPhase
{
    /// <summary>无赛程（没有队伍 / 没有记录）。</summary>
    Idle,

    /// <summary>BP 阶段（当前半场还有没填完的选择）。</summary>
    BanPick,

    /// <summary>比赛中（当前半场录完、BO 未结束，展示比分）。</summary>
    InMatch,

    /// <summary>局间（BO 之间 / 等加赛）。</summary>
    Intermission,

    /// <summary>结束（系列已决出 / 已结束）。</summary>
    Result,
}

/// <summary>
/// 阶段的中文名 / 持久化名（**界面与 JSON 共用一处**，不要在别处再抄一遍）。
/// </summary>
public static class OverlayPhaseLabels
{
    /// <summary>写进 project.json 的名字 = 枚举名的 camelCase（与图层种类同一套写法）。</summary>
    public static string JsonName(this OverlayPhase phase)
        => JsonNamingPolicy.CamelCase.ConvertName(phase.ToString());

    /// <summary>界面 / 日志显示的中文名（用户定的五个词，不加装饰符号）。</summary>
    public static string Label(this OverlayPhase phase) => phase switch
    {
        OverlayPhase.Idle => "无赛程",
        OverlayPhase.BanPick => "BP阶段",
        OverlayPhase.InMatch => "比赛中",
        OverlayPhase.Intermission => "局间",
        OverlayPhase.Result => "结束",
        _ => phase.ToString(),
    };


    /// <summary>五个阶段的固定顺序（下拉 / 自检用）。</summary>
    public static IReadOnlyList<OverlayPhase> All { get; } = new[]
    {
        OverlayPhase.Idle,
        OverlayPhase.BanPick,
        OverlayPhase.InMatch,
        OverlayPhase.Intermission,
        OverlayPhase.Result,
    };

    /// <summary>解析 JSON 里的阶段名（大小写不敏感；未知值 / 空值返回 false，**不抛异常**）。</summary>
    public static bool TryParse(string? text, out OverlayPhase phase)
    {
        phase = OverlayPhase.Idle;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Enum.TryParse(text, ignoreCase: true, out phase)) return false;
        return Enum.IsDefined(phase);
    }
}

/// <summary>
/// 每个图层**默认**在哪些阶段可见（自动模式）。缺失 / 未知种类返回空集合（= 自动模式下永不显示）。
///
/// <para>映射（用户 2026-10-23 指定）：</para>
/// <list type="bullet">
///   <item><c>BpPanel</c> / <c>BpOverview</c> / <c>MapPanel</c> → <see cref="OverlayPhase.BanPick"/>；</item>
///   <item><c>ScoreGlobal</c> / <c>ScoreSur</c> / <c>ScoreHun</c> → 比赛中 / 局间 / 结束
///         （**BP 阶段都不显示**：实拍 BP 阶段只有 BpPanel 中央底栏里的比分，没有独立比分条；
///         而且默认布局里 ScoreGlobal (160,860,1600,200) 与两条小比分条 (60,700)/(1560,700)
///         正好盖住 BpPanel 的底栏与「当前 ban」行）；</item>
///   <item><c>CutScene</c> → 局间 / 结束（默认仍隐藏，用 Visible 单独控制）；</item>
///   <item><c>CustomImage</c>（自定义装饰层）→ **全部阶段**（它不读赛程数据，用户加它就是常驻装饰）。</item>
/// </list>
/// </summary>
public static class OverlayPhaseDefaults
{
    private static readonly OverlayPhase[] BanPickOnly = [OverlayPhase.BanPick];
    // 1.0.34：BanPick 阶段**三条比分都不显示**（ScoreGlobal / ScoreSur / ScoreHun）——
    // ScoreGlobal (160,860,1600,200) 会盖住新 BpPanel 的底栏（BO 比分 / 地图状态 / 立绘下半截 / 选手 ID），
    // ScoreSur (60,700,300,105) / ScoreHun (1560,700,300,105) 会压住左下 / 右下的「当前 ban」行（y 740–812）；
    // 实拍 BP 阶段只有 BpPanel 中央底栏里的比分，没有独立的比分条。
    // InMatch / Intermission / Result 仍然显示。
    private static readonly OverlayPhase[] GlobalScorePhases =
        [OverlayPhase.InMatch, OverlayPhase.Intermission, OverlayPhase.Result];
    private static readonly OverlayPhase[] CutScenePhases = [OverlayPhase.Intermission, OverlayPhase.Result];
    private static readonly OverlayPhase[] AllPhases = OverlayPhaseLabels.All.ToArray();
    private static readonly OverlayPhase[] None = [];

    /// <summary>某种图层默认的阶段集合（返回**只读**数组，不要往调用方手里塞可变引用）。</summary>
    public static IReadOnlyList<OverlayPhase> For(OverlayLayerKind kind) => kind switch
    {
        OverlayLayerKind.BpPanel => BanPickOnly,
        OverlayLayerKind.BpOverview => BanPickOnly,
        OverlayLayerKind.MapPanel => BanPickOnly,
        OverlayLayerKind.ScoreSur => GlobalScorePhases,
        OverlayLayerKind.ScoreHun => GlobalScorePhases,
        OverlayLayerKind.ScoreGlobal => GlobalScorePhases,
        OverlayLayerKind.CutScene => CutScenePhases,
        // 2.1.6：「即将开始 / 技术暂停中」的显隐由「流与控件控制」驱动，阶段集合给全集，
        // 这样在控件编辑里预览 / 手动阶段切换时不会被阶段过滤掉。
        OverlayLayerKind.OpeningPanel => AllPhases,
        OverlayLayerKind.CustomImage => AllPhases,
        _ => None,
    };

    /// <summary>把一个阶段集合规范化：去重 + 按枚举顺序排序（空 / null → 空数组）。</summary>
    public static OverlayPhase[] Normalize(IEnumerable<OverlayPhase>? phases)
    {
        if (phases == null) return Array.Empty<OverlayPhase>();

        var set = new SortedSet<OverlayPhase>();
        foreach (var phase in phases)
        {
            if (Enum.IsDefined(phase)) set.Add(phase);
        }

        return set.Count == 0 ? Array.Empty<OverlayPhase>() : set.ToArray();
    }
}

/// <summary>
/// 一个半场的**完成度投影**（阶段判定的输入，全部是纯数据）。
/// <para>由 <see cref="OverlaySnapshot"/> 从 <see cref="MatchHalfRecord"/> + 规则算出来；
/// 判定函数只看这份投影，不碰模型，所以能直接造数据单测。</para>
/// </summary>
public readonly record struct OverlayHalfProgress(
    int BoNumber,
    MatchHalf Half,
    bool HasData,
    bool ChoicesComplete,
    bool AssignmentComplete,
    bool TalentsComplete,
    bool ScoreComplete)
{
    /// <summary>BP 那一套选择（ban / pick / 角色分配 / 天赋）是不是都填完了。</summary>
    public bool SelectionsComplete => ChoicesComplete && AssignmentComplete && TalentsComplete;

    /// <summary>这个半场是不是**整份**都录完了（选择 + 小分）。</summary>
    public bool IsComplete => SelectionsComplete && ScoreComplete;

    public string Title => $"第{BoNumber}局{Half.Label()}";

    public override string ToString()
        => $"{Title} 数据={HasData} 选择={ChoicesComplete} 分配={AssignmentComplete} " +
           $"天赋={TalentsComplete} 小分={ScoreComplete}";
}

/// <summary>
/// 阶段判定的输入 = **赛程快照（每个半场的完成度）+ 规则（BO 数）+ 系列分数**。
/// 三者都是只读投影，构造之后不会再变。
/// </summary>
public sealed record OverlayPhaseInput(
    bool HasTeams,
    int BestOf,
    IReadOnlyList<OverlayHalfProgress> Halves,
    SeriesScore Series);

/// <summary>
/// **阶段推导的唯一实现（纯函数）**：输入赛程快照 + 规则 + 系列分数，输出 <see cref="OverlayPhase"/>。
///
/// <para>判定顺序（先命中先返回）：</para>
/// <list type="number">
///   <item>没有队伍 → <see cref="OverlayPhase.Idle"/>；</item>
///   <item>系列已决出 / 已结束（<c>Decided</c> / <c>TiebreakDecided</c> / <c>ManualReview</c>）→ <see cref="OverlayPhase.Result"/>；</item>
///   <item>没有任何半场记录（系列未开始）→ <see cref="OverlayPhase.Idle"/>；</item>
///   <item>当前半场（= **最后一个有数据的半场**）还有没填完的选择 / 小分 → <see cref="OverlayPhase.BanPick"/>；</item>
///   <item>当前半场录完、但它所在的 BO 还没打完 → <see cref="OverlayPhase.InMatch"/>；</item>
///   <item>这个 BO 打完了、还有下一 BO 要打 → <see cref="OverlayPhase.Intermission"/>；</item>
///   <item>没有下一 BO → <see cref="OverlayPhase.Result"/>（兜底，正常情况下第 2 条已经命中）。</item>
/// </list>
///
/// <para><b>边界（如实说明）</b>：模型里没有"比赛真实开赛 / 结束时间"，所以
/// <see cref="OverlayPhase.InMatch"/> 只能靠"半场完成度"推断 —— 语义是
/// **"当前半场的数据录完了、等下一半场"**，而不是"裁判吹哨开打了"。
/// 同理 <see cref="OverlayPhase.BanPick"/> 覆盖"得分还没填"的状态。</para>
/// </summary>
public static class OverlayPhaseRules
{
    /// <summary>按结构化输入推导。</summary>
    public static OverlayPhase Derive(OverlayPhaseInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Derive(input.HasTeams, input.BestOf, input.Halves, input.Series);
    }

    /// <summary>按"赛程快照 + 规则 + 系列分数"推导（纯函数：不读写任何模型 / 全局状态）。</summary>
    public static OverlayPhase Derive(bool hasTeams, int bestOf, IReadOnlyList<OverlayHalfProgress>? halves,
        SeriesScore? series)
    {
        if (!hasTeams) return OverlayPhase.Idle;
        if (series != null && IsSeriesFinished(series)) return OverlayPhase.Result;

        // 当前半场 = 最后一个**有数据**的半场（模型刻意不存"界面当前卡"，见 OverlaySnapshot.InferCurrentCard）。
        // 调用方保证 halves 按 BO 序号 / 上下半场排序（OverlaySnapshot 用的是 MatchSchedule.InOrder()）。
        OverlayHalfProgress? current = null;
        if (halves != null)
        {
            foreach (var half in halves)
            {
                if (half.HasData) current = half;
            }
        }

        if (current is not { } progress) return OverlayPhase.Idle;

        if (!progress.IsComplete) return OverlayPhase.BanPick;

        int boNumber = progress.BoNumber;
        int lastBo = Math.Max(1, bestOf) + 1;   // 名义局数 + 加赛局
        bool boComplete = series?.BoFor(boNumber)?.IsComplete ?? true;
        if (!boComplete) return OverlayPhase.InMatch;

        return boNumber < lastBo ? OverlayPhase.Intermission : OverlayPhase.Result;
    }

    /// <summary>系列是不是**已经结束**（决出胜者，或打完了等人工判定）。</summary>
    public static bool IsSeriesFinished(SeriesScore series)
        => series.Status is SeriesStatus.Decided or SeriesStatus.TiebreakDecided or SeriesStatus.ManualReview;

    /// <summary>给日志 / 自检的一句话（例：<c>BO3 · 第1局上半场 数据=True …</c>）。</summary>
    public static string Describe(bool hasTeams, int bestOf, IReadOnlyList<OverlayHalfProgress>? halves,
        SeriesScore? series)
    {
        string phase = Derive(hasTeams, bestOf, halves, series).Label();
        string halvesText = halves == null
            ? "0 个半场"
            : string.Join("；", halves.Where(h => h.HasData).Select(h => h.ToString()));
        string seriesText = series == null ? "无系列分数" : $"BO{series.BestOf} {series.StateText}";
        return $"{phase} · 队伍={hasTeams} · {seriesText} · 有数据半场：{(halvesText.Length == 0 ? "无" : halvesText)}";
    }

}

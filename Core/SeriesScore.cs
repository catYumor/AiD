namespace EsportsDirector.Core;

/// <summary>
/// **半场小分的五种写法（用户确认，有且仅有五种）**：
/// <c>0:5 / 1:3 / 2:2 / 3:1 / 5:0</c>，对应**求生者逃出人数 0/1/2/3/4**。
/// 冒号左边是**求生方**分数、右边是**监管方**分数；它们不是"队伍1/队伍2"。
///
/// <para>这个类是"逃出人数 → 小分"的唯一映射处：模型（<see cref="MatchHalfRecord.SurvivorEscapes"/>）、
/// 界面、导出、自检都从这里取，**不要把映射再抄一遍**。</para>
/// </summary>
public static class MinorScores
{
    /// <summary>最少逃出 0 人。</summary>
    public const int MinEscapes = 0;

    /// <summary>最多逃出 4 人。</summary>
    public const int MaxEscapes = 4;

    /// <summary>逃出人数是否在 0..4。</summary>
    public static bool IsLegalEscapes(int escapes) => escapes is >= MinEscapes and <= MaxEscapes;

    /// <summary>
    /// 逃出人数 → 求生方 / 监管方分数。非法值返回 false（**不抛异常**）。
    /// </summary>
    public static bool TryFromEscapes(int escapes, out int survivorScore, out int hunterScore)
    {
        (survivorScore, hunterScore) = escapes switch
        {
            0 => (0, 5),
            1 => (1, 3),
            2 => (2, 2),
            3 => (3, 1),
            4 => (5, 0),
            _ => (-1, -1),
        };

        return IsLegalEscapes(escapes);
    }

    /// <summary>逃出人数对应的小分文字（求生:监管）；非法值给"非法"。</summary>
    public static string TextForEscapes(int escapes)
        => TryFromEscapes(escapes, out int survivor, out int hunter) ? $"{survivor}:{hunter}" : "非法";

    /// <summary>这一对（求生方, 监管方）是不是五种小分之一。</summary>
    public static bool IsLegalPair(int survivorScore, int hunterScore)
        => (survivorScore, hunterScore) is (0, 5) or (1, 3) or (2, 2) or (3, 1) or (5, 0);

    /// <summary>五种小分里的一对 → 逃出人数（老赛程文件只有分数时反推用）。</summary>
    public static bool TryEscapesFromPair(int survivorScore, int hunterScore, out int escapes)
    {
        for (int candidate = MinEscapes; candidate <= MaxEscapes; candidate++)
        {
            if (TryFromEscapes(candidate, out int survivor, out int hunter)
                && survivor == survivorScore && hunter == hunterScore)
            {
                escapes = candidate;
                return true;
            }
        }

        escapes = -1;
        return false;
    }

    /// <summary>
    /// 五种合法组合里的**唯一补数**：0↔5、1↔3、2↔2、3↔1、5↔0。
    /// 4 或其它值**没有合法补数**（返回 false），对应界面上的"非法值"。
    /// </summary>
    public static bool TryLegalCounterpart(int value, out int counterpart)
    {
        counterpart = value switch
        {
            0 => 5,
            5 => 0,
            1 => 3,
            3 => 1,
            2 => 2,
            _ => -1,
        };

        return counterpart >= 0;
    }

    /// <summary>五种小分的可读清单（校验文字里用）。</summary>
    public const string LegalListText = "0:5 / 1:3 / 2:2 / 3:1 / 5:0";
}

/// <summary>
/// 系列赛的判定状态。
///
/// <para>**判定链条只有一条（本类型的注释就是口径）**：
/// 每半场小分 → 每个 BO 两半场相加、高者得 1 大分、相等则 0:0 →
/// 名义局数内先到 2 / 3 大分即结束 → 名义局数打完后 <b>大分 → 小分 → 加赛</b>。</para>
///
/// <para>其中"大分相同但小分不同 → 小分高者胜、不触发加赛"是用户对 RULE 的**补充解释**
/// （用户原话："名义局数打完时若大分相同但小分不同 → 小分高者胜（不触发加赛）；两者都相同 → 加赛。
/// 即 大分 → 小分 → 加赛"）。代码按这条实现，加赛只在"总大分与总小分都相同"时发生。</para>
/// </summary>
public enum SeriesStatus
{
    /// <summary>还没打完、也还没提前结束。</summary>
    InProgress,

    /// <summary>已决出胜者（先到目标大分，或大分 / 小分阶梯判定）。</summary>
    Decided,

    /// <summary>名义局数打完，总大分与总小分都相同，等加赛。</summary>
    NeedsTiebreak,

    /// <summary>加赛打完后判出的胜者。</summary>
    TiebreakDecided,

    /// <summary>加赛的用时等信息判不出来，需要人工判定（不瞎判、不抛异常）。</summary>
    ManualReview,
}

/// <summary>系列赛胜者。</summary>
public enum SeriesWinner
{
    /// <summary>还没有胜者。</summary>
    None,

    /// <summary>队伍1。</summary>
    Home,

    /// <summary>队伍2。</summary>
    Away,
}

/// <summary>状态 / 胜者的可读文字（界面、Excel、JSON 共用一处）。</summary>
public static class SeriesLabels
{
    /// <summary>状态的中文说法（**不加括号说明、不加装饰符号**）。</summary>
    public static string Label(this SeriesStatus status) => status switch
    {
        SeriesStatus.InProgress => "进行中",
        SeriesStatus.Decided => "已决出",
        SeriesStatus.NeedsTiebreak => "需要加赛",
        SeriesStatus.TiebreakDecided => "加赛后判定",
        _ => "需人工判定",
    };

    /// <summary>胜者的说法；没有胜者时是空串。</summary>
    public static string Label(this SeriesWinner winner) => winner switch
    {
        SeriesWinner.Home => "队伍1",
        SeriesWinner.Away => "队伍2",
        _ => string.Empty,
    };
}

/// <summary>
/// 一个 BO 的比分（**两半场小分相加 → 高者得 1 大分；相等 = 0:0**，用户确认）。
/// <see cref="HomeMinor"/> / <see cref="AwayMinor"/> 是**队伍1 / 队伍2**的两半场小分合计；
/// 有小分的那一半场按"打求生方的那支队拿求生分"换算过，所以与阵营怎么换无关。
/// </summary>
public sealed class BoScore
{
    internal BoScore(int boNumber, bool isTiebreak, bool isComplete, int homeMinor, int awayMinor, string missingText)
    {
        BoNumber = boNumber;
        IsTiebreak = isTiebreak;
        IsComplete = isComplete;
        HomeMinor = homeMinor;
        AwayMinor = awayMinor;
        MissingText = missingText;
    }

    /// <summary>第几局（1 起；加赛局 = 名义局数 + 1）。</summary>
    public int BoNumber { get; }

    /// <summary>是不是加赛局。</summary>
    public bool IsTiebreak { get; }

    /// <summary>两个半场的小分都算得出来（未填 / 非法时为 false）。</summary>
    public bool IsComplete { get; }

    /// <summary>队伍1两半场小分合计。</summary>
    public int HomeMinor { get; }

    /// <summary>队伍2两半场小分合计。</summary>
    public int AwayMinor { get; }

    /// <summary>队伍1大分（0 或 1；未填完时为 0，但 <see cref="MajorText"/> 显示"未定"）。</summary>
    public int HomeMajor => IsComplete && HomeMinor > AwayMinor ? 1 : 0;

    /// <summary>队伍2大分。</summary>
    public int AwayMajor => IsComplete && AwayMinor > HomeMinor ? 1 : 0;

    /// <summary>这个 BO 是不是算进了系列总分（提前结束后面的 BO 不算）。</summary>
    public bool Counted { get; internal set; }

    /// <summary>没填完 / 非法的可读原因（算得出来时是空串）。</summary>
    public string MissingText { get; }

    /// <summary>大分文字（"1:0"；算不出来是"未定"）。</summary>
    public string MajorText => IsComplete ? $"{HomeMajor}:{AwayMajor}" : "未定";

    /// <summary>小分合计文字（"6:2"；算不出来是"未定"）。</summary>
    public string MinorText => IsComplete ? $"{HomeMinor}:{AwayMinor}" : "未定";

    public override string ToString() => $"第{BoNumber}局 大分 {MajorText} 小分 {MinorText}";
}

/// <summary>
/// **赛制计分与加赛判定的唯一实现**（纯派生、不改模型）。
///
/// <para>从 <see cref="MatchSchedule"/> 的每个半场记录算：
/// 每 BO 的大分 / 小分合计、系列总大分 / 总小分、<see cref="SeriesStatus"/> 与胜者。
/// 界面（结算卡、冻结区摘要）、JSON、Excel、自检都调这里，**不要另写一套判定**。</para>
///
/// <para><b>加赛规则（用户逐条确认）</b>：</para>
/// <list type="number">
///   <item>只在名义局数打完后检查一次（BO1 → 1 个 BO、BO3 → 3 个、BO5 → 5 个）；</item>
///   <item>总大分与总小分**都相同**才需要加赛，且只加赛一次；</item>
///   <item>加赛里小分有差异 → 小分高者胜；</item>
///   <item>加赛里小分无差异 → 取该 BO 里用时较短的那个半场：
///         该半场有求生者逃出 → 求生方所在队伍胜；没有逃出 → 监管方所在队伍胜；</item>
///   <item>用时完全相等（或用时没填、阵营分不出求生方）→ <see cref="SeriesStatus.ManualReview"/>，
///         给可读文字、**不瞎判**。</item>
/// </list>
///
/// <para><b>提前结束</b>：BO3 先到 2 大分、BO5 先到 3 大分、BO1 一局定胜负 —— 到点即停，
/// 后面的 BO 即使有数据也不再计进系列总分（<see cref="BoScore.Counted"/> 会标出来）。</para>
/// </summary>
public sealed class SeriesScore
{
    private SeriesScore(
        int bestOf,
        IReadOnlyList<BoScore> bos,
        BoScore tiebreak,
        int totalMajorHome,
        int totalMajorAway,
        int totalMinorHome,
        int totalMinorAway,
        int totalMinorAllHome,
        int totalMinorAllAway,
        int settledMinorHome,
        int settledMinorAway,
        int homeBoWins,
        int awayBoWins,
        int drawnBos,
        SeriesStatus status,
        SeriesWinner winner,
        IReadOnlyList<string> issues)
    {
        BestOf = bestOf;
        Bos = bos;
        Tiebreak = tiebreak;
        TotalMajorHome = totalMajorHome;
        TotalMajorAway = totalMajorAway;
        TotalMinorHome = totalMinorHome;
        TotalMinorAway = totalMinorAway;
        TotalMinorAllHome = totalMinorAllHome;
        TotalMinorAllAway = totalMinorAllAway;
        SettledTotalMinorHome = settledMinorHome;
        SettledTotalMinorAway = settledMinorAway;
        HomeBoWins = homeBoWins;
        AwayBoWins = awayBoWins;
        DrawnBos = drawnBos;
        Status = status;
        Winner = winner;
        Issues = issues;
    }

    /// <summary>赛制（1 / 3 / 5）。</summary>
    public int BestOf { get; }

    /// <summary>名义局数，每个 BO 一项（**顺序 = 局序号**）。加赛局单独放在 <see cref="Tiebreak"/>。</summary>
    public IReadOnlyList<BoScore> Bos { get; }

    /// <summary>加赛局（没记录时 <see cref="BoScore.IsComplete"/> = false）。</summary>
    public BoScore Tiebreak { get; }

    /// <summary>系列总大分（队伍1）。</summary>
    public int TotalMajorHome { get; }

    /// <summary>系列总大分（队伍2）。</summary>
    public int TotalMajorAway { get; }

    /// <summary>系列总小分（队伍1）。</summary>
    public int TotalMinorHome { get; }

    /// <summary>系列总小分（队伍2）。</summary>
    public int TotalMinorAway { get; }

    /// <summary>
    /// **所有 BO 的小分合计**（队伍1）—— BpPanel 底栏行 2「两队总小分」。
    ///
    /// <para>口径：把每个半场按 <see cref="MatchHalfRecord.TryGetTeamMinor"/> 能算出来的小分累加，
    /// **包含还没打完的当前 BO 里已经打完的半场**（实拍 5 / 7 就是 BO1 全部 + BO2 已打的半场）；
    /// 未填 / 非法的半场按 0 计。与 <see cref="TotalMinorHome"/> 的区别：后者只累加
    /// "已经计入系列总分（<see cref="BoScore.Counted"/>）"的 BO，当前 BO 没打完时会被整局排除。</para>
    /// </summary>
    public int TotalMinorAllHome { get; }

    /// <summary>所有 BO 的小分合计（队伍2）—— BpPanel 底栏行 2。</summary>
    public int TotalMinorAllAway { get; }

    /// <summary>2.1.8：**已确认半场**的队伍1小分累计（赛后数据 / 队伍得分控件 / BO 比分 TOTAL 用这个）。</summary>
    public int SettledTotalMinorHome { get; }

    /// <summary>2.1.8：**已确认半场**的队伍2小分累计。</summary>
    public int SettledTotalMinorAway { get; }

    /// <summary>
    /// **该队已赢下的 BO 数**（队伍1）—— BpPanel 底栏行 6 的 <c>W</c>。
    /// 只算已经计入系列总分的 BO（提前结束后面的 BO 不算）；平局 BO 不给任何人 W。
    /// </summary>
    public int HomeBoWins { get; }

    /// <summary>该队已赢下的 BO 数（队伍2）—— 行 6 的 <c>W</c>。</summary>
    public int AwayBoWins { get; }

    /// <summary>
    /// **判为平局的 BO 数** —— 行 6 的 <c>D</c>。若某 BO 两队小分相等，**两队 D 都 +1**
    /// （<see cref="HomeBoWins"/> / <see cref="AwayBoWins"/> 都不加）。
    /// </summary>
    public int DrawnBos { get; }

    /// <summary>现在到哪一步了。</summary>
    public SeriesStatus Status { get; }

    /// <summary>胜者（未决出 / 需人工判定时是 <see cref="SeriesWinner.None"/>）。</summary>
    public SeriesWinner Winner { get; }

    /// <summary>可读的问题 / 提示（空表 = 没有需要说明的；**不抛异常**）。</summary>
    public IReadOnlyList<string> Issues { get; }

    /// <summary>状态名（"进行中" / "已决出" / "需要加赛" / "加赛后判定" / "需人工判定"）。</summary>
    public string StatusText => Status.Label();

    /// <summary>胜者名（"队伍1" / "队伍2"；没有胜者时是空串）。</summary>
    public string WinnerText => Winner.Label();

    /// <summary>
    /// 结算卡 / 摘要行那一句：<c>BO3 · 队伍1 1:0 · 小分 7:5 · 进行中</c>。
    /// 已决出时后缀是"已决出 队伍1胜"，需要加赛时就是"需要加赛"（**不加括号说明**）。
    /// </summary>
    public string SeriesText
        => $"BO{BestOf} · 队伍1 {TotalMajorHome}:{TotalMajorAway} · 小分 {TotalMinorHome}:{TotalMinorAway} · {StateText}";

    /// <summary>状态那一截（带胜者）。</summary>
    public string StateText => Status switch
    {
        SeriesStatus.Decided => $"已决出 {WinnerText}胜",
        SeriesStatus.TiebreakDecided => $"加赛后判定 {WinnerText}胜",
        _ => StatusText,
    };

    /// <summary>某个局序号对应的比分（加赛局也查得到；没有这一局时 null）。</summary>
    public BoScore? BoFor(int boNumber)
        => boNumber == BestOf + 1 ? Tiebreak : Bos.FirstOrDefault(b => b.BoNumber == boNumber);

    /// <summary>从整份赛程算（赛制取 <see cref="MatchSchedule.BestOf"/>）。</summary>
    public static SeriesScore Compute(MatchSchedule schedule)
        => Compute(schedule.Halves.ToList(), schedule.BestOf);

    /// <summary>从一批半场记录 + 赛制算。</summary>
    public static SeriesScore Compute(IReadOnlyList<MatchHalfRecord> halves, int bestOf)
    {
        bestOf = MatchRuleSet.ClampBestOf(bestOf);
        int needed = bestOf == 1 ? 1 : bestOf == 3 ? 2 : 3;

        var issues = new List<string>();
        var bos = new List<BoScore>();

        for (int bo = 1; bo <= bestOf; bo++) bos.Add(BuildBo(halves, bo));
        var tiebreak = BuildBo(halves, bestOf + 1);

        // BpPanel 行 2「两队总小分」：**所有 BO** 的小分合计（含还没打完的当前 BO 里已打的半场）。
        // 这里不能复用下面按 Counted 累加的 TotalMinorHome —— 当前 BO 没打完时那一整局都不进系列总分。
        int allMinorHome = 0, allMinorAway = 0;
        int settledMinorHome = 0, settledMinorAway = 0;
        foreach (var half in halves)
        {
            if (!half.TryGetTeamMinor(out int halfHome, out int halfAway)) continue;
            allMinorHome += halfHome;
            allMinorAway += halfAway;

            // 2.1.8：只有点了「确认」的半场才算进「已确认小分」。
            if (!half.Settled) continue;
            settledMinorHome += halfHome;
            settledMinorAway += halfAway;
        }

        int homeMajor = 0, awayMajor = 0, homeMinor = 0, awayMinor = 0;
        bool decided = false;
        bool incomplete = false;
        var winner = SeriesWinner.None;

        // 名义局数：先到目标大分即结束；某局还没填完就先停在这里（后面即使有数据也不算）。
        foreach (var bo in bos)
        {
            if (!bo.IsComplete)
            {
                incomplete = true;
                issues.Add($"第{bo.BoNumber}局大分算不出来：{bo.MissingText}");
                break;
            }

            bo.Counted = true;
            homeMajor += bo.HomeMajor;
            awayMajor += bo.AwayMajor;
            homeMinor += bo.HomeMinor;
            awayMinor += bo.AwayMinor;

            if (homeMajor >= needed)
            {
                decided = true;
                winner = SeriesWinner.Home;
                break;
            }

            if (awayMajor >= needed)
            {
                decided = true;
                winner = SeriesWinner.Away;
                break;
            }
        }

        SeriesStatus status;

        if (decided)
        {
            status = SeriesStatus.Decided;
        }
        else if (incomplete)
        {
            status = SeriesStatus.InProgress;
        }
        else
        {
            // 名义局数打完了，阶梯：大分 → 小分 → 加赛（用户对 RULE 的补充解释，见类型注释）。
            if (homeMajor != awayMajor)
            {
                winner = homeMajor > awayMajor ? SeriesWinner.Home : SeriesWinner.Away;
                status = SeriesStatus.Decided;
            }
            else if (homeMinor != awayMinor)
            {
                winner = homeMinor > awayMinor ? SeriesWinner.Home : SeriesWinner.Away;
                status = SeriesStatus.Decided;
            }
            else if (tiebreak.IsComplete)
            {
                tiebreak.Counted = true;
                homeMajor += tiebreak.HomeMajor;
                awayMajor += tiebreak.AwayMajor;
                homeMinor += tiebreak.HomeMinor;
                awayMinor += tiebreak.AwayMinor;

                (status, winner, string? tieIssue) = DecideTiebreak(halves, bestOf + 1, tiebreak);
                if (!string.IsNullOrEmpty(tieIssue)) issues.Add(tieIssue);
            }
            else
            {
                status = SeriesStatus.NeedsTiebreak;
                issues.Add($"名义局数打完，总大分与总小分都相同，需要第{bestOf + 1}局加赛" +
                           (string.IsNullOrEmpty(tiebreak.MissingText) ? string.Empty : $"：{tiebreak.MissingText}"));
            }
        }

        // BpPanel 行 6「过去 BO 的战果」：W = 该队已赢下的 BO 数、D = 平局 BO 数（平局 BO 两队 D 都 +1）。
        // 只算**已经计入系列总分**（Counted）且两个半场都算得出来的 BO；提前结束后面的 BO 不算。
        int homeBoWins = 0, awayBoWins = 0, drawnBos = 0;
        foreach (var bo in bos)
        {
            if (!bo.Counted || !bo.IsComplete) continue;

            if (bo.HomeMinor == bo.AwayMinor)
            {
                drawnBos++;
            }
            else if (bo.HomeMinor > bo.AwayMinor)
            {
                homeBoWins++;
            }
            else
            {
                awayBoWins++;
            }
        }

        // 加赛局也是一个 BO：计入系列总分后按小分判胜负；小分相等时按加赛判定（用时）得到的胜者记 W。
        if (tiebreak.Counted && tiebreak.IsComplete)
        {
            if (tiebreak.HomeMinor != tiebreak.AwayMinor)
            {
                if (tiebreak.HomeMinor > tiebreak.AwayMinor) homeBoWins++;
                else awayBoWins++;
            }
            else if (status == SeriesStatus.TiebreakDecided && winner != SeriesWinner.None)
            {
                if (winner == SeriesWinner.Home) homeBoWins++;
                else awayBoWins++;
            }
        }

        return new SeriesScore(bestOf, bos, tiebreak, homeMajor, awayMajor, homeMinor, awayMinor,
            allMinorHome, allMinorAway, settledMinorHome, settledMinorAway,
            homeBoWins, awayBoWins, drawnBos, status, winner, issues);
    }

    /// <summary>把某个 BO 的两个半场算成 <see cref="BoScore"/>（缺记录 / 未填 / 非法都在这里变成可读文字）。</summary>
    private static BoScore BuildBo(IReadOnlyList<MatchHalfRecord> halves, int boNumber)
    {
        var upper = halves.FirstOrDefault(h => h.BoNumber == boNumber && h.Half == MatchHalf.Upper);
        var lower = halves.FirstOrDefault(h => h.BoNumber == boNumber && h.Half == MatchHalf.Lower);

        int homeMinor = 0, awayMinor = 0;
        var missing = new List<string>();
        bool complete = true;

        if (upper == null)
        {
            complete = false;
            missing.Add("上半场没有记录");
        }
        else if (!upper.TryGetTeamMinor(out int upperHome, out int upperAway))
        {
            complete = false;
            missing.Add($"上半场{upper.MinorIssueText}");
        }
        else
        {
            homeMinor += upperHome;
            awayMinor += upperAway;
        }

        if (lower == null)
        {
            complete = false;
            missing.Add("下半场没有记录");
        }
        else if (!lower.TryGetTeamMinor(out int lowerHome, out int lowerAway))
        {
            complete = false;
            missing.Add($"下半场{lower.MinorIssueText}");
        }
        else
        {
            homeMinor += lowerHome;
            awayMinor += lowerAway;
        }

        return new BoScore(boNumber, boNumber > 0 && halves.Any(h => h.BoNumber == boNumber && h.IsTiebreak),
            complete, homeMinor, awayMinor, string.Join("、", missing));
    }

    /// <summary>
    /// 加赛判定（用户逐条确认的规则）：
    /// 小分有差异 → 小分高者胜；小分无差异 → 用时较短半场的有逃出则求生方胜、无逃出则监管方胜。
    /// **判不出来就返回 <see cref="SeriesStatus.ManualReview"/> + 可读文字，绝不瞎判。**
    /// </summary>
    private static (SeriesStatus Status, SeriesWinner Winner, string? Issue) DecideTiebreak(
        IReadOnlyList<MatchHalfRecord> halves, int boNumber, BoScore tiebreak)
    {
        if (tiebreak.HomeMinor != tiebreak.AwayMinor)
        {
            var byMinor = tiebreak.HomeMinor > tiebreak.AwayMinor ? SeriesWinner.Home : SeriesWinner.Away;
            return (SeriesStatus.TiebreakDecided, byMinor, null);
        }

        var upper = halves.FirstOrDefault(h => h.BoNumber == boNumber && h.Half == MatchHalf.Upper);
        var lower = halves.FirstOrDefault(h => h.BoNumber == boNumber && h.Half == MatchHalf.Lower);

        if (upper == null || lower == null)
            return (SeriesStatus.ManualReview, SeriesWinner.None, "加赛缺一个半场，无法按用时判定");

        if (upper.DurationSeconds <= 0 || lower.DurationSeconds <= 0)
        {
            return (SeriesStatus.ManualReview, SeriesWinner.None,
                "加赛用时没有填完，无法按用时判定，需人工判定");
        }

        if (upper.DurationSeconds == lower.DurationSeconds)
        {
            return (SeriesStatus.ManualReview, SeriesWinner.None,
                $"加赛两个半场用时完全相等，都是 {upper.DurationSeconds} 秒，需人工判定");
        }

        var shorter = upper.DurationSeconds < lower.DurationSeconds ? upper : lower;

        if (shorter.Home.Camp == shorter.Away.Camp)
            return (SeriesStatus.ManualReview, SeriesWinner.None, "加赛用时较短的半场分不出求生方，需人工判定");

        if (!shorter.TryGetEscapes(out int escapes) || !MinorScores.IsLegalEscapes(escapes))
            return (SeriesStatus.ManualReview, SeriesWinner.None, "加赛用时较短的半场没有可用的逃出人数，需人工判定");

        bool homeIsSurvivor = shorter.Home.Camp == PlayerCamp.Sur;

        // 有求生者逃出 → 求生方所在队伍胜；一个都没逃出 → 监管方所在队伍胜。
        if (escapes > 0)
            return (SeriesStatus.TiebreakDecided,
                homeIsSurvivor ? SeriesWinner.Home : SeriesWinner.Away, null);

        return (SeriesStatus.TiebreakDecided,
            homeIsSurvivor ? SeriesWinner.Away : SeriesWinner.Home, null);
    }
}

using System.Windows;
using System.Windows.Controls;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 赛程界面里一个槽位对应规则里的哪一种步骤。
/// <para>它只表达"界面上该画一个什么槽"，与<b>存到哪去</b>无关（存法见 <see cref="ScheduleSlotStore"/>）。</para>
/// </summary>
internal enum ScheduleSlotKind
{
    /// <summary>禁用地图（只在上半场）。</summary>
    MapBan,

    /// <summary>选择地图（只在上半场）。</summary>
    MapPick,

    /// <summary>禁用求生角色（由打监管的那支队伍执行）。</summary>
    BanSur,

    /// <summary>禁用监管角色（由打求生的那支队伍执行）。</summary>
    BanHun,

    /// <summary>选择求生角色。</summary>
    PickSur,

    /// <summary>选择监管角色。</summary>
    PickHun,
}

/// <summary>
/// 一个槽位：<b>它是从规则里某个步骤的 <see cref="MatchStep.Count"/> 推出来的</b>，
/// 不是界面写死的数量 —— 规则里把「禁用求生角色」改成 ×3，这里就会多出一个槽。
/// </summary>
internal sealed class ScheduleSlot
{
    public ScheduleSlot(ScheduleSlotKind kind, MatchStepAction action, MatchHalf half, int index, int total, int tally)
    {
        Kind = kind;
        Action = action;
        Half = half;
        Index = index;
        Total = total;
        Tally = tally;
    }

    /// <summary>哪一种槽。</summary>
    public ScheduleSlotKind Kind { get; }

    /// <summary>产生这个槽的步骤类型（与模型里的 <see cref="CharacterChoice.Action"/> 对得上）。</summary>
    public MatchStepAction Action { get; }

    /// <summary>属于哪个半场。</summary>
    public MatchHalf Half { get; }

    /// <summary>同一类型的第几个槽（0 起）—— <b>它就是槽位号</b>，也是模型里 ban/pick 列表的下标。</summary>
    public int Index { get; }

    /// <summary>同类型一共几个槽。</summary>
    public int Total { get; }

    /// <summary>
    /// 这个槽是**整份动作清单里的第几个**（0 起，跨类型连着数）。
    /// 界面把相邻的槽组合成一张小卡片，分组靠它（见 <see cref="ScheduleFlow.Group"/>）。
    /// </summary>
    public int Tally { get; }

    /// <summary>是不是地图槽（地图槽进不了角色池）。</summary>
    public bool IsMap => Kind is ScheduleSlotKind.MapBan or ScheduleSlotKind.MapPick;

    /// <summary>是不是"禁用"槽。</summary>
    public bool IsBan => Kind is ScheduleSlotKind.MapBan or ScheduleSlotKind.BanSur or ScheduleSlotKind.BanHun;

    /// <summary>这个槽要选的角色属于哪个阵营（地图槽 = null）。</summary>
    public PlayerCamp? CharacterCamp => Kind switch
    {
        ScheduleSlotKind.BanSur or ScheduleSlotKind.PickSur => PlayerCamp.Sur,
        ScheduleSlotKind.BanHun or ScheduleSlotKind.PickHun => PlayerCamp.Hun,
        _ => null,
    };

    /// <summary>
    /// 执行这个槽的是**打哪个阵营的那支队伍**（地图槽 = null：地图步骤不涉及队伍）。
    /// <see cref="MatchStepAction.BanSur"/> 由监管方执行、<see cref="MatchStepAction.BanHun"/> 由求生方执行，
    /// 选角色与 ban 自己阵营相反 —— 这条映射与 <c>MatchRuleSet.BuildDefaultBo</c> 里写的一致。
    /// </summary>
    public PlayerCamp? ExecutingCamp => Kind switch
    {
        ScheduleSlotKind.BanSur or ScheduleSlotKind.PickHun => PlayerCamp.Hun,
        ScheduleSlotKind.BanHun or ScheduleSlotKind.PickSur => PlayerCamp.Sur,
        _ => null,
    };

    /// <summary>界面上的短标签（一律不带符号、不带括号说明）。</summary>
    public string Label
    {
        get
        {
            string name = Kind switch
            {
                ScheduleSlotKind.MapBan => "禁用地图",
                ScheduleSlotKind.MapPick => "选择地图",
                ScheduleSlotKind.BanSur => "禁用求生",
                ScheduleSlotKind.BanHun => "禁用监管",
                ScheduleSlotKind.PickSur => "选择求生",
                _ => "选择监管",
            };

            return Total > 1 ? $"{name} {Index + 1}" : name;
        }
    }

    /// <summary>
    /// 小卡片里那一行左边的短标签。地图槽按参考图分成 `禁用 1` / `禁用 2` / `选择`；
    /// 角色槽沿用 <see cref="Label"/> 的说法（**不加装饰符号、不加括号说明**）。
    /// </summary>
    public string RowLabel => Kind switch
    {
        ScheduleSlotKind.MapBan => Total > 1 ? $"禁用 {Index + 1}" : "禁用",
        ScheduleSlotKind.MapPick => "选择",
        _ => Label,
    };

    /// <summary>完整说法（日志 / 调试用；不带括号说明）。</summary>
    public string Describe => $"{Action.Label()} 第 {Index + 1} 个槽 / 共 {Total} 个";

    public override string ToString() => $"{Label}（{Describe}）";
}

/// <summary>
/// **规则 → 槽位**的推导。用户明确要求"不要自己写死数量"，所以这里一个数字都没有：
/// 每个半场有哪些槽位、各几个，全部从 <see cref="MatchRuleSet.StepsOf(int, MatchHalf)"/> 的步骤定义里读
/// （每个槽位 = 某一步的 <see cref="MatchStep.Count"/> 里的一格）。
///
/// <para>规则一改（控制台里改了数量 / 顺序 / 类型），下一次 <see cref="ForHalf"/> 的结果就跟着变 ——
/// 界面订阅了 <see cref="MatchRuleSet.PropertyChanged"/>，会重新推导并重画。</para>
///
/// <para>地图步骤只在上半场（模型 <c>Validate</c> 也这么要求），所以下半场推导出来的地图槽是 0 个。</para>
/// </summary>
internal static class ScheduleSlotPlanner
{
    /// <summary>某个 BO 的某个半场里应该画出来的全部槽位（顺序 = 步骤顺序，同一步里的槽位按序号排开）。</summary>
    public static List<ScheduleSlot> ForHalf(MatchRuleSet? rules, int boNumber, MatchHalf half,
        MatchHalfRecord? record = null)
    {
        var slots = new List<ScheduleSlot>();
        if (rules == null) return slots;

        // 2.3.1：本局 BP 设置（每半场 ban 轮次覆盖）优先；没有覆盖时与规则完全一致。
        var steps = record != null
            ? record.EffectiveSteps(rules)
            : rules.StepsOf(boNumber, half).Select(step => (step.Action, step.Count)).ToList();

        // 先数一遍每一类一共几个槽：标签要不要带序号（"禁用求生 1 / 禁用求生 2"）由它决定
        var totals = new Dictionary<MatchStepAction, int>();
        foreach (var step in steps)
        {
            if (!TryKind(step.Action, out _)) continue;
            totals[step.Action] = totals.TryGetValue(step.Action, out int used) ? used : 0;
            totals[step.Action] += Math.Max(0, step.Count);
        }

        var next = new Dictionary<MatchStepAction, int>();
        int tally = 0;

        foreach (var step in steps)
        {
            if (!TryKind(step.Action, out var kind)) continue;

            int count = Math.Max(0, step.Count);
            for (int i = 0; i < count; i++)
            {
                int index = next.TryGetValue(step.Action, out int used) ? used : 0;
                next[step.Action] = index + 1;

                slots.Add(new ScheduleSlot(kind, step.Action, half, index, totals[step.Action], tally++));
            }
        }

        return slots;
    }

    /// <summary>这个步骤类型要不要在赛程界面上占槽位（只有地图与"选择 / 禁用角色"这几类要）。</summary>
    public static bool TryKind(MatchStepAction action, out ScheduleSlotKind kind)
    {
        switch (action)
        {
            case MatchStepAction.BanMap: kind = ScheduleSlotKind.MapBan; return true;
            case MatchStepAction.PickMap: kind = ScheduleSlotKind.MapPick; return true;
            case MatchStepAction.BanSur: kind = ScheduleSlotKind.BanSur; return true;
            case MatchStepAction.BanHun: kind = ScheduleSlotKind.BanHun; return true;
            case MatchStepAction.PickSur: kind = ScheduleSlotKind.PickSur; return true;
            case MatchStepAction.PickHun: kind = ScheduleSlotKind.PickHun; return true;
            default: kind = default; return false;
        }
    }
}

/// <summary>
/// **槽位 ↔ 模型**的读写。界面（<see cref="SchedulePanel"/>）、截图演示数据
/// （<c>MainWindow.PopulateDemoSchedule</c>）与自检共用这一份 —— 槽位怎么定位、写到哪里只有一处实现。
///
/// <para>为什么需要它：用户填的是"某个半场的第几个槽"，而模型里存的是
/// <see cref="MatchTeamHalf.Bans"/> / <see cref="MatchTeamHalf.Picks"/> 两个**有序列表**
/// （顺序 = 执行顺序）。两者的对应关系是"**同一种动作里的第 n 个**"，所以定位要靠
/// <see cref="ScheduleSlot.Action"/> 过滤，**不能按下标直接取**。</para>
/// </summary>
internal static class ScheduleSlotStore
{
    /// <summary>这个槽位现在是什么值（空串 = 还没填）。</summary>
    public static string Read(MatchHalfRecord record, ScheduleSlot slot)
    {
        if (slot.Kind == ScheduleSlotKind.MapPick) return record.MapName ?? string.Empty;
        if (slot.Kind == ScheduleSlotKind.MapBan)
            return slot.Index < record.MapBans.Count ? record.MapBans[slot.Index] : string.Empty;

        var side = SideFor(record, slot.ExecutingCamp);
        if (side == null) return string.Empty;

        var group = GroupOf(side, slot);
        return slot.Index < group.Count ? group[slot.Index].Name : string.Empty;
    }

    /// <summary>
    /// 把选择写进模型（<paramref name="item"/> = null 表示清空这个槽）。
    ///
    /// <para>角色槽**按槽位号定位**：第 <c>index</c> 个槽是"同一种动作里的第 index 个"，
    /// 前面还没填的槽会用空名字补出来 —— 位置 = 槽位号，所以先填第 3 个槽不会把它挤到第 1 位，
    /// 与全局禁用的槽位顺序（<c>BO序号 × 4 + 槽位号</c>）对得上。</para>
    ///
    /// <para>选中的求生角色会自动补进"角色 → 选手归属"（每名上场求生者一个不同角色），
    /// 这样天赋卡一出来就有角色图可画（见 <see cref="MatchHalfRecord.AutoAssignCharacters"/>）。</para>
    ///
    /// <para>写不了时返回 false 并把可读原因写进 <paramref name="error"/>（**不抛异常**）。</para>
    /// </summary>
    public static bool Write(MatchSchedule schedule, MatchHalfRecord record, ScheduleSlot slot, GamePoolItem? item, out string error)
    {
        error = string.Empty;

        switch (slot.Kind)
        {
            case ScheduleSlotKind.MapPick:
                record.MapId = item?.Id;
                record.MapName = item?.Name ?? string.Empty;
                schedule.CopyUpperMapToLower(record.BoNumber);   // 下半场与上半场同图（模型里的既有决定）
                return true;

            case ScheduleSlotKind.MapBan:
                record.SetMapBan(slot.Index, item?.Name);
                return true;
        }

        var side = SideFor(record, slot.ExecutingCamp);
        if (side == null)
        {
            error = $"{record.Title}：这个槽位由打{slot.ExecutingCamp?.Label()}的队伍填，" +
                    "但本半场两队的阵营相同，分不出是哪支队 —— 请先把阵营填好";
            return false;
        }

        var camp = slot.CharacterCamp ?? PlayerCamp.Sur;
        var group = GroupOf(side, slot);

        while (group.Count <= slot.Index)
        {
            var added = slot.IsBan
                ? side.AddBan(string.Empty, camp, slot.Action)
                : side.AddPick(string.Empty, camp, slot.Action);
            group.Add(added);
        }

        group[slot.Index].Name = item?.Name ?? string.Empty;
        return true;
    }

    /// <summary>打某个阵营的是哪支队伍（0 队伍1 / 1 队伍2 / -1 = 两队阵营相同，分不出来）。</summary>
    public static int TeamIndexOf(MatchHalfRecord record, PlayerCamp? camp) => record.TeamIndexOf(camp);

    /// <summary>打某个阵营的那支队伍（分不出来时 null）。</summary>
    public static MatchTeamHalf? SideFor(MatchHalfRecord record, PlayerCamp? camp) => record.TeamIndexOf(camp) switch
    {
        0 => record.Home,
        1 => record.Away,
        _ => null,
    };

    /// <summary>某支队伍在某个半场里"这一种动作"的记录（有序；界面按它取第 n 个）。</summary>
    public static List<CharacterChoice> GroupOf(MatchTeamHalf side, ScheduleSlot slot)
    {
        var list = slot.IsBan ? side.Bans : side.Picks;
        return list.Where(c => c.Action == slot.Action).ToList();
    }

    /// <summary>队伍的说法。</summary>
    public static string TeamLabel(int teamIndex) => teamIndex == 0 ? "队伍1" : "队伍2";

    /// <summary>
    /// 本半场**换边**：转给模型的 <see cref="MatchHalfRecord.AutoSwapSides"/>。
    ///
    /// <para>为什么换边一定要有：赛程记录里"哪支队打哪个阵营"如果不换，同一支队会在同一个 BO 里
    /// 两次占同阵营的槽位 → 全局禁用槽位号重复、<c>Validate</c> 会报出来。
    /// 0.4.9 之前这是界面上的一个 `换边` 按钮；按参考图那批批注，现在改成
    /// **进入下一个半场时自动换边**（见 <see cref="SchedulePanel"/>）。
    /// 角色归属与天赋的阵营标记也跟着队伍走。</para>
    /// </summary>
    public static bool SwapSides(MatchHalfRecord record) => record.AutoSwapSides();
}

/// <summary>
/// **一个槽位里哪些条目现在能选、哪些不能选（以及为什么）**。
///
/// <para>拦法（用户逐条要求；**2.3.0 起角色槽放宽**）：</para>
/// <list type="number">
///   <item>**本半场已经用掉的**不能重复：两支队伍的 ban 与 pick、以及本半场的地图都算
///         （"已被本半场禁用的也不能选"就在这一条里 —— 禁用的角色当然不能再被选）；</item>
///   <item>**地图槽的全局禁用**：某张图在<b>别的半场</b>里已经被「选择地图」选中过，按
///         <see cref="MatchSchedule.GlobalMapBanEntriesFor"/> 算（**排除本半场自己**，
///         否则本半场刚选中的图会把自己拦掉）。**角色槽不做全局禁用拦截**（2.3.0 用户要求）——
///         别的半场用过的角色在这个半场仍然可选，角色槽只剩"本半场不重复"这一条；</item>
///   <item>**同一 BO 内地图不重复**：地图 ban 与选中的地图合在一起算；</item>
///   <item>**禁用槽多一个"空"选项**（可以主动把本槽置空）；**选择槽不提供它**。</item>
/// </list>
///
/// <para>本槽**自己的当前值**永远算"可选"（它是"要换掉的那个"），所以换选 / 清空都走得通。
/// 抽成静态类是为了让"哪些被拦掉了"能被自检直接断言（界面只是它的一个消费者）。</para>
/// </summary>
internal static class ScheduleSlotAvailability
{
    /// <summary>建候选列表。<paramref name="items"/> = 对应的池子条目。</summary>
    public static List<ScheduleSlotOption> Build(
        MatchSchedule schedule,
        MatchRuleSet rules,
        MatchHalfRecord record,
        ScheduleSlot slot,
        IReadOnlyList<GamePoolItem> items)
    {
        var options = new List<ScheduleSlotOption>();

        // 禁用槽第一项就是"空"：本槽空着 / 未禁用（参考图的批注明确要求）
        if (slot.IsBan) options.Add(ScheduleSlotOption.None(note: "把这个槽留空"));

        foreach (var item in items)
        {
            bool available = IsAvailable(schedule, rules, record, slot, item, out string note);
            options.Add(ScheduleSlotOption.Of(item, available, note));
        }

        return options;
    }

    /// <summary>某一个具体条目在这个槽里能不能选；不能选时给出可读原因。</summary>
    public static bool IsAvailable(
        MatchSchedule schedule,
        MatchRuleSet rules,
        MatchHalfRecord record,
        ScheduleSlot slot,
        GamePoolItem item,
        out string note)
    {
        note = string.Empty;
        string current = ScheduleSlotStore.Read(record, slot);

        // ① 本半场已经用掉的名字（本槽自己的当前值不算）
        foreach (var (name, reason) in UsedInHalf(record))
        {
            if (SameName(name, current)) continue;
            if (SameName(name, item.Name)) { note = reason; return false; }
        }

        // ② 2.3.0（用户要求）：**角色槽的候选放宽** —— 角色槽**不再做任何全局禁用拦截**
        //（原先的"本队全局禁用"与 2.2.7 的"ban 时另一队全局禁用"都删掉了）。
        // 角色槽只剩上面 ① 的"本半场不重复"这一条；别的半场用过的角色，这个半场照样能选。
        // 地图槽的全局禁用（②b）与同 BO 地图不重复（③）保持不变。

        // ②b 2.2.8（用户规则）：地图全局禁用（两队共享；只算已确认半场里「选择地图」选中的图）
        if (slot.IsMap)
        {
            foreach (var entry in schedule.GlobalMapBanEntriesFor(record, record.BoNumber))
            {
                if (SameName(entry.Name, current)) continue;
                if (!SameName(entry.Name, item.Name)) continue;
                note = $"地图全局禁用：第{entry.BoNumber}局已选过";
                return false;
            }
        }

        // ③ 同一 BO 内地图不重复
        if (slot.IsMap)
        {
            foreach (var other in schedule.Halves.Where(h => h.BoNumber == record.BoNumber))
            {
                if (!SameName(other.MapName, current) && SameName(other.MapName, item.Name))
                {
                    note = "同一 BO 内已经选了这张图";
                    return false;
                }

                foreach (var ban in other.MapBans)
                {
                    if (SameName(ban, current) || !SameName(ban, item.Name)) continue;
                    note = "同一 BO 内已经禁用这张图";
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>本半场里已经用掉的名字与原因（两支队伍的 ban 与 pick、以及地图都算）。</summary>
    public static List<(string Name, string Reason)> UsedInHalf(MatchHalfRecord record)
    {
        var used = new List<(string, string)>();

        foreach (var ban in record.MapBans) Add(used, ban, "本半场已经禁用这张图");
        Add(used, record.MapName, "本半场已经选了这张图");

        foreach (var side in new[] { record.Home, record.Away })
        {
            foreach (var ban in side.Bans) Add(used, ban.Name, "本半场已经禁用");
            foreach (var pick in side.Picks) Add(used, pick.Name, "本半场已经用过");
        }

        return used;
    }

    /// <summary>名字比较：去首尾空白 + 忽略大小写。</summary>
    public static bool SameName(string? a, string? b)
        => string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    private static void Add(List<(string Name, string Reason)> used, string? name, string reason)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        used.Add((name.Trim(), reason));
    }
}

/// <summary>
/// **按实际可用宽度自适应横 / 竖的排布**：先试横向一行；当前宽度放不下时改成竖向（每个元素占一行）。
///
/// <para>判定用的是宿主的真实可用宽度（<see cref="FrameworkElement.ActualWidth"/>），
/// **不写死"某张卡片必须横排 / 必须竖排"**：宽度一变（右栏加宽、窗口缩放、卡片从收起变显示）
/// 就在 <c>SizeChanged</c>（只管宽度，高度变化忽略，免得来回抖）里重排一次。
/// 每一项的"所需宽度"由调用方给（一般是"标签宽 + 选择器最小宽"）。</para>
///
/// <para>零件仍然只用既有的 <see cref="Grid"/> / <see cref="Border"/> / <see cref="TextBlock"/> /
/// <see cref="Button"/>：不写自定义 `ControlTemplate`、不用 `CheckBox`
/// （见 docs/DEVELOPMENT.md §14 的 0.3.3）。</para>
/// </summary>
internal sealed class AdaptiveStrip
{
    private readonly Grid _grid = new();
    private readonly List<(FrameworkElement Item, double Required)> _items = new();
    private readonly double _gap;

    private bool _vertical;
    private bool _arranged;

    /// <param name="gap">元素之间的间隙（横向时是右间距，竖向时是下间距）。</param>
    public AdaptiveStrip(double gap = 6)
    {
        _gap = gap;

        _grid.SizeChanged += (_, e) =>
        {
            // 只看宽度：高度变化（比如换了一行）不触发重排，避免"排一次 → 高度变 → 再排一次"
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 0.5) return;
            Arrange();
        };
    }

    /// <summary>塞进卡片里的控件。</summary>
    public FrameworkElement Root => _grid;

    /// <summary>现在的排布是不是竖向（探针 / 自检读它）。</summary>
    public bool IsVertical => _vertical;

    /// <summary>里面有几个元素。</summary>
    public int ItemCount => _items.Count;

    /// <summary>横向一行所需的宽度（各项所需宽度之和 + 间隙）。</summary>
    public double RequiredWidth => _items.Sum(i => i.Required) + Math.Max(0, _items.Count - 1) * _gap;

    /// <summary>宿主现在的可用宽度（还没布局时是 0）。</summary>
    public double AvailableWidth => _grid.ActualWidth;

    /// <summary>加一个元素并给它"横向排布时至少要多宽"。</summary>
    public void Add(FrameworkElement item, double requiredWidth)
    {
        _items.Add((item, Math.Max(0, requiredWidth)));
        _grid.Children.Add(item);
        _arranged = false;
        Arrange();
    }

    /// <summary>
    /// 按现在的可用宽度重排一次。<paramref name="force"/> = true 时即使判定没变也重建一遍
    /// （探针把宽度改小之后直接调它，不等消息循环）。
    /// </summary>
    public void Arrange(bool force = false)
    {
        double available = _grid.ActualWidth;

        // 还没量到宽度（第一次布局之前）时先按横向摆；布局一到就走 SizeChanged 重排
        bool vertical = available > 0 && RequiredWidth > available + 0.5;

        if (!force && _arranged && vertical == _vertical) return;

        _vertical = vertical;
        _arranged = true;

        _grid.ColumnDefinitions.Clear();
        _grid.RowDefinitions.Clear();
        _grid.Children.Clear();

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i].Item;
            bool last = i == _items.Count - 1;

            if (_vertical)
            {
                item.Margin = new Thickness(0, 0, 0, last ? 0 : _gap);
                _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(item, 0);
                Grid.SetRow(item, i);
            }
            else
            {
                item.Margin = new Thickness(0, 0, last ? 0 : _gap, 0);
                _grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star),
                    MinWidth = _items[i].Required,
                });

                Grid.SetRow(item, 0);
                Grid.SetColumn(item, i);
            }

            _grid.Children.Add(item);
        }
    }
}
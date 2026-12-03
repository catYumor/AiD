using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EsportsDirector.Core;

using EsportsDirector.UI.Flow;

namespace EsportsDirector.UI;

/// <summary>
/// <summary>
/// 主窗口右栏「赛程」卡片。自上而下是一条细冻结区 + 一块可滚动的卡片区：
///
/// <code>
/// ┌─（Grid 第一行：**冻结区，不随下方滚动**）──────────────────────┐
/// │ BO3 · 4 局 · 8 个半场                                        │  ← 概览（局数 / 半场数只从规则推）
/// │ 求生者 [队名]  [⇄ 交换]  [队名] 监管者                        │  ← 选边行（队名取 PreMatchInfo，颜色不动）
/// │ 第 3 / 11 张                                                 │  ← 进度提示（只读文字）
/// │ 第1局上半场 · 地图 月亮河公园 · 已填 5/11                     │  ← 摘要
/// ├─（Grid 第二行：**可滚动区**）──────────────────────────────────┤
/// │ [地图选择]  ✓锁定                           上一步 下一步    │  ← 已操作过的留在视野里（锁定态）
/// │ [禁用求生者 2 名] ✓锁定                                       │
/// │ [选择求生者 2 名]           ← 当前这张（可编辑、不灰）          │
/// └──────────────────────────────────────────────────────────────┘
/// </code>
///
/// <para>**没有"选择局 / 上半场下半场"选择器**（用户要求去掉）：半场由流程推进决定 ——
/// 在本半场的最后一张卡片上点「下一步」就自动进入下一个半场（<see cref="GoToNextHalf"/>），
/// 局数与半场总数仍由 <see cref="PreMatchInfo.BestOf"/> + 规则裁剪推导，一个数字都不写死。
/// 也没有全局禁用条（那只是"展示"）：模型里按队伍 × 阵营算全局禁用的逻辑还在
/// （导出 / overlay 用），但 **2.3.0 起角色槽的选择器不再按它拦截**；
/// 地图槽的全局禁用与同 BO 去重拦截保持不变。</para>
///
/// <para>**九条不变量（改之前先读一遍）**：</para>
/// <list type="number">
///   <item>**槽位不是写死的**：打几个 BO 由 <see cref="PreMatchInfo.BestOf"/> +
///         <see cref="MatchRuleSet.BuildUsage"/> 裁出来，每个半场有哪些槽位、各几个
///         由 <see cref="ScheduleSlotPlanner"/> 从规则步骤里读；卡片标题里的数量也从同一个地方推；</item>
///   <item>**每个半场只有一份卡片序列**：每次重绑半场时**重建**卡片（卡片数量是规则的函数，
///         与切过几个半场无关），但**输入框那几样（得分 / 用时）只有一份实例**、
///         由最后一张「结算数据」卡片复用它；</item>
///   <item>**已操作过的卡片留在视野里**：卡片全部建好（一份实例），可见的是"当前这张 + 它上面点过
///         `下一步` 的"（见 <see cref="ScheduleFlowContext.Show"/>）—— 已锁定 / 已录入的那几张继续以
///         锁定态显示自己录入的值，只有**还没推进到**的才 <c>Collapsed</c>：用户要求"不必要同时展示多个"
///         仍然成立，同时"已经操作过的卡片还是要看到的"；</item>
///   <item>**卡片不残留上一个半场的绑定**：卡片的事件处理器读的是"当前记录"
///         （<see cref="ScheduleFlowContext.Record"/>），不在闭包里捕获某个半场；</item>
///   <item>**切换半场与「上一步」都只清界面，绝不清数据**：模型里的值一条都不动，
///         所以切回来时原来填的会原样出现（"切走再切回原样"这条从 0.4.9 起就是红线）；</item>
///   <item>**填写立刻进模型**：每次选择 / 输入都直接写 <c>_project.Schedule</c> 里的
///         <see cref="MatchHalfRecord"/>（界面上不留副本）；</item>
///   <item>**不可选的会被标出并拦掉**：本半场已用 / 地图槽的全局禁用 / 同一 BO 的同一张图，
///         在候选列表里变暗，点它给可读原因（<see cref="ScheduleSlotAvailability"/>）；
///         **2.3.0 起角色槽放宽**：只拦"本半场不重复"，不做全局禁用拦截；</item>
///   <item>**每半局自动换边**：进入下一个半场时把两队阵营自动对调（等价于原先 `换边` 的语义）；</item>
///   <item>界面只用既有的 `Ed*` 键与 <see cref="EditorChrome"/> 的零件，
///         **不用 `CheckBox`、不写自定义 `ControlTemplate`、不加装饰符号、不加括号说明**；
///         卡片内部的槽位排布按**实际可用宽度**自适应横竖（<see cref="AdaptiveStrip"/>）。</item>
/// </list>
/// </summary>
internal sealed class SchedulePanel
{
    private static readonly MatchHalf[] Halves = [MatchHalf.Upper, MatchHalf.Lower];

    private readonly MainWindow _main;
    private readonly StackPanel _frozenHost;
    private readonly ScrollViewer _scroll;

    /// <summary>**主窗口右栏**里卡片序列的宿主：卡片序列挂在这里（<see cref="_cardList"/>）。</summary>
    private readonly StackPanel _root;

    // ---------------------------------------------------------------- 冻结区（赛前信息块 + 右侧交换按钮 + 下方确认）
    /// <summary>
    /// 换边按钮（Figma 的 `交换按钮` 103×78）：**在赛前信息块右侧**、竖直排（不是原来那条
    /// "求生者 [队名] ⇄ [队名] 监管者" 的选边行 —— 那一行不在 Figma 里，已经整行删掉）。
    /// </summary>
    private readonly Button _swap;

    /// <summary>
    /// 赛前信息块**下面**那颗确认按钮（Figma：`赛前信息` → `确认按钮` → 一张张功能卡）。
    /// 当前上场（4 求生 + 1 监管）填完才可点；点它前进到第一张功能卡。
    /// </summary>
    private readonly Button _stepConfirm;

    /// <summary>「当前上场」确认按钮置灰时的原因（不再有悬停提示；用户选择时的反馈写进底部状态栏）。</summary>
    private string _stepConfirmReason = string.Empty;

    /// <summary>**「当前上场」区**（评论 #12 + 用户确认）：求生侧 4 个下拉 + 监管侧 1 个下拉。</summary>
    private readonly StackPanel _onFieldHost = new();
    private readonly TextBlock _onFieldSurTeam = EditorChrome.Label(string.Empty, 13, 4);
    private readonly TextBlock _onFieldHunTeam = EditorChrome.Label(string.Empty, 13, 4);

    /// <summary>
    /// 「当前上场」两队队名旁的地图 BP 按钮（1.0.63）：**按队伍归属区分文字** ——
    /// 选图队伍那侧写「选图」、对方那侧写「禁用地图」；只有地图 BP 卡是当前卡片时两颗都可用。
    /// **1.0.65（用户要求）：两颗按钮配色完全一致** —— 地图 BP 进行中都是一种强调色，
    /// 不可用时都是同一种置灰；不再有"当前阶段高亮一侧"的差异（只有文字不同）。
    /// 归属来自规则（<see cref="MatchRuleSet.MapPickActor(int)"/>；ban = 对方）与本半场两队阵营。
    /// **2.3.0（用户要求）：点任一颗 = 把归属切到对方队伍**，两颗按钮的文字随即互换
    /// （见 <see cref="OnMapPickButtonClick"/>）。
    /// </summary>
    private readonly Button _onFieldSurMapPick = NewMapPickButton();
    private readonly Button _onFieldHunMapPick = NewMapPickButton();

    private string _mapPickStage = string.Empty;
    private int _mapPickCardIndex = -1;
    private bool _mapPickHighlighted;
    private string _mapPickLastAction = string.Empty;

    /// <summary>1.0.63：本轮归属（"队伍1 选图 / 队伍2 禁用"）；推不出时为空。</summary>
    private string _mapPickOwnerText = string.Empty;

    /// <summary>1.0.63：本轮选图队伍（<see cref="MatchActor.Home"/> / <see cref="MatchActor.Away"/>）。</summary>
    private MatchActor _mapPickActor = MatchActor.None;

    /// <summary>1.0.63：本轮 ban 图队伍（= 选图队伍的对方）。</summary>
    private MatchActor _mapPickBanActor = MatchActor.None;

    /// <summary>1.0.65：两颗按钮的"可用态"（两颗同色同态；两个探针都读它，语义 = 地图 BP 进行中）。</summary>
    private bool _mapPickPickHighlighted;
    private bool _mapPickBanHighlighted;

    /// <summary>1.0.63：归属对应的两颗按钮（选图那侧 / 禁用那侧）。</summary>
    private Button? _mapPickOwnerButton;
    private Button? _mapBanOwnerButton;
    private readonly Border _onFieldSurBlock = NewOnFieldBlock(PlayerCamp.Sur);
    private readonly Border _onFieldHunBlock = NewOnFieldBlock(PlayerCamp.Hun);
    /// <summary>
    /// 求生侧 4 个下拉的格子：**2 行 × 2 列**（用户要求改成 2×2：每格宽度约翻倍，完整 ID 能露出来；
    /// 监管侧那 1 个下拉仍在求生块右侧）。in-match 的赛程信息列宽 520
    /// （见 <see cref="MainWindow.InMatchScheduleColumnWidth"/>），2×2 后每格约 140~150px。
    /// compact + 省略号模式仍保留，只有真的放不下时才截断（完整 ID 在模型与展开的候选列表里）。
    /// </summary>
    private readonly Grid _onFieldSurSlots = new();
    private readonly StackPanel _onFieldHunSlot = new();
    private readonly List<ScheduleSlotPicker> _onFieldSurPickers = new();
    private ScheduleSlotPicker? _onFieldHunPicker;

    /// <summary>正在按模型刷「当前上场」的下拉（避免把 Show 当成用户选择）。</summary>
    private bool _paintingOnField;

    /// <summary>卡片序列的宿与上下文（每次重绑半场时重建）。</summary>
    /// <summary>当前卡片的标题（给主窗口的流程轨道判断“天赋 / 得分录入”这类数据步骤用）。</summary>
    internal string CurrentCardTitleForProbe => _flow.CurrentTitle;

    /// <summary>当前半场全部卡片标题（主窗口「编辑步骤」下拉用）。</summary>
    internal IReadOnlyList<string> CardTitlesForProbe => _flow.Cards.Select(card => card.Title).ToList();

    internal int CurrentCardIndexForProbe => _flow.CurrentIndex;

    /// <summary>
    /// 2.3.2（用户：所有信息随时可改）：把当前半场全部卡片展开并解锁；只允许编辑，
    /// 不改变当前流程卡片，也不让「确认」按钮自动推进。
    /// </summary>
    /// <summary>2.3.3：按右栏 9 状态过滤中央旧赛程卡，作为迁移过渡。</summary>
    internal void ShowCardsForState(FlowStepKind kind)
    {
        if (_flow.Cards.Count == 0) return;
        static bool IsRole(string t) =>
            t.Contains("本局BP设置", StringComparison.Ordinal)
            || t.StartsWith("禁用求生者", StringComparison.Ordinal)
            || t.StartsWith("选择求生者", StringComparison.Ordinal)
            || t.StartsWith("禁用监管者", StringComparison.Ordinal)
            || t.StartsWith("选择监管者", StringComparison.Ordinal)
            || t == "求生角色分配";
        static bool IsSelection(string t) =>
            t.StartsWith("求生天赋", StringComparison.Ordinal)
            || t.StartsWith("监管天赋", StringComparison.Ordinal);

        foreach (ScheduleCard card in _flow.Cards)
        {
            bool show = kind switch
            {
                FlowStepKind.MapBp => card.Title is "禁用地图" or "选择地图",
                FlowStepKind.RoleBp => IsRole(card.Title),
                FlowStepKind.Selection => IsSelection(card.Title),
                FlowStepKind.Gameplay => card.Title == "得分录入",
                _ => true,
            };
            if (card.CardBorderForProbe is FrameworkElement border)
                border.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>2.3.3：同一状态对应的卡片下标（给右栏页签用）。</summary>
    internal IReadOnlyList<int> StateCardIndices(FlowStepKind kind)
    {
        static bool IsRole(string t) =>
            t.Contains("本局BP设置", StringComparison.Ordinal)
            || t.StartsWith("禁用求生者", StringComparison.Ordinal)
            || t.StartsWith("选择求生者", StringComparison.Ordinal)
            || t.StartsWith("禁用监管者", StringComparison.Ordinal)
            || t.StartsWith("选择监管者", StringComparison.Ordinal)
            || t == "求生角色分配";
        static bool IsSelection(string t) =>
            t.StartsWith("求生天赋", StringComparison.Ordinal)
            || t.StartsWith("监管天赋", StringComparison.Ordinal);
        var result = new List<int>();
        for (int i = 0; i < _flow.Cards.Count; i++)
        {
            string title = _flow.Cards[i].Title;
            bool match = kind switch
            {
                FlowStepKind.PreMatch => title == "开场倒计时",
                FlowStepKind.MapBp => title is "禁用地图" or "选择地图",
                FlowStepKind.RoleBp => IsRole(title),
                FlowStepKind.Selection => IsSelection(title),
                FlowStepKind.Gameplay => title == "得分录入",
                _ => false,
            };
            if (match) result.Add(i);
        }
        return result;
    }

    internal void EditAllCards()
    {
        foreach (ScheduleCard card in _flow.Cards)
        {
            card.Load();
            card.SetVisible(true);
            card.Unlock();
            card.SetNextHint(null);
            card.SetButtons(canBack: false, canForward: false);
        }
    }

    /// <summary>退出“编辑全部”：恢复当前卡片前后的可见性 / 锁定状态。</summary>
    internal void ExitEditAllCards() => _flow.Show(_flow.CurrentIndex, scroll: false);

    /// <summary>2.3.2：手动推进半场（只由显式按钮调用，不会在录入完成时自动发生）。</summary>
    internal bool AdvanceHalfManually() => _flow.AdvanceHalf?.Invoke() == true;

    internal bool ManualReadyMode
    {
        get => _flow.ManualReadyMode;
        set => _flow.ManualReadyMode = value;
    }

    private readonly StackPanel _cardList = new();
    private readonly ScheduleFlowContext _flow;
    private readonly List<ScheduleCard> _cards = new();

    // 1.0.1：卡片与面板**解耦** —— 这块面板只负责"宿主 + 滚动"，不再给卡片序列设宽度 / 最小宽度 /
    // 对齐方式（那三项随宿主的可用宽度走）。

    private MatchRuleSet? _rules;
    private PreMatchInfo? _preMatch;

    /// <summary>
    /// 订阅着的池子集（**就是工程里那一份 <c>Project.Pools</c> 实例**，与「游戏信息编辑」改的是同一个）。
    /// 它一变（增 / 删 / 改名 / 换图）就让每张卡片的槽位选择器重取候选 —— 一处订阅、一处刷新。
    /// </summary>
    private GamePools? _pools;

    /// <summary>填写区现在绑定到哪个半场。**这是界面状态，不是数据副本**（数据全在模型里）。</summary>
    private MatchHalfRecord? _currentRecord;

    /// <summary>
    /// 现在填的是第几局、哪个半场。**只由流程推进决定 —— 界面上没有选择器**：
    /// 在本半场的最后一张卡片上点「下一步」就自动进入下一个半场（<see cref="GoToNextHalf"/>，
    /// 用的是"局 × 上下半场"的自然顺序），进入下半场时按 0.5.0 既有规则自动换边。
    /// </summary>
    private int _selectedBo = 1;
    private MatchHalf _selectedHalf = MatchHalf.Upper;

    /// <summary>**正在把模型里的值写回控件**（不是用户输入）：这时的 <c>TextChanged</c> 一律忽略。</summary>
    private bool _rebinding;

    private bool _refreshing;

    /// <summary>本次会话里已经自动换过边的半场（键 = <c>局号:半场</c>）。</summary>
    private readonly HashSet<string> _autoSwapped = new(StringComparer.Ordinal);

    /// <summary>
    /// 点「下一步」时发现小分不在五种组合里 → 二次确认。默认弹 MessageBox；
    /// 自检 / 自动化可以换成一个只记账、直接返回 true / false 的委托（不会卡在模态框上）。
    /// </summary>
    internal Func<string, bool> ConfirmAdvance { get; set; } = _ => true;

    /// <summary>半场「得分录入」确认（2.1.3）：外壳用它把「流与控件控制」跳到「等待」。</summary>
    internal Action? HalfSettled { get; set; }

    /// <summary>
    /// 比分填写状态下点右栏「下一状态」时提交当前半场比分：
    /// 把分数结算进模型并重算 BO / 系列比分 / 全局禁用，但不推进卡片本身。
    /// </summary>
    internal void CommitScoreForNextState()
    {
        if (CurrentCard is not SettlementCard) return;
        _currentRecord?.Settle();
        HalfSettled?.Invoke();
    }

    /// <summary>2.3.3：新右栏只显示当前卡，不保留已操作过的旧卡。</summary>
    public bool SingleCardMode { get; set; }    private bool _applyingSingleCardVisibility;

    internal void ApplySingleCardVisibility()
    {
        if (!SingleCardMode || _applyingSingleCardVisibility) return;
        _applyingSingleCardVisibility = true;
        try
        {
            _flow.Show(_flow.CurrentIndex, scroll: false);
            for (int i = 0; i < _flow.Cards.Count; i++)
                _flow.Cards[i].Root.Visibility = i == _flow.CurrentIndex ? Visibility.Visible : Visibility.Collapsed;
            // 只保留单卡后，旧滚动偏移可能已经越过唯一可见的卡，导致中心区域看起来全空。
            _scroll.ScrollToVerticalOffset(0);
            FitCurrentCardToViewport();
        }
        finally
        {
            _applyingSingleCardVisibility = false;
        }
    }

    /// <summary>
    /// 小窗口适配：当前卡按可用视口整体等比缩小，保证确认按钮也能露出来。
    /// 窗口够大时缩放为 1，不改变原尺寸。
    /// </summary>
    /// <summary>把当前单卡滚到底部，让卡片自带的「确认」露出来（小窗口也可见）。</summary>
    internal void ScrollToConfirm()
    {
        if (!SingleCardMode) return;
        _scroll.UpdateLayout();
        _scroll.ScrollToEnd();
    }

    private void FitCurrentCardToViewport()
    {
        // 自动化自检按原尺寸量卡片几何，不做缩放；缩放只服务正常产品窗口。
        if (App.AutomationMode) return;
        if (_flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is not { } card) return;
        if (_scroll.ActualWidth < 40 || _scroll.ActualHeight < 40) return;

        card.Root.LayoutTransform = null;
        double availableWidth = Math.Max(40, _scroll.ActualWidth - 10);
        // 只按宽度适配：小窗口不把整张卡压成缩略图，高度通过滚动查看。
        card.Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double desiredWidth = Math.Max(1, card.Root.DesiredSize.Width);
        double scale = Math.Min(1.0, availableWidth / desiredWidth);
        card.Root.LayoutTransform = scale < 0.999
            ? new ScaleTransform(scale, scale)
            : null;

        // 卡高度通常超过视口：默认滚到底部，保证「确认」按钮露出来。
        _scroll.UpdateLayout();
        if (card.Root.DesiredSize.Height * scale > _scroll.ActualHeight - 8)
        {
            _scroll.ScrollToEnd();
            // 等卡片完成本次布局后再滚一次，避免拿到旧的 extent。
            _scroll.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (SingleCardMode) _scroll.ScrollToEnd();
            }));
        }
    }

    public SchedulePanel(StackPanel frozenHost, ScrollViewer scroll, StackPanel cardHost, MainWindow main)
    {
        _frozenHost = frozenHost;
        _scroll = scroll;
        _scroll.SizeChanged += (_, _) =>
        {
            if (SingleCardMode) ApplySingleCardVisibility();
        };
        _root = cardHost;
        _main = main;

        // ---------------- 冻结区 = Figma 的「赛前信息」块 ----------------
        // 顺序：当前上场块（含两队队名 + 5 个下拉 + **两块之间的交换按钮**）→ 确认 → 一张张功能卡
        // → 天赋 → 得分录入 → 下一场。
        // 1.0.2（用户要求）：交换按钮从"面板右上角"挪到**求生块与监管块之间的空隙**、垂直居中，
        // 所以它必须在「当前上场」建之前就存在（见 BuildOnFieldSection 里的三列 blocks）。
        _swap = new Button
        {
            Content = "⇄",
            FontSize = EditorChrome.Font("EdFontReadout", 14),
            MinWidth = 40,
            MinHeight = 34,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(8, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (EditorChrome.Style("EdBoButton") is { } swapStyle) _swap.Style = swapStyle;
        _swap.Click += (_, _) => OnSwapSidesClick();

        BuildOnFieldSection();

        _stepConfirm = new Button
        {
            Content = "确认",
            FontSize = EditorChrome.Font("EdFontBody", 12),
            MinHeight = 28,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(1, 8, 1, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // 1.0.22（用户要求）：置灰必须是**灰底灰字**，不只是半透明；专用样式只覆盖禁用态三色。
        if ((EditorChrome.Style("EdConfirmButton") ?? EditorChrome.Style("EdAccentButton")) is { } stepStyle) _stepConfirm.Style = stepStyle;
        _stepConfirm.Click += (_, _) => OnStepConfirmed();

        _frozenHost.Children.Add(_onFieldHost);
        _frozenHost.Children.Add(_stepConfirm);
        // ---------------- 可滚动区：卡片序列 ----------------
        _root.Children.Add(_cardList);

        _flow = new ScheduleFlowContext(main, _cardList, text => _main.SetStatus(text))
        {
            ScrollTo = card => ScrollToCard(card),
            AdvanceHalf = GoToNextHalf,          // 本半场最后一张卡片 → 下一个半场的第一张

            ConfirmAdvance = message => ConfirmAdvance(message), // 小分不合规时点「下一步」的二次确认
        };

        // 默认的二次确认走主窗口的 MessageBox（自检可以在此之前把 ConfirmAdvance 换掉）
        ConfirmAdvance = message => _main.ConfirmScheduleAdvance(message);

        // 2.1.3：半场录入完成 → 转给外壳（主窗口监听的 HalfSettled）
        _flow.HalfSettled = () => HalfSettled?.Invoke();

        _flow.ProgressChanged = (index, total) => ProgressChanged?.Invoke(index, total);

        // 1.0.61：「选图」按钮的实时同步 —— 卡片推进（轮到 / 轮过地图 BP）与槽位写入都走这里。
        _flow.StateChanged += (_, _) => PaintMapPickButtons();
        _flow.DataChanged = PaintMapPickButtons;

        Reload();
    }

    // ================================================================ 当前上场（评论 #12 / #8）

    /// <summary>
    /// 建「当前上场」那一条：标题 + 两队队名（**蓝 = 求生方、红 = 监管方**）+ 求生侧 4 个下拉 +
    /// 监管侧 1 个下拉 + 一行可读校验文字。下拉的候选**每次展开时现算**（来自赛前名单），
    /// 求生侧 4 个位置互斥、监管侧与求生侧也互斥 —— 写入走 <see cref="MatchHalfRecord"/> 的 API。
    /// </summary>
    private void BuildOnFieldSection()
    {
        // 赛前信息块左边贴齐
        _onFieldHost.Margin = new Thickness(1, 0, 0, 0);

        var title = EditorChrome.Title("当前上场：", EditorChrome.Font("EdFontHeading", 13));
        title.Margin = new Thickness(0, 0, 0, 2);
        _onFieldHost.Children.Add(title);

        // 1.0.2（用户要求）：队名字号放大到 16、**在各自队伍那一块里居中**（不是靠左 / 靠右）。
        foreach (var teamName in new[] { _onFieldSurTeam, _onFieldHunTeam })
        {
            teamName.FontSize = EditorChrome.Font("EdFontDisplay", 16);   // {typography.lead} 的紧凑档（自检断言 16）。
            teamName.FontWeight = FontWeights.SemiBold;
            teamName.HorizontalAlignment = HorizontalAlignment.Stretch;
            teamName.TextAlignment = TextAlignment.Center;
            teamName.TextTrimming = TextTrimming.CharacterEllipsis;
            teamName.Margin = new Thickness(0, 0, 0, 3);
        }

        // 求生侧 = **2×2 等宽等高格子**（用户要求改成 2×2：每格宽度约翻倍，选手 ID 尽量外露；
        // 监管侧那 1 个下拉仍在求生块右侧）。行高由下拉自身（34）撑出来，所以两行天然等高。
        const int surColumns = 2;
        for (int c = 0; c < surColumns; c++)
            _onFieldSurSlots.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < MatchHalfRecord.OnFieldSurvivorCount / surColumns; r++)
            _onFieldSurSlots.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 队名 + 下拉都装进各自的色块里：这样"队名居中"就是**相对各自队伍的位置**居中。
        var surBody = new StackPanel();
        surBody.Children.Add(BuildTeamNameRow(_onFieldSurTeam, _onFieldSurMapPick, PlayerCamp.Sur));
        surBody.Children.Add(_onFieldSurSlots);
        _onFieldSurBlock.Child = surBody;

        var hunBody = new StackPanel
        {
            // 与求生块等高之后，队名 + 下拉作为一个整体在块内**垂直居中**。
            // 下拉自己再在块内**水平居中**（见下面 _onFieldHunPicker.Root.HorizontalAlignment）。
            VerticalAlignment = VerticalAlignment.Center,
        };
        hunBody.Children.Add(BuildTeamNameRow(_onFieldHunTeam, _onFieldHunMapPick, PlayerCamp.Hun));
        hunBody.Children.Add(_onFieldHunSlot);
        _onFieldHunBlock.Child = hunBody;

        // 三列：求生块（吃满剩余宽度）| **交换按钮（Auto，垂直居中）** | 监管块（Auto）
        var blocks = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_onFieldSurBlock, 0);
        blocks.Children.Add(_onFieldSurBlock);

        Grid.SetColumn(_swap, 1);
        blocks.Children.Add(_swap);

        Grid.SetColumn(_onFieldHunBlock, 2);
        blocks.Children.Add(_onFieldHunBlock);

        _onFieldHost.Children.Add(blocks);

        for (int i = 0; i < MatchHalfRecord.OnFieldSurvivorCount; i++)
        {
            int slot = i;

            // 1.0.2（用户要求）：求生者名字在框内**居中**；求生 / 监管两侧下拉**统一尺寸**
            // （都是 compact：字号 12 / 高 34 / 内距 3；▼ 28 宽，与显示框等高）。
            var picker = new ScheduleSlotPicker("求生上场", 44,
                () => BuildOnFieldOptions(PlayerCamp.Sur, slot),
                item => OnOnFieldPicked(PlayerCamp.Sur, slot, item), _main.SetStatus, null,
                compact: true, ellipsis: true, allowEmpty: false, showThumbnails: false);    // 当前上场是正向选择：没有"空"

            // 2×2：四格右 / 下各留 2px（格子之间 4px 空隙），四个下拉的 ActualWidth/Height 完全一致。
            int row = slot / surColumns;
            int column = slot % surColumns;
            picker.Root.Margin = new Thickness(0, 0, 2, 2);
            Grid.SetRow(picker.Root, row);
            Grid.SetColumn(picker.Root, column);    // 列 0/1 × 行 0/1（自检断言这一条）

            _onFieldSurPickers.Add(picker);
            _onFieldSurSlots.Children.Add(picker.Root);
        }

        _onFieldHunPicker = new ScheduleSlotPicker("监管上场", 44,
            () => BuildOnFieldOptions(PlayerCamp.Hun, 0),
            item => OnOnFieldPicked(PlayerCamp.Hun, 0, item), _main.SetStatus, null,
            compact: true, allowEmpty: false, showThumbnails: false);    // 当前上场是正向选择：没有"空"

        _onFieldHunSlot.Children.Add(_onFieldHunPicker.Root);

        // 1.0.3：▼ 变成 28 宽之后，Auto 宽的监管块（队名撑出来的宽度）会让这个显示框比求生格子宽一截；
        // 把它的整体宽度**绑定**到求生格子的实际宽度 —— 求生 / 监管仍是"一套控件"的尺寸。
        // 用绑定而不是 SizeChanged：首帧布局时子控件的 ActualWidth 还是 0，事件里读到 0 就再也不会对齐。
        _onFieldHunPicker.Root.HorizontalAlignment = HorizontalAlignment.Center;
        _onFieldHunPicker.Root.SetBinding(FrameworkElement.WidthProperty,
            new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth))
            {
                Source = _onFieldSurPickers[0].Root,
                Mode = System.Windows.Data.BindingMode.OneWay,
            });
    }

    /// <summary>
    /// 队名 + 行尾「选图 / 禁用地图」按钮的一行（1.0.65）。
    /// **队名与按钮分两列**：队名在剩余空间里居中（过长省略号），按钮固定在右列 ——
    /// 1.0.64 之前队名横跨整行、按钮叠在上面，按钮文字变长（「禁用地图」）时会挡住队名（用户反馈）。
    /// </summary>
    private Grid BuildTeamNameRow(TextBlock teamName, Button mapPick, PlayerCamp camp)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(teamName, 0);
        teamName.Margin = new Thickness(0);
        teamName.Padding = new Thickness(4, 0, 4, 0);
        teamName.HorizontalAlignment = HorizontalAlignment.Center;
        teamName.TextAlignment = TextAlignment.Center;
        teamName.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(teamName);

        mapPick.Tag = camp;
        mapPick.Click += OnMapPickButtonClick;
        Grid.SetColumn(mapPick, 1);
        mapPick.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(mapPick);
        return row;
    }

    /// <summary>队名旁的地图 BP 按钮（「选图」/「禁用地图」；沿用 <c>EdBoButton</c>，不新造大样式）。</summary>
    private static Button NewMapPickButton()
    {
        var button = new Button
        {
            Content = "选图",
            FontSize = EditorChrome.Font("EdFontCaption", 11),
            Padding = new Thickness(6, 1, 6, 2),
            MinWidth = 34,
            MinHeight = 22,
            Margin = new Thickness(3, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsEnabled = false,
        };
        if (EditorChrome.Style("EdBoButton") is { } style) button.Style = style;
        return button;
    }

    /// <summary>
    /// 地图 BP 按钮的实时状态（1.0.63 按归属区分文字；**1.0.65 起两颗按钮同色同态**）：
    /// 只有地图 BP 卡是当前卡片时两颗都可用（同一种强调色），否则两颗都置灰；
    /// 本半场没有地图步骤 → 隐藏。
    /// 归属由规则派生（选图队伍 = 这个 BO 的 PickMap 步骤 Actor，ban 图 = 对方），再按本半场阵营落到两颗按钮。
    /// </summary>
    private void PaintMapPickButtons()
    {
        var (pickButton, banButton, pickActor, banActor, ownerText) = ResolveMapButtons();

        int mapIndex = CurrentMapCardIndex();
        var mapCards = MapCards();
        if (_currentRecord == null || mapCards.Count == 0)
        {
            ApplyMapPickButtonState(pickButton, banButton, pickActor, banActor, ownerText,
                visible: false, enabled: false,
                stage: _currentRecord == null ? string.Empty : "本半场没有地图 BP", cardIndex: -1);
            return;
        }

        if (mapIndex >= 0)
        {
            string title = _flow.Cards[mapIndex].Title;
            // 1.0.65（用户要求）：**不管是 ban 卡还是 pick 卡，两颗按钮都同样可用、同样配色**；
            // 只有文字不同（「选图」/「禁用地图」），不再按当前阶段高亮其中一侧。
            ApplyMapPickButtonState(pickButton, banButton, pickActor, banActor, ownerText,
                visible: true, enabled: true,
                stage: $"地图 BP 进行中：「{title}」" +
                       (ownerText.Length > 0 ? $"（{ownerText}）" : string.Empty),
                cardIndex: mapIndex);
            return;
        }

        bool complete = mapCards.All(item => item.Card.IsComplete);
        ApplyMapPickButtonState(pickButton, banButton, pickActor, banActor, ownerText,
            visible: true, enabled: false,
            stage: complete ? "地图 BP 已完成" : "地图 BP 还没轮到（先完成前面的卡片）", cardIndex: -1);
    }

    /// <summary>
    /// 归属 → 两颗按钮（1.0.63）：选图队伍那侧 = 「选图」，对方那侧 = 「禁用地图」。
    /// 归属推不出（规则里这个 BO 没有选图步骤 / 写法非法）时按默认队伍1 落位，界面不空转；
    /// 两队阵营相同等异常配置下也保证两颗按钮不是同一个。
    /// </summary>
    private (Button Pick, Button Ban, MatchActor PickActor, MatchActor BanActor, string OwnerText) ResolveMapButtons()
    {
        MatchActor pickActor = _flow.Rules.MapPickActor(_flow.BoNumber);
        if (pickActor is not (MatchActor.Home or MatchActor.Away)) pickActor = MatchActor.Home;
        MatchActor banActor = pickActor.Opponent();

        PlayerCamp? pickCamp = MapBpOwnership.CampOf(_currentRecord, pickActor);
        PlayerCamp? banCamp = MapBpOwnership.CampOf(_currentRecord, banActor);

        Button sur = _onFieldSurMapPick;
        Button hun = _onFieldHunMapPick;
        Button pickButton = pickCamp == PlayerCamp.Hun ? hun : sur;
        Button banButton = banCamp == PlayerCamp.Sur ? sur : banCamp == PlayerCamp.Hun ? hun : hun;
        if (ReferenceEquals(pickButton, banButton)) banButton = ReferenceEquals(pickButton, sur) ? hun : sur;

        return (pickButton, banButton, pickActor, banActor, MapOwnerText(pickActor));
    }

    /// <summary>
    /// 归属 → 一句话文案（1.0.73 用户要求）：**直接写两队队名**（队名没填时退回「队伍1 / 队伍2」），
    /// 与规则编辑里的归属行保持同一份队名。
    /// </summary>
    private string MapOwnerText(MatchActor pickActor)
    {
        int pickIndex = pickActor.TeamIndexOf();
        int banIndex = pickActor.Opponent().TeamIndexOf();
        if (pickIndex < 0 || banIndex < 0) return string.Empty;

        var preMatch = _flow.PreMatch;
        return $"{preMatch.TeamDisplayName(pickIndex)} 选图 / {preMatch.TeamDisplayName(banIndex)} 禁用";
    }

    /// <summary>
    /// 把状态写到**归属对应的两颗按钮**上：选图那侧恒写「选图」、对方那侧恒写「禁用地图」；
    /// 显示 / 可用由调用方给；**配色两颗完全一致**（1.0.65）。**不挂 ToolTip** —— 项目红线。
    /// </summary>
    private void ApplyMapPickButtonState(Button pickButton, Button banButton, MatchActor pickActor,
        MatchActor banActor, string ownerText, bool visible, bool enabled, string stage, int cardIndex)
    {
        _mapPickStage = stage;
        _mapPickCardIndex = cardIndex;
        _mapPickOwnerText = ownerText;
        _mapPickActor = pickActor;
        _mapPickBanActor = banActor;
        _mapPickOwnerButton = pickButton;
        _mapBanOwnerButton = banButton;

        // 1.0.65（用户要求）：**两颗按钮用完全相同的配色规则** —— 地图 BP 进行中都是强调色，
        // 不可用时都是置灰；只有文字不同。两个 Highlighted 探针的语义随之改成"可用态"（同一个值）。
        _mapPickHighlighted = enabled;
        _mapPickPickHighlighted = enabled;
        _mapPickBanHighlighted = enabled;

        PaintMapButton(pickButton, "选图", visible, enabled);
        PaintMapButton(banButton, "禁用地图", visible, enabled);
    }

    /// <summary>
    /// 一颗地图 BP 按钮的文案 / 显示 / 可用 / 配色（1.0.65：**两颗按钮同一套配色**）。
    /// 可用（地图 BP 进行中）→ 强调色底 + 同色描边 + 白字；不可用 → <c>EdPanelAlt</c> 灰底 +
    /// <c>EdBorder</c> 边 + <c>EdText</c> 字。**没有任何"当前阶段高亮一侧"的差异。**
    /// </summary>
    private static void PaintMapButton(Button button, string text, bool visible, bool enabled)
    {
        button.Content = text;
        button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        button.IsEnabled = enabled;

        button.Background = enabled
            ? EditorChrome.Brush("EdAccent", Brushes.DodgerBlue)
            : EditorChrome.Brush("EdPanelAlt", Brushes.DimGray);
        button.BorderBrush = enabled
            ? EditorChrome.Brush("EdAccent", Brushes.DodgerBlue)
            : EditorChrome.Brush("EdBorder", Brushes.Gray);
        button.Foreground = enabled ? Brushes.White : EditorChrome.Brush("EdText", Brushes.White);
    }

    /// <summary>当前卡片是地图 BP 卡时返回它的下标，否则 -1（探针 / 按钮可用性共用）。</summary>
    private int CurrentMapCardIndex()
        => _flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is MapChoiceCard ? _flow.CurrentIndex : -1;

    /// <summary>本半场卡片序列里的地图 BP 卡（“禁用地图” / “选择地图”各一张）+ 下标。</summary>
    private List<(int Index, MapChoiceCard Card)> MapCards()
    {
        var cards = new List<(int Index, MapChoiceCard Card)>();
        for (int i = 0; i < _flow.Cards.Count; i++)
        {
            if (_flow.Cards[i] is MapChoiceCard map) cards.Add((i, map));
        }

        return cards;
    }

    /// <summary>
    /// 点队伍名旁的「选图」/「禁用地图」（2.3.0，用户要求）：**把地图归属切到对方队伍** ——
    /// 原来选图的队伍变成禁用、原来禁用的队伍变成选图，两颗按钮的文字随之互换
    /// （「选图」↔「禁用地图」）。归属仍然只有一份来源：<see cref="PreMatchInfo.MapPickTeamIndex"/>，
    /// 由 <see cref="MainWindow.SetMapPickTeam(int)"/> 写模型 + 同步所有 BO 的选图步骤 + 重画本面板。
    ///
    /// <para>按钮的显示 / 可用态不在这里改：重画后 <see cref="PaintMapPickButtons"/> 会按当前卡片
    /// 重新算（只有地图 BP 卡是当前卡片时两颗才可用），语义与以前一致。</para>
    /// </summary>
    private void OnMapPickButtonClick(object sender, RoutedEventArgs e)
    {
        if (_currentRecord == null) return;

        // 当前归属以面板刚画出来的为准（模型里没有选图步骤时按默认队伍1，与 ResolveMapButtons 同口径）。
        MatchActor current = _mapPickActor is MatchActor.Home or MatchActor.Away
            ? _mapPickActor
            : MatchActor.Home;

        // 整块重画会把卡片序列重建、回到第一张（BindEditor 的既有行为）——
        // 点按钮的人应该**还停在原来那张卡**上，所以先记住位置、刷新后放回去。
        int position = _flow.CurrentIndex;

        _main.SetMapPickTeam(current.Opponent().TeamIndexOf());

        if (_flow.Cards.Count > 0) GoToCard(Math.Clamp(position, 0, _flow.Cards.Count - 1));

        // 归属换了 → 文案 / 可用态按新归属重算（SetMapPickTeam 里已经刷新过一遍，
        // 这里再画一次是为了不依赖刷新时机，刷新被 _refreshing 挡住时也不会留着旧文字）。
        PaintMapPickButtons();

        _mapPickLastAction = $"地图归属切到 {_mapPickOwnerText} · 两按钮文字互换（选图 ↔ 禁用地图）";
        _main.SetStatus($"赛程信息：{_mapPickOwnerText}");
    }

    private static Border NewOnFieldBlock(PlayerCamp camp) => new()
    {
        Background = MatchSideColors.TintFor(camp),
        BorderBrush = MatchSideColors.BrushFor(camp),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(0),
        Padding = new Thickness(5, 4, 5, 4),
        Margin = new Thickness(0, 0, 6, 0),
        // 用户要求（本轮）：监管块与左侧求生块**等高**（同一个 Grid 行里默认 Stretch）。
        // 行高由求生块 2×2 的高度撑出来）；内容在块内垂直居中。
    };

    /// <summary>求生侧某个位置的候选 = **求生方那支队伍**的求生者名单；已被别的位置占掉的变暗。</summary>
    private List<ScheduleSlotOption> BuildOnFieldOptions(PlayerCamp camp, int index)
    {
        // 正向选择**不给"空"**（用户要求）：选上场选手只能换成名单里的另一名选手；
        // 界面上没有"清空这个位置"的候选；未选中就显示为空（1.0.25 起不再有「未选」占位）。
        var options = new List<ScheduleSlotOption>();

        if (_currentRecord is not { } record) return options;

        var team = _flow.TeamFor(camp);
        if (team == null) return options;

        var roster = camp == PlayerCamp.Sur ? team.Survivors : team.Hunters;
        foreach (var player in roster)
        {
            string id = player.Name.Trim();
            if (id.Length == 0) continue;

            bool taken = IsOnFieldIdTaken(record, camp, index, id);
            var item = new GamePoolItem { Name = id, Id = id };
            options.Add(ScheduleSlotOption.Of(item, !taken, taken ? "已经被另一个位置选了" : string.Empty));
        }

        return options;
    }

    /// <summary>这个 ID 是不是已经被**别的**上场位置占了（求生 4 个位置 + 监管 1 个位置都参与判重）。</summary>
    private static bool IsOnFieldIdTaken(MatchHalfRecord record, PlayerCamp camp, int index, string id)
    {
        for (int i = 0; i < MatchHalfRecord.OnFieldSurvivorCount; i++)
        {
            if (camp == PlayerCamp.Sur && i == index) continue;
            if (MatchHalfRecord.SameId(record.OnFieldSurvivorAt(i), id)) return true;
        }

        // 求生侧还要避开监管侧；监管侧自己的当前值不算"被占"（否则改不了）
        return camp == PlayerCamp.Sur && MatchHalfRecord.SameId(record.OnFieldHunterId, id);
    }

    private void OnOnFieldPicked(PlayerCamp camp, int index, GamePoolItem? item)
    {
        if (_paintingOnField || _currentRecord is not { } record) return;

        // item == null 只可能来自模型 / 自检：当前上场的候选里已经没有"空"，界面不提供清空入口。
        bool ok = camp == PlayerCamp.Sur
            ? record.TrySetOnFieldSurvivor(index, item?.Name, out string error)
            : record.TrySetOnFieldHunter(item?.Name, out error);

        if (!ok)
        {
            _main.SetStatus($"{record.Title}：{error}");
            PaintOnField(record);
            return;
        }

        // 上场名单变了：角色分配 / 天赋两张卡要按新名单重画（保留当前卡片位置）
        int current = _flow.CurrentIndex;
        Refresh();
        _flow.Show(Math.Clamp(current, 0, Math.Max(0, _flow.Cards.Count - 1)), scroll: false);

        // 1.0.2（用户要求）：面板里那行黄色 / 绿色的状态提示已整行删除；
        // 校验反馈照旧走**底部状态栏**，并且保留"还差几个人"的可读提示。
        var onFieldErrors = record.ValidateOnField(_main.Project.PreMatch);
        string titlePrefix = record.Title + "：";
        _main.SetStatus(onFieldErrors.Count == 0
            ? $"{record.Title}：{record.OnFieldSummary} · 当前上场已填完"
            : $"{record.Title}：" + string.Join("；", onFieldErrors.Take(2)
                .Select(e => e.StartsWith(titlePrefix, StringComparison.Ordinal) ? e[titlePrefix.Length..] : e)));
    }

    /// <summary>按模型刷「当前上场」：两个队名 + 5 个下拉的值 + 一行可读校验文字。</summary>
    private void PaintOnField(MatchHalfRecord record)
    {
        var preMatch = _main.Project.PreMatch;
        var surTeam = record.TeamForCamp(preMatch, PlayerCamp.Sur);
        var hunTeam = record.TeamForCamp(preMatch, PlayerCamp.Hun);

        _onFieldSurTeam.Text = TeamName(surTeam, "求生方");
        _onFieldHunTeam.Text = TeamName(hunTeam, "监管方");

        // 1.0.2（用户要求）：监管那一块只有 1 个下拉，宽度是 Auto —— 队名一长就会被裁掉。
        // 这里按队名实际需要的宽度给色块一个最小宽度（再多 16px 内距），队名仍然居中、不被切。
        _onFieldHunTeam.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // 上限 150：队名特别长时宁可省略号，也不能把求生侧 4 个格子挤到裁切（1180×720 也要可用）。
        _onFieldHunBlock.MinWidth = Math.Clamp(_onFieldHunTeam.DesiredSize.Width + 16, 96, 150);
        _onFieldSurTeam.Foreground = MatchSideColors.BrushFor(PlayerCamp.Sur);
        _onFieldHunTeam.Foreground = MatchSideColors.BrushFor(PlayerCamp.Hun);

        _onFieldSurBlock.BorderBrush = MatchSideColors.BrushFor(PlayerCamp.Sur);
        _onFieldHunBlock.BorderBrush = MatchSideColors.BrushFor(PlayerCamp.Hun);

        _paintingOnField = true;
        try
        {
            for (int i = 0; i < _onFieldSurPickers.Count; i++)
                _onFieldSurPickers[i].Show(record.OnFieldSurvivorAt(i));

            _onFieldHunPicker?.Show(record.OnFieldHunterId);
        }
        finally
        {
            _paintingOnField = false;
        }

        // 1.0.2（用户要求）：**删掉面板里那行状态提示**（黄色 / 绿色都不要）。
        // 校验结论仍然由「确认」按钮的可用性表达；"还差几个"写进底部状态栏（不再有悬停提示）。
        bool complete = record.ValidateOnField(preMatch).Count == 0;
        PaintStepConfirm(complete);
        PaintMapPickButtons();
    }

    /// <summary>赛前信息块下面那颗确认按钮：填完才可点（置灰原因留在探针里；选择时的反馈写状态栏）。</summary>
    private void PaintStepConfirm(bool complete)
    {
        _stepConfirm.IsEnabled = complete;
        _stepConfirmReason = complete
            ? "当前上场已填完：点一下进入下面的第一张功能卡"
            : "还不能进入功能卡：先在「当前上场」里把 4 名求生者 + 1 名监管者选完";
    }

    /// <summary>探针 / 自检用：当前上场确认按钮置灰时的原因（同一句用户能在状态栏看到）。</summary>
    internal string OnFieldConfirmReasonForProbe => _stepConfirmReason;

    /// <summary>
    /// 赛前信息块下面那颗「确认」：**当前上场填完（4 名求生 + 1 名监管）才可点**。
    /// 点它 = 前进到第一张功能卡（Figma 的顺序：赛前信息 → 确认 → 卡片…）。
    /// 只做"进到下一张"、**不改任何模型**。
    /// </summary>
    private void OnStepConfirmed()
    {
        if (_currentRecord is not { } record) return;

        var errors = record.ValidateOnField(_main.Project.PreMatch);
        if (errors.Count > 0)
        {
            _main.SetStatus($"{record.Title}：{string.Join("；", errors.Take(2))}");
            PaintOnField(record);
            return;
        }

        if (_flow.Cards.Count > 0) _flow.Show(0, scroll: true);
        SyncActiveHalf();   // 确认只前进卡片、不改半场；这里写一次让「确认」这条路径也覆盖到
        _main.SetStatus($"{record.Title}：当前上场已确认，接着填下面的功能卡");
    }

    /// <summary>探针 / 自检用：赛前信息块下面那颗确认按钮（可点 = 当前上场填完）。</summary>
    internal Button OnFieldConfirmForProbe => _stepConfirm;

    /// <summary>选手信息弹窗打开：把「当前上场」确认按钮从父容器真正删除；关闭时插回。</summary>
    /// <summary>
    /// 右栏「下一状态」推进前，补做当前状态最后一张卡原本由「确认」按钮触发的模型提交。
    /// 最后一张卡的确认按钮现在隐藏，不能因此丢掉角色分配确认等副作用。
    /// </summary>
    internal void CommitCurrentCardSideEffects()
    {
        if (_currentRecord == null) return;
        if (_flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is AssignmentCard
            && _currentRecord.IsSurvivorAssignmentComplete)
        {
            _currentRecord.ConfirmSurvivorAssignment();
        }
    }

    /// <summary>选手信息弹窗底部「确定」调用：校验并同步当前上场，成功返回 true。</summary>
    internal bool ConfirmOnFieldForDialog()
    {
        if (_currentRecord is not { } record) return false;
        List<string> errors = record.ValidateOnField(_main.Project.PreMatch);
        if (errors.Count > 0)
        {
            _main.SetStatus($"{record.Title}：{string.Join("；", errors.Take(2))}");
            PaintOnField(record);
            return false;
        }
        OnStepConfirmed();
        return true;
    }

    /// <summary>自检探针（2.2.2）：「上一步」是否把上一张卡的模型数据也清掉（见 ScheduleFlow.BackClearsModelProbe）。</summary>
    internal string ProbeBackClearsModel() => _flow.BackClearsModelProbe();

    /// <summary>2.2.8 自检探针：上一步撤回求生选择、重新选择后，分配卡是否出现新角色。</summary>
    internal string ProbeAssignmentRefresh() => _flow.AssignmentRefreshProbe();

    /// <summary>探针 / 自检用：交换按钮（1.0.2 起在求生块与监管块**之间**、垂直居中）。</summary>
    internal Button SwapButtonForProbe => _swap;

    /// <summary>探针 / 自检用：赛前信息块（= Figma 的 `赛前信息` 1181×282）。</summary>
    internal FrameworkElement OnFieldBlockForProbe => _onFieldHost;

    /// <summary>探针 / 自检用：确认按钮现在的可点状态（= 当前上场是否填完）。</summary>
    internal bool OnFieldConfirmEnabledForProbe => _stepConfirm.IsEnabled;

    /// <summary>探针 / 自检用：确认按钮现在的底色（置灰时必须是灰底，不是半透明蓝）。</summary>
    internal Color OnFieldConfirmBackgroundForProbe
        => (_stepConfirm.Background as SolidColorBrush)?.Color ?? Colors.Transparent;

    /// <summary>探针 / 自检用：确认按钮现在的字色（置灰时必须是灰字）。</summary>
    internal Color OnFieldConfirmForegroundForProbe
        => (_stepConfirm.Foreground as SolidColorBrush)?.Color ?? Colors.Transparent;

    /// <summary>没有半场记录时把「当前上场」清空（不留下上一个半场的名字 / 选择）。</summary>
    private void PaintOnFieldEmpty()
    {
        _onFieldSurTeam.Text = "求生方";
        _onFieldHunTeam.Text = "监管方";

        _paintingOnField = true;
        try
        {
            foreach (var picker in _onFieldSurPickers) picker.Show(string.Empty);
            _onFieldHunPicker?.Show(string.Empty);
        }
        finally
        {
            _paintingOnField = false;
        }

        PaintStepConfirm(false);
        PaintMapPickButtons();
    }

    /// <summary>探针 / 自检用：求生侧 4 个上场下拉的格子（**2 行 × 2 列**：行 0/1 × 列 0/1，四格等宽等高）。</summary>
    internal Grid OnFieldSurvivorGridForProbe => _onFieldSurSlots;

    /// <summary>探针 / 自检用：求生侧 4 个上场下拉。</summary>
    internal IReadOnlyList<ScheduleSlotPicker> OnFieldSurvivorPickersForProbe => _onFieldSurPickers;

    /// <summary>探针 / 自检用：监管侧那 1 个上场下拉。</summary>
    internal ScheduleSlotPicker? OnFieldHunterPickerForProbe => _onFieldHunPicker;

    /// <summary>探针 / 自检用：求生块（4 个下拉 + 队名）。</summary>
    internal FrameworkElement OnFieldSurvivorBlockForProbe => _onFieldSurBlock;

    /// <summary>探针 / 自检用：监管块（1 个下拉 + 队名）。</summary>
    internal FrameworkElement OnFieldHunterBlockForProbe => _onFieldHunBlock;

    /// <summary>探针 / 自检用：求生方队名（断言字号 16 + 居中）。</summary>
    internal TextBlock OnFieldSurvivorTeamForProbe => _onFieldSurTeam;

    /// <summary>探针 / 自检用：监管方队名。</summary>
    internal TextBlock OnFieldHunterTeamForProbe => _onFieldHunTeam;

    /// <summary>探针 / 自检用：求生队名旁的地图 BP 按钮（1.0.63 起可能是「选图」或「禁用地图」）。</summary>
    internal Button OnFieldSurvivorMapPickButtonForProbe => _onFieldSurMapPick;

    /// <summary>探针 / 自检用：监管队名旁的地图 BP 按钮。</summary>
    internal Button OnFieldHunterMapPickButtonForProbe => _onFieldHunMapPick;

    /// <summary>探针 / 自检用：「选图」按钮的状态文字（仅探针；按项目红线不挂 ToolTip）。</summary>
    internal string MapPickStageForProbe => _mapPickStage;

    /// <summary>探针 / 自检用：两颗按钮里是否有高亮（= 地图 BP 卡是当前卡片）。</summary>
    internal bool MapPickHighlightedForProbe => _mapPickHighlighted;

    /// <summary>探针 / 自检用：地图 BP 卡下标（-1 = 不可用 / 隐藏）。</summary>
    internal int MapPickCardIndexForProbe => _mapPickCardIndex;

    /// <summary>探针 / 自检用：最近一次点地图 BP 按钮的动作描述（空 = 没点过）。</summary>
    internal string MapPickLastActionForProbe => _mapPickLastAction;

    /// <summary>探针 / 自检用（1.0.63）：归属文字（"队伍1 选图 / 队伍2 禁用"）。</summary>
    internal string MapPickOwnerTextForProbe => _mapPickOwnerText;

    /// <summary>探针 / 自检用（1.0.63）：本轮选图队伍（Home / Away）。</summary>
    internal MatchActor MapPickActorForProbe => _mapPickActor;

    /// <summary>探针 / 自检用（1.0.63）：本轮 ban 图队伍（= 选图对方）。</summary>
    internal MatchActor MapBanActorForProbe => _mapPickBanActor;

    /// <summary>探针 / 自检用（1.0.63）：归属里「选图」那颗按钮（当前是选图队伍那侧）。</summary>
    internal Button? MapPickOwnerButtonForProbe => _mapPickOwnerButton;

    /// <summary>探针 / 自检用（1.0.63）：归属里「禁用地图」那颗按钮（对方那侧）。</summary>
    internal Button? MapBanOwnerButtonForProbe => _mapBanOwnerButton;

    /// <summary>
    /// 探针 / 自检用（1.0.65）：地图 BP 是否可用（= 当前停在地图 BP 卡）。
    /// **两颗按钮同态**，所以它与下面那个探针恒等。
    /// </summary>
    internal bool MapPickPickHighlightedForProbe => _mapPickPickHighlighted;

    /// <summary>探针 / 自检用（1.0.65）：「禁用地图」的可用态；与 <see cref="MapPickPickHighlightedForProbe"/> 恒等（同色同态）。</summary>
    internal bool MapPickBanHighlightedForProbe => _mapPickBanHighlighted;

    /// <summary>探针 / 自检用：当前上场那两队的颜色（蓝 = 求生方、红 = 监管方；取 RGB 值断言）。</summary>
    internal (Color SurTeam, Color HunTeam, Color SurBlock, Color HunBlock) OnFieldColorsForProbe
    {
        get
        {
            static Color Of(Brush? brush) => (brush as SolidColorBrush)?.Color ?? Colors.Transparent;
            return (Of(_onFieldSurTeam.Foreground), Of(_onFieldHunTeam.Foreground),
                Of(_onFieldSurBlock.BorderBrush), Of(_onFieldHunBlock.BorderBrush));
        }
    }

    /// <summary>卡片进度（当前下标 / 总张数）变了：主窗口右上角那句「第 N / M 张」据此更新。</summary>
    public event Action<int, int>? ProgressChanged;

    /// <summary>探针 / 自检用：当前那一张卡片（没有卡片时为 null）。</summary>
    public ScheduleCard? CurrentCard => _flow.Cards.ElementAtOrDefault(_flow.CurrentIndex);

    /// <summary>把订阅接到当前工程的模型上（读工程 / 换工程之后调用）。</summary>
    public void Reload()
    {
        if (_rules != null) _rules.PropertyChanged -= OnRulesChanged;
        if (_preMatch != null) _preMatch.PropertyChanged -= OnPreMatchChanged;

        _rules = _main.Project.Rules;
        _preMatch = _main.Project.PreMatch;

        _rules.PropertyChanged += OnRulesChanged;
        _preMatch.PropertyChanged += OnPreMatchChanged;

        // **候选的单一来源**：就是工程里这一份 <see cref="GamePools"/>（「游戏信息编辑」改的也是它）。
        // 订阅放在这里、不放在每个选择器里 —— 选择器会被卡片重建丢掉，订阅留着就是悬挂引用。
        if (!ReferenceEquals(_pools, _main.Project.Pools))
        {
            if (_pools != null) _pools.PropertyChanged -= OnPoolsChanged;
            _pools = _main.Project.Pools;
            _pools.PropertyChanged += OnPoolsChanged;
        }

        if (_selectedBo > _rules.UsedBoCount(_preMatch.BestOf)) _selectedBo = 1;

        Refresh();
    }

    /// <summary>
    /// 池子（游戏信息）变了：让每张已经建出来的卡片**重取一遍候选**（不重建卡片、不碰已录入的值）。
    /// <para>这就是"编辑区加了地图，赛程卡里展开立刻能选到"的那条链路 —— 与
    /// <see cref="OnRulesChanged"/> 的重画不是一回事：重画会把卡片重建，也就把锁定 / 清空状态一起丢了。</para>
    /// </summary>
    private void OnPoolsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;

        foreach (var card in _flow.Cards) card.RefreshCandidates();
    }

    /// <summary>
    /// 撤回赛程后把赛程卡**界面状态**整体复位到初始态（模型清空由调用方 <c>MatchSchedule.Clear</c> 负责）：
    /// 回到第 1 局上半场、卡片序列清空、当前上场 / 确认按钮 / 进度文字回到初始。
    /// **不重建任何半场记录** —— 回到 pre-match 后模型就是空的。
    /// </summary>
    internal void ResetForWithdraw()
    {
        _selectedBo = 1;
        _selectedHalf = MatchHalf.Upper;
        _currentRecord = null;
        _main.Project.Schedule.ClearActiveHalf();   // 回到赛前：界面光标清空，overlay 回退旧规则
        _flow.Record = null!;
        _flow.CharacterSlots = [];
        _flow.CurrentIndex = 0;
        _flow.BoNumber = 1;
        _flow.Half = MatchHalf.Upper;
        _autoSwapped.Clear();
        _sideAppliedBo.Clear();

        ClearCards();
        PaintOnFieldEmpty();
        _stepConfirm.IsEnabled = false;
        _main.SetCurrentState("当前填写 第1局上半场");

        ProgressChanged?.Invoke(0, 0);
    }

    /// <summary>选中某个半场（选择器与截图钩子都走它）。**只改界面选中态，不碰模型。**</summary>
    internal void Select(int boNumber, MatchHalf half)
    {
        _selectedBo = Math.Max(1, boNumber);
        _selectedHalf = half;
        Refresh();
    }

    /// <summary>探针 / 自检用：现在选中的是第几局、哪个半场。</summary>
    internal (int BoNumber, MatchHalf Half) Selected => (_selectedBo, _selectedHalf);

    /// <summary>探针 / 自检用：现在的卡片序列与当前位置。</summary>
    internal IReadOnlyList<ScheduleCard> Cards => _flow.Cards;

    /// <summary>探针 / 自检用：当前卡片的下标（0 起）。</summary>
    internal int CurrentCardIndex => _flow.CurrentIndex;

    /// <summary>探针 / 自检用：当前卡片是不是第一张。</summary>
    internal bool CurrentIndexIsFirst => _flow.CurrentIndex == 0;

    /// <summary>探针 / 自检用：当前卡片的标题。</summary>
    internal string CurrentCardTitle => _flow.CurrentTitle;

    /// <summary>主窗口右上角展示的进度（没有卡片时为空 = 未开始）。</summary>
    internal string ProgressTextForProbe
        => _flow.Cards.Count == 0 ? string.Empty : $"第 {_flow.CurrentIndex + 1} / {_flow.Cards.Count} 张";

    /// <summary>探针 / 自检用：现在绑在哪个半场记录上。</summary>
    internal MatchHalfRecord? CurrentRecord => _currentRecord;

    /// <summary>
    /// 这张卡顶条上那句"当前填写的是哪个半场"（`当前填写 第1局上半场`）。
    /// 主窗口顶条那句「当前填写 …」就用它（单一状态源）。
    /// </summary>
    internal string StateText => $"当前填写 第{_selectedBo}局{_selectedHalf.Label()}";

    /// <summary>探针 / 自检用：当前半场推导出来的槽位（顺序 = 规则顺序）。</summary>
    internal IReadOnlyList<ScheduleSlot> CurrentSlots { get; private set; } = [];

    /// <summary>探针（2.2.6）：**当前这张卡片**自己的槽位（和整个半场的 <see cref="CurrentSlots"/> 不同）。</summary>
    internal IReadOnlyList<ScheduleSlot> CurrentCardSlotsForProbe => _flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) switch
    {
        ChoiceCard choice => choice.SlotsForProbe,
        MapChoiceCard map => map.SlotsForProbe,
        _ => Array.Empty<ScheduleSlot>(),
    };

    /// <summary>探针 / 自检用：点一下"下一步"（走的就是界面上那颗按钮的同一条路）。</summary>
    internal void ClickNext()
    {
        if (_flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is { } card) _flow.Forward(card);
        SyncActiveHalf();
    }

    /// <summary>探针 / 自检用：点一下"上一步"。</summary>
    internal void ClickBack()
    {
        if (_flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is { } card) _flow.Back(card);
        SyncActiveHalf();
    }

    /// <summary>探针 / 自检用：跳到第 <paramref name="index"/> 张卡片（界面上点两次下一步的等价物）。</summary>
    internal void GoToCard(int index)
    {
        _flow.Show(index, scroll: true);
        SyncActiveHalf();
    }

    /// <summary>本半场自动换边过没有（探针用）。</summary>
    internal bool WasAutoSwapped(int boNumber, MatchHalf half) => _autoSwapped.Contains(Key(boNumber, half));

    // ================================================================ 事件

    /// <summary>规则一改（控制台里改了数量 / 顺序 / 类型）就重新推导卡片并重画。</summary>
    private void OnRulesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;

        // **只是池子（游戏信息）内容变了时不重建卡片**：候选是"现取"的（见 OnPoolsChanged），
        // 重建反而会把"推进到第几张 / 哪几张已锁定 / 哪张刚点上一步清空"这些界面状态一起丢掉。
        if (e.PropertyName == "Pools") return;

        // 规则变更可能发生在拖放 / 文本编辑的事件处理里：**排到下一轮消息**再整块重建，
        // 避免在 DoDragDrop 还压着鼠标捕获时把卡片控件换掉；同一轮里多次变更只刷新一次。
        ScheduleRuleRefresh();
    }

    /// <summary>已排队的规则刷新（同一轮里只排一次）。</summary>
    private bool _ruleRefreshScheduled;

    /// <summary>把"规则变了 → 重建卡片"排到 Background 优先级；<see cref="RefreshPreservingPosition"/> 负责保留定位。</summary>
    private void ScheduleRuleRefresh()
    {
        if (_ruleRefreshScheduled) return;
        _ruleRefreshScheduled = true;

        _main.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            _ruleRefreshScheduled = false;
            RefreshPreservingPosition();
        }));
    }

    /// <summary>
    /// **规则变更后的安全刷新**：整块重建卡片序列，但把当前卡片按"标题 + 同标题里的第几个"定位回去
    /// （规则改了之后卡片张数 / 标题里的数量都可能变，找不到就夹回原来的下标）。
    /// 
    /// <para>用户要求（1.0.22）：规则编辑里改完立即反映到赛程信息（卡片序列 / 当前上场 / 步数进度），
    /// 不需要重启或重开面板；这里就是"立即"那条落点。</para>
    /// </summary>
    public void RefreshPreservingPosition()
    {
        if (_refreshing) return;

        string title = CurrentCardTitle;
        int oldIndex = _flow.CurrentIndex;
        int ordinal = 0;
        for (int i = 0; i < oldIndex && i < _flow.Cards.Count; i++)
        {
            if (_flow.Cards[i].Title == title) ordinal++;
        }

        Refresh();

        int found = -1;
        int seen = 0;
        for (int i = 0; i < _flow.Cards.Count; i++)
        {
            if (_flow.Cards[i].Title != title) continue;
            if (seen++ == ordinal)
            {
                found = i;
                break;
            }
        }

        if (found < 0) found = Math.Clamp(oldIndex, 0, Math.Max(0, _flow.Cards.Count - 1));
        if (_flow.Cards.Count > 0) _flow.Show(found, scroll: false);
    }

    /// <summary>赛制（BO1/BO3/BO5）与队伍信息一变，本届打几个半局就变了。</summary>
    private void OnPreMatchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;
        Refresh();
    }

    // ================================================================ 整块重画

    public void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            Build();
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// 按模型重画这张卡。**冻结区的骨架不重建**（只改内容），可滚动区的卡片序列按当前规则重建。
    /// </summary>
    private void Build()
    {
        var schedule = _main.Project.Schedule;
        var rules = _main.Project.Rules;
        var preMatch = _main.Project.PreMatch;

        // 队名与赛制跟着赛前信息走（那是单一来源）；全局禁用按赛程重建一次，导出与摘要都是它
        schedule.SyncFromPreMatch(preMatch);
        int removed = TrimToBestOf(schedule, rules.UsedBoCount(preMatch.BestOf));
        schedule.RebuildGlobalBans(rules, _main.Project.Pools);

        var usages = rules.BuildUsage(preMatch.BestOf);
        if (usages.Count > 0) _selectedBo = Math.Clamp(_selectedBo, 1, usages.Count);

        // 局数 / 半场总数**仍然只从规则推**（BO1 → 4 个半场 / BO3 → 8 个 / BO5 → 12 个），一个数字都不写死。
        if (usages.Count == 0)
        {
            _main.SetStatus("规则里没有任何 BO 定义：先去控制台的「规则编辑」里加一个。");
            _currentRecord = null;
            _main.Project.Schedule.ClearActiveHalf();
            ClearCards();
            PaintOnFieldEmpty();
            return;
        }

        // 本届每个半场的记录都要在模型里存在（导出与全局禁用都按整届算）。
        foreach (var usage in usages)
        {
            foreach (var half in Halves)
            {
                var record = schedule.GetOrCreate(usage.GameNumber, half, usage.IsTiebreak);
                record.IsTiebreak = usage.IsTiebreak;
            }
        }

        var selectedUsage = usages[_selectedBo - 1];
        var selected = schedule.GetOrCreate(selectedUsage.GameNumber, _selectedHalf, selectedUsage.IsTiebreak);
        selected.IsTiebreak = selectedUsage.IsTiebreak;

        // 每半局结束自动换边：进入下半场时把两队阵营自动对调（每个半场只自动换一次）
        bool swapped = ApplyAutoSwap(selected);

        BindEditor(selected, selectedUsage);
        PaintOnField(selected);

        if (swapped)
            _main.SetStatus($"{selected.Title}：已自动换边 —— 队伍1{selected.Home.CampLabel} · 队伍2{selected.Away.CampLabel}");

        _main.SetCurrentState(StateText);

        if (removed > 0)
            _main.SetStatus($"赛制是 BO{preMatch.BestOf}：赛程只保留前 {rules.UsedBoCount(preMatch.BestOf)} 局，已去掉 {removed} 个超出赛制的半场记录");
    }

    /// <summary>
    /// 把超出当前赛制的半场记录去掉（BO5 改回 BO1 时，第 3、4 局不该再留在赛程里被导出）。
    /// 返回去掉了几条。
    /// </summary>
    private static int TrimToBestOf(MatchSchedule schedule, int usedBoCount)
    {
        var extra = schedule.Halves.Where(h => h.BoNumber > usedBoCount).ToList();
        foreach (var record in extra) schedule.Remove(record);
        return extra.Count;
    }

    /// <summary>
    /// 把"界面当前停在哪个半场"写进模型（**UI 光标，不是业务数据**）：overlay 底栏的
    /// GAME n FIRST/SECOND HALF 与顶栏「当前填写 第X局X半场」由同一个指针决定，不再各看各的。
    /// 只发轻量 PropertyChanged，不改赛程内容；同一个半场重复写不会发通知。
    /// </summary>
    private void SyncActiveHalf()
    {
        if (_currentRecord is { } record)
            _main.Project.Schedule.SetActiveHalf(record.BoNumber, record.Half);
        else
            _main.Project.Schedule.ClearActiveHalf();
    }

    private static string Key(int boNumber, MatchHalf half) => $"{boNumber}:{half}";

    /// <summary>
    /// **每半局结束自动换边**：进入某个半场时，如果它是**下半场**、而且这一次会话里还没给它换过，
    /// 就把两队阵营对调一次（<see cref="MatchHalfRecord.AutoSwapSides"/>，ban/pick 与角色归属、天赋一起走）。
    ///
    /// <para>为什么以"下半场"为准：参考图右侧写的就是"每半局结束自动换边" —— 一局由上半场 + 下半场组成，
    /// 所以每打完上半场进下半场时换一次。模型 <c>Validate</c> 要求一个半场里两队分处不同阵营，
    /// 自动换边正是保证这一点的机制（此前是界面上那个手动 `换边` 按钮）。</para>
    ///
    /// <para>**只换一次**（<see cref="_autoSwapped"/> 按 <c>局号:半场</c> 记账）：换边是模型改动，
    /// 不能每次重画都换一遍 —— 那样切走再切回来阵营会被换来换去。</para>
    /// </summary>
    private bool ApplyAutoSwap(MatchHalfRecord record)
    {
        if (record.Half != MatchHalf.Lower) return false;

        string key = Key(record.BoNumber, record.Half);
        if (!_autoSwapped.Add(key)) return false;

        // 下半场阵营始终 = 上半场的对调，不再依赖“先默认、再 swap”的隐式路径。
        MatchHalfRecord? upper = _main.Project.Schedule.Find(record.BoNumber, MatchHalf.Upper);
        if (upper != null)
        {
            PlayerCamp targetHome = upper.Home.Camp == PlayerCamp.Sur ? PlayerCamp.Hun : PlayerCamp.Sur;
            bool changed = record.Home.Camp != targetHome || record.Away.Camp == targetHome;
            ApplyLowerSideFromUpper(record, upper);
            if (changed)
            {
                record.ClearOnField();
                FillOnFieldFromRoster(record);
            }
            return changed;
        }

        bool swapped = record.AutoSwapSides();
        if (swapped) FillOnFieldFromRoster(record);
        return swapped;
    }

    private void ApplySideSettingToRecord(MatchHalfRecord record)
    {
        if (record.Half != MatchHalf.Upper) return;
        int survivorTeam = _main.Project.PreMatch.SurvivorTeamForBo(record.BoNumber);
        record.Home.Camp = survivorTeam == 0 ? PlayerCamp.Sur : PlayerCamp.Hun;
        record.Away.Camp = survivorTeam == 0 ? PlayerCamp.Hun : PlayerCamp.Sur;
    }

    private static void ApplyLowerSideFromUpper(MatchHalfRecord lower, MatchHalfRecord upper)
    {
        PlayerCamp targetHome = upper.Home.Camp == PlayerCamp.Sur ? PlayerCamp.Hun : PlayerCamp.Sur;
        lower.Home.Camp = targetHome;
        lower.Away.Camp = targetHome == PlayerCamp.Sur ? PlayerCamp.Hun : PlayerCamp.Sur;
    }

    /// <summary>赛前准备改了某 BO 的人员轮换后，按轮换表刷新该 BO 的当前上场。</summary>
    internal void RefreshOnFieldForBo(int boNumber)
    {
        foreach (MatchHalfRecord record in _main.Project.Schedule.Halves.Where(record => record.BoNumber == boNumber).ToList())
            FillOnFieldFromRoster(record);
        if (_currentRecord is { } current && current.BoNumber == boNumber)
            PaintOnField(current);
    }

    /// <summary>赛前准备改了某 BO 的选边 / 地图选图方后，把对应半场重新对齐并重填首发。</summary>
    internal void ApplyBoSettings(int boNumber)
    {
        foreach (MatchHalfRecord record in _main.Project.Schedule.Halves.Where(record => record.BoNumber == boNumber).ToList())
        {
            if (record.Half == MatchHalf.Upper)
            {
                ApplySideSettingToRecord(record);
            }
            else if (_main.Project.Schedule.Find(boNumber, MatchHalf.Upper) is { } upper)
            {
                ApplyLowerSideFromUpper(record, upper);
            }
            record.ClearOnField();
            FillOnFieldFromRoster(record);
        }
        _sideAppliedBo.Add(boNumber);
        if (_currentRecord != null) PaintOnField(_currentRecord);
    }

    /// <summary>本次会话里已保存的 BO 人员轮换（BO + 队伍 + 阵营 + 原选手 → 替补）。</summary>
    private readonly Dictionary<(int Bo, int Team, PlayerCamp Camp, string From), string> _boRotations = new();

    internal void RecordRotation(int boNumber, int teamIndex, PlayerCamp camp, string from, string to)
    {
        var key = (boNumber, teamIndex, camp, from ?? string.Empty);
        if (string.IsNullOrWhiteSpace(to) || string.Equals(from, to, StringComparison.Ordinal))
            _boRotations.Remove(key);
        else
            _boRotations[key] = to;
    }

    private string ApplyRecordedRotation(int boNumber, int teamIndex, PlayerCamp camp, string starter)
        => _boRotations.TryGetValue((boNumber, teamIndex, camp, starter), out string? replacement)
            ? replacement
            : starter;

    /// <summary>人员轮换：换边 / 新建半场后，按赛前信息里「上场」的名单自动填入当前上场，
    /// 求生方取该队 4 名上场求生者，监管方取该队 1 名上场监管者。名单不足以凑齐时保持空白。
    /// 本 BO 已经录过的轮换会在这里生效。</summary>
    private void FillOnFieldFromRoster(MatchHalfRecord record)
    {
        PreMatchInfo info = _main.Project.PreMatch;
        PreMatchTeam? survivorTeam = record.TeamForCamp(info, PlayerCamp.Sur);
        PreMatchTeam? hunterTeam = record.TeamForCamp(info, PlayerCamp.Hun);
        if (survivorTeam == null || hunterTeam == null) return;

        List<string> survivors = survivorTeam.Survivors
            .Where(player => player.OnFieldOrder > 0)
            .OrderBy(player => player.OnFieldOrder)
            .Select(player => player.Name.Trim())
            .Where(name => name.Length > 0)
            .Take(MatchHalfRecord.OnFieldSurvivorCount)
            .ToList();
        List<string> hunters = hunterTeam.Hunters
            .Where(player => player.OnFieldOrder > 0)
            .OrderBy(player => player.OnFieldOrder)
            .Select(player => player.Name.Trim())
            .Where(name => name.Length > 0)
            .Take(1)
            .ToList();

        if (survivors.Count != MatchHalfRecord.OnFieldSurvivorCount || hunters.Count != 1) return;

        for (int i = 0; i < survivors.Count; i++)
        {
            string name = ApplyRecordedRotation(record.BoNumber, survivorTeam.Index, PlayerCamp.Sur, survivors[i]);
            record.TrySetOnFieldSurvivor(i, name, out _);
        }
        record.TrySetOnFieldHunter(
            ApplyRecordedRotation(record.BoNumber, hunterTeam.Index, PlayerCamp.Hun, hunters[0]), out _);
    }

    // ================================================================ 换边按钮（在赛前信息块右侧）

    private static string TeamName(PreMatchTeam? team, string fallback)
    {
        if (team == null) return fallback;
        string name = team.Name.Trim();
        return name.Length > 0 ? name : team.DisplayName;
    }

    // ================================================================ 半场推进（取代原来的"选择局 / 选半场"两个选择器）

    /// <summary>
    /// **本半场最后一张卡片点「下一步」之后自动进下一个半场**（用户要求的"局数和半场随数据填入自然进行"）：
    /// 上半场 → 下半场 → 下一局上半场…… 顺序就是"局 × 上下半场"的自然顺序；
    /// 已经是本届最后一个半场的最后一张时返回 false（界面照旧给一句"已经是最后一张卡片"）。
    ///
    /// <para>**局数 / 半场数仍然只从规则推**（<see cref="MatchRuleSet.BuildUsage"/> 按
    /// <see cref="PreMatchInfo.BestOf"/> 裁），一个数字都不写死；进入下半场时
    /// <see cref="Build"/> 里的自动换边照旧生效（每个半场只换一次）。</para>
    /// </summary>
    internal bool GoToNextHalf()
    {
        var usages = _main.Project.Rules.BuildUsage(_main.Project.PreMatch.BestOf);
        if (usages.Count == 0) return false;

        int index = Math.Clamp(_selectedBo - 1, 0, usages.Count - 1);

        if (_selectedHalf == MatchHalf.Upper)
        {
            _selectedHalf = MatchHalf.Lower;
        }
        else
        {
            if (index + 1 >= usages.Count) return false;
            index++;
            _selectedBo = usages[index].GameNumber;
            _selectedHalf = MatchHalf.Upper;
        }

        Refresh();
        _main.SetStatus($"已经进入 第{_selectedBo}局{_selectedHalf.Label()}，接着填下一张");
        return true;
    }

    // ================================================================ 卡片序列

    /// <summary>把卡片序列清空（规则里没有任何 BO 定义时）。</summary>
    private void ClearCards()
    {
        _cardList.Children.Clear();
        _cards.Clear();
        _flow.Cards.Clear();

    }

    /// <summary>
    /// 把卡片序列**重新绑**到目标半场：卡片按当前规则重建（标题里的数量也从规则读），
    /// 目标半场自己已经填过的值全部画出来（这就是"切换半场时清空一下" —— **只清控件、不动模型**）。
    /// </summary>
    private readonly HashSet<int> _sideAppliedBo = new();

    private void BindEditor(MatchHalfRecord record, MatchBoUsage usage)
    {
        if (_sideAppliedBo.Add(record.BoNumber))
        {
            foreach (MatchHalfRecord boRecord in _main.Project.Schedule.Halves
                         .Where(item => item.BoNumber == record.BoNumber && item.Half == MatchHalf.Upper).ToList())
            {
                ApplySideSettingToRecord(boRecord);
            }
        }
        // 新建半场（例如 BO2 赛前准备）还没有当前上场时，按赛前信息的上场名单自动轮换人员。
        if (!record.HasOnFieldSelection) FillOnFieldFromRoster(record);

        var rules = _main.Project.Rules;

        _currentRecord = record;
        _flow.Record = record;
        _flow.BoNumber = usage.GameNumber;
        _flow.Half = record.Half;

        var slots = ScheduleSlotPlanner.ForHalf(rules, usage.GameNumber, record.Half, record);
        _flow.CharacterSlots = slots.Where(s => !s.IsMap).ToList();
        CurrentSlots = slots;

        // 角色槽位空着但模型里已经有归属时，先把归属补稳（切回来时天赋卡立刻有角色图）
        foreach (var camp in new[] { PlayerCamp.Sur, PlayerCamp.Hun })
        {
            // 监管：角色 ↔ 选手**自动 1:1**（1.0.0 第三段 C1）—— 当前上场的监管选手 + 选中的监管角色。
            // 界面上没有监管那一格，所以这里没有"补一个空归属等人来分"的必要。
            if (camp == PlayerCamp.Hun)
            {
                record.SyncHunterAssignment();
                continue;
            }

            var team = _flow.TeamFor(camp);
            if (team == null) continue;

            // 1.0.22（用户要求）：「求生角色分配」**默认为空** —— 只保证上场选手有归属占位行，
            // **不自动分配任何角色**；必须由用户在分配卡的下拉里手动选（AutoAssign 不再自动跑）。
            record.SyncAssignments(team, camp, _preMatch);
        }

        _cards.Clear();
        ScheduleFlow.Build(_flow, slots);
        _cards.AddRange(_flow.Cards);

        // 从头开始：**按目标半场自己的值重画**（这就是"切换半场时清空一下"——
        // 只清控件、模型一条都不动；目标半场没填的就是未选 / 0），后面的卡片按需再画
        foreach (var card in _flow.Cards) card.RedrawFromModel();
        _flow.Show(0, scroll: false);
        SyncActiveHalf();

    }

    /// <summary>点「下一步」之后自动向下滚动到那张卡片（用户明确要求"点击下一步自动向下滚动"）。</summary>
    private void ScrollToCard(ScheduleCard card)
    {
        try
        {
            _scroll.UpdateLayout();
            card.Root.BringIntoView();
        }
        catch
        {
            // 布局还没稳（窗口没显示）时滚动失败不影响任何数据
        }
    }

    /// <summary>填写区头顶那句标题（"第2局上半场"，加赛带文字标注）。</summary>
    private static string Title(MatchHalfRecord record)
        => $"第{record.BoNumber}局{record.Half.Label()}{(record.IsTiebreak ? " 加赛" : string.Empty)}";

    private static string MapText(MatchHalfRecord record)
        => string.IsNullOrWhiteSpace(record.MapName) ? "未选" : record.MapName.Trim();

    // ================================================================ 换边

    /// <summary>
    /// 选边行中间那个交换按钮：作用在**当前绑定的那个半场**上（不捕获任何半场）。
    /// 与"进入下半场自动换边"是同一条模型路径（<see cref="MatchHalfRecord.AutoSwapSides"/>）。
    /// </summary>
    private void OnSwapSidesClick()
    {
        if (_currentRecord is not { } record) return;

        if (!record.AutoSwapSides())
        {
            _main.SetStatus($"{Title(record)}：两队阵营相同，没法换边 —— 先把阵营分好");
            return;
        }

        Refresh();
        _main.SetStatus($"{Title(record)}已换边：队伍1{record.Home.CampLabel} · 队伍2{record.Away.CampLabel}");
    }

    // ================================================================ 结算数据那两个输入框（只有一份实例）

    /// <summary>
    /// 一个有固定宽度的非负整数输入框：**逐字就写进模型**（空 = 还没填 = 0）；
    /// 填了非数字时先不改模型，失焦时把框里的字恢复成模型值并给一句提示。
    ///
    /// <para><b>整个卡里只有这两个框 + 用时框</b>（<see cref="SettlementCard"/> 构造时各要一次，
    /// 卡片每次重绑半场都重建，但这份控件实例被复用 —— 见 <see cref="SchedulePanel"/> 的类型注释）。
    /// 读写都作用在"当前绑定的那个半场"（<see cref="ScheduleFlowContext.Record"/>），
    /// 所以同一份控件被复用到别的半场之后，写的永远是当前那个半场。</para>
    /// </summary>
    internal TextBox BuildScheduleNumberBox(string fieldLabel, Action<int> write)
    {
        // 用户要求（本轮）：得分录入卡的字号整体放大 —— 用时框跟着用 14 号字 / 30 高
        //（与两个得分框的 16 号字 34 高同一档，但比它们小一号：用时不是每个半场都有）。
        var box = EditorChrome.TextBox("0", fieldLabel == "对局用时" ? 50 : 36);
        box.FontSize = EditorChrome.Font("EdFontReadout", 14);
        box.Padding = new Thickness(4, 2, 4, 2);
        box.Height = 30;
        box.VerticalContentAlignment = VerticalAlignment.Center;

        box.TextChanged += (_, _) =>
        {
            if (_rebinding) return;                       // **把模型值写回控件**时不要反过来写模型
            if (_currentRecord is not { } record) return;

            string text = box.Text.Trim();
            if (text.Length == 0)
            {
                box.BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray);
                write(0);
                return;
            }

            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
            {
                box.BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray);
                write(parsed);
                return;
            }

            box.BorderBrush = EditorChrome.Brush("EdDanger", Brushes.IndianRed);
            _main.SetStatus($"{Title(record)}：{fieldLabel}要填 0 或正整数");
        };

        box.LostFocus += (_, _) =>
        {
            if (_currentRecord is not { } record) return;

            string text = box.Text.Trim();
            if (text.Length == 0) return;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0) return;

            RestoreBox(box, fieldLabel switch
            {
                "队伍1得分" => record.HomeScore,
                "队伍2得分" => record.AwayScore,
                _ => record.DurationSeconds,
            });
        };

        box.GotFocus += (_, _) =>
        {
            if (_currentRecord is { } record)
                _main.SetCurrentState($"当前填写 第{record.BoNumber}局{record.Half.Label()}");
        };

        return box;
    }

    /// <summary>
    /// 把输入框里显示的值换成模型里的值。**这段"写控件"的过程不是用户输入**，
    /// 所以期间 <see cref="_rebinding"/> 为 true，<c>TextChanged</c> 不会反过来把值写进模型。
    /// </summary>
    private void RestoreBox(TextBox box, int value)
    {
        _rebinding = true;
        try
        {
            box.Text = value.ToString(CultureInfo.InvariantCulture);
            box.BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray);
        }
        finally
        {
            _rebinding = false;
        }
    }

    // ================================================================ 截图 / 探针钩子

    /// <summary>
    /// 探针 / 自检用：当前卡片上**第一个下拉选择器**的显示文字（没选时是空串 / 已选的值）。
    /// 用来断言"点「上一步」之后界面上的操作真的被清掉了" —— 走的就是卡片自己那条读路径。
    /// </summary>
    internal static string SlotPickerDisplayForProbe(SchedulePanel panel)
    {
        var picker = panel.CurrentPickers().FirstOrDefault();
        return picker?.DisplayText ?? "（当前卡片上没有选择器）";
    }

    /// <summary>
    /// 截图钩子用：展开**当前卡片里第一个**槽位选择器的候选列表（含变暗的不可选项与原因）。
    /// 返回是否真的展开了（当前卡片没有选择器时 false）。
    /// </summary>
    internal bool ExpandCurrentPicker()
    {
        // 取**最后一个**选择器：地图卡片上"禁用"在前、"选择"在后，展开"选择"那一行
        // 最能看清候选（角色卡片上只有一个，取哪个都一样）
        var picker = CurrentPickers().LastOrDefault();
        if (picker == null) return false;

        picker.Expand();

        // 展开之后立刻让布局跑一遍：截图 / 探针读高度时才准（产品里由消息循环自己安排）
        try
        {
            _cardList.UpdateLayout();
            _scroll.UpdateLayout();
            picker.UpdatePopupLayoutForProbe();     // 浮层是独立视觉树，卡片的 UpdateLayout 带不到它
        }
        catch
        {
            // 窗口还没显示时 UpdateLayout 会抛，忽略即可
        }

        return picker.IsExpanded;
    }

    /// <summary>
    /// 截图钩子用：如果当前卡片的选择器还没展开，就展开它并返回 true。
    ///
    /// <para>为什么要这一份：<c>--schedule-picker</c> 那次调用发生在窗口 <c>Show()</c> **之前**，
    /// 之后窗口第一次布局会把展开状态盖回收起；所以在截图定时器里（那时布局已经稳了）再确认一次。</para>
    /// </summary>
    internal bool ExpandCurrentPickerIfNeeded()
    {
        var picker = CurrentPickers().LastOrDefault();
        if (picker == null || picker.IsExpanded) return false;

        picker.Expand();
        try
        {
            _cardList.UpdateLayout();
            _scroll.UpdateLayout();
            picker.UpdatePopupLayoutForProbe();     // 浮层是独立视觉树，卡片的 UpdateLayout 带不到它
        }
        catch
        {
        }

        return picker.IsExpanded;
    }

    /// <summary>
    /// 截图钩子用（1.0.25）：把当前卡片里的选择器摆成指定状态并返回现场描述。
    /// <c>empty</c> = 清空显示（没有选中值时框里是空的）；<c>click</c> = 模拟单击显示框（浮层必须仍然关着）；
    /// <c>toggle</c> = 点 ▼（浮层打开）。**只动控件、不写模型**，只为截图取证。
    /// </summary>
    internal string PrepareSlotPickerShotForProbe(string state)
    {
        var pickers = CurrentPickers();
        var picker = pickers.LastOrDefault(p => p.DisplayText.Length > 0) ?? pickers.LastOrDefault();
        if (picker == null) return "当前卡片没有选择器";

        switch ((state ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "empty":
                picker.Show(string.Empty);          // 产品里「上一步」清界面走的就是这条
                picker.Collapse();
                return $"清空显示 · 卡片「{CurrentCardTitle}」· 显示框「{picker.DisplayText}」" +
                       $"（空={picker.DisplayText.Length == 0}）· 浮层开={picker.IsPopupOpenForProbe}";

            case "click":
                picker.Collapse();
                bool focused = picker.SimulateClickForProbe();
                return $"单击显示框 · 卡片「{CurrentCardTitle}」· 显示框「{picker.DisplayText}」· " +
                       $"Popup.IsOpen={picker.IsPopupOpenForProbe} · IsKeyboardFocused={focused} · typing={picker.TypingForProbe}";

            case "toggle":
                picker.Collapse();
                bool opened = picker.SimulateToggleClickForProbe();
                picker.UpdatePopupLayoutForProbe();
                return $"点 ▼ · 卡片「{CurrentCardTitle}」· 显示框「{picker.DisplayText}」· " +
                       $"Popup.IsOpen={picker.IsPopupOpenForProbe}（探针返回 {opened}）· 浮层候选 {picker.VisibleOptionCount} 项";

            case "toggle-tail":
                // 与 toggle 同一条路，只多了"把候选列表滚到末尾"：截图里能直接看到末尾的「空」
                //（浮层高度受窗口下方剩余空间限制，最后一行常常要滚一下才露出来）。
                picker.Collapse();
                bool openedTail = picker.SimulateToggleClickForProbe();
                picker.UpdatePopupLayoutForProbe();
                picker.ScrollPopupToBottomForProbe();
                return $"点 ▼ + 滚到末尾 · 卡片「{CurrentCardTitle}」· 显示框「{picker.DisplayText}」· " +
                       $"Popup.IsOpen={picker.IsPopupOpenForProbe}（探针返回 {openedTail}）· 末项「{picker.Candidates.LastOrDefault()?.DisplayName}」· " +
                       $"浮层候选 {picker.VisibleOptionCount} 项";
        }

        return $"未知状态「{state}」（可用 empty / click / toggle / toggle-tail）";
    }

    /// <summary>探针 / 截图钩子用：给当前卡片第一个选择器的"输入查找"填字并返回过滤后的名字。</summary>
    internal string FilterCurrentPicker(string query)
    {
        var picker = CurrentPickers().FirstOrDefault();
        if (picker == null) return string.Empty;

        var filtered = picker.FilterBy(query);
        return string.Join("、", filtered.Select(o => o.DisplayName));
    }

    /// <summary>
    /// 截图钩子：在当前的天赋卡片上勾前两名选手的"天赋1 / 天赋2"（走的是勾选块那条路）。
    /// 返回勾了几个。**只为截图取证**，产品路径仍然是用户点那些勾。
    /// </summary>
    internal int CheckFirstTalentBoxes()
    {
        if (_flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) is not TalentCard talent) return 0;

        int checkedSlots = 0;
        for (int i = 0; i < Math.Min(2, talent.OwnerCount); i++)
        {
            talent.ClickBox(i, 1);
            talent.ClickBox(i, 2);
            checkedSlots += 2;
        }

        return checkedSlots;
    }

    /// <summary>
    /// 截图钩子（1.0.84）：把**整条赛程里所有天赋卡**都勾上「天赋1 / 天赋2」——
    /// 求生天赋卡（4 个选手各 2 个）与监管天赋卡（1 个选手 2 个）。
    /// 转场页要同时显示两边的天赋图标，只看当前这一张卡不够。
    /// 返回一共勾了几个。**只为截图取证**，产品路径仍然是用户点那些勾。
    /// </summary>
    internal int CheckAllTalentBoxes()
    {
        // 1.0.86：勾选块是**切换**语义，所以先看已经画上的就跳过 —— 否则「工程里本来就带着天赋」
        // 时再点一遍反而会全部取消（1.0.84 的截图里就因此没有图标）。
        int checkedSlots = 0;
        foreach (ScheduleCard card in _flow.Cards)
        {
            switch (card)
            {
                case TalentCard talent:
                    for (int i = 0; i < talent.OwnerCount; i++)
                    {
                        for (int slot = 1; slot <= 2; slot++)
                        {
                            if (talent.IsPainted(i, slot)) continue;
                            talent.ClickBox(i, slot);
                            checkedSlots++;
                        }
                    }

                    break;

                case HunterTalentCard hunter:
                    if (!hunter.TalentsForProbe.IsPainted(1))
                    {
                        hunter.TalentsForProbe.ClickBox(1);
                        checkedSlots++;
                    }
                    if (!hunter.TalentsForProbe.IsPainted(2))
                    {
                        hunter.TalentsForProbe.ClickBox(2);
                        checkedSlots++;
                    }

                    // 2.2.1：截图钩子顺手把本半场监管方队伍的辅助特质选上「闪现」，否则转场控件的特质位是空的。
                    if (hunter.TraitBoxForProbe.SelectedIndex <= 0) hunter.TraitBoxForProbe.SelectedIndex = 1;
                    break;
            }
        }

        return checkedSlots;
    }

    /// <summary>当前卡片上的全部槽位选择器（探针 / 截图用）。</summary>
    internal List<ScheduleSlotPicker> CurrentPickers()
        => _flow.Cards.ElementAtOrDefault(_flow.CurrentIndex) switch
        {
            ChoiceCard choice => Enumerable.Range(0, choice.Slots.Count)
                .Select(choice.PickerAt)
                .Where(p => p != null)
                .Select(p => p!)
                .ToList(),
            MapChoiceCard map => map.BanPickers.Concat(map.PickPicker == null ? [] : [map.PickPicker]).ToList(),
            AssignmentCard assignment => Enumerable.Range(0, 16).Select(assignment.PickerAt).Where(p => p != null).Select(p => p!).ToList(),
            _ => [],
        };

    /// <summary>
    /// 探针 / 自检用：现在这几样输入控件的实例（用来断言"控件实例数不随半场数增长"）。
    /// </summary>
    internal List<object> InputInstances()
    {
        var instances = new List<object>();
        foreach (var card in _cards)
        {
            if (card is SettlementCard settlement)
            {
                instances.Add(settlement.HomeScoreBox);
                instances.Add(settlement.AwayScoreBox);
                instances.Add(settlement.Duration);
            }
        }

        return instances;
    }
}


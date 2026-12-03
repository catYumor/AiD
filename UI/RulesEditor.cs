using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 控制台「规则编辑」区块：先选 BO，再编辑这个 BO 的引导步骤。
///
/// <para>**这里的约定都是用户逐条确认过的，改之前先读一遍**：</para>
/// <list type="bullet">
///   <item>**每 BO 的地图 ban 数量 = 该 BO 里 <see cref="MatchStepAction.BanMap"/> 步骤的个数**
///         （不引入"张数"字段），所以界面提供的是「添加 / 删除禁用地图步骤」，数量是数出来的；</item>
///   <item>**地图步骤的队伍归属（1.0.63 / 1.0.65 / 2.3.0）**：归属来源统一到**赛程信息**里
///         两队队名旁的「选图 / 禁用地图」按钮（点一下互换归属），所以选图步骤的卡片
///         **没有可编辑的下拉**，只读一行「由赛程信息决定（当前 队伍N）」；
///         模型里仍写在 <see cref="MatchStep.Actor"/> 上，ban 图步骤只读显示"ban 图队伍 = 选图对方"；</item>
///   <item>**地图步骤只在上半场**：下半场那一列的类型按钮里没有 BanMap / PickMap，
///         添加路径上也拦一道（模型 <see cref="MatchRuleSet.Validate"/> 同样会拒）；</item>
///   <item>**步骤顺序 = 数组顺序 = 执行顺序**：拖动卡片、卡片上的上移 / 下移改的都是它；</item>
///   <item>每一步操作后规则立刻落到 <see cref="MatchRuleSet"/> 并写进 rules.json，状态栏给一句文字；
///         模型校验拒绝时只显示可读文字，**不抛异常、不静默丢弃**。</item>
/// </list>
/// </summary>
internal sealed class RulesEditor
{
    private static readonly MatchHalf[] Halves = [MatchHalf.Upper, MatchHalf.Lower];

    /// <summary>上半场能添加的步骤类型（地图步骤只在上半场）。</summary>
    private static readonly MatchStepAction[] UpperActions =
    [
        MatchStepAction.PickCamp, MatchStepAction.BanMap, MatchStepAction.PickMap,
        MatchStepAction.BanSur, MatchStepAction.BanHun,
        MatchStepAction.PickSur, MatchStepAction.PickHun,
        MatchStepAction.PickSurTalent, MatchStepAction.PickHunTalent, MatchStepAction.DistributeChara,
    ];

    /// <summary>下半场能添加的步骤类型：**没有地图步骤**（下半场与上半场同图）。</summary>
    private static readonly MatchStepAction[] LowerActions =
    [
        MatchStepAction.PickCamp,
        MatchStepAction.BanSur, MatchStepAction.BanHun,
        MatchStepAction.PickSur, MatchStepAction.PickHun,
        MatchStepAction.PickSurTalent, MatchStepAction.PickHunTalent, MatchStepAction.DistributeChara,
    ];

    private readonly MainWindow _main;
    private readonly WrapPanel _boPanel = new() { Margin = new Thickness(0, 0, 0, 2) };
    private readonly List<Button> _boButtons = new();
    private readonly Dictionary<MatchHalf, HalfPane> _halves = new();
    private readonly Dictionary<MatchHalf, MatchStepAction> _chosen = new();
    private readonly Dictionary<MatchHalf, List<(Button Button, MatchStepAction Action)>> _typeButtons = new();

    private TextBlock _summaryText = null!;
    private TextBlock _mapCountText = null!;
    private TextBlock _banHintText = null!;
    private TextBox _banSurvivorBox = null!;
    private TextBox _banHunterBox = null!;

    /// <summary>自检用：把 rules.json 写到指定落点；null（产品默认）= <see cref="Core.AppPaths.GameRulesPath"/>。</summary>
    internal string? SaveRulesPathOverride { get; set; }

    private MatchRuleSet? _subscribed;
    private string _boSignature = string.Empty;
    private int _boIndex;

    /// <summary>
    /// **同时选中的 BO**（1.0.22 用户要求：规则编辑支持同时编辑多个 BO）。
    /// 普通点击 = 单选（与旧行为一致）；Ctrl+点击 = 加入 / 移出多选；至少保留一个。
    /// 编辑动作（增删 / 数量 / 顺序 / 计入全局禁用）会应用到**每个选中 BO 的对应步骤**。
    /// </summary>
    private readonly SortedSet<int> _selectedBos = new() { 0 };

    private bool _refreshing;

    private MatchStep? _dragStep;
    private Point _dragOrigin;

    public RulesEditor(StackPanel host, MainWindow main)
    {
        _main = main;
        Build(host);
        Reload();
    }

    // ================================================================ 搭界面

    private void Build(StackPanel host)
    {
        // 选哪个 BO
        var boRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        boRow.Children.Add(EditorChrome.Label("编辑哪个 BO", 12, 6));
        boRow.Children.Add(_boPanel);

        // 1.0.22：普通点击 = 单选；Ctrl+点击 = 多选（同时编辑多个 BO）。
        var multiHint = EditorChrome.Dim("Ctrl+点击可同时编辑多个 BO", 10, wrap: false);
        multiHint.VerticalAlignment = VerticalAlignment.Center;
        boRow.Children.Add(multiHint);
        host.Children.Add(boRow);

        _summaryText = EditorChrome.Dim(string.Empty, 11);
        _summaryText.Margin = new Thickness(0, 0, 0, 6);
        host.Children.Add(_summaryText);

        // 每 BO 的地图 ban / pick 数量 = 对应的步骤个数
        var mapRow = new WrapPanel();
        mapRow.Children.Add(EditorChrome.Title("地图禁用与选择"));
        mapRow.Children.Add(EditorChrome.Button("添加禁用地图步骤", "EdToolButton",
            (_, _) => OnAddMapStep(MatchStepAction.BanMap)));
        mapRow.Children.Add(EditorChrome.Button("删除禁用地图步骤", "EdToolButton",
            (_, _) => OnRemoveMapStep(MatchStepAction.BanMap)));
        mapRow.Children.Add(EditorChrome.Button("添加选择地图步骤", "EdToolButton",
            (_, _) => OnAddMapStep(MatchStepAction.PickMap)));
        mapRow.Children.Add(EditorChrome.Button("删除选择地图步骤", "EdToolButton",
            (_, _) => OnRemoveMapStep(MatchStepAction.PickMap)));
        _mapCountText = EditorChrome.Dim(string.Empty, 11, wrap: false);
        mapRow.Children.Add(_mapCountText);
        host.Children.Add(mapRow);

        // 全局禁用数量
        var banRow = new WrapPanel();
        banRow.Children.Add(EditorChrome.Title("全局禁用数量"));
        banRow.Children.Add(EditorChrome.Label("求生"));
        _banSurvivorBox = EditorChrome.TextBox(string.Empty, 40);
        banRow.Children.Add(_banSurvivorBox);

        var hunterLabel = EditorChrome.Label("监管");
        hunterLabel.Margin = new Thickness(8, 0, 4, 0);
        banRow.Children.Add(hunterLabel);
        _banHunterBox = EditorChrome.TextBox(string.Empty, 40);
        banRow.Children.Add(_banHunterBox);

        banRow.Children.Add(EditorChrome.Button("应用", "EdToolButton", (_, _) => OnApplyGlobalBan()));
        banRow.Children.Add(EditorChrome.Button("恢复默认", "EdToolButton", (_, _) => OnResetGlobalBan()));

        _banHintText = EditorChrome.Dim(string.Empty, 10, wrap: false);
        banRow.Children.Add(_banHintText);
        host.Children.Add(banRow);

        // 上半场 / 下半场
        var halves = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int column = 0;
        foreach (var half in Halves)
        {
            var pane = BuildHalf(half);
            Grid.SetColumn(pane, column++);
            halves.Children.Add(pane);
        }

        host.Children.Add(halves);
    }

    private StackPanel BuildHalf(MatchHalf half)
    {
        var pane = new HalfPane(half);
        var stack = new StackPanel { Margin = new Thickness(half == MatchHalf.Upper ? 0 : 8, 0, 0, 0) };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(EditorChrome.Title(half.Label()));
        pane.CountText = EditorChrome.Dim(string.Empty, 10, wrap: false);
        Grid.SetColumn(pane.CountText, 1);
        header.Children.Add(pane.CountText);
        stack.Children.Add(header);

        // 先选类型，再点「添加步骤」
        var actions = ActionsFor(half);
        _chosen[half] = actions[0];

        var types = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var buttons = new List<(Button Button, MatchStepAction Action)>();

        foreach (var action in actions)
        {
            var captured = action;
            var button = EditorChrome.Button(action.Label(), "EdBoButton",
                (_, _) => { _chosen[half] = captured; PaintTypeButtons(half); });
            button.Padding = new Thickness(6, 3, 6, 3);
            types.Children.Add(button);
            buttons.Add((button, captured));
        }

        _typeButtons[half] = buttons;
        stack.Children.Add(types);

        stack.Children.Add(EditorChrome.Button("添加步骤", "EdAccentButton", (_, _) => OnAddStep(half)));

        var frame = EditorChrome.ScrollFrame(300, out var cards);
        pane.CardPanel = cards;
        stack.Children.Add(frame);

        pane.Footer = EditorChrome.Dim(string.Empty, 10);
        stack.Children.Add(pane.Footer);

        _halves[half] = pane;
        return stack;
    }

    private static MatchStepAction[] ActionsFor(MatchHalf half)
        => half == MatchHalf.Upper ? UpperActions : LowerActions;

    // ================================================================ 一张步骤卡片

    private Border BuildCard(MatchBoDefinition bo, MatchStep step)
    {
        var body = new StackPanel();

        // 第一行：步骤类型 + 操作方 / 阵营（挤在一行里省高度：一张卡片 3 行，列表里能多看见几张）
        var headline = new WrapPanel();
        headline.Children.Add(new TextBlock
        {
            Text = step.Action.Label(),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = EditorChrome.Style("EdTextBase"),
        });
        var actor = EditorChrome.Dim(ActorLine(bo, step), 10, wrap: false);
        actor.VerticalAlignment = VerticalAlignment.Center;
        headline.Children.Add(actor);
        body.Children.Add(headline);

        // 1.0.63：地图 BP 的队伍归属 —— 选图步骤可选队伍1/队伍2；ban 图步骤只读（= 选图对方）。
        if (BuildMapOwnerRow(bo, step) is { } mapOwnerRow) body.Children.Add(mapOwnerRow);

        // 数量 / 计时 / 计入全局禁用
        var values = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        values.Children.Add(EditorChrome.Label("数量", 11, 3));
        var countBox = EditorChrome.TextBox(step.Count.ToString(CultureInfo.InvariantCulture), 34);
        values.Children.Add(countBox);

        var secondsLabel = EditorChrome.Label("计时", 11, 3);
        secondsLabel.Margin = new Thickness(8, 0, 3, 0);
        values.Children.Add(secondsLabel);
        var secondsBox = EditorChrome.TextBox(step.Seconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, 34);
        values.Children.Add(secondsBox);

        var banButton = EditorChrome.Button(BanText(step), "EdToolButton", (_, _) => { });
        banButton.Click += (_, _) =>
        {
            ToggleCountsToGlobalBan(bo, step, banButton);
        };
        values.Children.Add(banButton);
        body.Children.Add(values);

        // 顺序：兜底的按钮 + 拖动（两条路都改同一个数组顺序）
        var order = new WrapPanel();
        order.Children.Add(EditorChrome.Button("上移", "EdToolButton", (_, _) => OnMoveStep(bo, step, -1)));
        order.Children.Add(EditorChrome.Button("下移", "EdToolButton", (_, _) => OnMoveStep(bo, step, 1)));
        order.Children.Add(EditorChrome.Button("删除", "EdToolButton", (_, _) => OnDeleteStep(bo, step)));
        body.Children.Add(order);

        countBox.LostFocus += (_, _) => ApplyCount(bo, step, countBox);
        countBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyCount(bo, step, countBox); };
        secondsBox.LostFocus += (_, _) => ApplySeconds(bo, step, secondsBox);
        secondsBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplySeconds(bo, step, secondsBox); };

        // 拖动时的插入位置提示：卡片自己顶上 / 底下的那 3px 强调色细条
        var insertAbove = InsertionMark();
        var insertBelow = InsertionMark();
        insertBelow.VerticalAlignment = VerticalAlignment.Bottom;

        var grid = new Grid();
        grid.Children.Add(body);
        grid.Children.Add(insertAbove);
        grid.Children.Add(insertBelow);

        var card = new Border
        {
            Child = grid,
            Background = EditorChrome.Brush("EdPanelAlt", Brushes.DimGray),
            BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(6, 5, 6, 5),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.SizeAll,
            AllowDrop = true,
        };

        // 拖动要**过了系统的最小拖动距离**才启动：否则点一下卡片就被当成拖，
        // 控制台那层纵向滚动就没法用了（滚动与拖放抢同一个鼠标左键）。
        // 另外：从数量 / 计时输入框或按钮上按下时不当拖动，否则在框里按住鼠标选文字会变成拖卡片。
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!IsCardSurface(card, e.OriginalSource as DependencyObject)) return;
            _dragStep = step;
            _dragOrigin = e.GetPosition(card);
        };

        card.MouseMove += (_, e) =>
        {
            if (_dragStep != step || e.LeftButton != MouseButtonState.Pressed) return;

            Point now = e.GetPosition(card);
            if (Math.Abs(now.X - _dragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _dragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            _dragStep = null;
            _main.SetStatus($"正在拖动「{step.Action.Label()}」：放到目标卡片的上半 = 插到它前面，下半 = 插到它后面。");
            DragDrop.DoDragDrop(card, new DataObject(typeof(MatchStep), step), DragDropEffects.Move);
        };

        card.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(typeof(MatchStep))) return;

            e.Effects = DragDropEffects.Move;
            e.Handled = true;

            bool after = e.GetPosition(card).Y > card.ActualHeight / 2;
            insertAbove.Visibility = after ? Visibility.Collapsed : Visibility.Visible;
            insertBelow.Visibility = after ? Visibility.Visible : Visibility.Collapsed;
        };

        card.DragLeave += (_, _) =>
        {
            insertAbove.Visibility = Visibility.Collapsed;
            insertBelow.Visibility = Visibility.Collapsed;
        };

        card.Drop += (_, e) =>
        {
            insertAbove.Visibility = Visibility.Collapsed;
            insertBelow.Visibility = Visibility.Collapsed;
            e.Handled = true;

            if (e.Data.GetData(typeof(MatchStep)) is not MatchStep dragged) return;

            bool after = e.GetPosition(card).Y > card.ActualHeight / 2;

            // 改执行顺序的那一句（一次性探针验的就是它）
            bool moved = MoveStepBesideAll(bo, dragged, step, after);
            string message = moved
                ? $"已把「{dragged.Action.Label()}」移到「{step.Action.Label()}」{(after ? "之后" : "之前")}"
                : "拖动没有改变顺序";

            // 立刻重建卡片不安全（DoDragDrop 还压在这个元素的鼠标捕获里），放到下一轮消息里做
            card.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Refresh();
                Commit(message);
            }));
        };

        return card;
    }

    /// <summary>
    /// 鼠标是不是按在"卡片本身的空白 / 文字"上（也就是可以当拖动抓手的地方）：
    /// 往上走到卡片为止，路上碰到输入框或按钮就说明按在控件上了 —— 那里不该起拖。
    /// </summary>
    private static bool IsCardSurface(Border card, DependencyObject? source)
    {
        for (var node = source; node != null; node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, card)) return true;
            if (node is TextBox or System.Windows.Controls.Primitives.ButtonBase) return false;
        }

        return false;
    }

    private static Border InsertionMark()
    {
        return new Border
        {
            Height = 3,
            Background = EditorChrome.Brush("EdAccent", Brushes.SteelBlue),
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
    }

    private static string BanText(MatchStep step) => step.CountsToGlobalBan ? "计入全局禁用 开" : "计入全局禁用 关";

    /// <summary>
    /// 队伍序号 → 显示用的队名（0 = 队伍1 / 1 = 队伍2；队名没填时退回「队伍1 / 队伍2」）。
    /// 1.0.73（用户要求）：规则编辑里的归属文案跟赛程信息的归属文字用同一份队名，
    /// 不再写死「队伍1 / 队伍2」。
    /// </summary>
    private string TeamLabel(MatchActor actor) => _main.Project.PreMatch.TeamDisplayName(actor.TeamIndexOf());

    /// <summary>一句话归属（"示例战队 A 选图 / 示例战队 B 禁用"），与赛程面板同一份队名。</summary>
    private string MapOwnershipText(MatchActor pickActor)
    {
        int pickIndex = pickActor.TeamIndexOf();
        int banIndex = pickActor.Opponent().TeamIndexOf();
        if (pickIndex < 0 || banIndex < 0) return string.Empty;
        var preMatch = _main.Project.PreMatch;
        return $"{preMatch.TeamDisplayName(pickIndex)} 选图 / {preMatch.TeamDisplayName(banIndex)} 禁用";
    }

    /// <summary>卡片上的操作方：角色步骤显示"队伍维度 + 阵营"；地图步骤显示队伍归属（选图队伍 / ban 图 = 对方）。</summary>
    private string ActorLine(MatchBoDefinition bo, MatchStep step)
    {
        if (step.Action == MatchStepAction.PickMap)
            return step.Actor is MatchActor.Home or MatchActor.Away
                ? $"选图队伍 {TeamLabel(step.Actor)}（由赛程信息决定）· ban 图 = {TeamLabel(step.Actor.Opponent())}"
                : "选图队伍 未指定（校验会报错；由赛程信息决定）";

        if (step.Action == MatchStepAction.BanMap)
            return bo.MapBanActor is MatchActor.Home or MatchActor.Away
                ? $"执行方 = 选图对方（{TeamLabel(bo.MapBanActor)}）· 派生"
                : "执行方 = 选图对方（未指定）· 派生";

        string camp = step.Camp.HasValue ? step.Camp.Value.Label() : "不指定";
        return $"操作方 {step.Actor.Label()} · 阵营 {camp}";
    }

    /// <summary>
    /// 地图步骤的队伍归属行（1.0.63 → 1.0.65 / 2.3.0）：**归属来源统一到赛程信息** ——
    /// <see cref="MatchStepAction.PickMap"/> 只读一行「由赛程信息决定（当前 队伍N）」（不再有下拉）；
    /// <see cref="MatchStepAction.BanMap"/> 只读一行 "ban 图队伍 = 选图对方（队伍N）"。
    /// 角色步骤返回 null。
    /// </summary>
    private FrameworkElement? BuildMapOwnerRow(MatchBoDefinition bo, MatchStep step)
    {
        if (step.Action == MatchStepAction.BanMap)
        {
            MatchActor banActor = bo.MapBanActor;
            string derived = banActor is MatchActor.Home or MatchActor.Away ? TeamLabel(banActor) : "未指定";
            var hintRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var hint = EditorChrome.Dim($"ban 图队伍 = 选图对方（{derived}）· 不单独指定", 10, wrap: false);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hintRow.Children.Add(hint);
            return hintRow;
        }

        if (step.Action != MatchStepAction.PickMap) return null;

        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var label = EditorChrome.Label("选图队伍", 11, 3);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);

        // 1.0.65（用户要求）：**归属来源统一到赛程信息** —— 这里不再提供「选图队伍」下拉，
        // 只读显示"由赛程信息决定" + 当前生效的归属（模型值仍写在这条步骤的 Actor 上，
        // 供 overlay 地图卡与赛程面板按钮读取）。
        string owner = step.Actor is MatchActor.Home or MatchActor.Away
            ? TeamLabel(step.Actor)
            : "未指定（校验会报错）";
        var readOnly = EditorChrome.Dim($"由赛程信息决定（当前 {owner}）· ban 图 = 对方（自动派生）", 10, wrap: false);
        readOnly.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(readOnly);
        return row;
    }

    // ================================================================ 模型接线

    public void Reload()
    {
        if (_subscribed != null) _subscribed.PropertyChanged -= OnRulesChanged;

        _subscribed = _main.Project.Rules;
        _subscribed.PropertyChanged += OnRulesChanged;
        Refresh();
    }

    private void OnRulesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshing) return;
        Refresh();
    }

    private MatchBoDefinition? SelectedBo
    {
        get
        {
            var rules = _main.Project.Rules;
            return _boIndex >= 0 && _boIndex < rules.Bos.Count ? rules.Bos[_boIndex] : null;
        }
    }

    /// <summary>现在**同时编辑**的 BO（顺序 = BO 序号；单选时就是那一份，行为与旧版完全一致）。</summary>
    private List<MatchBoDefinition> EditingBos
    {
        get
        {
            var rules = _main.Project.Rules;
            var bos = _selectedBos.Where(i => i >= 0 && i < rules.Bos.Count)
                .Select(i => rules.Bos[i]).ToList();
            return bos.Count > 0 ? bos : (SelectedBo is { } only ? [only] : []);
        }
    }

    /// <summary>单选用。</summary>
    private void OnBoClicked(int index)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (!ctrl)
        {
            // 普通点击 = 单选：与旧行为完全一致（换到这一个 BO）。
            _selectedBos.Clear();
            _selectedBos.Add(index);
            _boIndex = index;
        }
        else if (_selectedBos.Contains(index))
        {
            // Ctrl+点击已选中的 BO = 移出（至少保留一个）。
            if (_selectedBos.Count > 1) _selectedBos.Remove(index);
            _boIndex = _selectedBos.Min;
        }
        else
        {
            // Ctrl+点击未选中的 BO = 加入多选，并把主 BO 切到它（卡面显示它，编辑同时作用到全部选中项）。
            _selectedBos.Add(index);
            _boIndex = index;
        }

        Refresh();
    }

    /// <summary>
    /// **多 BO 批量编辑的"同一步骤"定义**：同一半场 + 同一类型 + 同一次出现（第几个 BanSur / 第几个 PickSur …）。
    /// 不用"整个半场里的绝对下标"：不同 BO 的步骤数本来就不同（BO1 没有禁用监管、BO3 有），绝对下标会错位。
    /// </summary>
    private static MatchStep? StepIn(MatchBoDefinition bo, MatchHalf half, MatchStepAction action, int occurrence)
        => bo.StepsOf(half).Where(s => s.Action == action).ElementAtOrDefault(occurrence);

    /// <summary>某个步骤是它所属半场里同类型的第几个（0 起；找不到 = -1）。</summary>
    private static int OccurrenceInHalf(MatchBoDefinition bo, MatchStep step)
        => bo.StepsOf(step.Half).Where(s => s.Action == step.Action).ToList().IndexOf(step);

    /// <summary>多选提示 / 状态栏里怎么称呼这一批 BO。</summary>
    private static string ScopeName(IReadOnlyList<MatchBoDefinition> bos)
        => bos.Count == 1 ? bos[0].Name : string.Join("、", bos.Select(b => b.Name));

    /// <summary>探针 / 自检用：现在同时选中的 BO（按序号）。</summary>
    internal IReadOnlyList<int> SelectedBosForProbe => _selectedBos.ToList();

    /// <summary>探针 / 自检用：汇总行（多选时应包含「正在同时编辑 N 个 BO」）。</summary>
    internal string SummaryForProbe => _summaryText.Text;

    /// <summary>探针 / 自检用：按序号选中若干 BO（0 起；第一个当主 BO）。</summary>
    internal void SelectBosForProbe(params int[] indices)
    {
        _selectedBos.Clear();
        foreach (int index in indices)
        {
            if (index >= 0 && index < _main.Project.Rules.Bos.Count) _selectedBos.Add(index);
        }

        if (_selectedBos.Count == 0) _selectedBos.Add(Math.Clamp(_boIndex, 0, Math.Max(0, _main.Project.Rules.Bos.Count - 1)));
        _boIndex = indices.Length > 0 && _selectedBos.Contains(indices[0]) ? indices[0] : _selectedBos.Min;
        Refresh();
    }

    /// <summary>整块重画：BO 按钮、汇总行、两个半场的卡片列表。</summary>
    public void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            var rules = _main.Project.Rules;
            _boIndex = Math.Clamp(_boIndex, 0, Math.Max(0, rules.BoCount - 1));

            // BO 数量可能被规则变化裁掉：把选中集合收敛到合法范围，且永远至少有一个。
            _selectedBos.RemoveWhere(i => i < 0 || i >= rules.BoCount);
            if (_selectedBos.Count == 0) _selectedBos.Add(_boIndex);
            if (!_selectedBos.Contains(_boIndex)) _boIndex = _selectedBos.Min;

            RebuildBoButtons(rules);
            PaintBoButtons();
            RefreshSummary();

            foreach (var half in Halves) RefreshHalf(half);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshHalf(MatchHalf half)
    {
        var pane = _halves[half];
        pane.CardPanel.Children.Clear();

        var bo = SelectedBo;
        if (bo == null)
        {
            pane.CountText.Text = string.Empty;
            pane.Footer.Text = "规则里没有任何 BO 定义";
            return;
        }

        foreach (var step in bo.StepsOf(half)) pane.CardPanel.Children.Add(BuildCard(bo, step));

        pane.CountText.Text = $"{bo.StepsOf(half).Count()} 个步骤";
        pane.Footer.Text = half == MatchHalf.Upper
            ? "按住卡片拖动可改执行顺序，也可以用卡片上的上移 / 下移。地图步骤只在上半场。"
            : "按住卡片拖动可改执行顺序，也可以用卡片上的上移 / 下移。地图步骤只在上半场，这里不提供。";

        PaintTypeButtons(half);
    }

    private void RebuildBoButtons(MatchRuleSet rules)
    {
        string signature = string.Join("|", rules.Bos.Select(b => $"{b.Number}:{b.Name}"));
        if (signature == _boSignature) return;

        _boSignature = signature;
        _boPanel.Children.Clear();
        _boButtons.Clear();

        for (int i = 0; i < rules.Bos.Count; i++)
        {
            int index = i;
            var button = EditorChrome.Button(rules.Bos[i].Name, "EdBoButton",
                (_, _) => OnBoClicked(index));
            button.Padding = new Thickness(10, 3, 10, 3);
            _boPanel.Children.Add(button);
            _boButtons.Add(button);
        }
    }

    /// <summary>按当前 <see cref="_boIndex"/> 画 BO 按钮的选中态（同主窗口 BO 数选择器的画法）。</summary>
    private void PaintBoButtons()
    {
        var selectedBackground = EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue);
        var selectedBorder = EditorChrome.Brush("EdAccent", Brushes.SteelBlue);
        var normalBackground = EditorChrome.Brush("EdPanelAlt", Brushes.DimGray);
        var normalBorder = EditorChrome.Brush("EdBorder", Brushes.Gray);
        var normalForeground = EditorChrome.Brush("EdText", Brushes.White);

        for (int i = 0; i < _boButtons.Count; i++)
        {
            bool selected = _selectedBos.Contains(i);
            var button = _boButtons[i];
            button.Background = selected ? selectedBackground : normalBackground;
            button.BorderBrush = selected ? selectedBorder : normalBorder;
            button.Foreground = selected ? Brushes.White : normalForeground;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void PaintTypeButtons(MatchHalf half)
    {
        if (!_typeButtons.TryGetValue(half, out var buttons)) return;
        _chosen.TryGetValue(half, out var chosen);

        var selectedBackground = EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue);
        var selectedBorder = EditorChrome.Brush("EdAccent", Brushes.SteelBlue);
        var normalBackground = EditorChrome.Brush("EdPanelAlt", Brushes.DimGray);
        var normalBorder = EditorChrome.Brush("EdBorder", Brushes.Gray);
        var normalForeground = EditorChrome.Brush("EdText", Brushes.White);

        foreach (var (button, action) in buttons)
        {
            bool selected = action == chosen;
            button.Background = selected ? selectedBackground : normalBackground;
            button.BorderBrush = selected ? selectedBorder : normalBorder;
            button.Foreground = selected ? Brushes.White : normalForeground;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void RefreshSummary()
    {
        var rules = _main.Project.Rules;
        var pools = _main.Project.Pools;
        var bo = SelectedBo;

        if (bo == null)
        {
            _summaryText.Text = "规则里没有任何 BO 定义";
            _mapCountText.Text = string.Empty;
            return;
        }

        // 1.0.22（用户要求）：多选时给出明确的"正在同时编辑 N 个 BO"提示。
        string scope = _selectedBos.Count > 1
            ? $"正在同时编辑 {_selectedBos.Count} 个 BO：{string.Join("、", EditingBos.Select(b => b.Name))} · "
            : string.Empty;

        _summaryText.Text = scope + $"{bo.Name} · 步骤 {bo.StepCount} 个 · 上半场 {bo.StepsOf(MatchHalf.Upper).Count()} 个" +
                            $" · 下半场 {bo.StepsOf(MatchHalf.Lower).Count()} 个";

        // 用户确认过的约定：地图 ban 的张数 = 这个 BO 里 BanMap 步骤的个数（pick 同理）；
        // 1.0.63 起再把队伍归属写在同一行（选图队伍 / ban 图 = 对方，规则派生）。
        _mapCountText.Text = $"禁用地图 {bo.CountSteps(MatchStepAction.BanMap, MatchHalf.Upper)} 张" +
                             $" · 选择地图 {bo.CountSteps(MatchStepAction.PickMap, MatchHalf.Upper)} 张" +
                             (bo.MapPickStep != null
                                 ? $" · {MapOwnershipText(bo.MapPickActor)}"
                                 : string.Empty);

        // 全局禁用容量的默认值 16 / 4 是**算出来的**，算式写在 MatchRuleSet.GlobalBanCapacity 里：
        //   求生：每个半场 4 名求生者各选 1 个角色 → 4 × 前四个 BO = 16；
        //   监管：每个半场 1 名监管者选 1 个角色 → 1 × 前四个 BO = 4。
        // 这两个框可以覆盖它（1.0.17 起覆盖值属于**池子**那份内容数据，写进 pools.json）；
        // 「恢复默认」把覆盖清掉。
        string survivorText = rules.GlobalBanCapacity(PlayerCamp.Sur, pools).ToString(CultureInfo.InvariantCulture);
        string hunterText = rules.GlobalBanCapacity(PlayerCamp.Hun, pools).ToString(CultureInfo.InvariantCulture);
        if (_banSurvivorBox.Text != survivorText) _banSurvivorBox.Text = survivorText;
        if (_banHunterBox.Text != hunterText) _banHunterBox.Text = hunterText;

        _banHintText.Text = pools.HasGlobalBanOverride ? "当前为手动设置（存 pools.json）" : "当前按步骤推导";
    }

    // ================================================================ 增 / 删 / 改 / 排序

    private void OnAddStep(MatchHalf half)
    {
        var bos = EditingBos;
        if (bos.Count == 0) return;

        var action = _chosen.TryGetValue(half, out var chosen) ? chosen : ActionsFor(half)[0];

        // 界面先拦一道（下半场的类型按钮里本来就没有地图步骤）：模型也会拒，但别让用户白点
        if (action.IsMapAction() && half != MatchHalf.Upper)
        {
            _main.SetStatus("地图步骤只在上半场：下半场与上半场同一张地图");
            return;
        }

        // 多选时**每个选中的 BO 各加一个同样的步骤**；单选时与旧行为完全一致。
        foreach (var bo in bos)
            bo.Add(action, half, DefaultActor(action), DefaultCamp(action), 1, DefaultSeconds(action), false);

        Refresh();
        string tail = bos.Count == 1
            ? $"，现在 {bos[0].StepsOf(half).Count()} 个"
            : $"（同时应用到 {bos.Count} 个 BO）";
        Commit($"{ScopeName(bos)} {half.Label()}加了一个「{action.Label()}」步骤{tail}");
    }

    private void OnDeleteStep(MatchBoDefinition bo, MatchStep step)
    {
        if (bo.IndexOf(step) < 0) return;

        string label = step.Action.Label();

        // 单选：与旧行为完全一致（先给一句可读提示，再删）。
        if (EditingBos.Count == 1)
        {
            _main.SetStatus($"{bo.Name} 正在删除「{label}」步骤，后面的步骤会往前挪。");
            bo.Steps.Remove(step);
            Refresh();
            Commit($"{bo.Name} 删了一个「{label}」步骤，还剩 {bo.StepCount} 个");
            return;
        }

        // 多选：按"同一半场 + 同一类型 + 同一次出现"在每个选中 BO 里删对应步骤，找不到就跳过。
        int occurrence = OccurrenceInHalf(bo, step);
        int deleted = 0;
        int skipped = 0;
        foreach (var targetBo in EditingBos)
        {
            var target = StepIn(targetBo, step.Half, step.Action, occurrence);
            if (target == null)
            {
                skipped++;
                continue;
            }

            targetBo.Steps.Remove(target);
            deleted++;
        }

        Refresh();
        string skipNote = skipped > 0 ? $"，{skipped} 个 BO 没有对应步骤已跳过" : string.Empty;
        Commit($"{ScopeName(EditingBos)} 各删了一个「{label}」步骤（共 {deleted} 个{skipNote}）");
    }

    /// <summary>
    /// 多选时的拖放排序：每个选中的 BO 里取"同类型 + 同一次出现"的两步，按同一个 before/after 语义移动。
    /// 单选时原样调用 <see cref="StepOrdering.MoveBeside"/>。
    /// </summary>
    private bool MoveStepBesideAll(MatchBoDefinition primaryBo, MatchStep dragged, MatchStep target, bool after)
    {
        if (EditingBos.Count == 1) return StepOrdering.MoveBeside(primaryBo, dragged, target, after);

        int draggedOccurrence = OccurrenceInHalf(primaryBo, dragged);
        int targetOccurrence = OccurrenceInHalf(primaryBo, target);
        bool any = false;

        foreach (var bo in EditingBos)
        {
            var source = StepIn(bo, dragged.Half, dragged.Action, draggedOccurrence);
            var destination = StepIn(bo, target.Half, target.Action, targetOccurrence);
            if (source == null || destination == null) continue;

            any |= StepOrdering.MoveBeside(bo, source, destination, after);
        }

        return any;
    }

    /// <summary>
    /// 「计入全局禁用」开关：单选时只改那一步；多选时把**每个选中 BO 的对应步骤**都设成同一个值。
    /// </summary>
    private void ToggleCountsToGlobalBan(MatchBoDefinition bo, MatchStep step, Button button)
    {
        bool value = !step.CountsToGlobalBan;
        int changed = 0;

        if (EditingBos.Count == 1)
        {
            step.CountsToGlobalBan = value;
            changed = 1;
        }
        else
        {
            int occurrence = OccurrenceInHalf(bo, step);
            foreach (var targetBo in EditingBos)
            {
                var target = StepIn(targetBo, step.Half, step.Action, occurrence);
                if (target == null) continue;
                target.CountsToGlobalBan = value;
                changed++;
            }
        }

        button.Content = BanText(step);
        RefreshSummary();
        Commit(EditingBos.Count == 1
            ? $"{bo.Name}「{step.Action.Label()}」的计入全局禁用改成 {(value ? "开" : "关")}"
            : $"{ScopeName(EditingBos)} 的「{step.Action.Label()}」计入全局禁用都改成 {(value ? "开" : "关")}（{changed} 个 BO）");
    }

    private void OnMoveStep(MatchBoDefinition bo, MatchStep step, int delta)
    {
        string label = step.Action.Label();

        if (EditingBos.Count == 1)
        {
            if (!bo.MoveStep(step, delta))
            {
                _main.SetStatus("这一步已经在头 / 尾了，挪不动");
                return;
            }

            Refresh();
            Commit($"已把「{label}」{(delta < 0 ? "上移" : "下移")}一位");
            return;
        }

        // 多选：每个选中的 BO 里，把"同半场同一位置"的那一步上移 / 下移一位。
        int occurrence = OccurrenceInHalf(bo, step);
        int moved = 0;
        int skipped = 0;
        foreach (var targetBo in EditingBos)
        {
            var target = StepIn(targetBo, step.Half, step.Action, occurrence);
            if (target == null)
            {
                skipped++;
                continue;
            }

            if (targetBo.MoveStep(target, delta)) moved++;
            else skipped++;
        }

        Refresh();
        if (moved == 0)
        {
            _main.SetStatus("选中的 BO 里这一步都在头 / 尾，挪不动");
            return;
        }

        string skipNote = skipped > 0 ? $" · {skipped} 个 BO 没有对应步骤 / 已在边界，已跳过" : string.Empty;
        Commit($"已把 {moved} 个 BO 里的「{label}」{(delta < 0 ? "上移" : "下移")}一位{skipNote}");
    }

    private void ApplyCount(MatchBoDefinition bo, MatchStep step, TextBox box)
    {
        if (_refreshing) return;

        string text = box.Text.Trim();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < 0)
        {
            box.Text = step.Count.ToString(CultureInfo.InvariantCulture);
            _main.SetStatus("数量要填 0 或正整数");
            return;
        }

        string label = step.Action.Label();

        if (EditingBos.Count == 1)
        {
            if (value == step.Count) return;
            step.Count = value;
            RefreshSummary();
            Commit($"{bo.Name}「{label}」的数量改成 {value}");
            return;
        }

        // 多选：把**同一个位置的步骤**在每个选中 BO 里的数量都改成这个值。
        int occurrence = OccurrenceInHalf(bo, step);
        int changed = 0;
        int skipped = 0;
        foreach (var targetBo in EditingBos)
        {
            var target = StepIn(targetBo, step.Half, step.Action, occurrence);
            if (target == null)
            {
                skipped++;
                continue;
            }

            target.Count = value;
            changed++;
        }

        RefreshSummary();
        string skipNote = skipped > 0 ? $"，{skipped} 个 BO 没有对应步骤已跳过" : string.Empty;
        Commit($"{ScopeName(EditingBos)}「{label}」的数量都改成 {value}（{changed} 个 BO{skipNote}）");
    }

    private void ApplySeconds(MatchBoDefinition bo, MatchStep step, TextBox box)
    {
        if (_refreshing) return;

        string text = box.Text.Trim();
        int? seconds;
        if (text.Length == 0)
        {
            seconds = null;
        }
        else if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < 0)
        {
            box.Text = step.Seconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _main.SetStatus("计时要填 0 或正整数，留空表示不计时");
            return;
        }
        else
        {
            seconds = value;
        }

        string label = step.Action.Label();

        if (EditingBos.Count == 1)
        {
            if (seconds == step.Seconds) return;
            step.Seconds = seconds;
            RefreshSummary();
            Commit(seconds.HasValue ? $"{bo.Name}「{label}」的计时改成 {seconds.Value} 秒" : $"{bo.Name}「{label}」改成不计时");
            return;
        }

        int occurrence = OccurrenceInHalf(bo, step);
        int changed = 0;
        int skipped = 0;
        foreach (var targetBo in EditingBos)
        {
            var target = StepIn(targetBo, step.Half, step.Action, occurrence);
            if (target == null)
            {
                skipped++;
                continue;
            }

            target.Seconds = seconds;
            changed++;
        }

        RefreshSummary();
        string skipNote = skipped > 0 ? $"，{skipped} 个 BO 没有对应步骤已跳过" : string.Empty;
        Commit($"{ScopeName(EditingBos)}「{label}」的计时都改成 {(seconds.HasValue ? seconds.Value + " 秒" : "不计时")}（{changed} 个 BO{skipNote}）");
    }


    // ------------------------------------------------ 地图步骤（只在上半场；选图带队伍、ban 图派生）

    private void OnAddMapStep(MatchStepAction action)
    {
        var bos = EditingBos;
        if (bos.Count == 0) return;

        // 地图步骤归属（1.0.63）：选图步骤默认队伍1（卡片上有下拉可改），ban 步骤不存队伍（= 对方）。
        // 多选时每个选中的 BO 各加一个。
        foreach (var bo in bos) bo.Add(action, MatchHalf.Upper, DefaultActor(action), null, 1, null, false);
        Refresh();
        string tail = bos.Count == 1
            ? $"，现在 {bos[0].CountSteps(action, MatchHalf.Upper)} 个"
            : $"（同时应用到 {bos.Count} 个 BO）";
        Commit($"{ScopeName(bos)} 加了一个{action.Label()}步骤{tail}");
    }

    private void OnRemoveMapStep(MatchStepAction action)
    {
        var bos = EditingBos;
        if (bos.Count == 0) return;

        var step = bos[0].StepsOf(MatchHalf.Upper).LastOrDefault(s => s.Action == action);
        if (step == null && bos.Count == 1)
        {
            _main.SetStatus($"{bos[0].Name} 上半场里没有{action.Label()}步骤可删");
            return;
        }

        int removed = 0;
        foreach (var bo in bos)
        {
            var target = bo.StepsOf(MatchHalf.Upper).LastOrDefault(s => s.Action == action);
            if (target == null) continue;
            bo.Steps.Remove(target);
            removed++;
        }

        Refresh();
        if (removed == 0)
        {
            _main.SetStatus($"选中的 BO 上半场里都没有{action.Label()}步骤可删");
            return;
        }

        string tail = bos.Count == 1 ? $"，现在 {bos[0].CountSteps(action, MatchHalf.Upper)} 个" : $"（共 {removed} 个 BO）";
        Commit($"{ScopeName(bos)} 删了一个{action.Label()}步骤{tail}");
    }

    // ------------------------------------------------ 全局禁用数量

    private void OnApplyGlobalBan()
    {
        var rules = _main.Project.Rules;
        var pools = _main.Project.Pools;

        if (!int.TryParse(_banSurvivorBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int survivors) || survivors < 0)
        {
            _main.SetStatus("求生角色的全局禁用数量要填 0 或正整数");
            return;
        }

        if (!int.TryParse(_banHunterBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hunters) || hunters < 0)
        {
            _main.SetStatus("监管角色的全局禁用数量要填 0 或正整数");
            return;
        }

        pools.SetGlobalBanCapacity(PlayerCamp.Sur, survivors);
        pools.SetGlobalBanCapacity(PlayerCamp.Hun, hunters);
        RefreshSummary();
        CommitPools($"全局禁用数量改成 求生 {rules.GlobalBanCapacity(PlayerCamp.Sur, pools)} 监管 {rules.GlobalBanCapacity(PlayerCamp.Hun, pools)}");
    }

    private void OnResetGlobalBan()
    {
        var rules = _main.Project.Rules;
        var pools = _main.Project.Pools;
        pools.SetGlobalBanCapacity(PlayerCamp.Sur, null);
        pools.SetGlobalBanCapacity(PlayerCamp.Hun, null);
        RefreshSummary();
        CommitPools($"全局禁用数量恢复成按步骤推导：求生 {rules.GlobalBanCapacity(PlayerCamp.Sur, pools)} 监管 {rules.GlobalBanCapacity(PlayerCamp.Hun, pools)}");
    }

    // ================================================================ 落盘 / 提示

    /// <summary>把一次**规则**改动落到 rules.json 并写状态栏；模型的校验文字原样带出来（不抛异常）。</summary>
    private void Commit(string message)
    {
        // 1.0.22（用户要求）：规则一改**立即**反映到赛程信息（卡片序列 / 当前上场 / 步数进度），
        // 不需要重启或重开面板。事件链也会排一次刷新；这里显式再刷一次并**保留当前卡片定位**，
        // 保证用户点完就看见结果。
        _main.RefreshSchedulePanelPreservingPosition();

        string note = _main.Project.SaveGameRules(SaveRulesPathOverride) ? "已写入 rules.json" : "写入 rules.json 失败";
        var errors = _main.Project.Rules.Validate();
        string suffix = errors.Count == 0 ? string.Empty : $"；{errors.Count} 项待修正：{errors[0]}";

        _main.SetStatus($"{message}；{note}{suffix}");
    }

    /// <summary>
    /// 把一次**池子**改动（全局禁用名额）落到 pools.json 并写状态栏。
    /// 名额改了要同步赛程里四个桶的容量（它们不订阅 pools.json，免得每次改池子都重建）。
    /// </summary>
    private void CommitPools(string message)
    {
        string note = _main.Project.SaveGamePools() ? "已写入 pools.json" : "写入 pools.json 失败";
        _main.Project.Schedule.ApplyRules(_main.Project.Rules, _main.Project.Pools);
        var errors = _main.Project.Pools.Validate();
        string suffix = errors.Count == 0 ? string.Empty : $"；{errors.Count} 项待修正：{errors[0]}";

        _main.SetStatus($"{message}；{note}{suffix}");
    }

    // ------------------------------------------------ 新步骤的默认值

    /// <summary>
    /// 新步骤的操作方（1.0.63；1.0.65 起选图取**当前地图归属**，2.3.0 起归属在赛程信息里点按钮互换）：
    /// ban 图 / 选阵营不指定队伍，其余按"该阵营的队伍"（同默认规则）。
    /// 这样新加的选图步骤不会和赛程信息里的归属打架。
    /// </summary>
    private MatchActor DefaultActor(MatchStepAction action)
        => action == MatchStepAction.PickMap ? _main.Project.PreMatch.MapPickActor
            : action.IsMapAction() || action == MatchStepAction.PickCamp ? MatchActor.None
            : MatchActor.Any;

    /// <summary>
    /// 新步骤的默认阵营（= 执行方处于哪个阵营，注意与"被 ban 的角色属于哪个阵营"相反）：
    /// `禁用求生角色` 由监管方执行、`禁用监管角色` 由求生方执行，选角色 / 天赋则是该阵营自己选。
    /// </summary>
    private static PlayerCamp? DefaultCamp(MatchStepAction action) => action switch
    {
        MatchStepAction.BanSur => PlayerCamp.Hun,
        MatchStepAction.BanHun => PlayerCamp.Sur,
        MatchStepAction.PickSur or MatchStepAction.PickSurTalent or MatchStepAction.DistributeChara => PlayerCamp.Sur,
        MatchStepAction.PickHun or MatchStepAction.PickHunTalent => PlayerCamp.Hun,
        _ => null,
    };

    /// <summary>新步骤的默认计时：地图与选阵营不计时，其余 60 秒（同默认规则）。</summary>
    private static int? DefaultSeconds(MatchStepAction action)
        => action.IsMapAction() || action == MatchStepAction.PickCamp ? null : 60;

    /// <summary>探针 / 自检用：按当前选中范围加一个步骤（走的就是「添加步骤」按钮那条路）。</summary>
    internal void AddStepForProbe(MatchHalf half, MatchStepAction action)
    {
        _chosen[half] = action;
        OnAddStep(half);
    }

    /// <summary>探针 / 自检用：按当前选中范围删掉某一步（走的就是卡片上的「删除」那条路）。</summary>
    internal void DeleteStepForProbe(int boIndex, MatchHalf half, MatchStepAction action, int occurrence = 0)
    {
        var bo = _main.Project.Rules.Bos.ElementAtOrDefault(boIndex);
        var step = bo?.StepsOf(half).Where(s => s.Action == action).ElementAtOrDefault(occurrence);
        if (bo != null && step != null) OnDeleteStep(bo, step);
    }

    /// <summary>探针 / 自检用：改某一步的数量（走的就是数量输入框的 LostFocus / Enter 那条路）。</summary>
    internal void SetCountForProbe(int boIndex, MatchHalf half, MatchStepAction action, int value, int occurrence = 0)
    {
        var bo = _main.Project.Rules.Bos.ElementAtOrDefault(boIndex);
        var step = bo?.StepsOf(half).Where(s => s.Action == action).ElementAtOrDefault(occurrence);
        if (bo == null || step == null) return;

        ApplyCount(bo, step, EditorChrome.TextBox(value.ToString(CultureInfo.InvariantCulture), 34));
    }


    /// <summary>探针 / 自检用：把某一步上移 / 下移（走的就是卡片上的「上移 / 下移」那条路）。</summary>
    internal void MoveStepForProbe(int boIndex, MatchHalf half, MatchStepAction action, int delta, int occurrence = 0)
    {
        var bo = _main.Project.Rules.Bos.ElementAtOrDefault(boIndex);
        var step = bo?.StepsOf(half).Where(s => s.Action == action).ElementAtOrDefault(occurrence);
        if (bo != null && step != null) OnMoveStep(bo, step, delta);
    }

    /// <summary>截图钩子用：上半场的步骤卡片列表（滚到它就能看见卡片）。</summary>
    internal FrameworkElement? StepCardsAnchor
        => _halves.TryGetValue(MatchHalf.Upper, out var pane) ? pane.CardPanel : null;

    /// <summary>
    /// 截图钩子用（1.0.63）：把上半场卡片列表滚到「选择地图」那张卡 —— 卡片按步骤顺序 1:1 排列，
    /// 所以直接找第几个 PickMap 步骤对应的子元素 <c>BringIntoView()</c>（「由赛程信息决定」那一行就在这张卡上）。
    /// </summary>
    internal bool ScrollToMapPickCardForProbe()
    {
        var bo = SelectedBo;
        if (bo == null || !_halves.TryGetValue(MatchHalf.Upper, out var pane)) return false;

        int index = bo.StepsOf(MatchHalf.Upper)
            .Select((step, i) => (step, i))
            .Where(item => item.step.Action == MatchStepAction.PickMap)
            .Select(item => item.i)
            .DefaultIfEmpty(-1)
            .First();

        if (index < 0 || index >= pane.CardPanel.Children.Count) return false;
        if (pane.CardPanel.Children[index] is FrameworkElement card) card.BringIntoView();
        return true;
    }

    /// <summary>一个半场的控件与状态。</summary>
    private sealed class HalfPane
    {
        public HalfPane(MatchHalf half) => Half = half;

        public MatchHalf Half { get; }

        public StackPanel CardPanel { get; set; } = null!;

        public TextBlock CountText { get; set; } = null!;

        public TextBlock Footer { get; set; } = null!;
    }
}

/// <summary>
/// 拖放排序的下标换算。**`Drop` 处理里唯一改数组顺序的那一句就是调它**，
/// 一次性探针验的也是它（拖放本身没法用截图证明）。
///
/// <para>顺序 = <see cref="MatchBoDefinition.Steps"/> 的数组顺序 = 步骤执行顺序（用户已确认"拖动改的是执行顺序"）。</para>
/// </summary>
internal static class StepOrdering
{
    /// <summary>
    /// 把 <paramref name="dragged"/> 挪到 <paramref name="target"/> 之前（<paramref name="insertAfter"/> = false）
    /// 或之后（true）。
    ///
    /// <para>下标换算的理由：<c>ObservableCollection.Move</c> 是"先摘掉、再插到新下标"，
    /// 所以被拖的步骤原来在目标**之前**时，目标在被摘掉之后的下标要减 1。
    /// 挪了等于没挪的情况（正好插在相邻的位置）返回 false —— 界面上就不会报"已移动"。</para>
    /// </summary>
    public static bool MoveBeside(MatchBoDefinition bo, MatchStep dragged, MatchStep target, bool insertAfter)
    {
        ArgumentNullException.ThrowIfNull(bo);

        int from = bo.IndexOf(dragged);
        int to = bo.IndexOf(target);

        if (from < 0 || to < 0 || from == to) return false;
        if (insertAfter && to == from - 1) return false;    // 插在"上一条"之后 = 没动
        if (!insertAfter && to == from + 1) return false;   // 插在"下一条"之前 = 没动

        int destination = from < to ? to - 1 : to;
        if (insertAfter) destination++;

        return bo.MoveStep(from, destination);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 一支队伍的赛前信息卡片（1.0.0 按 Figma `Team Information` 的 299×609 单队块重做，**固定两支**）。
///
/// <code>
/// ┌──────────────────────────────────┐
/// │ [队名输入框]              (●)  [↑] │  ← (●) 主题色圆钮（打开既有色盘）；[↑] 导入队伍信息
/// │ ┌ 求生者 ──────────────────────┐ │
/// │ │ [选手 ID]（28px 一行）       │ │  ← 细滚动条 4px
/// │ │ …                            │ │
/// │ │ [ + ]                        │ │
/// │ └──────────────────────────────┘ │
/// │ ┌ 监管者 ──────────────────────┐ │
/// │ │ [选手 ID]                    │ │
/// │ │ [ + ]                        │ │
/// │ └──────────────────────────────┘ │
/// └──────────────────────────────────┘
/// </code>
///
/// **本段刻意不再画「上场勾选」**（评论 #11：首发移到赛程信息的「当前上场」）。
/// 也不再有「主场」按钮（用户 2026-10-20 确认数据与界面一并移除）。
/// 控件只用渲染行为确定的 TextBlock / TextBox / Button / Border（见 DEVELOPMENT.md 的渲染坑），
/// 不用 CheckBox、不用自定义 ControlTemplate。
/// </summary>
public sealed class TeamCard : UserControl
{
    /// <summary>赛前信息里一行选手的高度（评论 #11 / Figma 的 28px 行高）。</summary>
    public const double PlayerRowHeight = 28;

    /// <summary>名单区最少保留一行的高度（没有选手时仍然给「+」留出位置）。</summary>
    internal const double MinRosterSectionHeight = PlayerRowHeight + 3;

    /// <summary>
    /// 名单区自适应上限：超过这个高度就在**区域内部**滚动（4px 细滚动条），
    /// 保证两张并排的队伍卡不会被 12 名选手撑破赛前信息面板。
    /// 186 = 6 行（28 + 3）× 6。
    /// </summary>
    internal const double MaxRosterSectionHeight = 186;

    /// <summary>名单行尾「×」删除按钮的点击区边长（评论要求约 20×20，落在 28px 行高里垂直居中）。</summary>
    internal const double RosterDeleteButtonSize = 20;

    private readonly PreMatchTeam _team;
    private readonly Action<string> _report;
    private readonly Action<PreMatchTeam>? _import;
    private readonly Action<PreMatchTeam>? _exportTemplate;

    /// <summary>卡片内容有任何改动（逐字改队名/改 ID/加行/换色）时触发，供外层刷新确认按钮与赛程。</summary>
    public event Action? Changed;

    private readonly TextBox _nameBox;
    private readonly Button _colorButton;
    private readonly Button _importButton;
    private readonly Button _exportButton;
    private readonly StackPanel _survivorRows = new();
    private readonly StackPanel _hunterRows = new();
    private ScrollViewer _survivorScroll = null!;
    private ScrollViewer _hunterScroll = null!;
    private Border _survivorSection = null!;
    private Border _hunterSection = null!;
    private Button _survivorAddButton = null!;
    private Button _hunterAddButton = null!;
    private bool _syncingName;

    /// <param name="team">这一张卡片对应的队伍。</param>
    /// <param name="preMatch">赛前信息（固定两支队伍；本程序不记录主场）。</param>
    /// <param name="report">把一句话写到主窗口状态栏（例如"已添加一名求生者"）。</param>
    /// <param name="import">点「↑」时调用（参数是这支队伍；实际的文件选择与导入在 MainWindow 里）。</param>
    /// <param name="exportTemplate">点「导出模板」时调用（导出**单队** Excel 模板，与导入格式一一对应）。</param>
    public TeamCard(PreMatchTeam team, PreMatchInfo preMatch, Action<string> report,
        Action<PreMatchTeam>? import = null, Action<PreMatchTeam>? exportTemplate = null)
    {
        _team = team;
        _ = preMatch;   // 保留构造签名（调用方不感知主场移除），但卡片不再需要赛前信息
        _report = report;
        _import = import;
        _exportTemplate = exportTemplate;

        // 卡片按内容高度向下长：外层 PreMatchTeamsPanel 是 Auto 行，卡片自己也顶端对齐，
        // 不再被父容器拉伸成固定高度（用户 2026-10-21：加行必须往下延长，不能把上面顶走）。
        VerticalAlignment = VerticalAlignment.Top;

        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Top };

        // ---------------- 队伍名称行：队名 / 主题色圆钮 / ↑ 导入 ----------------
        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Figma 的队伍名称行 = 队名 + 主题色圆钮 + 导出模板 + ↑（一行）。
        // 两张队伍卡在 447 宽的赛前信息里**并排**，所以这一行按比例收窄：
        // 队名框拿剩下的宽度（MinWidth 40），三个小按钮只占必需宽度。
        _nameBox = new TextBox
        {
            Style = Resource<Style>("EdTextBox"),
            FontSize = EditorChrome.Font("EdFontCaption", 11),
            Height = PlayerRowHeight,
            MinWidth = 40,
            Padding = new Thickness(4, 2, 4, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _nameBox.TextChanged += (_, _) =>
        {
            if (_syncingName) return;
            _team.Name = _nameBox.Text;
            Changed?.Invoke();   // 逐字联动顶栏 / 赛程 / 确认按钮
        };
        _nameBox.LostFocus += (_, _) => _report(ValidateCurrent());
        Grid.SetColumn(_nameBox, 0);
        header.Children.Add(_nameBox);

        _colorButton = new Button
        {
            Style = Resource<Style>("EdColorDotButton"),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _colorButton.Click += OnColorClick;
        Grid.SetColumn(_colorButton, 1);
        header.Children.Add(_colorButton);

        var importButton = new Button
        {
            Content = "↑",
            FontSize = EditorChrome.Font("EdFontHeading", 13),
            Width = 28,
            Height = PlayerRowHeight,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyStyle(importButton, "EdButton");
        importButton.Click += (_, _) => _import?.Invoke(_team);
        Grid.SetColumn(importButton, 3);
        header.Children.Add(importButton);
        _importButton = importButton;

        // B2：**导出模板**（单队）。导出的是这一个队伍块自己的信息：
        // 队伍名称 / 主题色 / 队徽 + 「类型」表头下的求生者 / 监管者 ID 列，
        // 与「↑」导入读的单队 Excel 格式一一对应（导出 → 再导入往返一致）。
        _exportButton = new Button
        {
            Content = "导出模板",
            FontSize = EditorChrome.Font("EdFontMicro", 10),
            Height = PlayerRowHeight,
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyStyle(_exportButton, "EdButton");
        _exportButton.Click += (_, _) => _exportTemplate?.Invoke(_team);
        Grid.SetColumn(_exportButton, 2);
        header.Children.Add(_exportButton);

        root.Children.Add(header);

        // ---------------- 求生者 / 监管者名单 ----------------
        // 高度按**已有选手数**算（见 UpdateSectionHeights）：0 人也留 1 行，
        // 超出上限时在区域内部滚动，绝不把卡片撑破。
        _survivorSection = BuildSection("求生者", _survivorRows, PlayerCamp.Sur,
            out _survivorScroll, out _survivorAddButton);
        _hunterSection = BuildSection("监管者", _hunterRows, PlayerCamp.Hun,
            out _hunterScroll, out _hunterAddButton);
        root.Children.Add(_survivorSection);
        root.Children.Add(_hunterSection);

        Content = new Border
        {
            Background = Resource<Brush>("EdPanelAlt"),
            BorderBrush = Resource<Brush>("EdBorderSoft"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8, 8, 8, 8),
            Margin = new Thickness(0, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Top,
            Child = root,
        };

        Refresh();
    }

    /// <summary>当前队伍（主窗口保存 / 校验时用）。</summary>
    public PreMatchTeam Team => _team;

    /// <summary>这支队伍是队伍1 还是队伍2（0 / 1）。</summary>
    public int TeamIndex => _team.Index;

    /// <summary>队名输入框（探针用：确认"队伍名称行"真的存在）。</summary>
    internal TextBox NameBoxForProbe => _nameBox;

    /// <summary>主题色圆钮（探针用：确认点开的是既有色盘、不是主场按钮）。</summary>
    internal Button ColorButtonForProbe => _colorButton;

    /// <summary>「↑」导入按钮（探针用：确认队伍名称行真的有导入入口）。</summary>
    internal Button ImportButtonForProbe => _importButton;

    /// <summary>「导出模板」按钮（探针用：确认单队模板导出入口就在 ↑ 旁边）。</summary>
    internal Button ExportTemplateButtonForProbe => _exportButton;

    /// <summary>
    /// 重建整张卡片（读取工程 / 导入队伍信息之后调用）。
    /// **不重建队名输入框本身**，所以正在编辑时不会丢焦点。
    /// </summary>
    public void Refresh()
    {
        _syncingName = true;
        try
        {
            _nameBox.Text = _team.Name;
        }
        finally
        {
            _syncingName = false;
        }

        _colorButton.Background = _team.ThemeBrush;
        RebuildRows(_survivorRows, _team.Survivors, PlayerCamp.Sur);
        RebuildRows(_hunterRows, _team.Hunters, PlayerCamp.Hun);
        UpdateSectionHeights();
    }

    /// <summary>
    /// 名单区高度 = max(选手数, 1) 行，封顶 <see cref="MaxRosterSectionHeight"/>。
    /// 超过上限时 ScrollViewer 自己出现 4px 细滚动条；没超过时高度刚好贴住内容，不留大片空白。
    /// </summary>
    private void UpdateSectionHeights()
    {
        // 两块名单**各自按内容高度**，互不重新分配：0 人留 1 行，封顶 186（6 行），超出在区域内部滚动。
        // 刻意不再做"合计 300px 再按比例分"：那会让一个区域的高度随另一个区域的行数变化（加监管者时
        // 求生者区可能跟着变矮 / 上移，用户 2026-10-21 反馈）。卡片整体超过面板可视高度时由外层滚动。
        _survivorScroll.Height = Math.Min(MaxRosterSectionHeight,
            Math.Max(1, _team.Survivors.Count) * (PlayerRowHeight + 3));
        _hunterScroll.Height = Math.Min(MaxRosterSectionHeight,
            Math.Max(1, _team.Hunters.Count) * (PlayerRowHeight + 3));
    }


    /// <summary>探针 / 自检用：求生者名单区当前高度（随人数伸缩）。</summary>
    internal double SurvivorSectionHeightForProbe => _survivorScroll.Height;

    /// <summary>探针 / 自检用：监管者名单区当前高度（随人数伸缩）。</summary>
    internal double HunterSectionHeightForProbe => _hunterScroll.Height;

    /// <summary>探针 / 自检用：名单区高度上限（186 = 6 行）。</summary>
    internal double MaxRosterSectionHeightForProbe => MaxRosterSectionHeight;

    /// <summary>探针 / 自检用：求生者名单当前是否真的出现了纵向滚动条。</summary>
    internal bool SurvivorScrollBarVisibleForProbe
        => _survivorScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible;

    /// <summary>探针 / 自检用：监管者名单当前是否真的出现了纵向滚动条。</summary>
    internal bool HunterScrollBarVisibleForProbe
        => _hunterScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible;

    /// <summary>探针 / 自检用：求生者名单的滚动宿主（直接改模型造 0 / 4 / 12 人用例）。</summary>
    internal ScrollViewer SurvivorScrollForProbe => _survivorScroll;

    /// <summary>探针 / 自检用：求生者区（带标题与「+」的整块）在**卡片坐标**里的顶边 y。</summary>
    internal double SurvivorSectionTopInCardForProbe => SectionTopInCard(_survivorSection);

    /// <summary>探针 / 自检用：监管者区在卡片坐标里的顶边 y。</summary>
    internal double HunterSectionTopInCardForProbe => SectionTopInCard(_hunterSection);

    /// <summary>探针 / 自检用：求生者区在**窗口坐标**里的顶边 y（外层滚动一旦变化，这个值会变）。</summary>
    internal double SurvivorSectionTopInWindowForProbe => SectionTopInWindow(_survivorSection);

    /// <summary>探针 / 自检用：监管者区在窗口坐标里的顶边 y。</summary>
    internal double HunterSectionTopInWindowForProbe => SectionTopInWindow(_hunterSection);

    /// <summary>探针 / 自检用：整张卡片当前高度。</summary>
    internal double CardHeightForProbe => ActualHeight;

    /// <summary>探针 / 自检用：求生者名单当前行数（界面行数，不读模型）。</summary>
    internal int SurvivorRowCountForProbe => _survivorRows.Children.Count;

    /// <summary>探针 / 自检用：监管者名单当前行数（界面行数，不读模型）。</summary>
    internal int HunterRowCountForProbe => _hunterRows.Children.Count;

    /// <summary>探针 / 自检用：求生者区的「+」加行按钮。</summary>
    internal Button SurvivorAddButtonForProbe => _survivorAddButton;

    /// <summary>探针 / 自检用：监管者区的「+」加行按钮。</summary>
    internal Button HunterAddButtonForProbe => _hunterAddButton;

    /// <summary>探针 / 自检用：求生者每行行尾的「×」删除按钮（按行顺序）。</summary>
    internal IReadOnlyList<Button> SurvivorDeleteButtonsForProbe => DeleteButtons(_survivorRows);

    /// <summary>探针 / 自检用：监管者每行行尾的「×」删除按钮（按行顺序）。</summary>
    internal IReadOnlyList<Button> HunterDeleteButtonsForProbe => DeleteButtons(_hunterRows);

    private static IReadOnlyList<Button> DeleteButtons(StackPanel rows)
        => rows.Children.OfType<Grid>()
            .SelectMany(row => row.Children.OfType<Button>())
            .Where(button => (button.Tag as string) == "roster-delete")
            .ToList();

    private double SectionTopInCard(FrameworkElement section)
    {
        if (!IsArrangeValid) UpdateLayout();
        return section.TranslatePoint(new Point(0, 0), this).Y;
    }

    private double SectionTopInWindow(FrameworkElement section)
    {
        if (!IsArrangeValid) UpdateLayout();
        var window = Window.GetWindow(this);
        return window == null ? double.NaN : section.TranslatePoint(new Point(0, 0), window).Y;
    }

    /// <summary>
    /// 校验本队名单并返回一句可读结论（主窗口把它写进状态栏）。
    /// **不抛异常**：所有问题都是文字。1.0.0 起不再要求"已经勾好上场"。
    /// </summary>
    public string ValidateCurrent()
    {
        var errors = _team.ValidateRosterOnly();
        return errors.Count == 0
            ? $"{_team.DisplayName}：名单检查通过（求生者 {_team.Survivors.Count} 名 / 监管者 {_team.Hunters.Count} 名）"
            : $"{_team.DisplayName}：{string.Join("；", errors)}";
    }

    // ================================================================ 构造

    private Border BuildSection(string title, StackPanel rows, PlayerCamp camp,
        out ScrollViewer scroll, out Button addButton)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            Style = Resource<Style>("EdDimText"),
            FontSize = EditorChrome.Font("EdFontCaption", 11),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(1, 0, 0, 4),
        });

        scroll = new ScrollViewer
        {
            Height = MinRosterSectionHeight,
            Style = Resource<Style>("EdPreMatchScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            PanningMode = PanningMode.VerticalOnly,
            Content = rows,
        };
        content.Children.Add(scroll);
        content.Children.Add(new Border { Height = 3 });

        var add = new Button
        {
            Content = "+",
            FontSize = EditorChrome.Font("EdFontReadout", 14),
            Height = 24,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // 加行只走鼠标：不给键盘焦点，否则外层 ScrollViewer 会为了把焦点元素滚进视口而整体上移
            // （用户看到的就是"加一行监管者，求生者区被顶上去"）。
            Focusable = false,
        };
        add.RequestBringIntoView += (_, e) => e.Handled = true;
        ApplyStyle(add, "EdButton");
        add.Click += (_, _) => OnAddPlayer(camp);
        content.Children.Add(add);
        addButton = add;

        return new Border
        {
            Background = Resource<Brush>("EdPanelBg"),
            BorderBrush = Resource<Brush>("EdBorderSoft"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Child = content,
        };
    }

    private void RebuildRows(StackPanel host, IList<PreMatchPlayer> players, PlayerCamp camp)
    {
        host.Children.Clear();
        for (int i = 0; i < players.Count; i++) host.Children.Add(BuildRow(players[i], camp));
    }

    /// <summary>一行选手：ID 输入框 + 行尾「×」删除按钮（行高 28；不再有上场框）。</summary>
    private Grid BuildRow(PreMatchPlayer player, PlayerCamp camp)
    {
        var line = new Grid { Height = PlayerRowHeight, Margin = new Thickness(0, 0, 0, 3) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var idBox = new TextBox
        {
            Style = Resource<Style>("EdTextBox"),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            Height = PlayerRowHeight,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = player.Name,
            // 探针 / 自检按 Tag 认这些「选手 ID」输入框（不再靠悬停提示区分）。
            Tag = "roster",
        };
        idBox.TextChanged += (_, _) =>
        {
            if (player.Name == idBox.Text) return;
            player.Name = idBox.Text;
            Changed?.Invoke();
        };
        idBox.LostFocus += (_, _) => _report(ValidateCurrent());
        Grid.SetColumn(idBox, 0);
        line.Children.Add(idBox);

        // 行尾「×」：无边框、浅灰、悬停红（EdCloseHover），点击区 20×20、手型光标。
        // 不抢键盘焦点：删行只走鼠标，避免外层滚动条为了显示焦点元素把整张卡片上移。
        var delete = new Button
        {
            Style = Resource<Style>("EdRosterDeleteButton"),
            Content = new TextBlock { Text = "×" },
            Width = RosterDeleteButtonSize,
            Height = RosterDeleteButtonSize,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Tag = "roster-delete",
        };
        delete.RequestBringIntoView += (_, e) => e.Handled = true;
        delete.Click += (_, _) => OnDeletePlayer(player, camp);
        Grid.SetColumn(delete, 1);
        line.Children.Add(delete);

        return line;
    }

    /// <summary>删掉这一行（**不论有没有填 ID**）。删空后自动补 1 个空行，名单至少保留 1 行。</summary>
    private void OnDeletePlayer(PreMatchPlayer player, PlayerCamp camp)
    {
        var players = camp == PlayerCamp.Sur ? _team.Survivors : _team.Hunters;
        int index = players.IndexOf(player);
        if (index < 0) return;

        players.RemoveAt(index);
        if (players.Count == 0)
            players.Add(new PreMatchPlayer { Camp = camp });   // 最少保留 1 个空行，继续输入

        RefreshRoster(camp);
        _report($"{_team.DisplayName}：已删除一名{(camp == PlayerCamp.Sur ? "求生者" : "监管者")}" +
                $"（共 {_team.Survivors.Count} / {_team.Hunters.Count} 行）。" + ValidateCurrent());
        Changed?.Invoke();
    }

    /// <summary>只重建改动的那一块名单并重算高度（另一块不动，避免刷新对方的输入框 / 滚动位置）。</summary>
    private void RefreshRoster(PlayerCamp camp)
    {
        if (camp == PlayerCamp.Sur) RebuildRows(_survivorRows, _team.Survivors, PlayerCamp.Sur);
        else RebuildRows(_hunterRows, _team.Hunters, PlayerCamp.Hun);
        UpdateSectionHeights();
    }

    // ================================================================ 交互

    private void OnAddPlayer(PlayerCamp camp)
    {
        if (camp == PlayerCamp.Sur) _team.Survivors.Add(new PreMatchPlayer { Camp = PlayerCamp.Sur });
        else _team.Hunters.Add(new PreMatchPlayer { Camp = PlayerCamp.Hun });

        RefreshRoster(camp);
        _report($"{_team.DisplayName}：已添加一名{(camp == PlayerCamp.Sur ? "求生者" : "监管者")}" +
                $"（共 {_team.Survivors.Count} / {_team.Hunters.Count} 行）。" + ValidateCurrent());
        Changed?.Invoke();
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        string? picked = ColorPickerDialog.Pick(owner, _team.ThemeColor);
        if (picked == null) return;

        _team.ThemeColor = picked;
        _colorButton.Background = _team.ThemeBrush;
        _report($"{_team.DisplayName}：主题色 = {_team.ThemeColor}");
        Changed?.Invoke();
    }

    private void ApplyStyle(Button button, string key)
    {
        if (Resource<Style>(key) is { } style) button.Style = style;
    }

    private static T? Resource<T>(string key) where T : class
        => Application.Current?.TryFindResource(key) as T;
}

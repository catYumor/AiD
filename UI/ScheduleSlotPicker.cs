using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 选择器里的一项：一个池子条目（**可能是"空"**）+ 现在能不能选 + 不能选的可读原因。
///
/// <para>"空"是一个**真的选项**（不是"没选"）：**禁用类槽位**与**「求生角色分配」的 4 个下拉**把它放进候选
/// （前者 = 可以不 ban、后者 = 这个角色不分配）
/// —— 参考图那批批注里用户明确要求"禁用添加'空'选项"；**所有正向选择**（选地图 / 选角色 /
/// 选上场选手）一律不提供它；**「求生角色分配」卡的 4 个下拉是唯一的例外**（本轮用户要求：
/// 选它 = 这个角色不分配）。过滤仍由构造参数 <c>allowEmpty</c> 决定，
/// **不靠文字里有没有「禁」字这类判断**。</para>
/// </summary>
internal sealed class ScheduleSlotOption
{
    private ScheduleSlotOption(GamePoolItem? item, bool available, string note, bool isNone)
    {
        Item = item;
        Available = available;
        Note = note;
        IsNone = isNone;
    }

    /// <summary>池子里的这一项（"空"选项时是 null）。</summary>
    public GamePoolItem? Item { get; }

    /// <summary>现在能不能选。</summary>
    public bool Available { get; }

    /// <summary>不能选的原因（能选时是空串）。</summary>
    public string Note { get; }

    /// <summary>是不是"空"那一项。</summary>
    public bool IsNone { get; }

    /// <summary>列表里显示的名字（"空" / 角色名 / 地图名）。</summary>
    public string DisplayName => IsNone ? "空" : Item?.DisplayName ?? "（未命名）";

    /// <summary>列表里的缩略图（"空"选项不画图）。</summary>
    public FrameworkElement Thumbnail(double size) => IsNone ? EditorChrome.NullImage(size) : EditorChrome.Thumbnail(Item!, size);

    public static ScheduleSlotOption Of(GamePoolItem item, bool available, string note) => new(item, available, note, false);

    public static ScheduleSlotOption None(bool available = true, string note = "") => new(null, available, note, true);
}

/// <summary>
/// 选择器的结果：取消 / 清空 / 选中了某一项。
/// </summary>
internal sealed class SchedulePickResult
{
    private SchedulePickResult(bool confirmed, bool cleared, GamePoolItem? item)
    {
        Confirmed = confirmed;
        Cleared = cleared;
        Item = item;
    }

    /// <summary>用户是不是确认了（false = 取消，什么都不改）。</summary>
    public bool Confirmed { get; }

    /// <summary>用户选了"空"（把槽位置空）。</summary>
    public bool Cleared { get; }

    /// <summary>选中的条目（"空" / 取消时是 null）。</summary>
    public GamePoolItem? Item { get; }

    public static SchedulePickResult Cancel() => new(false, false, null);

    public static SchedulePickResult Clear() => new(true, true, null);

    public static SchedulePickResult Chosen(GamePoolItem item) => new(true, false, item);
}

/// <summary>
/// **下拉 + 输入查找二合一**的槽位选择器（本项目自己的控件，不是 <c>ComboBox</c>）。
///
/// <para>参考图批注原文："禁用/选择同时支持输入查找和下拉选择"。落地成两件能渲染的普通零件：</para>
/// <list type="bullet">
///   <item><b>显示框</b> = 可输入的 <see cref="TextBox"/>：显示模式显示当前值，点开可直接打字；
///         1.0.25 起**单击只进输入态、不打开浮层**，浮层只由 ▼ / 停止输入 0.5 秒 / 双击打开；</item>
///   <item><b>下拉按钮</b> = 一个写着 <c>▼</c> 的普通 <see cref="Button"/>（点一下展开 / 收起）；</item>
///   <item><b>展开区</b> = 一个可滚动的候选列表（**不再有独立搜索框**，搜索已并入显示框），装在**独立的 <see cref="Popup"/> 浮层**里
///         （1.0.3 用户要求：不再内联展开 —— 打开浮层时卡片高度不变，也不挤动下面的内容）。</item>
/// </list>
///
/// <para>**为什么不用 <c>ComboBox</c>**：见 <c>docs/DEVELOPMENT.md</c> §14 的 0.3.3 ——
/// 本项目里 <c>CheckBox</c> 与自定义 <c>ControlTemplate</c> 的内容不渲染，
/// 所以这里只用 <see cref="Border"/> / <see cref="TextBlock"/> / <see cref="TextBox"/> /
/// <see cref="Button"/> / <see cref="Image"/> / <see cref="ScrollViewer"/>，
/// 颜色一律取 <see cref="Theme"/> 里既有的 <c>Ed*</c> 键。</para>
///
/// <para>不可选的条目**留在列表里但变暗**，点它会在下面给一句可读原因（**不是静默失败**）。</para>
/// </summary>
internal sealed class ScheduleSlotPicker
{
    // ================================================================ 尺寸（1.0.3：下拉按钮 ×2、显示框与按钮等高）
    //
    // 原来 compact 的下拉按钮是 14 宽 / 8 号字，显示框 24 高 / 10 号字 —— 用户嫌"大按钮配小框"。
    // 现在：按钮宽度与字号 **各 ×2**（14→28 / 8→16），显示框高度与按钮**等高**（24→34），
    // 字号按比例上调（10→12）。常规（非 compact）同样按比例：20→40 / 10→20 / 28→40 / 13→15。

    /// <summary>compact 显示框高度（也是 ▼ 按钮高度）：24 → 34。</summary>
    internal const double CompactDisplayHeight = 34;

    /// <summary>常规显示框高度：28 → 40。</summary>
    internal const double RegularDisplayHeight = 40;

    /// <summary>compact ▼ 按钮宽度：14 → 28（×2）。</summary>
    internal const double CompactToggleWidth = 28;

    /// <summary>常规 ▼ 按钮宽度：20 → 40（×2）。</summary>
    internal const double RegularToggleWidth = 40;

    /// <summary>compact ▼ 字号：8 → 16（×2）。</summary>
    internal const double CompactToggleFontSize = 16;

    /// <summary>常规 ▼ 字号：10 → 20（×2）。</summary>
    internal const double RegularToggleFontSize = 20;

    /// <summary>compact 显示框字号：10 → 12。</summary>
    internal static readonly double CompactDisplayFontSize = EditorChrome.Font("EdFontBody", 12);

    /// <summary>常规显示框字号：13 → 15。</summary>
    internal static readonly double RegularDisplayFontSize = EditorChrome.Font("EdFontTitle", 15);

    /// <summary>浮层的最小宽度（再窄也要放得下缩略图 + 候选名 + 原因）。</summary>
    internal const double PopupMinWidth = 240;

    private readonly StackPanel _root = new();
    private readonly Grid _choiceRow;
    private readonly TextBox _display;

    /// <summary>
    /// 省略号模式（「当前上场」那种 2×2 的窄格子）叠在显示框上的文字层：
    /// <see cref="TextBox"/> 自己没有 <see cref="TextTrimming"/>，靠这一层画 `…`（见构造函数的 <c>ellipsis</c>）。
    /// </summary>
    private readonly TextBlock _ellipsis;
    private readonly Button _toggle;
    private readonly Border _panel;

    /// <summary>候选浮层（1.0.3：独立 <see cref="Popup"/>，不再内联展开 —— 打开时卡片高度不变）。</summary>
    private readonly Popup _popup;

    private readonly StackPanel _list;
    private readonly ScrollViewer _listScroll;
    private readonly TextBlock _hint;

    /// <summary>
    /// **候选怎么来**：每次刷新都回池子现取一遍（调用方给的是"这个槽位现在能用哪些条目"，
    /// 实现见 <see cref="ScheduleFlowContext.BuildOptions"/>，它读的就是工程里那一份
    /// <c>DirectorProject.Pools</c>）。**刻意不在画的时候拍一份快照存下来** ——
    /// 那正是"编辑区加了地图、这里展开却是空的 / 还是旧的那几项"的根因：
    /// 快照一旦为空（例如「上一步」清空界面时传了空列表），就再没有任何链路把它灌回来。
    /// </summary>
    private readonly Func<IReadOnlyList<ScheduleSlotOption>> _optionsProvider;

    /// <summary>
    /// 候选里允不允许出现"空"：**禁用类槽位**（禁用地图 / 禁用求生 / 禁用监管）与
    /// **「求生角色分配」卡的 4 个选手下拉**为 <c>true</c>；其余正向选择一律 <c>false</c>。
    /// 它同时决定"用户把显示框里的字删空 = 选中「空」"这条行为（见 ApplyEmptyFromUserEdit）。
    /// </summary>
    private readonly bool _allowEmpty;
    /// <summary>候选行里画不画缩略图（「求生角色分配」的 4 个下拉 = false：那些选手 ID 没有图，画出来只是个占位）。</summary>
    private readonly bool _showThumbnails;

    /// <summary>"当前值已经不在游戏信息里"那句标记（删掉 / 改名之后显示，**绝不静默变成空白**）。</summary>
    private readonly TextBlock _staleNote;

    private readonly Action<GamePoolItem?> _onPick;
    private readonly Action<string> _report;
    private readonly string _fieldLabel;

    private IReadOnlyList<ScheduleSlotOption> _options = [];
    private List<ScheduleSlotOption> _filtered = [];

    /// <summary>显示框里现在写的是哪个值（判"它还在不在池子里"用；空串 = 还没选）。</summary>
    private string _currentValue = string.Empty;

    private readonly DispatcherTimer _typingDebounce;
    private string _query = string.Empty;
    private bool _typing;

    private bool _settingText;

    /// <summary>正在执行"用户删空 = 选中「空」"（防止 TextChanged 重入）。</summary>
    private bool _applyingEmpty;

    private bool _expanded;
    private bool _enabled = true;

    /// <summary>正在由代码关闭浮层（选中 / 收起）：这一次 <see cref="Popup.Closed"/> 不算"点外面关的"。</summary>
    private bool _suppressClosedNotice;

    /// <summary>代码主动收起后，迟到的 <see cref="Popup.Closed"/> 不要再把用户新输入擦掉。</summary>
    private bool _suppressCloseRestore;

    /// <summary>浮层刚被"点外面"关掉的时刻（同一个点击不要再把它弹回来）。</summary>
    private DateTime _autoClosedAt = DateTime.MinValue;

    /// <summary>浮层这次是向上翻（点击器下方放不下）还是向下弹。</summary>
    private bool _openUpwards;

    /// <summary>浮层贴点击器右沿弹（往右会跑出主窗口时），否则贴左沿。</summary>
    private bool _alignRight;

    /// <param name="allowEmpty">
    /// **是否把"空"放进候选**：**只有禁用类槽位**（禁用地图 / 禁用求生 / 禁用监管）与
    /// **「求生角色分配」卡的 4 个选手下拉**传 <c>true</c> —— 前者语义是"这个槽可以不 ban"，
    /// 后者语义是"这个角色不分配"（用户 2026-10-22 要求：**只给分配卡加空选项**）。
    /// 其余正向选择（选地图 / 选角色 / 当前上场 4+1）一律 <c>false</c>：只能换选、不能清空。
    /// 未选中时显示框**是空的**（1.0.25 起不再有「未选 / 未分配」占位），那是"没选"的状态，不是候选里的"空"，不受影响。
    /// </param>    /// <param name="compact">
    /// **窄格子模式**（「求生角色分配」卡那种一行 4 格的小组件用；1.0.0 第三段 C2）：
    /// 显示框的内距 / 字号 / 下拉按钮都比常规模式小一号，把宽度让给**选手 ID 文字** ——
    /// 主窗口 447 宽的右栏等窄宽度下，4 个下拉里的 ID 都不会被截。
    /// </param>
    /// <param name="ellipsis">
    /// 1.0.1 引入的**省略号模式**开关（「当前上场」求生侧一行 4 个下拉）。
    /// 1.0.3 起**所有**选择器都用同一层 <see cref="TextBlock"/> 画文字（垂直居中 + <see cref="TextTrimming.CharacterEllipsis"/>），
    /// 所以这个参数只为兼容既有调用点保留。完整值仍在模型与浮层候选列表里。
    /// </param>
    public ScheduleSlotPicker(
        string fieldLabel,
        double displayWidth,
        Func<IReadOnlyList<ScheduleSlotOption>> optionsProvider,
        Action<GamePoolItem?> onPick,
        Action<string> report,
        GamePool? pool = null,
        bool compact = false,
        bool ellipsis = false,
        bool allowEmpty = false,
  bool showThumbnails = true)
    {
        _optionsProvider = optionsProvider;
        _allowEmpty = allowEmpty;
  _showThumbnails = showThumbnails;
        Pool = pool;
        _fieldLabel = fieldLabel;
        _onPick = onPick;
        _report = report;

        _choiceRow = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        _choiceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _choiceRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 显示框的宽度：调用方给 0 时用默认**最小**宽度（历史调用点里那个 0 表示"自动"，
        // 而 Width = 0 会让整个选择器塌成 0 宽 —— 展开 / 收起都点不到）。
        // 0.5.1 起不再写死宽度，改成"至少这么宽 + 跟着卡片那一列拉伸"：
        // 加宽右栏之后同一列的取值就对齐了（左边标签固定宽、右边取值拉伸）。
        double boxWidth = displayWidth > 0 ? displayWidth : 120;

        // 窄格子：左右内距 3（原来 6）＝ 每格多出 6px 给文字。
        double horizontalPadding = compact ? 3 : 6;

        // 1.0.3（用户要求）：显示框与放大后的 ▼ **等高**（compact 24 → 34），字号 10 → 12。
        // ⚠️ 垂直内距必须是 0：EdTextBox 的模板把 Padding 算了**两次**（模板 Margin + TextBoxBase 自己那份），
        // 7 会把 34 高的框撑成 45.24（实测）。文字改由下面那层 _ellipsis 画，垂直居中 + 省略号。
        _display = new TextBox
        {
            Style = EditorChrome.Style("EdTextBox"),
            FontSize = compact ? CompactDisplayFontSize : RegularDisplayFontSize,
            Padding = new Thickness(horizontalPadding, 0, horizontalPadding, 0),
            MinWidth = boxWidth,
            MinHeight = compact ? CompactDisplayHeight : RegularDisplayHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.IBeam,             // 1.0.25：单击进输入态（不再是"点开菜单"的手型）
            Foreground = Brushes.Transparent,   // 文字由 _ellipsis 画
        };
        _display.GotKeyboardFocus += (_, _) =>
        {
            if (!_enabled || _settingText) return;
            BeginTypingMode();
        };
        _display.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // 1.0.25（用户要求）：**单击显示框只进输入态，不打开浮层**。
            // 浮层的入口只有三个：▼ 按钮、输入后停 0.5 秒、双击显示框。
            if (!_enabled) return;

            if (e.ClickCount >= 2)
            {
                // 双击 = 直接打开**全部**候选（与探针走同一条方法）。
                e.Handled = true;
                OpenAllCandidates();
                return;
            }

            // 已经在输入态：这一次点击交给 TextBox 自己（放光标 / 拖选），照样不展开。
            if (_typing) return;

            // 第一次单击：拿到键盘焦点、进入输入态、全选当前值（直接打字就能覆盖）。
            e.Handled = true;
            _display.Focus();
            BeginTypingMode();
            _display.SelectAll();
        };
        _display.PreviewKeyDown += OnDisplayPreviewKeyDown;
        _display.TextChanged += OnDisplayTextChanged;
        _display.LostKeyboardFocus += (_, _) =>
        {
            // 浮层还开着（用户正在点候选）不要抢着恢复显示；只有真的离开这一组控件才回显示模式。
            if (!_typing || _popup!.IsOpen) return;
            RestoreDisplayValue();
        };
        _display.IsReadOnly = false;
        _display.IsTabStop = true;
        _display.CaretBrush = EditorChrome.Brush("EdText", Brushes.White);

        // 1.0.10（用户要求）：**所有**选择器的显示文字都水平居中（不再只给「当前上场」那两组传开关）：
        // 空值与选中后的名字走同一条 Show() 路径，所以一起居中。
        _display.TextAlignment = TextAlignment.Center;
        _display.HorizontalContentAlignment = HorizontalAlignment.Center;

        // 1.0.2 / 1.0.3：文字统一由**叠在显示框上的 TextBlock** 画（垂直居中 + 省略号），
        // TextBox 只负责布局 / 边框 / 点击展开。1.0.3 起**所有**选择器都这样（不再只有「当前上场」那 4+1 个）。
        // `ellipsis` 参数保留只为兼容既有调用点 —— 现在省略号恒开。
        _ = ellipsis;

        _ellipsis = new TextBlock
        {
            FontSize = compact ? CompactDisplayFontSize : RegularDisplayFontSize,
            Margin = new Thickness(horizontalPadding + 1, 0, horizontalPadding + 1, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        var displayHost = new Grid();
        displayHost.Children.Add(_display);
        displayHost.Children.Add(_ellipsis);
        Grid.SetColumn(displayHost, 0);
        _choiceRow.Children.Add(displayHost);

        // 1.0.3（用户要求）：▼ 放大到 **200%**（宽 14→28、字号 8→16；常规 20→40 / 10→20），
        // 高度与显示框**等高**（MinHeight 同样是 34 / 40），两者是一套控件。
        _toggle = new Button
        {
            Content = "▼",
            FontSize = compact ? CompactToggleFontSize : RegularToggleFontSize,
            Padding = new Thickness(compact ? 4 : 8, 0, compact ? 4 : 8, 0),
            MinWidth = compact ? CompactToggleWidth : RegularToggleWidth,
            MinHeight = compact ? CompactDisplayHeight : RegularDisplayHeight,
            Margin = new Thickness(compact ? 2 : 3, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        if (EditorChrome.Style("EdBoButton") is { } style) _toggle.Style = style;
        _toggle.Click += (_, _) => OnTriggerClicked();
        Grid.SetColumn(_toggle, 1);
        _choiceRow.Children.Add(_toggle);

        _root.Children.Add(_choiceRow);

        // 「已不在游戏信息里」那句标记：显示框照样写原名（**不静默变成空白**），
        // 这里再明确标一句 —— 用户在控制台里删掉 / 改名之后，一眼就能看出这个槽要重选。
        _staleNote = EditorChrome.Dim("已不在游戏信息里", 11, wrap: false);
        _staleNote.Foreground = EditorChrome.Brush("EdWarn", Brushes.Goldenrod);
        _staleNote.Margin = new Thickness(0, 0, 0, 1);
        _staleNote.Visibility = Visibility.Collapsed;
        _root.Children.Add(_staleNote);

        // 用户 2026-10-21 要求：**搜索并入显示框**，浮层里不再有独立搜索框。
        // 停止输入 500ms 后按显示框内容过滤候选并自动展开。
        _typingDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _typingDebounce.Tick += (_, _) => OnTypingDebounceElapsed();

        _list = new StackPanel();

        _listScroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        var listFrame = new Border
        {
            Child = _listScroll,
            Background = EditorChrome.Brush("EdPanelBg", Brushes.Black),
            BorderBrush = EditorChrome.Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
        };

        _hint = EditorChrome.Dim(string.Empty, 10);

        var panelContent = new StackPanel();
        panelContent.Children.Add(listFrame);
        panelContent.Children.Add(_hint);

        _panel = new Border
        {
            Child = panelContent,
            Background = EditorChrome.Brush("EdPanelAlt", Brushes.DimGray),
            BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(4, 2, 4, 3),
            Margin = new Thickness(0, 1, 0, 2),
            MinWidth = PopupMinWidth,
        };

        // 1.0.3（用户要求）：候选区**独立弹出** —— 用 WPF Popup 挂在"显示框 + ▼"这一行下面，
        // 不再塞进 _root。这样打开浮层时卡片高度一个像素都不变，也不会挤动下面的内容。
        _popup = new Popup
        {
            Child = _panel,
            PlacementTarget = _choiceRow,
            Placement = PlacementMode.Custom,
            StaysOpen = false,          // 点浮层外面就关
            AllowsTransparency = true,  // 圆角 / Fade 需要它（否则 Popup 的窗口底色会把圆角画成直角）
            PopupAnimation = PopupAnimation.Fade,
        };
        _popup.CustomPopupPlacementCallback = PlacePopup;
        _popup.Closed += OnPopupClosed;

        // 卡片被移出视觉树（换半场重建 / 窗口关闭）时把浮层收掉：
        // Popup 是独立顶层窗口，不跟着卡片一起消失，留着会变成一个孤儿浮层。
        _root.Unloaded += (_, _) => Collapse();

        // 焦点在浮层 / 显示框里按 Esc 都收起（显示框自己那条 PreviewKeyDown 见 OnDisplayPreviewKeyDown）
        _panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            RestoreDisplayValue();
            Collapse();
            e.Handled = true;
        };
    }

    /// <summary>这个选择器的控件（塞进卡片里）。</summary>
    public FrameworkElement Root => _root;

    /// <summary>显示框的当前文字（自检 / 探针读它）。</summary>
    public string DisplayText => _display.Text;

    /// <summary>现在展开了没有（自检 / 探针读它）。<see cref="Popup.IsOpen"/> 是事实源 —— WPF 的 Closed 是异步的。</summary>
    public bool IsExpanded => _expanded && _popup.IsOpen;

    /// <summary>候选列表里现在画出来几行（过滤之后）。</summary>
    public int VisibleOptionCount => _list.Children.Count;

    /// <summary>显示框里当前的查询串（探针用；显示模式下为空）。</summary>
    public string SearchText => _query;


    /// <summary>这个选择器对应的池子（候选始终是这个池子的**当前**内容，见 <see cref="RefreshCandidates"/>）。</summary>
    public GamePool? Pool { get; }

    /// <summary>探针 / 自检用：这个选择器允不允许"空"（禁用槽 = true；正向选择 = false）。</summary>
    internal bool AllowEmptyForProbe => _allowEmpty;

    /// <summary>探针 / 自检用：候选行里画不画缩略图（分配卡 = false，见构造参数 showThumbnails）。</summary>
    internal bool ShowsThumbnailsForProbe => _showThumbnails;

    /// <summary>显示框里那个值现在**已经不在池子里**（被删掉 / 改名）—— 探针 / 自检读它。</summary>
    public bool IsValueStale => _staleNote.Visibility == Visibility.Visible;

    /// <summary>显示框的字号（1.0.3 起 compact 12 / 常规 15；角色分配那种 4 列窄格子也是 12）。</summary>
    public double DisplayFontSize
    {
        get => _display.FontSize;
        set
        {
            _display.FontSize = Math.Clamp(value, EditorChrome.Font("EdFontMicro", 10), EditorChrome.Font("EdFontDisplay", 16));
            _ellipsis.FontSize = Math.Clamp(value, EditorChrome.Font("EdFontMicro", 10), EditorChrome.Font("EdFontDisplay", 16));
        }
    }

    /// <summary>那句失效标记的文字（自检核对"不是静默变成未选"用）。</summary>
    public string StaleNoteText => _staleNote.Text;

    /// <summary>显示框的最小宽度（卡片按它算"横向排得下吗"）。</summary>
    public double PreferredWidth => _display.MinWidth;

    /// <summary>显示框的实际宽度（探针 / 自检用：算"2×2 时每个 ID 还剩多少像素"）。</summary>
    internal double DisplayActualWidth => _display.ActualWidth;

    /// <summary>
    /// 探针 / 自检用：叠在显示框上的那层文字（用户实际看到的字；截断只发生在渲染时，
    /// <see cref="DisplayText"/> 始终是模型里的完整值）。
    /// </summary>
    internal string RenderedTextForProbe => _ellipsis.Text;

    /// <summary>
    /// 探针 / 自检用：这段文字在显示框字号下**不被截断**时需要的宽度（DIP）。
    /// 用与 TextBlock 相同的字体 / 字号 / 字重做 FormattedText 测量 —— WPF 没有公开"到底有没有画省略号"。
    /// </summary>
    internal double RenderedTextNaturalWidthForProbe
    {
        get
        {
            if (_ellipsis.Text.Length == 0) return 0;

            var typeface = new Typeface(_ellipsis.FontFamily, _ellipsis.FontStyle,
                _ellipsis.FontWeight, _ellipsis.FontStretch);
            double pixelsPerDip = VisualTreeHelper.GetDpi(_ellipsis).PixelsPerDip;
            var formatted = new FormattedText(_ellipsis.Text, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, _ellipsis.FontSize, Brushes.White, pixelsPerDip);
            return formatted.WidthIncludingTrailingWhitespace;
        }
    }

    /// <summary>探针 / 自检用：文字层实际能用的宽度（= 显示框内宽减左右内距；ActualWidth 已扣掉 Margin）。</summary>
    internal double RenderedTextAvailableWidthForProbe => _ellipsis.ActualWidth;

    /// <summary>探针用：显示框的最小高度（求生 / 监管两侧"框一样大"的断言读它）。</summary>
    internal double DisplayMinHeightForProbe => _display.MinHeight;

    /// <summary>探针 / 自检用：显示框的实际高度（"与 ▼ 等高"的断言读它）。</summary>
    internal double DisplayActualHeightForProbe => _display.ActualHeight;

    /// <summary>探针 / 自检用：▼ 按钮的实际宽度（"放大到 200%"的断言读它）。</summary>
    internal double ToggleActualWidthForProbe => _toggle.ActualWidth;

    /// <summary>探针 / 自检用：▼ 按钮的实际高度（"与显示框等高"的断言读它）。</summary>
    internal double ToggleActualHeightForProbe => _toggle.ActualHeight;

    /// <summary>探针：显示框 DesiredSize 高（排查"框为什么比 MinHeight 高"用）。</summary>
    internal double DisplayDesiredHeightForProbe => _display.DesiredSize.Height;

    /// <summary>探针：▼ 按钮 DesiredSize 高。</summary>
    internal double ToggleDesiredHeightForProbe => _toggle.DesiredSize.Height;

    /// <summary>探针：显示框上下内距之和。</summary>
    internal double DisplayVerticalPaddingForProbe => _display.Padding.Top + _display.Padding.Bottom;

    /// <summary>探针：显示框那一行（显示框 + ▼）的实际高。</summary>
    internal double ChoiceRowHeightForProbe => _choiceRow.ActualHeight;

    /// <summary>探针 / 自检用：▼ 按钮的最小宽度（与 <see cref="CompactToggleWidth"/> 一致）。</summary>
    internal double ToggleMinWidthForProbe => _toggle.MinWidth;

    /// <summary>探针 / 自检用：▼ 的字号。</summary>
    internal double ToggleFontSizeForProbe => _toggle.FontSize;

    /// <summary>探针 / 自检用：候选浮层现在是不是开着（<see cref="Popup.IsOpen"/>）。</summary>
    internal bool IsPopupOpenForProbe => _popup.IsOpen;

    /// <summary>
    /// 探针 / 自检用：候选浮层**不挂在卡片视觉树里** —— `_panel` 是 Popup 的 Child、不在 `_root` 里
    /// （"独立弹出、不内联展开"的结构性断言）。
    /// </summary>
    internal bool PopupIsSeparateForProbe => ReferenceEquals(_popup.Child, _panel) && !_root.Children.Contains(_panel);

    /// <summary>探针 / 自检用：浮层里画出来的候选行数（= 列表的子项数，过滤之后）。</summary>
    internal int PopupItemCountForProbe => _list.Children.Count;

    /// <summary>探针 / 自检用：浮层的最小宽度（"≥ 点击器宽 ×2 / 放得下最长候选文本"的断言读它）。</summary>
    internal double PopupMinWidthForProbe => _panel.MinWidth;

    /// <summary>探针 / 自检用："查找"输入框确实在浮层里（不是还留在卡片里）。</summary>
    /// <summary>探针 / 自检用：浮层里**没有**独立搜索框（搜索已并入显示框）。</summary>
    internal bool PopupHasNoSeparateSearchBoxForProbe
        => !VisualDescendants(_panel).OfType<TextBox>().Any();

    /// <summary>探针 / 自检用：浮层这次是不是向上翻（只有下方放不下且上方更大才为 true）。</summary>
    internal bool PopupOpensUpwardsForProbe => _openUpwards;

    /// <summary>探针 / 自检用：点击器（显示框 + ▼）底边的屏幕 Y（设备像素，与 PopupScreenRect 同一坐标系）。</summary>
    internal double ChoiceRowBottomScreenForProbe
    {
        get
        {
            try { return _choiceRow.PointToScreen(new Point(0, _choiceRow.ActualHeight)).Y; }
            catch { return double.NaN; }
        }
    }

    /// <summary>探针 / 自检用：点击器（显示框 + ▼）顶边的屏幕 Y（与 PopupScreenRect 同一坐标系）。</summary>
    internal double ChoiceRowTopScreenForProbe
    {
        get
        {
            try { return _choiceRow.PointToScreen(new Point(0, 0)).Y; }
            catch { return double.NaN; }
        }
    }

    /// <summary>探针 / 自检用：浮层顶边的屏幕 Y（未打开时为 NaN）。</summary>
    internal double PopupTopScreenForProbe
    {
        get
        {
            Rect rect = PopupScreenRectForProbe();
            return rect.IsEmpty ? double.NaN : rect.Top;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var grandChild in VisualDescendants(child)) yield return grandChild;
        }
    }

    /// <summary>探针 / 自检用：浮层是不是"点外面就关"（<see cref="Popup.StaysOpen"/> 为 false）。</summary>
    internal bool PopupStaysOpenForProbe => _popup.StaysOpen;

    /// <summary>探针 / 自检用：浮层在屏幕上的矩形（真实截屏时用来把浮层包进取景框；没开就是空）。</summary>
    internal Rect PopupScreenRectForProbe()
    {
        if (!_popup.IsOpen || _panel.ActualWidth <= 0 || _panel.ActualHeight <= 0) return Rect.Empty;

        try
        {
            var a = _panel.PointToScreen(new Point(0, 0));
            var b = _panel.PointToScreen(new Point(_panel.ActualWidth, _panel.ActualHeight));
            return new Rect(a, b);
        }
        catch
        {
            return Rect.Empty;
        }
    }

    /// <summary>探针用：显示框里的文字对齐方式（1.0.10 起**所有**选择器都是居中）。</summary>
    internal TextAlignment DisplayTextAlignmentForProbe => _display.TextAlignment;

    /// <summary>探针用：显示框内容的水平对齐（与 TextAlignment 一起居中）。</summary>
    internal HorizontalAlignment DisplayHorizontalContentAlignmentForProbe => _display.HorizontalContentAlignment;

    /// <summary>探针用：省略号那一层的文字对齐方式（居中断言也看它）。</summary>
    internal TextAlignment? EllipsisTextAlignmentForProbe => _ellipsis?.TextAlignment;

    /// <summary>这一行说的是什么（"禁用地图" 这种；自检 / 日志用）。</summary>
    public string FieldLabel => _fieldLabel;

    /// <summary>探针 / 自检用：候选浮层的根（独立视觉树，扫描"全项目无悬停提示"时要一起扫）。</summary>
    internal FrameworkElement PopupRootForProbe => _panel;

    /// <summary>现在这一槽的候选（禁用槽含"空"项；另含不可选项。自检 / 探针用）。</summary>
    public IReadOnlyList<ScheduleSlotOption> Candidates => _options;

    /// <summary>探针 / 自检用：浮层里当前画出来的候选名字（过滤之后）。</summary>
    internal IReadOnlyList<string> VisibleOptionNamesForProbe
        => _filtered.Select(o => o.DisplayName).ToList();

    internal bool TypingForProbe => _typing;
    internal bool DebounceActiveForProbe => _typingDebounce.IsEnabled;
    internal string QueryForProbe => _query;
    internal bool DisplayFocusedForProbe => _display.IsKeyboardFocused;

    /// <summary>探针 / 自检用：模拟用户在显示框里打字（走 TextChanged + 0.5 秒防抖那条真实链路）。</summary>
    internal void TypeForProbe(string text)
    {
        // 不抢键盘焦点：离屏自检窗口拿不到焦点时 LostKeyboardFocus 会立刻把输入恢复成显示值。
        // 这里只走 TextChanged → 0.5 秒防抖这条与用户输入相同的链路。
        BeginTypingMode();
        _display.Text = text;
        _display.CaretIndex = _display.Text.Length;
    }

    /// <summary>
    /// 探针 / 自检用：模拟**用户把显示框里的字全部删掉**（走产品里同一条 <c>TextChanged</c> 链路，
    /// 不是 <see cref="Show"/> 那条程序清空）。返回删完之后显示框是不是空的。
    /// </summary>
    internal bool SimulateUserClearTextForProbe()
    {
        BeginTypingMode();
        _display.Text = string.Empty;
        _display.CaretIndex = 0;
        return _display.Text.Length == 0;
    }

    /// <summary>把这个选择器临时锁掉（锁定的卡片：变灰 + 收起来 + 不能再改）。</summary>
    public void SetLocked(bool locked)
    {
        _enabled = !locked;
        _display.IsEnabled = _enabled;
        _toggle.IsEnabled = _enabled;
        if (locked)
        {
            RestoreDisplayValue();
            Collapse();
        }
    }

    /// <summary>进入可输入状态：隐藏省略号文字层，让 TextBox 自己的文字与光标可见。</summary>
    private void BeginTypingMode()
    {
        if (_typing) return;
        _typing = true;
        _ellipsis.Visibility = Visibility.Collapsed;
        _display.Foreground = EditorChrome.Brush("EdText", Brushes.White);
    }

    /// <summary>回到显示模式：显示当前选中值（不再显示用户正在输入的查询）。</summary>
    private void RestoreDisplayValue()
    {
        _typingDebounce.Stop();
        _query = string.Empty;
        _typing = false;

        _settingText = true;
        try
        {
            // 1.0.25（用户要求）：没有选中值就**留空**（不再有「未选」/「未分配」占位）。
            _display.Text = _currentValue;
            _display.CaretIndex = _display.Text.Length;
        }
        finally
        {
            _settingText = false;
        }

        var textBrush = _currentValue.Length == 0
            ? EditorChrome.Brush("EdTextDim", Brushes.Gray)
            : EditorChrome.Brush("EdText", Brushes.White);
        _ellipsis.Text = _display.Text;
        _ellipsis.Foreground = textBrush;
        _ellipsis.Visibility = Visibility.Visible;
        _display.Foreground = Brushes.Transparent;
    }

    /// <summary>
    /// 显示框内容变化 = 用户正在输入。**不走 0.5 秒防抖**的即时动作只有两件：
    /// ① 候选里有「空」的选择器被**删空** → 视为选中「空」并写模型（见 <see cref="ApplyEmptyFromUserEdit"/>）；
    /// ② 没有「空」的选择器被删空 → 立刻恢复当前选中值（老行为）。
    /// 其余都等 <see cref="_typingDebounce"/> 到点后再过滤 / 展开。
    /// </summary>
    private void OnDisplayTextChanged(object? sender, TextChangedEventArgs e)
    {
        // **程序在写显示框**（Show / RestoreDisplayValue 都置了 _settingText）—— 不是用户编辑，直接忽略。
        // 这条判断同时是"用户手动删空"与"程序清空用于显示"的唯一分界线：
        // 走到下面的一定是用户真在框里改出来的文本，所以后面的"删空 = 空"不会在
        // 打开浮层 / 切换卡片 / 点「上一步」这些程序行为里误清空模型。
        if (_settingText) return;
        BeginTypingMode();

        if (_display.Text.Length == 0)
        {
            // 用户把显示框里的字**全部删掉**：候选里有「空」的选择器（禁用槽 + 求生角色分配卡）
            // 视为选中「空」→ 写模型把这一项置空（用户 2026-10-22 要求）。
            // 没有「空」的正向选择保持老行为：恢复当前选中值、收起浮层，不写模型。
            if (_allowEmpty && !_applyingEmpty)
            {
                ApplyEmptyFromUserEdit();
                return;
            }

            RestoreDisplayValue();
            Collapse();
            return;
        }

        _query = _display.Text;
        _typingDebounce.Stop();
        _typingDebounce.Start();
    }

    /// <summary>停止输入 0.5 秒：按显示框内容过滤候选，并自动展开浮层。</summary>
    private void OnTypingDebounceElapsed()
    {
        _typingDebounce.Stop();
        if (!_enabled || !_typing) return;

        _query = _display.Text;
        if (_query.Trim().Length == 0)
        {
            RestoreDisplayValue();
            Collapse();
            return;
        }

        ReloadCandidates();
        RebuildList();
        SizePopup();

        if (!_popup.IsOpen)
        {
            _expanded = true;
            _popup.IsOpen = true;
        }

        _listScroll.ScrollToTop();
        _display.Focus();
    }

    /// <summary>
    /// **用户把显示框里的字全部删掉 = 选中候选里的「空」**（用户 2026-10-22 要求）。
    ///
    /// <para>只在 <see cref="OnDisplayTextChanged"/> 的用户编辑分支里调用。程序清空显示框走的是
    /// <see cref="_settingText"/> 置位的 <see cref="Show"/> / <see cref="RestoreDisplayValue"/>，
    /// 根本进不到这里 —— 所以"打开浮层 / 切卡片 / 点上一步"都不会误把模型清空。</para>
    ///
    /// <para>Esc 也不走这里（<see cref="OnDisplayPreviewKeyDown"/> 先恢复显示值再收起），Esc 仍然只是取消。</para>
    /// </summary>
    private void ApplyEmptyFromUserEdit()
    {
        if (!_enabled)
        {
            // 锁定的卡片写不进模型（与 OnOptionClicked 同一条红线）：只把显示复位。
            RestoreDisplayValue();
            return;
        }

        _applyingEmpty = true;
        try
        {
            _typingDebounce.Stop();
            _query = string.Empty;
            _typing = false;
            _currentValue = string.Empty;

            // 显示框此刻已经是空的（就是用户删出来的）：只把叠层文字与光标状态复位成"没有选中值"。
            _ellipsis.Text = string.Empty;
            _ellipsis.Foreground = EditorChrome.Brush("EdTextDim", Brushes.Gray);
            _ellipsis.Visibility = Visibility.Visible;
            _display.Foreground = Brushes.Transparent;
            _staleNote.Visibility = Visibility.Collapsed;

            Collapse();

            // 写模型（"空" = 这个槽 / 这个角色不分配）。调用方 refresh 之后会走 Show(string.Empty)。
            _onPick(null);

            // 调用方万一没有重画（或模型写被拦），也统一回到"没有选中值"的显示模式。
            RestoreDisplayValue();
        }
        finally
        {
            _applyingEmpty = false;
        }
    }

    /// <summary>显示框上的键盘：Esc 恢复选中值并收起；回车选第一个可选项（上下导航沿用列表点击）。</summary>
    private void OnDisplayPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                RestoreDisplayValue();
                Collapse();
                e.Handled = true;
                break;

            case Key.Enter:
                ReloadCandidates();
                var first = Filter(_options, _display.Text).FirstOrDefault(o => o.Available);
                if (first != null)
                {
                    OnOptionClicked(first);
                    e.Handled = true;
                }
                else
                {
                    _hint.Text = _display.Text.Trim().Length == 0
                        ? "现在没有能选的项"
                        : $"没有能选的「{_display.Text.Trim()}」";
                }

                break;
        }
    }

    /// <summary>双击显示框（与 <see cref="SimulateDoubleClickForProbe"/>）走这一条：清掉查询串后打开**全部**候选。</summary>
    private void OpenAllCandidates()
    {
        RestoreDisplayValue();
        Expand();
    }

    /// <summary>展开候选列表（下拉浮层）。</summary>
    public void Expand()
    {
        if (!_enabled) return;

        // 展开这一刻再回池子取一次：编辑区刚加的条目立刻就能选，不用等界面重建
        ReloadCandidates();
        RebuildList();
        SizePopup();

        _suppressCloseRestore = false;
        _expanded = true;
        _popup.IsOpen = true;

        // 光标留在**显示框本身**（搜索已并入显示框）：用户点开就能直接打字，
        // 0.5 秒后浮层按输入过滤；不需要再先把焦点送进浮层里的搜索框。
        _display.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_popup.IsOpen) return;
            _display.Focus();
            _display.SelectAll();
        }));
    }

    /// <summary>收起候选列表（选中 / 点外面 / Esc 都走这里）。</summary>
    public void Collapse()
    {
        // 代码主动收起时在这里就把输入态复位，不能等 Popup.Closed 的异步回调 ——
        // 否则"关掉后马上又打字"会被迟到的 Closed 回调把新输入擦掉。
        bool wasOpen = _popup.IsOpen || _expanded;
        if (wasOpen) _suppressCloseRestore = true;
        if (_typing) RestoreDisplayValue();

        _suppressClosedNotice = true;
        try
        {
            if (_popup.IsOpen) _popup.IsOpen = false;
        }
        finally
        {
            _suppressClosedNotice = false;
        }

        _expanded = false;
        _hint.Text = string.Empty;
    }

    /// <summary>
    /// 浮层定位：**下方优先**（贴着显示框下沿 2px）；下方放不下（贴近窗口 / 屏幕底）就**翻到上方**。
    /// 交给 WPF 在两个候选里按"哪个完整放得下"挑 —— 不用 PlacementMode.Bottom 的"往上顶"（会盖住点击器本身）。
    /// </summary>
    private CustomPopupPlacement[] PlacePopup(Size popupSize, Size targetSize, Point offset)
    {
        // 往右会跑出主窗口时贴右沿（否则浮层会伸到窗口外的桌面上）
        double x = _alignRight ? targetSize.Width - popupSize.Width : 0;
        var below = new CustomPopupPlacement(new Point(x, targetSize.Height + 2), PopupPrimaryAxis.Horizontal);
        var above = new CustomPopupPlacement(new Point(x, -popupSize.Height - 2), PopupPrimaryAxis.Horizontal);
        return _openUpwards ? [above, below] : [below, above];
    }

    /// <summary>浮层被"点外面"关掉（<see cref="Popup.StaysOpen"/> = false）时同步状态。</summary>
    private void OnPopupClosed(object? sender, EventArgs e)
    {
        // 异步 Closed 可能晚于"收起之后又打开"：这次不是当前那一次关闭，别把新打开的浮层状态弄坏
        if (_popup.IsOpen) return;

        bool suppressRestore = _suppressCloseRestore;
        _suppressCloseRestore = false;
        bool wasOpen = _expanded;
        _expanded = false;
        _hint.Text = string.Empty;

        // 点外面之后，显示框回到"当前选中值"的显示模式；代码主动收起的那次不清新输入。
        if (_typing && !suppressRestore) RestoreDisplayValue();

        // 代码主动收起的（选中一项 / 锁定 / 换卡片）不算"点外面"；只有 WPF 自己关的才记时刻，
        // 免得同一次点击先关浮层、又把它弹回来。
        if (wasOpen && !_suppressClosedNotice) _autoClosedAt = DateTime.UtcNow;
    }

    /// <summary>点显示框 / ▼：没开就开；开着就收（刚被点外面关掉的那一下不要再弹回来）。</summary>
    private void OnTriggerClicked()
    {
        if (!_enabled) return;

        // IsOpen=false 而 _expanded=true = 刚被"点外面"关掉、Closed 还没派发到：这一下只复位，别又弹回来
        if (_popup.IsOpen || _expanded)
        {
            RestoreDisplayValue();
            Collapse();
            return;
        }

        if ((DateTime.UtcNow - _autoClosedAt).TotalMilliseconds < 300) return;
        Expand();
    }

    /// <summary>
    /// 浮层宽度：**至少是点击器（显示框 + ▼）实际宽度的 2 倍**，并且放得下最长的候选文本；
    /// 上限取工作区宽度（WPF 会自己翻转 / 平移，不让它跑出屏幕）。
    /// </summary>
    private void SizePopup()
    {
        double clickerWidth = _choiceRow.ActualWidth > 0
            ? _choiceRow.ActualWidth
            : _display.MinWidth + _toggle.MinWidth + 2;

        double longest = PopupMinWidth;
        foreach (var option in _options)
        {
            double name = option.DisplayName.Length * (CompactDisplayFontSize + 1.0);
            double note = option.Note.Length * 7.0;
            longest = Math.Max(longest, 28 + 8 + name + note + 24);
        }

        // 1.0.3：浮层**不许跑出主窗口** —— 宽度上限取"屏幕工作区"与"窗口客户端宽度"的较小值；
        // 高度按点击器上方 / 下方各剩多少决定翻上还是翻下，并据此收窄候选列表的可视高度。
        double windowWidth = 0;
        double targetLeft = double.NaN;
        double below = double.PositiveInfinity;
        double above = double.PositiveInfinity;

        if (Window.GetWindow(_choiceRow) is { } owner && owner.Content is FrameworkElement ownerRoot)
        {
            try
            {
                var targetTopLeft = _choiceRow.PointToScreen(new Point(0, 0));
                var targetBottomRight = _choiceRow.PointToScreen(new Point(_choiceRow.ActualWidth, _choiceRow.ActualHeight));
                var ownerTopLeft = ownerRoot.PointToScreen(new Point(0, 0));
                var ownerBottomRight = ownerRoot.PointToScreen(new Point(ownerRoot.ActualWidth, ownerRoot.ActualHeight));

                // PointToScreen 是设备像素、ActualWidth 是 DIP：先换算比例，再算窗口内剩余空间（DIP）
                double scale = Math.Max(0.5, (targetBottomRight.X - targetTopLeft.X) / Math.Max(1, _choiceRow.ActualWidth));
                windowWidth = ownerRoot.ActualWidth;
                targetLeft = (targetTopLeft.X - ownerTopLeft.X) / scale;
                below = (ownerBottomRight.Y - targetBottomRight.Y) / scale;
                above = (targetTopLeft.Y - ownerTopLeft.Y) / scale;
            }
            catch
            {
                // 窗口还没显示时 PointToScreen 会抛：退回只按屏幕工作区算
            }
        }

        // 浮层外壳（列表框 + 提示 + 内距）约 72；下方至少能放下 72 的列表才继续向下。
        // **默认向下**：只有下方连最小高度都放不下、且上方确实更大时才翻转 ——
        // 不再因为"上方空间更大"就优先向上（用户 2026-10-21 明确要求）。
        const double chromeHeight = 72;
        const double minimumListHeight = 72;
        bool belowFitsMinimum = !double.IsFinite(below) || below >= chromeHeight + minimumListHeight + 2;
        _openUpwards = !belowFitsMinimum
                       && double.IsFinite(above)
                       && above > below;
        double space = _openUpwards ? above : below;
        _listScroll.MaxHeight = double.IsFinite(space)
            ? Math.Clamp(space - chromeHeight, 72, 190)
            : 190;

        double maxWidth = SystemParameters.WorkArea.Width - 48;
        if (windowWidth > 0) maxWidth = Math.Min(maxWidth, windowWidth - 16);
        maxWidth = Math.Max(PopupMinWidth, maxWidth);

        _panel.MinWidth = Math.Clamp(Math.Max(clickerWidth * 2, longest), PopupMinWidth, maxWidth);
        _panel.MaxWidth = maxWidth;

        // 水平方向也不许跑出主窗口：往右放不下、但贴右沿放得下 → 贴右沿弹
        double targetRight = targetLeft + _choiceRow.ActualWidth;
        _alignRight = double.IsFinite(targetLeft)
                      && targetLeft + _panel.MinWidth > windowWidth - 4
                      && targetRight - _panel.MinWidth > 4;
    }

    /// <summary>探针 / 自检用：在显示框上真的发一次 Esc，返回浮层是否已收起、显示值是否已恢复。</summary>
    internal bool SimulateEscapeForProbe()
    {
        if (!_popup.IsOpen || PresentationSource.FromVisual(_display) is not { } source) return false;

        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        _display.RaiseEvent(args);
        return !_popup.IsOpen;
    }

    /// <summary>
    /// 探针 / 自检用：在显示框上真的发一次**单击**（走产品同一条 <c>PreviewMouseLeftButtonDown</c> 路），
    /// 返回之后显示框是不是拿到了键盘焦点（浮层应保持关闭，调用方自己断 <see cref="IsPopupOpenForProbe"/>）。
    /// </summary>
    internal bool SimulateClickForProbe()
    {
        if (PresentationSource.FromVisual(_display) is null) return false;

        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Source = _display,
        };

        _display.RaiseEvent(args);
        return _display.IsKeyboardFocused;
    }

    /// <summary>探针 / 自检用：真的点一次 **▼** 按钮（走产品同一条 Click 路），返回浮层是不是打开了。</summary>
    internal bool SimulateToggleClickForProbe()
    {
        _toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return _popup.IsOpen;
    }

    /// <summary>探针 / 自检用：走"双击显示框"那条分支（= 打开全部候选），返回浮层是不是打开了。</summary>
    internal bool SimulateDoubleClickForProbe()
    {
        OpenAllCandidates();
        return _popup.IsOpen;
    }

    /// <summary>
    /// 探针 / 自检用：模拟"点浮层外面" —— <see cref="Popup.StaysOpen"/> = false 的 Popup 在那一刻
    /// 就是把自己的 IsOpen 置 false（随后触发 Closed），这里走同一步，返回浮层与展开标志是否都已复位。
    /// </summary>
    internal bool SimulateOutsideDismissForProbe()
    {
        if (!_popup.IsOpen) return false;
        _popup.IsOpen = false;

        // WPF 的 Closed 事件是派发到 Dispatcher 上才跑的（异步），调用方要等一拍再读 IsExpanded。
        return !_popup.IsOpen;
    }

    /// <summary>截图 / 探针用：把候选列表滚到最后一行（看末尾的「空」用）。浮层没开时什么都不做。</summary>
    internal void ScrollPopupToBottomForProbe()
    {
        if (!_popup.IsOpen) return;

        try
        {
            _listScroll.ScrollToEnd();
            _listScroll.UpdateLayout();
        }
        catch
        {
            // 窗口还没显示 / 浮层刚关掉时会抛，忽略即可
        }
    }

    /// <summary>截图 / 探针用：让浮层立刻跑一遍布局（Popup 是独立视觉树，卡片的 UpdateLayout 带不到它）。</summary>
    internal void UpdatePopupLayoutForProbe()
    {
        if (!_popup.IsOpen) return;

        try
        {
            _panel.UpdateLayout();
        }
        catch
        {
            // 窗口还没显示时 UpdateLayout 会抛，忽略即可
        }
    }

    /// <summary>
    /// 把选择器画成"当前值是 <paramref name="value"/>"（空串 = 还没选 → 显示框**留空**）。
    /// **只改控件，不写模型**；候选不由调用方给 —— 每次都回池子里现取（见 <see cref="RefreshCandidates"/>）。
    /// </summary>
    public void Show(string? value)
    {
        _currentValue = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

        // 候选**不是**这一次调用传进来的快照：回池子里现取一遍（池子增删改名之后这里立刻跟上）
        ReloadCandidates();

        _typingDebounce.Stop();
        _query = string.Empty;
        _typing = false;

        _settingText = true;
        try
        {
            // 1.0.25（用户要求）：没有选中值就**留空**（不再有「未选」/「未分配」占位）。
            _display.Text = _currentValue;
            _display.CaretIndex = _display.Text.Length;
        }
        finally
        {
            _settingText = false;
        }

        var textBrush = _currentValue.Length == 0
            ? EditorChrome.Brush("EdTextDim", Brushes.Gray)
            : EditorChrome.Brush("EdText", Brushes.White);

        _ellipsis.Text = _display.Text;
        _ellipsis.Foreground = textBrush;
        _ellipsis.Visibility = Visibility.Visible;
        _display.Foreground = Brushes.Transparent;

        if (_expanded) RebuildList();
    }

    /// <summary>
    /// **池子变了之后重取一遍候选**（增 / 删 / 改名 / 换图都算）。
    ///
    /// <para>由 <see cref="SchedulePanel"/> 在它订阅的 <see cref="GamePools"/> 变更通知里统一调用
    /// （**一处订阅、一处刷新**，不是每个选择器各订一份，也就不会留下悬挂的订阅）；
    /// 展开下拉时也会自己再取一次（界面到手的就是最新的一份）。</para>
    ///
    /// <para>只重取候选、**不重画显示的值**：用户点过「上一步」清空的卡片该保持空着，
    /// 池子变化不该把模型里的旧值偷偷画回来。</para>
    /// </summary>
    public void RefreshCandidates()
    {
        ReloadCandidates();
        if (_expanded) RebuildList();
    }

    /// <summary>回池子取一遍候选，并按新候选重算"当前值还在不在池子里"。</summary>
    private void ReloadCandidates()
    {
        _options = ApplyEmptyPolicy(_optionsProvider() ?? [], _allowEmpty);
        PaintStale();
    }

    /// <summary>
    /// 把"空"按槽位规则过滤进 / 滤出候选 —— **唯一一处规则**（界面与自检共用）。
    /// <paramref name="allowEmpty"/> = <c>true</c> 时原样保留；<c>false</c> 时把
    /// <see cref="ScheduleSlotOption.IsNone"/> 全部去掉 —— 正向选择因此没有"空"可选，
    /// 而未选中时显示框**留空**（那是状态，不走候选）。
    /// </summary>
    internal static List<ScheduleSlotOption> ApplyEmptyPolicy(IEnumerable<ScheduleSlotOption> options, bool allowEmpty)
    {
        var list = options.ToList();
        return allowEmpty ? list : list.Where(o => !o.IsNone).ToList();
    }

    /// <summary>
    /// 画那句失效标记：当前值在候选里找不到（= 池子里已经没有这个名字了）时标出来。
    /// **显示框仍然写原名** —— 用户看得出来"我填过它"，也看得出来"它需要重选"。
    /// </summary>
    private void PaintStale()
    {
        bool stale = _currentValue.Length > 0
                     && !_options.Any(o => !o.IsNone && ScheduleSlotAvailability.SameName(o.DisplayName, _currentValue));

        _staleNote.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>按名字过滤（忽略大小写，去首尾空白）。**空查询 = 全部候选。**</summary>
    public static List<ScheduleSlotOption> Filter(IReadOnlyList<ScheduleSlotOption> options, string? query)
    {
        string text = (query ?? string.Empty).Trim();
        if (text.Length == 0) return options.ToList();

        return options
            .Where(o => o.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// 探针 / 自检用：只设置**查询串**并按它过滤（不改显示框 / 不写模型）。
    /// 界面上用户输入走显示框的 TextChanged + 0.5 秒防抖；这个入口留给"点列表里某一行"的测试。
    /// </summary>
    public List<ScheduleSlotOption> FilterBy(string query)
    {
        ReloadCandidates();
        _query = query ?? string.Empty;
        if (_expanded) RebuildList();
        return Filter(_options, query);
    }

    /// <summary>探针 / 自检用：走"点列表里第 <paramref name="index"/> 行"那条路（含不可选的拦法）。</summary>
    public bool ClickFilteredRow(string query, int index)
    {
        var filtered = FilterBy(query);
        if (index < 0 || index >= filtered.Count) return false;

        OnOptionClicked(filtered[index]);
        return true;
    }

    /// <summary>探针 / 自检用：把当前候选里第一个可选项选上。</summary>
    public ScheduleSlotOption? PickFirstAvailable()
    {
        ReloadCandidates();

        var option = _options.FirstOrDefault(o => o.Available);
        if (option != null) OnOptionClicked(option);
        return option;
    }

    // ================================================================ 内部

    private void RebuildList()
    {
        _list.Children.Clear();

        if (_options.Count == 0)
        {
            _hint.Text = $"{_fieldLabel}没有可选项：先去控制台的「游戏信息编辑」里加条目";
            return;
        }

        var filtered = Filter(_options, _query);
        _filtered = filtered;

        if (filtered.Count == 0)
        {
            _hint.Text = $"没有匹配「{_query.Trim()}」的{_fieldLabel}";
            return;
        }

        _hint.Text = $"{filtered.Count}/{_options.Count} 项；变暗的不能选，点一下看原因";

        foreach (var option in filtered) _list.Children.Add(BuildRow(option));
    }

    private FrameworkElement BuildRow(ScheduleSlotOption option)
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (_showThumbnails)
{
    var thumbnail = option.Thumbnail(28);
    thumbnail.Margin = new Thickness(0, 0, 8, 0);
    Grid.SetColumn(thumbnail, 0);
    line.Children.Add(thumbnail);
}

        var name = EditorChrome.Label(option.DisplayName, 13, 5);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(name, 1);
        line.Children.Add(name);

        var note = EditorChrome.Dim(option.Available ? string.Empty : option.Note, 11, wrap: false);
        note.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(note, 2);
        line.Children.Add(note);

        // 不可选的整行变暗（与既有选择器同一套观感）
        if (!option.Available) line.Opacity = 0.5;

        var row = new EditorListRow(line, _ => OnOptionClicked(option)) { Tag = option };
        return row.Root;
    }

    private void OnOptionClicked(ScheduleSlotOption option)
    {
        if (!_enabled)
        {
            // **锁定的卡片（点过「下一步」）真的写不进模型**：界面上这条路走不到（显示框与 ▼ 都禁用了、
            // 展开区也收起了），这里再兜一道 —— 免得留下"只有探针能走"的写入口。
            _hint.Text = $"{_fieldLabel}已经锁定：先点「上一步」回到这张卡片再改";
            return;
        }

        if (!option.Available)
        {
            // 拦掉时给可读提示，**不是静默失败**
            _hint.Text = string.IsNullOrWhiteSpace(option.Note)
                ? $"{option.DisplayName} 现在不能选"
                : $"{option.DisplayName} 不能选：{option.Note}";
            return;
        }

        // 选中项 → 显示框回到"显示模式"，随后由调用方的 Show() 写入完整选中名。
        RestoreDisplayValue();
        Collapse();
        _onPick(option.IsNone ? null : option.Item);
    }

    /// <summary>把一个数字写进查询串的辅助（探针用；界面不调它）。</summary>
    internal static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}

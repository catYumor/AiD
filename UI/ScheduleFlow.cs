using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 赛程卡里**一张"功能小卡片"**。
///
/// <para>参考图那批批注把它定义得很清楚："每个功能小卡片要解耦，每点击一次下一步则锁定当前步骤操作，
/// 点击上一步回到上一个卡片，同时清除当前卡片所有操作防止违规，锁定可以用变灰表现"。</para>
///
/// <para>所以每张卡片自己记住三件事：</para>
/// <list type="bullet">
///   <item><see cref="Loaded"/> —— 内容画出来了没有（内容在第一次显示时才建，省掉没看过的卡片）；</item>
///   <item><see cref="Locked"/> —— 点过「下一步」之后锁住：**已经画出来的控件变灰、不可再改**；</item>
///   <item><see cref="Cleared"/> —— 点过「上一步」之后把这张卡片的操作**从界面上**清掉
///         （<b>红线：绝不动模型里已经保存的数据</b>，见 docs/DEVELOPMENT.md §14 的 0.4.9）。</item>
/// </list>
///
/// <para>卡片只读构造时拿到的那份上下文（<see cref="ScheduleFlowContext.Record"/> = 当前半场），
/// 事件处理器都读"当前记录"，**不在闭包里捕获某个半场** —— 否则切走之后会把值写到错误的半场。</para>
/// </summary>
internal abstract class ScheduleCard
{
    private readonly Border _cardBorder;
    private readonly Grid _header;
    private readonly StackPanel _content = new();
    private readonly TextBlock _titleText;
    private readonly TextBlock _lockNote;
    private readonly Button _forward;
    private readonly TextBlock _nextHint;
    private readonly Button _back;

    protected ScheduleCard(ScheduleFlowContext context, int number, string title,
        string forwardText = "确认", double titleFontBoost = 0)
    {
        Context = context;
        Number = number;
        Title = title;
        _titleFontBoost = titleFontBoost;

        // 用户要求（本轮）：卡片标题**不带序号** —— 序号只用于内部推进（「第 N / M 张」那类进度文字
        // 在冻结区，不属于标题），标题这一行只留功能名（「地图选择」「禁用求生者 2 名」…）。
        var header = new Grid { MinHeight = HeaderMinHeight(TitleFontOf()) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _titleText = EditorChrome.Label(title, TitleFontOf(), 0);
        _titleText.FontWeight = FontWeights.SemiBold;
        _titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        _titleText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_titleText, 0);
        header.Children.Add(_titleText);

        _lockNote = EditorChrome.Dim("已锁定", 11, wrap: false);
        _lockNote.Visibility = Visibility.Collapsed;
        _lockNote.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_lockNote, 1);
        header.Children.Add(_lockNote);

        // 卡片本体（1.0.1 用户确认）：**标题行右上角嵌一个「上一步」**，内容从按钮下方开始、跨满两列。
        // 这样角按钮不会盖住标题 / 槽位网格（标题列是 star，放不下就省略号），
        // 而「确认」仍在卡片**外面**、卡片下沿之下（见下面 cardColumn）。
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _header = header;
        Grid.SetColumn(_header, 0);
        Grid.SetRow(_header, 0);
        body.Children.Add(_header);

        // 用户要求（本轮）：标题行与内容之间留一段**随字号走**的固定留白；
        // 内容整体排在标题行下面（Grid 两行，不会重叠）。
        _content.Margin = new Thickness(0, HeaderContentGap, 0, 0);
        Grid.SetColumn(_content, 0);
        Grid.SetColumnSpan(_content, 2);
        Grid.SetRow(_content, 1);
        body.Children.Add(_content);

        _cardBorder = new Border
        {
            Child = body,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            // 用户要求"每个功能卡牌的高度都调高一些，方便操作"：整张卡片有最小高度，
            // 内距也一起放大（下拉框、勾选块、按钮都跟着大一号，见各自的地方）。
            MinHeight = 118,
            Padding = new Thickness(10, HeaderTopPadding(TitleFontOf()), 10, 10),
        };

        // **按钮规则（1.0.1 用户确认）**：
        //   每张功能卡 = **卡片本体内部右上角一个「上一步」** + **卡片外面、下沿之下一个「确认」**；
        //   点「确认」= 锁定这张卡并前进到下一张；最后一张写「下一场」。
        //
        // 上一步：**卡片自己的角按钮**（父级是卡片本体），贴卡片内右上角、留正常内距；
        //   用户明确否掉了原来"卡片右侧另起一列"的做法。
        _back = new Button
        {
            Content = "上一步",
            FontSize = EditorChrome.Font("EdFontBody", 12),
            MinWidth = 52,
            MinHeight = 28,
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            // 标题字号 13 → 16 时标题行变高：按钮在行内**垂直居中**，跟着行高一起下移。
            VerticalAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
            IsEnabled = false,
        };

        // 1.0.10（用户要求）：「上一步」与卡片下方那颗「确认」用**同一套样式**（同一个 EdAccentButton）
        // —— 同样的底色 / 前景 / 边框 / 圆角 / 悬停 / 按下；置灰仍沿用模板里 IsEnabled=false 的 0.45 不透明度。
        if (EditorChrome.Style("AiDPrimaryButton") is { } backStyle) _back.Style = backStyle;
        _back.Click += (_, _) => Context.Back(this);

        Grid.SetColumn(_back, 1);
        Grid.SetRow(_back, 0);
        _back.Margin = new Thickness(8, 0, 0, 0);
        body.Children.Add(_back);

        // 确认：卡片**下方**、占满卡片宽度（Figma 的 1181×55 确认按钮）。
        _forward = new Button
        {
            Content = forwardText,
            FontSize = EditorChrome.Font("EdFontBody", 12),
            MinHeight = 28,
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(10, 5, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FocusVisualStyle = null,
            IsEnabled = false,
        };

        if (EditorChrome.Style("AiDPrimaryButton") is { } forwardStyle) _forward.Style = forwardStyle;
        _forward.Click += (_, _) => Context.Forward(this);

        // 1.0.70（用户要求）：**确认按钮上方一行小字**「下一步：xxx」——点确认后要去的那张卡。
        _nextHint = new TextBlock
        {
            FontSize = EditorChrome.Font("EdFontCaption", 11),
            Foreground = EditorChrome.Brush("EdTextDim", Brushes.Gray),
            Margin = new Thickness(2, 6, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };

        var cardColumn = new StackPanel();
        cardColumn.Children.Add(_cardBorder);
        cardColumn.Children.Add(_nextHint);
        cardColumn.Children.Add(_forward);

        // 卡片**自带最大宽度**（1.0.1 解耦）：宽度不再由赛程面板那一列决定 ——
        // 它跟着宿主的可用宽度走，不需要面板告诉它"你该多宽"。
        var root = new Grid
        {
            Margin = new Thickness(0, 0, 0, 10),
            MaxWidth = 1000,
        };
        root.Children.Add(cardColumn);

        Root = root;
    }

    /// <summary>一张卡片的根：**卡片本体（右上角自带「上一步」）+ 下方确认按钮**（一份实例，两处宿主共用）。</summary>
    public FrameworkElement Root { get; }

    /// <summary>探针 / 自检用：这张卡片**本体内部**右上角的「上一步」按钮（父级是卡片本体，不是外面一列）。</summary>
    internal Button BackButton => _back;

    /// <summary>探针 / 自检用：「上一步」真的嵌在卡片本体内部（父级 = 卡片本体的内容层，而不是卡片外面）。</summary>
    internal bool BackInsideCardForProbe => ReferenceEquals(_back.Parent, _cardBorder.Child);

    /// <summary>探针 / 自检用：这张卡片下方的「确认」按钮（最后一张是「下一场」）。</summary>
    internal Button ForwardButton => _forward;

    /// <summary>探针 / 自检用：确认按钮这一颗按钮的文字（「确认」/「下一场」）。</summary>
    internal string ConfirmButtonText => _forward.Content as string ?? string.Empty;

    /// <summary>探针 / 自检用：确认按钮上方的「下一步：xxx」小字。</summary>
    internal TextBlock NextHintForProbe => _nextHint;

    /// <summary>探针 / 自检用：当前提示文字（隐藏时为空串）。</summary>
    internal string NextHintTextForProbe
        => _nextHint.Visibility == Visibility.Visible ? _nextHint.Text : string.Empty;

    /// <summary>设置「下一步：xxx」提示；空串 = 隐藏这一行（1.0.70）。</summary>
    internal void SetNextHint(string? text)
    {
        string value = (text ?? string.Empty).Trim();
        _nextHint.Text = value;
        _nextHint.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>探针 / 自检用：卡片本体那个外框（断言"上一步在卡片内右上角、确认在卡片外下方"要用它量位置）。</summary>
    internal FrameworkElement CardBorderForProbe => _cardBorder;

    /// <summary>
    /// 这张卡片**脱离赛程面板**时的期望尺寸：用无限约束测一次自己的根（内容 + 标题 + 角按钮 + 下方确认），
    /// 然后作废这次测量让下一次真实布局按宿主宽度重算。
    ///
    /// <para>1.0.1 的"卡片与赛程信息面板解耦"：卡片的尺寸只由它自己的内容决定
    /// （内距 / 自带最大宽度 / 小组件的 star 列），**不读面板列宽**。</para>
    /// </summary>
    internal Size NaturalSize
    {
        get
        {
            Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = Root.DesiredSize;
            Root.InvalidateMeasure();

            // 期望宽度至少是这张卡片自己声明的"舒适宽度"（见 PreferredWidth）：
            // 星号列在无限约束下量出来的宽度会略小于真实排布所需（多列小组件时尤其明显），
            // 只按量出来的数会把窗口开小、右边那一格被切掉。
            return new Size(Math.Max(size.Width, PreferredWidth), size.Height);
        }
    }

    /// <summary>
    /// 这张卡片**自己声明的舒适宽度**（1.0.1 解耦）：不读赛程面板列宽。
    /// 默认 480（两三个小组件一行时的正常内距）；一行放 4 个的卡片（求生角色分配）覆盖成更大的值。
    /// </summary>
    internal virtual double PreferredWidth => 480;

    /// <summary>主窗口里卡片标题的字号（本轮用户确认：13 = {typography.body-strong} 的紧凑档）。</summary>
    internal static readonly double MainTitleFontSize = EditorChrome.Font("EdFontHeading", 13);

    /// <summary>标题行最小高度：13 → 28、16 → 32（28 高的「上一步」也压得住）。</summary>
    internal static double HeaderMinHeight(double fontSize) => Math.Max(28, Math.Round(fontSize * 1.5 + 8));

    /// <summary>卡片上内距：13 → 8、16 → 10（字号越大，标题离卡片上沿越远）。</summary>
    internal static double HeaderTopPadding(double fontSize) => Math.Max(8, Math.Round(fontSize * 0.6));

    /// <summary>标题行与内容之间的固定留白（内容整体从标题行下面开始）。</summary>
    internal static double HeaderContentGap => 6;

    /// <summary>这是第几张（1 起，**内部推进用**；标题里从本轮起不再显示序号）。</summary>
    public int Number { get; }

    /// <summary>卡片标题（"禁用求生者 2 名"这种，**不带序号**）。</summary>
    public string Title { get; }

    /// <summary>探针 / 自检用：标题那一行现在用的字号。</summary>
    internal double TitleFontSize => _titleText.FontSize;

    /// <summary>
    /// 这张卡自己的**标题字号加档**（默认 0 = 与全体字号一致）。只有「得分录入」卡用
    /// （<see cref="SettlementCard.TitleFontBoost"/>：用户反馈那张卡的字号太小）。
    /// </summary>
    private readonly double _titleFontBoost;

    /// <summary>这张卡的标题实际字号 = 主窗口字号 + 本卡加档。</summary>
    private double TitleFontOf()
        => _titleFontBoost <= 0 ? MainTitleFontSize : MainTitleFontSize + _titleFontBoost;

    /// <summary>探针 / 自检用：标题行的实际高度。</summary>
    internal double HeaderHeightForProbe => _header.ActualHeight;

    /// <summary>探针 / 自检用：标题行的最小高度（随字号自适应）。</summary>
    internal double HeaderMinHeightForProbe => _header.MinHeight;

    /// <summary>探针 / 自检用：卡片上内距。</summary>
    internal double CardTopPaddingForProbe => _cardBorder.Padding.Top;

    /// <summary>探针 / 自检用：标题行与内容之间的留白。</summary>
    internal double ContentGapForProbe => _content.Margin.Top;

    /// <summary>探针 / 自检用：标题行、标题文字、右上「上一步」、内容在**卡片坐标系**里的矩形。</summary>
    internal Rect HeaderRectForProbe => RectInCard(_header);

    internal Rect TitleRectForProbe => RectInCard(_titleText);

    internal Rect BackButtonRectForProbe => RectInCard(_back);

    internal Rect ContentRectForProbe => RectInCard(_content);

    private Rect RectInCard(FrameworkElement element)
    {
        try
        {
            Point point = element.TranslatePoint(new Point(0, 0), Root);
            return new Rect(point, element.RenderSize);
        }
        catch
        {
            return Rect.Empty;
        }
    }

    /// <summary>探针 / 自检用：标题那一行实际画出来的文字（断言"标题 == 功能名、没有 N. 前缀"）。</summary>
    internal string TitleTextForProbe => _titleText.Text;

    /// <summary>内容画出来了没有（内容在第一次显示时才建）。</summary>
    public bool Loaded { get; private set; }

    /// <summary>锁住了没有（点过下一步）。</summary>
    public bool Locked { get; private set; }

    /// <summary>被「上一步」清掉过没有（界面上空了，模型里还在）。</summary>
    public bool Cleared { get; private set; }

    /// <summary>卡片里的内容面板（派生类往里塞控件）。</summary>
    protected StackPanel Content => _content;

    /// <summary>卡片上下文（当前半场记录、规则、队伍……）。</summary>
    protected ScheduleFlowContext Context { get; }

    /// <summary>这一步有没有可操作的内容。</summary>
    public virtual bool HasWork => true;

    /// <summary>这一步是否已经填完（**只用来提示，不阻止前进**：用户可以留空稍后再填）。</summary>
    public virtual bool IsComplete => true;

    /// <summary>派生类读一遍模型，把控件画成当前值。</summary>
    protected virtual void OnLoad() { }

    /// <summary>
    /// 2.2.8 修复：卡片每次成为**当前卡片**（<see cref="ScheduleFlow.Show"/>）时调用一次 —— 默认什么都不做。
    /// 用于"卡片结构跟模型里的集合走"的卡片（例如求生角色分配卡：按本半场已选求生角色建小格）：
    /// 用户点「上一步」撤回一个选择、重新选另一个后，卡片虽然已经 Loaded 过（<see cref="ScheduleCard.Load"/> 不重画），
    /// 但集合已经变了，必须在重新显示时按模型同步，否则界面上还是旧集合。
    /// </summary>
    internal virtual void SyncWithModelOnShow() { }

    /// <summary>「上一步」把这张卡片的操作从**界面上**清掉（**绝不碰模型**）。</summary>
    protected virtual void OnClearVisuals() { }

    /// <summary>锁定 / 解锁这张卡片上的所有输入控件（**锁定用变灰表现**）。</summary>
    protected virtual void OnSetEnabled(bool enabled) { }

    /// <summary>
    /// **池子（游戏信息）变了之后重取候选**：只重取候选、不动显示的值
    /// （点过「上一步」清空的卡片该保持空着）。
    ///
    /// <para>由 <see cref="SchedulePanel"/> 在一处订阅 <see cref="GamePools"/> 的变更通知，
    /// 然后对每一张已经建出来的卡片调一次 —— 卡片不会被重建、锁定状态与已录入的值都不受影响。</para>
    /// </summary>
    internal virtual void RefreshCandidates() { }

    /// <summary>
    /// 内容第一次显示时才建（只画一次）。
    /// **已经画过的卡片再走一遍 <see cref="Show"/> 不会重画** —— 这是"上一步清空之后
    /// 不会立刻被模型里的旧值盖回来"的关键；要按模型重画请用 <see cref="Reload"/>。
    /// </summary>
    internal void Load()
    {
        if (Loaded) return;

        OnLoad();
        Loaded = true;
        Cleared = false;
        ApplyPaint();
    }

    /// <summary>
    /// 读一遍模型把这张卡片重画成"模型里的当前值"。
    /// **只在重新绑定半场（<c>BindEditor</c>）时用** —— 那时模型已经换成目标半场的值，
    /// 显示必须跟着换；而"点上一步"只清界面、不重画（否则会与模型不一致，
    /// 用户看到的是"明明清了又回来了"）。
    /// </summary>
    internal void RedrawFromModel()
    {
        if (!Loaded) return;

        Cleared = false;
        OnLoad();
        ApplyPaint();
    }

    /// <summary>锁定（点下一步）。</summary>
    internal void Lock()
    {
        Locked = true;
        ApplyPaint();
    }

    /// <summary>解锁（点上一步回到它）。</summary>
    internal void Unlock()
    {
        // 已经解锁的卡片再 Unlock 一次**什么都不做** —— 否则会把「已清空」这个标记抹掉
        //（Back() 里是先 Unlock 再 ClearVisuals，后面还会 Show() 一次；这里必须幂等）
        if (!Locked) return;

        Locked = false;
        Cleared = false;
        ApplyPaint();
    }

    /// <summary>把这张卡片的操作从界面上清掉（**只清控件**）。</summary>
    internal void ClearVisuals()
    {
        Cleared = true;
        OnClearVisuals();
        ApplyPaint();
    }

    /// <summary>
    /// 2.2.2（用户要求）：点「上一步」回到这张卡时，把**这张卡已录入的地图 / 角色禁用与选用**从模型里也清掉
    /// （界面由 <see cref="ClearVisuals"/> 清）。返回 true = 真的清了模型（外壳要重建全局禁用 / 通知 overlay）。
    /// 默认不碰模型 —— 只有「选择 / 禁用」两类卡覆盖（其它卡片的模型数据不属于"禁用和选用"）。
    /// </summary>
    internal virtual bool ClearModel() => false;

    /// <summary>用户在界面上真的改了这张卡片上的东西 → 取消"已清空"的标记（那三个字要跟着消掉）。</summary>
    internal void NoteEdited()
    {
        if (!Cleared) return;

        Cleared = false;
        ApplyPaint();
    }

    /// <summary>这对按钮现在能不能点（只有"当前卡片"的下一步能点）。</summary>
    internal void SetButtons(bool canBack, bool canForward)
    {
        _back.IsEnabled = canBack;
        _forward.IsEnabled = canForward && HasWork;
    }

    /// <summary>
    /// 这张卡片现在露不露出来。**可见的是"当前这张 + 它上面已经操作过的"**：
    /// 点过「下一步」的卡片继续留在视野里（锁定态、显示自己已录入的值），只有"**还没推进到**"的才收起（0.5.1 的可见性放宽）
    /// —— 用户要求"不必要同时展示多个"仍然成立，同时"已经操作过的卡片还是要看到的"。
    /// 卡片实例全都留着（一份实例，张数不随半场数增长）。
    /// </summary>
    internal void SetVisible(bool visible)
        => Root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>按"锁定 / 清空"刷外观：锁定的整张卡片变灰（用户明确要求的表现）。</summary>
    private void ApplyPaint()
    {
        _cardBorder.Opacity = Locked ? 0.5 : 1.0;
        _cardBorder.BorderBrush = EditorChrome.Brush("AiDHairline", Brushes.Gray);

        _lockNote.Text = Locked ? "已锁定" : (Cleared ? "已清空" : string.Empty);
        _lockNote.Visibility = Locked || Cleared ? Visibility.Visible : Visibility.Collapsed;

        OnSetEnabled(!Locked);
    }
}

/// <summary>
/// 卡片需要的一切：当前半场、规则、赛前信息、状态栏入口，以及"上一步 / 下一步"的推进。
///
/// <para>**推进只改界面状态**：锁卡片、滚到下一张、把当前卡片的控件清空 ——
/// 模型里已经保存的值一个都不动（0.4.9 定的红线）。</para>
/// </summary>
/// <summary>
/// **功能小卡片序列**：把规则推导出来的槽位按"相邻同类"分组成卡片，
/// 每张卡片右边一对 `上一步` / `下一步`，配上锁定 / 回退 / 自动滚动。
///
/// <para>分组规则：**相邻同类才合并**。地图的 `禁用地图` 与 `选择地图` 各自一张卡（1.0.2 用户要求），
/// 角色同理（`禁用求生者 2 名` / `选择求生者 4 名` 各自一张），
/// 最后再加 `求生角色分配` / `求生天赋选择` / `监管天赋` / `结算数据` 四张（分配卡排在 `选择监管角色` 之前）。**数量全部从规则读**。</para>
/// </summary>
internal static class ScheduleFlow
{
    /// <summary>
    /// 把槽位切成若干组 = 界面上的一张张"功能小卡片"（顺序 = 规则顺序）。**只按相邻同类合并**：
    /// <list type="number">
    ///   <item>1.0.2（用户要求）：**地图的禁用与选择拆成两张卡** —— `禁用地图` 一张、`选择地图` 一张，
    ///         ban 与 pick 不再混在同一张 `地图选择` 卡里；</item>
    ///   <item>角色同理：`禁用求生者` / `选择求生者` 各自独立成卡（相邻同类才合并，ban 与 pick 永远不同组）；</item>
    ///   <item>默认规则里 `禁用求生者 2 名 → 选择求生者 2 名 → 禁用求生者 …` 是交替的，
    ///         所以规则读出来几张卡片就是几张。</item>
    /// </list>
    /// </summary>
    public static List<List<ScheduleSlot>> Group(IReadOnlyList<ScheduleSlot> slots)
    {
        var groups = new List<List<ScheduleSlot>>();

        foreach (var slot in slots)
        {
            var last = groups.Count > 0 ? groups[^1] : null;
            bool same = last != null && last[0].Kind == slot.Kind;
            if (same) last!.Add(slot);
            else groups.Add([slot]);
        }

        return groups;
    }

    /// <summary>一张卡片标题上写的数量（从规则推出来，不写死）。</summary>
    public static string Title(string actionLabel, int count)
        => count > 1 ? $"{actionLabel} {count} 名" : actionLabel;

    /// <summary>把一组槽位的标题写成参考图那种说法（数量取自这一组里有几个槽）。</summary>
    public static string GroupTitle(IReadOnlyList<ScheduleSlot> group)
    {
        var kind = group[0].Kind;
        int count = group.Count;

        return kind switch
        {
            ScheduleSlotKind.MapBan => count > 1 ? $"禁用地图 {count} 张" : "禁用地图",
            ScheduleSlotKind.MapPick => "选择地图",
            ScheduleSlotKind.BanSur => Title("禁用求生者", count),
            ScheduleSlotKind.BanHun => Title("禁用监管者", count),
            ScheduleSlotKind.PickSur => Title("选择求生者", count),
            _ => Title("选择监管者", count),
        };
    }

    /// <summary>
    /// 造整个卡片序列。**每次重绑半场都重建**：卡片张数是规则的函数
    /// （与切过几个半场无关），所以"每个半场只有一份卡片序列"仍然成立。
    ///
    /// <para><b>重建的对象永远是 <see cref="ScheduleFlowContext.CardListRoot"/></b>（卡片序列自己的那块面板）。
    /// 这一点是 0.6.1 踩出来的：如果这里改成清空"它外面挂着的那个容器"，一次换半场就会把
    /// **装卡片的那个面板本身**从树上摘掉（外层容器被 Clear，子元素与父级关系断掉），
    /// 然后在原地另建一批卡片 —— 于是旧面板成了孤儿、卡片出现两份。所以卡片的增减，
    /// **永远只作用于卡片序列那块面板自身**。</para>
    ///
    /// <para><b>为什么先收集成一份局部列表再往宿主里挂</b>：<c>context.Cards</c> 是**活的**
    /// （赛程卡的钩子都会读它），往宿主里挂卡片会触发布局，布局又可能把界面上的变化请回来。
    /// 先把这一批卡片收进局部列表、再按它挂，整段就是幂等且不可被打断的（0.6.1 修的另一半）。</para>
    /// </summary>
    public static void Build(ScheduleFlowContext context, IReadOnlyList<ScheduleSlot> slots)
    {
        var host = context.CardListRoot;
        host.Children.Clear();
        context.Cards.Clear();
        context.CurrentIndex = 0;

        int number = 1;
        var built = new List<ScheduleCard>();
        bool assignmentPlaced = false;
        bool countdownPlaced = false;
        bool banSetupPlaced = false;

        // 「开场倒计时」卡插在哪：用户 1.0.99 要求放在**「禁用地图」之前**（第 1.0.96 版是放在
        // 「禁用求生者」之前，用户看过实机后改的）。自定义规则里没有禁用地图 → 退到「禁用求生者」前，
        // 两个都没有 → 放在序列最前面。
        bool hasMapBan = slots.Any(slot => slot.Kind == ScheduleSlotKind.MapBan);
        bool hasBanSur = slots.Any(slot => slot.Kind == ScheduleSlotKind.BanSur);
        var groups = Group(slots).ToList();
        // 2.3.1（用户）：分配卡改插在**最后一个 PickSur 组之后**（不再插在第一张 PickHun 前）。
        int lastPickSurGroup = groups.FindLastIndex(group => group[0].Kind == ScheduleSlotKind.PickSur);

        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var group = groups[groupIndex];
            bool countdownHere = group[0].Kind == ScheduleSlotKind.MapBan
                                 || (!hasMapBan && group[0].Kind == ScheduleSlotKind.BanSur)
                                 || (!hasMapBan && !hasBanSur
                                     && built.Count == 0 && slots.Count > 0);
            if (!countdownPlaced && countdownHere)
            {
                built.Add(new CountdownCard(context, number++));
                countdownPlaced = true;
            }

            // 2.3.1（用户要求）：每半场在第一次「禁用求生者」之前插入「本局BP设置」卡。
            bool firstBanGroup = group[0].Kind == ScheduleSlotKind.BanSur
                                 || group[0].Kind == ScheduleSlotKind.BanHun;
            if (!banSetupPlaced && firstBanGroup)
            {
                built.Add(new BanSetupCard(context, number++));
                banSetupPlaced = true;
            }

            ScheduleCard card = group[0].Kind is ScheduleSlotKind.MapPick or ScheduleSlotKind.MapBan
                ? new MapChoiceCard(context, number, group)
                : new ChoiceCard(context, number, group);

            built.Add(card);
            number++;

            // 2.3.1（用户）：**求生角色分配**卡插在最后一个「选择求生者」组之后。
            // 它会落在最后一名求生 pick 之后、后续的监管 pick / 天赋等之前。
            if (!assignmentPlaced && groupIndex == lastPickSurGroup)
            {
                built.Add(new AssignmentCard(context, number++, context.CharacterSlots));
                assignmentPlaced = true;
            }
        }

        // 规则里没有 PickSur（或没有可插入位置）时，分配卡照旧接在规则卡之后。
        if (!assignmentPlaced) built.Add(new AssignmentCard(context, number++, context.CharacterSlots));

        // 1.0.22（用户要求）：**监管天赋在「求生天赋选择」之后、独立一张**（不再并进「选择监管角色」卡）。
        built.Add(new TalentCard(context, number++, context.CharacterSlots));
        // 2.2.1（用户要求）：监管辅助特质并进「监管天赋」卡（天赋罗盘下方一个下拉），不再单独一张卡。
        built.Add(new HunterTalentCard(context, number++));
        built.Add(new SettlementCard(context, number));

        // 一次性交给 context（之后谁读 context.Cards 读到的都是这一批）
        context.Cards.AddRange(built);

        foreach (var card in built) host.Children.Add(card.Root);

    }
}

/// <summary>
/// 卡片需要的一切：当前半场、规则、赛前信息、状态栏入口，以及"上一步 / 下一步"的推进。
///
/// <para>**推进只改界面状态**：锁卡片、滚到下一张、把当前卡片的控件清空 ——
/// 模型里已经保存的值一个都不动（0.4.9 定的红线）。</para>
/// </summary>
internal sealed class ScheduleFlowContext
{
    public ScheduleFlowContext(MainWindow main, StackPanel cardListRoot, Action<string> report)
    {
        Main = main;
        CardListRoot = cardListRoot;
        Report = report;
    }

    public MainWindow Main { get; }

    /// <summary>
    /// **卡片序列自己的那块面板**（卡片根节点的直接宿主，挂在主窗口右栏的可滚动区里）。
    ///
    /// <para>它永远是 <see cref="Build"/> 增减卡片的唯一对象 —— 谁都不许改成"清空它外面那层容器"，
    /// 那样会把这块面板自己从树上摘掉（见 <see cref="ScheduleFlow.Build"/> 的说明）。</para>
    /// </summary>
    public StackPanel CardListRoot { get; }

    public Action<string> Report { get; }

    /// <summary>
    /// 结算卡改了数据（逃出人数 / 用时）之后的通知：赛程卡据此刷新冻结区的系列比分。
    /// **不重建卡片**，否则会丢掉用户当前的填写位置。
    /// </summary>
    public Action? SettlementChanged { get; set; }

    /// <summary>结算卡数据变了（由 <see cref="SettlementCard"/> 调用）。</summary>
    public void NotifySettlementChanged() => SettlementChanged?.Invoke();

    /// <summary>
    /// 槽位写入成功后的通知（1.0.61）：冻结区的「选图」按钮要**实时**跟着地图 BP 的填写进度变，
    /// 但卡片本身不重建（重建会丢锁定 / 清空状态）。
    /// </summary>
    public Action? DataChanged { get; set; }

    /// <summary>
    /// 小分不在五种组合里时，点「确认」/「下一场」的二次确认：返回 true 才继续推进。
    /// 由赛程卡接上主窗口的 MessageBox；自检可以换成只记账的委托。
    /// </summary>
    public Func<string, bool>? ConfirmAdvance { get; set; }

    /// <summary>本次要画的卡片（顺序 = 步骤顺序）。</summary>
    public List<ScheduleCard> Cards { get; } = new();

    /// <summary>当前绑定的半场记录（**界面状态，不是数据副本**）。</summary>
    public MatchHalfRecord Record { get; internal set; } = null!;

    /// <summary>这一半场是第几局、哪个半场。</summary>
    public int BoNumber { get; internal set; } = 1;
    public MatchHalf Half { get; internal set; } = MatchHalf.Upper;

    /// <summary>角色槽（给"角色分配"卡片用）。</summary>
    public List<ScheduleSlot> CharacterSlots { get; internal set; } = new();

    /// <summary>当前这一步（0 起）。</summary>
    public int CurrentIndex { get; internal set; }

    /// <summary>
    /// 2.3.2（用户：录入完成后只标记就绪、由导播手动切入）：
    /// 产品正常运行时 = true，卡片「确认」只保存/标就绪，不锁定、不前进、不自动进下一半场；
    /// 自动化自检为 false，保留历史推进语义。
    /// </summary>
    public bool ManualReadyMode { get; set; }

    /// <summary>滚动到某张卡片（点「下一步」之后自动向下滚动）。</summary>
    public Action<ScheduleCard>? ScrollTo { get; set; }

    /// <summary>
    /// **在本半场的最后一张卡片上点「下一步」时调它**：由赛程卡把它推进到下一个半场
    /// （返回 true = 真的进了下一个半场，卡片序列已经重建；false = 已经是本届最后一个半场）。
    /// 界面上没有"选择局 / 选半场"选择器，半场就靠这一条自然往下走。
    /// </summary>
    public Func<bool>? AdvanceHalf { get; set; }

    /// <summary>
    /// 半场的「得分录入」卡确认之后触发（2.1.3，用户要求）。
    /// 外壳拿它做「流与控件控制」自动跳「等待」；**不管后面是进下一张还是进下半场，都算录入完成**。
    /// </summary>
    public Action? HalfSettled { get; set; }

    /// <summary>当前是第几张 / 一共几张（只读进度提示，由赛程卡写进冻结区）。</summary>
    public Action<int, int>? ProgressChanged { get; set; }

    /// <summary>
    /// 按钮可用性 / 当前位置变了（推进、回退、重建都会走到）。由 <see cref="RefreshButtons"/> 触发，
    /// 是**驱动的出口**：按钮状态不需要谁去逐个同步。
    /// </summary>
    public event EventHandler? StateChanged;

    public MatchRuleSet Rules => Main.Project.Rules;
    public GamePools Pools => Main.Project.Pools;
    public PreMatchInfo PreMatch => Main.Project.PreMatch;
    public MatchSchedule Schedule => Main.Project.Schedule;

    /// <summary>这个槽位用哪个池子。</summary>
    public GamePool? PoolFor(ScheduleSlot slot) => slot.IsMap
        ? Pools.Maps
        : slot.CharacterCamp == PlayerCamp.Hun
            ? Pools.Hunters
            : Pools.Survivors;

    /// <summary>
    /// 一个槽位现在的候选：能选 / 不能选与原因**全在 <see cref="ScheduleSlotAvailability"/> 里**
    /// （界面与自检共用同一份判定）。
    /// </summary>
    public List<ScheduleSlotOption> BuildOptions(ScheduleSlot slot)
    {
        var pool = PoolFor(slot);
        return pool == null
            ? []
            : ScheduleSlotAvailability.Build(Schedule, Rules, Record, slot, pool.Items);
    }

    /// <summary>
    /// 往一个槽位里写值：**先按互斥规则判，拦掉时给可读原因**，能选才写进模型；
    /// 写完之后刷新界面（<paramref name="refresh"/>）并把结论写状态栏。**不抛异常。**
    /// </summary>
    public void PickIntoSlot(ScheduleSlot slot, GamePoolItem? item, Action refresh)
    {
        if (item != null && !ScheduleSlotAvailability.IsAvailable(Schedule, Rules, Record, slot, item, out string why))
        {
            Report($"{slot.RowLabel}：{item.Name} 不能选 —— {why}");
            refresh();
            return;
        }

        if (!ScheduleSlotStore.Write(Schedule, Record, slot, item, out string error))
        {
            if (error.Length > 0) Report(error);
            refresh();
            return;
        }

        string written = ScheduleSlotStore.Read(Record, slot);
        Report(string.IsNullOrWhiteSpace(written)
            ? $"{Record.Title} 的{slot.RowLabel}已置空"
            : $"{Record.Title} 的{slot.RowLabel} = {written}");

        // 用户真的改了这张卡片 → 取消"已清空"标记（界面上那三个字要跟着消掉）
        Cards.ElementAtOrDefault(CurrentIndex)?.NoteEdited();

        refresh();
        DataChanged?.Invoke();
    }

    /// <summary>
    /// 静默把某个槽写成 <paramref name="item"/>（null = 清空）—— 不报状态栏、不做互斥判定以外的校验。
    /// 2.2.2：「上一步清模型」与自检探针共用；返回 true = 这次真的改动了模型。
    /// </summary>
    internal bool PickIntoSlotReturns(ScheduleSlot slot, GamePoolItem? item)
    {
        string before = ScheduleSlotStore.Read(Record, slot);
        if (!ScheduleSlotStore.Write(Schedule, Record, slot, item, out _)) return false;
        string after = ScheduleSlotStore.Read(Record, slot);
        return !string.Equals(before, after, StringComparison.Ordinal);
    }

    /// <summary>
    /// 打某个阵营的那支队伍（分不出来时 null）。
    /// 用于"角色分配 / 天赋"卡片取**上场选手名单**（<see cref="PreMatchTeam"/>）。
    /// </summary>
    public PreMatchTeam? TeamFor(PlayerCamp camp) => camp == PlayerCamp.Sur
        ? (Record.Home.Camp == PlayerCamp.Sur ? PreMatch.Team1 : PreMatch.Team2)
        : (Record.Home.Camp == PlayerCamp.Hun ? PreMatch.Team1 : PreMatch.Team2);

    /// <summary>
    /// 打某个阵营的队伍在**本半场**里上场的那几名选手：求生侧 = 半场记录「当前上场」选的
    /// 4 名求生者（按位置顺序），监管侧 = 选的 1 名监管者。
    ///
    /// <para>1.0.0 第二段起名单来自 <see cref="MatchHalfRecord.OnFieldRoster"/>（**半场记录里的稳定 ID**），
    /// 不再从赛前名单的上场序号推、也不要求规则里恰好有几个选择步骤：没选满时返回已选的那几名，
    /// 一个都没选时返回空列表 —— 卡片的可读提示由 <see cref="ScheduleCards"/> / 赛程信息区自己给。</para>
    /// </summary>
    public List<PreMatchPlayer> RosterFor(PlayerCamp camp)
        => Record.OnFieldRoster(PreMatch, camp);

    /// <summary>打某个阵营的队伍在本半场里选中的角色名（按退出顺序，取自 ban/pick 记录）。</summary>
    public List<string> PickedCharacters(PlayerCamp camp)
    {
        var side = camp == PlayerCamp.Sur
            ? (Record.Home.Camp == PlayerCamp.Sur ? Record.Home : Record.Away)
            : (Record.Home.Camp == PlayerCamp.Hun ? Record.Home : Record.Away);

        return side.Picks
            .Where(p => p.Camp == camp && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => p.Name.Trim())
            .ToList();
    }

    // 1.0.22（用户要求）：「求生角色分配」默认**不自动分配**。
    // 原来这里会在选完角色后，把剩余上场选手自动补到还没分配的角色上（AutoAssignUnassigned）；
    // 现在这条路已删除 —— 角色只能由用户在「求生角色分配」卡里手动选。监管的角色↔选手 1:1
    // 归属仍由 MatchHalfRecord.SyncHunterAssignment 在半场绑定时维护（不涉及求生的 4 个格）。

    // ---------------------------------------------------------------- 推进

    /// <summary>「确认」/「下一场」：锁住当前卡片（**它留在视野里、变灰、标「已锁定」**），进入（并自动滚到）下一张。</summary>
    internal void Forward(ScheduleCard card)
    {
        if (!ReferenceEquals(card, Cards.ElementAtOrDefault(CurrentIndex))) return;
        if (!card.Loaded) return;

        if (ManualReadyMode)
        {
            // 数据写入本来就已实时发生；这里只做一次性确认，不锁卡、不换卡、不换半场。
            if (card is AssignmentCard && Record.IsSurvivorAssignmentComplete)
                Record.ConfirmSurvivorAssignment();
            if (card is SettlementCard) HalfSettled?.Invoke();
            Report($"{Record.Title}：「{card.Title}」数据已保存；等待导播手动切入下一状态");
            return;
        }

        // 得分录入的得分不是五种合法组合之一（用户手填了两个数字）→ 点「下一场」先二次确认。
        if (card is SettlementCard settlement && settlement.TryGetIllegalScore(out string scoreIssue))
        {
            if (ConfirmAdvance == null || !ConfirmAdvance($"{scoreIssue}，仍要继续吗"))
            {
                Report($"{Record.Title}：小分不合规，已经取消推进；改好两个数字后再点下一场");
                return;
            }

            Report($"{Record.Title}：小分不合规，已按二次确认继续");
        }

        // 1.0.45（用户要求）：在「求生角色分配」卡点确认 = "分配完成确认"这一步。
        // 这里只递增模型里的确认版本号（会持久化）；overlay 渲染器看到版本号变化后，
        // 比较"确认前的显示顺序"与"确认后的显示顺序"，不一致才播一次交叉淡化。
        if (card is AssignmentCard && Record.IsSurvivorAssignmentComplete)
        {
            Record.ConfirmSurvivorAssignment();
            Report($"{Record.Title}：求生角色分配已确认，overlay 的求生 pick 改为按上场选手的位置显示");
        }

        card.Lock();

        // 2.1.3（用户要求）：半场最后一张 = 得分录入；它一确认就算本半场录入完成 → 通知外壳。
        // 放在 Lock 之后、分支之前，这样"进下半场"和"本届最后一场"两条路都会走到。
        if (card is SettlementCard) HalfSettled?.Invoke();

        if (!card.IsComplete)
            Report($"{Record.Title} 的「{card.Title}」还没填完，已经锁定；点上一步可以回去改");

        if (CurrentIndex >= Cards.Count - 1)
        {
            // 本半场的最后一张卡片：**自动进入下一个半场的第一张**（进下半场时按既有规则自动换边）。
            // 这一步会重建整个卡片序列，所以返回之前不要再碰 card / Cards。
            if (AdvanceHalf?.Invoke() == true) return;

            Report($"{Record.Title}：已经是本届最后一个半场的最后一张卡片（{card.Title}）");
            RefreshButtons();
            return;
        }

        CurrentIndex++;
        Show(CurrentIndex, scroll: true);
    }

    /// <summary>
    /// 「上一步」：**把当前卡片的操作从界面上清掉**（模型里的值一个字都不动），
    /// 回到上一张并解锁它。
    ///
    /// <para>回到的那张变成**当前卡片**（可编辑、不灰、<c>Unlock</c> 之后「已锁定」也跟着消掉，
    /// 界面上改标「已清空」），而**它后面的卡片重新收起** —— 也就是回到"未推进"的状态
    /// （<see cref="Show"/> 的 <c>i &lt;= CurrentIndex</c> 规则）。</para>
    /// </summary>
    internal void Back(ScheduleCard card)
    {
        if (!ReferenceEquals(card, Cards.ElementAtOrDefault(CurrentIndex))) return;
        if (CurrentIndex == 0 || !card.Loaded) return;

        // 2.2.6（用户要求）：**「上一步」= 删掉"当前这张卡"已录入的内容（界面 + 赛程数据），再回到上一张**。
        // 之前是"回到上一张、清掉回到的那张"；用户反馈"看着有角色/地图 BP 却删不掉"——他们按的是当前这张，
        // 所以改成先清当前卡再后退。回到的那一张**保留数据、界面照常显示模型值**（方便查看 / 继续改）。
        card.Lock();
        bool clearedModel = card.ClearModel();
        card.ClearVisuals();

        CurrentIndex--;
        var target = Cards[CurrentIndex];
        target.Load();
        target.Unlock();

        if (clearedModel)
        {
            // 清掉 ban/pick 会影响全局禁用与 overlay：立刻按新数据重建一次。
            Schedule.RebuildGlobalBans(Rules, Pools);
            DataChanged?.Invoke();
        }

        Show(CurrentIndex, scroll: true);
        Report(clearedModel
            ? $"{Record.Title}：「{card.Title}」上已录入的内容已经在界面和赛程数据里一起清空（已回到「{target.Title}」）$"
            : $"{Record.Title}：已回到「{target.Title}」（上一张「{card.Title}」没有可清空的录入）$");
    }
    /// <summary>
    /// 跳到第 <paramref name="index"/> 张卡片（0 起；加载它、解锁它、滚动过去）。
    ///
    /// <para><b>可见性规则（0.5.1 放宽，本方法负责）</b>：<c>i &lt;= CurrentIndex</c> 的卡片**全部留在视野里**
    /// —— 点过「下一步」的那几张以**锁定态**继续显示（变灰 + 「已锁定」+ 不可再改，值就是它们录入时的值，
    /// 因为 <see cref="ScheduleCard.Load"/> 不重画）；只有"**还没推进到**"的卡片
    /// （<c>i &gt; CurrentIndex</c>）才 <c>Collapsed</c>。用户之前要的"不必要同时展示多个"仍然成立，
    /// 只是已经操作过的那些要留着 —— 也就是 <c>GAME.png</c> 批注那句"可以通过滚轮向上滚动查看已录入数据，
    /// 点击下一步自动向下滚动"。</para>
    /// </summary>
    internal void Show(int index, bool scroll)
    {
        CurrentIndex = Math.Clamp(index, 0, Math.Max(0, Cards.Count - 1));

        // **已操作过的留着、没推进到的收起**：当前这张与它上面点过「下一步」的都在视野里，
        // 下面的仍然隐藏（"上一步"退回去时，目标卡片后面的会重新变回"未推进"= 收起）。
        // 同时只"首次画出来" + 按位置锁定 / 解锁：**不重画**（见 ScheduleCard.Load 的说明）
        for (int i = 0; i < Cards.Count; i++)
        {
            var card = Cards[i];
            card.SetVisible(i <= CurrentIndex);

            if (i > CurrentIndex) continue;

            card.Load();
            if (i == CurrentIndex) card.SyncWithModelOnShow();
            if (i < CurrentIndex) card.Lock();
            else card.Unlock();

            // 1.0.70：只有**当前卡片**显示「下一步：下一张卡片的标题」；最后一张提示完成本半场。
            if (i == CurrentIndex)
            {
                string nextTitle = i + 1 < Cards.Count ? Cards[i + 1].Title : "完成本半场";
                card.SetNextHint("下一步：" + nextTitle);
            }
            else
            {
                card.SetNextHint(null);
            }
        }

        RefreshButtons();
        ProgressChanged?.Invoke(CurrentIndex, Cards.Count);

        if (scroll) ScrollTo?.Invoke(Cards[CurrentIndex]);
    }

    /// <summary>
    /// 按钮的可用性：只有"当前卡片"能点下一步；第一张没有上一步。
    /// **同时是"位置/状态变了"的唯一出口**（<see cref="StateChanged"/>）——
    /// 订阅者不需要谁去逐个同步按钮。
    /// </summary>
    internal void RefreshButtons()
    {
        for (int i = 0; i < Cards.Count; i++) Cards[i].SetButtons(i > 0, i == CurrentIndex);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>探针 / 自检用：当前卡片的标题。</summary>
    internal string CurrentTitle => Cards.ElementAtOrDefault(CurrentIndex)?.Title ?? string.Empty;

    /// <summary>
    /// 2.2.8 自检探针（用户报的 bug）：先让「求生角色分配」卡按旧选择画一次，再回到前面的「选择求生角色」卡
    /// 换一个可用角色，重新显示分配卡 —— 返回新角色是否出现在小格里 + 旧角色是否消失。
    /// </summary>
    internal string AssignmentRefreshProbe()
    {
        int assignmentIndex = -1;
        for (int i = 0; i < Cards.Count; i++)
        {
            if (Cards[i] is not AssignmentCard) continue;
            assignmentIndex = i;
            break;
        }

        if (assignmentIndex < 0) return "没有分配卡";

        var assignment = (AssignmentCard)Cards[assignmentIndex];
        int choiceIndex = -1;
        ScheduleSlot? choiceSlot = null;
        for (int i = assignmentIndex - 1; i >= 0 && choiceSlot == null; i--)
        {
            if (Cards[i] is not ChoiceCard choice) continue;
            choiceSlot = choice.SlotsForProbe.FirstOrDefault(slot =>
                !slot.IsBan && !slot.IsMap && slot.CharacterCamp == PlayerCamp.Sur);
            if (choiceSlot != null) choiceIndex = i;
        }

        if (choiceSlot == null || choiceIndex < 0) return "分配卡之前没有求生角色选择卡";

        // ① 先让分配卡按当前模型画一次（旧角色集合）
        Show(assignmentIndex, false);
        var before = Enumerable.Range(0, assignment.CharacterCountForProbe)
            .Select(assignment.CharacterAt)
            .ToList();

        // ② 回到选择卡，换一个可用角色（模拟「上一步撤回后重新选择」）
        Show(choiceIndex, false);
        Cards[choiceIndex].Load();
        Cards[choiceIndex].Unlock();
        string original = ScheduleSlotStore.Read(Record, choiceSlot);
        ScheduleSlotOption? option = BuildOptions(choiceSlot)
            .FirstOrDefault(candidate => candidate.Available && candidate.Item != null
                                         && !MatchHalfRecord.SameId(candidate.Item.Name, original));
        if (option?.Item == null)
        {
            Show(assignmentIndex, false);
            return "找不到可替换的求生角色";
        }

        PickIntoSlotReturns(choiceSlot, option.Item);

        // ③ 重新显示分配卡：新角色应该出现
        Show(assignmentIndex, false);
        var after = Enumerable.Range(0, assignment.CharacterCountForProbe)
            .Select(assignment.CharacterAt)
            .ToList();
        bool appears = after.Any(name => MatchHalfRecord.SameId(name, option.Item.Name));
        bool oldGone = string.IsNullOrWhiteSpace(original)
                       || !after.Any(name => MatchHalfRecord.SameId(name, original));

        // ④ 收回原来的值，保持自检现场
        Show(choiceIndex, false);
        Cards[choiceIndex].Load();
        Cards[choiceIndex].Unlock();
        PickIntoSlotReturns(choiceSlot,
            string.IsNullOrWhiteSpace(original) ? null : PoolFor(choiceSlot)?.FindByName(original));
        Show(assignmentIndex, false);

        return $"旧 [{string.Join(",", before)}] → 新 [{string.Join(",", after)}] · " +
               $"新角色出现={appears} · 旧角色不在={oldGone}";
    }

    /// <summary>
    /// 自检探针（2.2.2）：验证「上一步」是否把上一张卡的**模型数据**也清掉 ——
    /// 找一张「选择/禁用」卡，往第一个槽写一个可用值 → 前进 → 点上一步 → 读回该槽。
    /// 返回一句话结果（供断言包含「（空）」）。
    /// </summary>
    internal string BackClearsModelProbe()
    {
        static IReadOnlyList<ScheduleSlot> SlotsOf(ScheduleCard card) => card switch
        {
            ChoiceCard choice => choice.SlotsForProbe,
            MapChoiceCard map => map.SlotsForProbe,
            _ => Array.Empty<ScheduleSlot>(),
        };

        void Restore(ScheduleSlot slot, string value)
        {
            GamePoolItem? item = string.IsNullOrWhiteSpace(value) ? null : PoolFor(slot)?.FindByName(value);
            PickIntoSlotReturns(slot, item);
        }

        for (int index = 0; index + 1 < Cards.Count; index++)
        {
            ScheduleCard first = Cards[index];
            ScheduleCard second = Cards[index + 1];
            IReadOnlyList<ScheduleSlot> firstSlots = SlotsOf(first);
            IReadOnlyList<ScheduleSlot> secondSlots = SlotsOf(second);
            if (firstSlots.Count == 0 || secondSlots.Count == 0) continue;

            Show(index, false);
            first.Load();
            first.Unlock();

            ScheduleSlot firstSlot = firstSlots[0];
            ScheduleSlot secondSlot = secondSlots[0];
            ScheduleSlotOption? firstOption = BuildOptions(firstSlot)
                .FirstOrDefault(candidate => candidate.Available && candidate.Item != null);
            ScheduleSlotOption? secondOption = BuildOptions(secondSlot)
                .FirstOrDefault(candidate => candidate.Available && candidate.Item != null);
            if (firstOption?.Item == null || secondOption?.Item == null) continue;

            string firstOriginal = ScheduleSlotStore.Read(Record, firstSlot);
            string secondOriginal = ScheduleSlotStore.Read(Record, secondSlot);
            PickIntoSlot(firstSlot, firstOption.Item, () => { });
            PickIntoSlot(secondSlot, secondOption.Item, () => { });
            string firstWritten = ScheduleSlotStore.Read(Record, firstSlot);
            string secondWritten = ScheduleSlotStore.Read(Record, secondSlot);
            if (firstWritten.Length == 0 || secondWritten.Length == 0)
            {
                Restore(firstSlot, firstOriginal);
                Restore(secondSlot, secondOriginal);
                continue;
            }

            // 前进到第二张卡，再在第二张卡上点「上一步」：应清掉**当前（第二张）**，回到第一张且第一张值保留。
            Forward(first);
            if (CurrentIndex != index + 1)
            {
                Show(index, false);
                continue;
            }

            Back(Cards[index + 1]);
            string firstAfter = ScheduleSlotStore.Read(Record, firstSlot);
            string secondAfter = ScheduleSlotStore.Read(Record, secondSlot);
            Restore(firstSlot, firstOriginal);
            Restore(secondSlot, secondOriginal);
            Show(0, false);
            return $"第一张「{first.Title}」保留「{(firstAfter.Length == 0 ? "（空）" : firstAfter)}」· " +
                   $"当前卡「{second.Title}」上一步后模型「{(secondAfter.Length == 0 ? "（空）" : secondAfter)}」· " +
                   $"写入时「{first.Title}」=「{firstWritten}」/「{second.Title}」=「{secondWritten}」";
        }

        return "没有相邻的两张「选择/禁用」卡";
    }
}

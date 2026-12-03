using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;
using EsportsDirector.Output;

namespace EsportsDirector.UI;

/// <summary>
/// **蓝 = 求生方、红 = 监管方**（评论 #14 / #15 与用户确认）。
///
/// <para>只有两处受这条颜色约束：赛程信息的「当前上场」与结算卡的「得分录入」。
/// 两处都从这里取颜色，值就是 Theme 里的 <c>EdFactionSur</c>（#3D8BB5）与 <c>EdFactionHun</c>（#C0504D）——
/// **统一一个来源**，自检按 RGB 值断言，换边之后谁蓝谁红由本半场的阵营决定。</para>
///
/// <para>1.0.15（NGISED 视觉统一）：阵营色**从强调色里拆出来单独成键**。以前求生蓝借的是
/// <c>EdAccent</c>，而 <c>EdAccent</c> 同时又是按钮 / 选中态的强调色 —— 一改强调色就会顺手改掉求生蓝。
/// 现在 UI 强调色换成规范的单一 Action Blue，阵营蓝 / 红各自独立成键：
/// **十六进制一个字节都没变**（#3D8BB5 / #C0504D），改强调色动不到它们。</para>
/// </summary>
internal static class MatchSideColors
{
    /// <summary>求生蓝的兜底值（与 Theme 的 EdFactionSur 同值；资源缺失时也不会变色）。</summary>
    private static readonly Color SurColor = Color.FromRgb(0x3D, 0x8B, 0xB5);

    /// <summary>监管红的兜底值（与 Theme 的 EdFactionHun 同值）。</summary>
    private static readonly Color HunColor = Color.FromRgb(0xC0, 0x50, 0x4D);

    private static readonly Brush SurFallback = Frozen(SurColor);
    private static readonly Brush HunFallback = Frozen(HunColor);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>求生方 = 蓝（Theme 的 <c>EdFactionSur</c> = #3D8BB5；**红线：不许改**）。</summary>
    public static Color SurvivorColor => SurColor;

    /// <summary>监管方 = 红（Theme 的 <c>EdFactionHun</c> = #C0504D；**红线：不许改**）。</summary>
    public static Color HunterColor => HunColor;

    /// <summary>某个阵营的实色画刷（求生蓝 / 监管红；都取自既有的 `Ed*` 键）。</summary>
    public static Brush BrushFor(PlayerCamp camp)
        => camp == PlayerCamp.Sur
            ? EditorChrome.Brush("EdFactionSur", SurFallback)
            : EditorChrome.Brush("EdFactionHun", HunFallback);

    /// <summary>某个阵营的颜色值（自检断言用）。</summary>
    public static Color ColorFor(PlayerCamp camp) => camp == PlayerCamp.Sur ? SurvivorColor : HunterColor;

    /// <summary>某个阵营的浅色底（「当前上场」两块背景用；仍然是同一个蓝 / 红）。</summary>
    public static Brush TintFor(PlayerCamp camp)
    {
        var color = ColorFor(camp);
        var brush = new SolidColorBrush(Color.FromArgb(0x33, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// **地图 / 角色的禁用·选用小组件的排布**（评论 #6 / #7 / B4）：一个可复用组件，
/// **不是每张卡各写一套**。
///
/// <list type="bullet">
///   <item>单个小组件参照 189×242（<see cref="ScheduleTile"/>）；</item>
///   <item>**每行最多 3 个**（<see cref="DefaultColumns"/>），多于 3 个自动换行；</item>
///   <item>一行**少于 3 个时两端对齐**：整行宽度按份均分（1 个 = 占满整行、2 个 = 各一半），
///         右侧不留单侧空隙；</item>
///   <item>「求生角色分配」卡用 <c>columns: 4</c> + <c>stretchLastRow: false</c>（评论 #7：
///         与选择不属于同一场景，按 4 名上场选手排列），最后一行保持网格份数、不硬拉满。</item>
/// </list>
///
/// <para>零件只用既有的 <see cref="Grid"/> / <see cref="StackPanel"/> / <see cref="Border"/>：
/// 不写自定义 <c>ControlTemplate</c>、不用 <c>CheckBox</c>（见 docs/DEVELOPMENT.md §14 的 0.3.3）。</para>
/// </summary>
internal sealed class WidgetTileGrid
{
    /// <summary>禁用 / 选用卡一行最多几个（评论 #6）。</summary>
    public const int DefaultColumns = 3;

    /// <summary>单个小组件的高度参照（评论 #6 的 189×242）。</summary>
    public const double ReferenceTileHeight = 242;

    /// <summary>
    /// 1.0.2（用户要求）：**禁用 / 选用功能区缩到原来的 85%**（含标题 + 图 + 下拉，
    /// 下拉等组件同步缩小）。这里只给常量；实际排布用 <see cref="ScaledTileHeight"/>。
    /// </summary>
    public const double FunctionAreaScale = 0.85;

    /// <summary>
    /// 图片区加高（1.0.18 用户要求"图片放大"）：205.7 → 247.7。
    /// 宽度铺满之后，矮一截的图片区会把 16:9 地图裁掉太多；加高 42 仍是**固定行高**，
    /// 「每行最多 3 个」不变，也不撑破卡片（右栏本来就滚动）。
    /// </summary>
    public const double ImageAreaBoost = 42;

    /// <summary>按 85% 缩放后的**角色格**高度（242 × 0.85 ≈ 205.7）—— 角色卡恢复用这个固定高。</summary>
    public const double BaseTileHeight = ReferenceTileHeight * FunctionAreaScale;

    /// <summary>按 85% 缩放、再为填充图加高后的**地图格**高度（242 × 0.85 + 42 ≈ 247.7）。</summary>
    public const double ScaledTileHeight = BaseTileHeight + ImageAreaBoost;

    private readonly StackPanel _root = new();
    private readonly List<FrameworkElement> _tiles = new();
    private readonly List<Grid> _rows = new();
    private readonly List<int> _tilesPerRow = new();
    private readonly int _columns;
    private readonly bool _stretchLastRow;
    private readonly double _gap;
    private readonly double _tileHeight;

    /// <param name="columns">每行最多几个（&lt;= 0 表示不限，按元素数一行排完）。</param>
    /// <param name="stretchLastRow">
    /// true = 最后一行不满时也按实际个数均分整行宽度（**两端对齐**，1 个就占满、2 个各一半）；
    /// false = 最后一行仍按 <paramref name="columns"/> 份网格排，右边留空（角色分配卡的监管那一行）。
    /// </param>
    /// <param name="gap">格间距。</param>
    /// <param name="tileHeight">单个小组件高度（默认 242）。</param>
    public WidgetTileGrid(
        int columns = DefaultColumns,
        bool stretchLastRow = true,
        double gap = 6,
        double tileHeight = ReferenceTileHeight)
    {
        _columns = columns;
        _stretchLastRow = stretchLastRow;
        _gap = Math.Max(0, gap);
        _tileHeight = Math.Max(0, tileHeight);
    }

    /// <summary>塞进卡片里的控件。</summary>
    public FrameworkElement Root => _root;

    /// <summary>一行最多几个（探针 / 自检读它）。</summary>
    public int Columns => _columns;

    /// <summary>小组件总数。</summary>
    public int TileCount => _tiles.Count;

    /// <summary>现在是几行。</summary>
    public int RowCount => _rows.Count;

    /// <summary>每一行各有几个小组件（探针 / 自检读它）。</summary>
    public IReadOnlyList<int> TilesPerRow => _tilesPerRow;

    /// <summary>第 <paramref name="index"/> 个小组件的根（探针 / 自检量宽高用）。</summary>
    public FrameworkElement? TileAt(int index) => index >= 0 && index < _tiles.Count ? _tiles[index] : null;

    /// <summary>第 <paramref name="index"/> 行的 Grid（探针 / 自检量"两端对齐"用）。</summary>
    public Grid? RowAt(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;

    /// <summary>加一个小组件并重排（调用方构造卡片时逐个加）。</summary>
    public void Add(FrameworkElement tile)
    {
        if (tile == null) return;

        _tiles.Add(tile);
        Rebuild();
    }

    /// <summary>清空（重建卡片内容时用）。</summary>
    public void Clear()
    {
        _tiles.Clear();
        DetachTilesFromRows();
        _root.Children.Clear();
        _rows.Clear();
        _tilesPerRow.Clear();
    }

    /// <summary>按"每行最多 N 个"重新切行、按行装进 Grid。</summary>
    public void Rebuild()
    {
        // 先把自己上一次装进去的 tile 从旧的行里摘下来 —— 否则往新行里 Add 会报
        // "指定的元素已经是另一个元素的逻辑子元素"（WPF 的逻辑父级还挂在旧行上）。
        DetachTilesFromRows();
        _root.Children.Clear();
        _rows.Clear();
        _tilesPerRow.Clear();

        if (_tiles.Count == 0) return;

        int columns = _columns <= 0 ? Math.Max(1, _tiles.Count) : Math.Max(1, _columns);
        int index = 0;

        while (index < _tiles.Count)
        {
            int count = Math.Min(columns, _tiles.Count - index);
            bool lastRow = index + count >= _tiles.Count;

            var row = new Grid { Margin = new Thickness(0, 0, 0, lastRow ? 0 : _gap) };

            // 一行里"实际用几列"：两端对齐时用实际个数（少于 3 个也均分整行），
            // 角色分配那张卡的最后一行仍按 4 份网格（不硬拉满）。
            int columnsInRow = _stretchLastRow || count == columns ? count : columns;

            // 用「star 列 + 固定间隙列」而不是给每个 tile 加右外边距：
            // 这样同一行里每个 tile 的**宽度完全相等**，整行两端对齐、右侧不留空隙。
            for (int c = 0; c < columnsInRow; c++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < columnsInRow - 1)
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_gap) });
            }

            for (int c = 0; c < count; c++)
            {
                var tile = _tiles[index + c];
                // 1.0.3（用户要求）：候选改成独立 Popup 之后，功能区**不再需要为展开让路**：
                // 固定高度（不再是"最小高"），打开浮层时卡片高度不变、不挤动下面的内容。
                tile.MinHeight = _tileHeight;
                tile.Height = _tileHeight;
                tile.Margin = new Thickness(0);
                Grid.SetRow(tile, 0);
                Grid.SetColumn(tile, c * 2);
                row.Children.Add(tile);
            }

            _rows.Add(row);
            _tilesPerRow.Add(count);
            _root.Children.Add(row);

            index += count;
        }
    }

    /// <summary>把 tile 从旧行里摘下来（只清行，不动 <see cref="_tiles"/> 这份清单）。</summary>
    private void DetachTilesFromRows()
    {
        foreach (var row in _rows) row.Children.Clear();
    }
}

/// <summary>
/// **一个小组件**：中间角色 / 地图的图、下面"下拉 + 输入查找"选择器；功能名默认不外显（数据名可按需显示）。
/// 参照 Figma 的 189×242；宽度由 <see cref="WidgetTileGrid"/> 按可用宽度均分（尺寸不是硬约束）。
/// </summary>
internal sealed class ScheduleTile
{
    private readonly double _imageSize;

    /// <summary>true = 地图格铺满（预裁切后 Uniform）；false（默认）= 角色格固定大小居中（用户 1.0.18b：角色大小别动）。</summary>
    /// <summary>false = 这一格根本不画图片区（默认都给 true；立绘模式见 <see cref="_portrait"/>）。</summary>
    private readonly bool _showImage;

    private readonly bool _fillImage;

    /// <summary>
    /// true = **角色立绘模式**（「求生角色分配」卡）：优先 Uniform 适应不裁切；放不下（源图比例与方格不一致）时
    /// 取**上半部分、水平居中**裁切后再 Uniform 显示。没选 / 缺图时整块留空（不显示「缺图」）。
    /// </summary>
    private readonly bool _portrait;

    /// <summary>立绘模式解码出来的原始位图（裁切输入；非立绘 / 未选时为 null）。</summary>
    private BitmapSource? _portraitBitmap;

    /// <summary>立绘模式这一格画出来的显示边长（DIP；未选时为 0）。</summary>
    private double _portraitSide;

    /// <summary>立绘模式当前从源图取的像素矩形（不裁切时 = 整张源图）。</summary>
    private Int32Rect _portraitCropRect;

    // ---------------------------------------------------------------- 全身立绘模式（1.0.45）
    /// <summary>
    /// true = **角色选择格**：优先用池子里的**全身立绘**（<see cref="GamePoolItem.ResolvedFullImagePath"/>），
    /// 取源图**上 3/4** 后 Uniform 等比放进固定边长、水平 + 垂直居中；没有立绘 / 文件缺失 / 解码失败
    /// → 回退旧图标（<see cref="SetIconImage"/>，行为与 1.0.44 完全一致）。**禁用格不开启这个模式。**
    /// </summary>
    private readonly bool _fullArt;

    /// <summary>这次真的解码出来的全身立绘原图（回退图标 / 未选 / 缺图时为 null）。</summary>
    private BitmapSource? _fullArtBitmap;

    /// <summary>全身立绘从源图取的像素矩形（= 上 3/4；没走立绘时为空）。</summary>
    private Int32Rect _fullArtCropRect;

    /// <summary>实际用上的全身立绘绝对路径（回退 / 未选时为空串）。</summary>
    private string _fullArtPath = string.Empty;

    /// <summary>这一格当前画的是不是全身立绘（false = 旧图标 / 空）。</summary>
    private bool _usesFullArt;

    /// <summary>地图格的**原始**解码图（中心裁切的输入；角色格 / 未选时为 null）。</summary>
    private BitmapSource? _fullBitmap;

    /// <summary>地图格用于显示的 Image 控件（Source 会换成中心裁切后的 CroppedBitmap）。</summary>
    private Image? _fillImageView;

    /// <summary>
    /// 地图图的容器：<see cref="Canvas"/> 的期望尺寸恒为 0，图片尺寸因此**不参与卡片的 NaturalSize**。
    /// 否则"窗口宽度 → 图片区宽高比 → 裁切后源图尺寸 → Image 期望宽度 → 窗口宽度"会形成回路
    /// （卡片期望尺寸会差十几像素，见自检里卡片 NaturalSize 那组断言）。
    /// </summary>
    private Canvas? _fillCanvas;

    /// <summary>地图格当前的中心裁切结果（探针 / 自检读；角色格 / 未布局时为 null）。</summary>
    private CroppedBitmap? _centerCropped;

    /// <summary>当前中心裁切从源图取的像素矩形（未裁切时为空）。</summary>
    private Int32Rect _centerCropRect;

    /// <summary>图片区的圆角（跟着功能区缩放；图片按这个圆角裁切）。</summary>
    private readonly double _imageCornerRadius;

    /// <param name="scale">
    /// 1.0.2（用户要求）：整个功能区按比例缩放（禁用 / 选用槽用 0.85）——
    /// 标题字号、图、内距、圆角一起缩，**不是只把外框变矮**。
    /// 同时内距给足左右边距，标题 / 图 / 下拉三者同宽、两端对齐。
    /// </param>
    /// <param name="showLabel">
    /// 是否显示这条数据自己的名字。**功能区的功能名不再外显**（本轮用户要求）：
    /// 地图 / 角色槽不显示「禁用地图」「选择地图」这类标题；「求生角色分配」与「天赋选择」里
    /// 显示的是**角色名 / 选手 ID**（那是内容，不是功能区名字），所以那两处显式传 true。
    /// </param>
    /// <param name="fillImage">
    /// true = **地图格**：按图片区宽高比做确定性的中心裁切（CroppedBitmap）后铺满（Uniform）；
    /// false（默认）= **角色格**：按 <paramref name="imageSize"/> 固定大小居中（Uniform），
    /// 用户 1.0.18b 明确要求"角色的大小别动，改地图就行"。
    /// 两种模式在未选择 / 缺图时都不画任何东西（不显示「缺图」、不画边框）。
    /// </param>
    /// <param name="portrait">
    /// true = **角色立绘模式**（「求生角色分配」卡）：优先 Uniform 适应不裁切；放不下时取上半部分水平居中裁切，
    /// 边长 = <paramref name="imageSize"/>（格宽更窄时按格宽收）。与 <paramref name="fillImage"/> 互斥，立绘优先。
    /// </param>
    public ScheduleTile(string label, double imageSize = 110, double scale = 1.0, bool showLabel = false,
        bool fillImage = false, bool showImage = true, bool portrait = false, bool fullArt = false)
    {
        double s = Math.Clamp(scale, 0.5, 1.5);
        _imageSize = Math.Max(24, imageSize);
        _showsLabel = showLabel;
        _fillImage = fillImage;
        _showImage = showImage;
        _portrait = portrait && showImage;
        // 1.0.45：角色**选择**格（pick）用全身立绘；禁用格 / 地图格不传这个模式。
        _fullArt = fullArt && showImage && !_portrait && !fillImage;

        Label = EditorChrome.Label(label, Math.Max(9, 12 * s), 0);
        Label.FontWeight = FontWeights.SemiBold;
        Label.TextTrimming = TextTrimming.CharacterEllipsis;
        Label.HorizontalAlignment = HorizontalAlignment.Stretch;
        Label.TextAlignment = TextAlignment.Left;

        _imageCornerRadius = 10 * s;

        // fillImage=true（地图）才铺满并裁切；false（角色，默认）回到固定大小居中。
        // 两种模式都**没选 / 缺图时整块留空**：不画边框、不画「缺图」文字。
        // 所以这里不设 Background / BorderBrush，Child 也先留空（由 SetTileImage 决定）。
        ImageHost = new Border
        {
            Background = null,
            BorderBrush = null,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(_imageCornerRadius),
            Margin = new Thickness(0, 5 * s, 0, 5 * s),
            Child = null,
            ClipToBounds = _fillImage,
            MinHeight = _imageSize,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        ImageHost.SizeChanged += (_, _) =>
        {
            RefreshImageClip();
            if (_portrait) RefitPortrait();      // 格宽变了：立绘按新宽度重算（不溢出格子）
        };

        PickerHost = new Grid();

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        if (showLabel)
        {
            Grid.SetRow(Label, 0);
            content.Children.Add(Label);
        }

        if (_showImage)
        {
            Grid.SetRow(ImageHost, 1);
            content.Children.Add(ImageHost);
        }

        Grid.SetRow(PickerHost, 2);
        content.Children.Add(PickerHost);

        Root = new Border
        {
            // 用户要求（本轮）：功能区**不再有自己的底纹 / 描边** —— 槽位直接落在卡片背景上。
            // 可点击区域与对齐不变（内距仍是下面这一份），只是不再画那一层稍亮的框。
            Background = null,
            BorderBrush = null,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(10 * s),
            // 功能区内**左右两侧留边距**：标题 / 图 / 下拉都在同一内距里两端对齐。
            Padding = new Thickness(10 * s, 5 * s, 10 * s, 6 * s),
            Child = content,
        };
    }

    /// <summary>小组件的外框。</summary>
    public Border Root { get; }

    private readonly bool _showsLabel;

    /// <summary>探针 / 自检用：这一格是否显示数据名（功能区的功能名不再外显）。</summary>
    internal bool ShowsTitleForProbe => _showsLabel;

    /// <summary>探针 / 自检用：true = 地图格铺满；false = 角色格固定小图（默认）。</summary>
    internal bool FillImageForProbe => _fillImage;

    /// <summary>探针 / 自检用：这一格有没有图片区（「求生角色分配」卡现在是立绘模式 = true）。</summary>
    internal bool ShowsImageForProbe => _showImage;

    /// <summary>探针 / 自检用：角色固定图的边长（名义 imageSize，已乘功能区缩放）。</summary>
    internal double ImageSizeForProbe => _imageSize;

    /// <summary>探针 / 自检用：这一格是否还画着自己的底板 / 描边（本轮起应为 false）。</summary>
    internal bool HasOwnBackdropForProbe
        => Root.Background != null || Root.BorderBrush != null || Root.BorderThickness != new Thickness(0);

    /// <summary>中间那张图（选中的地图 / 角色）。</summary>
    public Border ImageHost { get; }

    /// <summary>功能标题（角色名 / 地图槽位名）。</summary>
    public TextBlock Label { get; }

    /// <summary>选择器塞这里。</summary>
    public Grid PickerHost { get; }

    /// <summary>
    /// 把中间那张图换成这个条目。**fillImage=true（地图）**：按图片区宽高比预裁中心区域后铺满（Uniform）；
    /// **false（角色，默认）**：按 <see cref="_imageSize"/> 固定大小居中（Uniform），图片本身多大就是多大。
    /// <paramref name="item"/> 为 null（未选择）或图片缺失 / 解码失败时，**图片区留空** ——
    /// 赛程卡不显示「缺图」文字（游戏信息编辑的列表缩略图仍由 <see cref="EditorChrome.Thumbnail"/> 保留占位）。
    /// </summary>
    public void SetTileImage(GamePoolItem? item)
    {
        if (!_showImage) return;

        // 立绘模式（「求生角色分配」卡）：优先 Uniform 不裁切，放不下时上半部分水平居中裁切。
        if (_portrait)
        {
            SetPortraitImage(item);
            return;
        }

        // 1.0.45（用户要求）：角色**选择**格优先全身立绘（上 3/4、Uniform 居中）；
        // 没有立绘 / 文件缺失 / 解码失败 → 回退旧图标（方法返回 false，走下面的原路径）。
        if (_fullArt && TrySetFullArtImage(item)) return;

        SetIconImage(item);
    }

    /// <summary>
    /// 旧图标路径（**1.0.45 之前的行为一个字都不改**）：地图格中心裁切铺满；角色格固定大小居中；
    /// 未选 / 缺图整块留空（不写「缺图」）。
    /// </summary>
    private void SetIconImage(GamePoolItem? item)
    {
        var image = item == null ? null : EditorChrome.FillImage(item);

        if (image == null)
        {
            // 未选择 / 缺图：整块留空（连线框和底色都不画），裁切状态也一并清掉。
            ClearImageArea();
            return;
        }

        // 选中：保留原来的深色底 + 1px 描边（其余外观不动）；图按模式决定铺满还是固定居中。
        ImageHost.Background = EditorChrome.Brush("EdTrack", Brushes.Black);
        ImageHost.BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray);
        ImageHost.BorderThickness = new Thickness(1);

        if (_fillImage)
        {
            // 地图：**先用 CroppedBitmap 按图片区宽高比裁出中心区域，再 Uniform 显示**。
            // 旧实现用 Stretch=UniformToFill 让 Image 自己裁，锚点取决于 Image 的布局尺寸，
            // 实测会偏上（教堂在顶部、下方被裁）；现在裁切矩形由 CenterCropRect 算，左右 / 上下对称。
            _fullBitmap = image.Source as BitmapSource;
            _fillImageView = image;
            _centerCropped = null;
            _centerCropRect = default;

            image.Stretch = Stretch.Uniform;      // 源图已经按目标比例裁好，Uniform 正好铺满
            image.Width = double.NaN;
            image.Height = double.NaN;
            image.HorizontalAlignment = HorizontalAlignment.Stretch;
            image.VerticalAlignment = VerticalAlignment.Stretch;

            _fillCanvas = new Canvas();
            _fillCanvas.Children.Add(image);
            ImageHost.Child = _fillCanvas;
            RefreshImageClip();                   // 布局已就绪时立刻裁；否则等 SizeChanged
            return;
        }

        // 角色：恢复原来的固定大小居中（不再随格子放大、也不铺满）。
        _fullBitmap = null;
        _fillImageView = null;
        _fillCanvas = null;
        _centerCropped = null;
        _centerCropRect = default;
        image.Stretch = Stretch.Uniform;
        image.Width = _imageSize;
        image.Height = _imageSize;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;

        ImageHost.Child = image;
        ImageHost.Clip = null;
    }

    /// <summary>
    /// 把地图图按**图片区（Border 内容区）的宽高比**做中心裁切：
    /// 先算要保留的源矩形（<see cref="CenterCropRect"/>），再换成 <see cref="CroppedBitmap"/>，
    /// Image 只负责 Uniform 缩放。这样裁切锚点由我们算，不再由 UniformToFill 的布局决定。
    /// </summary>
    private void ApplyCenterCrop()
    {
        if (!_fillImage || _fillImageView == null || _fullBitmap == null) return;

        double borderX = ImageHost.BorderThickness.Left + ImageHost.BorderThickness.Right;
        double borderY = ImageHost.BorderThickness.Top + ImageHost.BorderThickness.Bottom;
        double viewWidth = ImageHost.ActualWidth - borderX;
        double viewHeight = ImageHost.ActualHeight - borderY;

        if (viewWidth < 1 || viewHeight < 1)
        {
            // 还没布局完：先显示原图，等 SizeChanged 后再按真实尺寸裁（不能用 0 尺寸算出 1×1）。
            if (!ReferenceEquals(_fillImageView.Source, _fullBitmap))
            {
                _centerCropped = null;
                _centerCropRect = default;
                _fillImageView.Source = _fullBitmap;
            }
            return;
        }

        var crop = CenterCropRect(_fullBitmap.PixelWidth, _fullBitmap.PixelHeight, viewWidth, viewHeight);
        if (_centerCropped == null || !crop.Equals(_centerCropRect))
        {
            var cropped = new CroppedBitmap(_fullBitmap, crop);
            cropped.Freeze();
            _centerCropped = cropped;
            _centerCropRect = crop;
            _fillImageView.Source = cropped;
        }

        // Image 放在 Canvas 里，这里给出与图片区内容区一致的显示尺寸（Canvas 不会替它拉伸）。
        // 尺寸 = 图片区内容区，裁切后的宽高比又等于它，因此 Uniform 正好铺满、不留边。
        _fillImageView.Width = viewWidth;
        _fillImageView.Height = viewHeight;
    }

    /// <summary>
    /// **立绘模式**（「求生角色分配」卡）：从池子条目解出一张图，优先 Uniform 适应不裁切；
    /// 放不下（源图宽高比与方格差超过 0.5%）时取**上半部分、水平居中**裁切后再 Uniform 显示。
    /// 没选 / 缺图 → 整块留空（不写「缺图」、不画边框）。
    /// </summary>
    private void SetPortraitImage(GamePoolItem? item)
    {
        var image = item == null ? null : EditorChrome.FillImage(item, decodePixelWidth: 176);

        if (image?.Source is not BitmapSource source)
        {
            _portraitBitmap = null;
            _portraitSide = 0;
            _portraitCropRect = default;
            ClearImageArea();
            return;
        }

        _portraitBitmap = source;
        _portraitSide = 0;
        _portraitCropRect = default;

        image.Stretch = Stretch.Uniform;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;

        // 用户要求：立绘背景必须纯透明，不再垫深色底 / 边框。
        ImageHost.Background = Brushes.Transparent;
        ImageHost.BorderBrush = null;
        ImageHost.BorderThickness = new Thickness(0);
        ImageHost.CornerRadius = new CornerRadius(0);
        ImageHost.Child = image;
        ImageHost.Clip = null;

        RefitPortrait();
    }

    /// <summary>
    /// 按图片区当前宽度算立绘边长（名义 <see cref="_imageSize"/>，格宽更窄时按格宽收），再决定要不要裁切。
    /// 布局变化（图片区宽度变了）时也会走它 —— 4 格排一行时格子很窄，立绘不许撑出格子。
    /// </summary>
    private void RefitPortrait()
    {
        if (!_portrait || _portraitBitmap == null || ImageHost.Child is not Image image) return;

        double borderX = ImageHost.BorderThickness.Left + ImageHost.BorderThickness.Right;
        double availableWidth = ImageHost.ActualWidth - borderX;

        double side = _imageSize;
        if (availableWidth > 1) side = Math.Min(side, availableWidth);
        side = Math.Max(24, side);

        if (Math.Abs(side - _portraitSide) < 0.3 && image.Source != null) return;

        _portraitSide = side;
        _portraitCropRect = PortraitCropRect(_portraitBitmap.PixelWidth, _portraitBitmap.PixelHeight);

        image.Source = _portraitCropRect.Width == _portraitBitmap.PixelWidth
                       && _portraitCropRect.Height == _portraitBitmap.PixelHeight
            ? _portraitBitmap
            : CropPortrait(_portraitBitmap, _portraitCropRect);
        image.Width = side;
        image.Height = side;
    }

    /// <summary>
    /// **角色选择格的全身立绘**（1.0.45）：解码 → 取源图**上 3/4**（<see cref="FullArtCropRect"/>）→
    /// 固定边长里 Uniform 等比 + 居中。**没有立绘 / 文件缺失 / 解码失败返回 false**（调用方回退旧图标），
    /// 这条路径绝不写「缺图」文字，也不改图片区以外的布局。
    /// </summary>
    private bool TrySetFullArtImage(GamePoolItem? item)
    {
        var image = item == null ? null : EditorChrome.FillFullImage(item);
        if (image?.Source is not BitmapSource source)
        {
            _usesFullArt = false;
            _fullArtBitmap = null;
            _fullArtCropRect = default;
            _fullArtPath = string.Empty;
            return false;
        }

        // 1.0.46：先裁透明包围盒，再取包围盒内的上 3/4（wiki 立绘四周有大量透明边）。
        Int32Rect crop = ImageAlphaBounds.TopThreeQuartersOfContent(source);
        BitmapSource shown = crop.Width == source.PixelWidth && crop.Height == source.PixelHeight
            ? source
            : CropPortrait(source, crop);

        _fullArtBitmap = source;
        _fullArtCropRect = crop;
        _fullArtPath = item!.ResolvedFullImagePath ?? string.Empty;
        _usesFullArt = true;

        image.Source = shown;
        image.Width = _imageSize;
        image.Height = _imageSize;
        image.Stretch = Stretch.Uniform;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;

        // 用户要求：立绘背景必须纯透明，不再垫深色底 / 边框。
        ImageHost.Background = Brushes.Transparent;
        ImageHost.BorderBrush = null;
        ImageHost.BorderThickness = new Thickness(0);
        ImageHost.CornerRadius = new CornerRadius(0);
        ImageHost.Child = image;
        ImageHost.Clip = null;
        return true;
    }

    /// <summary>
    /// 全身立绘的裁切矩形（**唯一来源** = <see cref="OverlayImageFit.PortraitCropRect"/>）：
    /// X = 0、Y = 0、宽度不变、高度 = <c>ceil(源高 × 0.75)</c>。overlay 的 pick 立绘用的是同一条规则。
    /// </summary>
    internal static Int32Rect FullArtCropRect(int sourceWidth, int sourceHeight)
        => OverlayImageFit.PortraitCropRect(sourceWidth, sourceHeight);

    /// <summary>
    /// 立绘的裁切矩形：**优先整张不裁**（源图是正方形 / 宽高比与方格一致，容差 0.5%）。
    /// 不是正方形时：源图更宽 → 保留整高、**左右居中**裁；源图更高 → 保留整宽、从**顶部**取一段（上半部分）。
    /// </summary>
    internal static Int32Rect PortraitCropRect(int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            return new Int32Rect(0, 0, Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));

        double ratio = (double)sourceWidth / sourceHeight;
        if (Math.Abs(ratio - 1.0) <= 0.005) return new Int32Rect(0, 0, sourceWidth, sourceHeight);

        if (ratio > 1.0)
        {
            // 源图更宽：保留整高，左右居中裁成正方形（y 固定 0 = 保留上半部分）。
            int cropWidth = Math.Clamp(sourceHeight, 1, sourceWidth);
            return new Int32Rect((sourceWidth - cropWidth) / 2, 0, cropWidth, sourceHeight);
        }

        // 源图更高（太窄）：保留整宽、从顶部取一段 = 上半部分，水平方向天然居中。
        int cropHeight = Math.Clamp(sourceWidth, 1, sourceHeight);
        return new Int32Rect(0, 0, sourceWidth, cropHeight);
    }

    private static BitmapSource CropPortrait(BitmapSource source, Int32Rect rect)
    {
        var cropped = new CroppedBitmap(source, rect);
        cropped.Freeze();
        return cropped;
    }

    /// <summary>没选 / 缺图：图片区**整块留空**（不画 Child / 边框 / 底色，也不留裁切状态）。</summary>
    private void ClearImageArea()
    {
        _fullBitmap = null;
        _fillImageView = null;
        _fillCanvas = null;
        _centerCropped = null;
        _centerCropRect = default;
        _portraitBitmap = null;
        _portraitSide = 0;
        _portraitCropRect = default;
        _fullArtBitmap = null;
        _fullArtCropRect = default;
        _fullArtPath = string.Empty;
        _usesFullArt = false;

        // 外部格子（地图 / 角色卡）不显示 NULL.png；NULL.png 只用于下拉候选里的「空」项。
        var placeholder = EditorChrome.Dim("未选择", 11, wrap: false);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        ImageHost.Child = placeholder;
        ImageHost.Background = EditorChrome.Brush("AiDCanvas", Brushes.Black);
        ImageHost.BorderBrush = EditorChrome.Brush("AiDHairline", Brushes.Gray);
        ImageHost.BorderThickness = new Thickness(1);
        ImageHost.CornerRadius = new CornerRadius(0);
        ImageHost.Clip = null;
    }

    /// <summary>
    /// **中心裁切矩形**（像素）：保持源图完整的一条边，另一条边按目标宽高比缩到中心。
    /// 余量用整数除法对半分：源图与裁切尺寸差为奇数时，两侧最多差 1px（要求 ≤2px）。
    /// 返回矩形中心与源图中心重合（≤0.5px）。
    /// </summary>
    internal static Int32Rect CenterCropRect(int sourceWidth, int sourceHeight, double targetWidth, double targetHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || targetWidth <= 0 || targetHeight <= 0)
            return new Int32Rect(0, 0, Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));

        double targetRatio = targetWidth / targetHeight;
        double sourceRatio = (double)sourceWidth / sourceHeight;
        int cropWidth;
        int cropHeight;

        if (targetRatio >= sourceRatio)
        {
            // 目标更宽：按宽度铺满，裁掉上下。
            cropWidth = sourceWidth;
            cropHeight = (int)Math.Round(sourceWidth / targetRatio, MidpointRounding.AwayFromZero);
        }
        else
        {
            // 目标更窄：按高度铺满，裁掉左右。
            cropHeight = sourceHeight;
            cropWidth = (int)Math.Round(sourceHeight * targetRatio, MidpointRounding.AwayFromZero);
        }

        cropWidth = Math.Clamp(cropWidth, 1, sourceWidth);
        cropHeight = Math.Clamp(cropHeight, 1, sourceHeight);

        return new Int32Rect((sourceWidth - cropWidth) / 2, (sourceHeight - cropHeight) / 2, cropWidth, cropHeight);
    }

    /// <summary>
    /// 按图片区大小重算圆角裁切（Border 的 CornerRadius 不会自动裁剪子元素，得自己给 Clip），
    /// 并同步把地图图裁成图片区的宽高比（见 <see cref="ApplyCenterCrop"/>）。
    /// </summary>
    private void RefreshImageClip()
    {
        if (!_fillImage)
        {
            ImageHost.Clip = null;
            return;
        }

        ApplyCenterCrop();

        double width = ImageHost.ActualWidth;
        double height = ImageHost.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            ImageHost.Clip = null;
            return;
        }

        var clip = new RectangleGeometry(new Rect(0, 0, width, height), _imageCornerRadius, _imageCornerRadius);
        clip.Freeze();
        ImageHost.Clip = clip;
    }

    /// <summary>探针 / 自检用：图片区里实际放着的图片（null = 未选择 / 缺图）。</summary>
    internal Image? ImageForProbe
        => _fillImageView ?? (ImageHost.Child is Image image && image.Name != "NullPlaceholder" ? image : null);

    /// <summary>探针 / 自检用：这一格是不是**立绘模式**（「求生角色分配」卡）。</summary>
    internal bool PortraitModeForProbe => _portrait;

    /// <summary>探针 / 自检用：立绘解码出来的原始位图（没选 / 缺图时 null）。</summary>
    internal BitmapSource? PortraitBitmapForProbe => _portraitBitmap;

    /// <summary>探针 / 自检用：这一格是不是**全身立绘模式**（角色选择格）。</summary>
    internal bool FullArtModeForProbe => _fullArt;

    /// <summary>探针 / 自检用：这一次真的用上了全身立绘（false = 回退旧图标 / 未选 / 缺图）。</summary>
    internal bool UsesFullArtForProbe => _usesFullArt;

    /// <summary>探针 / 自检用：解码出来的全身立绘原图（回退 / 未选时 null）。</summary>
    internal BitmapSource? FullArtBitmapForProbe => _fullArtBitmap;

    /// <summary>探针 / 自检用：全身立绘从源图取的像素矩形（上 3/4）。</summary>
    internal Int32Rect FullArtCropRectForProbe => _fullArtCropRect;

    /// <summary>探针 / 自检用：实际用上的全身立绘绝对路径（回退 / 未选时为空串）。</summary>
    internal string FullArtPathForProbe => _fullArtPath;

    /// <summary>探针 / 自检用：立绘从源图取的像素矩形（不裁切时 = 整张源图）。</summary>
    internal Int32Rect PortraitCropRectForProbe => _portraitCropRect;

    /// <summary>探针 / 自检用：立绘画出来的边长（DIP；没选时为 0）。</summary>
    internal double PortraitSideForProbe => _portraitSide;

    /// <summary>探针 / 自检用：地图格的原始（未裁切）解码图；角色格 / 未选时为 null。</summary>
    internal BitmapSource? FullImageSourceForProbe => _fullBitmap;

    /// <summary>探针 / 自检用：当前实际显示的中心裁切图（角色格 / 未布局时为 null）。</summary>
    internal CroppedBitmap? CenterCroppedImageForProbe => _centerCropped;

    /// <summary>探针 / 自检用：当前中心裁切从源图取的像素矩形（未裁切时为空）。</summary>
    internal Int32Rect CenterCropRectForProbe => _centerCropRect;

    /// <summary>
    /// 探针 / 自检用：图片区实际内容宽度，图片宽度比例的分母。
    /// 布局完成后这就是"格子去掉左右内距后的宽度"（= ImageHost 的宽）；只在未布局时才退回按 Root 推算。
    /// </summary>
    internal double ImageContentWidthForProbe
        => ImageHost.ActualWidth > 0
            ? ImageHost.ActualWidth
            : Math.Max(0, Root.ActualWidth - Root.Padding.Left - Root.Padding.Right);

    /// <summary>探针 / 自检用：图片区是不是完全空的（没有 Child、没有边框 / 底色）。</summary>
    internal bool ImageAreaEmptyForProbe
        => ImageHost.Child == null
           && ImageHost.Background == null
           && ImageHost.BorderBrush == null
           && ImageHost.BorderThickness == new Thickness(0);
}

/// <summary>
/// **监管天赋**卡片的内容（1.0.22 独立成卡；1.0.26 立绘 + ID + 四个勾居中；1.0.76 改成 Figma 的「天赋罗盘」）：
///
/// <para>布局（Figma「Match Information (1)」里的 457×462 块）：角色图居中，4 个最终天赋图标分别在
/// 上 / 右 / 下 / 左（12 / 3 / 6 / 9 点），选手 ID 在角色图与下图标之间。整块由
/// <see cref="TalentCompass"/> 画，**卡标题「监管天赋」仍留在卡片标题那一行**，内容里不再重复一行文字。</para>
///
/// <para>模型与导出一字未改：写的仍然是本半场「当前上场」那名监管选手的 4 个天赋
/// （<see cref="MatchHalfRecord.SetTalents"/> 的监管侧，最多 2 个、最少 0 个）。</para>
/// </summary>
internal sealed class HunterTalentBlock
{
    private readonly ScheduleFlowContext _context;
    private readonly Grid _root = new();
    private readonly TalentCompass _compass = new(PlayerCamp.Hun);
    private readonly TextBlock _note;

    private bool _enabled = true;

    public HunterTalentBlock(ScheduleFlowContext context)
    {
        _context = context;

        _compass.SlotClicked = Toggle;

        _note = EditorChrome.Dim(string.Empty, 10, wrap: true);
        _note.Margin = new Thickness(0, 4, 0, 0);
        _note.Foreground = EditorChrome.Brush("EdWarn", Brushes.Orange);
        _note.HorizontalAlignment = HorizontalAlignment.Stretch;
        _note.TextAlignment = TextAlignment.Center;

        // 卡片内容在纵向 StackPanel 里、高度不受限：给天赋罗盘一个固定高度，
        // 否则它会按自然尺寸撑高卡片，下图标与选手 ID 会被卡面裁掉。
        // 1.0.78：罗盘收紧成 420×360，按同样宽度算高度 = 330 × 360/420 ≈ 283
        // （立绘约 135 高，比旧版 130 略大；整块约 330 宽、居中）。
        _compass.Root.Height = 283;

        // 内容跟着卡片高度走：上面是天赋罗盘（等比缩放），下面是"还没选监管选手"的提示。
        _root.HorizontalAlignment = HorizontalAlignment.Stretch;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.Children.Add(_compass.Root);
        Grid.SetRow(_note, 1);
        _root.Children.Add(_note);

        Root = _root;
    }

    /// <summary>这一块的内容（直接塞进卡片的内容面板）。</summary>
    public FrameworkElement Root { get; }

    /// <summary>探针 / 自检用：这块属于谁（本半场「当前上场」的监管选手，没选就是空串）。</summary>
    internal string PlayerIdForProbe => _context.Record?.OnFieldHunterId ?? string.Empty;

    /// <summary>探针 / 自检用：立绘取的是哪个监管角色（本半场「选择监管角色」的 pick；没选就是空串）。</summary>
    internal string SelectedCharacterForProbe { get; private set; } = string.Empty;

    /// <summary>探针 / 自检用：立绘实际解码的源文件路径（没选 / 缺图时为空）。</summary>
    internal string PortraitSourcePathForProbe { get; private set; } = string.Empty;

    /// <summary>探针 / 自检用：当前显示的立绘控件（没选 / 缺图时为 null）。</summary>
    internal Image? PortraitImageForProbe => _compass.PortraitImageForProbe;

    /// <summary>探针 / 自检用：选手 ID 那行文字。</summary>
    internal TextBlock PlayerIdTextForProbe => _compass.PlayerIdTextForProbe;

    /// <summary>探针 / 自检用：画着几个图标（恒为 4）。</summary>
    internal int BoxCount => _compass.BoxCount;

    /// <summary>探针 / 自检用：整块内容的实际宽度（= 卡片内距之后的宽度）。</summary>
    internal double BlockWidthForProbe => _root.ActualWidth;

    /// <summary>探针 / 自检用：立绘、ID、4 个图标这一排在块坐标系里的矩形。</summary>
    internal Rect PortraitRectForProbe => _compass.PortraitRectForProbe;
    internal Rect PlayerIdRectForProbe => _compass.PlayerIdRectForProbe;
    internal Rect TalentRowRectForProbe => _compass.TalentRowRectForProbe;

    /// <summary>探针 / 自检用：第 <paramref name="index"/> 个图标在块坐标系里的矩形。</summary>
    internal Rect BoxRectForProbe(int index) => _compass.BoxRectForProbe(index);

    /// <summary>探针 / 自检用：第 <paramref name="slot"/> 个图标现在画成选中了没有。</summary>
    internal bool IsPainted(int slot) => _compass.IsPainted(slot);

    /// <summary>探针 / 自检用：点一下某个图标（与界面上那一次点击同一条路）。</summary>
    internal void ClickBox(int slot) => _compass.ClickBox(slot);

    /// <summary>探针 / 自检用：图标当前透明度（0.28 未选 / 0.62 悬停 / 1.0 选中）。</summary>
    internal double IconOpacityForProbe(int slot) => _compass.IconOpacityForProbe(slot);

    /// <summary>探针 / 自检用：模拟鼠标移入 / 移出图标，返回异常（null = 正常）。</summary>
    internal Exception? HoverForProbe(int slot, bool enter) => _compass.HoverForProbe(slot, enter);

    /// <summary>探针 / 自检用：这块罗盘当前是否可点。</summary>
    internal bool EnabledForProbe => _compass.EnabledForProbe;

    /// <summary>按模型重画：角色图、选手 ID、4 个图标按模型里的天赋点亮。</summary>
    public void Refresh()
    {
        string playerId = PlayerIdForProbe;

        string character = _context.Record?.FirstPickedCharacter(PlayerCamp.Hun) ?? string.Empty;
        SelectedCharacterForProbe = character;

        var item = character.Length == 0 ? null : _context.Pools.Hunters.FindByName(character);
        var image = item == null ? null : EditorChrome.FillImage(item, decodePixelWidth: 480);
        var source = image?.Source as BitmapSource;

        _compass.SetPlayerId(playerId);
        _compass.SetPortrait(source);
        _compass.SetPainted(playerId.Length == 0
            ? null
            : _context.Record is { } record
                ? record.TalentsFor(playerId, PlayerCamp.Hun)
                : null);
        PortraitSourcePathForProbe = source == null ? string.Empty : item?.ResolvedImagePath ?? string.Empty;

        _note.Text = playerId.Length == 0 ? "先在赛程信息顶部「当前上场」里选好监管选手" : string.Empty;
        _note.Visibility = _note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>「上一步」清界面：四个图标画成没选（**模型一个字都不动**）。</summary>
    public void ClearVisuals() => _compass.ClearVisuals();

    /// <summary>跟随卡片锁定 / 解锁。</summary>
    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _compass.SetEnabled(enabled);
        _note.Opacity = enabled ? 1.0 : 0.6;
    }

    private void Toggle(int slot)
    {
        if (!_enabled) return;

        string playerId = PlayerIdForProbe;
        if (playerId.Length == 0)
        {
            _context.Report($"{_context.Record?.Title}：还没有选监管选手，先在「当前上场」里选一个");
            return;
        }

        var current = _context.Record.TalentsFor(playerId, PlayerCamp.Hun).ToList();

        if (current.Contains(slot))
        {
            current.Remove(slot);
        }
        else
        {
            if (current.Count >= TalentSelection.MaxSelected)
            {
                _context.Report($"{playerId} 已经带了 {TalentSelection.MaxSelected} 个天赋，先取消一个再选");
                return;
            }

            current.Add(slot);
        }

        _context.Record.SetTalents(playerId, PlayerCamp.Hun, current);
        Refresh();
        _context.Report($"{_context.Record.Title}：{playerId} 的监管天赋 = " +
                        (current.Count == 0
                            ? "未选"
                            : string.Join("、", current.OrderBy(s => s)
                                .Select(s => TalentCatalog.Display(PlayerCamp.Hun, s)))));
    }
}

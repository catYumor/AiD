using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 「游戏信息编辑」「规则编辑」两个区块共用的界面零件工厂。
///
/// <para>**为什么这两个区块是代码构造的**：列表项（缩略图 + 缺图占位）、步骤卡片
/// （数量 / 计时 / 计入全局禁用 / 上移下移）都要按模型逐项生成，卡片还要参与拖放，
/// 写成 XAML 反而是三大段重复的模板。这里沿用 <see cref="ColorPickerDialog"/> 的既有做法：
/// **只用 Border / TextBlock / TextBox / Button / Image / ScrollViewer / StackPanel / WrapPanel / Grid**，
/// 刻意避开 `CheckBox` 与自定义 `ControlTemplate`（本项目里它们的内容不渲染，
/// 见 docs/DEVELOPMENT.md §14 的 0.3.1 / 0.3.3）。</para>
///
/// <para>颜色一律从既有 `Ed*` 键取（`UI/Theme.xaml` 的调色板），取不到才用兜底色 —— 不写死颜色值。</para>
/// </summary>
internal static class EditorChrome
{
    /// <summary>取主题画刷（`Ed*` 键）；取不到给兜底色，不抛异常。</summary>
    public static Brush Brush(string key, Brush fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? fallback;

    /// <summary>取具名样式；取不到返回 null，由调用方兜底。</summary>
    public static Style? Style(string key) => Application.Current?.TryFindResource(key) as Style;

    /// <summary>
    /// 取字号令牌（Theme.xaml 里的 <c>EdFont*</c> / <c>EdLine*</c> 数值资源），取不到给兜底值。
    /// 这样"字号只有一个来源"：改 Theme 的阶梯就等于改全程序，代码里不再散落魔数。
    /// </summary>
    public static double Font(string key, double fallback)
        => Application.Current?.TryFindResource(key) is double value ? value : fallback;

    /// <summary>一行里的小标签（"数量" / "求生" 这种）。默认吃 {typography.caption} 的紧凑档 11。</summary>
    public static TextBlock Label(string text, double? fontSize = null, double rightMargin = 4)
    {
        double size = fontSize ?? Font("EdFontCaption", 11);
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            Margin = new Thickness(0, 0, rightMargin, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (Style("EdTextBase") is { } style) block.Style = style;
        block.FontSize = size;
        return block;
    }

    /// <summary>
    /// 灰色小字（状态 / 提示）。默认吃 {typography.micro-legal} 的紧凑档 10。
    /// 会换行的提示按 {typography.body} 的 1.47 行高排（WPF 的 LineHeight，换成像素值）。
    /// </summary>
    public static TextBlock Dim(string text, double? fontSize = null, bool wrap = true)
    {
        double size = fontSize ?? Font("EdFontMicro", 10);
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };

        if (Style("EdDimText") is { } style) block.Style = style;
        block.FontSize = size;

        if (wrap)
        {
            block.LineHeight = Math.Round(size * 1.47, 2);
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }

        return block;
    }

    /// <summary>加粗小标题（区块内的分组名）。默认吃 {typography.body-strong} 的紧凑档 13 / 600。</summary>
    public static TextBlock Title(string text, double? fontSize = null)
    {
        double size = fontSize ?? Font("EdFontHeading", 13);
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        if (Style("EdTextBase") is { } style) block.Style = style;
        block.FontWeight = FontWeights.SemiBold;
        block.FontSize = size;
        return block;
    }

    /// <summary>按钮工厂（样式键只能是既有 `Ed*` 按钮样式）。**不设悬停提示**（用户要求全项目删除）。</summary>
    public static Button Button(string text, string styleKey, RoutedEventHandler onClick)
    {
        var button = new Button { Content = text };
        if (Style(styleKey) is { } style) button.Style = style;
        button.Margin = new Thickness(0, 0, 4, 4);
        button.Click += onClick;
        return button;
    }

    /// <summary>数字 / 名称输入框（固定宽度，光标是 I 形，免得继承了卡片的拖动光标）。**不设悬停提示**。</summary>
    public static TextBox TextBox(string text, double width)
    {
        var box = new TextBox { Text = text, Width = width, Cursor = Cursors.IBeam };
        if (Style("EdTextBox") is { } style) box.Style = style;
        return box;
    }

    /// <summary>
    /// 无标题栏窗口右上角的 X：28×28、无边框、无背景、手型光标，悬停变亮红（见 Theme.xaml 的
    /// <c>EdWindowCloseButton</c>）。**不设悬停提示**。调用方只负责摆位置。
    /// </summary>
    public static Button CloseButton(Action close)
    {
        var button = new Button
        {
            Content = "✕",
            Width = 28,
            Height = 28,
            Cursor = Cursors.Hand,
            Focusable = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (Style("EdWindowCloseButton") is { } style) button.Style = style;
        else button.Foreground = Brush("EdText", Brushes.White);

        button.Click += (_, _) => close();
        return button;
    }

    /// <summary>
    /// 无标题栏弹窗共用的顶部条：左侧标题、右上角无边框 X（28×28），空白 / 标题区可拖动。
    ///
    /// <para>控制台、规则编辑、游戏信息编辑的顶部条是同一套手工搭法；
    /// 推流 / 选择 / 色板 / 完整性引导这些弹窗从这里取，避免各写一份而出现 1px 级差异。
    /// **不设悬停提示。**</para>
    /// </summary>
    public static Grid WindowHeader(Window window, string title, out Button closeButton, double height = 36)
    {
        ArgumentNullException.ThrowIfNull(window);

        var header = new Grid { Height = height, Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = Font("EdFontTitle", 15),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        if (Style("EdTextBase") is { } titleStyle) titleText.Style = titleStyle;
        titleText.FontSize = Font("EdFontTitle", 15);
        titleText.FontWeight = FontWeights.SemiBold;
        header.Children.Add(titleText);

        closeButton = CloseButton(window.Close);
        closeButton.HorizontalAlignment = HorizontalAlignment.Right;
        closeButton.VerticalAlignment = VerticalAlignment.Center;
        closeButton.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(closeButton);

        AttachWindowDrag(window, header);
        return header;
    }

    /// <summary>
    /// 让无标题栏窗口顶部的**空白 / 标题区域**可拖动：在 <paramref name="handle"/> 上按下左键后
    /// 调 <see cref="Window.DragMove"/>。鼠标按在按钮 / 输入框 / 滚动条上时直接放行，
    /// 不会把 X 或页面里的控件点击吃掉。
    /// </summary>
    public static void AttachWindowDrag(Window window, FrameworkElement handle)
    {
        handle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
            if (IsInteractiveDragSource(e.OriginalSource as DependencyObject, handle)) return;

            try
            {
                window.DragMove();
            }
            catch (InvalidOperationException)
            {
                // 按下与移动之间键已经松开（或窗口状态刚好变了）：当普通点击处理，不抛给用户
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // 窗口还没创建 / 已销毁时 Win32 会拒绝拖动；同样只当作没发生
            }
        };
    }

    private static bool IsInteractiveDragSource(DependencyObject? source, FrameworkElement handle)
    {
        for (var node = source; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, handle)) return false;

            if (node is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.TextBox
                or System.Windows.Controls.Primitives.ScrollBar)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>带边框的可滚动列表：返回外框，<paramref name="panel"/> 是往里塞行的面板。</summary>
    public static Border ScrollFrame(double maxHeight, out StackPanel panel)
    {
        panel = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = panel,
            MaxHeight = maxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        return new Border
        {
            Child = scroll,
            Background = Brush("EdPanelBg", Brushes.Black),
            BorderBrush = Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Margin = new Thickness(0, 4, 0, 2),
        };
    }

    /// <summary>
    /// 条目的缩略图：图片文件在 → 画缩略图；路径为空 / 文件不在 / 解不出来 → 浅色边框 + "缺图"占位。
    /// **绝不抛异常**（判缺图走 <see cref="GamePoolItem.IsImageMissing"/> 的同一套语义）。
    /// </summary>
    public static FrameworkElement Thumbnail(GamePoolItem item, double size = 34)
    {
        var bitmap = TryLoadImage(item.ResolvedImagePath, size);
        if (bitmap != null)
        {
            return new Image
            {
                Source = bitmap,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        return Placeholder(size);
    }

    /// <summary>
    /// **赛程卡小组件里的填充图**（1.0.18：用户反馈"地图 / 角色图片只有很小一块"）。
    /// 返回的 <see cref="Image"/> 不写死宽高 —— 由调用方把 <c>Width</c> 绑到图片区宽度，
    /// 高度按源图比例（<c>Stretch=Uniform</c>）：宽格子铺满、高格子留边、超出的由图片区裁切。
    /// 解码宽度给足 640 px（原来按 64–110 的缩略图尺寸解码，放大后必糊）。
    /// **缺图 / 路径为空 / 解码失败返回 null**：赛程卡据此把图片区留空，**不画「缺图」**。
    /// 与 <see cref="Thumbnail"/> 分开：游戏信息编辑里的列表缩略图继续保留「缺图」占位。
    /// </summary>
    public static Image? FillImage(GamePoolItem item, double decodePixelWidth = 640)
    {
        ArgumentNullException.ThrowIfNull(item);

        var bitmap = TryLoadImage(item.ResolvedImagePath, decodePixelWidth);
        if (bitmap == null) return null;

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    /// <summary>
    /// **角色全身立绘**（1.0.45）：解码 <see cref="GamePoolItem.ResolvedFullImagePath"/>。
    /// 与 <see cref="FillImage"/> 一样不写死宽高（调用方按展示框缩小），**没有立绘 / 文件缺失 / 解码失败返回 null**
    /// —— 角色选择格据此回退旧图标（<see cref="FillImage"/>），不写「缺图」。
    /// </summary>
    public static Image? FillFullImage(GamePoolItem item, double decodePixelWidth = 0)
    {
        ArgumentNullException.ThrowIfNull(item);

        var bitmap = TryLoadImage(item.ResolvedFullImagePath, decodePixelWidth);
        if (bitmap == null) return null;

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    /// <summary>
    /// 下拉候选里的「空」项专用图标：Resources/NULL.png。
    /// 只用于候选列表，不用于赛程卡 / 地图格 / 角色格本身。
    /// </summary>
    public static FrameworkElement NullImage(double size = 34)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri("pack://application:,,,/Resources/NULL.png", UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return new Image
            {
                Source = bitmap,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
        }
        catch
        {
            return Placeholder(size);
        }
    }

    /// <summary>
    /// 缺图占位（浅色边框 + "缺图"）。**只给游戏信息编辑的列表缩略图、以及下拉候选里的「空」项用**；
    /// 赛程卡的图片区**不再用它**（1.0.18 用户要求：未选择 / 缺图时整块留空，不显示「缺图」）。
    /// </summary>
    public static FrameworkElement Placeholder(double size = 34)
    {
        var border = Brush("EdTextDim", Brushes.Gray);
        return new Border
        {
            Width = size,
            Height = size,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "缺图",
                FontSize = Math.Max(Font("EdFontMicro", 10), size * 0.26),
                Foreground = border,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>按缩略图尺寸解码图片；路径为空 / 文件不在 / 解码失败都返回 null（调用方画占位）。</summary>
    private static BitmapImage? TryLoadImage(string? path, double pixelWidth)
    {
        path = GamePoolImage.Resolve(path);
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            if (!File.Exists(path)) return null;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;   // 立刻解码完，不长期占着文件
            // 0 = 保持原始像素（全身立绘按原尺寸解码，裁切矩形就是源图坐标）。
            if (pixelWidth > 0) bitmap.DecodePixelWidth = (int)Math.Max(1, pixelWidth);
            bitmap.UriSource = new Uri(Path.GetFullPath(path));   // 别忘了 UriKind：绝对路径要按 file:// 解析
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;   // 坏文件 / 非法路径 → 当缺图处理，绝不往上抛
        }
    }
}

/// <summary>
/// 自定义列表里的一行（**不用 `ListBox` + 自定义 `ItemContainerStyle`**：那套模板在本项目里
/// 出过"内容不渲染"的问题，见 <see cref="EditorChrome"/> 的类型注释）。
/// 选中 / 悬停的底色由本类自己画，始终只用既有 `Ed*` 键。
/// </summary>
internal sealed class EditorListRow
{
    private bool _selected;
    private bool _hover;

    public EditorListRow(UIElement content, Action<EditorListRow> onClick)
    {
        Root = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = content,
        };

        Root.MouseEnter += (_, _) => { _hover = true; Paint(); };
        Root.MouseLeave += (_, _) => { _hover = false; Paint(); };
        Root.MouseLeftButtonDown += (_, _) => onClick(this);
        Paint();
    }

    public Border Root { get; }

    /// <summary>这一行对应的模型对象（选中态比对用）。</summary>
    public object? Tag { get; set; }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Paint();
        }
    }

    private void Paint()
    {
        Root.Background = _selected
            ? EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue)
            : _hover ? EditorChrome.Brush("EdPanelHover", Brushes.DimGray) : Brushes.Transparent;

        Root.BorderBrush = _selected ? EditorChrome.Brush("EdAccent", Brushes.SteelBlue) : Brushes.Transparent;
    }
}

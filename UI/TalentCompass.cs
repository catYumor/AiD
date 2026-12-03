using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// **最终天赋图标**：按 Figma「Match Information (1)」里「求生天赋选择」那一块实现的
/// 「角色图居中 + 4 个最终天赋图标分别在上 / 右 / 下 / 左（12 / 3 / 6 / 9 点）」。
///
/// <para>几何（设计坐标，单位 = Figma px）：</para>
/// <list type="bullet">
///   <item>整块 420×360（1.0.78：用户要求"图标向中心收紧"，把 Figma 原本 457×462 里
///         图标到立绘之间的大片留白压掉，块变矮 → 天赋卡整张变矮，"上一步"不再被挤出视野）；</item>
///   <item>角色立绘 189×172，居中（x 115.5 / y 94）——圆角 10；</item>
///   <item>4 个天赋小方块 70×70：上 (175, 0)、右 (350, 145)、下 (175, 290)、左 (0, 145)；</item>
///   <item>选手 ID **叠在立绘下沿**（设计 y 226–266，字号 26，居中）——1.0.78 起 4 个图标
///         已经收紧到立绘旁，立绘下方不再留独立的一行 ID 空间。</item>
/// </list>
///
/// <para>4 个图标对应 <see cref="TalentCatalog"/> 的槽位 1..4（上 / 右 / 下 / 左）。
/// 没选中的图标画成半透明（0.28），选中的全不透明 + 强调色柔光。</para>
///
/// <para>整块用 <see cref="Viewbox"/> 等比缩放，内部所有坐标都是设计坐标 ——
/// 自检量出来的矩形也是缩放后的界面坐标（都用 <see cref="RectInRoot"/> 换算）。</para>
/// </summary>
internal sealed class TalentCompass
{
    // ---------------------------------------------------------------- 设计尺寸（1.0.78 收紧）
    // 原 Figma 块是 457×462：4 个 70×70 图标贴在块的四个边，立绘离图标很远（上下各 75px、
    // 左右各 64px 留白）。用户反馈天赋卡太高、把卡片右上角的「上一步」挤出可视区，要求
    // "把天赋图标向中心收紧" —— 保留立绘 189×172 与图标 70×70 不变，只把图标围成的方块缩小到
    // 420×360（立绘到上下图标 24px、到左右图标 45.5px），块高从 462 降到 360。
    internal const double DesignWidth = 420;
    internal const double DesignHeight = 360;
    internal const double PortraitWidth = 189;
    internal const double PortraitHeight = 172;
    internal const double PortraitX = (DesignWidth - PortraitWidth) / 2;    // 115.5
    internal const double PortraitY = (DesignHeight - PortraitHeight) / 2;  // 94
    internal const double SlotSize = 70;
    internal const double SlotTopX = (DesignWidth - SlotSize) / 2;          // 175
    internal const double SlotSideY = (DesignHeight - SlotSize) / 2;        // 145
    internal const double SlotRightX = DesignWidth - SlotSize;              // 350
    internal const double SlotBottomY = DesignHeight - SlotSize;            // 290

    /// <summary>ID 文字：1.0.78 起叠在立绘下沿（块变矮后立绘下方没有独立空行了）。</summary>
    private const double IdTop = 226;
    private const double IdHeight = 40;
    private const double IdFontSize = 26;

    /// <summary>没选中的图标透明度（选中 = 1.0；悬停 = 0.6）。</summary>
    private const double IdleOpacity = 0.28;
    private const double HoverOpacity = 0.62;

    private readonly Grid _root = new();
    private readonly Canvas _canvas = new() { Width = DesignWidth, Height = DesignHeight };
    private readonly Border _portraitHost;
    private readonly Image _portraitImage;
    private readonly TextBlock _idText;
    private readonly Border _rowHost;
    private readonly Border[] _slotHosts = new Border[TalentCatalog.SlotCount];
    private readonly Image[] _slotImages = new Image[TalentCatalog.SlotCount];
    private readonly bool[] _painted = new bool[TalentCatalog.SlotCount];

    /// <summary>点某个天赋图标（参数 = 槽位 1..4）。界面点击走这里；卡片外面接模型。</summary>
    internal Action<int>? SlotClicked;

    private bool _enabled = true;
    private PlayerCamp _camp = PlayerCamp.Sur;

    public TalentCompass(PlayerCamp camp)
    {
        _camp = camp;

        // 整块等比缩放：内部一律用 Figma 设计坐标。
        // 1.0.76：留 6px 内边距 —— 2×2 四块挨在一起时，12 点 / 6 点方向的图标不会贴着相邻块。
        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            // 2×2 四块挨在一起时，上块的 6 点图标与下块的 12 点图标别贴在一起（1.0.78：收窄到 4）。
            Margin = new Thickness(4),
            Child = _canvas,
        };
        _root.Children.Add(viewbox);
        Root = _root;

        // 角色立绘（189×172，居中，圆角 10）
        _portraitImage = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        _portraitHost = new Border
        {
            Width = PortraitWidth,
            Height = PortraitHeight,
            CornerRadius = new CornerRadius(0),
            ClipToBounds = true,
            Background = null,
            Child = _portraitImage,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetLeft(_portraitHost, PortraitX);
        Canvas.SetTop(_portraitHost, PortraitY);
        _canvas.Children.Add(_portraitHost);

        // 选手 ID：1.0.78 起叠在立绘下沿（块变矮后立绘下方没有独立空行了），
        // 加一点黑色柔光让深色立绘上也读得清。
        _idText = new TextBlock
        {
            Text = string.Empty,
            FontSize = IdFontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = EditorChrome.Brush("EdText", Brushes.White),
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 6,
                ShadowDepth = 0,
                Opacity = 0.9,
            },
        };
        Canvas.SetLeft(_idText, 0);
        Canvas.SetTop(_idText, IdTop);
        _idText.Width = DesignWidth;
        _idText.Height = IdHeight;
        _idText.TextWrapping = TextWrapping.NoWrap;
        _canvas.Children.Add(_idText);

        // 4 个天赋图标（上 / 右 / 下 / 左 = 槽位 1..4）
        for (int i = 0; i < TalentCatalog.SlotCount; i++)
        {
            int slot = i + 1;

            var image = new Image
            {
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = IdleOpacity,
            };
            var host = new Border
            {
                Width = SlotSize,
                Height = SlotSize,
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = image,
            };
            // 注意：事件委托里不要直接用 for 的循环变量 i —— C# 里 `for (int i...)` 的 i 只有一个变量，
            // 闭包全部共享它，构造结束后 i 恒为 4，鼠标一移上来就会 `_painted[4]` 越界（1.0.76b 修）。
            int index = i;
            host.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (!_enabled) return;
                SlotClicked?.Invoke(slot);
            };
            host.MouseEnter += (_, _) => { if (_enabled && !_painted[index]) image.Opacity = HoverOpacity; };
            host.MouseLeave += (_, _) => { if (!_painted[index]) image.Opacity = IdleOpacity; };

            PlaceSlot(host, slot);
            _slotHosts[i] = host;
            _slotImages[i] = image;
            _canvas.Children.Add(host);
        }

        // 探针用：4 个图标外接框（透明，不参与观感）
        _rowHost = new Border
        {
            Width = DesignWidth,
            Height = SlotBottomY + SlotSize - 0,
            Background = null,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        Canvas.SetLeft(_rowHost, 0);
        Canvas.SetTop(_rowHost, 0);
        _canvas.Children.Insert(0, _rowHost);

        ApplyIcons();
        ApplyPainted(1, false);
    }

    /// <summary>这一块的内容（塞进卡片 / 格子）。</summary>
    public FrameworkElement Root { get; }

    /// <summary>探针 / 自检用：块的实际宽度。</summary>
    internal double BlockWidthForProbe => _root.ActualWidth;

    /// <summary>探针 / 自检用：画着几个图标（恒为 4）。</summary>
    internal int BoxCount => _slotHosts.Length;

    /// <summary>探针 / 自检用：当前显示的立绘控件。</summary>
    internal Image? PortraitImageForProbe => _portraitHost.Visibility == Visibility.Visible ? _portraitImage : null;

    /// <summary>探针 / 自检用：选手 ID 那行文字。</summary>
    internal TextBlock PlayerIdTextForProbe => _idText;

    /// <summary>探针 / 自检用：立绘矩形（块坐标）。</summary>
    internal Rect PortraitRectForProbe => RectInRoot(_portraitHost);

    /// <summary>探针 / 自检用：ID 文字矩形（块坐标）。</summary>
    internal Rect PlayerIdRectForProbe => RectInRoot(_idText);

    /// <summary>探针 / 自检用：4 个图标的外接矩形（块坐标）。</summary>
    internal Rect TalentRowRectForProbe
    {
        get
        {
            Rect result = Rect.Empty;
            foreach (Border host in _slotHosts)
            {
                Rect rect = RectInRoot(host);
                if (rect.IsEmpty) continue;
                result = result.IsEmpty ? rect : Rect.Union(result, rect);
            }
            return result;
        }
    }

    /// <summary>探针 / 自检用：第 <paramref name="index"/> 个（0 起）图标矩形。</summary>
    internal Rect BoxRectForProbe(int index)
        => index >= 0 && index < _slotHosts.Length ? RectInRoot(_slotHosts[index]) : Rect.Empty;

    /// <summary>探针 / 自检用：第 <paramref name="slot"/> 个图标现在是不是画成选中了。</summary>
    internal bool IsPainted(int slot) => slot >= 1 && slot <= _painted.Length && _painted[slot - 1];

    /// <summary>探针 / 自检用：第 <paramref name="slot"/> 个图标加载出来的图（缺图 = null）。</summary>
    internal ImageSource? IconSourceForProbe(int slot)
        => slot >= 1 && slot <= _slotImages.Length ? _slotImages[slot - 1].Source : null;

    /// <summary>探针 / 自检用：点一下某个图标（与界面点击同一条路）。</summary>
    internal void ClickBox(int slot)
    {
        if (slot >= 1 && slot <= TalentCatalog.SlotCount) SlotClicked?.Invoke(slot);
    }

    /// <summary>探针 / 自检用：图标当前画出来的透明度（0.28 未选 / 0.62 悬停 / 1.0 选中）。</summary>
    internal double IconOpacityForProbe(int slot)
        => slot >= 1 && slot <= _slotImages.Length ? _slotImages[slot - 1].Opacity : 0;

    /// <summary>探针 / 自检用：这块罗盘当前是否可点（卡片被锁/禁用时不可点）。</summary>
    internal bool EnabledForProbe => _enabled;

    /// <summary>
    /// 探针 / 自检用：模拟鼠标移入 / 移出某个图标，返回抛出的异常（null = 正常）。
    /// 1.0.76b：专门用来抓「事件委托里捕获 for 循环变量 → 鼠标一移上去就 IndexOutOfRange」这类崩溃。
    /// </summary>
    internal Exception? HoverForProbe(int slot, bool enter)
    {
        if (slot < 1 || slot > _slotHosts.Length) return new ArgumentOutOfRangeException(nameof(slot));
        try
        {
            Border host = _slotHosts[slot - 1];
            var args = new System.Windows.Input.MouseEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = enter ? UIElement.MouseEnterEvent : UIElement.MouseLeaveEvent,
                Source = host,
            };
            host.RaiseEvent(args);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>换阵营（求生 / 监管）：重新加载 4 张图标。</summary>
    internal void SetCamp(PlayerCamp camp)
    {
        if (_camp == camp) return;
        _camp = camp;
        ApplyIcons();
    }

    /// <summary>设选手 ID（空串 = 不显示）。</summary>
    internal void SetPlayerId(string playerId)
    {
        _idText.Text = playerId ?? string.Empty;
        _idText.Visibility = string.IsNullOrEmpty(playerId) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>设立绘（null = 留空，不画占位 / 不写「缺图」）。</summary>
    internal void SetPortrait(BitmapSource? source)
    {
        _portraitImage.Source = source;
        _portraitHost.Visibility = source == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>按模型画 4 个图标（没选 = 半透明，选中 = 全亮 + 柔光）。</summary>
    internal void SetPainted(IReadOnlyCollection<int>? slots)
    {
        var set = slots == null ? new HashSet<int>() : new HashSet<int>(slots);
        for (int slot = 1; slot <= TalentCatalog.SlotCount; slot++) ApplyPainted(slot, set.Contains(slot));
    }

    /// <summary>「上一步」清界面：全部画成没选（模型不动）。</summary>
    internal void ClearVisuals()
    {
        for (int slot = 1; slot <= TalentCatalog.SlotCount; slot++) ApplyPainted(slot, false);
    }

    /// <summary>跟随卡片锁定 / 解锁（锁定后不响应点击，整体变淡）。</summary>
    internal void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _root.Opacity = enabled ? 1.0 : 0.6;
        foreach (var host in _slotHosts) host.IsEnabled = enabled;
    }

    private void ApplyIcons()
    {
        for (int slot = 1; slot <= TalentCatalog.SlotCount; slot++)
        {
            _slotImages[slot - 1].Source = TalentIcons.Get(_camp, slot);
            _slotImages[slot - 1].Opacity = _painted[slot - 1] ? 1.0 : IdleOpacity;
        }
    }

    private void ApplyPainted(int slot, bool painted)
    {
        int index = slot - 1;
        if (index < 0 || index >= _painted.Length) return;

        _painted[index] = painted;
        var image = _slotImages[index];

        image.Opacity = painted ? 1.0 : IdleOpacity;
        image.Effect = painted
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = ((SolidColorBrush)EditorChrome.Brush("EdAccent", Brushes.SteelBlue)).Color,
                BlurRadius = 26,
                ShadowDepth = 0,
                Opacity = 0.85,
            }
            : null;
    }

    private static void PlaceSlot(FrameworkElement host, int slot)
    {
        (double x, double y) = slot switch
        {
            1 => (SlotTopX, 0),
            2 => (SlotRightX, SlotSideY),
            3 => (SlotTopX, SlotBottomY),
            4 => (0, SlotSideY),
            _ => (SlotTopX, 0),
        };
        Canvas.SetLeft(host, x);
        Canvas.SetTop(host, y);
    }

    private Rect RectInRoot(FrameworkElement element)
    {
        try
        {
            if (element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0) return Rect.Empty;
            GeneralTransform transform = element.TransformToAncestor(_root);
            return transform.TransformBounds(new Rect(element.RenderSize));
        }
        catch
        {
            return Rect.Empty;
        }
    }
}

/// <summary>
/// 最终天赋图标资源（1.0.76）：从 exe 内嵌的 <c>Resources\talents\*.png</c> 解码，按阵营 + 槽位缓存。
/// </summary>
internal static class TalentIcons
{
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.Ordinal);
    private static readonly object CacheLock = new();

    internal static BitmapSource? Get(PlayerCamp camp, int slot)
    {
        string asset = TalentCatalog.AssetName(camp, slot);
        if (asset.Length == 0) return null;

        lock (CacheLock)
        {
            if (Cache.TryGetValue(asset, out var cached)) return cached;
            var image = Load(asset);
            Cache[asset] = image;
            return image;
        }
    }

    private static BitmapSource? Load(string asset)
    {
        try
        {
            var assembly = typeof(TalentIcons).Assembly;

            // 逻辑资源名 = 默认命名空间 + 文件夹 + 文件名（csproj 的 RootNamespace 是 EsportsDirector，
            // 不是 AssemblyName 的 AiD）；这里按后缀找，改名 / 换命名空间都不用再同步。
            string suffix = $".Resources.talents.{asset}.png";
            string? name = assembly.GetManifestResourceNames()
                .FirstOrDefault(candidate => candidate.EndsWith(suffix, StringComparison.Ordinal));
            if (name == null) return null;

            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}

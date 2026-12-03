using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 简易色板：色相条 + 饱和度/明度方块 + HEX 输入 + RGB 三个数字框。
///
/// **为什么全是代码构造、而且只用 TextBlock / TextBox / Button / Border / Image**：
/// 这个项目里代码构造的对话框曾经出现过「CheckBox 的内容与自定义模板内容都不渲染」的怪事
/// （见 docs/DEVELOPMENT.md §14 的 0.3.1 条，三次尝试的 PNG sha256 完全一致），
/// 换成 Button + 文字才恢复正常。所以这里刻意避开 CheckBox 与自定义 ControlTemplate，
/// 用渲染行为确定的基础控件。（自检钩子：--screenshot --color-dialog 会把它拍下来验收。）
/// </summary>
public sealed class ColorPickerDialog : Window
{
    private const int SvSize = 180;      // 饱和度/明度方块边长（像素）
    private const int HueHeight = 14;    // 色相条高度

    private readonly Image _svImage;
    private readonly WriteableBitmap _svBitmap;
    private readonly Grid _svMarker;
    private readonly Border _hueMarker;
    private readonly Grid _hueGrid;

    private readonly Border _previewSwatch;
    private readonly TextBox _hexBox;
    private readonly TextBox[] _rgbBoxes = new TextBox[3];
    private readonly TextBlock _hint;
    private readonly Grid _header;
    private readonly Button _close;

    private double _hue;
    private double _saturation = 1;
    private double _value = 1;
    private bool _syncing;   // 防止"改控件 → 改值 → 又改控件"的循环

    internal ColorPickerDialog(string? initialHex)
    {
        Title = "选择队伍主题色";

        // 与控制台 / 编辑弹窗同一套无边框 chrome：没有系统标题栏，右上角是自绘 X。
        // 1.0.72（用户要求「所有二级窗口都要可以调整大小」）：色板也改成**可缩放** ——
        // 初始尺寸仍按内容算（SizeToContent），显示后切 Manual；缩小时内容出现细滚动条。
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChromeHelper.Attach(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        MinWidth = 480;
        MinHeight = 480;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("EdWindowBg", Brushes.Black);
        Foreground = Brush("EdText", Brushes.White);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = EditorChrome.Font("EdFontBody", 12);

        if (PreMatchColor.TryParse(initialHex, out var start)) Color = start;
        else Color = Colors.White;

        // 根元素不带 Margin：SizeToContent 会把根内容的 Margin 计两次（§14 的 0.3.1 记录），
        // 四周留白一律用内层 Border 的 Padding 表达。顶部 36px 是标题 / 拖动区（不放背景条）。
        //
        // 1.0.0 第三段 C3：**背景圆角 10** 与主窗口 / 控制台同一档 ——
        // 外面一层 8px 的留白（窗口自身的深色底），里面才是圆角的 EdPanelBg 面板；
        // 按钮走既有 EdButton / EdAccentButton / EdToolButton 模板（圆角 7）。
        var chromeRoot = new Grid { Background = Brush("EdWindowBg", Brushes.Black) };
        chromeRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chromeRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _header = EditorChrome.WindowHeader(this, "选择队伍主题色", out _close);
        chromeRoot.Children.Add(_header);

        var edge = new Border { Padding = new Thickness(8) };
        Grid.SetRow(edge, 1);
        chromeRoot.Children.Add(edge);
        var root = new Border
        {
            Padding = new Thickness(16),
            Background = Brush("EdPanelBg", Brushes.Black),
            BorderBrush = Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
        };
        var panel = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        scroll.Content = panel;
        root.Child = scroll;
        edge.Child = root;

        panel.Children.Add(new TextBlock
        {
            Text = "点击色相条选颜色，拖动方块调整饱和度/明度；也可以直接填 HEX 或 RGB。",
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
            Margin = new Thickness(0, 0, 0, 12),
        });

        // ---------------- 中间那条：方块 + 色相条 + 预览 ----------------
        var middle = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _svBitmap = new WriteableBitmap(SvSize, SvSize, 96, 96, PixelFormats.Bgra32, null);
        _svImage = new Image
        {
            Source = _svBitmap,
            Width = SvSize,
            Height = SvSize,
            Stretch = Stretch.Fill,
            Cursor = Cursors.Cross,
        };
        _svImage.MouseLeftButtonDown += (_, e) => { _svImage.CaptureMouse(); PickSv(e.GetPosition(_svImage)); };
        _svImage.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) PickSv(e.GetPosition(_svImage)); };
        _svImage.MouseLeftButtonUp += (_, _) => _svImage.ReleaseMouseCapture();

        // 选区指示器：**一黑一白两个嵌套的小方框**（老做法，已回退 0.3.4 那条"2px 白线"）。
        // 白底看得见外圈黑框、黑底看得见内圈白框、红/蓝等彩色底两层都看得见 ——
        // 这就是"在任何底色上都看得见"的写法。形态：13×13 的黑框 + 贴在其内侧的 9×9 白框，
        // 中间 5×5 留空，露出方块本身的颜色。
        // 尺寸固定，位置由 SyncFromColor 给出的 Margin（左/上）决定。
        _svMarker = new Grid
        {
            Width = 13,
            Height = 13,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        _svMarker.Children.Add(new Border
        {
            Width = 13,
            Height = 13,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Black,
            Background = Brushes.Transparent,
            SnapsToDevicePixels = true,
        });
        _svMarker.Children.Add(new Border
        {
            Width = 9,
            Height = 9,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.White,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
        });

        var svGrid = new Grid { Width = SvSize, Height = SvSize };
        svGrid.Children.Add(new Border
        {
            BorderBrush = Brush("EdBorder", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Child = _svImage,
        });
        svGrid.Children.Add(_svMarker);
        Grid.SetColumn(svGrid, 0);
        middle.Children.Add(svGrid);

        _hueGrid = new Grid
        {
            Width = 22,
            Height = SvSize,
            Margin = new Thickness(14, 0, 14, 0),
            Cursor = Cursors.Hand,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 1),
                EndPoint = new Point(0.5, 0),
                GradientStops =
                {
                    new GradientStop(Colors.Red, 0.0),
                    new GradientStop(Colors.Yellow, 1.0 / 6),
                    new GradientStop(Colors.Lime, 2.0 / 6),
                    new GradientStop(Colors.Cyan, 3.0 / 6),
                    new GradientStop(Colors.Blue, 4.0 / 6),
                    new GradientStop(Colors.Magenta, 5.0 / 6),
                    new GradientStop(Colors.Red, 1.0),
                },
            },
        };
        var hueBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Width = 12,
            CornerRadius = new CornerRadius(0),
            // 不描边：用户指出"两头是圆的黑色形状"就是这条 1px 边框（宽 12 + 半径 6 = 胶囊轮廓）。
            // 彩虹本身保留（它自身的圆角不变），只去掉那圈黑描边。
            BorderBrush = null,
            BorderThickness = new Thickness(0),
            Child = new Border
            {
                CornerRadius = new CornerRadius(0),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0.5, 1),
                    EndPoint = new Point(0.5, 0),
                    GradientStops =
                    {
                        new GradientStop(Colors.Red, 0.0),
                        new GradientStop(Colors.Yellow, 1.0 / 6),
                        new GradientStop(Colors.Lime, 2.0 / 6),
                        new GradientStop(Colors.Cyan, 3.0 / 6),
                        new GradientStop(Colors.Blue, 4.0 / 6),
                        new GradientStop(Colors.Magenta, 5.0 / 6),
                        new GradientStop(Colors.Red, 1.0),
                    },
                },
            },
        };
        // 色相条游标：**一条横贯色相条的纯白横条**（撑满色相条宽度 22、厚 4px、方角、纯白）。
        // 白椭圆 / 白边黑心的圆角小框（胶囊）都已删除；不要黑边、不要圆角、不要椭圆。
        // 宽度靠 HorizontalAlignment=Stretch 自动等于色相条区域的宽度，所以 SyncFromColor 里只给"上边距"。
        _hueMarker = new Border
        {
            Height = 4,
            Background = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        _hueGrid.Children.Add(hueBar);
        _hueGrid.Children.Add(_hueMarker);
        _hueGrid.MouseLeftButtonDown += (_, e) => { _hueGrid.CaptureMouse(); PickHue(e.GetPosition(_hueGrid)); };
        _hueGrid.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) PickHue(e.GetPosition(_hueGrid)); };
        _hueGrid.MouseLeftButtonUp += (_, _) => _hueGrid.ReleaseMouseCapture();
        Grid.SetColumn(_hueGrid, 1);
        middle.Children.Add(_hueGrid);

        var right = new StackPanel { Width = 150 };
        _previewSwatch = new Border
        {
            Height = 52,
            CornerRadius = new CornerRadius(0),
            BorderBrush = Brush("EdBorder", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10),
        };
        right.Children.Add(_previewSwatch);

        right.Children.Add(new TextBlock { Text = "HEX", Opacity = 0.75, Margin = new Thickness(0, 0, 0, 2) });
        // 输入框也走既有的 EdTextBox 模板：背景圆角 10、边框 / 文字色全部取自 Ed* 键
        //（1.0.0 第三段 C3：背景 10 是全应用同一档，连这个对话框里的输入框也不留直角）。
        _hexBox = new TextBox
        {
            Style = Application.Current?.TryFindResource("EdTextBox") as Style,
            Padding = new Thickness(6, 4, 6, 4),
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            CaretBrush = Brush("EdText", Brushes.White),
            FontFamily = new FontFamily("Consolas"),
            Text = "#FFFFFF",
        };
        _hexBox.LostFocus += (_, _) => ApplyHexBox();
        _hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyHexBox(); };
        right.Children.Add(_hexBox);

        // RGB 三个数字框：**没有中文标签**（用户 0.3.4 要求删掉「红色 / 绿色 / 蓝色」），
        // 只留单字母 R / G / B 用来区分顺序。
        string[] labels = ["R", "G", "B"];
        for (int i = 0; i < 3; i++)
        {
            var line = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock { Text = labels[i], Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 0);
            line.Children.Add(label);

            var box = new TextBox
            {
                Style = Application.Current?.TryFindResource("EdTextBox") as Style,
                Padding = new Thickness(6, 3, 6, 3),
                Background = Brush("EdTrack", Brushes.Black),
                Foreground = Brush("EdText", Brushes.White),
                CaretBrush = Brush("EdText", Brushes.White),
                FontFamily = new FontFamily("Consolas"),
                TextAlignment = TextAlignment.Right,
            };
            int captured = i;
            box.LostFocus += (_, _) => ApplyRgbBoxes(captured);
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyRgbBoxes(captured); };
            Grid.SetColumn(box, 1);
            line.Children.Add(box);

            _rgbBoxes[i] = box;
            right.Children.Add(line);
        }

        Grid.SetColumn(right, 2);
        middle.Children.Add(right);
        panel.Children.Add(middle);

        _hint = new TextBlock { Opacity = 0.7, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        panel.Children.Add(_hint);

        // ---------------- 按钮 ----------------
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
        };

        var ok = new Button { Content = "确定", Padding = new Thickness(16, 5, 16, 5), IsDefault = true };
        ApplyStyle(ok, "EdAccentButton");
        ok.Click += (_, _) =>
        {
            if (!PreMatchColor.TryParse(_hexBox.Text, out _)) ApplyHexBox();
            if (!PreMatchColor.TryParse(_hexBox.Text, out var parsed))
            {
                _hint.Text = "HEX 不合法，请用 #RRGGBB 或 #RGB。";
                return;
            }

            Color = parsed;
            Result = PreMatchColor.ToHex(parsed);
            DialogResult = true;
            Close();
        };

        var cancel = new Button { Content = "取消", Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        ApplyStyle(cancel, "EdToolButton");
        cancel.Click += (_, _) => { DialogResult = false; Close(); };

        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = chromeRoot;
        Loaded += (_, _) =>
        {
            // 先让内容量出初始尺寸（色板方块 180 + 色相条 + 右侧 HEX/RGB），再切成 Manual ——
            // 之后用户可以自由拖动边框；窗口放大不改变色板控件本身的像素尺寸。
            if (SizeToContent != SizeToContent.Manual)
            {
                double width = Math.Max(MinWidth, ActualWidth);
                double height = Math.Max(MinHeight, ActualHeight);
                SizeToContent = SizeToContent.Manual;
                Width = width;
                Height = height;
            }
        };
        SyncFromColor();
    }

    /// <summary>对话框最终选中的颜色（用户取消时为 null）。</summary>
    public string? Result { get; private set; }

    /// <summary>当前颜色（拖动过程中实时变化）。</summary>
    public Color Color { get; private set; } = Colors.White;

    /// <summary>探针 / 自检用：右上角无边框 X。</summary>
    internal Button CloseButtonForProbe => _close;

    /// <summary>探针 / 自检用：顶部可拖动的标题区。</summary>
    internal Grid DragHandleForProbe => _header;

    /// <summary>弹出色板；用户取消时返回 null。</summary>
    public static string? Pick(Window? owner, string? initialHex)
    {
        var dialog = new ColorPickerDialog(initialHex);
        if (owner != null && owner.IsLoaded) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    // ================================================================ 交互

    private void PickSv(Point point)
    {
        _saturation = Math.Clamp(point.X / SvSize, 0, 1);
        _value = Math.Clamp(1 - (point.Y / SvSize), 0, 1);
        Color = PreMatchColor.FromHsv(_hue, _saturation, _value);
        SyncFromColor();
    }

    private void PickHue(Point point)
    {
        // 不把 _hue 反推回去：最底部是 360，而 360 与 0 是同一个颜色（纯红），
        // 反推会把它变成 0 → 游标跳回顶部。（见 SyncFromColor 的 recomputeHsv 参数说明）
        _hue = Math.Clamp(point.Y / SvSize, 0, 1) * 360;
        Color = PreMatchColor.FromHsv(_hue, _saturation, _value);
        SyncFromColor(recomputeHsv: false);
    }

    /// <summary>把 HEX 框里的文字应用成当前颜色（非法就提示，不改颜色）。</summary>
    private void ApplyHexBox()
    {
        if (_syncing) return;
        if (!PreMatchColor.TryParse(_hexBox.Text, out var parsed))
        {
            _hint.Text = $"「{_hexBox.Text}」不是合法的 HEX（用 #RRGGBB 或 #RGB）。";
            SyncFromColor();
            return;
        }

        Color = parsed;
        SyncFromColor();
    }

    /// <summary>把 RGB 三个框里的数字应用成当前颜色（非法的那一路保持原值）。</summary>
    private void ApplyRgbBoxes(int changedIndex)
    {
        if (_syncing) return;

        var channels = new byte[3];
        channels[0] = Color.R;
        channels[1] = Color.G;
        channels[2] = Color.B;

        for (int i = 0; i < 3; i++)
        {
            if (i == changedIndex)
            {
                if (!byte.TryParse(_rgbBoxes[i].Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte value))
                {
                    _hint.Text = $"「{_rgbBoxes[i].Text}」不是 0-255 的整数。";
                    SyncFromColor();
                    return;
                }

                channels[i] = value;
            }
        }

        Color = Color.FromRgb(channels[0], channels[1], channels[2]);
        SyncFromColor();
    }

    /// <summary>把当前颜色同步到所有控件（方块位图只在色相变化时重画）。</summary>
    /// <param name="recomputeHsv">
    /// true = 从 <see cref="Color"/> 反推 HSV（HEX/RGB 输入、初始化时用）；
    /// false = 保留调用方刚设好的 <c>_hue</c>/<c>_saturation</c>/<c>_value</c>（拖动色相条/方块时用）。
    ///
    /// 为什么需要这个开关：**0 与 360 是同一个颜色**（纯红）。拖到色相条最底部时 `_hue = 360`，
    /// 而 <c>FromHsv</c> 内部会 `hue % 360` 折成 0；若这里再从颜色反推出 0，游标就会**跳回顶部**。
    /// 同理拖到最顶部时也无从分辨 0 与 360 —— 所以拖动路径必须让 `_hue` 自己说了算。
    /// </param>
    private void SyncFromColor(bool recomputeHsv = true)
    {
        _syncing = true;
        try
        {
            if (recomputeHsv)
            {
                var (h, s, v) = PreMatchColor.ToHsv(Color);
                _hue = h;

            // 纯黑/纯灰没有色相信息，保留原来的色相，免得用户一拖明度条色相就跳
            if (s > 0.0001) _saturation = s;
                _value = v;
            }

            RebuildSvBitmap();

            // 黑白方框游标：中心对齐当前饱和度/明度（横轴 = 饱和度、纵轴 = 明度），夹在方块内
            _svMarker.Margin = new Thickness(
                Math.Clamp(_saturation * SvSize - _svMarker.Width / 2, 0, SvSize - _svMarker.Width),
                Math.Clamp((1 - _value) * SvSize - _svMarker.Height / 2, 0, SvSize - _svMarker.Height),
                0, 0);

            // 白色横条游标：中线对齐当前色相位置，夹在色相条内
            _hueMarker.Margin = new Thickness(
                0,
                Math.Clamp(_hue / 360 * SvSize - _hueMarker.Height / 2, 0, SvSize - _hueMarker.Height),
                0, 0);

            _previewSwatch.Background = new SolidColorBrush(Color);
            _hexBox.Text = PreMatchColor.ToHex(Color);
            _rgbBoxes[0].Text = Color.R.ToString(CultureInfo.InvariantCulture);
            _rgbBoxes[1].Text = Color.G.ToString(CultureInfo.InvariantCulture);
            _rgbBoxes[2].Text = Color.B.ToString(CultureInfo.InvariantCulture);
            _hint.Text = $"当前颜色 {PreMatchColor.ToHex(Color)}　（队伍主题色）";
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>重画饱和度/明度方块：横轴 = 饱和度、纵轴 = 明度，色相取当前值。</summary>
    private void RebuildSvBitmap()
    {
        int stride = SvSize * 4;
        var pixels = new byte[stride * SvSize];

        for (int y = 0; y < SvSize; y++)
        {
            double value = 1 - (double)y / (SvSize - 1);
            for (int x = 0; x < SvSize; x++)
            {
                double saturation = (double)x / (SvSize - 1);
                var color = PreMatchColor.FromHsv(_hue, saturation, value);
                int offset = y * stride + x * 4;
                pixels[offset] = color.B;       // BGRA
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = 255;
            }
        }

        _svBitmap.WritePixels(new Int32Rect(0, 0, SvSize, SvSize), pixels, stride, 0);
    }

    private static void ApplyStyle(Button button, string styleKey)
    {
        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
    }

    private static Brush Brush(string key, Brush fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? fallback;
}

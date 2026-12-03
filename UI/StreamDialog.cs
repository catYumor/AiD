using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 推流地址输入框。给平台推流用，所以按国内平台的格式迁就：
/// 多数平台给的是「服务器地址」+「串流密钥」两段，也有的直接给一整条 URL，两种都接受。
/// 1.0.93 起多一个「推流延迟」：X 分 X 秒两个输入框，校验规则全在 <see cref="StreamDelay"/> 里。
/// </summary>
public sealed class StreamDialog : Window
{
    private readonly TextBox _urlBox;
    private readonly TextBox _keyBox;
    private readonly TextBox _delayMinutesBox;
    private readonly TextBox _delaySecondsBox;
    private readonly TextBox _bitrateBox;
    private readonly TextBlock _delayHint;
    private readonly TextBlock _bitrateHint;
    private readonly Button _insecureButton;
    private readonly Button _start;
    private readonly Grid _header;
    private readonly Button _close;
    private readonly int _estimateBitrateKbps;
    private bool _skipTlsVerify;
    private bool _delayValid = true;
    private bool _bitrateValid = true;

    internal StreamDialog(string? lastUrl, int lastDelaySeconds = 0, int estimateBitrateKbps = 0,
        int? bitrateKbpsOverride = null)
    {
        Title = "推流到平台";
        _estimateBitrateKbps = estimateBitrateKbps <= 0 ? 6000 : estimateBitrateKbps;

        // 与控制台 / 编辑弹窗同一套无边框 chrome：没有系统标题栏，右上角是自绘 X。
        // 1.0.72（用户要求「所有二级窗口都要可以调整大小」）：弹窗从固定尺寸改成**可缩放** ——
        // 初始高度仍按内容算（SizeToContent.Height），显示后切 Manual，用户就能自由拖边框；
        // 高度不够时表单区出现细滚动条，底部「开始推流 / 取消」始终钉在面板底部。
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChromeHelper.Attach(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        // 宽度固定起步 700（文案换行要好看），最小 560×420；高度由内容决定（见上面的注释）。
        Width = 700;
        MinWidth = 560;
        MinHeight = 420;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("EdWindowBg", Brushes.Black);
        Foreground = Brush("EdText", Brushes.White);

        // 注意：窗口根内容的 Margin 会被 SizeToContent 记两次 —— WPF 用「内容期望尺寸（含 Margin）」
        // 当客户区大小，而布局又扣掉一次 Margin，结果底部正好缺一条 Margin 的高度（按钮被切一半）。
        // 所以四周留白用内层 Border 的 Padding 表达，根元素自己不带 Margin。
        var root = new Grid { Background = Brush("EdWindowBg", Brushes.Black) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 顶部只有标题与右上角无边框 X；没有背景条、没有下边框，不画第二条"标题栏"。
        _header = EditorChrome.WindowHeader(this, "推流到平台", out _close);
        root.Children.Add(_header);

        // 深色圆角面板（圆角 10）：外层 8px 留白是窗口自身的深色底。
        var edge = new Border { Padding = new Thickness(8) };
        var card = new Border
        {
            Padding = new Thickness(16),
            Background = Brush("EdPanelBg", Brushes.Black),
            BorderBrush = Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
        };
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        var panel = new StackPanel();
        scroll.Content = panel;
        cardGrid.Children.Add(scroll);
        card.Child = cardGrid;
        edge.Child = card;
        Grid.SetRow(edge, 1);
        root.Children.Add(edge);

        panel.Children.Add(new TextBlock
        {
            Text = "把本程序的输出（合成画面 + 混音）推给平台",
            FontSize = EditorChrome.Font("EdFontTitle", 15),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        });

        panel.Children.Add(new TextBlock
        {
            Text = "B 站 / 抖音 / 虎牙等：填平台给的「服务器地址」，密钥填在下面（也可以把两段拼成一整条粘在上面）\n" +
                   "YouTube / Twitch：直接粘完整地址，例如 rtmps://a.rtmp.youtube.com/live2/你的串流密钥\n" +
                   "提示：rtmps:// 走 TLS（通常 443 端口），能绕过对 1935 端口的封锁。",
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            LineHeight = EditorChrome.Font("EdLineBody", 17.64),
            LineStackingStrategy = System.Windows.LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        });

        panel.Children.Add(new TextBlock { Text = "推流地址", Margin = new Thickness(0, 0, 0, 4) });
        _urlBox = new TextBox
        {
            Text = lastUrl ?? string.Empty,
            Padding = new Thickness(6, 4, 6, 4),
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            CaretBrush = Brush("EdText", Brushes.White),
            FontFamily = new FontFamily("Consolas"),
        };
        panel.Children.Add(_urlBox);

        panel.Children.Add(new TextBlock { Text = "串流密钥（有些平台分开给；已经拼在上面就留空）", Margin = new Thickness(0, 12, 0, 4) });
        _keyBox = new TextBox
        {
            Padding = new Thickness(6, 4, 6, 4),
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            CaretBrush = Brush("EdText", Brushes.White),
            FontFamily = new FontFamily("Consolas"),
        };
        panel.Children.Add(_keyBox);

        // ---------------------------------------------------------------- 推流码率（手动覆盖）
        panel.Children.Add(new TextBlock
        {
            Text = "视频码率（kbps；留空 = 自动随推流帧率）",
            Margin = new Thickness(0, 12, 0, 4),
        });
        var bitrateRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _bitrateBox = MakeNumberBox(string.Empty, 96, maxLength: 5);
        _bitrateBox.Text = bitrateKbpsOverride?.ToString() ?? string.Empty;
        bitrateRow.Children.Add(_bitrateBox);
        bitrateRow.Children.Add(new TextBlock
        {
            Text = "kbps",
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(bitrateRow);
        _bitrateHint = new TextBlock
        {
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        panel.Children.Add(_bitrateHint);
        _bitrateBox.TextChanged += (_, _) => UpdateBitrateValidation();

        // ---------------------------------------------------------------- 推流延迟（1.0.93）
        // 用户需求原话：「在开始推流页面里，多一个 X 分钟 X 秒的输入框输入推流延迟，做输入合法性检验」。
        // 校验规则集中在 Core/StreamDelay.cs（对话框与 sink 共用一份），这里只做界面与提示。
        panel.Children.Add(new TextBlock
        {
            Text = "推流延迟（观众看到的画面比现场晚；两项都留空或填 0 = 不延迟）",
            Margin = new Thickness(0, 12, 0, 4),
        });

        var delayRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _delayMinutesBox = MakeNumberBox((lastDelaySeconds / 60).ToString());
        _delaySecondsBox = MakeNumberBox((lastDelaySeconds % 60).ToString());
        _delayHint = new TextBlock
        {
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };

        delayRow.Children.Add(_delayMinutesBox);
        delayRow.Children.Add(new TextBlock { Text = "分", Margin = new Thickness(6, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        delayRow.Children.Add(_delaySecondsBox);
        delayRow.Children.Add(new TextBlock { Text = "秒", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(delayRow);
        panel.Children.Add(_delayHint);

        _delayMinutesBox.TextChanged += (_, _) => UpdateDelayValidation();
        _delaySecondsBox.TextChanged += (_, _) => UpdateDelayValidation();

        // 输入框沿用全局 EdTextBox（圆角 10、深色底、细边框），不再吃系统默认的白边输入框模板。
        if (Application.Current?.TryFindResource("EdTextBox") is Style textBoxStyle)
        {
            _urlBox.Style = textBoxStyle;
            _keyBox.Style = textBoxStyle;
        }

        // 标签用独立的 TextBlock 而不是 CheckBox.Content：默认 CheckBox 模板在这套深色主题下
        // 不把 Content 画出来（实测只有方框、没有文字），TextBlock 的渲染则是确定的。
        // 用 Button + 文字表示开关（本项目惯用做法，如主界面的「监听：关/开」）。
        // 这个对话框里 CheckBox 的文字与自定义模板的内容都不渲染（实测多次），按钮文字则稳定渲染。
        _insecureButton = new Button
        {
            Content = "跳过 TLS 证书校验：关",
            Foreground = Brushes.White,
            Padding = new Thickness(12, 5, 12, 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 14, 0, 0),
        };
        if (Application.Current?.TryFindResource("EdToolButton") is Style buttonStyle) _insecureButton.Style = buttonStyle;
        _insecureButton.Click += (_, _) =>
        {
            _skipTlsVerify = !_skipTlsVerify;
            _insecureButton.Content = _skipTlsVerify ? "跳过 TLS 证书校验：开" : "跳过 TLS 证书校验：关";
        };
        panel.Children.Add(_insecureButton);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };

        _start = new Button { Content = "开始推流", Padding = new Thickness(14, 5, 14, 5), IsDefault = true };
        ApplyStyle(_start, "EdAccentButton");
        _start.Click += (_, _) => { BuildUrl(); };

        var cancel = new Button { Content = "取消", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        ApplyStyle(cancel, "EdToolButton");
        cancel.Click += (_, _) => { Url = null; Close(); };

        buttons.Children.Add(_start);
        buttons.Children.Add(cancel);
        // 1.0.72：按钮钉在面板底部（不随表单滚动），窗口拉高时表单区变高、按钮仍在最下面。
        Grid.SetRow(buttons, 1);
        cardGrid.Children.Add(buttons);

        Content = root;
        Loaded += (_, _) =>
        {
            // 先让内容量出初始高度，再切成 Manual —— 之后用户拖边框就是自由缩放。
            if (SizeToContent != SizeToContent.Manual)
            {
                double height = ActualHeight;
                SizeToContent = SizeToContent.Manual;
                Height = Math.Max(MinHeight, height);
            }

            _urlBox.Focus();
            UpdateBitrateValidation();
            UpdateDelayValidation();   // 首屏就把「不延迟」/上次延迟的说明显示出来
        };
    }

    /// <summary>最终要推的地址；null = 用户取消。</summary>
    public string? Url { get; private set; }

    /// <summary>用户填的推流延迟（秒，0 = 不延迟）。</summary>
    public int DelaySeconds { get; private set; }

    /// <summary>用户填的推流码率覆盖（kbps）；null = 自动。</summary>
    public int? BitrateKbpsOverride { get; private set; }

    /// <summary>探针 / 自检用：右上角无边框 X。</summary>
    internal Button CloseButtonForProbe => _close;

    /// <summary>探针 / 自检用：顶部可拖动的标题区。</summary>
    internal Grid DragHandleForProbe => _header;

    /// <summary>探针 / 自检用：分钟 / 秒两个输入框。</summary>
    internal TextBox DelayMinutesBoxForProbe => _delayMinutesBox;

    internal TextBox DelaySecondsBoxForProbe => _delaySecondsBox;

    internal TextBox BitrateBoxForProbe => _bitrateBox;

    internal TextBlock BitrateHintForProbe => _bitrateHint;

    internal bool BitrateValidForProbe => _bitrateValid;

    internal int? BitrateOverrideForProbe => BitrateKbpsOverride;

    /// <summary>探针 / 自检用：延迟输入框下面那行提示（合法时是估算内存，不合法时是错误原因）。</summary>
    internal TextBlock DelayHintForProbe => _delayHint;

    /// <summary>探针 / 自检用：开始推流按钮（延迟不合法时是禁用的）。</summary>
    internal Button StartButtonForProbe => _start;

    /// <summary>探针 / 自检用：当前输入是否通过合法性检验。</summary>
    internal bool DelayValidForProbe => _delayValid;

    /// <summary>是否校验证书（false = 用户勾了跳过）。</summary>
    public bool TlsVerify => !_skipTlsVerify;

    private TextBox MakeNumberBox(string text, double width = 64, int maxLength = 3)
    {
        var box = new TextBox
        {
            Text = text,
            Width = width,
            MaxLength = maxLength,
            Padding = new Thickness(6, 4, 6, 4),
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            CaretBrush = Brush("EdText", Brushes.White),
            FontFamily = new FontFamily("Consolas"),
        };
        if (Application.Current?.TryFindResource("EdTextBox") is Style textBoxStyle) box.Style = textBoxStyle;
        return box;
    }

    /// <summary>当前用于延迟内存估算的码率：手动值优先，空 / 非法时退回自动码率。</summary>
    private int CurrentBitrateForEstimate
        => TryParseBitrateOverride(_bitrateBox.Text, out int? value) && value.HasValue
            ? value.Value
            : _estimateBitrateKbps;

    private static bool TryParseBitrateOverride(string? text, out int? value)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            value = null;
            return true;
        }

        if (int.TryParse(trimmed, out int parsed)
            && parsed >= OutputRate.MinStreamBitrateKbps
            && parsed <= OutputRate.MaxStreamBitrateKbps)
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>校验手动码率：留空 = 自动；数字必须在 1000–30000 kbps。</summary>
    private void UpdateBitrateValidation()
    {
        if (_bitrateHint == null || _bitrateBox == null) return;

        if (!TryParseBitrateOverride(_bitrateBox.Text, out int? value))
        {
            _bitrateValid = false;
            _bitrateHint.Text =
                $"码率必须是 {OutputRate.MinStreamBitrateKbps}–{OutputRate.MaxStreamBitrateKbps} kbps 的整数，或留空使用自动码率。";
            _bitrateHint.Foreground = Brush("EdWarn", Brushes.OrangeRed);
            UpdateStartEnabled();
            UpdateDelayValidation();
            return;
        }

        _bitrateValid = true;
        _bitrateHint.Foreground = Brush("EdTextDim", Brushes.LightGray);
        _bitrateHint.Text = value.HasValue
            ? $"手动码率：{value.Value} kbps（推流端按这个值编码）"
            : $"自动码率：{_estimateBitrateKbps} kbps（随推流帧率推导：30fps 6000 / 60fps 12000）";
        UpdateStartEnabled();
        UpdateDelayValidation();
    }

    private void UpdateStartEnabled()
    {
        if (_start != null) _start.IsEnabled = _delayValid && _bitrateValid;
    }

    /// <summary>
    /// 实时校验两个输入框（规则在 <see cref="StreamDelay.TryParse"/>）：
    /// 合法 → 显示「延迟多少 + 预计占用内存」；不合法 → 红字说明原因，并禁掉「开始推流」。
    /// 超出内存上限也按不合法处理（<see cref="StreamDelay.MaxBufferBytes"/>），免得点下去把进程撑爆。
    /// </summary>
    private void UpdateDelayValidation()
    {
        if (_delayHint == null || _delayMinutesBox == null || _delaySecondsBox == null) return;

        if (!StreamDelay.TryParse(_delayMinutesBox.Text, _delaySecondsBox.Text, out int totalSeconds, out string error))
        {
            _delayValid = false;
            _delayHint.Text = error;
            _delayHint.Foreground = Brush("EdWarn", Brushes.OrangeRed);
            UpdateStartEnabled();
            return;
        }

        long neededBytes = StreamDelay.EstimateBufferBytes(totalSeconds, CurrentBitrateForEstimate);
        if (neededBytes > StreamDelay.MaxBufferBytes)
        {
            _delayValid = false;
            _delayHint.Text = $"延迟 {StreamDelay.Describe(totalSeconds)} 在 {_estimateBitrateKbps} kbps 下要缓冲约 " +
                              $"{StreamDelay.DescribeBytes(neededBytes)}，超过上限 {StreamDelay.DescribeBytes(StreamDelay.MaxBufferBytes)}；请调短一点。";
            _delayHint.Foreground = Brush("EdWarn", Brushes.OrangeRed);
            UpdateStartEnabled();
            return;
        }

        _delayValid = true;
        UpdateStartEnabled();
        _delayHint.Text = totalSeconds <= 0
            ? "不延迟：画面与现场同步。"
            : $"延迟 {StreamDelay.Describe(totalSeconds)}：编码后的码流会在内存里压住约 {StreamDelay.DescribeBytes(neededBytes)}，"
              + "够时间后按原时间轴推给平台。";
        _delayHint.Foreground = Brush("EdTextDim", Brushes.LightGray);
    }

    /// <summary>把「服务器地址」和「串流密钥」拼起来（平台两种给法都能用）。</summary>
    private void BuildUrl()
    {
        if (!TryParseBitrateOverride(_bitrateBox.Text, out int? bitrateKbps))
        {
            MessageBox.Show(this,
                $"视频码率必须是 {OutputRate.MinStreamBitrateKbps}–{OutputRate.MaxStreamBitrateKbps} kbps 的整数，或留空使用自动码率。",
                "推流码率", MessageBoxButton.OK, MessageBoxImage.Warning);
            _bitrateBox.Focus();
            return;
        }

        // 延迟先校验：不合法直接挡住，不往下走（提示已经实时显示在输入框下面了）。
        if (!StreamDelay.TryParse(_delayMinutesBox.Text, _delaySecondsBox.Text, out int delaySeconds, out string delayError))
        {
            MessageBox.Show(this, delayError, "推流延迟", MessageBoxButton.OK, MessageBoxImage.Warning);
            _delayMinutesBox.Focus();
            return;
        }

        long neededBytes = StreamDelay.EstimateBufferBytes(delaySeconds, CurrentBitrateForEstimate);
        if (neededBytes > StreamDelay.MaxBufferBytes)
        {
            MessageBox.Show(this,
                $"延迟 {StreamDelay.Describe(delaySeconds)} 要缓冲约 {StreamDelay.DescribeBytes(neededBytes)}，" +
                $"超过上限 {StreamDelay.DescribeBytes(StreamDelay.MaxBufferBytes)}；请调短一点。",
                "推流延迟", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string url = _urlBox.Text.Trim();
        string key = _keyBox.Text.Trim();

        if (string.IsNullOrEmpty(url))
        {
            MessageBox.Show(this, "请先填写推流地址。", "推流", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!url.StartsWith("rtmp://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("rtmps://", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "地址要以 rtmp:// 或 rtmps:// 开头。", "推流", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (key.Length > 0 && !url.EndsWith(key, StringComparison.Ordinal))
        {
            url = url.TrimEnd('/') + "/" + key.TrimStart('/');
        }

        Url = url;
        DelaySeconds = delaySeconds;
        BitrateKbpsOverride = bitrateKbps;
        Close();
    }

    public static (string? Url, bool TlsVerify, int DelaySeconds, int? BitrateKbpsOverride) Show(
        Window? owner, string? lastUrl, int lastDelaySeconds = 0, int estimateBitrateKbps = 0,
        int? bitrateKbpsOverride = null)
    {
        var dialog = new StreamDialog(lastUrl, lastDelaySeconds, estimateBitrateKbps, bitrateKbpsOverride);
        if (owner != null && owner.IsLoaded) dialog.Owner = owner;
        dialog.ShowDialog();
        return (dialog.Url, dialog.TlsVerify, dialog.DelaySeconds, dialog.BitrateKbpsOverride);
    }

    private static void ApplyStyle(Button button, string styleKey)
    {
        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
    }

    private static Brush Brush(string key, Brush fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? fallback;
}

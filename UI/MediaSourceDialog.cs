using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace EsportsDirector.UI;

/// <summary>
/// 「视频流 ＋ → 视频文件 / 图片文件」的媒体文件对话框（1.0.95）。
///
/// <para>做两件事：选文件（可手打路径，也可点「浏览…」）+ 视频文件选播放方式
/// （<b>循环播放</b> / <b>播完即停</b>）。图片文件没有播放方式，那一行不显示。</para>
///
/// <para>外观与 <see cref="StreamDialog"/> 一致：无边框 chrome、深色圆角面板、底部按钮钉在面板底。
/// 「确定」只有在路径存在且扩展名属于对应类型时才可点，旁边那行灰字说明为什么不给点。</para>
/// </summary>
public sealed class MediaSourceDialog : Window
{
    /// <summary>视频文件扩展名（Media Foundation 能解的常见容器；解不了会在源状态里显示失败原因）。</summary>
    private static readonly string[] VideoExtensions =
        [".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".mpg", ".mpeg", ".webm", ".ts"];

    /// <summary>图片文件扩展名（WPF 解码器认识的那些）。</summary>
    private static readonly string[] ImageExtensions =
        [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp"];

    private readonly bool _forVideo;
    private readonly TextBox _pathBox;
    private readonly TextBlock _hint;
    private readonly Button _loopButton;
    private readonly Button _stopButton = null!;
    private readonly Button _ok;
    private readonly Grid _header;
    private readonly Button _close;
    private bool _loop;

    internal MediaSourceDialog(bool forVideo, string? initialPath = null, bool loop = true)
    {
        _forVideo = forVideo;
        _loop = loop;

        Title = forVideo ? "添加视频文件" : "添加图片文件";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChromeHelper.Attach(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        Width = 700;
        MinWidth = 560;
        MinHeight = 300;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("EdWindowBg", Brushes.Black);
        Foreground = Brush("EdText", Brushes.White);

        var root = new Grid { Background = Brush("EdWindowBg", Brushes.Black) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _header = EditorChrome.WindowHeader(this, forVideo ? "添加视频文件" : "添加图片文件", out _close);
        root.Children.Add(_header);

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
            Text = forVideo ? "把本地视频文件当成一路画面源" : "把本地图片文件当成一路画面源",
            FontSize = EditorChrome.Font("EdFontTitle", 15),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        });

        panel.Children.Add(new TextBlock
        {
            Text = forVideo
                ? "选一个视频文件，它会出现在「视频流」列表里，和窗口捕捉 / 显示器捕捉一样能预览、能进场景、能录制推流。\n" +
                  "播放方式：「循环播放」到结尾回到开头继续；「播完即停」停在最后一帧（状态显示「播放完毕」）。\n" +
                  "提示：本版只出画面，视频文件里的声音不参与混音。"
                : "选一张图片文件，它会作为静态画面源出现在「视频流」列表里；透明通道会保留。\n" +
                  "换图可以之后点这一行的 ⚙ 重新选。",
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            LineHeight = EditorChrome.Font("EdLineBody", 17.64),
            LineStackingStrategy = System.Windows.LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        });

        panel.Children.Add(new TextBlock
        {
            Text = forVideo ? "视频文件" : "图片文件",
            Margin = new Thickness(0, 0, 0, 4),
        });

        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pathBox = new TextBox
        {
            Text = initialPath ?? string.Empty,
            Padding = new Thickness(6, 4, 6, 4),
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            CaretBrush = Brush("EdText", Brushes.White),
            FontFamily = new FontFamily("Consolas"),
        };
        if (Application.Current?.TryFindResource("EdTextBox") is Style textBoxStyle) _pathBox.Style = textBoxStyle;
        Grid.SetColumn(_pathBox, 0);
        pathRow.Children.Add(_pathBox);

        var browse = new Button
        {
            Content = "浏览…",
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(8, 0, 0, 0),
        };
        ApplyStyle(browse, "EdToolButton");
        browse.Click += (_, _) => Browse();
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        panel.Children.Add(pathRow);

        // 播放方式：视频才有。做成「两段式单选」（循环播放 / 播完即停）—— 两个选项同时可见，
        // 不会像单个切换按钮那样让人猜"现在到底是哪种、点一下会变成什么"。
        // 这套深色主题下 CheckBox / RadioButton 的文字渲染不可靠，所以用两个普通按钮模拟单选。
        var modeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 14, 0, 0),
            Visibility = forVideo ? Visibility.Visible : Visibility.Collapsed,
        };

        var modeLabel = new TextBlock
        {
            Text = "播放方式",
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        modeRow.Children.Add(modeLabel);

        _loopButton = new Button { Content = "循环播放", Padding = new Thickness(12, 5, 12, 5) };
        _stopButton = new Button { Content = "播完即停", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0) };
        _loopButton.Click += (_, _) => SetLoopMode(true);
        _stopButton.Click += (_, _) => SetLoopMode(false);
        modeRow.Children.Add(_loopButton);
        modeRow.Children.Add(_stopButton);
        panel.Children.Add(modeRow);
        UpdateLoopButtons();

        _hint = new TextBlock
        {
            Foreground = Brush("EdTextDim", Brushes.LightGray),
            FontSize = EditorChrome.Font("EdFontBody", 12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        };
        panel.Children.Add(_hint);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };

        _ok = new Button { Content = "确定", Padding = new Thickness(14, 5, 14, 5), IsDefault = true };
        ApplyStyle(_ok, "EdAccentButton");
        _ok.Click += (_, _) => Confirm();

        var cancel = new Button { Content = "取消", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        ApplyStyle(cancel, "EdToolButton");
        cancel.Click += (_, _) => { FilePath = null; Close(); };

        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 1);
        cardGrid.Children.Add(buttons);

        Content = root;
        _pathBox.TextChanged += (_, _) => UpdateValidation();

        Loaded += (_, _) =>
        {
            if (SizeToContent != SizeToContent.Manual)
            {
                double height = ActualHeight;
                SizeToContent = SizeToContent.Manual;
                Height = Math.Max(MinHeight, height);
            }

            _pathBox.Focus();
            _pathBox.CaretIndex = _pathBox.Text.Length;
            UpdateValidation();
        };
    }

    /// <summary>选中的文件路径；null = 用户取消。</summary>
    public string? FilePath { get; private set; }

    /// <summary>播放方式：true = 循环播放，false = 播完即停（图片源恒为 true）。</summary>
    public bool Loop => _loop;

    // ---------------------------------------------------------------- 探针 / 自检

    internal TextBox PathBoxForProbe => _pathBox;

    internal Button LoopButtonForProbe => _loopButton;

    internal Button OkButtonForProbe => _ok;

    internal Button CloseButtonForProbe => _close;

    internal Grid DragHandleForProbe => _header;

    internal TextBlock HintForProbe => _hint;

    /// <summary>探针用：直接设路径（等价于手打 + 触发校验）。</summary>
    internal void SetPathForProbe(string path) => _pathBox.Text = path;

    /// <summary>探针用：切播放方式（等价于点那个按钮）。</summary>
    internal void ToggleLoopForProbe() => SetLoopMode(!_loop);

    /// <summary>播放方式：切换选中项并刷新两个按钮的样式（选中项用强调色，未选中的用普通工具按钮）。</summary>
    private void SetLoopMode(bool loop)
    {
        _loop = loop;
        UpdateLoopButtons();
    }

    private void UpdateLoopButtons()
    {
        ApplyStyle(_loop ? _loopButton : _stopButton, "EdAccentButton");
        ApplyStyle(_loop ? _stopButton : _loopButton, "EdToolButton");
    }

    private void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Title = _forVideo ? "选择视频文件" : "选择图片文件",
            CheckFileExists = true,
            Multiselect = false,
            Filter = _forVideo
                ? "视频文件|*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.wmv;*.mpg;*.mpeg;*.webm;*.ts|所有文件|*.*"
                : "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.webp|所有文件|*.*",
        };

        string folder = SuggestedFolder();
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;

        if (dialog.ShowDialog(this) == true) _pathBox.Text = dialog.FileName;
    }

    /// <summary>浏览框的起始目录：当前路径所在目录 → 视频 / 图片的系统目录。</summary>
    private string SuggestedFolder()
    {
        string current = _pathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(current))
        {
            try
            {
                string? dir = Path.GetDirectoryName(current);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return dir;
            }
            catch
            {
                // 手打的路径非法：退回系统目录
            }
        }

        string known = Environment.GetFolderPath(_forVideo
            ? Environment.SpecialFolder.MyVideos
            : Environment.SpecialFolder.MyPictures);
        return string.IsNullOrWhiteSpace(known) ? string.Empty : known;
    }

    /// <summary>路径 / 扩展名校验：只有「文件存在且类型对」才允许确定。</summary>
    private void UpdateValidation()
    {
        string path = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            _hint.Text = _forVideo ? "还没有选视频文件。" : "还没有选图片文件。";
            _hint.Foreground = Brush("EdTextDim", Brushes.LightGray);
            _ok.IsEnabled = false;
            return;
        }

        if (!File.Exists(path))
        {
            _hint.Text = "这个路径上没有文件，检查一下路径是否正确（也可以点「浏览…」选）。";
            _hint.Foreground = Brush("EdWarn", Brushes.OrangeRed);
            _ok.IsEnabled = false;
            return;
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        string[] allowed = _forVideo ? VideoExtensions : ImageExtensions;
        if (!allowed.Contains(extension))
        {
            _hint.Text = $"扩展名「{(string.IsNullOrEmpty(extension) ? "（无）" : extension)}」不是" +
                         (_forVideo ? "支持的视频格式。支持的扩展名：" : "支持的图片格式。支持的扩展名：") +
                         string.Join(" / ", allowed);
            _hint.Foreground = Brush("EdWarn", Brushes.OrangeRed);
            _ok.IsEnabled = false;
            return;
        }

        var info = new FileInfo(path);
        _hint.Text = $"{Path.GetFileName(path)} · {DescribeSize(info.Length)}" +
                     (_forVideo ? (_loop ? " · 循环播放" : " · 播完即停") : string.Empty);
        _hint.Foreground = Brush("EdTextDim", Brushes.LightGray);
        _ok.IsEnabled = true;
    }

    private void Confirm()
    {
        string path = _pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            MessageBox.Show(this, "请先选择一个存在的文件。", "媒体文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        FilePath = path;
        Close();
    }

    private static string DescribeSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };

    public static (string? FilePath, bool Loop) Show(Window? owner, bool forVideo, string? initialPath = null, bool loop = true)
    {
        var dialog = new MediaSourceDialog(forVideo, initialPath, loop);
        if (owner != null && owner.IsLoaded) dialog.Owner = owner;
        dialog.ShowDialog();
        return (dialog.FilePath, dialog.Loop);
    }

    private static void ApplyStyle(Button button, string styleKey)
    {
        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
    }

    private static Brush Brush(string key, Brush fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? fallback;
}

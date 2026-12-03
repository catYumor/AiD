using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 「规则编辑」/「游戏信息编辑」的独立宿主窗口：把原来内嵌在控制台里的两块编辑内容
/// 原样装进这个**非模态**窗口。内容仍然是 <see cref="RulesEditor"/> / <see cref="GameInfoEditor"/>
/// 按模型动态生成的那一套，不复制第二份状态。
///
/// <para>外观按本轮要求：<c>WindowStyle=None</c>（不要系统标题栏），右上角一个 28×28、
/// 无边框的 X（见 <see cref="EditorChrome.CloseButton"/>），顶部标题区可按住拖动
/// （见 <see cref="EditorChrome.AttachWindowDrag"/>）。关闭按钮走 <see cref="Window.Close"/>，
/// 窗口本身用 <c>Show()</c> 打开，不阻塞主窗口 / 控制台。</para>
/// </summary>
internal sealed class EditorWindow : Window
{
    private readonly Grid _header;
    private readonly Button _close;
    private readonly StackPanel _host;

    private RulesEditor? _rules;
    private GameInfoEditor? _gameInfo;

    private EditorWindow(ConsoleWindow owner, string title, string windowTitle,
        double width, double height, double minWidth, double minHeight)
    {
        _host = new StackPanel();

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;

        // 无标题栏窗口默认仍留着 7px 非客户区（Windows 10 会画成顶部浅色条）：
        // 用 WindowChrome 把客户区铺满整个窗口，同时保留四边可缩放（与控制台共用同一份实现）。
        WindowChromeHelper.Attach(this);
        Title = windowTitle;
        Width = width;
        Height = height;
        MinWidth = minWidth;
        MinHeight = minHeight;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        Background = EditorChrome.Brush("EdWindowBg", Brushes.Black);
        Foreground = EditorChrome.Brush("EdText", Brushes.White);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = EditorChrome.Font("EdFontBody", 12);

        if (owner.IsLoaded) Owner = owner;

        // 顶部只有标题 + X：没有背景条、没有下边框，不画第二条"标题栏"。
        _header = new Grid { Height = 36, Background = Brushes.Transparent };
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = EditorChrome.Font("EdFontTitle", 15),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        if (EditorChrome.Style("EdTextBase") is { } titleStyle) titleText.Style = titleStyle;
        titleText.FontSize = EditorChrome.Font("EdFontTitle", 15);
        titleText.FontWeight = FontWeights.SemiBold;
        _header.Children.Add(titleText);

        _close = EditorChrome.CloseButton(Close);
        _close.HorizontalAlignment = HorizontalAlignment.Right;
        _close.VerticalAlignment = VerticalAlignment.Center;
        _close.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(_close, 1);
        _header.Children.Add(_close);

        // 内容套一张既有 EdCard（圆角 10、细边框），滚动条沿用全局 4px 样式。
        var card = new Border
        {
            Background = EditorChrome.Brush("EdPanelBg", Brushes.Black),
            BorderBrush = EditorChrome.Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(10),
            Margin = new Thickness(12, 0, 12, 10),
            Child = _host,
        };

        var scroll = new ScrollViewer
        {
            Content = card,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        var root = new Grid { Background = EditorChrome.Brush("EdWindowBg", Brushes.Black) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(_header);
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        Content = root;

        EditorChrome.AttachWindowDrag(this, _header);
        WindowPlacement.ClampToWorkArea(this);
    }

    public static EditorWindow ForRules(ConsoleWindow owner, MainWindow main)
    {
        var window = new EditorWindow(owner, "规则编辑", "规则编辑 · AiD", 1120, 710, 860, 560);
        window._rules = new RulesEditor(window._host, main);
        return window;
    }

    public static EditorWindow ForGameInfo(ConsoleWindow owner, MainWindow main)
    {
        var window = new EditorWindow(owner, "游戏信息编辑", "游戏信息编辑 · AiD", 1080, 470, 900, 430);
        window._gameInfo = new GameInfoEditor(window._host, main);
        return window;
    }

    /// <summary>换工程时由控制台通知这里重新绑模型（界面不留副本）。</summary>
    public void Reload()
    {
        _rules?.Reload();
        _gameInfo?.Reload();
    }

    /// <summary>探针 / 自检用：右上角那个无边框 X。</summary>
    internal Button CloseButtonForProbe => _close;

    /// <summary>探针 / 自检用：顶部可拖动的区域（不含 X 的按钮本身）。</summary>
    internal Grid DragHandleForProbe => _header;

    /// <summary>探针 / 自检用：编辑内容宿主（规则或游戏信息）。</summary>
    internal StackPanel EditorHostForProbe => _host;

    /// <summary>探针 / 自检用：这里是哪个编辑器（另一个是 null）。</summary>
    internal RulesEditor? RulesEditorForProbe => _rules;

    /// <summary>探针 / 自检用：这里是哪个编辑器（另一个是 null）。</summary>
    internal GameInfoEditor? GameInfoEditorForProbe => _gameInfo;
}
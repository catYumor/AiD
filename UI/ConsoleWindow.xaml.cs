using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 混音条工厂：主窗口的「音频源」面板要给每个音频源建一条通道，
/// 建法（数据上下文 / 移除回调 / 推子高度）必须一致，所以收在这里。
///
/// <para>控制台已不再内嵌混音器（音频源统一在主窗口「音频流」面板里管理），
/// 但主窗口仍然使用这个工厂；保留在这个文件是为了不改动它的既有调用点。</para>
/// </summary>
internal static class AudioMixerStripFactory
{
    public static AudioMixerStrip Create(AudioSourceBase source, Action<AudioSourceBase> removeRequested, double faderHeight)
    {
        var strip = new AudioMixerStrip { DataContext = source, FaderHeight = faderHeight };
        strip.RemoveRequested += removeRequested;
        return strip;
    }

    /// <summary>
    /// 按源集合重建一个面板里的全部通道。主窗口的混音器是一行横向排列
    /// （StackPanel + 底部 4px 横向滚动条，不换行）。
    /// </summary>
    public static void Fill(Panel panel, IEnumerable<DirectorSource> sources, Action<AudioSourceBase> removeRequested, double faderHeight)
    {
        panel.Children.Clear();
        foreach (var source in sources)
        {
            if (source is AudioSourceBase audio) panel.Children.Add(Create(audio, removeRequested, faderHeight));
        }
    }
}

/// <summary>
/// 控制台：只保留「输出」「系统与诊断」，以及两个打开独立编辑窗口的按钮。
///
/// <para>本轮用户要求删掉来源 / 场景 / 混音器 / 工程四类卡片，并去掉控制台里的工程概念
/// （模型层仍然照旧保存 project.json，只是不再暴露 UI 入口）。视频源 / 音频源的添加与删除
/// 统一由主窗口的「视频流 / 音频流」面板负责。规则编辑与游戏信息编辑改为两个独立按钮，
/// 各开一个非模态窗口（<see cref="EditorWindow"/>）；overlay 编辑是第三个按钮，
/// 打开 <see cref="OverlayEditorWindow"/>（左侧 inline 图层控件 + 右侧黑底预览）。</para>
///
/// <para>窗口本身 <c>WindowStyle=None</c>：顶部只有标题与右上角无边框 X，
/// 按住标题区可拖动窗口（见构造函数里的 <see cref="EditorChrome.AttachWindowDrag"/>）。</para>
/// </summary>
public partial class ConsoleWindow : Window
{
    private readonly MainWindow _main;
    private readonly Dictionary<Button, Func<string>> _stateLabels = new();

    /// <summary>「输出」区块里的四组按钮：录制 / 推流的帧率与分辨率，由 <see cref="RebuildOutputSelectors"/> 建。</summary>
    private readonly List<Button> _recordFpsButtons = new();
    private readonly List<Button> _streamFpsButtons = new();
    private readonly List<Button> _recordResolutionButtons = new();
    private readonly List<Button> _streamResolutionButtons = new();

    private EditorWindow? _rulesWindow;
    private EditorWindow? _gameInfoWindow;
    private OverlayEditorWindow? _overlayEditorWindow;

    public ConsoleWindow(MainWindow main)
    {
        InitializeComponent();

        // 无标题栏窗口默认仍留着 7px 的非客户区（Windows 10 会画成顶部浅色条）：
        // 用 WindowChrome 把客户区铺满整个窗口，同时保留四边可缩放。
        // 与规则编辑 / 游戏信息编辑共用同一份实现（见 WindowChromeHelper）。
        WindowChromeHelper.Attach(this);

        // 子窗口保持 CenterOwner（居中于父窗口是对的），只把尺寸 / 位置收敛进工作区
        WindowPlacement.ClampToWorkArea(this);

        _main = main;

        // 无系统标题栏：顶部标题区可拖动；X 是按钮，拖动判定会主动放行。
        EditorChrome.AttachWindowDrag(this, ConsoleChrome);

        _stateLabels[RecordButton] = () => _main.RecordButtonText;
        _stateLabels[MonitorButton] = () => _main.MonitorButtonText;

        // 输出设置（录制 / 推流各自的帧率与分辨率）：状态只有工程模型那一份
        RebuildOutputSelectors();
        PaintModeSelector();

        _main.ProjectAttached += OnProjectAttached;
        _main.StatusChanged += OnStatusChanged;
        Loaded += (_, _) =>
        {
            SyncStateLabels();

            // 两个编辑窗口在构造 / 打开时就已经往状态栏写过提示了（那时这里可能还没订阅），
            // 所以补一次同步：否则控制台底部会一直停在"控制台已就绪"。
            if (!string.IsNullOrEmpty(_main.StatusMessage)) ConsoleStatusText.Text = _main.StatusMessage;

            Refresh();
        };
        Closed += (_, _) =>
        {
            _main.ProjectAttached -= OnProjectAttached;
            _main.StatusChanged -= OnStatusChanged;
            CloseEditorWindows();
        };

        SyncStateLabels();
        Refresh();
    }


    private void OnProjectAttached()
    {
        Refresh();
        PaintOutputSelectors();

        // 换工程 = 换了一份 MatchRules（DirectorProject 每次都是新建的）→ 已打开的编辑窗口重新绑模型
        _gameInfoWindow?.Reload();
        _rulesWindow?.Reload();
        _overlayEditorWindow?.Reload();
    }

    private void OnStatusChanged(string text) => ConsoleStatusText.Text = text;

    /// <summary>
    /// 刷新"随状态换文字"的按钮（录制 / 监听）与帧率选中态。自动化验收（截图 / 探针）在程序内直接调
    /// <c>MainWindow.ToggleRecord()</c> 时绕过了按钮点击，需要显式刷一次才不会拍到旧文字。
    /// </summary>
    internal void SyncStateLabels()
    {
        foreach (var pair in _stateLabels) pair.Key.Content = pair.Value();
        PaintOutputSelectors();
    }

    // ---------------------------------------------------------------- 刷新

    private void Refresh() => SyncStateLabels();

    // ---------------------------------------------------------------- 编辑窗口

    private void OnOpenRulesClick(object sender, RoutedEventArgs e) => OpenRulesEditorWindow();

    private void OnOpenGameInfoClick(object sender, RoutedEventArgs e) => OpenGameInfoEditorWindow();

    private void OnOpenOverlayEditClick(object sender, RoutedEventArgs e) => OpenOverlayEditorWindow();

    /// <summary>
    /// 打开（或激活已有的）「规则编辑」独立窗口。**非模态**：<c>Show()</c>，不阻塞控制台 / 主窗口。
    /// 同一个窗口只保留一个实例，关闭后 <c>Closed</c> 会把字段清空，下次点击重新建。
    /// </summary>
    internal EditorWindow OpenRulesEditorWindow()
    {
        if (_rulesWindow is { } existing)
        {
            if (!existing.IsVisible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }

        var window = EditorWindow.ForRules(this, _main);
        _rulesWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_rulesWindow, window)) _rulesWindow = null;
        };
        window.Show();
        return window;
    }

    /// <summary>打开（或激活已有的）「游戏信息编辑」独立窗口；规则同上。</summary>
    internal EditorWindow OpenGameInfoEditorWindow()
    {
        if (_gameInfoWindow is { } existing)
        {
            if (!existing.IsVisible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }

        var window = EditorWindow.ForGameInfo(this, _main);
        _gameInfoWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_gameInfoWindow, window)) _gameInfoWindow = null;
        };
        window.Show();
        return window;
    }

    /// <summary>
    /// 打开（或激活已有的）「overlay 编辑」独立窗口。**非模态**：<c>Show()</c>，不阻塞控制台 / 主窗口。
    /// 同一个窗口只保留一个实例（重复点入口只会激活它，不叠加），关闭后 <c>Closed</c> 把字段清空。
    /// </summary>
    internal OverlayEditorWindow OpenOverlayEditorWindow(bool activate = true)
    {
        if (_overlayEditorWindow is { } existing)
        {
            if (!existing.IsVisible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            if (activate) existing.Activate();
            return existing;
        }

        var window = new OverlayEditorWindow(_main)
        {
            Owner = this,
            ShowActivated = activate,
        };
        _overlayEditorWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_overlayEditorWindow, window)) _overlayEditorWindow = null;
        };
        window.Show();
        return window;
    }

    private void CloseEditorWindows()
    {
        var rules = _rulesWindow;
        var gameInfo = _gameInfoWindow;
        var overlay = _overlayEditorWindow;
        _rulesWindow = null;
        _gameInfoWindow = null;
        _overlayEditorWindow = null;

        try { rules?.Close(); } catch { /* 收尾时关不掉不影响主窗口 */ }
        try { gameInfo?.Close(); } catch { /* 同上 */ }
        try { overlay?.Close(); } catch { /* 同上 */ }
    }

    // ---------------------------------------------------------------- 输出

    /// <summary>
    /// 建「输出」区块里的四组按钮：
    ///   录制：<c>30 帧</c> / <c>60 帧</c> + <c>1080p</c> / <c>720p</c>
    ///   推流：<c>30 帧</c> / <c>60 帧</c> + <c>1080p</c> / <c>720p</c>
    ///
    /// **状态只有一个来源**：点击只调用 <see cref="MainWindow.SetRecordFps"/> /
    /// <see cref="MainWindow.SetStreamFps"/> / <see cref="MainWindow.SetRecordResolution"/> /
    /// <see cref="MainWindow.SetStreamResolution"/>，也就是往 <see cref="DirectorProject"/> 的四个属性写值；
    /// "哪个是选中的"只在 <see cref="PaintOutputSelectors"/> 里按**模型值**画 —— 按钮上不存在第二份状态。
    /// </summary>
    private void RebuildOutputSelectors()
    {
        BuildFpsButtons(RecordFpsPanel, _recordFpsButtons, OnRecordFpsClick);
        BuildFpsButtons(StreamFpsPanel, _streamFpsButtons, OnStreamFpsClick);
        BuildResolutionButtons(RecordResolutionPanel, _recordResolutionButtons, OnRecordResolutionClick);
        BuildResolutionButtons(StreamResolutionPanel, _streamResolutionButtons, OnStreamResolutionClick);

        PaintOutputSelectors();
    }

    /// <summary>建一排帧率按钮（<c>30 帧</c> / <c>60 帧</c>）。</summary>
    private void BuildFpsButtons(Panel panel, List<Button> buttons, Action<int> click)
    {
        panel.Children.Clear();
        buttons.Clear();

        int[] legal = OutputRate.LegalFpsValues;
        for (int i = 0; i < legal.Length; i++)
        {
            int value = legal[i];      // 先取到局部变量：闭包捕获它，别让循环变量把事件处理带偏
            Button button = CreateOptionButton(OutputRate.Describe(value), value, i == legal.Length - 1);
            button.Click += (_, _) => click(value);

            buttons.Add(button);
            panel.Children.Add(button);
        }
    }

    /// <summary>建一排分辨率按钮（<c>1080p</c> 在前 / <c>720p</c> 在后）。</summary>
    private void BuildResolutionButtons(Panel panel, List<Button> buttons, Action<int> click)
    {
        panel.Children.Clear();
        buttons.Clear();

        int[] legal = { 1080, 720 };
        for (int i = 0; i < legal.Length; i++)
        {
            int value = legal[i];
            Button button = CreateOptionButton(OutputRate.ResolutionText(value), value, i == legal.Length - 1);
            button.Click += (_, _) => click(value);

            buttons.Add(button);
            panel.Children.Add(button);
        }
    }

    /// <summary>与「赛前信息」那套一致：EdBoButton + 代码刷选中态（不新造样式、不写死颜色）。</summary>
    private static Button CreateOptionButton(string text, int tag, bool last)
    {
        var button = new Button
        {
            Content = text,
            Tag = tag,
            MinWidth = 56,
            Margin = new Thickness(0, 0, last ? 0 : 4, 0),
        };

        if (MainWindow.ThemeResource<Style>("EdBoButton") is { } style) button.Style = style;
        return button;
    }

    /// <summary>
    /// 按工程里的四个设置刷四组按钮的选中态（只用 Theme.xaml 里既有的键，不写死颜色）：
    /// 选中的 = <c>EdAccentDim</c> 底 + <c>EdAccent</c> 边 + 白字加粗；其余 = <c>EdPanelAlt</c> 底 +
    /// <c>EdBorder</c> 边 + <c>EdText</c> 字。
    /// </summary>
    private void PaintOutputSelectors()
    {
        var project = _main.Project;
        PaintSelector(_recordFpsButtons, project.RecordFps);
        PaintSelector(_streamFpsButtons, project.StreamFps);
        PaintSelector(_recordResolutionButtons, project.RecordHeight);
        PaintSelector(_streamResolutionButtons, project.StreamHeight);

        // 把"合成帧率是派生值"这件事写在界面上：用户看得到 60 是从 30 / 60 里取较大的那个来的。
        if (ComposeHintText != null)
        {
            ComposeHintText.Text = $"合成帧率 {_main.TargetFps} fps（取录制 {OutputRate.Describe(project.RecordFps)} / " +
                                   $"推流 {OutputRate.Describe(project.StreamFps)} 中较高者）";
        }
    }

    private static void PaintSelector(IReadOnlyList<Button> buttons, int selectedValue)
    {
        var selectedBackground = MainWindow.ThemeResource<Brush>("EdAccentDim") ?? Brushes.SteelBlue;
        var selectedBorder = MainWindow.ThemeResource<Brush>("EdAccent") ?? Brushes.SteelBlue;
        var normalBackground = MainWindow.ThemeResource<Brush>("EdPanelAlt") ?? Brushes.DimGray;
        var normalBorder = MainWindow.ThemeResource<Brush>("EdBorder") ?? Brushes.Gray;
        var normalForeground = MainWindow.ThemeResource<Brush>("EdText") ?? Brushes.White;

        foreach (var button in buttons)
        {
            bool selected = button.Tag is int value && value == selectedValue;
            button.Background = selected ? selectedBackground : normalBackground;
            button.BorderBrush = selected ? selectedBorder : normalBorder;
            button.Foreground = selected ? Brushes.White : normalForeground;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    /// <summary>点了录制帧率：交给主窗口改模型（正在跑的录制按新帧率重开一个文件），再按模型状态重画。</summary>
    private void OnRecordFpsClick(int fps)
    {
        _main.SetRecordFps(fps);
        PaintOutputSelectors();
        SyncStateLabels();
    }

    /// <summary>点了推流帧率：交给主窗口改模型（正在推的流按新帧率重连），再按模型状态重画。</summary>
    private void OnStreamFpsClick(int fps)
    {
        _main.SetStreamFps(fps);
        PaintOutputSelectors();
        SyncStateLabels();
    }

    /// <summary>点了录制分辨率：只在录制器正在跑时按新分辨率重开一个文件。</summary>
    private void OnRecordResolutionClick(int height)
    {
        _main.SetRecordResolution(height);
        PaintOutputSelectors();
        SyncStateLabels();
    }

    /// <summary>点了推流分辨率：只在推流正在跑时按新分辨率重连。</summary>
    private void OnStreamResolutionClick(int height)
    {
        _main.SetStreamResolution(height);
        PaintOutputSelectors();
        SyncStateLabels();
    }

    private void OnRecordClick(object sender, RoutedEventArgs e) { _main.ToggleRecord(); SyncStateLabels(); }

    private void OnMonitorClick(object sender, RoutedEventArgs e) { _main.ToggleMonitor(); SyncStateLabels(); }

    // ---------------------------------------------------------------- 模式选择

    private void OnNormalModeClick(object sender, RoutedEventArgs e)
    {
        _main.RequestSwitchToNormalMode();
        PaintModeSelector();
        SyncStateLabels();
    }

    private void OnLootModeClick(object sender, RoutedEventArgs e)
    {
        _main.RequestSwitchToLootMode();
        PaintModeSelector();
        SyncStateLabels();
    }

    /// <summary>按主窗口当前模式刷「普通模式 / 摸金模式」两个按钮的选中态。</summary>
    private void PaintModeSelector()
    {
        if (NormalModeButton == null || LootModeButton == null) return;
        bool loot = _main.IsLootModeForProbe;

        var selectedBackground = MainWindow.ThemeResource<Brush>("EdAccentDim") ?? Brushes.SteelBlue;
        var selectedBorder = MainWindow.ThemeResource<Brush>("EdAccent") ?? Brushes.SteelBlue;
        var normalBackground = MainWindow.ThemeResource<Brush>("EdPanelAlt") ?? Brushes.DimGray;
        var normalBorder = MainWindow.ThemeResource<Brush>("EdBorder") ?? Brushes.Gray;
        var normalForeground = MainWindow.ThemeResource<Brush>("EdText") ?? Brushes.White;

        foreach ((Button button, bool selected) pair in new[] { (NormalModeButton, !loot), (LootModeButton, loot) })
        {
            Button button = pair.button;
            bool selected = pair.selected;
            button.Background = selected ? selectedBackground : normalBackground;
            button.BorderBrush = selected ? selectedBorder : normalBorder;
            button.Foreground = selected ? Brushes.White : normalForeground;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    // ---------------------------------------------------------------- 系统与诊断

    private void OnExportBundleClick(object sender, RoutedEventArgs e) => _main.ExportDiagnosticBundle();

    private void OnIntegrityHelpClick(object sender, RoutedEventArgs e) => _main.ShowIntegrityHelp();

    private void OnOpenRecordingFolderClick(object sender, RoutedEventArgs e) => _main.OpenRecordingFolder();

    // ---- 导出（D1.1：两个导出按钮从顶栏移进「输出」区块，走的是同一套导出方法）----

    private void OnExportScheduleClick(object sender, RoutedEventArgs e) => _main.ExportScheduleJson();

    private void OnExportScheduleExcelClick(object sender, RoutedEventArgs e) => _main.ExportScheduleExcel();

    // ---------------------------------------------------------------- 探针 / 截图钩子

    /// <summary>探针 / 自检用：模式选择的两个按钮。</summary>
    internal (Button Normal, Button Loot) ModeButtonsForProbe => (NormalModeButton, LootModeButton);

    /// <summary>探针 / 自检用：按主窗口当前模式重新刷一次模式选中态。</summary>
    internal void RefreshModeSelectorForProbe() => PaintModeSelector();

    /// <summary>探针 / 自检用：控制台里那两个导出入口（断言"导出入口在控制台里且可用"）。</summary>
    internal (Button Json, Button Excel) ExportButtonsForProbe => (ExportScheduleButton, ExportScheduleExcelButton);

    /// <summary>探针 / 自检用：「输出」区块里的四组设置按钮（各两个）。</summary>
    internal IReadOnlyList<Button> RecordFpsButtonsForProbe => _recordFpsButtons;

    internal IReadOnlyList<Button> StreamFpsButtonsForProbe => _streamFpsButtons;

    internal IReadOnlyList<Button> RecordResolutionButtonsForProbe => _recordResolutionButtons;

    internal IReadOnlyList<Button> StreamResolutionButtonsForProbe => _streamResolutionButtons;

    /// <summary>探针 / 自检用：合成帧率那句提示（证明界面把 max(录制, 推流) 说清楚了）。</summary>
    internal TextBlock ComposeHintForProbe => ComposeHintText;

    /// <summary>探针 / 自检用：两个独立编辑按钮（1.0.33 起还有第三个 overlay 编辑，见下）。</summary>
    internal (Button Rules, Button GameInfo) EditorButtonsForProbe => (OpenRulesButton, OpenGameInfoButton);

    /// <summary>探针 / 自检用：「overlay 编辑」按钮。</summary>
    internal Button OverlayEditorButtonForProbe => OpenOverlayEditButton;

    /// <summary>探针 / 自检用：当前打开的 overlay 编辑器窗口（没开 = null）。</summary>
    internal OverlayEditorWindow? OverlayEditorWindowForProbe => _overlayEditorWindow;

    /// <summary>探针 / 自检用：当前打开的规则编辑窗口（没开 = null）。</summary>
    internal EditorWindow? RulesWindowForProbe => _rulesWindow;

    /// <summary>探针 / 自检用：当前打开的游戏信息编辑窗口（没开 = null）。</summary>
    internal EditorWindow? GameInfoWindowForProbe => _gameInfoWindow;

    /// <summary>探针 / 自检用：右上角无边框 X。</summary>
    internal Button CloseButtonForProbe => ChromeCloseButton;

    /// <summary>探针 / 自检用：顶部拖动区域。</summary>
    internal Grid DragHandleForProbe => ConsoleChrome;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Markup;
using EsportsDirector.Core;
using EsportsDirector.UI.Flow;

namespace EsportsDirector.UI;

/// <summary>
/// 2.3.3：右栏流程控制组件。只负责显示和发动作，不直接操作主窗口 / 工程 / 播出。
/// 主窗口通过事件订阅把动作翻译成 LiveControl、赛程、弹窗等调用。
/// </summary>
[ContentProperty(nameof(BodyContent))]
public sealed class FlowControlView : UserControl
{
    public event Action? PlayerInfoRequested;
    public event Action? ReshootScoresRequested;
    public event Action? EmergencyStopRequested;
    public event Action? StreamSelectionRequested;
    public event Action? RotationChanged;
    public event Action<int, int, PlayerCamp, string, string>? RotationApplied;
    public event Action<int>? MapPickTeamRequested;
    public event Action<int>? SurvivorTeamRequested;
    public event Action<int>? HunterTeamRequested;
    public event Action<AudioCueKind, string>? AudioBoSourceRequested;
    public event Action? PreviousRequested;
    public event Action? NextRequested;
    public event Action? JumpRequested;
    public event Action? WaitRequested;
    public event Action<int>? SubstageRequested;
    public event Action<FlowStepKind>? StateRequested;

    private readonly FlowStateRail _rail = new();
    private readonly StackPanel _onField = new();
    private readonly TextBox _countdownMinutes = new();
    private readonly TextBox _countdownSeconds = new();
    private readonly Grid _content = new();
    private readonly ContentControl _bodyHost = new();
    private readonly Button _prev = new();
    private readonly Button _next = new();
    private readonly Button _jump = new();
    private readonly ComboBox _jumpCombo = new();
    private bool _syncingJumpCombo;
    private readonly Button _wait = new();
    private readonly Button _emergency = new();
    private Border _quickCard = null!;
    private Border _onFieldBorder = null!;
    private Border _contentBorder = null!;
    private Grid _nav = null!;
    private FrameworkElement _waitRow = null!;
    private Button _playerInfoAction = null!;
    private Button _reshootAction = null!;
    private readonly TextBlock _status = new();
    private readonly TextBlock _package = new();
    private readonly WrapPanel _substeps = new();
    private readonly TextBlock _placeholder = new();
    private readonly Border _placeholderPanel = new();
    private readonly ComboBox _statePicker = new();
    private bool _syncingStatePicker;
    private readonly Border _rotationCard = new();
    private readonly StackPanel _rotationRows = new();
    private readonly Border _setupCard = new();
    private readonly StackPanel _audioSetupRows = new();
    private readonly Button[] _mapTeamButtons = new Button[2];
    private readonly Button[,] _sideButtons = new Button[2, 2];
    private MatchHalfRecord? _setupRecord;
    private PreMatchInfo? _setupInfo;
    private readonly Button _rotationAdd = new();
    private readonly TextBlock _rotationPrompt = new();
    private readonly Button _rotationNone = new();
    private readonly Button _rotationYes = new();
    private readonly List<RotationEntry> _rotationEntries = new();
    private IReadOnlyList<FlowStepDefinition> _steps = FlowStepCatalog.All;

    public FlowControlView()
    {
        ApplyBrush(this, BackgroundProperty, "AiDCanvas");
        Padding = new Thickness(6);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _rail.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(_rail, 0);
        root.Children.Add(_rail);

        var quickCard = new Border
        {            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 6),
        };
        ApplyBrush(quickCard, Border.BackgroundProperty, "AiDSurfaceCard");
        ApplyBrush(quickCard, Border.BorderBrushProperty, "AiDHairline");
        quickCard.BorderThickness = new Thickness(1);
        _quickCard = quickCard;

        var quickGrid = new Grid();
        quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        quickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var actions = new UniformGrid { Rows = 1, Columns = 4, Margin = new Thickness(0, 0, 0, 6) };
        _playerInfoAction = Action("选手信息", () => PlayerInfoRequested?.Invoke());
        _reshootAction = Action("重填赛果", () => ReshootScoresRequested?.Invoke());
        actions.Children.Add(_playerInfoAction);
        actions.Children.Add(_reshootAction);
        _emergency.Content = "紧急停止";
        _emergency.Height = 28;
        _emergency.FontSize = 12;
        _emergency.Margin = new Thickness(0, 0, 4, 0);
        ApplyStyle(_emergency, "AiDButton");
        _emergency.Click += (_, _) => EmergencyStopRequested?.Invoke();
        actions.Children.Add(_emergency);
        actions.Children.Add(Action("流选择", () => StreamSelectionRequested?.Invoke()));
        quickGrid.Children.Add(actions);

        var waitRow = new Grid { Margin = new Thickness(0) };
        waitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        waitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        waitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var countdownLabel = new TextBlock
        {
            Text = "倒计时",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        ApplyStyle(countdownLabel, "EdDimText");
        countdownLabel.FontSize = 12;
        Grid.SetColumn(countdownLabel, 0);
        waitRow.Children.Add(countdownLabel);

        var countdownInputs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ConfigureCountdownBox(_countdownMinutes, 36);
        ConfigureCountdownBox(_countdownSeconds, 32);
        countdownInputs.Children.Add(_countdownMinutes);
        countdownInputs.Children.Add(GapLabel("分"));
        countdownInputs.Children.Add(_countdownSeconds);
        countdownInputs.Children.Add(GapLabel("秒"));
        Grid.SetColumn(countdownInputs, 1);
        waitRow.Children.Add(countdownInputs);

        _wait.Content = "等待";
        _wait.Height = 30;
        _wait.MinWidth = 96;
        _wait.HorizontalAlignment = HorizontalAlignment.Right;
        ApplyStyle(_wait, "AiDButton");
        _wait.Margin = new Thickness(8, 0, 0, 0);
        _wait.Click += (_, _) => WaitRequested?.Invoke();
        Grid.SetColumn(_wait, 2);
        waitRow.Children.Add(_wait);

        Grid.SetRow(waitRow, 1);
        quickGrid.Children.Add(waitRow);
        _waitRow = waitRow;
        quickCard.Child = quickGrid;
        Grid.SetRow(quickCard, 1);
        root.Children.Add(quickCard);

        var onFieldBorder = new Border
        {
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Child = _onField,
        };
        ApplyBrush(onFieldBorder, Border.BackgroundProperty, "AiDSurfaceCard");
        ApplyBrush(onFieldBorder, Border.BorderBrushProperty, "AiDHairline");
        onFieldBorder.BorderThickness = new Thickness(1);
        _onFieldBorder = onFieldBorder;
        SetOnFieldText("当前上场：—");
        Grid.SetRow(onFieldBorder, 2);
        root.Children.Add(onFieldBorder);

        ApplyStyle(_package, "EdDimText");
        _package.FontSize = 12;
        _package.Margin = new Thickness(8, 6, 8, 4);
        var contentGrid = new Grid();
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var packageRow = new DockPanel { Margin = new Thickness(8, 6, 8, 4) };
        _package.Margin = new Thickness(0);
        _package.VerticalAlignment = VerticalAlignment.Center;
        packageRow.Children.Add(_package);
        contentGrid.Children.Add(packageRow);

        var setupStack = new StackPanel { Margin = new Thickness(2, 0, 2, 6) };
        setupStack.Children.Add(BuildSetupRow("地图选图方", 0));
        setupStack.Children.Add(BuildSetupRow("求生者", 1));
        setupStack.Children.Add(BuildSetupRow("监管者", 2));
        setupStack.Children.Add(_audioSetupRows);
        _setupCard.CornerRadius = new CornerRadius(0);
        _setupCard.BorderThickness = new Thickness(1);
        _setupCard.Padding = new Thickness(8);
        _setupCard.Margin = new Thickness(2, 0, 2, 6);
        ApplyBrush(_setupCard, Border.BackgroundProperty, "AiDSurfaceCard");
        ApplyBrush(_setupCard, Border.BorderBrushProperty, "AiDHairline");
        _setupCard.Child = setupStack;
        _setupCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(_setupCard, 1);
        contentGrid.Children.Add(_setupCard);
        _substeps.Visibility = Visibility.Collapsed;
        Grid.SetRow(_substeps, 1);
        contentGrid.Children.Add(_substeps);
        _placeholder.Visibility = Visibility.Collapsed;
        _placeholder.TextAlignment = TextAlignment.Center;
        ApplyStyle(_placeholder, "EdDimText");
        _placeholder.Margin = new Thickness(10, 4, 10, 12);
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.TextWrapping = TextWrapping.Wrap;

        var ghostStack = new StackPanel { Margin = new Thickness(18, 4, 18, 8) };
        var title = new TextBlock
        {
            Text = "此状态无需填写",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 8),
        };
        ApplyStyle(title, "EdTextBase");
        ghostStack.Children.Add(title);
        ghostStack.Children.Add(_placeholder);
        for (int i = 0; i < 3; i++)
        {
            var ghostRow = new Border
            {
                Height = 38,
                CornerRadius = new CornerRadius(0),
                Margin = new Thickness(0, 5, 0, 0),
                BorderThickness = new Thickness(1),
                Opacity = 0.55 - i * 0.1,
            };
            ApplyBrush(ghostRow, Border.BackgroundProperty, "AiDCanvas");
            ApplyBrush(ghostRow, Border.BorderBrushProperty, "AiDHairline");
            var ghostText = new TextBlock
            {
                Text = i == 0 ? "无录入项" : i == 1 ? "等待导播切换" : "—",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            ApplyStyle(ghostText, "EdDimText");
            ghostRow.Child = ghostText;
            ghostStack.Children.Add(ghostRow);
        }
        _placeholderPanel.Child = ghostStack;
        _placeholderPanel.Margin = new Thickness(8);
        _placeholderPanel.CornerRadius = new CornerRadius(0);
        _placeholderPanel.BorderThickness = new Thickness(1);
        ApplyBrush(_placeholderPanel, Border.BackgroundProperty, "AiDSurfaceCard");
        ApplyBrush(_placeholderPanel, Border.BorderBrushProperty, "AiDHairline");
        _placeholderPanel.Visibility = Visibility.Collapsed;
        Grid.SetRow(_placeholderPanel, 2);
        contentGrid.Children.Add(_placeholderPanel);
        Grid.SetRow(_bodyHost, 2);
        contentGrid.Children.Add(_bodyHost);

        var rotationPanel = new StackPanel();
        var rotationPromptRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
        };
        _rotationPrompt.Text = "本 BO 是否有人员轮换？";
        _rotationPrompt.VerticalAlignment = VerticalAlignment.Center;
        _rotationPrompt.Margin = new Thickness(0, 0, 10, 0);
        ApplyStyle(_rotationPrompt, "EdTextBase");
        _rotationPrompt.FontSize = 13;
        rotationPromptRow.Children.Add(_rotationPrompt);

        _rotationNone.Content = "无";
        _rotationNone.Height = 28;
        _rotationNone.MinWidth = 54;
        _rotationNone.Margin = new Thickness(0, 0, 6, 0);
        ApplyStyle(_rotationNone, "AiDButton");
        _rotationNone.Click += (_, _) =>
        {
            _rotationRows.Children.Clear();
            _rotationRows.Visibility = Visibility.Collapsed;
            _rotationAdd.Visibility = Visibility.Collapsed;
        };
        rotationPromptRow.Children.Add(_rotationNone);

        _rotationYes.Content = "有";
        _rotationYes.Height = 28;
        _rotationYes.MinWidth = 54;
        _rotationYes.Margin = new Thickness(0, 0, 6, 0);
        ApplyStyle(_rotationYes, "AiDButton");
        _rotationYes.Click += (_, _) =>
        {
            if (_rotationRows.Children.Count == 0) AddRotationRow();
            _rotationRows.Visibility = Visibility.Visible;
            _rotationAdd.Visibility = Visibility.Visible;
        };
        rotationPromptRow.Children.Add(_rotationYes);

        _rotationAdd.Content = "＋";
        _rotationAdd.Height = 28;
        _rotationAdd.MinWidth = 34;
        _rotationAdd.Visibility = Visibility.Collapsed;
        ApplyStyle(_rotationAdd, "AiDButton");
        _rotationAdd.Click += (_, _) => AddRotationRow();
        rotationPromptRow.Children.Add(_rotationAdd);
        rotationPanel.Children.Add(rotationPromptRow);

        _rotationRows.Visibility = Visibility.Collapsed;
        rotationPanel.Children.Add(_rotationRows);
        _rotationCard.CornerRadius = new CornerRadius(0);
        _rotationCard.BorderThickness = new Thickness(1);
        _rotationCard.Padding = new Thickness(8);
        _rotationCard.Margin = new Thickness(8);
        ApplyBrush(_rotationCard, Border.BackgroundProperty, "AiDSurfaceCard");
        ApplyBrush(_rotationCard, Border.BorderBrushProperty, "AiDHairline");
        _rotationCard.Child = rotationPanel;
        _rotationCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(_rotationCard, 2);
        contentGrid.Children.Add(_rotationCard);
        var contentBorder = new Border
        {
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(24, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = contentGrid,
        };
        ApplyBrush(contentBorder, Border.BackgroundProperty, "AiDCanvas");
        ApplyBrush(contentBorder, Border.BorderBrushProperty, "AiDHairline");
        contentBorder.BorderThickness = new Thickness(1);
        Grid.SetRow(contentBorder, 6);
        root.Children.Add(contentBorder);
        _contentBorder = contentBorder;

        var nav = new Grid { Margin = new Thickness(0, 2, 0, 6) };
        _nav = nav;
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _prev.Content = "上一状态";
        ApplyStyle(_prev, "AiDButton");
        _prev.Height = 32;
        _prev.Margin = new Thickness(0, 0, 4, 0);
        _prev.Click += (_, _) => PreviousRequested?.Invoke();

        _jumpCombo.Width = double.NaN;
        _jumpCombo.Height = 32;
        _jumpCombo.Margin = new Thickness(2, 0, 2, 0);
        _jumpCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
        _jumpCombo.VerticalContentAlignment = VerticalAlignment.Center;
        ApplyStyle(_jumpCombo, "EdComboBox");
        _jumpCombo.ItemsSource = FlowStepCatalog.All
            .Select(s => "跳转至：" + s.Title)
            .ToList();
        _jumpCombo.SelectionChanged += (_, _) =>
        {
            if (_syncingJumpCombo || _jumpCombo.SelectedIndex < 0) return;
            StateRequested?.Invoke(FlowStepCatalog.All[_jumpCombo.SelectedIndex].Kind);
        };

        _next.Content = "下一状态";
        ApplyStyle(_next, "AiDPrimaryButton");
        _next.Height = 32;
        _next.Margin = new Thickness(4, 0, 0, 0);
        _next.FontWeight = FontWeights.SemiBold;
        _next.Click += (_, _) => NextRequested?.Invoke();
        Grid.SetColumn(_prev, 0);
        Grid.SetColumn(_jumpCombo, 1);
        Grid.SetColumn(_next, 2);
        nav.Children.Add(_prev);
        nav.Children.Add(_jumpCombo);
        nav.Children.Add(_next);
        Grid.SetRow(nav, 4);
        root.Children.Add(nav);

        ApplyStyle(_status, "EdDimText");
        _status.FontSize = 11;
        _status.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(_status, 7);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(_status);

        Content = root;
        SetFlowState(FlowStepKind.PreMatch);
    }

    public Grid ContentHost => _content;

    /// <summary>XAML 里直接包在组件下的内容（XAML 内容属性），不经过运行时搬运。</summary>
    public object? BodyContent
    {
        get => _bodyHost.Content;
        set => _bodyHost.Content = value;
    }
    /// <summary>右栏等待倒计时（分钟 + 秒），只在点击「等待」时读取一次。</summary>
    public int CountdownSeconds
        => Math.Max(0, ParseCountdownBox(_countdownMinutes, 119) * 60
                       + ParseCountdownBox(_countdownSeconds, 59));

    public void SetCountdown(int totalSeconds)
    {
        int total = Math.Clamp(totalSeconds, 0, 119 * 60 + 59);
        _countdownMinutes.Text = (total / 60).ToString();
        _countdownSeconds.Text = (total % 60).ToString();
    }

    private static void ConfigureCountdownBox(TextBox box, double width)
    {
        box.Width = width;
        box.Height = 28;
        box.FontSize = 13;
        box.MaxLength = 3;
        box.Padding = new Thickness(5, 0, 5, 0);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        ApplyStyle(box, "EdTextBox");
    }

    private static TextBlock GapLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            Margin = new Thickness(7, 0, 10, 0),
        };
        ApplyStyle(label, "EdDimText");
        return label;
    }

    private static int ParseCountdownBox(TextBox box, int max)
    {
        if (!int.TryParse(box.Text.Trim(), out int value)) return 0;
        return Math.Clamp(value, 0, max);
    }
    public FlowStateRail Rail => _rail;

    public void SetFlowState(FlowStepKind current, IReadOnlyList<FlowStepDefinition>? steps = null, bool animate = true)
    {
        _steps = steps ?? FlowStepCatalog.All;
        _rail.SetState(_steps.Select(s => s.Title).ToList(), FlowStepCatalog.Of(current).Title, animate);
        var def = FlowStepCatalog.Of(current);
        _status.Text = $"流：{def.StreamRole} · 控件：{def.Control ?? "无"}";
        _package.Text = $"当前状态：{def.Title} · {def.DataPackage}";
        _jump.Content = $"跳转至：{def.Title}";
        _syncingJumpCombo = true;
        try { _jumpCombo.SelectedIndex = (int)current; }
        finally { _syncingJumpCombo = false; }
        _prev.IsEnabled = current != FlowStepKind.PreMatch;
        _next.Content = current == FlowStepKind.BoScore ? "下一BO" : "下一状态";
    }

    public void SetOnFieldText(string text)
    {
        _onField.Children.Clear();
        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        ApplyStyle(label, "EdTextBase");
        label.FontSize = 12;
        _onField.Children.Add(label);
    }

    /// <summary>只读「当前上场」：和旧版布局一致（队伍块 + 2×2 求生 + 1 监管），没有下拉/按钮/交换。</summary>
    public void SetOnField(
        EsportsDirector.Core.PreMatchTeam? survivorTeam,
        IReadOnlyList<string> survivorIds,
        EsportsDirector.Core.PreMatchTeam? hunterTeam,
        string hunterId)
    {
        _onField.Children.Clear();
        var title = new TextBlock { Text = "当前上场：", Margin = new Thickness(0, 0, 0, 3) };
        ApplyStyle(title, "EdTextBase");
        title.FontSize = 13;
        title.FontWeight = FontWeights.SemiBold;
        _onField.Children.Add(title);

        var blocks = new Grid();
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        var survivorBlock = BuildReadOnlyTeamBlock(survivorTeam, survivorIds, PlayerCamp.Sur);
        Grid.SetColumn(survivorBlock, 0);
        blocks.Children.Add(survivorBlock);
        var hunterBlock = BuildReadOnlyTeamBlock(hunterTeam, [hunterId], PlayerCamp.Hun);
        hunterBlock.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetColumn(hunterBlock, 2);
        blocks.Children.Add(hunterBlock);
        _onField.Children.Add(blocks);
    }

    private Border BuildReadOnlyTeamBlock(
        EsportsDirector.Core.PreMatchTeam? team,
        IReadOnlyList<string> ids,
        PlayerCamp camp)
    {
        var body = new StackPanel();
        if (camp == PlayerCamp.Hun) body.VerticalAlignment = VerticalAlignment.Center;
        var name = new TextBlock
        {
            Text = team?.Name ?? "—",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 4),
        };
        ApplyStyle(name, "EdTextBase");
        name.TextAlignment = TextAlignment.Center;
        body.Children.Add(name);

        var slots = new Grid();
        if (camp == PlayerCamp.Sur)
        {
            slots.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            slots.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            slots.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            slots.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        else
        {
            slots.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < (camp == PlayerCamp.Sur ? 4 : 1); i++)
        {
            var box = new Border
            {
                Height = 34,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(0),
                BorderThickness = new Thickness(1),
                Background = HexBrush("#1B2028"),
                BorderBrush = new SolidColorBrush(CampColor(camp)) { Opacity = 0.55 },
                Child = new TextBlock
                {
                    Text = i < ids.Count && ids[i].Length > 0 ? ids[i] : "—",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            ApplyStyle((TextBlock)box.Child, "EdTextBase");
            if (camp == PlayerCamp.Sur)
            {
                Grid.SetRow(box, i / 2);
                Grid.SetColumn(box, i % 2);
            }
            slots.Children.Add(box);
        }
        body.Children.Add(slots);

        var border = new Border
        {
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(CampColor(camp)) { Opacity = 0.45 },
            Background = new SolidColorBrush(CampColor(camp)) { Opacity = 0.10 },
            Child = body,
        };
        return border;
    }

    public void SetWaitState(bool waiting, string? restoreLabel = null)
        => _wait.Content = waiting
            ? (string.IsNullOrWhiteSpace(restoreLabel) ? "恢复" : "恢复至" + restoreLabel)
            : "等待";

    /// <summary>同一状态下的多张卡：显示成可点的小页签。</summary>
    public void SetSubstages(IReadOnlyList<string> titles, int current)
    {
        // 用户要求：不再显示状态内页签，直接使用原来的功能卡区域。
        _substeps.Children.Clear();
        _substeps.Visibility = Visibility.Collapsed;
        return;
        if (titles.Count <= 1)
        {
            _substeps.Visibility = Visibility.Collapsed;
            return;
        }
        _substeps.Visibility = Visibility.Visible;
        for (int i = 0; i < titles.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = titles[i],
                Height = 28,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 4, 0),
                FontSize = 12,
                FontWeight = i == current ? FontWeights.SemiBold : FontWeights.Normal,
            };
            ApplyStyle(button, i == current ? "AiDPrimaryButton" : "AiDButton");
            button.Click += (_, _) => SubstageRequested?.Invoke(index);
            _substeps.Children.Add(button);
        }
    }

    public void SetNextEnabled(bool enabled) => _next.IsEnabled = enabled;

    public void SetEmergencyState(bool active) => _emergency.Content = active ? "恢复" : "紧急停止";


    private FrameworkElement BuildSetupRow(string label, int kind)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var text = new TextBlock
        {
            Text = label,
            Width = 72,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
        };
        ApplyStyle(text, "EdDimText");
        row.Children.Add(text);

        for (int i = 0; i < 2; i++)
        {
            int teamIndex = i;
            var button = new Button
            {
                Height = 28,
                MinWidth = 100,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(8, 2, 8, 2),
            };
            ApplyStyle(button, "AiDButton");
            button.Click += (_, _) =>
            {
                if (kind == 0) MapPickTeamRequested?.Invoke(teamIndex);
                else if (kind == 1) SurvivorTeamRequested?.Invoke(teamIndex);
                else HunterTeamRequested?.Invoke(teamIndex);
            };
            if (kind == 0) _mapTeamButtons[i] = button;
            else _sideButtons[kind - 1, i] = button;
            row.Children.Add(button);
        }

        return row;
    }

    /// <summary>赛前准备顶部的 BO 级设置：地图选图方 + 求生/监管选边。</summary>
    public void ShowPreMatchSetup(MatchHalfRecord record, PreMatchInfo info)
    {
        _setupRecord = record;
        _setupInfo = info;
        _audioSetupRows.Children.Clear();
        string name0 = info.Team1.DisplayName;
        string name1 = info.Team2.DisplayName;
        for (int i = 0; i < 2; i++)
        {
            if (_mapTeamButtons[i] != null) _mapTeamButtons[i].Content = i == 0 ? name0 : name1;
            if (_sideButtons[0, i] != null) _sideButtons[0, i].Content = i == 0 ? name0 : name1;
            if (_sideButtons[1, i] != null) _sideButtons[1, i].Content = i == 0 ? name0 : name1;
        }

        int bo = record.BoNumber;
        SetSelected(_mapTeamButtons, info.MapPickTeamForBo(bo));
        int survivor = info.SurvivorTeamForBo(bo);
        SetSelected(RowButtons(_sideButtons, 0), survivor);
        SetSelected(RowButtons(_sideButtons, 1), 1 - survivor);
        _setupCard.Visibility = Visibility.Visible;
    }

    private static Button[] RowButtons(Button[,] all, int row)
        => new[] { all[row, 0], all[row, 1] };

    /// <summary>
    /// 每个 BO 的赛前准备里显示「每 BO 切换」的音频下拉；标题就是对应音频选项名。
    /// 只有多条绑定且选了每 BO 切换时 MainWindow 才会传 choices。
    /// </summary>
    public void ShowAudioBoSelectors(IReadOnlyList<AudioBoChoice> choices)
    {
        _audioSetupRows.Children.Clear();
        foreach (AudioBoChoice choice in choices)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var label = new TextBlock
            {
                Text = choice.Title,
                Width = 96,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 10,
            };
            ApplyStyle(label, "EdDimText");
            row.Children.Add(label);

            var combo = new ComboBox
            {
                Height = 26,
                MinWidth = 180,
                ItemsSource = choice.Sources,
                SelectedItem = choice.Selected,
            };
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is string name)
                    AudioBoSourceRequested?.Invoke(choice.Cue, name);
            };
            row.Children.Add(combo);
            _audioSetupRows.Children.Add(row);
        }
    }

    private static void SetSelected(IReadOnlyList<Button> buttons, int selected)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            if (buttons[i] == null) continue;
            ApplyStyle(buttons[i], i == selected ? "AiDPrimaryButton" : "AiDButton");
        }
    }

    private void HidePreMatchSetup()
    {
        _audioSetupRows.Children.Clear();
        _setupCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>赛前准备（BO2+）：中央只显示可增删的人员轮换行。</summary>
    public void ShowRotationEditor(MatchHalfRecord record, PreMatchInfo info)
    {
        _rotationRecord = record;
        _rotationInfo = info;
        _rotationRows.Children.Clear();
        _rotationRows.Visibility = Visibility.Collapsed;
        _rotationAdd.Visibility = Visibility.Collapsed;
        BuildRotationEntries();
        _rotationYes.IsEnabled = _rotationEntries.Count > 0;
        _rotationCard.Visibility = Visibility.Visible;
        _bodyHost.Visibility = Visibility.Collapsed;
        _placeholder.Visibility = Visibility.Collapsed;
        _placeholderPanel.Visibility = Visibility.Collapsed;
    }

    private MatchHalfRecord? _rotationRecord;
    private PreMatchInfo? _rotationInfo;

    private sealed class RotationEntry
    {
        public required string Name { get; init; }
        public required int TeamIndex { get; init; }
        public required PlayerCamp Camp { get; init; }
        public required int Slot { get; init; }
        public required bool IsHunter { get; init; }
        public required IReadOnlyList<string> Candidates { get; init; }
    }

    private void BuildRotationEntries()
    {
        _rotationEntries.Clear();
        if (_rotationInfo is not { } info) return;

        for (int teamIndex = 0; teamIndex < info.Teams.Count; teamIndex++)
        {
            PreMatchTeam team = info.Teams[teamIndex];
            List<string> survivors = team.Survivors
                .Where(player => player.OnFieldOrder > 0)
                .OrderBy(player => player.OnFieldOrder)
                .Select(player => player.Name.Trim())
                .Where(name => name.Length > 0)
                .Take(4)
                .ToList();
            List<string> survivorRoster = team.Survivors
                .Select(player => player.Name.Trim())
                .Where(name => name.Length > 0)
                .ToList();
            for (int slot = 0; slot < survivors.Count; slot++)
            {
                string current = survivors[slot];
                _rotationEntries.Add(new RotationEntry
                {
                    Name = current,
                    TeamIndex = team.Index,
                    Camp = PlayerCamp.Sur,
                    Slot = slot,
                    IsHunter = false,
                    Candidates = survivorRoster
                        .Where(name => !string.Equals(name, current, StringComparison.Ordinal))
                        .ToList(),
                });
            }

            List<string> hunterRoster = team.Hunters
                .Select(player => player.Name.Trim())
                .Where(name => name.Length > 0)
                .ToList();
            string hunter = team.Hunters
                .Where(player => player.OnFieldOrder > 0)
                .OrderBy(player => player.OnFieldOrder)
                .Select(player => player.Name.Trim())
                .FirstOrDefault() ?? hunterRoster.FirstOrDefault() ?? string.Empty;
            if (hunter.Length > 0)
            {
                _rotationEntries.Add(new RotationEntry
                {
                    Name = hunter,
                    TeamIndex = team.Index,
                    Camp = PlayerCamp.Hun,
                    Slot = 0,
                    IsHunter = true,
                    Candidates = hunterRoster
                        .Where(name => !string.Equals(name, hunter, StringComparison.Ordinal))
                        .ToList(),
                });
            }
        }
    }

    private void AddRotationRow()
    {
        if (_rotationEntries.Count == 0) return;
        var used = _rotationRows.Children
            .OfType<Grid>()
            .Select(row => row.Tag as RotationEntry)
            .Where(entry => entry != null)
            .ToList();
        RotationEntry entry = _rotationEntries.FirstOrDefault(candidate => !used.Contains(candidate))
                              ?? _rotationEntries[0];
        BuildRotationRow(entry);
    }

    private void BuildRotationRow(RotationEntry initialEntry)
    {
        var record = _rotationRecord;
        if (record == null) return;

        var row = new Grid { Margin = new Thickness(0, 0, 0, 5), Tag = initialEntry };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        RotationEntry current = initialEntry;
        var starter = new ComboBox { Height = 28, Margin = new Thickness(0, 0, 6, 0) };
        ApplyStyle(starter, "EdComboBox");
        starter.ItemsSource = _rotationEntries.Select(entry => entry.Name).ToList();
        starter.SelectedItem = current.Name;
        Grid.SetColumn(starter, 0);
        row.Children.Add(starter);

        var arrow = new TextBlock
        {
            Text = "轮换为",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11,
        };
        ApplyStyle(arrow, "EdDimText");
        Grid.SetColumn(arrow, 1);
        row.Children.Add(arrow);

        var replacement = new ComboBox { Height = 28, Margin = new Thickness(0, 0, 6, 0) };
        ApplyStyle(replacement, "EdComboBox");
        replacement.ItemsSource = current.Candidates;
        Grid.SetColumn(replacement, 2);
        row.Children.Add(replacement);

        starter.SelectionChanged += (_, _) =>
        {
            if (starter.SelectedItem is not string name) return;
            RotationEntry? next = _rotationEntries.FirstOrDefault(entry => entry.Name == name);
            if (next == null) return;
            current = next;
            row.Tag = next;
            replacement.ItemsSource = next.Candidates;
            replacement.SelectedIndex = -1;
        };

        replacement.SelectionChanged += (_, _) =>
        {
            if (replacement.SelectedItem is not string name) return;
            RotationApplied?.Invoke(record.BoNumber, current.TeamIndex, current.Camp, current.Name, name);
            RotationChanged?.Invoke();
        };

        var remove = new Button { Content = "×", Width = 28, Height = 28 };
        ApplyStyle(remove, "AiDButton");
        remove.Click += (_, _) =>
        {
            RotationApplied?.Invoke(record.BoNumber, current.TeamIndex, current.Camp, current.Name, string.Empty);
            RotationChanged?.Invoke();
            _rotationRows.Children.Remove(row);
        };
        Grid.SetColumn(remove, 3);
        row.Children.Add(remove);

        _rotationRows.Children.Add(row);
    }

    /// <summary>无录入的状态只显示说明，不再塞旧赛程卡。</summary>
    public void ShowPlaceholder(string text)
    {
        _rotationCard.Visibility = Visibility.Collapsed;
        HidePreMatchSetup();
        _bodyHost.Visibility = Visibility.Collapsed;
        _placeholder.Text = text;
        _placeholder.Visibility = Visibility.Visible;
        _placeholderPanel.Visibility = Visibility.Visible;
    }

    public void ShowBody()
    {
        _rotationCard.Visibility = Visibility.Collapsed;
        HidePreMatchSetup();
        _placeholder.Visibility = Visibility.Collapsed;
        _placeholderPanel.Visibility = Visibility.Collapsed;
        _bodyHost.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 摸金模式：隐藏九状态轨道和普通赛程内容，只保留摸金三状态内容。
    /// 「选手信息」入口隐藏；「重填赛果」改成摸金赛果。
    /// </summary>
    public void SetLootModeVisual(bool loot)
    {
        _rail.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _onFieldBorder.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _waitRow.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _nav.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _playerInfoAction.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _reshootAction.Content = loot ? "摸金赛果" : "重填赛果";
        _package.Visibility = loot ? Visibility.Collapsed : Visibility.Visible;
        _setupCard.Visibility = Visibility.Collapsed;
        _substeps.Visibility = Visibility.Collapsed;
        _placeholderPanel.Visibility = Visibility.Collapsed;
        _contentBorder.Padding = loot ? new Thickness(0) : new Thickness(24, 8, 10, 8);
        _bodyHost.Visibility = Visibility.Visible;
    }

    internal void RaisePlayerInfoForProbe() => PlayerInfoRequested?.Invoke();
    internal void RaiseWaitForProbe() => WaitRequested?.Invoke();
    internal void ExpandRotationForProbe()
    {
        if (_rotationRows.Children.Count == 0) AddRotationRow();
    }
    internal void RaiseNextForProbe() => NextRequested?.Invoke();
    internal void RaiseJumpForProbe() => JumpRequested?.Invoke();
    internal void SetStepForProbe(FlowStepKind kind) => SetFlowState(kind);
    internal IReadOnlyList<string> TitlesForProbe => _steps.Select(s => s.Title).ToList();

    private static Button Action(string text, Action click)
    {
        var button = new Button
        {
            Content = text,
            Height = 28,
            Padding = new Thickness(9, 2, 9, 2),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 12,
        };
        ApplyStyle(button, "AiDButton");
        button.Click += (_, _) => click();
        return button;
    }

    private static void ApplyStyle(FrameworkElement element, string key)
    {
        if (Application.Current?.TryFindResource(key) is Style style) element.Style = style;
    }

    private static void ApplyBrush(DependencyObject element, DependencyProperty property, string key)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) element.SetValue(property, brush);
    }

    private static Color CampColor(PlayerCamp camp)
        => camp == PlayerCamp.Sur ? MatchSideColors.SurvivorColor : MatchSideColors.HunterColor;

    private static SolidColorBrush HexBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}







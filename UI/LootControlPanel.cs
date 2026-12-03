using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EsportsDirector.Core;
using EsportsDirector.UI.Flow;

namespace EsportsDirector.UI;

/// <summary>
/// **摸金模式右栏控制板**：赛前准备 / 游戏画面 / 赛后数据三态。
/// 赛前准备只保留选手、赛道、开场倒计时；游戏画面可录入本场赛果（选手 + 得分）；
/// 赛后数据用「摸金得分背景.jpg」显示「本场得分」与「选手：得分」。
/// </summary>
internal sealed class LootControlPanel : UserControl
{
    private readonly MainWindow _main;
    private readonly Button[] _stateButtons = new Button[3];
    private readonly Grid _preMatchPanel;
    private readonly Grid _gameplayPanel;
    private readonly Grid _postGamePanel;
    private readonly TextBox _playerInput;
    private readonly ComboBox _platformCombo;
    private readonly TextBox _minuteInput;
    private readonly TextBox _secondInput;
    private readonly TextBox _gamePlayerInput;
    private readonly TextBox _gameScoreInput;
    private readonly TextBlock _hint;
    private bool _syncing;
    private FlowStepKind _state = FlowStepKind.PreMatch;

    private static readonly string[] PlatformLabels = ["手机", "PC"];
    private static readonly string[] StateLabels = ["赛前准备", "游戏画面", "赛后数据"];

    public LootControlPanel(MainWindow main)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        Focusable = false;

        var root = new Grid { Background = Brushes.Transparent };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var stateBar = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
        for (int i = 0; i < StateLabels.Length; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = StateLabels[i],
                Height = 30,
                Margin = new Thickness(index == 0 ? 0 : 2, 0, index == 2 ? 0 : 2, 0),
            };
            if (EditorChrome.Style("AiDButton") is { } style) button.Style = style;
            button.Click += (_, _) => ShowState(index switch
            {
                1 => FlowStepKind.Gameplay,
                2 => FlowStepKind.PostGame,
                _ => FlowStepKind.PreMatch,
            });
            _stateButtons[i] = button;
            stateBar.Children.Add(button);
        }
        Grid.SetRow(stateBar, 0);
        root.Children.Add(stateBar);

        var body = new Grid();
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ---- 赛前准备：当前上场 / 赛道 / 开场倒计时（没有地图与选边） ----
        _preMatchPanel = new Grid();
        _preMatchPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _preMatchPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        (Border playerCard, StackPanel playerContent) = Card("当前上场");
        _playerInput = new TextBox
        {
            Height = 32,
            MinWidth = 240,
            Margin = new Thickness(0, 0, 0, 8),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (EditorChrome.Style("EdTextBox") is { } textBoxStyle) _playerInput.Style = textBoxStyle;
        _playerInput.TextChanged += (_, _) => OnPlayerNameChanged();
        playerContent.Children.Add(_playerInput);

        var platformRow = new Grid();
        platformRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        platformRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var platformLabel = new TextBlock
        {
            Text = "赛道",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        if (EditorChrome.Style("EdDimText") is { } dimStyle) platformLabel.Style = dimStyle;
        Grid.SetColumn(platformLabel, 0);
        platformRow.Children.Add(platformLabel);

        _platformCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 140,
            Height = 30,
        };
        if (EditorChrome.Style("EdComboBox") is { } comboStyle) _platformCombo.Style = comboStyle;
        foreach (string label in PlatformLabels) _platformCombo.Items.Add(label);
        _platformCombo.SelectionChanged += (_, _) => OnPlatformChanged();
        Grid.SetColumn(_platformCombo, 1);
        platformRow.Children.Add(_platformCombo);
        playerContent.Children.Add(platformRow);

        _hint = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        if (EditorChrome.Style("EdDimText") is { } hintStyle) _hint.Style = hintStyle;
        playerContent.Children.Add(_hint);
        Grid.SetRow(playerCard, 0);
        _preMatchPanel.Children.Add(playerCard);

        (Border countdownCard, StackPanel countdownContent) = Card("开场倒计时");
        var countdownRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _minuteInput = CreateNumberBox(46);
        _minuteInput.TextChanged += (_, _) => OnCountdownChanged();
        countdownRow.Children.Add(_minuteInput);
        countdownRow.Children.Add(Caption("分"));
        _secondInput = CreateNumberBox(46);
        _secondInput.TextChanged += (_, _) => OnCountdownChanged();
        countdownRow.Children.Add(_secondInput);
        countdownRow.Children.Add(Caption("秒"));
        countdownContent.Children.Add(countdownRow);
        var countdownHint = new TextBlock
        {
            Text = "「赛前」状态的开场倒计时从这里取时间（默认 5:00）。",
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        if (EditorChrome.Style("EdDimText") is { } countdownHintStyle) countdownHint.Style = countdownHintStyle;
        countdownContent.Children.Add(countdownHint);
        countdownCard.Margin = new Thickness(0);
        Grid.SetRow(countdownCard, 1);
        _preMatchPanel.Children.Add(countdownCard);
        body.Children.Add(_preMatchPanel);

        // ---- 游戏画面：录入赛果 ----
        _gameplayPanel = new Grid();
        (Border resultCard, StackPanel resultContent) = Card("游戏画面 · 赛果");
        var gamePlayerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        gamePlayerRow.Children.Add(Caption("选手"));
        _gamePlayerInput = new TextBox
        {
            Height = 32,
            Width = 240,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (EditorChrome.Style("EdTextBox") is { } gamePlayerStyle) _gamePlayerInput.Style = gamePlayerStyle;
        _gamePlayerInput.TextChanged += (_, _) => OnGamePlayerChanged();
        gamePlayerRow.Children.Add(_gamePlayerInput);
        resultContent.Children.Add(gamePlayerRow);

        var scoreRow = new StackPanel { Orientation = Orientation.Horizontal };
        scoreRow.Children.Add(Caption("得分"));
        _gameScoreInput = new TextBox
        {
            Height = 32,
            Width = 120,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        if (EditorChrome.Style("EdTextBox") is { } gameScoreStyle) _gameScoreInput.Style = gameScoreStyle;
        _gameScoreInput.TextChanged += (_, _) => OnGameScoreChanged();
        scoreRow.Children.Add(_gameScoreInput);
        resultContent.Children.Add(scoreRow);
        _gameplayPanel.Children.Add(resultCard);
        _gameplayPanel.Visibility = Visibility.Collapsed;
        body.Children.Add(_gameplayPanel);

        // ---- 赛后数据：画面内容由专属 overlay 控件输出，右栏不重复绘制 ----
        _postGamePanel = new Grid();
        _postGamePanel.Visibility = Visibility.Collapsed;
        body.Children.Add(_postGamePanel);

        Content = root;
        RefreshStateButtons();
        SyncFromModel();
    }

    internal FrameworkElement Root => this;

    internal FlowStepKind CurrentState => _state;

    public event Action<FlowStepKind>? StateChanged;

    internal void ShowGameplay() => ShowState(FlowStepKind.Gameplay);

    internal void ShowState(FlowStepKind state)
    {
        _state = state is FlowStepKind.PreMatch or FlowStepKind.Gameplay or FlowStepKind.PostGame
            ? state
            : FlowStepKind.PreMatch;
        _preMatchPanel.Visibility = _state == FlowStepKind.PreMatch ? Visibility.Visible : Visibility.Collapsed;
        _gameplayPanel.Visibility = _state == FlowStepKind.Gameplay ? Visibility.Visible : Visibility.Collapsed;
        _postGamePanel.Visibility = _state == FlowStepKind.PostGame ? Visibility.Visible : Visibility.Collapsed;
        RefreshStateButtons();
        SyncFromModel();
        StateChanged?.Invoke(_state);
    }

    private void RefreshStateButtons()
    {
        int selected = StateIndex(_state);
        for (int i = 0; i < _stateButtons.Length; i++)
        {
            if (EditorChrome.Style(i == selected ? "AiDPrimaryButton" : "AiDButton") is { } style)
                _stateButtons[i].Style = style;
        }
    }

    private static int StateIndex(FlowStepKind state) => state switch
    {
        FlowStepKind.Gameplay => 1,
        FlowStepKind.PostGame => 2,
        _ => 0,
    };

    private static (Border Border, StackPanel Content) Card(string title)
    {
        var header = new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 8) };
        if (EditorChrome.Style("EdHeaderText") is { } headerStyle) header.Style = headerStyle;
        var content = new StackPanel();
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(content);
        var border = new Border
        {
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8),
        };
        if (EditorChrome.Style("EdCard") is { } cardStyle) border.Style = cardStyle;
        border.Child = stack;
        return (border, content);
    }

    private static TextBox CreateNumberBox(double width)
    {
        var box = new TextBox
        {
            Width = width,
            Height = 30,
            Margin = new Thickness(0, 0, 4, 0),
            MinWidth = 20,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        if (EditorChrome.Style("EdTextBox") is { } style) box.Style = style;
        return box;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 42,
        };
        if (EditorChrome.Style("EdDimText") is { } style) block.Style = style;
        return block;
    }

    internal void SyncFromModel()
    {
        _syncing = true;
        try
        {
            MatchSchedule schedule = _main.Project.Schedule;
            _playerInput.Text = schedule.LootPlayerName;
            _platformCombo.SelectedIndex = schedule.LootPlayerPlatform == LootPlayerPlatform.Pc ? 1 : 0;
            int total = Math.Clamp(_main.Project.OpeningCountdownSeconds, 0, DirectorProject.MaxOpeningCountdownSeconds);
            _minuteInput.Text = (total / 60).ToString(CultureInfo.InvariantCulture);
            _secondInput.Text = (total % 60).ToString(CultureInfo.InvariantCulture);
            _gamePlayerInput.Text = schedule.LootPlayerName;
            _gameScoreInput.Text = schedule.LootScore?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            UpdateHint();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateHint()
    {
        MatchSchedule schedule = _main.Project.Schedule;
        _hint.Text = string.IsNullOrWhiteSpace(schedule.LootPlayerName)
            ? "选手名为空：overlay 第二行名字留空，赛道图标照常显示。"
            : $"当前上场：{schedule.LootPlayerName.Trim()} · {schedule.LootPlayerPlatform.Label()}";
    }

    private void OnPlayerNameChanged()
    {
        if (_syncing) return;
        _main.Project.Schedule.LootPlayerName = _playerInput.Text ?? string.Empty;
        _syncing = true;
        try { _gamePlayerInput.Text = _playerInput.Text; } finally { _syncing = false; }
        UpdateHint();
        _main.RefreshOverlayForProbe();
    }

    private void OnGamePlayerChanged()
    {
        if (_syncing) return;
        _main.Project.Schedule.LootPlayerName = _gamePlayerInput.Text ?? string.Empty;
        _syncing = true;
        try { _playerInput.Text = _gamePlayerInput.Text; } finally { _syncing = false; }
        UpdateHint();
        _main.RefreshOverlayForProbe();
    }

    private void OnPlatformChanged()
    {
        if (_syncing) return;
        _main.Project.Schedule.LootPlayerPlatform =
            _platformCombo.SelectedIndex == 1 ? LootPlayerPlatform.Pc : LootPlayerPlatform.Phone;
        UpdateHint();
        _main.RefreshOverlayForProbe();
    }

    private void OnGameScoreChanged()
    {
        if (_syncing) return;
        string text = _gameScoreInput.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            _main.Project.Schedule.LootScore = null;
        }
        else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int score))
        {
            _main.Project.Schedule.LootScore = Math.Max(0, score);
        }
        _main.RefreshOverlayForProbe();
    }

    private void OnCountdownChanged()
    {
        if (_syncing) return;
        int minutes = ParseClamped(_minuteInput.Text, 0, 119);
        int seconds = ParseClamped(_secondInput.Text, 0, 59);
        int total = Math.Clamp(minutes * 60 + seconds, 0, DirectorProject.MaxOpeningCountdownSeconds);
        _main.Project.OpeningCountdownSeconds = total;
        LiveControlState live = _main.Project.LiveControl;
        if (!live.EmergencyPaused && live.Segment == LiveSegment.Opening)
            live.CountdownRemainingSeconds = total;
        _main.RefreshOverlayForProbe();
    }

    private static int ParseClamped(string? text, int min, int max)
    {
        if (!int.TryParse(text, out int value)) return min;
        return Math.Clamp(value, min, max);
    }

    // ================================================================ 探针
    internal TextBox PlayerInputForProbe => _playerInput;
    internal ComboBox PlatformComboForProbe => _platformCombo;
    internal TextBox MinuteInputForProbe => _minuteInput;
    internal TextBox SecondInputForProbe => _secondInput;
    internal TextBox GamePlayerInputForProbe => _gamePlayerInput;
    internal TextBox GameScoreInputForProbe => _gameScoreInput;
    internal string StateTextForProbe => StateLabels[StateIndex(_state)];
    internal TextBlock HintForProbe => _hint;
    internal string PlatformLabelForProbe => PlatformLabels[Math.Clamp(_platformCombo.SelectedIndex, 0, 1)];
    internal void SyncForProbe() => SyncFromModel();
}

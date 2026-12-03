using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// **「流选择」对话框**（1.0.96，用户需求「流与控件控制」）：给四路流分别绑定视频源。
/// <para>一路流 = 视频流列表里的一路源（窗口捕捉 / 显示器 / 媒体文件…）。角色固定四个：
/// 开场视频 / 背景流 / 转场视频 / 游戏画面；没绑定的角色回落到场景合成（照旧显示全部视频源）。</para>
/// <para>刻意做成纯代码对话框（与 <see cref="StreamDialog"/> 同一套风格）：深色、无系统标题栏、
/// 每一行一个「选择…」按钮 → 弹 <see cref="PickerWindow"/> 列出全部视频源。</para>
/// </summary>
public sealed class LiveStreamDialog : Window
{
    private readonly IReadOnlyList<DirectorSource> _sources;
    private readonly IReadOnlyList<AudioSourceBase> _audioSources;
    private readonly AudioFlowState _audioFlow;
    private readonly Dictionary<LiveStreamRole, Button> _buttons = new();
    private readonly Dictionary<LiveStreamRole, Guid?> _bindings = new();
    private readonly Dictionary<AudioCueKind, TextBlock> _audioValues = new();
    private readonly Dictionary<AudioCueKind, ComboBox> _audioModes = new();
    private readonly Dictionary<AudioCueKind, Button> _audioAddButtons = new();
    private readonly Dictionary<AudioCueKind, Button> _audioClearButtons = new();

    /// <summary>打开对话框。<paramref name="current"/> = 工程里的当前绑定；确定后写回。</summary>
    public LiveStreamDialog(IEnumerable<DirectorSource> sources, LiveControlState state,
        AudioFlowState? audioFlow = null)
    {
        _sources = sources.OfType<VideoSource>().Cast<DirectorSource>().ToList();
        _audioSources = sources.OfType<AudioSourceBase>().ToList();
        _audioFlow = new AudioFlowState();
        if (audioFlow != null) _audioFlow.CopyFrom(audioFlow);

        Title = "流选择";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = EditorChrome.Brush("EdWindowBg", Brushes.Black);
        Foreground = EditorChrome.Brush("EdText", Brushes.White);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = EditorChrome.Font("EdFontBody", 12);
        ShowInTaskbar = false;

        foreach (LiveStreamRole role in LiveFlow.Roles)
            _bindings[role] = ParseId(state.StreamIdFor(role));

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid header = EditorChrome.WindowHeader(this, "流选择", out Button close);
        root.Children.Add(header);

        var body = new StackPanel { Margin = new Thickness(16, 10, 16, 6) };
        body.Children.Add(EditorChrome.Dim("每一路流绑定一个视频源；没有绑定的角色按场景合成显示（全部视频源叠加）。"));
        body.Children.Add(EditorChrome.Dim(
            "「游戏画面」给「选点」和「队伍一二得分」；「转场视频」给「转场视频」；" +
            "「转场」只出转场控件、不放视频。"));
        body.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });

        foreach (LiveStreamRole role in LiveFlow.Roles)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = role.Label(),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = EditorChrome.Brush("EdText", Brushes.White),
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var value = new TextBlock
            {
                Text = DescribeBinding(role),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = EditorChrome.Brush("EdDimText", Brushes.Gray),
            };
            Grid.SetColumn(value, 1);
            row.Children.Add(value);

            var pick = new Button
            {
                Content = "选择…",
                MinWidth = 74,
                MinHeight = 26,
                Padding = new Thickness(10, 4, 10, 4),
            };
            if (EditorChrome.Style("EdBoButton") is { } style) pick.Style = style;
            LiveStreamRole captured = role;
            pick.Click += (_, _) =>
            {
                if (PickSource(role) is not { } picked) return;
                _bindings[captured] = picked;
                value.Text = DescribeBinding(captured);
            };
            Grid.SetColumn(pick, 2);
            row.Children.Add(pick);
            _buttons[role] = pick;

            body.Children.Add(row);
        }

        body.Children.Add(new Separator { Margin = new Thickness(0, 10, 0, 8) });
        var audioTitle = new TextBlock
        {
            Text = "音频流绑定",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 2),
        };
        body.Children.Add(audioTitle);
        body.Children.Add(EditorChrome.Dim(
            "按流程状态播放：赛前 / BP / 场间 / 游戏 / 转场视频。BP、场间可绑定多条；" +
            "除游戏音乐和转场视频音乐外，开始 / 结束都有淡入淡出。"));

        foreach (AudioCueKind cue in AudioCueKinds.All)
            body.Children.Add(BuildAudioRow(cue));

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 6, 16, 14),
        };
        var ok = new Button { Content = "确定", MinWidth = 88, MinHeight = 28, Padding = new Thickness(12, 5, 12, 5) };
        if (EditorChrome.Style("EdAccentButton") is { } okStyle) ok.Style = okStyle;
        ok.Click += (_, _) =>
        {
            DialogResult = true;
            Close();
        };
        var cancel = new Button { Content = "取消", MinWidth = 88, MinHeight = 28, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        if (EditorChrome.Style("EdBoButton") is { } cancelStyle) cancel.Style = cancelStyle;
        cancel.Click += (_, _) =>
        {
            DialogResult = false;
            Close();
        };
        footer.Children.Add(ok);
        footer.Children.Add(cancel);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = new Border
        {
            Background = EditorChrome.Brush("EdWindowBg", Brushes.Black),
            Child = root,
        };
    }

    /// <summary>确定后：某一角色绑定的源 Id（null = 不绑定）。</summary>
    public Guid? BindingFor(LiveStreamRole role) => _bindings.TryGetValue(role, out Guid? id) ? id : null;

    private readonly Dictionary<AudioCueKind, FrameworkElement> _audioModeRows = new();
    private bool _audioRefreshing;

    private FrameworkElement BuildAudioRow(AudioCueKind cue)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = cue.Label(),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = EditorChrome.Brush("EdText", Brushes.White),
        };
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var value = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = EditorChrome.Brush("EdDimText", Brushes.Gray),
        };
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        _audioValues[cue] = value;

        var add = new Button
        {
            Content = cue.AllowsMultiple() ? "添加…" : "选择…",
            MinWidth = 74,
            MinHeight = 26,
            Padding = new Thickness(10, 4, 10, 4),
        };
        if (EditorChrome.Style("EdBoButton") is { } style) add.Style = style;
        AudioCueKind captured = cue;
        add.Click += (_, _) => PickAudio(captured);
        Grid.SetColumn(add, 2);
        row.Children.Add(add);
        _audioAddButtons[cue] = add;

        var clear = new Button
        {
            Content = "清空",
            MinWidth = 52,
            MinHeight = 26,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(6, 0, 0, 0),
            Visibility = cue.AllowsMultiple() ? Visibility.Visible : Visibility.Collapsed,
        };
        if (EditorChrome.Style("EdBoButton") is { } clearStyle) clear.Style = clearStyle;
        clear.Click += (_, _) =>
        {
            _audioFlow[captured].Clear();
            RefreshAudioRow(captured);
        };
        Grid.SetColumn(clear, 3);
        row.Children.Add(clear);
        _audioClearButtons[cue] = clear;
        panel.Children.Add(row);

        if (cue.AllowsMultiple())
        {
            var modeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(96, 3, 0, 0),
            };
            modeRow.Children.Add(new TextBlock
            {
                Text = "多条时：",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = EditorChrome.Brush("EdDimText", Brushes.Gray),
                Margin = new Thickness(0, 0, 6, 0),
            });
            var mode = new ComboBox
            {
                MinWidth = 190,
                Height = 26,
                ItemsSource = new[] { "表单循环", "每BO切换，BO内循环" },
                SelectedIndex = _audioFlow[cue].MultiMode == AudioMultiMode.PerBoLoop ? 1 : 0,
            };
            mode.SelectionChanged += (_, _) =>
            {
                if (_audioRefreshing) return;
                _audioFlow[captured].MultiMode = mode.SelectedIndex == 1
                    ? AudioMultiMode.PerBoLoop
                    : AudioMultiMode.ListLoop;
            };
            _audioModes[cue] = mode;
            modeRow.Children.Add(mode);
            _audioModeRows[cue] = modeRow;
            panel.Children.Add(modeRow);
        }

        RefreshAudioRow(cue);
        return panel;
    }

    private void RefreshAudioRow(AudioCueKind cue)
    {
        AudioCueBinding binding = _audioFlow[cue];
        _audioRefreshing = true;
        try
        {
            _audioValues[cue].Text = binding.SourceNames.Count == 0
                ? "（不绑定）"
                : string.Join("、", binding.SourceNames);
            _audioAddButtons[cue].Content = binding.AllowsMultiple ? "添加…" : "选择…";
            if (_audioClearButtons.TryGetValue(cue, out Button? clear))
                clear.Visibility = binding.AllowsMultiple ? Visibility.Visible : Visibility.Collapsed;
            if (_audioModeRows.TryGetValue(cue, out FrameworkElement? modeRow))
                modeRow.Visibility = binding.SourceNames.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_audioModes.TryGetValue(cue, out ComboBox? mode))
                mode.SelectedIndex = binding.MultiMode == AudioMultiMode.PerBoLoop ? 1 : 0;
        }
        finally
        {
            _audioRefreshing = false;
        }
    }

    private void PickAudio(AudioCueKind cue)
    {
        AudioCueBinding binding = _audioFlow[cue];
        var items = new List<PickerItem>();
        if (!binding.AllowsMultiple) items.Add(new PickerItem("（不绑定）", string.Empty));
        foreach (AudioSourceBase source in _audioSources
                     .Where(source => !binding.SourceNames.Contains(source.Name, StringComparer.OrdinalIgnoreCase)))
        {
            items.Add(new PickerItem($"{source.Name} · {source.Kind.DisplayName()}", source.Name));
        }
        if (items.Count == 0)
        {
            MessageBox.Show(this, "音频流列表里没有可用音频源。先在主窗口「音频流」里添加。", "没有音频流",
                MessageBoxButton.OK, MessageBoxImage.Asterisk);
            return;
        }

        var picker = new PickerWindow($"为「{cue.Label()}」选择音频流",
            binding.AllowsMultiple ? "选择一条加入绑定；可重复添加多条。" : "选择一条音频流。",
            items)
        {
            Owner = this,
        };
        if (picker.ShowDialog() != true || picker.Selected == null) return;

        string name = picker.Selected.Value as string ?? string.Empty;
        if (name.Length == 0)
        {
            binding.Clear();
        }
        else if (binding.AllowsMultiple)
        {
            binding.AddSource(name);
        }
        else
        {
            binding.SetSources([name]);
        }
        RefreshAudioRow(cue);
    }

    /// <summary>把音频绑定写进工程状态；确定后调用。</summary>
    public void ApplyAudioTo(AudioFlowState target) => target.CopyFrom(_audioFlow);

    /// <summary>把四路绑定一次性写进状态（只改 role→源，不动当前段 / 控件）。</summary>
    public void ApplyTo(LiveControlState state)
    {
        foreach (LiveStreamRole role in LiveFlow.Roles)
            state.BindStream(role, BindingFor(role));
    }

    private string DescribeBinding(LiveStreamRole role)
    {
        if (_bindings[role] is not { } id) return "（不绑定：按场景合成显示）";
        DirectorSource? source = _sources.FirstOrDefault(s => s.Id == id);
        return source?.Name ?? "（源已删除）";
    }

    /// <summary>弹视频源选择（含「不绑定」）。取消 → null（调用方保留原绑定）。</summary>
    private Guid? PickSource(LiveStreamRole role)
    {
        var items = new List<PickerItem>
        {
            new("（不绑定）", Guid.Empty),
        };
        items.AddRange(_sources.Select(source => new PickerItem($"{source.Name} · {source.Kind.DisplayName()}", source.Id)));

        var picker = new PickerWindow($"为「{role.Label()}」选择视频源", "选一个视频流列表里的源；它只在当前角色生效。", items)
        {
            Owner = this,
        };
        if (picker.ShowDialog() != true) return null;

        var selected = picker.Selected;
        if (selected == null) return null;
        return selected.Value is Guid id && id != Guid.Empty ? id : null;
    }

    private static Guid? ParseId(string? raw)
        => Guid.TryParse(raw, out Guid id) ? id : null;

    /// <summary>探针用：某一路流当前显示的源名。</summary>
    internal string DescribeBindingForProbe(LiveStreamRole role) => DescribeBinding(role);

    /// <summary>探针 / 截图：四路流现在显示的绑定摘要（「开场视频：xxx」）。</summary>
    internal IReadOnlyList<string> RowSummariesForProbe
        => LiveFlow.Roles.Select(role => role.Label() + "：" + DescribeBinding(role)).ToList();
}

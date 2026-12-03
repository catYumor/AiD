using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 选手信息里的「首发阵容」：严格沿用赛程「当前上场」的两队分块样式。
/// 每队一个色块，块内 2×2 求生 + 1 监管；共 10 人。
/// </summary>
internal sealed class PreMatchStartersEditor : UserControl
{
    private readonly PreMatchInfo _info;
    private readonly ScheduleSlotPicker[,] _survivor = new ScheduleSlotPicker[2, 4];
    private readonly ScheduleSlotPicker[] _hunter = new ScheduleSlotPicker[2];
    private readonly string[,] _selectedSurvivor = new string[2, 4];
    private readonly string[] _selectedHunter = new string[2];
    private readonly Border[] _teamBlocks = new Border[2];
    private readonly TextBlock[] _teamNames = new TextBlock[2];
    private bool _syncing;

    public event Action? Changed;

    public PreMatchStartersEditor(PreMatchInfo info)
    {
        _info = info;
        var root = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var title = new TextBlock
        {
            Text = "首发阵容：",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 2),
        };
        if (Application.Current?.TryFindResource("EdTextBase") is Style titleStyle) title.Style = titleStyle;
        root.Children.Add(title);

        var blocks = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        blocks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (int teamIndex = 0; teamIndex < 2; teamIndex++)
        {
            PreMatchTeam team = info.Teams[teamIndex];
            var block = new Border
            {
                Background = Tint(team.ThemeColor, 0.16),
                BorderBrush = team.ThemeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(5, 4, 5, 4),
                Margin = new Thickness(teamIndex == 0 ? 0 : 3, 0, teamIndex == 0 ? 3 : 0, 0),
            };

            var body = new StackPanel();
            var teamName = new TextBlock
            {
                Text = team.DisplayName,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = team.ThemeBrush,
                Margin = new Thickness(0, 0, 0, 3),
            };
            body.Children.Add(teamName);
            _teamBlocks[teamIndex] = block;
            _teamNames[teamIndex] = teamName;
            team.PropertyChanged += OnTeamPropertyChanged;

            body.Children.Add(SectionLabel("求生者"));
            var survivorGrid = new Grid();
            survivorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            survivorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            survivorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            survivorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int slot = 0; slot < 4; slot++)
            {
                int index = slot;
                var picker = NewPicker(team, teamIndex, slot, isHunter: false);
                picker.Root.Margin = new Thickness(0, 0, 2, 2);
                Grid.SetRow(picker.Root, slot / 2);
                Grid.SetColumn(picker.Root, slot % 2);
                survivorGrid.Children.Add(picker.Root);
                _survivor[teamIndex, slot] = picker;
            }
            body.Children.Add(survivorGrid);

            body.Children.Add(SectionLabel("监管者"));
            var hunter = NewPicker(team, teamIndex, 0, isHunter: true);
            _hunter[teamIndex] = hunter;
            body.Children.Add(hunter.Root);

            block.Child = body;
            Grid.SetColumn(block, teamIndex);
            blocks.Children.Add(block);
        }

        root.Children.Add(blocks);
        Content = root;
        Unloaded += (_, _) =>
        {
            foreach (PreMatchTeam team in _info.Teams) team.PropertyChanged -= OnTeamPropertyChanged;
        };
        Refresh();
    }

    private void OnTeamPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not PreMatchTeam team) return;
        if (e.PropertyName is not (nameof(PreMatchTeam.ThemeColor)
            or nameof(PreMatchTeam.ThemeBrush)
            or nameof(PreMatchTeam.Name)
            or nameof(PreMatchTeam.DisplayName))) return;

        int teamIndex = _info.Teams.IndexOf(team);
        if (teamIndex is < 0 or > 1) return;
        Border block = _teamBlocks[teamIndex];
        TextBlock name = _teamNames[teamIndex];
        if (block == null || name == null) return;

        block.Background = Tint(team.ThemeColor, 0.16);
        block.BorderBrush = team.ThemeBrush;
        name.Foreground = team.ThemeBrush;
        name.Text = team.DisplayName;
    }

    private static TextBlock SectionLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Margin = new Thickness(1, 2, 0, 1),
        };
        if (Application.Current?.TryFindResource("EdDimText") is Style style) label.Style = style;
        return label;
    }

    private static SolidColorBrush Tint(string hex, double alpha)
    {
        try
        {
            Color color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), 0x3D, 0x8B, 0xB5));
        }
    }

    private ScheduleSlotPicker NewPicker(PreMatchTeam team, int teamIndex, int slot, bool isHunter)
    {
        return new ScheduleSlotPicker(
            isHunter ? "监管上场" : "求生上场",
            44,
            () => BuildOptions(team, teamIndex, slot, isHunter),
            item =>
            {
                if (_syncing) return;
                string name = item?.Name ?? string.Empty;
                if (isHunter) _selectedHunter[teamIndex] = name;
                else _selectedSurvivor[teamIndex, slot] = name;
                ApplyFromSelection();
                // 选择器自己只负责收起；这里必须把选中名字写回显示框，并同步其它格的候选。
                Refresh();
            },
            _ => { },
            null,
            compact: true,
            ellipsis: true,
            allowEmpty: false,
            showThumbnails: false);
    }

    private List<ScheduleSlotOption> BuildOptions(PreMatchTeam team, int teamIndex, int slot, bool isHunter)
    {
        IReadOnlyList<PreMatchPlayer> roster = isHunter ? team.Hunters : team.Survivors;
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (isHunter)
        {
            for (int i = 0; i < 2; i++)
            {
                string value = _selectedHunter[i] ?? string.Empty;
                if (i != teamIndex && value.Length > 0) used.Add(value);
            }
        }
        else
        {
            for (int i = 0; i < 2; i++)
                for (int s = 0; s < 4; s++)
                {
                    string value = _selectedSurvivor[i, s] ?? string.Empty;
                    if ((i != teamIndex || s != slot) && value.Length > 0)
                        used.Add(value);
                }
        }

        var result = new List<ScheduleSlotOption>();
        foreach (PreMatchPlayer player in roster)
        {
            string name = player.Name.Trim();
            if (name.Length == 0) continue;
            var item = new GamePoolItem { Name = name };
            result.Add(ScheduleSlotOption.Of(item, !used.Contains(name), used.Contains(name) ? "已选" : string.Empty));
        }
        return result;
    }

    private void Refresh()
    {
        _syncing = true;
        try
        {
            for (int teamIndex = 0; teamIndex < 2; teamIndex++)
            {
                PreMatchTeam team = _info.Teams[teamIndex];
                Array.Clear(_selectedSurvivor, teamIndex * 4, 4);
                foreach (PreMatchPlayer player in team.Survivors)
                {
                    if (player.OnFieldOrder is < 1 or > 4) continue;
                    _selectedSurvivor[teamIndex, player.OnFieldOrder - 1] = player.Name.Trim();
                }
                for (int slot = 0; slot < 4; slot++)
                    _survivor[teamIndex, slot].Show(_selectedSurvivor[teamIndex, slot] ?? string.Empty);

                _selectedHunter[teamIndex] = team.Hunters
                    .Where(player => player.OnFieldOrder > 0)
                    .OrderBy(player => player.OnFieldOrder)
                    .Select(player => player.Name.Trim())
                    .FirstOrDefault() ?? string.Empty;
                _hunter[teamIndex].Show(_selectedHunter[teamIndex]);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ApplyFromSelection()
    {
        for (int teamIndex = 0; teamIndex < 2; teamIndex++)
        {
            PreMatchTeam team = _info.Teams[teamIndex];
            foreach (PreMatchPlayer player in team.Survivors) player.OnFieldOrder = 0;
            for (int slot = 0; slot < 4; slot++)
            {
                string name = _selectedSurvivor[teamIndex, slot] ?? string.Empty;
                if (name.Length == 0) continue;
                PreMatchPlayer? player = team.Survivors.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name.Trim(), name, StringComparison.Ordinal));
                if (player != null) player.OnFieldOrder = slot + 1;
            }

            foreach (PreMatchPlayer player in team.Hunters) player.OnFieldOrder = 0;
            PreMatchPlayer? hunter = team.Hunters.FirstOrDefault(candidate =>
                string.Equals(candidate.Name.Trim(), _selectedHunter[teamIndex], StringComparison.Ordinal));
            if (hunter != null) hunter.OnFieldOrder = 1;
        }
        Changed?.Invoke();
    }
}

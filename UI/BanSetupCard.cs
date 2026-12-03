using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// **本局 BP 设置**（2.3.1，用户第二轮改版）：不再按「轮次 + 每轮数量」排，而是显示**双方 BP 顺序**：
/// 每个格子 = 一个 ban / 选用槽位，编号 1..N；蓝 = 求生角色，红 = 监管角色，× = 禁用。
/// 顶部两个 ban 总数可调；中间顺序可拖拽调整；只覆盖当前半场，优先级高于规则。
/// </summary>
internal sealed class BanSetupCard : ScheduleCard
{
    public const string CardTitle = "本局BP设置";

    private readonly TextBox _surTotalBox;
    private readonly TextBox _hunTotalBox;
    private readonly WrapPanel _sequence = new();
    private readonly List<Control> _editable = new();
    private readonly List<MatchStepAction> _slots = new();
    private bool _suppressCommit;
    private bool _dragEnabled = true;
    private int _dragIndex = -1;
    private Point _dragStart;

    public BanSetupCard(ScheduleFlowContext context, int number)
        : base(context, number, CardTitle)
    {
        (_surTotalBox, FrameworkElement surLine) = BuildTotalLine("求生者禁用", "个监管者");
        (_hunTotalBox, FrameworkElement hunLine) = BuildTotalLine("监管者禁用", "个求生者");

        var totals = new Grid { Margin = new Thickness(4, 0, 4, 8) };
        totals.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        totals.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        totals.Children.Add(surLine);
        Grid.SetColumn(hunLine, 1);
        totals.Children.Add(hunLine);

        var header = new Grid { Margin = new Thickness(4, 0, 4, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "BP 顺序（拖拽调整）",
            FontWeight = FontWeights.SemiBold,
            Foreground = EditorChrome.Brush("EdText", Brushes.White),
        };
        Grid.SetColumn(title, 0);
        header.Children.Add(title);
        var legend = new TextBlock
        {
            Text = "蓝 = 求生 · 红 = 监管 · × = 禁用",
            Foreground = EditorChrome.Brush("EdTextDim", Brushes.Gray),
            FontSize = EditorChrome.Font("EdFontCaption", 11),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(legend, 1);
        header.Children.Add(legend);

        _sequence.AllowDrop = true;
        _sequence.Margin = new Thickness(2, 0, 2, 0);

        Content.Children.Add(totals);
        Content.Children.Add(header);
        Content.Children.Add(_sequence);

        RebuildSequence();
    }

    private (TextBox Box, FrameworkElement Line) BuildTotalLine(string label, string unit)
    {
        var box = new TextBox
        {
            Text = "0",
            Width = 42,
            MinHeight = 26,
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };
        if (EditorChrome.Style("EdTextBox") is { } style) box.Style = style;
        box.LostFocus += (_, _) => CommitTotals();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) CommitTotals();
        };
        _editable.Add(box);

        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        line.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = EditorChrome.Brush("EdText", Brushes.White),
            FontSize = EditorChrome.Font("EdFontBody", 12),
        });
        line.Children.Add(box);
        line.Children.Add(new TextBlock
        {
            Text = unit,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = EditorChrome.Brush("EdTextDim", Brushes.Gray),
            FontSize = EditorChrome.Font("EdFontCaption", 11),
        });
        return (box, line);
    }

    protected override void OnLoad() => RebuildSequence();

    protected override void OnSetEnabled(bool enabled)
    {
        foreach (Control control in _editable) control.IsEnabled = enabled;
        _dragEnabled = enabled;
    }

    private void RebuildSequence()
    {
        _suppressCommit = true;
        _slots.Clear();
        _slots.AddRange(Context.Record.EffectiveBpSlots(Context.Rules));
        _sequence.Children.Clear();
        for (int i = 0; i < _slots.Count; i++) _sequence.Children.Add(BuildCell(i));

        _surTotalBox.Text = CountOf(MatchStepAction.BanHun).ToString(CultureInfo.InvariantCulture);
        _hunTotalBox.Text = CountOf(MatchStepAction.BanSur).ToString(CultureInfo.InvariantCulture);
        _suppressCommit = false;
    }

    private int CountOf(MatchStepAction action) => _slots.Count(slot => slot == action);

    private void CommitTotals()
    {
        if (_suppressCommit) return;
        int sur = int.TryParse(_surTotalBox.Text.Trim(), out int surValue) ? Math.Clamp(surValue, 0, 99) : CountOf(MatchStepAction.BanHun);
        int hun = int.TryParse(_hunTotalBox.Text.Trim(), out int hunValue) ? Math.Clamp(hunValue, 0, 99) : CountOf(MatchStepAction.BanSur);

        bool changed = AdjustCount(MatchStepAction.BanHun, sur);
        changed |= AdjustCount(MatchStepAction.BanSur, hun);
        if (!changed)
        {
            _surTotalBox.Text = CountOf(MatchStepAction.BanHun).ToString(CultureInfo.InvariantCulture);
            _hunTotalBox.Text = CountOf(MatchStepAction.BanSur).ToString(CultureInfo.InvariantCulture);
            return;
        }

        ApplySlots();
    }

    /// <summary>顶部总数调整：多了插到该动作最后一个槽位后面；少了从最后一个槽位删。</summary>
    private bool AdjustCount(MatchStepAction action, int target)
    {
        int current = CountOf(action);
        if (current == target) return false;
        if (target > current)
        {
            int insertAt = _slots.FindLastIndex(slot => slot == action);
            insertAt = insertAt < 0 ? _slots.Count : insertAt + 1;
            for (int i = current; i < target; i++) _slots.Insert(insertAt++, action);
        }
        else
        {
            for (int i = 0; i < current - target; i++)
            {
                int removeAt = _slots.FindLastIndex(slot => slot == action);
                if (removeAt >= 0) _slots.RemoveAt(removeAt);
            }
        }
        return true;
    }

    private FrameworkElement BuildCell(int index)
    {
        MatchStepAction action = _slots[index];
        bool survivor = action is MatchStepAction.BanSur or MatchStepAction.PickSur;
        bool ban = action is MatchStepAction.BanSur or MatchStepAction.BanHun;
        string actionLabel = action switch
        {
            MatchStepAction.BanSur => "禁用求生者（监管方 ban）",
            MatchStepAction.BanHun => "禁用监管者（求生方 ban）",
            MatchStepAction.PickSur => "选用求生者",
            MatchStepAction.PickHun => "选用监管者",
            _ => action.Label(),
        };

        Color background = survivor ? Color.FromRgb(0x1E, 0x4E, 0x8C) : Color.FromRgb(0x8C, 0x2E, 0x2A);
        var border = new Border
        {
            Width = 56,
            Height = 56,
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(0),
            Background = new SolidColorBrush(background),
            BorderBrush = EditorChrome.Brush("EdBorder", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = $"第 {index + 1} 位 · {actionLabel}",
            AllowDrop = true,
        };
        var grid = new Grid();
        grid.Children.Add(new TextBlock
        {
            Text = (index + 1).ToString(CultureInfo.InvariantCulture),
            Margin = new Thickness(5, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            FontSize = EditorChrome.Font("EdFontCaption", 11),
        });
        grid.Children.Add(new TextBlock
        {
            Text = survivor ? "求" : "监",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            FontSize = EditorChrome.Font("EdFontBody", 20),
            FontWeight = FontWeights.SemiBold,
        });
        grid.Children.Add(new TextBlock
        {
            Text = ban ? "×" : "选",
            Margin = new Thickness(0, 0, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Foreground = ban ? Brush("#FFFF6A5E") : Brushes.White,
            FontWeight = FontWeights.Bold,
            FontSize = EditorChrome.Font("EdFontBody", 15),
            Opacity = ban ? 1.0 : 0.8,
        });
        border.Child = grid;

        int captured = index;
        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!_dragEnabled) return;
            _dragIndex = captured;
            _dragStart = e.GetPosition(border);
        };
        border.MouseMove += (_, e) =>
        {
            if (!_dragEnabled || e.LeftButton != MouseButtonState.Pressed || _dragIndex != captured) return;
            Point point = e.GetPosition(border);
            if (Math.Abs(point.X - _dragStart.X) < 4 && Math.Abs(point.Y - _dragStart.Y) < 4) return;
            DragDrop.DoDragDrop(border, captured, DragDropEffects.Move);
        };
        border.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(int)) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        border.Drop += (_, e) =>
        {
            if (!_dragEnabled || !e.Data.GetDataPresent(typeof(int))) return;
            int from = (int)e.Data.GetData(typeof(int))!;
            MoveSlot(from, captured);
            e.Handled = true;
        };
        return border;
    }

    private void MoveSlot(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= _slots.Count || to >= _slots.Count) return;
        MatchStepAction action = _slots[from];
        _slots.RemoveAt(from);
        _slots.Insert(to, action);
        ApplySlots();
    }

    private void ApplySlots()
    {
        Context.Record.SetBpSlots(_slots);
        Context.Main.RefreshSchedulePanelPreservingPosition();
    }

    private static Brush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    /// <summary>探针 / 自检用：顶部两个 ban 总数（可编辑框的当前文字）。</summary>
    internal string SurvivorTotalForProbe => _surTotalBox.Text;
    internal string HunterTotalForProbe => _hunTotalBox.Text;

    /// <summary>探针 / 自检用：当前 BP 顺序（例如 "BanSur,PickSur,..."）。</summary>
    internal string BpSlotsForProbe => string.Join(",", _slots.Select(action => action.ToString()));

    /// <summary>探针 / 自检用：顺序格数量。</summary>
    internal int BpSlotCountForProbe => _slots.Count;

    /// <summary>探针 / 自检用：不模拟拖拽，直接移动槽位（测试顺序持久化 / 生效）。</summary>
    internal void MoveSlotForProbe(int from, int to) => MoveSlot(from, to);

    /// <summary>探针 / 自检用：直接设置顶部两个 ban 总数（测试可调总量）。</summary>
    internal void SetTotalsForProbe(int survivorBans, int hunterBans)
    {
        _surTotalBox.Text = Math.Clamp(survivorBans, 0, 99).ToString(CultureInfo.InvariantCulture);
        _hunTotalBox.Text = Math.Clamp(hunterBans, 0, 99).ToString(CultureInfo.InvariantCulture);
        CommitTotals();
    }

    /// <summary>兼容旧探针：旧「轮次」数量（默认仍按规则步骤数量）。</summary>
    internal int SurvivorRoundCountForProbe => Context.Record.EffectiveBanCounts(Context.Rules, MatchStepAction.BanHun).Count;
    internal int HunterRoundCountForProbe => Context.Record.EffectiveBanCounts(Context.Rules, MatchStepAction.BanSur).Count;

    /// <summary>兼容旧探针：可编辑控件集合。</summary>
    internal IReadOnlyList<Control> InputsForProbe => _editable;
}

using System.Windows;
using System.Windows.Controls;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>2.3.3：重填已确认半场赛果；确定后由主窗口重新确认并重算。</summary>
public sealed class FlowReshootWindow : Window
{
    private readonly ListBox _list = new();
    private readonly TextBox _home = new();
    private readonly TextBox _away = new();
    private IReadOnlyList<MatchHalfRecord> _records = Array.Empty<MatchHalfRecord>();

    public FlowReshootWindow(Action<MatchHalfRecord, int, int> apply)
    {
        Title = "重填赛果";
        Width = 430;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;

        _list.Margin = new Thickness(0, 0, 0, 8);
        _list.SelectionChanged += (_, _) => LoadSelected();

        _home.Width = 70;
        _away.Width = 70;
        var scoreRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        scoreRow.Children.Add(new TextBlock { Text = "比分：", VerticalAlignment = VerticalAlignment.Center });
        scoreRow.Children.Add(_home);
        scoreRow.Children.Add(new TextBlock { Text = " : ", VerticalAlignment = VerticalAlignment.Center });
        scoreRow.Children.Add(_away);

        var ok = new Button { Content = "确定重填", Width = 96, Height = 30 };
        var cancel = new Button { Content = "取消", Width = 76, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) =>
        {
            if (_list.SelectedIndex < 0) return;
            if (!int.TryParse(_home.Text.Trim(), out int home) || !int.TryParse(_away.Text.Trim(), out int away))
                return;
            apply(_records[_list.SelectedIndex], Math.Max(0, home), Math.Max(0, away));
            Close();
        };
        cancel.Click += (_, _) => Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(scoreRow);
        DockPanel.SetDock(scoreRow, Dock.Bottom);
        panel.Children.Add(_list);
        Content = panel;
    }

    public void SetRecords(IReadOnlyList<MatchHalfRecord> records)
    {
        _records = records;
        _list.ItemsSource = records
            .Select(r => $"BO{r.BoNumber} · {(r.Half == MatchHalf.Upper ? "上半场" : "下半场")} · {r.HomeScore}:{r.AwayScore}")
            .ToList();
        if (records.Count > 0) _list.SelectedIndex = 0;
    }

    private void LoadSelected()
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _records.Count) return;
        var record = _records[index];
        _home.Text = record.HomeScore.ToString();
        _away.Text = record.AwayScore.ToString();
    }
}

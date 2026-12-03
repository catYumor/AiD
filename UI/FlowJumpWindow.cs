using System.Windows;
using System.Windows.Controls;

namespace EsportsDirector.UI;

/// <summary>2.3.3：右栏「跳转至」的窗口内浮层列表；只回传选择的索引。</summary>
public sealed class FlowJumpWindow : Window
{
    public FlowJumpWindow(IReadOnlyList<string> labels, int selectedIndex, Action<int> jump)
    {
        Title = "跳转至";
        Width = 430;
        Height = 520;
        MinWidth = 360;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        Background = System.Windows.Media.Brushes.Transparent;

        var list = new ListBox
        {
            ItemsSource = labels,
            SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, labels.Count - 1)),
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 13,
        };
        var jumpButton = new Button { Content = "跳转", Width = 88, Height = 30 };
        var cancelButton = new Button { Content = "取消", Width = 88, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        jumpButton.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            jump(list.SelectedIndex);
            Close();
        };
        cancelButton.Click += (_, _) => Close();

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(jumpButton);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EsportsDirector.UI;

/// <summary>2.3.3（用户要求）：非模态「选手信息」弹窗，承载原赛前信息面板。</summary>
public sealed class PlayerInfoWindow : Window
{
    public event Action? Confirmed;
    public event Action? Cancelled;
    private bool _confirmed;
    private bool _cancelled;

    /// <summary>点「确定」前的最终校验；返回 false 时弹窗不关闭（例如当前上场还没填完）。</summary>
    public Func<bool>? ValidateBeforeConfirm { get; set; }

    public PlayerInfoWindow(UIElement content, UIElement? starters = null)
    {
        Title = "选手信息";
        double workHeight = SystemParameters.WorkArea.Height;
        Width = 820;
        Height = Math.Min(900, workHeight - 60);
        MinWidth = 700;
        MinHeight = Math.Min(680, workHeight - 80);
        MaxHeight = workHeight - 40;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        Background = new SolidColorBrush(Color.FromRgb(0x15, 0x19, 0x1F));

        var buttons = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52, GridUnitType.Star) });
        var cancel = new Button
        {
            Content = "取消",
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        var confirm = new Button
        {
            Content = "确定",
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        Grid.SetColumn(cancel, 0);
        Grid.SetColumn(confirm, 1);
        cancel.SetResourceReference(StyleProperty, "EdBoButton");
        confirm.SetResourceReference(StyleProperty, "EdAccentButton");
        cancel.Click += (_, _) =>
        {
            _cancelled = true;
            Cancelled?.Invoke();
            Close();
        };
        confirm.Click += (_, _) =>
        {
            if (ValidateBeforeConfirm?.Invoke() == false) return;
            _confirmed = true;
            Confirmed?.Invoke();
            Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);

        var body = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);

        if (starters != null)
        {
            var startersHost = new Border
            {
                MaxHeight = 330,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x3B, 0x47)),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 8, 0, 8),
                Margin = new Thickness(0, 8, 0, 0),
                Child = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = starters,
                },
            };
            DockPanel.SetDock(startersHost, Dock.Bottom);
            body.Children.Add(startersHost);
        }

        body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = content,
        });

        Closed += (_, _) =>
        {
            if (!_confirmed && !_cancelled) Cancelled?.Invoke();
        };

        Content = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(10),
            Child = body,
        };
    }
}

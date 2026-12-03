using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EsportsDirector.UI;

/// <summary>
/// "进程完整性不足"的引导对话框。
/// 不用 MessageBox 是因为三个选项必须写清楚，用"是/否/取消"表达不了。
/// </summary>
public sealed class IntegrityDialog : Window
{
    private readonly Grid _header;
    private readonly Button _close;

    public enum IntegrityChoice
    {
        /// <summary>生成迁移脚本并打开所在文件夹。</summary>
        Migrate,

        /// <summary>把手动修复命令复制到剪贴板。</summary>
        CopyFixCommand,

        /// <summary>什么都不做，继续用 BitBlt 跑。</summary>
        Continue,
    }

    internal IntegrityDialog(string message)
    {
        Title = "窗口捕捉降级为 BitBlt（可修复）";

        // 与控制台 / 编辑弹窗同一套无边框 chrome：没有系统标题栏，右上角是自绘 X。
        // 原本 ResizeMode 是默认的 CanResize，这里显式保留，功能与尺寸行为不变。
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChromeHelper.Attach(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Width = 760;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brush("EdWindowBg", Brushes.Black);
        Foreground = Brush("EdText", Brushes.White);
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        FontSize = EditorChrome.Font("EdFontBody", 12);

        var root = new Grid { Background = Brush("EdWindowBg", Brushes.Black) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 顶部只写主标题，不把"（可修复）"这类括号说明搬进新标题条；原 Window.Title 仍保留给任务栏。
        _header = EditorChrome.WindowHeader(this, "窗口捕捉降级为 BitBlt", out _close);
        root.Children.Add(_header);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new TextBlock
        {
            Text = "Windows 拒绝了本程序使用 Windows.Graphics.Capture",
            FontSize = EditorChrome.Font("EdFontTitle", 15),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var body = new TextBox
        {
            Text = message,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brush("EdTrack", Brushes.Black),
            Foreground = Brush("EdText", Brushes.White),
            BorderBrush = Brush("EdBorder", Brushes.Gray),
            Padding = new Thickness(8),
            Style = Application.Current?.TryFindResource("EdTextBox") as Style,
        };
        Grid.SetRow(body, 1);
        grid.Children.Add(body);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };

        buttons.Children.Add(MakeButton("生成迁移脚本并打开文件夹（推荐）", "EdAccentButton", () =>
        {
            Choice = IntegrityChoice.Migrate;
            DialogResult = true;
        }));
        buttons.Children.Add(MakeButton("复制手动修复命令", "EdButton", () =>
        {
            Choice = IntegrityChoice.CopyFixCommand;
            DialogResult = true;
        }));
        buttons.Children.Add(MakeButton("继续用 BitBlt 运行", "EdButton", () =>
        {
            Choice = IntegrityChoice.Continue;
            DialogResult = false;
        }));

        Grid.SetRow(buttons, 2);
        grid.Children.Add(buttons);

        // 内容放进圆角 10 的深色卡片；外层 8px 留白保持窗口自身的深色底。
        var card = new Border
        {
            Margin = new Thickness(8),
            Padding = new Thickness(14),
            Background = Brush("EdPanelBg", Brushes.Black),
            BorderBrush = Brush("EdBorderSoft", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Child = grid,
        };
        Grid.SetRow(card, 1);
        root.Children.Add(card);

        Content = root;
    }

    public IntegrityChoice Choice { get; private set; } = IntegrityChoice.Continue;

    /// <summary>探针 / 自检用：右上角无边框 X。</summary>
    internal Button CloseButtonForProbe => _close;

    /// <summary>探针 / 自检用：顶部可拖动的标题区。</summary>
    internal Grid DragHandleForProbe => _header;

    public static IntegrityChoice Show(Window? owner, string message)
    {
        var dialog = new IntegrityDialog(message);
        if (owner != null && owner.IsLoaded) dialog.Owner = owner;
        dialog.ShowDialog();
        return dialog.Choice;
    }

    private Button MakeButton(string text, string styleKey, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(12, 5, 12, 5),
        };

        if (Application.Current?.TryFindResource(styleKey) is Style style) button.Style = style;
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Brush Brush(string resourceKey, Brush fallback)
        => Application.Current?.TryFindResource(resourceKey) as Brush ?? fallback;
}

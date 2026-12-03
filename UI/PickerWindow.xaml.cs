using System.Windows;
using System.Windows.Controls;

namespace EsportsDirector.UI;

/// <summary>选择列表里的一项。Value 是给调用方用的原始对象（窗口/设备）。</summary>
public sealed record PickerItem(string Display, object Value)
{
    public override string ToString() => Display;
}

/// <summary>选择框里的一个勾选项。</summary>
public sealed class PickerOption
{
    public PickerOption(string key, string label, bool value)
    {
        Key = key;
        Label = label;
        Value = value;
    }

    public string Key { get; }

    public string Label { get; }

    public bool Value { get; set; }
}

/// <summary>
/// 通用选择窗口（选窗口、选音频设备都用它）。
/// 刻意不用 ComboBox：WPF 默认 ComboBox 在深色主题下要重写一整套模板，
/// 用"列表 + 勾选项 + 确定"反而更顺手，也能顺便把"同时抓这个窗口的声音"这类选项放进来。
/// </summary>
public partial class PickerWindow : Window
{
    private readonly Dictionary<string, PickerOption> _options = new();
    private readonly Dictionary<string, (Border Row, TextBlock State)> _optionViews = new();

    public PickerWindow(string title, string header, IEnumerable<PickerItem> items, IEnumerable<PickerOption>? options = null)
    {
        InitializeComponent();

        // 与其它无标题栏窗口同一套 chrome：去掉 7px 非客户区、保留四边缩放；
        // 顶部标题区可按住拖动，X 是自绘按钮（不是系统关闭按钮）。
        WindowChromeHelper.Attach(this);
        EditorChrome.AttachWindowDrag(this, PickerChrome);

        Title = title;
        ChromeTitle.Text = title;
        HeaderText.Text = header;
        SetItems(items);

        if (options != null)
        {
            foreach (var option in options) AddOption(option);
        }
    }

    public PickerItem? Selected => ItemList.SelectedItem as PickerItem;

    /// <summary>重新扫描的回调（刷新设备/窗口列表）。</summary>
    public event Action<PickerWindow>? RescanRequested;

    public void SetItems(IEnumerable<PickerItem> items)
    {
        var previous = Selected?.Display;
        var list = items.ToList();
        ItemList.ItemsSource = list;

        if (list.Count > 0)
        {
            ItemList.SelectedItem = list.FirstOrDefault(i => i.Display == previous) ?? list[0];
        }
    }

    public bool GetOption(string key) => _options.TryGetValue(key, out var option) && option.Value;

    /// <summary>
    /// 选项行 = <see cref="Border"/> + 两个 <see cref="TextBlock"/>（左：选项文字；右：开 / 关）。
    ///
    /// **刻意不用 CheckBox**：本项目的深色主题里，代码构造的 CheckBox 的自定义模板画不出里面的文字
    /// （见 docs §14 的 0.3.1 / 0.3.3）；而且界面规矩就要求用 Border + TextBlock / Button。
    /// 点整行切换，默认值由调用方传进来的 <see cref="PickerOption.Value"/> 决定（添加窗口捕捉时默认开）。
    /// </summary>
    private void AddOption(PickerOption option)
    {
        var row = new Border
        {
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 3, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = option,
        };
        row.SetResourceReference(Border.BackgroundProperty, "EdPanelAlt");
        row.SetResourceReference(Border.BorderBrushProperty, "EdBorder");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = option.Label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        label.SetResourceReference(TextBlock.StyleProperty, "EdTextBase");

        var state = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
        };
        state.SetResourceReference(TextBlock.StyleProperty, "EdTextBase");
        Grid.SetColumn(state, 1);

        grid.Children.Add(label);
        grid.Children.Add(state);
        row.Child = grid;
        row.MouseLeftButtonUp += (_, _) => ToggleOption(option);

        OptionsPanel.Children.Add(row);
        _options[option.Key] = option;
        _optionViews[option.Key] = (row, state);
        ApplyOptionVisual(option);
    }

    private void ToggleOption(PickerOption option)
    {
        option.Value = !option.Value;
        ApplyOptionVisual(option);
    }

    private void ApplyOptionVisual(PickerOption option)
    {
        if (!_optionViews.TryGetValue(option.Key, out var view)) return;

        view.State.Text = option.Value ? "开" : "关";
        view.State.SetResourceReference(TextBlock.ForegroundProperty, option.Value ? "EdAccent" : "EdTextDim");
        view.Row.SetResourceReference(Border.BackgroundProperty, option.Value ? "EdAccentDim" : "EdPanelAlt");
        view.Row.SetResourceReference(Border.BorderBrushProperty, option.Value ? "EdAccent" : "EdBorder");
    }

    /// <summary>探针：把某一项切一次（走的就是点整行那条同一条路）。</summary>
    internal void ToggleOptionForProbe(string key)
    {
        if (_options.TryGetValue(key, out var option)) ToggleOption(option);
    }

    /// <summary>探针：选项当前值。</summary>
    internal bool OptionValueForProbe(string key) => GetOption(key);

    /// <summary>探针：选项行的文字（断言"同时捕捉此窗口的音频"真的在界面上）。</summary>
    internal IReadOnlyList<string> OptionLabelsForProbe => _options.Values.Select(o => o.Label).ToList();

    /// <summary>探针：选项行的控件类型（断言没有用 CheckBox 画）。</summary>
    internal IReadOnlyList<string> OptionControlTypesForProbe
        => OptionsPanel.Children.OfType<UIElement>().Select(child => child.GetType().Name).ToList();

    /// <summary>探针：候选列表里的显示名（断言音频流的「+」里有「窗口音频」入口）。</summary>
    internal IReadOnlyList<string> ItemDisplaysForProbe
        => (ItemList.ItemsSource as IEnumerable<PickerItem>)?.Select(item => item.Display).ToList() ?? new List<string>();

    /// <summary>探针 / 自检用：右上角无边框 X。</summary>
    internal Button CloseButtonForProbe => ChromeCloseButton;

    /// <summary>探针 / 自检用：顶部可拖动的标题区。</summary>
    internal Grid DragHandleForProbe => PickerChrome;

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        if (Selected == null)
        {
            MessageBox.Show(this, "请先选中一项。", "还没有选择", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnItemDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Selected != null) DialogResult = true;
    }

    private void OnRescanClick(object sender, RoutedEventArgs e) => RescanRequested?.Invoke(this);
}

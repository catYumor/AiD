using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EsportsDirector.Core;
using Microsoft.Win32;

namespace EsportsDirector.UI;

/// <summary>
/// 控制台「游戏信息编辑」区块：求生角色 / 监管角色 / 地图三张池子的增 / 删 / 改名 / 换图。
///
/// <para>**用户逐条要求，落在这里的规矩**：</para>
/// <list type="number">
///   <item>每项显示**缩略图 + 名称**；图片路径为空 / 文件不在 → 浅色边框 + "缺图"占位，并在状态栏提示；</item>
///   <item>新增一行 = 名称输入框 + `选择图片` + `新增`；选中的图片**复制进程序数据目录**
///         （<see cref="AppPaths.ImageDirectory"/>，文件名 = 条目的稳定 id + 原扩展名），
///         池子里存副本路径 —— **不存用户的原路径**（原路径随时可能被移走 / 删掉）；</item>
///   <item>名称重复 / 名称为空**只把模型的返回值写进状态栏**，不抛异常；</item>
///   <item>选中后可以改名（输入框回填 + `保存`）与换图（`选择图片` + `换图`）；删除前先给一句可读提示；</item>
///   <item>**所有改动立刻落到 <see cref="GamePool"/>**（因而写进 pools.json），界面不留副本 ——
///         列表每次都从模型重新生成。</item>
/// </list>
/// </summary>
internal sealed class GameInfoEditor
{
    private const double ThumbSize = 34;
    private const double ListHeight = 152;

    private static readonly GamePoolKind[] Kinds = [GamePoolKind.Survivor, GamePoolKind.Hunter, GamePoolKind.Map];

    private readonly MainWindow _main;
    private readonly Grid _columns = new();
    private readonly Dictionary<GamePoolKind, PoolPane> _panes = new();

    private GamePools? _subscribed;
    private bool _refreshing;

    public GameInfoEditor(StackPanel host, MainWindow main)
    {
        _main = main;
        Build(host);
        Reload();
    }

    // ================================================================ 搭界面

    private void Build(StackPanel host)
    {
        host.Children.Add(EditorChrome.Dim(
            "三张池子都存在 pools.json 里（与 rules.json 分开）。选中一项可以改名、换图或删除，缺图的条目在列表里显示占位。" +
            "「选择图片」会先把图片复制进程序的数据目录，池子里存的是副本的相对路径。", 11));

        for (int i = 0; i < Kinds.Length; i++)
            _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _columns.Margin = new Thickness(0, 6, 0, 0);

        int column = 0;
        foreach (var kind in Kinds) _panes[kind] = BuildPane(kind, column++);

        host.Children.Add(_columns);
    }

    private PoolPane BuildPane(GamePoolKind kind, int column)
    {
        var pane = new PoolPane(kind);
        var stack = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 8, 0, 0, 0) };

        stack.Children.Add(EditorChrome.Title(GamePool.DefaultLabel(kind)));

        var frame = EditorChrome.ScrollFrame(ListHeight, out var listPanel);
        pane.ListPanel = listPanel;
        stack.Children.Add(frame);

        // 名称 + 新增
        var nameRow = new Grid();
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        pane.NameBox = EditorChrome.TextBox(string.Empty, double.NaN);
        pane.NameBox.Margin = new Thickness(0, 0, 4, 0);
        pane.NameBox.MinWidth = 60;
        nameRow.Children.Add(pane.NameBox);

        var add = EditorChrome.Button("新增", "EdToolButton", (_, _) => OnAdd(kind));
        add.Margin = new Thickness(0);
        Grid.SetColumn(add, 1);
        nameRow.Children.Add(add);
        stack.Children.Add(nameRow);

        // 选图 / 改名 / 换图 / 删除
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        buttons.Children.Add(EditorChrome.Button("选择图片", "EdToolButton", (_, _) => OnPickImage(kind)));
        buttons.Children.Add(EditorChrome.Button("保存", "EdToolButton", (_, _) => OnRename(kind)));
        buttons.Children.Add(EditorChrome.Button("换图", "EdToolButton", (_, _) => OnReplaceImage(kind)));
        buttons.Children.Add(EditorChrome.Button("删除", "EdToolButton", (_, _) => OnRemove(kind)));
        stack.Children.Add(buttons);

        pane.StatusText = EditorChrome.Dim(string.Empty, 10);
        pane.StatusText.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(pane.StatusText);

        Grid.SetColumn(stack, column);
        _columns.Children.Add(stack);
        return pane;
    }

    // ================================================================ 模型接线

    /// <summary>（重新）绑到当前工程的**池子对象**（pools.json），并把三张列表按模型重建。</summary>
    public void Reload()
    {
        if (_subscribed != null) _subscribed.PropertyChanged -= OnRulesChanged;

        _subscribed = _main.Project.Pools;
        _subscribed.PropertyChanged += OnRulesChanged;

        foreach (var pane in _panes.Values)
        {
            pane.Pool = _subscribed.For(pane.Kind);
            pane.Selected = null;
            pane.PendingImagePath = null;
            pane.AutoSelectFirst = true;
        }

        Refresh();
        ReportImages();
    }

    /// <summary>别处改了池子（例如重新载入 pools.json）→ 列表跟着走。</summary>
    private void OnRulesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_refreshing) return;
        Refresh();
    }

    /// <summary>按模型重建三张列表（界面不存副本，唯一的真相在 <see cref="GamePool"/> 上）。</summary>
    public void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            foreach (var pane in _panes.Values)
            {
                string typed = pane.NameBox.Text;
                var previous = pane.Selected;

                pane.ListPanel.Children.Clear();
                pane.Rows.Clear();

                foreach (var item in pane.Pool.Items)
                {
                    var row = BuildRow(pane, item);
                    pane.Rows.Add(row);
                    pane.ListPanel.Children.Add(row.Root);
                }

                if (previous != null && pane.Pool.Items.Contains(previous))
                {
                    pane.Selected = previous;
                }
                else if (pane.AutoSelectFirst && pane.Pool.Count > 0)
                {
                    pane.Selected = pane.Pool.Items[0];   // 首次载入默认选中第一项，改名 / 换图一进来就有对象
                }
                else
                {
                    pane.Selected = null;
                }

                pane.AutoSelectFirst = false;
                pane.NameBox.Text = ReferenceEquals(pane.Selected, previous)
                    ? typed                                   // 选中项没变：保留用户正在输入的文字
                    : pane.Selected?.Name ?? string.Empty;    // 选中项变了（或没了）：回填它的名字

                foreach (var row in pane.Rows) row.IsSelected = ReferenceEquals(row.Tag, pane.Selected);
                UpdateStatusText(pane);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// **截图取证用**（<c>--console-pools-tail</c>）：把三张池子列表都滚到最后一行。
    /// 本轮并入默认池的 4 个角色（神童 / 默剧艺人 / 心兽 / 牙医）追加在各自名单末尾，
    /// 不滚下去截图上就看不到它们；产品路径不调用这个方法。
    /// </summary>
    internal int ScrollListsToEndForProbe()
    {
        int scrolled = 0;
        foreach (var pane in _panes.Values)
        {
            DependencyObject? node = pane.ListPanel;
            while (node != null && node is not ScrollViewer) node = VisualTreeHelper.GetParent(node);
            if (node is not ScrollViewer viewer) continue;

            viewer.ScrollToEnd();
            scrolled++;
        }

        return scrolled;
    }

    private EditorListRow BuildRow(PoolPane pane, GamePoolItem item)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(EditorChrome.Thumbnail(item, ThumbSize));

        var text = new StackPanel { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = EditorChrome.Style("EdTextBase"),
        });
        text.Children.Add(EditorChrome.Dim(item.ImageState, 10, wrap: false));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var row = new EditorListRow(grid, _ => SelectItem(pane, item)) { Tag = item };
        return row;
    }

    private void SelectItem(PoolPane pane, GamePoolItem item)
    {
        pane.Selected = item;
        pane.NameBox.Text = item.Name;    // 输入框回填，改名就改这里
        Refresh();
    }

    // ================================================================ 增 / 删 / 改名 / 换图

    private void OnAdd(GamePoolKind kind)
    {
        var pane = _panes[kind];
        string name = pane.NameBox.Text;

        // 先按模型自己的校验问一次，别白复制一份图片
        if (!pane.Pool.TryValidateName(name, null, out var nameError)) { Fail(nameError); return; }

        string id = Guid.NewGuid().ToString("N");
        string? stored = null;

        if (pane.PendingImagePath != null && !TryCopyImage(pane.PendingImagePath, id, out stored, out var copyError))
        {
            Fail(copyError);
            return;
        }

        var item = pane.Pool.Add(name, stored, id, out var error);
        if (item == null)
        {
            if (stored != null) TryDeleteImage(stored);
            Fail(error);
            return;
        }

        pane.PendingImagePath = null;
        pane.Selected = item;
        Commit($"已新增{pane.Pool.Label}「{item.Name}」，现在 {pane.Pool.Count} 条");
    }

    private void OnRename(GamePoolKind kind)
    {
        var pane = _panes[kind];
        if (pane.Selected is not { } item) { Fail($"请先在{pane.Pool.Label}列表里选中一项再改名"); return; }

        string oldName = item.Name;
        string newName = pane.NameBox.Text;
        if (!pane.Pool.Rename(item, newName, out var error)) { Fail(error); return; }

        Commit($"已把{pane.Pool.Label}「{oldName}」改名为「{item.Name}」");
    }

    private void OnPickImage(GamePoolKind kind)
    {
        var pane = _panes[kind];

        var dialog = new OpenFileDialog
        {
            Title = "选择图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.webp",
            CheckFileExists = true,
            Multiselect = false,
        };

        var owner = Window.GetWindow(pane.ListPanel);
        if (owner == null) return;
        if (dialog.ShowDialog(owner) != true) return;

        pane.PendingImagePath = dialog.FileName;
        UpdateStatusText(pane);

        _main.SetStatus($"已选择图片 {Path.GetFileName(dialog.FileName)}。" +
                        $"点「新增」把它加进{pane.Pool.Label}，「换图」则写到选中的条目上；" +
                        "图片会先复制进程序的数据目录，之后原文件移走也不影响。");
    }

    private void OnReplaceImage(GamePoolKind kind)
    {
        var pane = _panes[kind];
        if (pane.Selected is not { } item) { Fail($"请先在{pane.Pool.Label}列表里选中一项再换图"); return; }
        if (pane.PendingImagePath == null) { Fail("请先点「选择图片」选一张图，再点「换图」"); return; }

        if (!TryCopyImage(pane.PendingImagePath, item.Id, out var stored, out var copyError)) { Fail(copyError); return; }
        if (!pane.Pool.SetImage(item, stored, out var error)) { Fail(error); return; }

        pane.PendingImagePath = null;
        Commit($"已换掉{pane.Pool.Label}「{item.Name}」的图片，图片状态 {item.ImageState}");
    }

    private void OnRemove(GamePoolKind kind)
    {
        var pane = _panes[kind];
        if (pane.Selected is not { } item) { Fail($"请先在{pane.Pool.Label}列表里选中一项再删除"); return; }

        // 用户要求"删之前要给状态栏一句可读提示"
        _main.SetStatus($"正在删除{pane.Pool.Label}「{item.Name}」：列表与 pools.json 会一起更新。");

        string name = item.Name;
        if (!pane.Pool.Remove(item)) { Fail($"{pane.Pool.Label}「{name}」已经不在池子里了"); return; }

        pane.Selected = null;
        Commit($"已删除{pane.Pool.Label}「{name}」，现在 {pane.Pool.Count} 条");
    }

    // ================================================================ 落盘 / 提示

    /// <summary>把一个动作的结果落到 pools.json 并写状态栏（模型的校验文字原样带出来，不抛异常）。</summary>
    private void Commit(string message)
    {
        Refresh();

        string note = _main.Project.SaveGamePools() ? "已写入 pools.json" : "写入 pools.json 失败";
        var errors = _main.Project.Pools.Validate();
        string suffix = errors.Count == 0 ? string.Empty : $"；{errors.Count} 项待修正：{errors[0]}";

        _main.SetStatus($"{message}；{note}{suffix}");
    }

    /// <summary>把模型给的可读原因写进状态栏。</summary>
    private void Fail(string? message)
        => _main.SetStatus("游戏信息：" + (string.IsNullOrWhiteSpace(message) ? "操作没有生效" : message));

    private void UpdateStatusText(PoolPane pane)
    {
        int missing = pane.Pool.MissingImageItems.Count();
        string selected = pane.Selected?.DisplayName ?? "未选中";

        var lines = new List<string> { $"共 {pane.Pool.Count} 条 · 缺图 {missing} · 已选 {selected}" };

        if (pane.Selected is { HasImage: true } item)
            lines.Add($"图片 {item.ImageState} · {item.ImagePath}");

        lines.Add(pane.PendingImagePath == null
            ? "待用图片 未选择"
            : $"待用图片 {Path.GetFileName(pane.PendingImagePath)}");

        pane.StatusText.Text = string.Join("\n", lines);
    }

    /// <summary>缺图提示：进这个区块时在状态栏说一句（有缺图才提）。</summary>
    private void ReportImages()
    {
        var pools = _main.Project.Pools;
        int missing = pools.MissingImageItems().Count();

        string counts = $"求生角色 {pools.Survivors.Count} 条 · 监管角色 {pools.Hunters.Count} 条 · 地图 {pools.Maps.Count} 条";

        _main.SetStatus(missing == 0
            ? $"游戏信息：{counts}，图片都齐了"
            : $"游戏信息：{counts}；缺图 {missing} 张，列表里显示占位");
    }

    // ================================================================ 图片副本

    /// <summary>
    /// 把用户选的图片复制进 <see cref="AppPaths.ImageDirectory"/>，文件名 = <paramref name="id"/> + 原扩展名。
    /// **池子里只存相对数据目录的路径**（<c>images\&lt;id&gt;.png</c>，见 <see cref="GamePoolImage"/>）；
    /// 任何失败都返回 false + 可读原因（不抛异常）。
    /// </summary>
    private static bool TryCopyImage(string source, string id, out string? stored, out string? error)
    {
        stored = null;
        error = null;

        try
        {
            if (!File.Exists(source)) { error = $"选中的图片已经不在了：{source}"; return false; }

            string extension = Path.GetExtension(source);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".png";

            string directory = AppPaths.EnsureImageDirectory();
            string storedRelative = GamePoolImage.StoredPathForId(id, extension);
            string target = Path.Combine(directory, Path.GetFileName(storedRelative));

            // 同一个文件已经在数据目录里了（再点一次「选择图片」选的就是副本本身）：不用拷
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, target, overwrite: true);

            stored = storedRelative;
            return true;
        }
        catch (Exception ex)
        {
            error = $"复制图片失败：{ex.Message}";
            return false;
        }
    }

    private static void TryDeleteImage(string path)
    {
        try
        {
            string? resolved = GamePoolImage.Resolve(path);
            if (resolved != null && File.Exists(resolved)) File.Delete(resolved);
        }
        catch { /* 只是回滚，删不掉就算了 */ }
    }

    /// <summary>一张池子卡片要用到的控件与状态。</summary>
    private sealed class PoolPane
    {
        public PoolPane(GamePoolKind kind) => Kind = kind;

        public GamePoolKind Kind { get; }

        public GamePool Pool { get; set; } = null!;

        public StackPanel ListPanel { get; set; } = null!;

        public TextBox NameBox { get; set; } = null!;

        public TextBlock StatusText { get; set; } = null!;

        public readonly List<EditorListRow> Rows = new();

        /// <summary>当前选中的条目（界面只是消费者，真相在 <see cref="GamePool"/> 上）。</summary>
        public GamePoolItem? Selected { get; set; }

        /// <summary>「选择图片」选好、但还没写进模型的图片（原路径，写进模型前会复制）。</summary>
        public string? PendingImagePath { get; set; }

        public bool AutoSelectFirst { get; set; }
    }
}

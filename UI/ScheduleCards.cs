using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 一组"选择 / 禁用"槽位组成的卡片（每个槽一行：短标签 + **下拉 + 输入查找**二合一的选择器）。
///
/// <para>标题里的数量**从规则推出来**（<see cref="ScheduleFlow.GroupTitle"/>），一个数字都不写死：
/// 规则里把「禁用求生角色」改成 ×3，这里就会显示「禁用求生者 3 名」并多出一行。</para>
/// </summary>
internal sealed class ChoiceCard : ScheduleCard
{
    private readonly List<ScheduleSlot> _slots;
    private readonly List<ScheduleSlotPicker> _pickers = new();
    private readonly List<ScheduleTile> _tileViews = new();

    /// <summary>这一组槽位的排布（**每行最多 3 个**，多于 3 个换行，少于 3 个两端对齐；B4）。</summary>
    private WidgetTileGrid? _tiles;

    public ChoiceCard(ScheduleFlowContext context, int number, List<ScheduleSlot> slots)
        : base(context, number, ScheduleFlow.GroupTitle(slots))
    {
        _slots = slots;
    }

    public override bool IsComplete
        => _slots.All(s => !string.IsNullOrWhiteSpace(ScheduleSlotStore.Read(Context.Record, s)));

    /// <summary>探针 / 自检用：本卡的小组件排布（行数 / 每行几个 / 每个的宽度）。</summary>
    internal WidgetTileGrid? TileGrid => _tiles;

    /// <summary>探针 / 自检用：第 index 个功能区的小组件本体（标题 / 图 / 下拉的两端对齐断言用）。</summary>
    internal ScheduleTile? TileViewAt(int index) => index >= 0 && index < _tileViews.Count ? _tileViews[index] : null;

    protected override void OnLoad()
    {
        if (_pickers.Count == 0) BuildTiles();

        RefreshPickers();
    }

    /// <summary>
    /// 把这一组槽位装进**可复用的 <see cref="WidgetTileGrid"/>**：一行最多 3 个、
    /// 多了换行、少了按实际个数均分整行（两端对齐）。
    /// </summary>
    private void BuildTiles()
    {
        // 1.0.2（用户要求）：禁用 / 选用功能区的尺寸缩到 85%，并在卡片内**左右留边距**；
        // 行内仍按 star 列均分（两端对齐，见 WidgetTileGrid）。
        // 1.0.18b：**角色格恢复 205.7 的固定高**（只有地图格才加高到 247.7）。
        _tiles = new WidgetTileGrid(tileHeight: WidgetTileGrid.BaseTileHeight);
        _tiles.Root.Margin = new Thickness(8, 0, 8, 0);
        Content.Children.Add(_tiles.Root);

        foreach (var slot in _slots) _tiles.Add(BuildTile(slot));

    }

    protected override void OnClearVisuals()
    {
        // **只把显示框清空**：候选不是快照，清空之后它仍然取自池子（见 ScheduleSlotPicker.Show）
        foreach (var picker in _pickers) picker.Show(string.Empty);
        for (int i = 0; i < _tileViews.Count; i++) _tileViews[i].SetTileImage(null);
    }

    /// <summary>探针 / 自检用：这张卡的槽位（模型写入 / 清空用）。</summary>
    internal IReadOnlyList<ScheduleSlot> SlotsForProbe => _slots;

    /// <summary>
    /// 2.2.2（用户要求）：上一步回到本卡时，把本卡已录入的角色禁用 / 选用从**模型**里一起清掉
    /// （逐个槽位写空；界面由 <see cref="OnClearVisuals"/> 清）。
    /// </summary>
    internal override bool ClearModel()
    {
        bool changed = false;
        foreach (ScheduleSlot slot in _slots)
        {
            if (string.IsNullOrWhiteSpace(ScheduleSlotStore.Read(Context.Record, slot))) continue;
            if (Context.PickIntoSlotReturns(slot, null)) changed = true;
        }

        return changed;
    }

    protected override void OnSetEnabled(bool enabled)
    {
        foreach (var picker in _pickers) picker.SetLocked(!enabled);
    }

    /// <summary>把每一行重新画成"模型里的当前值 + 现在的候选（含变暗的原因）"。</summary>
    internal void RefreshPickers()
    {
        for (int i = 0; i < _pickers.Count && i < _slots.Count; i++)
        {
            string value = ScheduleSlotStore.Read(Context.Record, _slots[i]);
            _pickers[i].Show(value);

            var pool = Context.PoolFor(_slots[i]);
            _tileViews[i].SetTileImage(pool?.FindByName(value));
        }
    }

    /// <summary>池子（游戏信息）变了：只重取候选，不动显示的值。</summary>
    internal override void RefreshCandidates()
    {
        foreach (var picker in _pickers) picker.RefreshCandidates();
    }

    /// <summary>探针 / 自检用：这一行上的下拉选择器。</summary>
    internal ScheduleSlotPicker? PickerAt(int index) => index >= 0 && index < _pickers.Count ? _pickers[index] : null;

    /// <summary>探针 / 自检用：这个卡片管着哪些槽位。</summary>
    internal IReadOnlyList<ScheduleSlot> Slots => _slots;

    /// <summary>一个槽位 = 一个 189×242 的小组件（图 + 下拉；功能名不外显）。</summary>
    private FrameworkElement BuildTile(ScheduleSlot slot)
    {
        // 整个功能区（标题 + 图 + 下拉）一起缩到 85%，下拉用 compact（字号 10 / 高 24）。
        double scale = WidgetTileGrid.FunctionAreaScale;
        // 1.0.45（用户要求）：**角色选择**（pick）格用全身立绘 + 上 3/4；禁用（ban）格保持旧图标。
        // 地图不在这张卡里（MapChoiceCard 用 fillImage=true），不受影响。
        var tile = new ScheduleTile(slot.RowLabel, imageSize: 110 * scale, scale: scale, fullArt: false);   // 1.0.47：赛程信息不改，只有 overlay 用全身立绘

        var picker = new ScheduleSlotPicker(slot.RowLabel, 60,
            () => Context.BuildOptions(slot),
            item => Context.PickIntoSlot(slot, item, RefreshPickers), Context.Report, Context.PoolFor(slot),
            compact: true,
            allowEmpty: slot.IsBan);      // 只有禁用槽可以"空"（可以不 ban）；选择槽一律没有"空"

        tile.PickerHost.Children.Add(picker.Root);

        _pickers.Add(picker);
        _tileViews.Add(tile);
        return tile.Root;
    }
}

/// <summary>
/// 地图那一张卡片：**按参考图把"禁用"与"选择"分成两行**
/// （一行里可以放多个禁用下拉：BO1 有 2 张、BO4 之后 0 张，数量同样从规则读）。
/// </summary>
internal sealed class MapChoiceCard : ScheduleCard
{
    private readonly List<ScheduleSlot> _mapBans;
    private readonly ScheduleSlot? _mapPick;
    private readonly List<ScheduleSlotPicker> _banPickers = new();
    private readonly List<ScheduleTile> _banTiles = new();
    private ScheduleSlotPicker? _pickPicker;
    private ScheduleTile? _pickTile;

    /// <summary>禁用 / 选择的排布（**每行最多 3 个**，多于 3 个换行，少于 3 个两端对齐；B4）。</summary>
    private WidgetTileGrid? _tiles;

    public MapChoiceCard(ScheduleFlowContext context, int number, List<ScheduleSlot> slots)
        : base(context, number, MapCardTitle(slots))
    {
        _mapBans = slots.Where(s => s.Kind == ScheduleSlotKind.MapBan).ToList();
        _mapPick = slots.FirstOrDefault(s => s.Kind == ScheduleSlotKind.MapPick);
    }

    /// <summary>
    /// 卡片标题：**按这一组里到底有哪些地图槽写**（参考图上是 `地图选择`），
    /// 所以规则里只留"选择地图"、或只留"禁用地图"时标题也跟着变。
    /// </summary>
    private static string MapCardTitle(IReadOnlyList<ScheduleSlot> slots)
    {
        bool bans = slots.Any(s => s.Kind == ScheduleSlotKind.MapBan);
        bool pick = slots.Any(s => s.Kind == ScheduleSlotKind.MapPick);

        return (bans, pick) switch
        {
            (true, true) => "地图选择",
            (true, false) => "禁用地图",
            _ => "选择地图",
        };
    }

    public override bool IsComplete
    {
        get
        {
            bool bans = _mapBans.All(s => !string.IsNullOrWhiteSpace(ScheduleSlotStore.Read(Context.Record, s)));
            bool pick = _mapPick == null || !string.IsNullOrWhiteSpace(ScheduleSlotStore.Read(Context.Record, _mapPick));
            return bans && pick;
        }
    }

    protected override void OnLoad()
    {
        if (_banPickers.Count == 0 && _pickPicker == null) BuildTiles();
        RefreshPickers();
    }

    protected override void OnClearVisuals()
    {
        // 只清显示框；候选仍然取自池子（不是快照，也不会被清成空列表）
        foreach (var picker in _banPickers) picker.Show(string.Empty);
        _pickPicker?.Show(string.Empty);
        foreach (var tile in _banTiles) tile.SetTileImage(null);
        _pickTile?.SetTileImage(null);
    }

    /// <summary>探针 / 自检用：这张卡的地图槽位（禁用在前、选择在后）。</summary>
    internal IReadOnlyList<ScheduleSlot> SlotsForProbe
    {
        get
        {
            var slots = new List<ScheduleSlot>(_mapBans);
            if (_mapPick != null) slots.Add(_mapPick);
            return slots;
        }
    }

    /// <summary>
    /// 2.2.2（用户要求）：上一步回到本卡时，把本卡已录入的**地图禁用 / 选择**从模型里一起清掉。
    /// </summary>
    internal override bool ClearModel()
    {
        bool changed = false;
        foreach (ScheduleSlot slot in SlotsForProbe)
        {
            if (string.IsNullOrWhiteSpace(ScheduleSlotStore.Read(Context.Record, slot))) continue;
            if (Context.PickIntoSlotReturns(slot, null)) changed = true;
        }

        return changed;
    }

    protected override void OnSetEnabled(bool enabled)
    {
        foreach (var picker in _banPickers) picker.SetLocked(!enabled);
        _pickPicker?.SetLocked(!enabled);
    }

    /// <summary>探针 / 自检用。</summary>
    internal IReadOnlyList<ScheduleSlotPicker> BanPickers => _banPickers;

    /// <summary>探针 / 自检用。</summary>
    internal ScheduleSlotPicker? PickPicker => _pickPicker;

    /// <summary>探针 / 自检用。</summary>
    internal IReadOnlyList<ScheduleSlot> MapBans => _mapBans;

    /// <summary>探针 / 自检用：选图那个槽（没有就是 null）。</summary>
    internal ScheduleSlot? MapPickSlot => _mapPick;

    /// <summary>探针 / 自检用：本卡的小组件排布（行数 / 每行几个）。</summary>
    internal WidgetTileGrid? TileGrid => _tiles;

    /// <summary>探针 / 自检用：第 index 个功能区的小组件本体（禁用在前、选择在后）。</summary>
    internal ScheduleTile? TileViewAt(int index)
    {
        if (index >= 0 && index < _banTiles.Count) return _banTiles[index];
        if (index == _banTiles.Count) return _pickTile;
        return null;
    }

    internal void RefreshPickers()
    {
        for (int i = 0; i < _banPickers.Count && i < _mapBans.Count; i++)
        {
            string value = ScheduleSlotStore.Read(Context.Record, _mapBans[i]);
            _banPickers[i].Show(value);
            _banTiles[i].SetTileImage(Context.PoolFor(_mapBans[i])?.FindByName(value));
        }

        if (_pickPicker != null && _mapPick != null)
        {
            string value = ScheduleSlotStore.Read(Context.Record, _mapPick);
            _pickPicker.Show(value);
            _pickTile?.SetTileImage(Context.PoolFor(_mapPick)?.FindByName(value));
        }
    }

    /// <summary>池子（游戏信息）变了：只重取候选，不动显示的值。</summary>
    internal override void RefreshCandidates()
    {
        foreach (var picker in _banPickers) picker.RefreshCandidates();
        _pickPicker?.RefreshCandidates();
    }

    /// <summary>
    /// 1.0.2（用户要求）：地图的 ban 与 pick **已经是两张卡**（<see cref="ScheduleFlow.Group"/> 只合并同 Kind），
    /// 所以这里每张卡只画自己那一类；功能区尺寸缩到 85%，并在卡片内左右留边距、行内两端对齐。
    /// </summary>
    private void BuildTiles()
    {
        double scale = WidgetTileGrid.FunctionAreaScale;
        _tiles = new WidgetTileGrid(tileHeight: WidgetTileGrid.ScaledTileHeight);
        _tiles.Root.Margin = new Thickness(8, 0, 8, 0);
        Content.Children.Add(_tiles.Root);

        foreach (var slot in _mapBans)
        {
            var tile = new ScheduleTile("禁用地图", imageSize: 110 * scale, scale: scale, fillImage: true);
            var picker = new ScheduleSlotPicker("禁用地图", 60,
                () => Context.BuildOptions(slot),
                item => Context.PickIntoSlot(slot, item, RefreshPickers), Context.Report, Context.PoolFor(slot),
                compact: true,
                allowEmpty: slot.IsBan);      // 禁用地图：可以不 ban（候选里保留"空"）

            tile.PickerHost.Children.Add(picker.Root);
            _banPickers.Add(picker);
            _banTiles.Add(tile);
            _tiles.Add(tile.Root);
        }

        if (_mapPick is { } pick)
        {
            _pickTile = new ScheduleTile("选择地图", imageSize: 110 * scale, scale: scale, fillImage: true);
            _pickPicker = new ScheduleSlotPicker("选择地图", 60,
                () => Context.BuildOptions(pick),
                item => Context.PickIntoSlot(pick, item, RefreshPickers), Context.Report, Context.PoolFor(pick),
                compact: true,
                allowEmpty: false);      // 正向选择：候选里没有"空"（用户要求）

            _pickTile.PickerHost.Children.Add(_pickPicker.Root);
            _tiles.Add(_pickTile.Root);
        }
    }
}

/// <summary>
/// 「**求生角色分配**」卡片（1.0.0 第三段 C1）：**只管求生** —— 按本半场选中的求生角色排列，
/// 每个角色一个小部件（角色图 + 角色名 + 下拉）；下拉里选的是**谁用这个角色**。
///
/// <para>**本轮（2026-10-22 用户要求）**：① 每格上方**恢复角色立绘**（工程的求生者池按角色名取图，优先 Uniform 不裁切、
/// 放不下时上半部分水平居中裁切，边长 88 且按格宽收）；② 4 个下拉的候选**末尾多一个「空」**（选它 = 这个角色不分配），
/// **只给这张卡**；③ 这 4 个下拉的候选行**不画缩略图**（那些选手 ID 没有图，画出来只有占位）。</para>
/// <para>下拉候选 = **本半场「当前上场」的 4 名求生者选手 ID**（评论 #8 + 用户确认），
/// 选手与角色都不可重复占用（<see cref="MatchHalfRecord.SetCharacterPlayer"/>
/// 换角色时会自动把选手原来的角色清掉）。</para>
///
/// <para><b>监管那一格已经删掉</b>（用户 1.0.0 第三段确认）：监管的角色 ↔ 选手归属是**自动 1:1** 的
/// —— <see cref="MatchHalfRecord.SyncHunterAssignment"/> = 本半场「当前上场」选的监管选手 +
/// 「选择监管角色」卡里选中的监管角色。导出里「角色归属」列与 JSON 的 <c>assignments</c>
/// 照样有那一条，只是界面不再让人手动分配。</para>
///
/// <para>排布用 <see cref="WidgetTileGrid"/>：**不受"每行最多 3 个"限制**（评论 #7：
/// 分配与选择不属于同一场景），4 名上场求生者排一行。</para>
/// </summary>
internal sealed class AssignmentCard : ScheduleCard
{
    /// <summary>卡片标题（用户 1.0.0 第三段确认：只做求生）。</summary>
    public const string CardTitle = "求生角色分配";

    /// <summary>一行 4 个角色格 —— 比默认的 480 更宽，第 4 格才不会被切掉（1.0.1）。</summary>
    internal override double PreferredWidth => 540;

    /// <summary>角色立绘的显示边长（用户建议 88；格宽更窄时按格宽收，不撑破卡片）。</summary>
    internal const double PortraitSize = 88;

    private readonly List<ScheduleSlotPicker> _pickers = new();
    private readonly List<string> _characters = new();
    private readonly List<ScheduleTile> _views = new();
    private readonly TextBlock _note;

    /// <summary>角色分配的排布（4 列：4 名上场求生者排一行）。</summary>
    private WidgetTileGrid? _tiles;

    public AssignmentCard(ScheduleFlowContext context, int number, IReadOnlyList<ScheduleSlot> characterSlots)
        : base(context, number, CardTitle)
    {
        Slots = characterSlots;

        _note = EditorChrome.Dim(string.Empty, 10, wrap: true);
        _note.Foreground = EditorChrome.Brush("EdWarn", Brushes.Orange);
        _note.Margin = new Thickness(0, 0, 0, 6);
        Content.Children.Add(_note);
    }

    internal IReadOnlyList<ScheduleSlot> Slots { get; }

    /// <summary>4 个求生格都分到人才算填完（监管是自动归属，不算在这张卡片上）。</summary>
    public override bool IsComplete
        => _characters.Count == 0
           || _characters.All(c => Context.Record.PlayerForCharacter(PlayerCamp.Sur, c).Length > 0);

    /// <summary>探针 / 自检用：本卡的小组件排布（列数 / 每行几个）。</summary>
    internal WidgetTileGrid? TileGrid => _tiles;

    /// <summary>探针 / 自检用：这一格是不是监管格（1.0.0 第三段起恒为 false —— 没有监管格了）。</summary>
    internal static bool HasHunterTile => false;

    protected override void OnLoad()
    {
        RebuildTilesIfPickedChanged();
        RefreshRows();
    }

    /// <summary>
    /// 2.2.8 修复（用户报：上一步撤回一个求生选择、重新选另一个后，分配界面没有出现新选择的角色）：
    /// 分配卡的小格 = 建卡时**已选求生角色**的快照，卡片只画一次；上一步清掉一个 pick / 重新选择后，
    /// 这里按模型重建小格。返回 true = 角色集合变了、已经重建。
    /// </summary>
    private bool RebuildTilesIfPickedChanged()
    {
        var picked = new List<string>();
        foreach (string character in Context.PickedCharacters(PlayerCamp.Sur))
        {
            if (string.IsNullOrWhiteSpace(character)) continue;
            if (picked.Any(existing => MatchHalfRecord.SameId(existing, character))) continue;
            picked.Add(character.Trim());
        }

        bool same = picked.Count == _characters.Count
                    && picked.Select((character, index) => MatchHalfRecord.SameId(character, _characters[index]))
                        .All(ok => ok);
        if (same && (_pickers.Count > 0 || picked.Count == 0)) return false;

        RebuildTiles(picked);
        return true;
    }

    /// <summary>卡片重新显示时（点「上一步」回来 / 继续前进到这张卡）也要按模型同步一次。</summary>
    internal override void SyncWithModelOnShow()
    {
        if (RebuildTilesIfPickedChanged()) RefreshRows();
    }

    private void BuildTiles()
    {
        var picked = new List<string>();
        foreach (string character in Context.PickedCharacters(PlayerCamp.Sur))
        {
            if (string.IsNullOrWhiteSpace(character)) continue;
            if (picked.Any(existing => MatchHalfRecord.SameId(existing, character))) continue;
            picked.Add(character.Trim());
        }

        RebuildTiles(picked);
    }

    /// <summary>按给定的求生角色集合重建 4 个小格（先移除旧格，再按顺序建）。</summary>
    private void RebuildTiles(IReadOnlyList<string> characters)
    {
        if (_tiles != null)
        {
            Content.Children.Remove(_tiles.Root);
            _tiles = null;
        }

        _pickers.Clear();
        _characters.Clear();
        _views.Clear();

        _tiles = new WidgetTileGrid(columns: 4, tileHeight: WidgetTileGrid.BaseTileHeight);
        Content.Children.Add(_tiles.Root);

        foreach (string character in characters)
        {
            if (_characters.Any(existing => MatchHalfRecord.SameId(existing, character))) continue;

            // 本轮（2026-10-22 用户要求）：**把角色立绘放回来** —— 每格显示该角色的立绘
            // （Project.Pools.Survivors 按角色名取图），优先 Uniform 适应不裁切，放不下时上半部分水平居中裁切；
            // 没选角色 / 缺图时留空（不显示「缺图」文字）。格高仍是 205.7。
            var tile = new ScheduleTile(character, imageSize: PortraitSize, showLabel: true, portrait: true);
            tile.SetTileImage(Context.Pools.Survivors.FindByName(character));

            // compact: 显示框内距 3 / 字号 10 / 下拉按钮 14 宽 —— 4 格排一行时 ID 也显示得全。
            var picker = new ScheduleSlotPicker("上场求生者", 44,
                () => BuildOptionsFor(character),
                item => OnPicked(character, item), Context.Report, null,
                compact: true,
                allowEmpty: true,          // 分配卡：候选里有「空」= 这个角色不分配（只给这张卡加，用户要求）
                showThumbnails: false);    // 候选行只留「选手 ID + 不可选原因」（那些 ID 没有图，画出来只有占位）

            tile.PickerHost.Children.Add(picker.Root);
            _pickers.Add(picker);
            _characters.Add(character);
            _views.Add(tile);
            _tiles.Add(tile.Root);
        }
    }

    protected override void OnClearVisuals()
    {
        foreach (var picker in _pickers) picker.Show(string.Empty);
    }

    /// <summary>
    /// 2.2.6（用户要求："上一步删当前这张卡"）：求生角色分配卡把**求生归属 + 确认状态**一起清掉，
    /// overlay 的 pick 顺序随之退回「选择顺序」（原来只清界面会让 overlay 继续按旧归属排位）。
    /// </summary>
    internal override bool ClearModel()
    {
        bool changed = Context.Record.Assignments.Any(assignment => assignment.Camp == PlayerCamp.Sur)
                       || Context.Record.IsSurvivorAssignmentComplete;
        Context.Record.ClearSurvivorAssignments();
        return changed;
    }

    protected override void OnSetEnabled(bool enabled)
    {
        foreach (var picker in _pickers) picker.SetLocked(!enabled);
    }

    /// <summary>池子（游戏信息）变了：只重取候选，不动显示的值。</summary>
    internal override void RefreshCandidates()
    {
        foreach (var picker in _pickers) picker.RefreshCandidates();
        RefreshTileImages();                 // 池子里换了角色图 / 改了名 → 立绘也跟着换
    }

    /// <summary>把 4 格的角色立绘按池子里的当前图片重取一遍（改名 / 换图之后立刻跟上）。</summary>
    private void RefreshTileImages()
    {
        for (int i = 0; i < _views.Count && i < _characters.Count; i++)
            _views[i].SetTileImage(Context.Pools.Survivors.FindByName(_characters[i]));
    }



    /// <summary>
    /// 这一格现在能选哪些**上场求生者**：本半场「当前上场」的那 4 名
    /// （<see cref="ScheduleFlowContext.RosterFor"/>）；已经占了别的角色的选手照样列出来但标成不可选。
    /// **每次现算，不缓存。**
    /// </summary>
    private List<ScheduleSlotOption> BuildOptionsFor(string character)
    {
        // 候选 = 本半场上场的求生者 + **末尾一个「空」**（用户 2026-10-22 要求：只给分配卡加空选项）。
        var options = new List<ScheduleSlotOption>();

        foreach (var player in Context.RosterFor(PlayerCamp.Sur))
        {
            if (player.Name.Trim().Length == 0) continue;

            string assigned = Context.Record.AssignmentFor(player.Name, PlayerCamp.Sur);
            bool taken = assigned.Length > 0 && !MatchHalfRecord.SameId(assigned, character);

            var item = new GamePoolItem { Name = player.Name, Id = player.Name };
            options.Add(ScheduleSlotOption.Of(item, !taken,
                taken ? $"已经分到「{assigned}」" : string.Empty));
        }

        // 用户 2026-10-22 要求：**只给「求生角色分配」的 4 个下拉加一个「空」**（放在末尾），
        // 选它 = 这个角色不分配 / 清空这一格；选地图 / 选角色 / 当前上场仍然没有「空」。
        options.Add(ScheduleSlotOption.None(note: "这个角色不分配"));

        return options;
    }

    private void OnPicked(string character, GamePoolItem? item)
    {
        Context.Record.SetCharacterPlayer(PlayerCamp.Sur, character, item?.Name);
        RefreshRows();
        Context.Report($"{Context.Record.Title}：{character} → {(item == null ? "不分配" : item.Name)}");
    }

    /// <summary>把每一格画成"角色图 + 角色名 + 当前分到的选手 ID"。</summary>
    internal void RefreshRows()
    {
        var roster = Context.RosterFor(PlayerCamp.Sur);

        for (int i = 0; i < _pickers.Count; i++)
        {
            string player = Context.Record.PlayerForCharacter(PlayerCamp.Sur, _characters[i]);
            _pickers[i].Show(player);
        }

        int missing = Math.Max(0, MatchHalfRecord.OnFieldSurvivorCount - roster.Count);

        bool hasCharacters = _pickers.Count > 0;
        _note.Text = !hasCharacters
            ? "本半场还没有选中的求生角色：先在前面几张卡片里把角色选出来"
            : missing > 0
                ? $"本半场当前上场还差 {missing} 名求生者：先在上面「当前上场」里选好，再分配角色"
                : string.Empty;

        _note.Visibility = _note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>探针 / 自检用：这一格上的选择器（第 5 格返回 null —— 监管格已经删掉）。</summary>
    internal ScheduleSlotPicker? PickerAt(int index) => index >= 0 && index < _pickers.Count ? _pickers[index] : null;

    /// <summary>探针 / 自检用：第 index 格的小组件本体（角色名 / 数据名是否显示）。</summary>
    internal ScheduleTile? TileViewAt(int index) => index >= 0 && index < _views.Count ? _views[index] : null;

    /// <summary>探针 / 自检用：这张卡现在建了几格（= 本半场已选求生角色数，去重后）。</summary>
    internal int CharacterCountForProbe => _characters.Count;

    /// <summary>探针 / 自检用：第 <paramref name="index"/> 格对应的阵营（这张卡只有求生格，所以恒为求生）。</summary>
    internal PlayerCamp CampAt(int index) => PlayerCamp.Sur;

    /// <summary>探针 / 自检用：第 <paramref name="index"/> 格对应的角色名。</summary>
    internal string CharacterAt(int index) => index >= 0 && index < _characters.Count ? _characters[index] : string.Empty;
}

/// <summary>
/// 「求生天赋选择」卡片（D4 按 Figma 重做）：**2×2 四块 = 本半场 4 名上场求生者**，
/// 每块 = 角色图 + 选手 ID + 4 个天赋勾选块。
///
/// <para><b>Figma 的事实</b>：`Match Information (1)` 里的 `求生天赋选择` 是 **2×2 四块**（457×462），
/// 没有第五块、也没有单独的监管天赋块。所以：
/// <list type="bullet">
///   <item>这张卡只画求生者那 4 块（顺序 = 本半场「当前上场」的求生者顺序）；</item>
///   <item>**监管天赋并进「选择监管角色」卡**（<see cref="HunterTalentBlock"/>），
///         模型与导出**一个字都没变**：监管那 4/2/0 个天赋照样记在
///         <see cref="MatchHalfRecord.SetTalents"/> 的监管那一侧。</item>
/// </list></para>
///
/// <para>勾选块**不是 <c>CheckBox</c>**：用 <see cref="Border"/> + <see cref="TextBlock"/> + 点击
/// （与 <see cref="TeamCard"/> 同一套已验证的写法）。数量规则（RULE 第 3 条）：每人最多 2 个、最少 0 个 ——
/// **勾到第 3 个时界面自己拦掉并给可读原因**（不会静默改模型）。</para>
/// </summary>
internal sealed class TalentCard : ScheduleCard
{
    /// <summary>卡片标题（Figma 的 `求生天赋选择`；监管天赋在它后面的独立卡片里）。</summary>
    public const string CardTitle = "求生天赋选择";

    /// <summary>1.0.76：每块 = 一个「角色图居中 + 4 个最终天赋图标（12/3/6/9 点）」的 <see cref="TalentCompass"/>。</summary>
    private readonly List<TalentCompass> _compasses = new();

    /// <summary>
    /// 1.0.78：天赋块的格子高 / 行距。Figma 的罗盘块（462 高）会让 2×2 的天赋卡整体过高，
    /// 用户往下一滚就把卡片右上角的「上一步」滚出视口、点不到；把罗盘收紧到 420×360 后
    /// 格子高从 205.7 降到 155、行距从 6 加到 12（行距反而更大，两行角色不再挤在一起）。
    /// </summary>
    internal const double TileHeight = 155;

    /// <summary>1.0.78：天赋卡 2×2 的行距（比其它卡的 6 大，两行立绘之间要留白）。</summary>
    internal const double RowGap = 12;

    private readonly List<(PlayerCamp Camp, string PlayerId)> _owners = new();
    private readonly TextBlock _note;

    /// <summary>**2×2** 的排布（Figma：四块 457×462，两行两列）。</summary>
    private WidgetTileGrid? _grid;

    public TalentCard(ScheduleFlowContext context, int number, IReadOnlyList<ScheduleSlot> characterSlots)
        : base(context, number, CardTitle)
    {
        Slots = characterSlots;

        _note = EditorChrome.Dim(string.Empty, 10, wrap: true);
        _note.Foreground = EditorChrome.Brush("EdWarn", Brushes.Orange);
        _note.Margin = new Thickness(0, 6, 0, 0);
    }

    internal IReadOnlyList<ScheduleSlot> Slots { get; }

    /// <summary>探针 / 自检用：2×2 的排布（行数 / 每行几块 / 每块宽高）。</summary>
    internal WidgetTileGrid? TileGrid => _grid;

    /// <summary>4 名求生者都出场了才算有内容（监管天赋在下一张独立卡片上）。</summary>
    public override bool IsComplete => _owners.Any(o => o.PlayerId.Length > 0);

    protected override void OnLoad()
    {
        if (_owners.Count == 0) BuildRows();
        RefreshRows();
    }

    protected override void OnClearVisuals()
    {
        // 只清界面：4 个图标全部画成"没选"，模型里选过的天赋一个都不动
        foreach (var compass in _compasses) compass.ClearVisuals();
    }

    protected override void OnSetEnabled(bool enabled)
    {
        foreach (var compass in _compasses) compass.SetEnabled(enabled);
    }

    private void BuildRows()
    {
        // **2×2 四块**：只画上场的求生者（Figma 没有第五块；监管天赋在下一张独立卡片里）。
        // 1.0.76：每块内部按 Figma 的 457×462 排「角色图居中 + 4 个最终天赋图标（12/3/6/9 点）」。
        // 1.0.78：罗盘收紧成 420×360，格子高 205.7 → 155、行距 6 → 12（整张卡矮下来，「上一步」不会被滚出视口）。
        _grid = new WidgetTileGrid(columns: 2, stretchLastRow: true, gap: RowGap, tileHeight: TileHeight);
        Content.Children.Add(_grid.Root);

        var roster = Context.RosterFor(PlayerCamp.Sur);
        for (int i = 0; i < MatchHalfRecord.OnFieldSurvivorCount; i++)
        {
            var player = i < roster.Count ? roster[i] : new PreMatchPlayer { Camp = PlayerCamp.Sur };
            _grid.Add(BuildCompass(i));
            _owners.Add((PlayerCamp.Sur, player.Name.Trim()));
        }

        Content.Children.Add(_note);
    }

    /// <summary>
    /// 建一块天赋选择（1.0.76）：角色图居中 + 4 个最终天赋图标，点击图标 = 勾/取消这个天赋。
    /// 图标位置固定（上 / 右 / 下 / 左 = 天赋 1..4），与 Figma 一致。
    /// </summary>
    private FrameworkElement BuildCompass(int ownerIndex)
    {
        var compass = new TalentCompass(PlayerCamp.Sur);
        compass.SlotClicked = slot =>
        {
            if (Locked) return;
            Toggle(ownerIndex, slot);
        };

        _compasses.Add(compass);
        return compass.Root;
    }

    private bool IsOn(int ownerIndex, int slot)
    {
        var (camp, playerId) = _owners[ownerIndex];
        return playerId.Length > 0 && Context.Record.TalentsFor(playerId, camp).Contains(slot);
    }

    private void Toggle(int ownerIndex, int slot)
    {
        var (camp, playerId) = _owners[ownerIndex];
        if (playerId.Length == 0)
        {
            Context.Report($"{Context.Record.Title}：这一格还没有上场求生者，先在「当前上场」里选人");
            return;
        }

        var current = Context.Record.TalentsFor(playerId, camp).ToList();

        if (current.Contains(slot))
        {
            current.Remove(slot);
        }
        else
        {
            // RULE 第 3 条：最多携带两个 —— 界面先拦，给可读原因（**不是静默失败**）
            if (current.Count >= TalentSelection.MaxSelected)
            {
                Context.Report($"{playerId} 已经带了 {TalentSelection.MaxSelected} 个天赋，先取消一个再选" +
                               $"（RULE：四个天赋里最多携带两个、最少 0 个）");
                return;
            }

            current.Add(slot);
        }

        Context.Record.SetTalents(playerId, camp, current);
        RefreshRows();
        Context.Report($"{Context.Record.Title}：{playerId} 的天赋 = " +
                       (current.Count == 0
                           ? "未选"
                           : string.Join("、", current.OrderBy(s => s)
                               .Select(s => TalentCatalog.Display(camp, s)))));
    }

    /// <summary>按模型把每块（角色图 + 4 个最终天赋图标）重画一遍。</summary>
    internal void RefreshRows()
    {
        var roster = Context.RosterFor(PlayerCamp.Sur);

        for (int i = 0; i < _owners.Count; i++)
        {
            var (camp, playerId) = _owners[i];
            string assigned = playerId.Length == 0 ? string.Empty : Context.Record.AssignmentFor(playerId, camp);
            var item = Context.Pools.Survivors.FindByName(assigned);
            var image = item == null ? null : EditorChrome.FillImage(item, decodePixelWidth: 480);

            var compass = _compasses[i];
            compass.SetPlayerId(playerId);
            compass.SetPortrait(image?.Source as BitmapSource);
            compass.SetPainted(playerId.Length == 0 ? null : Context.Record.TalentsFor(playerId, camp));
        }

        int missing = Math.Max(0, MatchHalfRecord.OnFieldSurvivorCount - roster.Count(p => p.Name.Trim().Length > 0));
        _note.Text = missing > 0
            ? $"本半场「当前上场」还差 {missing} 名求生者：先在赛程信息顶部选好，再给这四块勾天赋"
            : string.Empty;
        _note.Visibility = _note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>探针 / 自检用：现在界面上第 <paramref name="ownerIndex"/> 个人的第 <paramref name="slot"/> 个图标画成选中了没有。</summary>
    internal bool GlyphAt(int ownerIndex, int slot)
        => ownerIndex >= 0 && ownerIndex < _compasses.Count && _compasses[ownerIndex].IsPainted(slot);

    /// <summary>探针 / 自检用：这块属于谁。</summary>
    internal (PlayerCamp Camp, string PlayerId) OwnerAt(int index)
        => index >= 0 && index < _owners.Count ? _owners[index] : (PlayerCamp.Sur, string.Empty);

    /// <summary>探针 / 自检用：块数（恒为 4 —— 4 名上场求生者，监管不在这张卡上）。</summary>
    internal int OwnerCount => _owners.Count;

    /// <summary>探针 / 自检用：第 index 块的「角色图 + 4 个图标」本体。</summary>
    internal TalentCompass? BlockAt(int index)
        => index >= 0 && index < _compasses.Count ? _compasses[index] : null;

    /// <summary>探针 / 自检用：第 index 块显示的选手 ID（空串 = 没填 / 没上场）。</summary>
    internal string PlayerIdAt(int index)
        => index >= 0 && index < _compasses.Count ? _compasses[index].PlayerIdTextForProbe.Text : string.Empty;

    /// <summary>探针 / 自检用：第 index 块的角色图（缺图 = null）。</summary>
    internal ImageSource? PortraitAt(int index)
        => index >= 0 && index < _compasses.Count ? _compasses[index].PortraitImageForProbe?.Source : null;

    /// <summary>探针 / 自检用：第 index 块第 slot 个图标的图标资源（缺图 = null）。</summary>
    internal ImageSource? IconAt(int index, int slot)
        => index >= 0 && index < _compasses.Count ? _compasses[index].IconSourceForProbe(slot) : null;

    /// <summary>探针 / 自检用：点一下某个天赋图标（走的就是界面上那一次点击的同一条路）。</summary>
    internal void ClickBox(int ownerIndex, int slot) => Toggle(ownerIndex, slot);

    /// <summary>探针 / 自检用：界面上这个图标现在是"画成选中"了没有。</summary>
    internal bool IsPainted(int ownerIndex, int slot) => GlyphAt(ownerIndex, slot);

    /// <summary>探针 / 自检用：第 <paramref name="ownerIndex"/> 个人那一块上有几个天赋图标。</summary>
    internal int SlotBoxCountFor(int ownerIndex)
        => ownerIndex >= 0 && ownerIndex < _compasses.Count ? _compasses[ownerIndex].BoxCount : 0;
}

/// <summary>
/// 「监管辅助特质」下拉框的一项（2.2.0）：<see cref="Info"/> = null 表示「（未选）」占位项；
/// 否则带 20×20 图标 + 中文名（用户 r2q11：赛程作业里显示图标和名称便于操作）。
/// </summary>
internal sealed record TraitChoice(TraitInfo? Info)
{
    /// <summary>下拉框里显示的文字（中文名；未选 = <see cref="TraitCatalog.NoneDisplayName"/>）。</summary>
    public string DisplayName => Info?.DisplayName ?? TraitCatalog.NoneDisplayName;

    /// <summary>20×20 白色线描图标（未选 = null；<c>Image</c> 由模板的 DataTrigger 隐藏）。</summary>
    public ImageSource? Icon => Info == null ? null : TraitCatalog.Get(Info, white: true);

    public override string ToString() => DisplayName;
}

/// <summary>
/// 「监管天赋」卡片（1.0.22 用户要求）：**独立一张**，排在「求生天赋选择」之后、
/// 不再是「选择监管角色」卡里附属的一排。1.0.26：卡内改成 **监管角色立绘 + 选手 ID + 四个勾全部居中**
///（卡标题仍是「监管天赋」）。模型与导出没变：写的仍然是本半场「当前上场」那名监管选手的
/// 4 个天赋（<see cref="MatchHalfRecord.SetTalents"/> 的监管侧，最多 2 个、最少 0 个）。
///
/// <para><b>2.2.1（用户要求）</b>：监管辅助特质**并进本卡**——天赋罗盘下面放一个深色下拉框，
/// 只编辑「本半场打监管的那支队伍」的特质（选择器里不写队名 / 选手；切半场 / 换边时跟着换）；
/// 原来独立的「监管辅助特质」卡片已删除。</para>
/// </summary>
internal sealed class HunterTalentCard : ScheduleCard
{
    /// <summary>卡片标题（用户原话：「监管天赋」）。</summary>
    public const string CardTitle = "监管天赋";

    private const double TraitBoxHeight = 32;
    private const double TraitIconSize = 20;

    private readonly HunterTalentBlock _talents;
    private readonly ComboBox _traitBox;
    private readonly int _hunterTeamIndex;

    /// <summary>正在按模型刷值（这时 SelectionChanged 一律忽略）。</summary>
    private bool _syncing;

    public HunterTalentCard(ScheduleFlowContext context, int number)
        : base(context, number, CardTitle)
    {
        _talents = new HunterTalentBlock(context);
        // 本半场谁是监管方：Home 打监管 → 队伍1（index 0），否则队伍2（index 1）。
        _hunterTeamIndex = context.Record.Home.Camp == PlayerCamp.Hun ? 0 : 1;
        _traitBox = BuildTraitBox();
        _traitBox.SelectionChanged += (_, _) => OnTraitChanged();

        Content.Children.Add(_talents.Root);

        // 2.2.1（用户：「在监管天赋卡片里，放下面就行」）：天赋罗盘下面一个下拉框，不写队名 / 选手。
        _traitBox.Margin = new Thickness(0, 10, 0, 0);
        Content.Children.Add(_traitBox);

        RefreshTraitFromModel();
    }

    /// <summary>选了监管选手、并且给本半场监管方队伍选好辅助特质，才算填完（天赋本身可以 0 个）。</summary>
    public override bool IsComplete
        => Context.Record.OnFieldHunterId.Length > 0
           && Context.Schedule.TraitForTeam(_hunterTeamIndex) != null;

    protected override void OnLoad()
    {
        _talents.Refresh();
        RefreshTraitFromModel();
    }

    /// <summary>模型里已经有值，清空界面也不该把它抹掉（红线：清界面不动模型）。</summary>
    protected override void OnClearVisuals()
    {
        _talents.ClearVisuals();
        RefreshTraitFromModel();
    }

    protected override void OnSetEnabled(bool enabled)
    {
        _talents.SetEnabled(enabled);
        _traitBox.IsEnabled = enabled;
    }

    /// <summary>池子（角色图）变了：按模型重画一遍。</summary>
    internal override void RefreshCandidates() => _talents.Refresh();

    /// <summary>探针 / 自检用：立绘 / ID / 四个勾这一块的本体。</summary>
    internal HunterTalentBlock TalentsForProbe => _talents;

    /// <summary>探针 / 自检用：辅助特质下拉框。</summary>
    internal ComboBox TraitBoxForProbe => _traitBox;

    /// <summary>探针 / 自检用：本半场打监管的队伍序号（0/1）—— 下拉框编辑的就是它的特质。</summary>
    internal int HunterTeamIndexForProbe => _hunterTeamIndex;

    /// <summary>探针 / 自检用：本半场监管方队伍当前特质的中文名（未选 = 「（未选）」）。</summary>
    internal string TraitSummaryForProbe
        => TraitCatalog.DisplayNameOf(Context.Schedule.TraitForTeam(_hunterTeamIndex));

    /// <summary>
    /// 深色下拉框（2.2.1）：模板 = Theme.xaml 的 <c>EdComboBox</c>（收起区深色、白字 + 白图标）；
    /// 第一项是「（未选）」占位，后面 8 个特质，每一项都是「20×20 图标 + 中文名」。
    /// </summary>
    private static ComboBox BuildTraitBox()
    {
        var box = new ComboBox
        {
            Height = TraitBoxHeight,
            FontSize = EditorChrome.Font("EdFontHeading", 13),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 300,
        };

        if (EditorChrome.Style("EdComboBox") is { } style) box.Style = style;
        box.ItemTemplate = BuildTraitItemTemplate();

        box.Items.Add(new TraitChoice(null));
        foreach (TraitInfo trait in TraitCatalog.All) box.Items.Add(new TraitChoice(trait));
        box.SelectedIndex = 0;
        return box;
    }

    /// <summary>下拉项模板：图标（未选时由 DataTrigger 收起）+ 中文名。</summary>
    private static DataTemplate BuildTraitItemTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var icon = new FrameworkElementFactory(typeof(Image));
        icon.Name = "TraitIcon";
        icon.SetValue(FrameworkElement.WidthProperty, TraitIconSize);
        icon.SetValue(FrameworkElement.HeightProperty, TraitIconSize);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
        icon.SetValue(Image.StretchProperty, Stretch.Uniform);
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetBinding(Image.SourceProperty, new Binding(nameof(TraitChoice.Icon)));
        panel.AppendChild(icon);

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextProperty, new Binding(nameof(TraitChoice.DisplayName)));
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        panel.AppendChild(text);

        var template = new DataTemplate { VisualTree = panel };
        var noIcon = new DataTrigger
        {
            Binding = new Binding(nameof(TraitChoice.Icon)),
            Value = null,
        };
        noIcon.Setters.Add(new Setter(FrameworkElement.VisibilityProperty, Visibility.Collapsed, "TraitIcon"));
        template.Triggers.Add(noIcon);
        return template;
    }

    /// <summary>按模型刷新下拉框的选中项（不触发写回）。</summary>
    private void RefreshTraitFromModel()
    {
        _syncing = true;
        try
        {
            string key = TraitCatalog.TryGetKey(Context.Schedule.TraitForTeam(_hunterTeamIndex), out string canonical)
                ? canonical
                : string.Empty;
            int index = 0;
            for (int i = 1; i < _traitBox.Items.Count; i++)
            {
                if (_traitBox.Items[i] is TraitChoice { Info: { } info } && string.Equals(info.Key, key))
                {
                    index = i;
                    break;
                }
            }

            _traitBox.SelectedIndex = index;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnTraitChanged()
    {
        if (_syncing) return;

        string? key = _traitBox.SelectedItem is TraitChoice { Info: { } info } ? info.Key : null;
        Context.Schedule.SetTraitForTeam(_hunterTeamIndex, key);
        NoteEdited();

        // 特质会出现在 overlay 的转场监管大卡上：通知外壳"数据变了"（SchedulePanel 只做便宜的按钮重绘）。
        Context.DataChanged?.Invoke();
    }
}

/// <summary>
/// 「开场倒计时」卡片（1.0.96）：排在**第一张「禁用求生者」之前**，填开场控件的倒计时时长（分 + 秒）。
///
/// <para>用户需求（原话）：「赛程作业在『禁用求生者』前加倒计时秒数输入」。写的是工程里的
/// <see cref="DirectorProject.OpeningCountdownSeconds"/>（0–7200 秒，持久化），
/// 「流与控件控制」卡片的开场倒计时与开场控件的「即将开始 04:57」都读同一个值。</para>
///
/// <para>两个框都只收数字；秒 0–59、分 0–119 —— 超出范围就地夹取，不弹框。</para>
/// </summary>
internal sealed class CountdownCard : ScheduleCard
{
    /// <summary>卡片标题（用户原话：「开场倒计时」）。</summary>
    public const string CardTitle = "开场倒计时";

    internal static readonly double LabelFontSize = EditorChrome.Font("EdFontReadout", 14);

    private const double BoxWidth = 46;
    private const double BoxHeight = 32;

    private readonly TextBox _minutes;
    private readonly TextBox _seconds;
    private readonly TextBlock _hint;

    /// <summary>正在按模型刷值（这时 TextChanged 一律忽略）。</summary>
    private bool _syncing;

    public CountdownCard(ScheduleFlowContext context, int number)
        : base(context, number, CardTitle)
    {
        _minutes = BuildBox();
        _seconds = BuildBox();
        _minutes.TextChanged += (_, _) => OnTextChanged();
        _seconds.TextChanged += (_, _) => OnTextChanged();

        var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        row.Children.Add(EditorChrome.Label("倒计时", LabelFontSize, 8));
        row.Children.Add(_minutes);
        TextBlock minuteLabel = EditorChrome.Label("分", LabelFontSize, 10);
        minuteLabel.Margin = new Thickness(8, 0, 10, 0);
        row.Children.Add(minuteLabel);
        row.Children.Add(_seconds);
        TextBlock secondLabel = EditorChrome.Label("秒", LabelFontSize, 6);
        secondLabel.Margin = new Thickness(8, 0, 6, 0);
        row.Children.Add(secondLabel);
        Content.Children.Add(row);

        _hint = EditorChrome.Dim("开场控件显示「即将开始 + 倒计时」，0 分 0 秒 = 不倒计时", 11, wrap: true);
        _hint.Margin = new Thickness(0, 6, 0, 0);
        Content.Children.Add(_hint);

        RefreshFromModel();
    }

    /// <summary>倒计时随时可填，没有"必须填"的概念。</summary>
    public override bool IsComplete => true;

    protected override void OnLoad() => RefreshFromModel();

    /// <summary>模型里已经有值，清空界面也不该把它抹掉（红线：清界面不动模型）。</summary>
    protected override void OnClearVisuals() => RefreshFromModel();

    protected override void OnSetEnabled(bool enabled)
    {
        _minutes.IsEnabled = enabled;
        _seconds.IsEnabled = enabled;
    }

    private static TextBox BuildBox()
    {
        var box = EditorChrome.TextBox("0", BoxWidth);
        box.FontSize = LabelFontSize;
        box.Padding = new Thickness(4, 2, 4, 2);
        box.Height = BoxHeight;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.MaxLength = 3;
        return box;
    }

    private void RefreshFromModel()
    {
        _syncing = true;
        try
        {
            int total = Math.Clamp(Context.Main.Project.OpeningCountdownSeconds,
                0, DirectorProject.MaxOpeningCountdownSeconds);
            _minutes.Text = (total / 60).ToString();
            _seconds.Text = (total % 60).ToString();
        }
        finally
        {
            _syncing = false;
        }

        UpdateHint();
    }

    private void OnTextChanged()
    {
        if (_syncing) return;

        int minutes = ParseBox(_minutes, 0, 119);
        int seconds = ParseBox(_seconds, 0, 59);
        int total = Math.Clamp(minutes * 60 + seconds, 0, DirectorProject.MaxOpeningCountdownSeconds);

        // 夹取后回写（例如秒框里敲了 99 → 显示 59），同一个值不重复写模型。
        _syncing = true;
        try
        {
            if (_minutes.Text != (total / 60).ToString()) _minutes.Text = (total / 60).ToString();
            if (_seconds.Text != (total % 60).ToString()) _seconds.Text = (total % 60).ToString();
        }
        finally
        {
            _syncing = false;
        }

        if (Context.Main.Project.OpeningCountdownSeconds != total)
            Context.Main.Project.OpeningCountdownSeconds = total;

        UpdateHint();
    }

    private static int ParseBox(TextBox box, int min, int max)
    {
        if (!int.TryParse(box.Text.Trim(), out int value)) return min;
        return Math.Clamp(value, min, max);
    }

    private void UpdateHint()
        => _hint.Text = Context.Main.Project.OpeningCountdownSeconds <= 0
            ? "当前：不倒计时（开场控件只显示「即将开始」）"
            : $"当前：{DirectorProject.FormatCountdown(Context.Main.Project.OpeningCountdownSeconds)}（开场控件显示「即将开始 + 倒计时」）";

    /// <summary>探针 / 自检：分框、秒框。</summary>
    internal TextBox MinutesForProbe => _minutes;

    internal TextBox SecondsForProbe => _seconds;

    internal string HintForProbe => _hint.Text;
}

/// <summary>
/// 「得分录入」卡片：**两个数字框（队伍1 / 队伍2）联动** + 对局用时（**只有加赛半场才显示这一行**）。
///
/// <para>用户确认的交互（2026-10-20 调整）：</para>
/// <list type="number">
///   <item>小分仍然只有五种 <c>0:5 / 1:3 / 2:2 / 3:1 / 5:0</c>；</item>
///   <item>两个框先填一个，另一个**自动填五种合法组合里的唯一补数**（例如 3 → 1、0 → 5、2 → 2）；</item>
///   <item>另一个框也可以自己填，**自己填第二个时不改变先填的那个**（于是两个都成了手填）；</item>
///   <item>两个都填了之后按五种组合校验：不合法就在行尾提醒，点「下一步」时二次确认；合法则什么都不提示；</item>
///   <item>逃出人数由小分**反推**（求生方由本半场阵营决定），不需要单独填。</item>
/// </list>
///
/// <para>**控件实例只有一份**（<see cref="SchedulePanel"/> 构造时建一次，之后每张卡片重新绑定时复用同一份），
/// 所以"控件实例数不随半场数增长"这条对它同样成立。界面只用既有 <c>Ed*</c> 键与
/// <see cref="EditorChrome"/> 的零件：**不用 CheckBox、不写 ControlTemplate**。</para>
/// </summary>
internal sealed class SettlementCard : ScheduleCard
{
    /// <summary>卡片标题（Figma 的 `得分录入`）。</summary>
    public const string CardTitle = "得分录入";

    /// <summary>
    /// 标题在**主窗口字号**（13）上的加档（13 → 15）。用户反馈「得分录入字号太小」：
    /// 这张卡的标题跟着放大。
    /// </summary>
    internal const double TitleFontBoost = 2;

    /// <summary>字段标签（得分 / 队伍1 / 队伍2 / 小分 / 用时）的字号 = {typography.button-large} 的紧凑档。</summary>
    internal static readonly double LabelFontSize = EditorChrome.Font("EdFontReadout", 14);

    /// <summary>读数（小分 / 逃出 / 本 BO 大分 / 系列比分）的字号 = 同一档 14。</summary>
    internal static readonly double ReadoutFontSize = EditorChrome.Font("EdFontReadout", 14);

    /// <summary>行尾提醒 / 用时备注（次要文字）的字号 = {typography.body-strong} 的紧凑档 13。</summary>
    internal static readonly double HintFontSize = EditorChrome.Font("EdFontHeading", 13);

    /// <summary>两个得分数字框的字号 = {typography.lead} 的紧凑档 16。</summary>
    internal static readonly double ScoreBoxFontSize = EditorChrome.Font("EdFontDisplay", 16);

    /// <summary>两个得分数字框的宽度（旧值 36；16 号字下要更宽才不挤）。</summary>
    internal const double ScoreBoxWidth = 44;

    /// <summary>两个得分数字框的高度（旧值随字号 ≈26；16 号字要 34 才不裁字）。</summary>
    internal const double ScoreBoxHeight = 34;

    private readonly TextBox _homeScore;
    private readonly TextBox _awayScore;
    private readonly TextBlock _homeLabel;
    private readonly TextBlock _awayLabel;
    private readonly TextBlock _scoreWarning;
    private readonly TextBox _duration;
    private readonly TextBlock _durationNote = null!;
    private readonly WrapPanel _durationLine;
    private readonly StackPanel _boMinorList = new();

    /// <summary>正在把值写回另一个框 / 写回控件（不是用户输入）：这时的 TextChanged 一律忽略。</summary>
    private bool _syncing;

    /// <summary>这张卡已经按模型画过一次了（没画之前不写模型）。</summary>
    private bool _loaded;

    /// <summary>先填的是队伍1还是队伍2（null = 还没填）。用户改先填的那个 → 另一个自动跟着变。</summary>
    private bool? _primaryIsHome;

    public SettlementCard(ScheduleFlowContext context, int number)
        : base(context, number, CardTitle, "下一场", TitleFontBoost)
    {
        _homeScore = BuildScoreBox();
        _awayScore = BuildScoreBox();

        _homeScore.TextChanged += (_, _) => OnScoreTextChanged(true);
        _awayScore.TextChanged += (_, _) => OnScoreTextChanged(false);

        _scoreWarning = EditorChrome.Dim(string.Empty, HintFontSize, wrap: true);
        _scoreWarning.Foreground = EditorChrome.Brush("EdWarn", Brushes.Orange);
        _scoreWarning.HorizontalAlignment = HorizontalAlignment.Right;
        _scoreWarning.VerticalAlignment = VerticalAlignment.Center;
        _scoreWarning.TextAlignment = TextAlignment.Right;
        _scoreWarning.Margin = new Thickness(8, 0, 0, 0);

        // 得分那一行：左起 标签 / 队伍1 / 框 / 队伍2 / 框 / **行尾的不合规提醒**
        var scoreRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };

        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scoreRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _homeLabel = EditorChrome.Label("队伍1", LabelFontSize, 3);
        _awayLabel = EditorChrome.Label("队伍2", LabelFontSize, 3);
        _homeLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        _awayLabel.TextTrimming = TextTrimming.CharacterEllipsis;

        scoreRow.Children.Add(Cell(EditorChrome.Label("得分", LabelFontSize, 4), 0));
        scoreRow.Children.Add(Cell(_homeLabel, 1));
        scoreRow.Children.Add(Cell(_homeScore, 2));
        scoreRow.Children.Add(Cell(_awayLabel, 3, new Thickness(6, 0, 3, 0)));
        scoreRow.Children.Add(Cell(_awayScore, 4));
        scoreRow.Children.Add(Cell(_scoreWarning, 5));

        Content.Children.Add(scoreRow);

        PaintSideColors();

        // 得分下方只保留「按 BO 的总小分」；原来的小分 / 逃出 / 本 BO 大分 / 系列比分小字全部删除。
        _boMinorList.Margin = new Thickness(0, 6, 0, 0);
        Content.Children.Add(_boMinorList);

        // 「用时」**只有加赛半场才录**（用户要求）：非加赛半场整行 Collapsed —— 不留空白占位，
        // 也不往模型里写（见 RefreshDurationRow 与下面 write 回调里的判定）。
        _durationLine = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _durationLine.Children.Add(EditorChrome.Label("用时", LabelFontSize, 4));

        _duration = context.Main.BuildScheduleNumberBox("对局用时", value =>
        {
            // 非加赛半场：**一个字都不写进模型**（旧数据里的历史用时原样留着，只是界面不显示、导出也不带）
            if (!IsTiebreakHalf) return;

            Context.Record.DurationSeconds = value;
            _durationNote.Text = Context.Record.DurationText;
        });

        _durationNote = EditorChrome.Dim(string.Empty, HintFontSize, wrap: false);
        _durationNote.VerticalAlignment = VerticalAlignment.Center;
        _durationNote.Margin = new Thickness(6, 0, 0, 0);

        _durationLine.Children.Add(_duration);
        _durationLine.Children.Add(_durationNote);
        Content.Children.Add(_durationLine);
    }

    public override bool IsComplete => true;

    /// <summary>探针 / 自检用：队伍1得分框。</summary>
    internal TextBox HomeScoreBox => _homeScore;

    /// <summary>探针 / 自检用：队伍2得分框。</summary>
    internal TextBox AwayScoreBox => _awayScore;

    /// <summary>探针 / 自检用：对局用时框。</summary>
    internal TextBox Duration => _duration;

    /// <summary>探针 / 自检用：行尾的不合规提醒。</summary>
    internal string WarningText => _scoreWarning.Text;

    /// <summary>探针 / 自检用：字段标签字号。</summary>
    internal double LabelFontSizeForProbe => _homeLabel.FontSize;

    /// <summary>探针 / 自检用：按 BO 总小分的字号。</summary>
    internal double ReadoutFontSizeForProbe => ReadoutFontSize;

    /// <summary>探针 / 自检用：按 BO 总小分的字号。</summary>
    internal double SeriesFontSizeForProbe => ReadoutFontSize;

    /// <summary>探针 / 自检用：两个得分框实际画出来的高度。</summary>
    internal double ScoreBoxActualHeightForProbe => _homeScore.ActualHeight;

    /// <summary>探针 / 自检用：本半场是不是加赛半场（界面这一侧的判定结果）。</summary>
    internal bool IsTiebreakHalfForProbe => IsTiebreakHalf;

    internal bool IsTiebreakHalf => Context.Schedule.IsTiebreakHalf(Context.Record);

    /// <summary>探针 / 自检用：「用时」整行现在露不露出来（非加赛 = Collapsed，不留空白）。</summary>
    internal bool DurationRowVisibleForProbe => _durationLine.Visibility == Visibility.Visible;

    /// <summary>探针 / 自检用：「用时」那一行本体（量可见性 / 高度用）。</summary>
    internal FrameworkElement DurationRowForProbe => _durationLine;

    /// <summary>探针 / 自检用：用时框右边的时长文字（非加赛半场必须是空串）。</summary>
    internal string DurationNoteText => _durationNote.Text;

    /// <summary>探针 / 自检用：两个得分框现在画的字号（用户要求放大）。</summary>
    internal double ScoreBoxFontSizeForProbe => _homeScore.FontSize;

    /// <summary>探针 / 自检用：两个得分框的固定高度（字号放大后同步加高）。</summary>
    internal double ScoreBoxHeightForProbe => _homeScore.Height;
    internal void TypeDuration(string text) => _duration.Text = text;

    /// <summary>
    /// 按"本半场是不是加赛"把「用时」整行显示 / 收起。
    /// **非加赛半场 Collapsed**（不是 Hidden）：不占高度、不留空白；同时清掉右边的时长文字。
    /// </summary>
    private void RefreshDurationRow()
    {
        bool tiebreak = IsTiebreakHalf;

        _durationLine.Visibility = tiebreak ? Visibility.Visible : Visibility.Collapsed;
        if (!tiebreak) _durationNote.Text = string.Empty;
    }

    /// <summary>探针 / 自检用：把队伍1框当成用户输入改成这个文字。</summary>
    internal void TypeHomeScore(string text) => _homeScore.Text = text;

    /// <summary>探针 / 自检用：把队伍2框当成用户输入改成这个文字。</summary>
    internal void TypeAwayScore(string text) => _awayScore.Text = text;

    /// <summary>
    /// 这一对要不要在点「下一步」时二次确认：不合法 / 没填完时给出完整可读文字；合法或空着返回 false。
    /// **只返回文字，不弹窗、不抛异常。**
    /// </summary>
    internal bool TryGetIllegalScore(out string message)
    {
        message = string.Empty;

        if (!TryReadPair(out int home, out int away))
        {
            string homeText = _homeScore.Text.Trim();
            string awayText = _awayScore.Text.Trim();

            if (homeText.Length == 0 && awayText.Length == 0) return false;

            message = homeText.Length == 0 || awayText.Length == 0
                ? $"{Context.Record.Title} 的小分没填完"
                : $"{Context.Record.Title} 的小分不是两个 0 到 5 的数字";
            return true;
        }

        if (home == 0 && away == 0) return false;
        if (MinorScores.IsLegalPair(home, away)) return false;

        message = $"{Context.Record.Title} 的小分 {home}:{away} 不在 {MinorScores.LegalListText} 里";
        return true;
    }

    /// <summary>一个固定宽度的得分框（数字键盘 / 粘贴都走普通 TextBox）。**不设悬停提示**。</summary>
    private static TextBox BuildScoreBox()
    {
        var box = EditorChrome.TextBox("0", ScoreBoxWidth);
        box.FontSize = ScoreBoxFontSize;
        box.Padding = new Thickness(4, 2, 4, 2);
        box.Height = ScoreBoxHeight;                        // 字号 16 下 34 高才不裁字（不再靠内容撑）
        box.VerticalContentAlignment = VerticalAlignment.Center;
        return box;
    }

    private static FrameworkElement Cell(FrameworkElement content, int column, Thickness? margin = null)
    {
        Grid.SetColumn(content, column);
        if (margin.HasValue) content.Margin = margin.Value;
        return content;
    }

    /// <summary>
    /// 用户改了一个得分框：
    /// **先填的那个**改 → 另一个自动 = 5 - 这个值；
    /// **另一个**改 → 不碰先填的那个（两个都变成手填，交给五种组合校验）。
    /// </summary>
    private void OnScoreTextChanged(bool isHome)
    {
        if (_syncing || !_loaded) return;

        if (_primaryIsHome == null) _primaryIsHome = isHome;

        var box = isHome ? _homeScore : _awayScore;
        string text = box.Text.Trim();

        if (text.Length == 0)
        {
            // 清空了就先不认定"先填哪一个"：下一次输入的那个重新成为先填的，自动带出另一个。
            _primaryIsHome = null;
            PaintScoreState();
            PaintReadout();
            return;
        }

        // 只有"五种合法组合里的值"才有唯一补数（0↔5 / 1↔3 / 2↔2 / 3↔1 / 5↔0）。
        // 4 或 6 这类值没有合法对：只提醒 + 红框，**不自动补另一个、也不进模型**。
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && MinorScores.TryLegalCounterpart(value, out int counterpart)
            && _primaryIsHome == isHome)
        {
            SetOtherBox(!isHome, counterpart);
        }

        PaintScoreState();

        // 两个值都在 {0,1,2,3,5} 里才写模型（3:2 这种"两个值都认得、组合不合法"也写，
        // 好让 Validate / 导出 / 二次确认看到用户实际填的那一对；4:1 里的 4 不写）。
        if (TryReadPair(out int home, out int away)
            && MinorScores.TryLegalCounterpart(home, out _)
            && MinorScores.TryLegalCounterpart(away, out _))
        {
            Context.Record.SetTeamScores(home, away);
            Context.NotifySettlementChanged();
        }

        PaintReadout();
        NoteEdited();
    }

    /// <summary>程序把值写进另一个框（不是用户输入）。</summary>
    private void SetOtherBox(bool isHome, int value)
    {
        _syncing = true;
        try
        {
            var box = isHome ? _homeScore : _awayScore;
            box.Text = value.ToString(CultureInfo.InvariantCulture);
            PaintScoreBoxSide(box, isHome ? Context.Record.Home.Camp : Context.Record.Away.Camp);
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>
    /// **蓝 = 求生方、红 = 监管方**（评论 #15 / 用户确认）：两个数字框按**本半场阵营**上色，
    /// 所以换边之后谁蓝谁红一起跟着变（<see cref="PaintSideColors"/> 在每次按模型重画时都会跑）。
    /// </summary>
    internal void PaintSideColors()
    {
        if (Context.Record == null) return;

        PaintScoreBoxSide(_homeScore, Context.Record.Home.Camp);
        PaintScoreBoxSide(_awayScore, Context.Record.Away.Camp);

        _homeLabel.Foreground = MatchSideColors.BrushFor(Context.Record.Home.Camp);
        _awayLabel.Foreground = MatchSideColors.BrushFor(Context.Record.Away.Camp);
    }

    private static void PaintScoreBoxSide(TextBox box, PlayerCamp camp)
    {
        box.BorderBrush = MatchSideColors.BrushFor(camp);
        box.BorderThickness = new Thickness(2);
    }

    /// <summary>探针 / 自检用：队伍1得分框的边线颜色（蓝 = 求生方 / 红 = 监管方）。</summary>
    internal Color HomeScoreColorForProbe => (_homeScore.BorderBrush as SolidColorBrush)?.Color ?? Colors.Transparent;

    /// <summary>探针 / 自检用：队伍2得分框的边线颜色。</summary>
    internal Color AwayScoreColorForProbe => (_awayScore.BorderBrush as SolidColorBrush)?.Color ?? Colors.Transparent;

    private bool TryReadPair(out int home, out int away)
    {
        home = 0;
        away = 0;

        return int.TryParse(_homeScore.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out home)
               && int.TryParse(_awayScore.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out away);
    }

    /// <summary>行尾提醒 + 两个框的红框：五种组合之外就提醒，合法 / 空着就不提醒。</summary>
    private void PaintScoreState()
    {
        bool homeParsed = int.TryParse(_homeScore.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int home);
        bool awayParsed = int.TryParse(_awayScore.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int away);
        bool validRange = homeParsed && awayParsed && home is >= 0 and <= 5 && away is >= 0 and <= 5;
        bool empty = _homeScore.Text.Trim().Length == 0 && _awayScore.Text.Trim().Length == 0;

        if (!validRange)
        {
            _scoreWarning.Text = empty ? string.Empty : "两个数字都要填 0 到 5";
            SetBorders(validRange);
            return;
        }

        if (home == 0 && away == 0)
        {
            _scoreWarning.Text = string.Empty;
            SetBorders(true);
            return;
        }

        bool legal = MinorScores.IsLegalPair(home, away);
        _scoreWarning.Text = legal ? string.Empty : $"{home}:{away} 不在 {MinorScores.LegalListText} 里";
        SetBorders(legal);
    }

    private void SetBorders(bool legal)
    {
        // 蓝 / 红是**阵营色**，不拿来表示"是否合法"：不合法改底色 + 行尾文字，阵营色始终留在框上。
        PaintSideColors();

        var background = legal
            ? EditorChrome.Brush("EdTrack", Brushes.Black)
            : DangerTint;

        _homeScore.Background = background;
        _awayScore.Background = background;
    }

    private static readonly Brush DangerTint = CreateDangerTint();

    private static Brush CreateDangerTint()
    {
        // 仍是 Theme 的 EdDanger（红）只是加了透明度 —— 不另外写死一个红色。
        var red = (EditorChrome.Brush("EdDanger", Brushes.IndianRed) as SolidColorBrush)?.Color
                  ?? Color.FromRgb(0xC0, 0x50, 0x4D);
        var brush = new SolidColorBrush(Color.FromArgb(0x40, red.R, red.G, red.B));
        brush.Freeze();
        return brush;
    }

    /// <summary>刷新按 BO 的总小分列表（全部从模型现算，不存第二份）。</summary>
    private void PaintReadout()
    {
        var series = SeriesScore.Compute(Context.Schedule);
        _boMinorList.Children.Clear();
        foreach (BoScore bo in series.Bos)
        {
            string value = bo.IsComplete ? $"{bo.HomeMinor}:{bo.AwayMinor}" : "未填写";
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 1, 0, 1),
            };
            line.Children.Add(EditorChrome.Label($"BO{bo.BoNumber} 总小分", ReadoutFontSize, 4));
            var valueText = EditorChrome.Label(value, ReadoutFontSize, 8);
            if (!bo.IsComplete)
            {
                valueText.Foreground = EditorChrome.Brush("EdDimText", Brushes.Gray);
            }
            line.Children.Add(valueText);
            _boMinorList.Children.Add(line);
        }
    }

    protected override void OnLoad()
    {
        _loaded = false;
        _primaryIsHome = null;

        _homeLabel.Text = Context.PreMatch.Team1.DisplayName;
        _awayLabel.Text = Context.PreMatch.Team2.DisplayName;

        _syncing = true;
        try
        {
            _homeScore.Text = Context.Record.HomeScore.ToString(CultureInfo.InvariantCulture);
            _awayScore.Text = Context.Record.AwayScore.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _syncing = false;
        }

        // 用时只在加赛半场显示 / 可填；非加赛半场的历史用时**留在模型里**，界面一个字都不显示
        RefreshDurationRow();
        _duration.Text = IsTiebreakHalf
            ? Context.Record.DurationSeconds.ToString(CultureInfo.InvariantCulture)
            : "0";
        if (IsTiebreakHalf) _durationNote.Text = Context.Record.DurationText;

        _loaded = true;
        PaintSideColors();
        PaintScoreState();
        PaintReadout();
    }

    protected override void OnClearVisuals()
    {
        _primaryIsHome = null;

        _syncing = true;
        try
        {
            _homeScore.Text = "0";
            _awayScore.Text = "0";
        }
        finally
        {
            _syncing = false;
        }

        _duration.Text = "0";
        _durationNote.Text = IsTiebreakHalf ? "00:00" : string.Empty;

        PaintScoreState();
        PaintReadout();
    }

    protected override void OnSetEnabled(bool enabled)
    {
        _homeScore.IsEnabled = enabled;
        _awayScore.IsEnabled = enabled;
        _duration.IsEnabled = enabled && IsTiebreakHalf;
    }
}
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json.Serialization;

namespace EsportsDirector.Core;

/// <summary>
/// 池子的种类：求生角色 / 监管角色 / 地图。
/// 三者在界面上是三张卡片（"游戏信息编辑"），在 <c>pools.json</c> 里是三个数组（见 <see cref="MatchPoolsFile"/>）。
/// </summary>
public enum GamePoolKind
{
    /// <summary>求生者角色池。</summary>
    Survivor,

    /// <summary>监管者角色池。</summary>
    Hunter,

    /// <summary>地图池。</summary>
    Map,
}

/// <summary>
/// 池子里的一项：一个角色或一张地图。**每项 = 名称 + 图片路径 + 一个稳定 id**（用户明确要求）。
///
/// <para>**id 是稳定的**：改名、换图、拖动顺序都不会改它；规则 / 赛程里引用角色时就引用它。
/// 内置默认项的 id 是**确定性的**（<c>sur:原名</c> / <c>hun:原名</c> / <c>map:neo 地图枚举名</c>），
/// 这样默认池在任何机器、任何一次运行里都完全一致（也方便和 neo-bpsys 的名单对上）；
/// 用户后来新增的项用 GUID。</para>
///
/// <para>**图片可以没有**（用户明确要求"图片路径可为空"）：<see cref="ImagePath"/> 为空、
/// 或者指向一个不存在的文件，都算"缺图"（见 <see cref="IsImageMissing"/>），
/// 界面拿它显示占位图并在状态栏提示，**不抛异常**。</para>
/// </summary>
public sealed class GamePoolItem : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = string.Empty;
    private string? _imagePath;
    private string? _fullImage;

    /// <summary>稳定 id（改名 / 换图 / 拖动顺序都不变）。</summary>
    public string Id
    {
        get => _id;
        set => Set(ref _id, value ?? string.Empty);
    }

    /// <summary>名称（角色名 / 地图名）。池子里**不允许重名**，校验见 <see cref="GamePool.Validate"/>。</summary>
    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value ?? string.Empty)) Raise(nameof(DisplayName));
        }
    }

    /// <summary>
    /// 图片路径（**可为空 = 缺图**）。1.0.17 起默认池存的是**相对数据目录**的路径
    /// （<c>images\characters\survivors\xxx.png</c>，见 <see cref="GamePoolImage"/>）；
    /// 老工程里的绝对路径也照样能读。本程序只存路径，不复制图片，也绝不读写 neo-bpsys 的文件。
    /// </summary>
    public string? ImagePath
    {
        get => _imagePath;
        set
        {
            if (!Set(ref _imagePath, value)) return;
            Raise(nameof(HasImage));
            Raise(nameof(ResolvedImagePath));
            Raise(nameof(IsImageMissing));
            Raise(nameof(ImageState));
        }
    }

    /// <summary>
    /// **全身立绘**的相对路径（1.0.45）。**可为空 = 没有立绘**，此时角色选择界面回退到
    /// <see cref="ImagePath"/> 的图标；禁用位始终用 <see cref="ImagePath"/>，不受这里影响。
    /// 默认池由 dwrg.wiki 的 <c>&lt;角色&gt;立绘2.png</c>（无背景全身像）抓取，落点
    /// <c>images\characters\survivors|hunters\full\&lt;slug&gt;.png</c>；
    /// 老 <c>pools.json</c> 没有这个字段 → null（不报错）。
    /// </summary>
    public string? FullImage
    {
        get => _fullImage;
        set
        {
            if (!Set(ref _fullImage, value)) return;
            Raise(nameof(HasFullImage));
            Raise(nameof(ResolvedFullImagePath));
            Raise(nameof(IsFullImageMissing));
            Raise(nameof(FullImageState));
        }
    }

    /// <summary>它属于哪个池子（由所在的 <see cref="GamePool"/> 填，不参与序列化 —— 数组本身已经表达了种类）。</summary>
    [JsonIgnore]
    public GamePoolKind Kind { get; internal set; }

    /// <summary>填了图片路径（**注意：填了不等于文件真的在**，见 <see cref="IsImageMissing"/>）。</summary>
    [JsonIgnore]
    public bool HasImage => !string.IsNullOrWhiteSpace(ImagePath);

    /// <summary>
    /// 图片的实际文件路径：相对路径按 <see cref="AppPaths.DataDirectory"/> 解析，绝对路径原样返回。
    /// 空 / 非法路径返回 <c>null</c>（不抛异常）。
    /// </summary>
    [JsonIgnore]
    public string? ResolvedImagePath => GamePoolImage.Resolve(ImagePath);

    /// <summary>
    /// 是否缺图：路径为空 **或** 文件不存在。
    /// 相对路径按数据目录解析（见 <see cref="GamePoolImage"/>），所以 <c>IsImageMissing</c>
    /// 不受程序当前工作目录影响；坏路径也不会崩。
    /// </summary>
    [JsonIgnore]
    public bool IsImageMissing => GamePoolImage.IsMissing(ImagePath);

    /// <summary>状态栏 / 列表里显示的图片状态文字。</summary>
    [JsonIgnore]
    public string ImageState => IsImageMissing ? "缺图" : "有图";

    /// <summary>填了全身立绘路径（同样：填了不等于文件真的在，见 <see cref="IsFullImageMissing"/>）。</summary>
    [JsonIgnore]
    public bool HasFullImage => !string.IsNullOrWhiteSpace(FullImage);

    /// <summary>
    /// 全身立绘的实际文件路径（相对路径按数据目录解析）；没有立绘 / 路径非法返回 <c>null</c>。
    /// 角色选择界面拿它画大图，为 null 时回退到 <see cref="ResolvedImagePath"/> 的图标。
    /// </summary>
    [JsonIgnore]
    public string? ResolvedFullImagePath => GamePoolImage.ResolveFull(this);

    /// <summary>全身立绘是不是缺失（没填 / 文件不存在 / 非法路径都算缺失）。</summary>
    [JsonIgnore]
    public bool IsFullImageMissing => GamePoolImage.IsFullMissing(this);

    /// <summary>状态栏 / 列表里显示的立绘状态文字。</summary>
    [JsonIgnore]
    public string FullImageState => IsFullImageMissing ? "缺立绘" : "有立绘";

    /// <summary>界面标题（没填名字时给个占位，纯显示用）。</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "（未命名）" : Name;

    public override string ToString() => $"{DisplayName}{(IsImageMissing ? "[缺图]" : string.Empty)}";

    /// <summary>拷一份（id 一起拷 —— 克隆出来的池子要能对应回原项）。</summary>
    public GamePoolItem Clone() => new()
    {
        Id = Id,
        Name = Name,
        ImagePath = ImagePath,
        FullImage = FullImage,
        Kind = Kind,
    };
}

/// <summary>
/// 一个池子（求生角色 / 监管角色 / 地图）：一个**有序**列表 + 增 / 删 / 改名 / 换图 + 重名校验。
///
/// <para>**所有校验只返回文字、绝不抛异常**（沿用本项目的既有风格，见
/// <see cref="PreMatchInfo.Validate"/>）：界面直接把返回的文字写进状态栏。</para>
///
/// <para>列表顺序就是界面上的显示顺序（拖动排序改的就是这个数组），空间不够时再分页即可。</para>
/// </summary>
public sealed class GamePool : ObservableObject
{
    private string _label;

    public GamePool(GamePoolKind kind, string? label = null)
    {
        Kind = kind;
        _label = label ?? DefaultLabel(kind);

        // 池子的"条目数 / 名称列表 / 缺图列表"都是**推出来**的，所以增删条目、
        // 改名、换图都要让订阅它的组件（状态栏、规则校验）知道自己该重读了。
        Items.CollectionChanged += OnItemsChanged;
    }

    /// <summary>池子的种类。</summary>
    public GamePoolKind Kind { get; }

    /// <summary>中文标签（"求生角色" / "监管角色" / "地图"，提示文字与 Excel 表头都用它）。</summary>
    public string Label
    {
        get => _label;
        set => Set(ref _label, value ?? string.Empty);
    }

    /// <summary>池子里的条目，**数组顺序 = 显示顺序**。</summary>
    public ObservableCollection<GamePoolItem> Items { get; } = new();

    /// <summary>条目数。</summary>
    [JsonIgnore]
    public int Count => Items.Count;

    /// <summary>全部名称（按显示顺序）。</summary>
    [JsonIgnore]
    public IEnumerable<string> Names => Items.Select(i => i.Name);

    /// <summary>缺图的条目（状态栏提示用，见 <see cref="GamePoolItem.IsImageMissing"/>）。</summary>
    [JsonIgnore]
    public IEnumerable<GamePoolItem> MissingImageItems => Items.Where(i => i.IsImageMissing);

    public static string DefaultLabel(GamePoolKind kind) => kind switch
    {
        GamePoolKind.Survivor => "求生角色",
        GamePoolKind.Hunter => "监管角色",
        _ => "地图",
    };

    // ---------------------------------------------------------------- 增

    /// <summary>
    /// 新增一条（只给名称）。**名称重复 / 名称为空时返回 null 并把可读原因写进 <paramref name="error"/>**（不抛异常）。
    /// </summary>
    public GamePoolItem? Add(string? name, out string? error) => Add(name, null, null, null, out error);

    /// <summary>
    /// 新增一条（可以顺便给图标路径与稳定 id）。**名称重复 / 名称为空时返回 null 并把可读原因写进
    /// <paramref name="error"/>**（不抛异常）。
    /// </summary>
    public GamePoolItem? Add(string? name, string? imagePath, string? id, out string? error)
        => Add(name, imagePath, null, id, out error);

    /// <summary>
    /// 新增一条（可以顺便给**图标路径 / 全身立绘路径**与稳定 id）。**名称重复 / 名称为空时返回 null
    /// 并把可读原因写进 <paramref name="error"/>**（不抛异常）。
    /// </summary>
    public GamePoolItem? Add(string? name, string? imagePath, string? fullImage, string? id, out string? error)
    {
        if (!TryValidateName(name, null, out error)) return null;

        var item = new GamePoolItem
        {
            Name = (name ?? string.Empty).Trim(),
            ImagePath = NormalizeImagePath(imagePath),
            FullImage = NormalizeImagePath(fullImage),
            Kind = Kind,
        };

        if (!string.IsNullOrWhiteSpace(id)) item.Id = id;
        Items.Add(item);
        error = null;
        return item;
    }

    /// <summary>把一个已经建好的条目加进来（导入 / 克隆用）。同样做重名校验。</summary>
    public bool TryAdd(GamePoolItem item, out string? error)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!TryValidateName(item.Name, item, out error)) return false;
        item.Kind = Kind;
        Items.Add(item);
        error = null;
        return true;
    }

    // ---------------------------------------------------------------- 删

    /// <summary>删掉一条。返回是否真的删掉了（传 null / 不在池子里 → false，不抛异常）。</summary>
    public bool Remove(GamePoolItem? item)
    {
        if (item == null) return false;
        return Items.Remove(item);   // 通知由 OnItemsChanged 统一发
    }

    /// <summary>按 id 删掉一条。</summary>
    public bool RemoveById(string? id)
    {
        var item = FindById(id);
        return item != null && Remove(item);
    }

    /// <summary>清空（载入外部规则前用）。</summary>
    public void Clear()
    {
        DetachItems();
        Items.Clear();
        RaiseCounters();
    }

    // ---------------------------------------------------------------- 改（改名 / 换图）

    /// <summary>改名。重名 / 空名 → 返回 false 并把可读原因写进 <paramref name="error"/>。</summary>
    public bool Rename(GamePoolItem? item, string? newName, out string? error)
    {
        error = null;
        if (item == null) { error = "没有指定要改名的条目"; return false; }
        if (!Items.Contains(item)) { error = $"条目「{item.DisplayName}」不在{Label}池里"; return false; }
        if (!TryValidateName(newName, item, out error)) return false;

        item.Name = (newName ?? string.Empty).Trim();
        return true;
    }

    /// <summary>按 id 改名。</summary>
    public bool RenameById(string? id, string? newName, out string? error)
    {
        var item = FindById(id);
        if (item == null)
        {
            error = $"找不到 id 为「{id}」的{Label}";
            return false;
        }

        return Rename(item, newName, out error);
    }

    /// <summary>
    /// 换图（**允许传空 = 清掉图片，变成"缺图"**）。
    /// 只检查路径的写法，不去检查文件在不在 —— 文件可能稍后才放上去，缺图由 <see cref="GamePoolItem.IsImageMissing"/> 判。
    /// </summary>
    public bool SetImage(GamePoolItem? item, string? imagePath, out string? error)
    {
        error = null;
        if (item == null) { error = "没有指定要换图的条目"; return false; }
        if (!Items.Contains(item)) { error = $"条目「{item.DisplayName}」不在{Label}池里"; return false; }

        string? normalized = NormalizeImagePath(imagePath);
        if (normalized != null && normalized.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = $"图片路径里有非法字符：{normalized}";
            return false;
        }

        item.ImagePath = normalized;
        return true;
    }

    /// <summary>按 id 换图。</summary>
    public bool SetImageById(string? id, string? imagePath, out string? error)
    {
        var item = FindById(id);
        if (item == null)
        {
            error = $"找不到 id 为「{id}」的{Label}";
            return false;
        }

        return SetImage(item, imagePath, out error);
    }

    // ---------------------------------------------------------------- 查

    /// <summary>按名称找（忽略大小写与首尾空白；找不到返回 null）。</summary>
    public GamePoolItem? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();
        return Items.FirstOrDefault(i => string.Equals(i.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>按 id 找（找不到返回 null）。</summary>
    public GamePoolItem? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));
    }

    /// <summary>池子里是不是已经有这个名字了。</summary>
    public bool ContainsName(string? name) => FindByName(name) != null;

    /// <summary>
    /// 名称校验：不能为空、不能与**别的**条目重名（<paramref name="except"/> 是"改名时的自己"，跳过它）。
    /// 重名比较：去首尾空白 + 忽略大小写。
    /// </summary>
    public bool TryValidateName(string? name, GamePoolItem? except, out string? error)
    {
        error = null;
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = $"{Label}名称不能为空";
            return false;
        }

        var clash = Items.FirstOrDefault(i =>
            !ReferenceEquals(i, except)
            && string.Equals(i.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));

        if (clash != null)
        {
            error = $"{Label}名称「{trimmed}」与已有条目重复";
            return false;
        }

        return true;
    }

    // ---------------------------------------------------------------- 校验 / 摘要

    /// <summary>逐条可读的池子问题（空列表 = 没问题）。**不抛异常**。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        for (int i = 0; i < Items.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Items[i].Name)) errors.Add($"{Label}池第 {i + 1} 项没有名称");
        }

        foreach (var group in Items
                     .Where(i => !string.IsNullOrWhiteSpace(i.Name))
                     .GroupBy(i => i.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            errors.Add($"{Label}池里有 {group.Count()} 个条目叫「{group.Key}」");
        }

        return errors;
    }

    /// <summary>一句话摘要（状态栏用）："求生角色 53 条 · 缺图 0"。</summary>
    public string Describe() => $"{Label} {Items.Count} 条（缺图 {MissingImageItems.Count()}）";

    /// <summary>拷一份（深拷条目）。</summary>
    public GamePool Clone()
    {
        var copy = new GamePool(Kind, Label);
        foreach (var item in Items) copy.Items.Add(item.Clone());
        return copy;
    }

    /// <summary>把另一个池子的内容拷进来（保持 <see cref="Items"/> 实例不变，便于界面绑定）。</summary>
    public void CopyFrom(GamePool other)
    {
        if (other == null) return;

        DetachItems();
        Items.Clear();
        foreach (var item in other.Items) Items.Add(item.Clone());
        RaiseCounters();
    }

    /// <summary>条目增删 / 改名 / 换图之后统一抛这几个推导属性的通知。</summary>
    private void RaiseCounters()
    {
        Raise(nameof(Count));
        Raise(nameof(Names));
        Raise(nameof(MissingImageItems));
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (GamePoolItem item in e.OldItems) item.PropertyChanged -= OnItemChanged;

        if (e.NewItems != null)
            foreach (GamePoolItem item in e.NewItems) item.PropertyChanged += OnItemChanged;

        RaiseCounters();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => RaiseCounters();

    /// <summary>退订所有条目（清空前用，免得留下悬挂的订阅）。</summary>
    private void DetachItems()
    {
        foreach (var item in Items) item.PropertyChanged -= OnItemChanged;
    }

    /// <summary>空路径统一成 null（空串 = 缺图，不写成 ""）。</summary>
    private static string? NormalizeImagePath(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Trim();
}

/// <summary>
/// 「游戏信息」三张池子：求生角色 / 监管角色 / 地图。**1.0.17 起与赛制规则解耦**，
/// 单独存在 <c>%APPDATA%\AiD\pools.json</c>（见 <see cref="MatchPoolsFile"/>），
/// **与 neo-bpsys 的任何文件都不发生关系**。
///
/// <para><see cref="CreateDefault"/> 里的名单以 neo-bpsys-wpf 的默认名单为准：
/// 角色 = <c>neo-bpsys-wpf\Resources\data\CharacterList.json</c> 的全部条目（51 求生 + 34 监管，名称原文照抄），
/// 之后又按 dwrg.wiki（第五人格 BWIKI）的角色分类补上了分类里多出的 4 个（求生 **神童 / 默剧艺人**、
/// 监管 **心兽 / 牙医**，阵营按页面正文的角色模板判定，见 <c>artifacts\wiki-fetch\name-diff.txt</c>），
/// 现在共 **53 求生 + 36 监管**；地图 = <c>neo_bpsys_wpf.Core.Enums.Map</c> 去掉 <c>NoBans</c> 的 9 张
/// （中文名取该程序的 <c>Locales\Lang.resx</c>，id 用枚举名，方便将来和它对齐）。
/// 图片路径来自 <see cref="PoolImageCatalog"/>（相对数据目录；抓取失败的条目留空 = 缺图）。</para>
/// </summary>
public sealed class GamePools : ObservableObject
{
    /// <summary>
    /// 三张池子。**任何一个池子有变化都会在这里抛一次通知**（订阅 <see cref="GamePools"/> 的组件
    /// —— 例如状态栏的"共 N 条 / 缺图 M 张"——不用逐个池子去订阅）。
    /// </summary>
    public GamePools()
    {
        foreach (var pool in All)
        {
            pool.PropertyChanged += (_, _) =>
            {
                Raise(nameof(All));
                Raise(nameof(IsEmpty));
            };
        }
    }

    /// <summary>求生角色池。</summary>
    public GamePool Survivors { get; } = new(GamePoolKind.Survivor);

    /// <summary>监管角色池。</summary>
    public GamePool Hunters { get; } = new(GamePoolKind.Hunter);

    /// <summary>地图池。</summary>
    public GamePool Maps { get; } = new(GamePoolKind.Map);

    // ---------------------------------------------------------------- 全局禁用名额（内容数据，落 pools.json）
    //
    // 1.0.17 拆文件时把「全局禁用数量」的覆盖值从规则挪到了池子这边：它是**名额**（内容数据），
    // 与 BO 步骤里"哪些选择进入全局禁用"的**规则**分开。null = 没有覆盖 = 按规则步骤算式推导
    // （默认规则算出来正好是 16 / 4）。这样「只改规则」不会写 pools.json，「只改名额」也不会写 rules.json。

    private int? _globalBanSurvivorOverride;
    private int? _globalBanHunterOverride;

    /// <summary>求生角色全局禁用名额的覆盖值（null = 按规则步骤推导）。</summary>
    [JsonIgnore]
    public int? GlobalBanSurvivorsOverride
    {
        get => _globalBanSurvivorOverride;
        set => SetGlobalBanCapacity(PlayerCamp.Sur, value);
    }

    /// <summary>监管角色全局禁用名额的覆盖值（null = 按规则步骤推导）。</summary>
    [JsonIgnore]
    public int? GlobalBanHuntersOverride
    {
        get => _globalBanHunterOverride;
        set => SetGlobalBanCapacity(PlayerCamp.Hun, value);
    }

    /// <summary>是不是有任何一个阵营的名额被手动设置过（界面提示"当前为手动设置"用）。</summary>
    [JsonIgnore]
    public bool HasGlobalBanOverride
        => _globalBanSurvivorOverride.HasValue || _globalBanHunterOverride.HasValue;

    /// <summary>取某一个阵营的名额覆盖值（null = 没有覆盖）。</summary>
    public int? GlobalBanCapacityOverride(PlayerCamp camp)
        => camp == PlayerCamp.Sur ? _globalBanSurvivorOverride : _globalBanHunterOverride;

    /// <summary>
    /// 设 / 清某一个阵营的全局禁用名额（<c>null</c> = 回到"按规则步骤算式推导"）。
    /// 负数夹到 0；**不抛异常**（沿用本项目"校验只给文字"的风格）。值真的变了才抛通知。
    /// </summary>
    public void SetGlobalBanCapacity(PlayerCamp camp, int? capacity)
    {
        int? value = capacity.HasValue ? Math.Max(0, capacity.Value) : null;

        if (camp == PlayerCamp.Sur)
        {
            if (_globalBanSurvivorOverride == value) return;
            _globalBanSurvivorOverride = value;
            Raise(nameof(GlobalBanSurvivorsOverride));
        }
        else
        {
            if (_globalBanHunterOverride == value) return;
            _globalBanHunterOverride = value;
            Raise(nameof(GlobalBanHuntersOverride));
        }

        Raise(nameof(HasGlobalBanOverride));
    }

    /// <summary>三个池子（遍历 / 校验 / 界面统一处理用）。</summary>
    [JsonIgnore]
    public IReadOnlyList<GamePool> All => [Survivors, Hunters, Maps];

    /// <summary>按种类取池子。</summary>
    public GamePool For(GamePoolKind kind) => kind switch
    {
        GamePoolKind.Survivor => Survivors,
        GamePoolKind.Hunter => Hunters,
        _ => Maps,
    };

    // ---------------------------------------------------------------- 默认名单（抄自 neo-bpsys-wpf）

    /// <summary>
    /// 默认求生角色名单（53 条）：前 51 条抄自 neo-bpsys-wpf 的 <c>Resources\data\CharacterList.json</c>（顺序照抄），
    /// 末尾 2 条（神童 / 默剧艺人）是 dwrg.wiki「求生者」分类里多出、上一轮没并进来的角色
    /// （按发布顺序追加在末尾，**不动既有条目的顺序与 id**）。
    /// </summary>
    public static readonly string[] DefaultSurvivorNames =
    [
        "调香师", "画家", "记者", "昆虫学者", "魔术师", "前锋", "舞女", "幸运儿", "园丁", "病患",
        "法罗女士", "火灾调查员", "教授", "拉拉队员", "木偶师", "囚徒", "先知", "野人", "杂技演员", "慈善家",
        "飞行家", "击球手", "勘探员", "律师", "牛仔", "入殓师", "小女孩", "医生", "咒术师", "大副",
        "弓箭手", "机械师", "空军", "盲女", "骑士", "守墓人", "小说家", "佣兵", "作曲家", "调酒师",
        "古董商", "祭司", "哭泣小丑", "冒险家", "气象学家", "玩具商", "心理学家", "邮差", "逃脱大师", "幻灯师",
        "斗牛士", "神童", "默剧艺人",
    ];

    /// <summary>
    /// 默认监管角色名单（36 条）：前 34 条抄自 neo-bpsys-wpf 的 <c>Resources\data\CharacterList.json</c>（顺序照抄），
    /// 末尾 2 条（心兽 / 牙医）是 dwrg.wiki「监管者」分类里多出的角色。
    /// </summary>
    public static readonly string[] DefaultHunterNames =
    [
        "26号守卫", "爱哭鬼", "跛脚羊", "雕刻家", "疯眼", "红蝶", "黄衣之主", "杰克", "鹿头", "孽蜥",
        "摄影师", "使徒", "宿伞之魂", "小提琴家", "隐士", "渔女", "博士", "厂长", "噩梦", "歌剧演员",
        "红夫人", "记录员", "蜡像师", "梦之女巫", "破轮", "时空之影", "守夜人", "小丑", "喧嚣", "愚人金",
        "蜘蛛", "杂货商", "台球手", "女王蜂", "心兽", "牙医",
    ];

    /// <summary>
    /// 默认地图（9 张）：名称取 neo-bpsys-wpf <c>Locales\Lang.resx</c> 的中文，id 用它 <c>Map</c> 枚举的名字
    /// （<c>NoBans</c> 不算地图，已排除）。
    /// </summary>
    public static readonly (string Id, string Name)[] DefaultMaps =
    [
        ("ArmsFactory", "军工厂"),
        ("TheRedChurch", "红教堂"),
        ("SacredHeartHospital", "圣心医院"),
        ("LeosMemory", "里奥的回忆"),
        ("MoonlitRiverPark", "月亮河公园"),
        ("LakesideVillage", "湖景村"),
        ("EversleepingTown", "永眠镇"),
        ("ChinaTown", "唐人街"),
        ("Darkwoods", "不归林"),
    ];

    /// <summary>
    /// 内置默认池：**53 求生 + 36 监管 + 9 地图**。图片路径来自 <see cref="PoolImageCatalog"/>
    /// （只含**确实下载成功**的图片，相对数据目录）；目录里没有的条目路径留空 = 缺图占位。
    /// id 是确定性的（<c>sur:调香师</c> 这种），所以每次调用得到的内容完全一样。
    /// </summary>
    public static GamePools CreateDefault()
    {
        var pools = new GamePools();

        foreach (var name in DefaultSurvivorNames)
            pools.Survivors.Add(
                name,
                PoolImageCatalog.For(GamePoolKind.Survivor, name),
                PoolImageCatalog.ForFull(GamePoolKind.Survivor, name),
                $"sur:{name}",
                out _);

        foreach (var name in DefaultHunterNames)
            pools.Hunters.Add(
                name,
                PoolImageCatalog.For(GamePoolKind.Hunter, name),
                PoolImageCatalog.ForFull(GamePoolKind.Hunter, name),
                $"hun:{name}",
                out _);

        foreach (var (id, name) in DefaultMaps)
            pools.Maps.Add(name, PoolImageCatalog.For(GamePoolKind.Map, name), $"map:{id}", out _);   // 地图没有全身立绘

        return pools;
    }

    // ---------------------------------------------------------------- 默认池版本 / 升级合并

    /// <summary>
    /// 内置默认池的**版本号**（<c>pools.json</c> 的 <c>defaultsVersion</c> 字段）：
    /// <list type="bullet">
    ///   <item><c>0</c>：1.0.18 之前写下的文件（没有这个字段）—— 求生 51 / 监管 34 / 地图 9；</item>
    ///   <item><c>1</c>：把 dwrg.wiki 分类里多出的 4 个角色并入默认池之后 —— 求生 53 / 监管 36 / 地图 9。</item>
    /// </list>
    /// **只在版本升级时合并一次**：用户主动删掉的默认项不会在每次启动时又被加回来。
    /// </summary>
    public const int CurrentDefaultsVersion = 1;

    /// <summary>
    /// 这份池子内容已经并到哪一版默认池（<see cref="CurrentDefaultsVersion"/> 是当前版本；
    /// 老 <c>pools.json</c> 读进来时是 <c>0</c>）。保存时原样写回 <c>defaultsVersion</c>。
    /// </summary>
    [JsonIgnore]
    public int DefaultsVersion { get; set; } = CurrentDefaultsVersion;

    /// <summary>
    /// 按稳定 id 把**默认池里有、这份池子里没有**的项补进来（名称 / 图片 / id 都取默认值），
    /// 并把 <see cref="DefaultsVersion"/> 记成 <see cref="CurrentDefaultsVersion"/>；返回补了几项。
    ///
    /// <para>**只补不改**：已有的项（哪怕被用户改过名 / 换过图 / 调过顺序）原样保留；
    /// 用户自己建的同名项也算"已经有"，不会被覆盖。名字冲突 / 空名等校验失败时**跳过**，不抛异常。</para>
    /// </summary>
    public int MergeMissingDefaults()
    {
        int added = MergeDefaultNames(Survivors, DefaultSurvivorNames, "sur:", GamePoolKind.Survivor);
        added += MergeDefaultNames(Hunters, DefaultHunterNames, "hun:", GamePoolKind.Hunter);
        added += MergeDefaultMaps();

        DefaultsVersion = CurrentDefaultsVersion;
        return added;
    }

    /// <summary>按 <c>sur:名字</c> / <c>hun:名字</c> 补一个池子里缺的默认角色（返回补了几项）。</summary>
    private static int MergeDefaultNames(GamePool pool, string[] names, string prefix, GamePoolKind kind)
    {
        int added = 0;
        foreach (var name in names)
        {
            string id = prefix + name;
            if (pool.FindById(id) != null) continue;      // 已经有这一项（改过名也算）
            if (pool.ContainsName(name)) continue;        // 用户自己建了同名项 → 不动它
            string? icon = PoolImageCatalog.For(kind, name);
            string? full = PoolImageCatalog.ForFull(kind, name);
            if (pool.Add(name, icon, full, id, out _) != null) added++;
        }

        return added;
    }

    /// <summary>按 <c>map:枚举名</c> 补缺的默认地图（返回补了几项；地图本轮没变，方法留着给下次扩池用）。</summary>
    private int MergeDefaultMaps()
    {
        int added = 0;
        foreach (var (id, name) in DefaultMaps)
        {
            string stableId = "map:" + id;
            if (Maps.FindById(stableId) != null) continue;
            if (Maps.ContainsName(name)) continue;
            if (Maps.Add(name, PoolImageCatalog.For(GamePoolKind.Map, name), stableId, out _) != null) added++;
        }

        return added;
    }

    // ---------------------------------------------------------------- 校验 / 摘要 / 拷贝

    /// <summary>三个池子的问题汇总（空列表 = 没问题）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        foreach (var pool in All) errors.AddRange(pool.Validate());
        return errors;
    }

    /// <summary>三个池子都空（<c>pools.json</c> 里没有池子数据时会出现）→ 上层可以决定要不要补默认值。</summary>
    [JsonIgnore]
    public bool IsEmpty => Survivors.Count == 0 && Hunters.Count == 0 && Maps.Count == 0;

    /// <summary>全部缺图的条目（界面状态栏提示"有 N 张图缺失，已用占位"）。</summary>
    public IEnumerable<GamePoolItem> MissingImageItems()
    {
        foreach (var pool in All)
            foreach (var item in pool.MissingImageItems)
                yield return item;
    }

    /// <summary>一句话摘要："求生角色 53 条（缺图 0） · 监管角色 36 条（缺图 0） · 地图 9 条（缺图 0）"。</summary>
    public string Describe() => string.Join(" · ", All.Select(p => p.Describe()));

    /// <summary>拷贝一份内容（新建实例，条目也深拷）。</summary>
    public GamePools Clone()
    {
        var copy = new GamePools();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>把另一个池子集的内容拷进本对象（保持三个 <see cref="GamePool"/> 实例不变，便于界面绑定）。</summary>
    public void CopyFrom(GamePools other)
    {
        if (other == null) return;
        Survivors.CopyFrom(other.Survivors);
        Hunters.CopyFrom(other.Hunters);
        Maps.CopyFrom(other.Maps);
        DefaultsVersion = other.DefaultsVersion;

        // 全局禁用名额属于池子这份内容数据，也要一起搬（否则从 pools.json 读进来的覆盖值会丢）。
        _globalBanSurvivorOverride = other._globalBanSurvivorOverride;
        _globalBanHunterOverride = other._globalBanHunterOverride;
        Raise(nameof(GlobalBanSurvivorsOverride));
        Raise(nameof(GlobalBanHuntersOverride));
        Raise(nameof(HasGlobalBanOverride));

        Raise(nameof(All));
    }
}

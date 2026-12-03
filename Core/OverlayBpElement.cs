using System.Text.Json;
using System.Windows;

namespace EsportsDirector.Core;

/// <summary>
/// **BpPanel 内部可独立配置的元素**（1.0.43，用户要求：每个功能组件内的数字 / ID / 图片都能单独调位置和大小）。
///
/// <para>元素清单与用户给的验收表一一对应：文字 / 数字 10 个、选手 ID 5 个、ID 底条 2 个（求生 / 监管，1.0.75）、
/// 图片 11 个、全局禁用整组 2 个、比分带背景 1 个（1.0.75：共 31 个）。`pickingBorder` 不入配置（它跟随对应槽位）。</para>
///
/// <para><b>默认值 = 1.0.42 的硬编码常量</b>：<see cref="BpElement.CreateDefault"/> 里的矩形 / 字号
/// 与 <c>OverlayBpLayout</c> 完全一致（自检逐项断言误差 0）；旧工程没有 <c>bpElements</c>
/// 时也走这里，所以渲染结果不变。本轮 A 段（地图名移到两个总小分之间、GAME 标签字号 18 → 22）
/// 只改默认值，不改变"可配置"这件事本身。</para>
/// </summary>
public enum BpElementKind
{
    MapName,
    TotalScoreLeft,
    TotalScoreRight,
    PhaseText,
    TeamNameLeft,
    TeamNameRight,
    CurrentBoScoreLeft,
    CurrentBoScoreRight,
    PastBoRecordLeft,
    PastBoRecordRight,

    SurvivorId0,
    SurvivorId1,
    SurvivorId2,
    SurvivorId3,
    HunterId,

    // 1.0.75：整条 ID 底条（一张图铺满整条 ID 区域，不再按 ID 元素各铺一遍）。
    //   矩形从立绘底边 1035 一直到画布底 1080，把立绘与 ID 之间那条深色缝也一起盖住（用户 m03266）。
    SurvivorIdBand,
    HunterIdBand,

    SurvivorPick0,
    SurvivorPick1,
    SurvivorPick2,
    SurvivorPick3,
    HunterPick,

    SurvivorBan0,
    SurvivorBan1,
    SurvivorBan2,
    SurvivorBan3,
    HunterBan0,
    HunterBan1,

    GlobalBanSur,
    GlobalBanHun,

    ScoreBandBackground,
}

/// <summary>BpPanel 元素的界面名 / JSON 名 / 分类（只用于显示与持久化，不参与渲染语义）。</summary>
public static class BpElementLabels
{
    /// <summary>界面显示名（中文；列表行与底部提示共用）。</summary>
    public static string DisplayName(this BpElementKind kind) => kind switch
    {
        BpElementKind.MapName => "地图名",
        BpElementKind.TotalScoreLeft => "左侧总小分",
        BpElementKind.TotalScoreRight => "右侧总小分",
        BpElementKind.PhaseText => "阶段文字",
        BpElementKind.TeamNameLeft => "左侧队名",
        BpElementKind.TeamNameRight => "右侧队名",
        BpElementKind.CurrentBoScoreLeft => "左侧当前BO小分",
        BpElementKind.CurrentBoScoreRight => "右侧当前BO小分",
        BpElementKind.PastBoRecordLeft => "左侧胜负记录",
        BpElementKind.PastBoRecordRight => "右侧胜负记录",
        BpElementKind.SurvivorId0 => "求生ID1",
        BpElementKind.SurvivorId1 => "求生ID2",
        BpElementKind.SurvivorId2 => "求生ID3",
        BpElementKind.SurvivorId3 => "求生ID4",
        BpElementKind.HunterId => "监管ID",
        BpElementKind.SurvivorIdBand => "求生ID底条",
        BpElementKind.HunterIdBand => "监管ID底条",
        BpElementKind.SurvivorPick0 => "求生立绘1",
        BpElementKind.SurvivorPick1 => "求生立绘2",
        BpElementKind.SurvivorPick2 => "求生立绘3",
        BpElementKind.SurvivorPick3 => "求生立绘4",
        BpElementKind.HunterPick => "监管立绘",
        BpElementKind.SurvivorBan0 => "求生禁用1",
        BpElementKind.SurvivorBan1 => "求生禁用2",
        BpElementKind.SurvivorBan2 => "求生禁用3",
        BpElementKind.SurvivorBan3 => "求生禁用4",
        BpElementKind.HunterBan0 => "监管禁用1",
        BpElementKind.HunterBan1 => "监管禁用2",
        BpElementKind.GlobalBanSur => "求生全局禁用",
        BpElementKind.GlobalBanHun => "监管全局禁用",
        BpElementKind.ScoreBandBackground => "比分带背景",
        _ => kind.ToString(),
    };

    /// <summary>工程 JSON 里的 camelCase 键名（读入时大小写不敏感，也接受枚举原名）。</summary>
    public static string JsonName(this BpElementKind kind)
        => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    /// <summary>全部元素（枚举顺序 = 左侧列表顺序；渲染 / 命中有独立的顺序表）。</summary>
    public static IReadOnlyList<BpElementKind> All { get; } = Enum.GetValues<BpElementKind>();

    /// <summary>文字 / 数字类：可以配字号。</summary>
    public static bool IsText(this BpElementKind kind) => kind is
        BpElementKind.MapName or BpElementKind.TotalScoreLeft or BpElementKind.TotalScoreRight
        or BpElementKind.PhaseText or BpElementKind.TeamNameLeft or BpElementKind.TeamNameRight
        or BpElementKind.CurrentBoScoreLeft or BpElementKind.CurrentBoScoreRight
        or BpElementKind.PastBoRecordLeft or BpElementKind.PastBoRecordRight
        or BpElementKind.SurvivorId0 or BpElementKind.SurvivorId1 or BpElementKind.SurvivorId2
        or BpElementKind.SurvivorId3 or BpElementKind.HunterId;

    /// <summary>图片类（立绘 / ban 角色图）。</summary>
    public static bool IsImage(this BpElementKind kind) => kind is
        BpElementKind.SurvivorPick0 or BpElementKind.SurvivorPick1
        or BpElementKind.SurvivorPick2 or BpElementKind.SurvivorPick3 or BpElementKind.HunterPick
        or BpElementKind.SurvivorBan0 or BpElementKind.SurvivorBan1
        or BpElementKind.SurvivorBan2 or BpElementKind.SurvivorBan3
        or BpElementKind.HunterBan0 or BpElementKind.HunterBan1;

    /// <summary>整组元素（本轮不逐格解耦，组内仍按原规则排格子）。</summary>
    public static bool IsGroup(this BpElementKind kind) => kind is
        BpElementKind.GlobalBanSur or BpElementKind.GlobalBanHun;

    /// <summary>按 JSON 键 / 枚举名解析（大小写不敏感）；未知返回 false。</summary>
    public static bool TryParse(string? text, out BpElementKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string trimmed = text.Trim();
        foreach (var candidate in All)
        {
            if (candidate.JsonName().Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || candidate.ToString().Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 一个 BpPanel 元素的配置：画布坐标下的矩形 + 字号（0 = 用默认）+ 显隐。
/// <para>矩形是**设计稿坐标**（1920×1080），渲染时经 <c>OverlayCanvasMapper</c> 等比映射，
/// 所以整层被拖动 / 缩放后元素之间的相对关系不变。</para>
/// <para>W / H 至少 1；X / Y 允许为负（超出画布被裁掉）。字号 0 = 默认（各元素默认值见
/// <see cref="BpElement.CreateDefault"/>），非 0 时夹在 1–300。</para>
/// </summary>
public sealed class BpElement : ObservableObject, IOverlayElement
{
    private Rect _rect;
    private double _fontSize;
    private bool _visible;
    private string _backgroundColor = string.Empty;
    private string _backgroundImagePath = string.Empty;
    private OverlayBackgroundStretch _backgroundStretch = OverlayBackground.DefaultStretch;
    private string _textColor = string.Empty;

    public BpElement(BpElementKind kind, Rect rect, double fontSize = 0, bool visible = true)
    {
        Kind = kind;
        _rect = NormalizeRect(rect);
        _fontSize = NormalizeFontSize(fontSize);
        _visible = visible;
    }

    public BpElementKind Kind { get; }

    /// <summary>画布坐标下的矩形（设计稿 1920×1080）。写非法值会被收敛成 W/H ≥ 1 的有限矩形。</summary>
    public Rect Rect
    {
        get => _rect;
        set => Set(ref _rect, NormalizeRect(value));
    }

    /// <summary>字号（设计稿像素）。<c>0</c> = 用该元素的默认字号；文字类之外没有意义。</summary>
    public double FontSize
    {
        get => _fontSize;
        set => Set(ref _fontSize, NormalizeFontSize(value));
    }

    public bool Visible
    {
        get => _visible;
        set => Set(ref _visible, value);
    }

    /// <summary>背景颜色（空 = 无颜色背景）。用户 1.0.69 P2：每个元素都能单独加背景。</summary>
    public string BackgroundColor
    {
        get => _backgroundColor;
        set => Set(ref _backgroundColor, OverlayBackground.NormalizeColor(value) ?? string.Empty);
    }

    /// <summary>背景图片（相对数据目录 / 绝对路径容错；空 = 无图片背景）。</summary>
    public string BackgroundImagePath
    {
        get => _backgroundImagePath;
        set => Set(ref _backgroundImagePath, OverlayBackground.NormalizeImagePath(value) ?? string.Empty);
    }

    /// <summary>背景图片拉伸方式（默认 <see cref="OverlayBackgroundStretch.Fill"/>）。</summary>
    public OverlayBackgroundStretch BackgroundStretch
    {
        get => _backgroundStretch;
        set => Set(ref _backgroundStretch, Enum.IsDefined(value) ? value : OverlayBackground.DefaultStretch);
    }

    /// <summary>文字颜色（空 = 用渲染器的默认色；1.0.75 P3 用户自定义）。</summary>
    public string TextColor
    {
        get => _textColor;
        set => Set(ref _textColor, OverlayBackground.NormalizeColor(value) ?? string.Empty);
    }

    /// <summary>这个字号是不是"跟随默认"。</summary>
    public bool UsesDefaultFontSize => _fontSize <= 0;

    /// <summary>工程 JSON 元素键（背景探针 / 编辑器按它找回元素）。</summary>
    public string ElementKey => Kind.JsonName();

    /// <summary>界面中文名。</summary>
    public string DisplayName => Kind.DisplayName();

    public BpElement Clone() => new(Kind, _rect, _fontSize, _visible)
    {
        _backgroundColor = _backgroundColor,
        _backgroundImagePath = _backgroundImagePath,
        _backgroundStretch = _backgroundStretch,
        _textColor = _textColor,
    };

    public override string ToString()
        => $"{Kind.DisplayName()} {_rect.X:0.##},{_rect.Y:0.##} {_rect.Width:0.##}×{_rect.Height:0.##}" +
           (_fontSize > 0 ? $" @{_fontSize:0.#}" : string.Empty) +
           (_visible ? string.Empty : "（隐藏）") +
           (string.IsNullOrEmpty(_backgroundColor) && string.IsNullOrEmpty(_backgroundImagePath)
               ? string.Empty
               : $" +背景({_backgroundColor}/{OverlayBackground.FileName(_backgroundImagePath)}/{_backgroundStretch.DisplayName()})");

    private static Rect NormalizeRect(Rect rect)
    {
        double x = double.IsFinite(rect.X) ? rect.X : 0;
        double y = double.IsFinite(rect.Y) ? rect.Y : 0;
        double w = double.IsFinite(rect.Width) ? Math.Max(1, rect.Width) : 1;
        double h = double.IsFinite(rect.Height) ? Math.Max(1, rect.Height) : 1;
        return new Rect(x, y, w, h);
    }

    private static double NormalizeFontSize(double value)
        => double.IsFinite(value) && value > 0 ? Math.Clamp(value, 1, 300) : 0;

    /// <summary>
    /// 一个元素的**默认配置**（= 1.0.42 的硬编码常量）。A 段改了两处默认值：
    /// 地图名移进两个总小分之间（y 与总小分行相同、字号 30）；GAME 标签字号在
    /// <c>OverlayBpLayout.GameLabelFont</c> 里从 18 调到 22（标签框不属于元素配置）。
    /// </summary>
    public static BpElement CreateDefault(BpElementKind kind) => new(kind, DefaultRect(kind), DefaultFont(kind));

    /// <summary>默认矩形（设计稿坐标）。</summary>
    public static Rect DefaultRect(BpElementKind kind) => kind switch
    {
        BpElementKind.MapName => new Rect(827, 835, 240, 56),
        BpElementKind.TotalScoreLeft => new Rect(745, 835, 80, 56),
        BpElementKind.TotalScoreRight => new Rect(1069, 835, 80, 56),
        BpElementKind.PhaseText => new Rect(752, 885, 390, 32),
        BpElementKind.TeamNameLeft => new Rect(752, 927, 180, 36),
        BpElementKind.TeamNameRight => new Rect(962, 927, 180, 36),
        BpElementKind.CurrentBoScoreLeft => new Rect(752, 968, 180, 64),
        BpElementKind.CurrentBoScoreRight => new Rect(962, 968, 180, 64),
        BpElementKind.PastBoRecordLeft => new Rect(752, 1020, 180, 24),
        BpElementKind.PastBoRecordRight => new Rect(962, 1020, 180, 24),

        BpElementKind.SurvivorId0 => new Rect(0, 1049, 186, 32),
        BpElementKind.SurvivorId1 => new Rect(186, 1049, 186, 32),
        BpElementKind.SurvivorId2 => new Rect(372, 1049, 186, 32),
        BpElementKind.SurvivorId3 => new Rect(558, 1049, 186, 32),
        BpElementKind.HunterId => new Rect(1150, 1049, 770, 32),

        // 1.0.75：整条 ID 底条 = 立绘底边到画布底的整段（0/1150 起，y 1035、高 45）。
        // 背景图铺在这里就是"一张图横贯整条 ID 区域"（含立绘下方那条缝，不再露黑）。
        BpElementKind.SurvivorIdBand => new Rect(0, 1035, 744, 45),
        BpElementKind.HunterIdBand => new Rect(1150, 1035, 770, 45),

        // 求生 4 格保持原尺寸，四格相邻占满 0–744。
        BpElementKind.SurvivorPick0 => new Rect(0, 815, 186, 220),
        BpElementKind.SurvivorPick1 => new Rect(186, 815, 186, 220),
        BpElementKind.SurvivorPick2 => new Rect(372, 815, 186, 220),
        BpElementKind.SurvivorPick3 => new Rect(558, 815, 186, 220),
        BpElementKind.HunterPick => new Rect(1150, 815, 770, 220),

        // 2.2.7（用户要求"本局 ban 位左右内容对调，含槽位数"）：
        // **右侧 4 格 = 被 ban 的求生角色**（整组右对齐到 1906），**左侧 2 格 = 被 ban 的监管角色**。
        BpElementKind.SurvivorBan0 => new Rect(1600, 740, 72, 72),
        BpElementKind.SurvivorBan1 => new Rect(1678, 740, 72, 72),
        BpElementKind.SurvivorBan2 => new Rect(1756, 740, 72, 72),
        BpElementKind.SurvivorBan3 => new Rect(1834, 740, 72, 72),
        BpElementKind.HunterBan0 => new Rect(14, 740, 72, 72),
        BpElementKind.HunterBan1 => new Rect(92, 740, 72, 72),

        // 整组矩形 = 标签带顶边 .. 第 4 行格子底边；GAME 框/文字 95%，四行 pitch 97。
        BpElementKind.GlobalBanSur => new Rect(14, 35.2, 298.3, 384.1),
        BpElementKind.GlobalBanHun => new Rect(1829.7, 35.2, 70.3, 384.1),

        BpElementKind.ScoreBandBackground => new Rect(744, 815, 406, 265),   // 1.0.60：底边贴到画布 1080
        _ => new Rect(0, 0, 1, 1),
    };

    /// <summary>默认字号（0 = 跟随该元素的默认值；队名 0 = 自动 / 28–48）。</summary>
    public static double DefaultFont(BpElementKind kind) => kind switch
    {
        BpElementKind.MapName => 30,
        BpElementKind.TotalScoreLeft or BpElementKind.TotalScoreRight => 56,
        BpElementKind.PhaseText => 24,
        BpElementKind.CurrentBoScoreLeft or BpElementKind.CurrentBoScoreRight => 52,
        BpElementKind.PastBoRecordLeft or BpElementKind.PastBoRecordRight => 20,
        BpElementKind.SurvivorId0 or BpElementKind.SurvivorId1 or BpElementKind.SurvivorId2
            or BpElementKind.SurvivorId3 or BpElementKind.HunterId => 30,
        _ => 0,
    };

    /// <summary>全部元素的默认配置（字典顺序 = 枚举顺序）。</summary>
    public static Dictionary<BpElementKind, BpElement> CreateDefaults()
    {
        var map = new Dictionary<BpElementKind, BpElement>(BpElementLabels.All.Count);
        foreach (var kind in BpElementLabels.All) map[kind] = CreateDefault(kind);
        return map;
    }
}

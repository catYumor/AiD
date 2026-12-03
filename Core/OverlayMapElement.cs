using System.Text.Json;
using System.Windows;
using EsportsDirector.Output;

namespace EsportsDirector.Core;

/// <summary>
/// **MapPanel 内部可独立配置的元素**（1.0.69 P2，用户要求：把地图 BP 组件解耦，像角色 BP 一样逐个元素调位置 / 大小 / 字号 / 显隐）。
///
/// <para>元素清单（10 个）：<b>9 张地图卡</b>（<see cref="MapCard0"/>..<see cref="MapCard8"/>，顺序固定 =
/// <see cref="OverlayMapV2Layout.MapNames"/>）+ 左侧<b>竖排「第X场」</b>（<see cref="BoLabel"/>）。
/// 1.0.72（用户要求）：删掉「第X局」（RoundLabel），只保留「第X场」；字号照旧逐元素可调。
/// 卡片内部的缩略图 / 地图名带 / 地图名 / 阵营文字 /
/// 阵营图标 / 中央锁 / 呼吸框全部按卡片 Rect 的**相对比例**重算，所以拖动 / 缩放一张卡时内部元素跟着走。</para>
///
/// <para><b>默认值 = 1.0.69 的布局</b>：9 张卡的默认 Rect 直接取 <see cref="OverlayMapV2Layout.Card"/>；
/// 竖排标签取左侧实测位置（「第X场」<c>(2,14,58,110)</c>）。旧工程没有 <c>mapElements</c> 时走这里，
/// 所以渲染结果不变；旧工程里残留的 <c>roundLabel</c> 项在读取时被当作未知元素忽略。</para>
/// </summary>
public enum OverlayMapElementKind
{
    MapCard0,
    MapCard1,
    MapCard2,
    MapCard3,
    MapCard4,
    MapCard5,
    MapCard6,
    MapCard7,
    MapCard8,

    BoLabel,
}

/// <summary>MapPanel 元素的界面名 / JSON 名（只用于显示与持久化，不参与渲染语义）。</summary>
public static class OverlayMapElementLabels
{
    /// <summary>界面显示名（中文；卡片带地图名，便于在列表里对号）。</summary>
    public static string DisplayName(this OverlayMapElementKind kind)
    {
        if (kind is >= OverlayMapElementKind.MapCard0 and <= OverlayMapElementKind.MapCard8)
        {
            int index = (int)kind - (int)OverlayMapElementKind.MapCard0;
            string mapName = index < OverlayMapV2Layout.MapNames.Count
                ? OverlayMapV2Layout.MapNames[index]
                : string.Empty;
            return mapName.Length == 0 ? $"地图卡{index + 1}" : $"地图卡{index + 1}（{mapName}）";
        }

        return kind switch
        {
            OverlayMapElementKind.BoLabel => "第X场（竖排）",
            _ => kind.ToString(),
        };
    }

    /// <summary>工程 JSON 里的 camelCase 键名（读入时大小写不敏感，也接受枚举原名）。</summary>
    public static string JsonName(this OverlayMapElementKind kind)
        => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    /// <summary>全部元素（枚举顺序 = 左侧列表顺序）。</summary>
    public static IReadOnlyList<OverlayMapElementKind> All { get; } = Enum.GetValues<OverlayMapElementKind>();

    /// <summary>9 张地图卡（顺序固定 = <see cref="OverlayMapV2Layout.MapNames"/>）。</summary>
    public static IReadOnlyList<OverlayMapElementKind> Cards { get; } = new[]
    {
        OverlayMapElementKind.MapCard0, OverlayMapElementKind.MapCard1, OverlayMapElementKind.MapCard2,
        OverlayMapElementKind.MapCard3, OverlayMapElementKind.MapCard4, OverlayMapElementKind.MapCard5,
        OverlayMapElementKind.MapCard6, OverlayMapElementKind.MapCard7, OverlayMapElementKind.MapCard8,
    };

    /// <summary>是不是 9 张地图卡之一。</summary>
    public static bool IsCard(this OverlayMapElementKind kind)
        => kind is >= OverlayMapElementKind.MapCard0 and <= OverlayMapElementKind.MapCard8;

    /// <summary>第 <paramref name="index"/>（0 起）张卡的元素种类。</summary>
    public static OverlayMapElementKind CardKind(int index)
        => index is >= 0 and < OverlayMapV2Layout.CardCount
            ? (OverlayMapElementKind)((int)OverlayMapElementKind.MapCard0 + index)
            : OverlayMapElementKind.MapCard0;

    /// <summary>卡号（0–8）；不是卡片返回 -1。</summary>
    public static int CardIndex(this OverlayMapElementKind kind)
        => kind.IsCard() ? (int)kind - (int)OverlayMapElementKind.MapCard0 : -1;

    /// <summary>这些元素都能配字号（卡片名字 / 阵营字、两个竖排标签）。</summary>
    public static bool IsText(this OverlayMapElementKind kind) => Enum.IsDefined(kind);

    /// <summary>按 JSON 键 / 枚举名解析（大小写不敏感）；未知返回 false。</summary>
    public static bool TryParse(string? text, out OverlayMapElementKind kind)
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
/// 一个 MapPanel 元素的配置：画布坐标下的矩形 + 字号（0 = 用默认）+ 显隐 + 背景（颜色 / 图片 / 拉伸）。
///
/// <para>矩形是**设计稿坐标**（1920×220，与 <see cref="OverlayMapV2Layout"/> 同一坐标系），渲染时经
/// <c>OverlayCanvasMapper</c> 等比映射；卡片的内部元素按它相对默认卡片矩形的比例重算。</para>
///
/// <para>W / H 至少 1；X / Y 允许为负（超出画布被裁掉）。字号 0 = 默认（卡片名字 19、竖排标签 20），
/// 非 0 时夹在 1–300。背景字段与 <see cref="BpElement"/> 完全同语义，见 <see cref="OverlayBackground"/>。</para>
/// </summary>
public sealed class OverlayMapElement : ObservableObject, IOverlayElement
{
    private Rect _rect;
    private double _fontSize;
    private bool _visible;
    private string _backgroundColor = string.Empty;
    private string _backgroundImagePath = string.Empty;
    private OverlayBackgroundStretch _backgroundStretch = OverlayBackground.DefaultStretch;
    private string _textColor = string.Empty;

    public OverlayMapElement(OverlayMapElementKind kind, Rect rect, double fontSize = 0, bool visible = true)
    {
        Kind = kind;
        _rect = NormalizeRect(rect);
        _fontSize = NormalizeFontSize(fontSize);
        _visible = visible;
    }

    public OverlayMapElementKind Kind { get; }

    /// <summary>画布坐标下的矩形（设计稿 1920×220）。写非法值会被收敛成 W/H ≥ 1 的有限矩形。</summary>
    public Rect Rect
    {
        get => _rect;
        set => Set(ref _rect, NormalizeRect(value));
    }

    /// <summary>字号（设计稿像素）。<c>0</c> = 用该元素的默认字号（卡片名字 19 / 竖排标签 20）。</summary>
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

    /// <summary>背景颜色（空 = 无颜色背景）。</summary>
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

    public OverlayMapElement Clone() => new(Kind, _rect, _fontSize, _visible)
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

    /// <summary>一个元素的**默认配置**（= 1.0.69 的地图 BP 布局）。</summary>
    public static OverlayMapElement CreateDefault(OverlayMapElementKind kind)
        => new(kind, DefaultRect(kind), DefaultFont(kind));

    /// <summary>默认矩形（设计稿坐标，1920×220）。</summary>
    public static Rect DefaultRect(OverlayMapElementKind kind)
    {
        if (kind.IsCard()) return OverlayMapV2Layout.Card(kind.CardIndex());

        return kind switch
        {
            OverlayMapElementKind.BoLabel => OverlayMapV2Layout.BoLabelRect,
            _ => new Rect(0, 0, 1, 1),
        };
    }

    /// <summary>默认字号：卡片地图名 19（1.0.69 的硬编码值）、竖排标签 20。</summary>
    public static double DefaultFont(OverlayMapElementKind kind)
        => kind.IsCard() ? OverlayMapV2Layout.CardNameFontSize : OverlayMapV2Layout.MapLabelFontSize;

    /// <summary>全部元素的默认配置（字典顺序 = 枚举顺序）。</summary>
    public static Dictionary<OverlayMapElementKind, OverlayMapElement> CreateDefaults()
    {
        var map = new Dictionary<OverlayMapElementKind, OverlayMapElement>(OverlayMapElementLabels.All.Count);
        foreach (var kind in OverlayMapElementLabels.All) map[kind] = CreateDefault(kind);
        return map;
    }
}

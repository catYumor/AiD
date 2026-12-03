using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Core;

/// <summary>
/// **元素背景图的拉伸方式**（1.0.69 P2，用户要求「背景也要可以编辑拉伸」）。
/// <para><see cref="Fill"/> = 非等比拉伸填满；<see cref="Uniform"/> = 等比完整放进元素矩形（留空透出下层）；
/// <see cref="UniformToFill"/> = 等比铺满元素矩形（超出部分裁掉）；<see cref="None"/> = 原始尺寸居中。</para>
/// <para>默认 <see cref="Fill"/>：**与 1.0.69 的图层背景图（<c>Stretch=Fill</c>）一致**；旧工程没有背景字段时
/// 也走这个默认值，但因为没有颜色 / 图片，渲染器根本不会画背景 —— 所以默认渲染逐字节不变。</para>
/// </summary>
public enum OverlayBackgroundStretch
{
    Fill,
    Uniform,
    UniformToFill,
    None,
}

/// <summary>背景拉伸方式的界面名 / JSON 名（只用于显示与持久化，不参与渲染语义）。</summary>
public static class OverlayBackgroundLabels
{
    /// <summary>界面下拉框里的文字（用户要求直接显示 Fill / Uniform / UniformToFill / None）。</summary>
    public static string DisplayName(this OverlayBackgroundStretch stretch) => stretch switch
    {
        OverlayBackgroundStretch.Fill => "Fill",
        OverlayBackgroundStretch.Uniform => "Uniform",
        OverlayBackgroundStretch.UniformToFill => "UniformToFill",
        OverlayBackgroundStretch.None => "None",
        _ => stretch.ToString(),
    };

    /// <summary>工程 JSON 里的 camelCase 名（<c>fill</c> / <c>uniform</c> / <c>uniformToFill</c> / <c>none</c>）。</summary>
    public static string JsonName(this OverlayBackgroundStretch stretch)
        => JsonNamingPolicy.CamelCase.ConvertName(stretch.ToString());

    /// <summary>全部取值（下拉框顺序 = 枚举顺序 = Fill / Uniform / UniformToFill / None）。</summary>
    public static IReadOnlyList<OverlayBackgroundStretch> All { get; } =
        Enum.GetValues<OverlayBackgroundStretch>();

    /// <summary>按 JSON 键 / 枚举名解析（大小写不敏感）；未知返回 false（调用方回落 <see cref="OverlayBackgroundStretch.Fill"/>）。</summary>
    public static bool TryParse(string? text, out OverlayBackgroundStretch stretch)
    {
        stretch = OverlayBackgroundStretch.Fill;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string trimmed = text.Trim();
        foreach (var candidate in All)
        {
            if (candidate.JsonName().Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || candidate.ToString().Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                stretch = candidate;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// **元素背景配置的公共接口**（<see cref="BpElement"/> 与 <see cref="OverlayMapElement"/> 都实现）。
/// 只为了让渲染器 / 编辑器用同一套代码画背景、建控件，不改变两个元素类各自的语义。
/// </summary>
public interface IOverlayElement
{
    /// <summary>元素矩形（设计稿坐标；渲染时经 <c>OverlayCanvasMapper</c> 映射）。</summary>
    Rect Rect { get; set; }

    /// <summary>字号（设计稿像素；0 = 跟随默认）。</summary>
    double FontSize { get; set; }

    bool Visible { get; set; }

    /// <summary>字号是不是"跟随默认"（元素默认值）。</summary>
    bool UsesDefaultFontSize { get; }

    /// <summary>背景颜色（空 = 不加颜色背景）。</summary>
    string BackgroundColor { get; set; }

    /// <summary>背景图片（相对数据目录，绝对路径容错；空 = 不加图片背景）。</summary>
    string BackgroundImagePath { get; set; }

    /// <summary>背景图片的拉伸方式。</summary>
    OverlayBackgroundStretch BackgroundStretch { get; set; }

    /// <summary>
    /// 文字颜色（1.0.75 P3：用户要求「字体颜色也可以自定义」；空 = 用该元素的默认色）。
    /// 只对会画文字的元素有意义：BP 的选手 ID / 各种文字、地图卡的阵营字样、左侧「第X场」标签。
    /// </summary>
    string TextColor { get; set; }

    /// <summary>工程 JSON 里的元素键（背景探针 / 编辑器按它找回元素）。</summary>
    string ElementKey { get; }

    /// <summary>界面中文名。</summary>
    string DisplayName { get; }
}

/// <summary>
/// **按组件加背景**（1.0.69 P2）的公共规则：颜色 / 图片路径 / 拉伸方式。
///
/// <para>用户要求：角色 BP（BpPanel）的 31 个元素、地图 BP（MapPanel）的元素都要能
/// 「按组件加背景」；背景矩形 = 元素自己的 <c>Rect</c>（元素本身可拖动 / 缩放 → 背景跟随），
/// 图片还要能选拉伸方式。</para>
///
/// <para><b>兼容</b>：颜色空 + 图片空 = 不加背景（默认）；渲染器对空背景**一个 WPF 子元素都不加**，
/// 所以默认输出与 1.0.69 逐字节一致。坏值（非法颜色 / 非法路径 / 未知拉伸名）在读工程时只回落该项。</para>
/// </summary>
public static class OverlayBackground
{
    /// <summary>默认拉伸方式（= 图层背景图的 Fill）。</summary>
    public const OverlayBackgroundStretch DefaultStretch = OverlayBackgroundStretch.Fill;

    /// <summary>
    /// 校验并规范化颜色字符串；空 / 非法返回 <c>null</c>。
    /// <para>接受 WPF 的颜色写法（<c>#AARRGGBB</c> / <c>#RRGGBB</c> / 颜色名），但界面提示用户填十六进制。</para>
    /// </summary>
    public static string? NormalizeColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return TryParseColor(text, out _) ? text.Trim() : null;
    }

    /// <summary>颜色字符串能不能被 WPF 解析（用于读工程时区分"没填"与"写坏了"）。</summary>
    public static bool TryParseColor(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            if (ColorConverter.ConvertFromString(text.Trim()) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch
        {
            // 非法颜色：渲染器 / 读工程处按"无背景"处理，绝不抛到渲染线程。
        }

        return false;
    }

    /// <summary>
    /// 规范化背景图片路径：空 / 非法返回 <c>null</c>。
    /// <list type="bullet">
    ///   <item>相对路径：统一用反斜杠（工程里存 <c>overlay\images\…</c>），拒绝 <c>.</c> / <c>..</c> 段；</item>
    ///   <item>绝对路径：**容错保留**（用户手改工程 / 从其它数据目录搬来的工程），渲染时按绝对路径解码。</item>
    /// </list>
    /// </summary>
    public static string? NormalizeImagePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim();

        if (Path.IsPathRooted(trimmed))
        {
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return null;
            }
        }

        string normalized = trimmed.Replace('/', '\\');
        string[] parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        if (parts.Any(part => part is "." or "..")) return null;
        return string.Join('\\', parts);
    }

    /// <summary>解码元素背景图；空 / 缺失 / 解码失败返回 <c>null</c>（渲染器只跳过背景，不画"缺图"）。</summary>
    public static BitmapImage? LoadImage(string? storedPath) => OverlayImages.LoadElementBackground(storedPath);

    /// <summary>路径里的文件名（界面显示 / 日志用；空路径返回空串）。</summary>
    public static string FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string normalized = path.Trim().Replace('/', '\\');
        int index = normalized.LastIndexOf('\\');
        return index >= 0 ? normalized[(index + 1)..] : normalized;
    }
}

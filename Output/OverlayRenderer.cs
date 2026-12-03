using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;
using EsportsDirector.UI;

namespace EsportsDirector.Output;

/// <summary>
/// overlay 的字体（1.0.80 起 = **阿里巴巴普惠体 3.0 / 105 Heavy**，用户指定；早期 1.0.34~1.0.79 是汉仪第五人格体）：
/// <list type="number">
///   <item>字体文件作为 <c>EmbeddedResource</c> 编进 exe；</item>
///   <item>启动时若 <c>&lt;数据目录&gt;\overlay\fonts\阿里巴巴普惠体.ttf</c> 不存在，就从嵌入资源**解出来**；</item>
///   <item>加载那个文件（<see cref="GlyphTypeface"/> 读字体名 → <c>FontFamily(new Uri(file), "./#名字")</c>）；</item>
///   <item>任何一步失败 → 回退 <c>Microsoft YaHei UI</c> 并写一条日志（绝不抛异常）。</item>
/// </list>
/// </summary>
public static class OverlayFonts
{
    /// <summary>数据目录里解出来的字体文件名（用户要求：<c>&lt;数据目录&gt;\overlay\fonts\阿里巴巴普惠体.ttf</c>）。</summary>
    public const string PrimaryFileName = "阿里巴巴普惠体.ttf";

    /// <summary>嵌入资源的逻辑名（csproj 里写死的 ASCII 名字）。</summary>
    public const string EmbeddedResourceName = "AiD.Resources.overlay.fonts.AlibabaPuHuiTi-3-105-Heavy.ttf";

    /// <summary>加载失败时的回退链（自检 / 诊断用）。</summary>
    public const string FallbackChain = "Microsoft YaHei UI, Segoe UI";

    private static readonly Lazy<OverlayFontInfo> Lazy = new(Load, isThreadSafe: true);

    /// <summary>渲染用字体（缺字体时是回退链，绝不抛异常）。</summary>
    public static FontFamily Family => Lazy.Value.Family;

    /// <summary>字体来源的可读说明（"文件#字体名" 或回退链）。</summary>
    public static string Source => Lazy.Value.Source;

    /// <summary>从字体文件里读到的 family 名（回退时是 Microsoft YaHei UI）。</summary>
    public static string FamilyName => Lazy.Value.FamilyName;

    /// <summary>真正加载的字体文件（回退 / 没解出文件时为空串）。</summary>
    public static string FontFile => Lazy.Value.FilePath;

    /// <summary>是否用上了嵌入的阿里巴巴普惠体（诊断 / 自检断言用）。</summary>
    public static bool IsEmbeddedFontLoaded => Lazy.Value.Loaded;

    /// <summary>字体版本：用于 overlay 位图缓存 key（换字体的那次改这里即可）。</summary>
    public static int Version => 3;

    /// <summary><c>&lt;数据目录&gt;\overlay\fonts</c>。</summary>
    public static string FontsDirectory => Path.Combine(AppPaths.DataDirectory, "overlay", "fonts");

    /// <summary><c>&lt;数据目录&gt;\overlay\fonts\阿里巴巴普惠体.ttf</c>（解出目标）。</summary>
    public static string PrimaryFontPath => Path.Combine(FontsDirectory, PrimaryFileName);

    /// <summary>
    /// 兜底解出位置：数据目录**不可写**时（只读安装目录 / 低完整性进程 / 权限被改）退到
    /// <c>%TEMP%\AiD\overlay\fonts\阿里巴巴普惠体.ttf</c>，保证字体还能用上（主路径永远是数据目录）。
    /// </summary>
    public static string FallbackFontPath { get; } = Path.Combine(Path.GetTempPath(), "AiD", "overlay", "fonts",
        PrimaryFileName);

    /// <summary>
    /// 确保嵌入字体已经解出来（幂等；渲染前 / 自检里都可以先调一次）。
    /// 先试 <see cref="PrimaryFontPath"/>，失败才退 <see cref="FallbackFontPath"/>。
    /// 返回 true = 其中一处已经有字体文件。
    /// </summary>
    public static bool EnsurePrimaryFontFile()
        => ExtractEmbeddedFont(PrimaryFontPath) || ExtractEmbeddedFont(FallbackFontPath);

    /// <summary>
    /// 把 <c>Resources\overlay\fonts\AlibabaPuHuiTi-3-105-Heavy.ttf</c>（嵌入资源）写到 <paramref name="target"/>。
    /// 先写 <c>.tmp</c> 再原子替换，避免半截文件被当成字体加载。
    /// </summary>
    private static bool ExtractEmbeddedFont(string target)
    {
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length > 0) return true;

            var assembly = typeof(OverlayFonts).Assembly;
            string? resource = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.Equals(EmbeddedResourceName, StringComparison.Ordinal));
            resource ??= assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase));
            if (resource == null)
            {
                OverlayLog.WriteOnce("font:no-embedded",
                    $"overlay 字体：exe 里没有嵌入的 ttf（{EmbeddedResourceName}），回退链 {FallbackChain}");
                return false;
            }

            string directory = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(directory);
            string temp = target + ".tmp";
            using (Stream? stream = assembly.GetManifestResourceStream(resource))
            {
                if (stream == null)
                {
                    OverlayLog.WriteOnce("font:no-stream",
                        $"overlay 字体：嵌入资源 {resource} 打不开，回退链 {FallbackChain}");
                    return false;
                }

                using var file = File.Create(temp);
                stream.CopyTo(file);
            }

            File.Move(temp, target, overwrite: true);
            OverlayLog.WriteOnce("font:extracted",
                $"overlay 字体：已从嵌入资源解出 {target}（{new FileInfo(target).Length / 1024} KB）");
            return true;
        }
        catch (Exception ex)
        {
            OverlayLog.WriteOnce("font:extract-failed",
                $"overlay 字体：解出 {target} 失败（{ex.GetType().Name}：{ex.Message}），回退链 {FallbackChain}");
            return false;
        }
    }

    private static OverlayFontInfo Load()
    {
        string directory = FontsDirectory;
        bool extracted = ExtractEmbeddedFont(PrimaryFontPath);
        if (!extracted)
        {
            // 数据目录不可写（只读安装 / 低完整性进程）：退到 %TEMP%，不让字体悄悄降级。
            extracted = ExtractEmbeddedFont(FallbackFontPath);
            if (extracted)
            {
                OverlayLog.WriteOnce("font:fallback-path",
                    $"overlay 字体：数据目录写不进去，已解到兜底路径 {FallbackFontPath}");
            }
        }

        string[] files;
        try
        {
            files = Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(path => path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                                   || path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                    .Select(Path.GetFullPath)
                    .OrderBy(path => string.Equals(path, Path.GetFullPath(PrimaryFontPath),
                        StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : Array.Empty<string>();
            // 兜底路径解出来的那份也参与加载（优先级低于数据目录里的同名文件）。
            if (extracted && File.Exists(FallbackFontPath)
                && !files.Contains(Path.GetFullPath(FallbackFontPath), StringComparer.OrdinalIgnoreCase))
                files = files.Append(Path.GetFullPath(FallbackFontPath)).ToArray();
        }
        catch (Exception ex)
        {
            OverlayLog.WriteOnce("font:scan",
                $"overlay 字体：扫描 {directory} 失败，使用回退链 {FallbackChain}（{ex.Message}）");
            return new OverlayFontInfo(new FontFamily(FallbackChain), FallbackChain,
                FallbackChain.Split(',')[0].Trim(), string.Empty, false);
        }

        foreach (string file in files)
        {
            try
            {
                var glyph = new GlyphTypeface(new Uri(file, UriKind.Absolute));
                string? familyName = glyph.FamilyNames
                    .OrderBy(pair => pair.Key.Name == "zh-CN" ? 0 : 1)
                    .Select(pair => pair.Value)
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
                if (string.IsNullOrWhiteSpace(familyName))
                    familyName = Path.GetFileNameWithoutExtension(file);

                // 用户指定语法：FontFamily(new Uri(file), "./#字体名")。
                var family = new FontFamily(new Uri(file, UriKind.Absolute), "./#" + familyName);
                bool embedded = string.Equals(file, Path.GetFullPath(PrimaryFontPath),
                    StringComparison.OrdinalIgnoreCase)
                    || string.Equals(file, Path.GetFullPath(FallbackFontPath),
                        StringComparison.OrdinalIgnoreCase);
                OverlayLog.WriteOnce("font:loaded",
                    $"overlay 字体：已加载 {file}（字体名「{familyName}」）");
                return new OverlayFontInfo(family, $"{file}#{familyName}", familyName, file, embedded);
            }
            catch (Exception ex)
            {
                OverlayLog.WriteOnce("font:failed",
                    $"overlay 字体：{file} 加载失败（{ex.GetType().Name}：{ex.Message}），继续找下一个");
            }
        }

        OverlayLog.WriteOnce(extracted ? "font:fallback" : "font:missing",
            $"overlay 字体：{directory} 下没有可用字体，回退 {FallbackChain}（嵌入文件解出={extracted}）");
        return new OverlayFontInfo(new FontFamily(FallbackChain), FallbackChain,
            FallbackChain.Split(',')[0].Trim(), string.Empty, false);
    }

    /// <summary>加载结果（字体 + 来源 + 是否真用上了嵌入字体）。</summary>
    private readonly record struct OverlayFontInfo(
        FontFamily Family, string Source, string FamilyName, string FilePath, bool Loaded);
}

/// <summary>overlay 的两条红线颜色（求生蓝 / 监管红），以及主题色解析。</summary>
public static class OverlayColors
{
    public const string Survivor = "#3D8BB5";
    public const string Hunter = "#C0504D";

    public static Color CampColor(PlayerCamp camp)
        => Parse(camp == PlayerCamp.Sur ? Survivor : Hunter);

    public static Brush CampBrush(PlayerCamp camp)
    {
        var brush = new SolidColorBrush(CampColor(camp));
        brush.Freeze();
        return brush;
    }

    public static Color Parse(string? hex, string fallback = Survivor)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex)
                && ColorConverter.ConvertFromString(hex) is Color parsed)
                return parsed;
        }
        catch
        {
            // 非法主题色：用阵营默认色，不抛给渲染路径。
        }

        try
        {
            return ColorConverter.ConvertFromString(fallback) is Color parsed ? parsed : Colors.White;
        }
        catch
        {
            return Colors.White;
        }
    }

    public static Brush BrushOf(string? hex, string fallback = Survivor)
    {
        var brush = new SolidColorBrush(Parse(hex, fallback));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// 一段画到 overlay 位图上的文字 + 字号 + 排版框宽 / 是否省略号截断 / 实测垂直中心 /
/// **水平缩放**（1.0.41：队名统一视觉宽度时，28px 下限卡住的一侧用 ≤5% 水平缩放补正）。
/// （自检断言用：例如"没有倒计时那种大号纯数字""队名统一宽度且在带宽内截断""行中心 1000"）。
/// </summary>
public readonly record struct OverlayTextRun(string Text, double FontSize, double BoxWidth = 0,
    bool TrimsWithEllipsis = false, double CenterY = 0, double HorizontalScale = 1,
    double Left = 0, double Top = 0)
{
    /// <summary>文本框的水平中心（1.0.43 起用于断言"地图名在两个总小分之间"）。</summary>
    public double CenterX => Left + BoxWidth / 2;
}

/// <summary>
/// 一段画到 overlay 位图上的图片（自检用）：适配方式 / 源图裁切矩形 / 源尺寸 /
/// **槽位矩形**（展示框；1.0.42 起求生 186×220 / 监管 770×220）/ 是否居中 /
/// <see cref="ImageRect"/>（裁切后内容按 Uniform 缩放的实际矩形；水平 + 垂直居中，两侧可能留空）。
/// 1.0.45：BpPanel 的角色 pick **优先全身立绘**（<c>Stretch=Uniform</c> + 上 3/4 裁切，
/// <see cref="OverlayImageFit.PortraitCropRect"/>）；没有立绘时回退旧图标（整图）；ban 位仍是完整源图 + 灰阶。
/// <see cref="SourcePath"/> / <see cref="Subject"/> 是自检用的来源路径与角色名。
/// </summary>
/// <summary>
/// 2.2.7：一条「本局 ban 条」的渲染结果（自检用）：阵营（= 被 ban 角色的阵营）/
/// 实际显示的 ban 角色名（按槽位顺序）/ 每个数据格映射到画布后的矩形。
/// <para>「被 ban 的求生角色」走 SurvivorBan0..3（**右侧** 4 格）；「被 ban 的监管角色」走 HunterBan0..1（**左侧** 2 格）。</para>
/// </summary>
public readonly record struct OverlayBanStripRun(
    PlayerCamp Camp, IReadOnlyList<string> Names, IReadOnlyList<Rect> SlotRects);

public readonly record struct OverlayImageRun(string Name, Stretch Stretch, Int32Rect CropRect,
    int SourceWidth, int SourceHeight, Rect SlotRect, bool Centered, Rect ImageRect = default,
    string SourcePath = "", string Subject = "", bool Grayscale = false);

/// <summary>
/// **一个元素背景的渲染结果**（1.0.69 P2，自检 / 探针用）：元素键 / 中文名 / 颜色 / 图片路径 /
/// 拉伸方式 / 元素矩形（**已映射到图层位图坐标**）/ 有没有真的画出图片 / 图片在 canvas 里的索引。
/// <para>只有元素配置了颜色或图片背景时才会登记；默认（无背景）时这个列表为空，所以旧断言不受影响。</para>
/// </summary>
public readonly record struct OverlayElementBackgroundRun(
    string ElementKey, string ElementName, string Color, string ImagePath,
    OverlayBackgroundStretch Stretch, Rect Rect, bool ImageDrawn, int ImageIndex);

/// <summary>
/// **一张 MapV2 地图卡的渲染结果**（1.0.61 收尾，自检用）：卡号 / 地图名 / 状态（picked / banned / normal）/
/// 归属队伍（名称 + 主题色 + 阵营文字）/ 设计稿矩形与画布矩形 / 缩略图（路径 / 是否存在 / 是否灰阶）/
/// 中央锁矩形（未 ban = <c>default</c>）/ 主题色渐变（颜色 + 方向 + 图层索引，证明
/// **缩略图 &lt; 渐变 &lt; 地图名 &lt; 锁**）/ 呼吸高亮。
/// </summary>
public readonly record struct OverlayMapCardRun(
    int Index, string MapName, string State, string TeamName, string CampLabel, string TeamColor,
    Rect DesignRect, Rect CanvasRect, bool HasImage, string ImagePath, bool Grayscale,
    Rect LockRect, bool HasGradient, Color GradientTop, Color GradientBottom,
    Point GradientStart, Point GradientEnd, int ImageIndex, int GradientIndex, int NameIndex,
    int LockIndex, bool Picking, string SlotKey, double ChromeOpacity = 1.0, bool GlobalBanned = false)
{
    /// <summary>被 ban 的地图卡中央有没有锁（矩形非空即算）。</summary>
    public bool HasLock => LockRect.Width > 0 && LockRect.Height > 0;

    /// <summary>渐变顶部的 alpha（0–1；验收要求 ≈0.9）。</summary>
    public double GradientTopAlpha => GradientTop.A / 255.0;

    /// <summary>渐变底部的 alpha（0–1；验收要求 = 0）。</summary>
    public double GradientBottomAlpha => GradientBottom.A / 255.0;

    /// <summary>渐变方向：上（0,0）→ 下（0,1），与角色 pick 的渐变相反。</summary>
    public bool GradientTopToBottom => GradientStart == new Point(0, 0) && GradientEnd == new Point(0, 1);
}

/// <summary>
/// 一个 pick 槽的**原始背景 + 队伍主题色渐变**（1.0.53，自检用）：背景源矩形来自 <c>bp.png</c>，
/// 渐变从上（alpha=0）到下（主题色，alpha≈0.9）；同时记录 canvas 子元素顺序
/// （背景 &lt; 渐变 &lt; 立绘 &lt; 外框），用来证明渐变没有盖到角色上。
/// </summary>
public readonly record struct OverlayPickBackdropRun(
    string Name, int SlotIndex, PlayerCamp Camp, string TeamThemeColor, Rect SlotRect,
    Int32Rect SourceRect, Color TopColor, Color BottomColor, Point StartPoint, Point EndPoint,
    int BackgroundIndex, int GradientIndex, int PortraitIndex, int OutlineIndex)
{
    /// <summary>渐变底部的 alpha（0–1）。</summary>
    public double BottomAlpha => BottomColor.A / 255.0;
}

/// <summary>
/// 把 overlay 图层的 WPF 可视树渲染成带 alpha 的 <see cref="RenderTargetBitmap"/>，并缓存成
/// <see cref="OverlayBitmap"/> 给合成线程使用。
///
/// <para><b>缓存 key</b> =（图层 id, Kind, W, H, 快照版本, 主题/字体版本, 自定义图片路径）。合成 60 帧而数据没变时
/// **一次都不重渲染**；数据一变最多每个可见层重建一次。<see cref="Invalidate"/> 可强制全部失效。</para>
///
/// <para><b>线程</b>：必须在 UI 线程调用（WPF 可视树）。渲染失败只跳过该层并记一条日志，不抛给合成器。</para>
///
/// <para><b>可视树限制</b>：只用 Border / Image / TextBlock / Canvas，不使用自定义 ControlTemplate，
/// 避免离屏渲染时模板 / 触发器造成的空白 / 异常。</para>
///
/// <para><b>第 4 轮</b>：7 类图层都画**真实内容**（BpPanel 的 ban/pick 网格、比分、地图、总览、转场），
/// 几何全部走 <see cref="OverlayBpLayout"/> 等纯几何类（量自 17 张皮肤的占位格），
/// 图片适配：地图与 ban 缩略图走 <see cref="OverlayImageFit"/> 的裁切规则；
/// **求生 / 监管 pick 立绘（1.0.43）固定取源图上 3/4（宽不变）再 Uniform + 居中**；ban 位仍是完整图 + 灰阶；
/// 展示框（槽位矩形）尺寸固定（1.0.42：求生 186×220 / 监管 770×220、右贴画布），边框最后画、压在图上。</para>
/// </summary>
/// <summary>
/// 2.2.5（用户要求）：**只在 BP 主面板**生效的立绘特例 ——
/// 女王蜂 / 牙医：裁 **内容上 1/2**（其余监管者仍是上 3/5），并**强制按立绘框高度缩放**
///（高 = 立绘框高，宽度按比例；超出框宽的部分由框裁掉，保证立绘占满框高）。
/// <para>转场 4+1 / 赛后 4+1 不经过这里，仍用 3/5 的常规口径（用户："在且仅在 BP 主界面"）。</para>
/// </summary>
/// <summary>2.3.1：立绘出现在哪一类页面，用于选择页面级裁切（转场页可按角色左右扩边）。</summary>
internal enum PortraitSurface
{
    BpMain,
    CutScene,
    Overview,
}

internal static class OverlayPortraitOverrides
{
    private const double BpHalfCropRatio = 0.5;

    /// <summary>BP 主面板的这个角色要不要走特例；返回 true 时给出裁切比例 + 是否强制填满框高。</summary>
    public static bool TryGetBpMainPanel(string? character, PlayerCamp camp,
        out double cropRatio, out bool fillFrameHeight)
    {
        cropRatio = 0;
        fillFrameHeight = false;
        if (camp != PlayerCamp.Hun || string.IsNullOrWhiteSpace(character)) return false;

        string name = character.Trim();
        if (!string.Equals(name, "女王蜂", StringComparison.Ordinal)
            && !string.Equals(name, "牙医", StringComparison.Ordinal))
        {
            return false;
        }

        cropRatio = BpHalfCropRatio;
        fillFrameHeight = true;
        return true;
    }
}

public sealed class OverlayRenderer
{
    private readonly OverlayConfig _config;
    private readonly OverlaySnapshot _snapshot;
    private readonly OverlayPhaseTransition _transition = new();

    // 1.0.96：上一帧是否由「流与控件控制」驱动（离开驱动时重置一次阶段过渡）。
    private bool _wasLiveDriven;

    // 2.1.8：1.0.96 引入 live-driven 时把 alpha 一律按 1.0 画，结果「流与控件控制」切控件时
    // 所有图层都是硬切、BP 主界面的「角色出现 / 分配」渐变也一起丢了（用户 m15588 第 1 条）。
    // 现在 live 驱动只决定**哪些图层可见**，alpha 仍然逐帧走线性淡变（入场 300ms / 离场 280ms，
    // 与 OverlayPhaseTransition 的常量一致）；换控件时新出现的层淡入、消失的层淡出。
    private const double LiveFadeInMs = 300;
    private const double LiveFadeOutMs = 280;
    private readonly Dictionary<string, double> _liveAlpha = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LiveFadeState> _liveFade = new(StringComparer.OrdinalIgnoreCase);

    private sealed class LiveFadeState
    {
        public double From;
        public double To;
        public double StartMs;
        public double DurationMs;
    }
    // 1.0.32：缓存按**图层稳定 id** 索引（内置层 id = kind 的 camelCase；自定义层 = customImage-xxxxxxxx，
    // 所以一个工程里可以有多个自定义图片层，各自缓存各自尺寸的位图）。
    private readonly Dictionary<string, CachedOverlay> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _renderedTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OverlayTextRun[]> _renderedTextRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OverlayImageRun[]> _renderedImageRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OverlayMapCardRun[]> _renderedMapCards =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2.2.7：每条 ban 条的渲染结果（按图层；缓存命中时保留上一次的）。</summary>
    private readonly Dictionary<string, OverlayBanStripRun[]> _renderedBanStrips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OverlayPickBackdropRun[]> _renderedPickBackdrops =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OverlayElementBackgroundRun[]> _renderedElementBackgrounds =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<OverlayLayerKind, string> _signatures = new();
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private long _signatureVersion = -1;

    /// <summary>
    /// 2.1.6：「即将开始 / 技术暂停中」的内容只看这两个值（合成控件种类 + 倒计时文字），
    /// 它们不进快照版本 —— 所以单独记一份，变了就重算签名 / 重渲染这一层（倒计时每秒跳一次）。
    /// </summary>
    private string _liveOverlaySignature = string.Empty;
    private long _bpElementsVersion = -1;
    private long _mapElementsVersion = -1;
    private List<string>? _texts;
    private List<OverlayTextRun>? _textRuns;
    private List<OverlayImageRun>? _imageRuns;
    private List<OverlayMapCardRun>? _mapCards;

    private List<OverlayBanStripRun>? _banStrips;
    private List<OverlayPickBackdropRun>? _pickBackdrops;
    private List<OverlayElementBackgroundRun>? _elementBackgrounds;
    private int _renderCount;

    // 1.0.45：求生 pick 顺序切换的交叉淡化（旧顺序位图淡出 / 新顺序淡入）。
    // 1.0.48：只对"角色变了"的槽做裁剪交叉淡化，未变槽保持新位图不动。
    // 1.0.52：pick 槽"空 → 有角色"（首次出现）也复用同一套逐槽交叉淡化做渐显；ban 位不参与。
    private readonly OverlayAssignmentFade _assignmentFade = new();

    // 1.0.61：当前待选高亮框（pickingBorder）的呼吸。边框不再画进图层位图 —— 位图只在内容变化时
    // 重建一次，呼吸只改合成 alpha（OverlayPulseItem），所以 60fps 呼吸期间 RenderCount 不增长。
    private const string PickingBorderAsset = "pickingBorder.png";

    private readonly OverlayPulseAnimation _pulseAnimation = new();
    private readonly Dictionary<string, OverlayPulseRun[]> _renderedPulses = new(StringComparer.OrdinalIgnoreCase);
    private List<OverlayPulseRun>? _pulseRuns;
    private IReadOnlyList<OverlayPulseItem> _pulses = Array.Empty<OverlayPulseItem>();

    /// <summary>pick 槽总数：求生 4 格（索引 0..3）+ 监管 1 格（索引 4）。</summary>
    private static readonly int PickSlotCount = MatchHalfRecord.OnFieldSurvivorCount + 1;

    // 2.2.2（用户：地图卡加主题色/队伍名时要渐显、地图卡不要呼吸）：每张地图卡"chrome"
    //（主题色渐变 + 队伍名 + 阵营图标）的出现渐显状态（300ms，墙钟驱动，60fps 帧定时器推进）。
    private const double MapChromeFadeMilliseconds = 300;
    private readonly Dictionary<string, double> _mapChromeFadeStartMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _mapChromeKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _mapChromeBaseline;

    private string _fadeHalfKey = string.Empty;
    private string[] _fadeLastPickCharacters = Array.Empty<string>();
    // 2.2.3（用户：角色立绘的出现和分配时的交换都要渐变）：不再按"确认版本号"判断，
    // 直接逐槽比较本次与上次渲染的 pick 角色 —— 任何内容变化都触发渐变。

    public OverlayRenderer(OverlayConfig config, OverlaySnapshot snapshot)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));

        // 启动时直接落在当前阶段的目标上（不播一次从 0 淡入的开场动画）。
        _transition.Reset(_config, EffectivePhase);
    }

    public OverlayConfig Config => _config;

    public OverlaySnapshot Snapshot => _snapshot;

    /// <summary>阶段淡入淡出的状态机（**只改 alpha，不重渲染**）。</summary>
    public OverlayPhaseTransition Transition => _transition;

    /// <summary>
    /// **pick 逐槽交叉淡化**状态机（1.0.45 顺序切换 / 1.0.52 首次出现渐显）：
    /// <list type="bullet">
    ///   <item>分配确认导致角色变了 → 只把变化槽从旧位图交叉淡化到新位图（约 280ms）；</item>
    ///   <item>pick 槽空 → 有角色（首次出现）→ 同一机制把"没有立绘"的旧位图交叉淡化到"有立绘"的新位图，
    ///         视觉上就是立绘渐显；求生 4 格 + 监管 1 格都算，**ban 位不参与**；</item>
    ///   <item>两种触发同一次 Render 命中 → 合并成一次过渡（变化槽取并集，只播一次）。</item>
    /// </list>
    /// 没有变化时 <see cref="OverlayAssignmentFade.IsActive"/> = false。
    /// </summary>
    public OverlayAssignmentFade AssignmentFade => _assignmentFade;

    /// <summary>
    /// **当前待选高亮框的呼吸状态机**（1.0.61）：半周期 1000ms、alpha 0.25 ↔ 1.0、完整周期 2000ms；
    /// 切换待选槽时相位重置到 t=0（alpha=0.25）。没有待选槽 / 非 BanPick 时 <c>IsActive=false</c>。
    /// </summary>
    public OverlayPulseAnimation Pulse => _pulseAnimation;

    /// <summary>
    /// 最近一次 <see cref="Render"/> 产出的**呼吸叠加项**（画布坐标矩形 + 当前 alpha，按图层 ZIndex 展开）。
    /// 合成器按 <see cref="OverlayDrawItem.Pulses"/> 紧跟各自图层绘制；这里只是扁平视图。
    /// </summary>
    public IReadOnlyList<OverlayPulseItem> Pulses => _pulses;

    /// <summary>
    /// 现在有没有任何逐帧动画（阶段淡入淡出 / pick 顺序切换 / pick 首次出现渐显 /
    /// **1.0.61 当前待选高亮框的呼吸**）。帧定时器按它决定要不要继续跑：
    /// BanPick 阶段只要还有待选槽，这里就一直是 true → 定时器持续 tick、alpha 连续变化。
    /// </summary>
    public bool IsAnimating => _transition.IsAnimating || _assignmentFade.IsActive || _pulseAnimation.IsActive
                               || IsLiveFading || IsMapChromeFading;

    /// <summary>
    /// 2.2.1：控件之间的**交叉淡化**是否还在进行（旧层淡出 / 新层淡入）。
    /// 它必须进 <see cref="IsAnimating"/>，否则主窗口的 60fps 定时器不会启动，预览就停在中途的半透明 alpha 上。
    /// </summary>
    public bool IsLiveFading => _liveFade.Count > 0;

    /// <summary>探针（2.2.1）：某个图层当前的 live 合成 alpha（0/1 = 已落位，中间值 = 交叉淡化进行中）。</summary>
    internal double LiveAlphaForProbe(string? id) => string.IsNullOrWhiteSpace(id) ? 0 : LiveAlphaOf(id);

    /// <summary>
    /// **交互式编辑**（1.0.32）：true 时即使图层的 W/H 变了也复用上一次渲染好的位图
    /// （<see cref="OverlayDrawItem.Transform"/> 用新矩形，合成器会把旧位图缩放到新尺寸）。
    /// 拖动 / 拖手柄期间置 true —— 每个鼠标事件只改 transform + 直绘选择框，**不重建 WPF 可视树**；
    /// 松手后 <see cref="EndInteractiveEdit"/> 置回 false，下一次 Render 才按最终尺寸重渲染一次。
    /// </summary>
    public bool DeferResize { get; set; }

    /// <summary>开始一次交互式拖动（拖动期间 Render 不会重建位图）。</summary>
    public void BeginInteractiveEdit() => DeferResize = true;

    /// <summary>结束交互式拖动（下一次 Render 会按最终尺寸重渲染变化过的图层）。</summary>
    public void EndInteractiveEdit() => DeferResize = false;

    /// <summary>
    /// 当前**生效**的阶段：手动模式 = <see cref="OverlayConfig.ManualPhase"/>，
    /// 否则 = 快照推出来的自动阶段（<see cref="OverlaySnapshotData.Phase"/>）。
    /// </summary>
    public OverlayPhase EffectivePhase => _config.EffectivePhase(_snapshot.Current.Phase);

    /// <summary>
    /// 按真实时间推进淡入淡出（UI 线程的帧定时器调用）。返回 true = 还在动，
    /// 调用方要继续逐帧调用 <see cref="Render"/> 并把新帧交给合成线程。
    /// </summary>
    public bool AdvanceTransition(double deltaMilliseconds)
    {
        bool phaseMoving = _transition.Advance(_config, deltaMilliseconds);
        bool fadeMoving = _assignmentFade.Advance(deltaMilliseconds);

        // 1.0.61：呼吸也走同一个 60fps 帧定时器（MainWindow / 自检都只调这个方法）。
        // 返回值**仍然只表示**阶段过渡 / 交叉淡化是否还在动 —— 既有调用方的 while 循环依赖这个语义；
        // 呼吸是否继续看 IsAnimating / AdvancePulse 的返回值。
        AdvancePulse(deltaMilliseconds);
        return phaseMoving || fadeMoving;
    }

    /// <summary>
    /// 推进**呼吸动画**的累计时间（1.0.61）。只改下一帧合成用的 alpha，**不重建任何位图**。
    /// 返回 true = 当前仍有呼吸目标（BanPick 阶段存在待选高亮框，调用方要继续 tick）。
    /// </summary>
    public bool AdvancePulse(double deltaMilliseconds) => _pulseAnimation.Advance(deltaMilliseconds);

    /// <summary>
    /// 2.2.2（用户：地图卡加主题色和队伍名时要渐显）：地图卡 chrome（渐变 + 队名 + 阵营图标）是否还在渐显。
    /// 主窗口 60fps 帧定时器靠它驱动地图层逐帧重渲染（渐显期间绕过缓存，只影响 300ms）。
    /// </summary>
    public bool IsMapChromeFading
    {
        get
        {
            if (_mapChromeFadeStartMs.Count == 0) return false;
            double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            foreach (double start in _mapChromeFadeStartMs.Values)
            {
                if (now - start < MapChromeFadeMilliseconds) return true;
            }

            return false;
        }
    }

    /// <summary>探针（2.2.2）：把地图卡渐显的「已用时」拨快指定毫秒（确定性自检用）。</summary>
    internal void SimulateMapChromeElapsedForProbe(double milliseconds)
    {
        double shift = Math.Max(0, milliseconds);
        foreach (string name in _mapChromeFadeStartMs.Keys.ToArray())
            _mapChromeFadeStartMs[name] -= shift;
    }

    /// <summary>累计图层重渲染次数（不是合成帧数）。</summary>
    public int RenderCount => Volatile.Read(ref _renderCount);

    /// <summary>最近一次 <see cref="Render"/> 真的重建了几个图层。</summary>
    public int LastRenderedLayers { get; private set; }

    /// <summary>最近一次 <see cref="Render"/> 的耗时（毫秒）。</summary>
    public double LastRenderMilliseconds { get; private set; }

    /// <summary>最近一次渲染用的快照版本。</summary>
    public long LastSnapshotVersion { get; private set; } = -1;

    /// <summary>
    /// 最近一次渲染某一层时**画上去的文字**（自检断言"真实内容"用；缓存命中时保留上一次的）。
    /// 没有渲染过的层返回空数组。
    /// </summary>
    public IReadOnlyList<string> RenderedTexts(string? layerId)
        => layerId != null && _renderedTexts.TryGetValue(layerId, out string[]? texts)
            ? texts
            : Array.Empty<string>();

    /// <summary>
    /// 最近一次渲染某一层时**每一段文字的字号**（自检用：例如断言"没有倒计时那种大号纯数字"）。
    /// 与 <see cref="RenderedTexts"/> 同源、同序。
    /// </summary>
    public IReadOnlyList<OverlayTextRun> RenderedTextRuns(string? layerId)
        => layerId != null && _renderedTextRuns.TryGetValue(layerId, out OverlayTextRun[]? runs)
            ? runs
            : Array.Empty<OverlayTextRun>();

    /// <summary>
    /// 最近一次渲染某一层时**画上去的图片**（自检用：BpPanel 的 pick 必须 Uniform、完整源图、居中）。
    /// 与 <see cref="RenderedTextRuns"/> 同一套缓存语义：缓存命中时保留上一次的。
    /// </summary>
    public IReadOnlyList<OverlayImageRun> RenderedImageRuns(string? layerId)
        => layerId != null && _renderedImageRuns.TryGetValue(layerId, out OverlayImageRun[]? runs)
            ? runs
            : Array.Empty<OverlayImageRun>();

    /// <summary>
    /// 最近一次渲染 MapPanel 时**9 张地图卡**的几何 / 状态（1.0.61 自检用）。
    /// 缓存命中时保留上一次的结果；其它图层是空数组。
    /// </summary>
    public IReadOnlyList<OverlayMapCardRun> RenderedMapCards(string? layerId)
        => layerId != null && _renderedMapCards.TryGetValue(layerId, out OverlayMapCardRun[]? runs)
            ? runs
            : Array.Empty<OverlayMapCardRun>();

    /// <summary>2.2.7：最近一次渲染某一层时**每条 ban 条**的阵营 / 名字 / 数据格矩形（自检用）。</summary>
    public IReadOnlyList<OverlayBanStripRun> RenderedBanStrips(string? layerId)
        => layerId != null && _renderedBanStrips.TryGetValue(layerId, out OverlayBanStripRun[]? strips)
            ? strips
            : Array.Empty<OverlayBanStripRun>();

    /// <summary>
    /// 最近一次渲染 BpPanel 时**每个 pick 槽的背景 / 渐变探针**（1.0.53 自检用）：
    /// 源矩形、渐变 stop 颜色、方向、canvas 子元素顺序。缓存命中时保留上一次的。
    /// </summary>
    public IReadOnlyList<OverlayPickBackdropRun> RenderedPickBackdrops(string? layerId)
        => layerId != null && _renderedPickBackdrops.TryGetValue(layerId,
                out OverlayPickBackdropRun[]? runs)
            ? runs
            : Array.Empty<OverlayPickBackdropRun>();

    /// <summary>
    /// 最近一次渲染某一层时**每个元素背景**的配置与落图结果（1.0.69 P2 自检 / 探针用）：
    /// 元素键 / 中文名 / 颜色 / 图片路径 / 拉伸方式 / 位图矩形 / 是否真的画了图片 / 图片索引。
    /// 默认（没有背景）的层是空数组。
    /// </summary>
    public IReadOnlyList<OverlayElementBackgroundRun> RenderedElementBackgrounds(string? layerId)
        => layerId != null && _renderedElementBackgrounds.TryGetValue(layerId,
                out OverlayElementBackgroundRun[]? runs)
            ? runs
            : Array.Empty<OverlayElementBackgroundRun>();

    /// <summary>强制全部图层失效（主题 / 字体 / 素材变化时用）。</summary>
    public void Invalidate()
    {
        _cache.Clear();
        _failed.Clear();
        _assignmentFade.Reset();
    }

    /// <summary>让某一**种类**的所有图层失效（内置层每种只有一个；自定义层会全部失效）。</summary>
    public void Invalidate(OverlayLayerKind kind)
    {
        foreach (var layer in _config.Layers.Where(layer => layer.Kind == kind).ToList())
            Invalidate(layer.Id);
    }

    /// <summary>让某一层（稳定 id）失效：换背景 / 自定义层换图时调用。</summary>
    public void Invalidate(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _cache.Remove(id);
        _failed.Remove(id);
    }

    /// <summary>
    /// 按当前配置 + 当前快照渲染所有可见层。返回的 frame 是不可变的；缓存命中时不会碰 WPF。
    ///
    /// <para><b>阶段与淡入淡出</b>：每个图层都带一个合成 alpha（<see cref="OverlayDrawItem.Alpha"/>）——
    /// 阶段命中 = 1、不命中 = 0，切换过程中按帧插值。alpha **不参与缓存 key**，
    /// 所以 <see cref="OverlayPhaseTransition"/> 每帧推进都不会重建可视树。</para>
    /// </summary>
    public OverlayRenderFrame Render()
    {
        return RenderCore(ignorePhase: false);
    }

    /// <summary>
    /// 1.0.75：overlay 编辑器右侧预览专用 —— 与 <see cref="Render"/> 只差一点：**忽略阶段过滤**。
    /// 直播输出仍按当前阶段 alpha 淡入淡出；编辑器预览只要图层勾选了「显示」就按 alpha=1 画出来，
    /// 这样在赛前（自动阶段无赛程 / 手动阶段「局间」）也能看到并调整 BP 主面板、转场等所有层。
    /// alpha 不参与缓存 key，所以编辑器和直播可以交替调用同一个渲染器。
    /// </summary>
    public OverlayRenderFrame RenderEditorPreview()
    {
        return RenderCore(ignorePhase: true);
    }

    /// <summary>
    /// 自检用：把阶段过渡直接落到目标 alpha（不播淡入淡出）。
    /// 编辑器预览反复重渲染时不会推进过渡，直播帧的 alpha 可能停在旧值上；
    /// 断言「直播帧里某层 alpha=0」之前先调这个，量到的就是真实目标状态。
    /// </summary>
    internal void ResetTransitionForProbe()
    {
        _transition.Reset(_config, _config.EffectivePhase(_snapshot.Current.Phase));
    }

    private OverlayRenderFrame RenderCore(bool ignorePhase)
    {
        var stopwatch = Stopwatch.StartNew();
        var snapshot = _snapshot.Current;
        LastSnapshotVersion = snapshot.Version;
        int renderedThisCall = 0;

        // 1.0.45：确认版本号 + 显示顺序变了 → 记一次"顺序过渡"（用**确认前缓存里的那份位图**做淡出）。
        // 1.0.52：pick 槽空 → 有角色（首次出现）→ 用同一份旧位图做该槽的渐显；与确认过渡合并成一次。
        ObserveAssignmentFade(snapshot);

        // 1.0.96：「流与控件控制」驱动时，可见性只看当前控件（不做阶段过渡）；
        // 关掉驱动的那一帧把过渡状态重置回当前阶段，避免残留 alpha。
        // 编辑器预览（ignorePhase = true，1.0.33 的黑底预览）**永远**按图层自己的 Visible 画：
        // 那里是「改配置」的地方，不能被直播的当前控件接管，否则编辑时看不见其它层。
        bool liveDriven = _config.LiveDriven && !ignorePhase;
        if (liveDriven)
        {
            _wasLiveDriven = true;
            AdvanceLiveFades();
        }
        else
        {
            if (_wasLiveDriven)
            {
                _wasLiveDriven = false;
                _liveAlpha.Clear();
                _liveFade.Clear();
                _transition.Reset(_config, _config.EffectivePhase(snapshot.Phase));
            }

            // 阶段变了（自动推进 / 手动切换）就在这里启动过渡：只改 alpha，不动缓存。
            _transition.Sync(_config);
            _transition.SetPhase(_config, _config.EffectivePhase(snapshot.Phase));
        }

        EnsureSignatures(snapshot);

        var items = new List<OverlayDrawItem>();
        foreach (var layer in _config.Layers
                     .Where(layer => liveDriven
                         ? _config.IsLiveLayerVisible(layer.Id) || LiveAlphaOf(layer.Id) > 0.001
                         : layer.Visible)
                     // 2026-11-01（摸金模式）：普通模式强制不出「当前上场选手（摸金）」；
                     // 摸金模式只出「即将开始」+「当前上场选手（摸金）」两层。
                     // 编辑器预览（ignorePhase = true）**不**过滤 —— 那里要能编辑全部图层。
                     .Where(layer => ignorePhase || AllowsLayerKind(layer.Kind))
                     .OrderBy(layer => layer.ZIndex)
                     .ThenBy(layer => (int)layer.Kind))
        {
            try
            {
                int width = Math.Clamp((int)Math.Round(layer.Transform.W), 1, 8192);
                int height = Math.Clamp((int)Math.Round(layer.Transform.H), 1, 8192);
                // 2.2.8：控件驱动显示这一层时，"BP 高亮回退"（地图步骤没填完也要有当前待选槽）也要进缓存 key ——
                // 否则图层内容没变会命中缓存，结果 `_renderedPulses` 里没有待选槽、呼吸框永远不出现。
                string layerSignature = _signatures.TryGetValue(layer.Kind, out string? cachedSignature)
                    ? cachedSignature
                    : string.Empty;
                if (_config.LiveDriven && _config.IsLiveLayerVisible(layer.Id)
                    && TryHighlightFallbackSignature(snapshot, out string fallbackSignature))
                    layerSignature += "|hlfb:" + fallbackSignature;

                var key = new OverlayCacheKey(layer.Id, layer.Kind, width, height,
                    layerSignature,
                    OverlayFonts.Version, ThemeVersion, layer.ImagePath ?? string.Empty,
                    layer.TeamNameFontSize);
                double alpha = ignorePhase
                    ? 1.0
                    : liveDriven ? LiveAlphaOf(layer.Id) : _transition.AlphaForId(layer.Id);
                // 2.2.1：开场倒计时归零后整块控件（背景 + 汉字 + 数字）一起淡出。
                if (liveDriven && layer.Kind == OverlayLayerKind.OpeningPanel)
                    alpha *= Math.Clamp(_config.LiveSyntheticFade, 0.0, 1.0);

                OverlayBitmap bitmap;

                // 2.2.2：地图卡 chrome 渐显期间**逐帧重建地图层**（渐变/队名要按进度画进去）。
                // 注意用「还有待收尾的渐显记录」判断（而不是时间判断）：最后一帧要把进度落到 1、把记录删掉，
                // 否则最后一帧可能命中缓存、永远停在中途的半透明值上。
                if (layer.Kind == OverlayLayerKind.MapPanel && _mapChromeFadeStartMs.Count > 0)
                    _cache.Remove(layer.Id);

                // 交互式拖动期间只换 transform（旧位图会被合成器缩放），绝不按新尺寸重建可视树。
                if (_cache.TryGetValue(layer.Id, out var cached) && (cached.Key == key || DeferResize))
                {
                    bitmap = cached.Bitmap;
                }
                else
                {
                    bitmap = RenderLayer(layer, width, height, snapshot);
                    _cache[layer.Id] = new CachedOverlay(key, bitmap);
                    _failed.Remove(layer.Id);
                    Interlocked.Increment(ref _renderCount);
                    renderedThisCall++;
                }

                // 1.0.61：本层的"呼吸框"映射到画布坐标（位图里已经不再画 pickingBorder）。
                // 2.2.8 修复：编辑器预览（ignorePhase）也要有呼吸项 —— 否则用户在控件编辑器右侧预览里看不到
                // 待选高亮框的呼吸动画（那一侧不受阶段过滤，也不该被阶段门控挡掉）。
                IReadOnlyList<OverlayPulseItem> layerPulses = BuildLayerPulses(layer, bitmap, snapshot, ignorePhase);

                // 1.0.48：确认变化时逐槽过渡 —— 新位图整张画（alpha），旧位图只裁剪到变化槽矩形上淡出；
                // 没变的格子不写旧位图，全程保持新位图（不变暗、不闪烁）。
                // 1.0.52：首次出现时反过来 —— 旧位图当底（未变化区域保持过渡前），新位图只在变化槽内按进度叠加。
                // 两种模式的两份位图都来自缓存，过渡期间绝不逐帧重建。
                if (layer.Kind == OverlayLayerKind.BpPanel && _assignmentFade.IsActive
                    && _assignmentFade.Outgoing is { } outgoing)
                {
                    List<Rect> changedRects = PickSlotCanvasRects(layer, bitmap, _assignmentFade.FadeSlotIndices);
                    if (changedRects.Count > 0)
                    {
                        if (_assignmentFade.Reveal)
                        {
                            // 1.0.52 首次出现：**旧位图当底、新位图只在变化槽内按进度叠加**。
                            // 合成器现有的 OldBitmap/ChangedRects 机制正好得到真·交叉淡化：
                            // t=0 完全=旧（该槽只有底色/边框）、t=1 完全=新（有立绘），中点=逐通道混合。
                            // 若沿用确认过渡的"旧位图叠在新位图上"，旧底色半透明会让立绘一上来就露 60%，
                            // 那还是"啪"地出现；反过来当底才是从 0 开始渐显。
                            items.Add(new OverlayDrawItem(layer.Kind, layer.Transform, outgoing, layer.ZIndex,
                                alpha, layer.Id)
                            {
                                OldBitmap = bitmap,
                                ChangedRects = changedRects,
                                OldAlpha = _assignmentFade.Progress,
                                Pulses = layerPulses,
                            });
                        }
                        else
                        {
                            items.Add(new OverlayDrawItem(layer.Kind, layer.Transform, bitmap, layer.ZIndex,
                                alpha, layer.Id)
                            {
                                OldBitmap = outgoing,
                                ChangedRects = changedRects,
                                OldAlpha = _assignmentFade.OutgoingAlpha,
                                Pulses = layerPulses,
                            });
                        }

                        continue;
                    }
                }

                items.Add(new OverlayDrawItem(layer.Kind, layer.Transform, bitmap, layer.ZIndex, alpha, layer.Id)
                {
                    Pulses = layerPulses,
                });
            }
            catch (Exception ex)
            {
                if (_failed.Add(layer.Id))
                {
                    OverlayLog.WriteOnce("render:" + layer.Id,
                        $"overlay 图层 {layer.Id} 渲染失败，已跳过该层：{ex.GetType().Name}：{ex.Message}");
                }
            }
        }

        // 1.0.61：汇总本帧的呼吸框 → 更新相位（换槽 / 显隐变化 → 重置到 0.25）。
        // 2.1.6：「即将开始 / 技术暂停中」已是普通图层（OpeningPanel），不再在这里额外叠一张全屏位图。
        ApplyPulseTargets(items);

        // 删掉的自定义层不再占缓存（内置层的 id 固定，不会命中这里；只在数量对不上时才扫一遍）。
        if (_cache.Count > _config.Layers.Count)
        {
            foreach (string stale in _cache.Keys.Where(id => _config.ForId(id) == null).ToList())
                _cache.Remove(stale);
        }

        if (_renderedTexts.Count > _config.Layers.Count)
        {
            foreach (string stale in _renderedTexts.Keys.Where(id => _config.ForId(id) == null).ToList())
                _renderedTexts.Remove(stale);
        }

        stopwatch.Stop();
        LastRenderedLayers = renderedThisCall;
        LastRenderMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
        return new OverlayRenderFrame(snapshot.Version, items, renderedThisCall,
            LastRenderMilliseconds, Volatile.Read(ref _renderCount), _transition.Phase, IsAnimating, _pulses);
    }

    /// <summary>
    /// 把这一帧的呼吸框汇总成扁平列表，并更新相位状态机（1.0.61）：
    /// key = 图层 id + 图层变换 + 每个呼吸框的槽位键 / 矩形；key 变了就把相位重置到 t=0（alpha=0.25），
    /// 所以**切换待选槽时新框从最暗开始亮**，而不是"半亮着突然出现"。
    /// key / 数量都没变时保留累计时间 —— 呼吸相位连续。
    /// </summary>
    private void ApplyPulseTargets(List<OverlayDrawItem> items)
    {
        double alphaBefore = _pulseAnimation.Alpha;
        int count = 0;
        var key = new StringBuilder(96);
        foreach (OverlayDrawItem item in items)
        {
            if (item.Pulses.Count == 0) continue;
            count += item.Pulses.Count;
            key.Append(item.Id).Append('#')
                .Append((int)Math.Round(item.Transform.X)).Append(',')
                .Append((int)Math.Round(item.Transform.Y)).Append(',')
                .Append((int)Math.Round(item.Transform.W)).Append(',')
                .Append((int)Math.Round(item.Transform.H)).Append(';');
            foreach (OverlayPulseItem pulse in item.Pulses)
            {
                key.Append(pulse.SlotKey).Append(':')
                    .Append((int)Math.Round(pulse.Rect.X)).Append(',')
                    .Append((int)Math.Round(pulse.Rect.Y)).Append(',')
                    .Append((int)Math.Round(pulse.Rect.Width)).Append(',')
                    .Append((int)Math.Round(pulse.Rect.Height)).Append('|');
            }
        }

        _pulseAnimation.SetTargets(key.ToString(), count);
        if (count == 0)
        {
            _pulses = Array.Empty<OverlayPulseItem>();
            return;
        }

        double alpha = _pulseAnimation.Alpha;
        if (Math.Abs(alpha - alphaBefore) > 1e-9)
        {
            // 相位刚被重置（换槽 / 新出现）：这一帧的叠加项也要用新 alpha，否则会闪一帧旧亮度。
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Pulses.Count == 0) continue;
                var rebuilt = new OverlayPulseItem[items[i].Pulses.Count];
                for (int p = 0; p < rebuilt.Length; p++) rebuilt[p] = items[i].Pulses[p] with { Alpha = alpha };
                items[i] = items[i] with { Pulses = rebuilt };
            }
        }

        var pulses = new List<OverlayPulseItem>(count);
        foreach (OverlayDrawItem item in items)
        {
            if (item.Pulses.Count == 0) continue;
            pulses.AddRange(item.Pulses);
        }

        _pulses = pulses;
    }

    /// <summary>
    /// 把某一层记录的"本地呼吸框"映射到**画布坐标**、并用当前呼吸 alpha 生成叠加项（1.0.61）。
    /// 非 BanPick 阶段直接返回空 —— 用户要求"非 BanPick 不呼吸，IsAnimating 不因此为 true"。
    /// 这里只读缓存位图，**不重建任何 WPF 可视树**。
    /// </summary>
    private IReadOnlyList<OverlayPulseItem> BuildLayerPulses(OverlayLayer layer, OverlayBitmap bitmap,
        OverlaySnapshotData snapshot, bool forcePulses = false)
    {
        // 2.2.1（用户：预览里看不到呼吸框）：呼吸跟**当前控件**走 —— 控件驱动正在显示这一层时
        // （手动阶段 = InMatch、BP 已填完等情况下阶段不是 BanPick）也要呼吸；非控件驱动仍只认 BanPick。
        // 2.2.8：编辑器预览（ignorePhase = true）的 forcePulses 绕过阶段门控 —— 那一侧本来就忽略阶段过滤，
        // 预览里应当能看到待选高亮框的呼吸（用户报"预览里又看不到呼吸动画了"）。
        bool liveShowing = _config.LiveDriven && _config.IsLiveLayerVisible(layer.Id);
        bool assignmentPulse = snapshot.CurrentAction == MatchStepAction.DistributeChara;
        if (!forcePulses && !liveShowing && !assignmentPulse && EffectivePhase != OverlayPhase.BanPick)
            return Array.Empty<OverlayPulseItem>();
        if (!_renderedPulses.TryGetValue(layer.Id, out OverlayPulseRun[]? runs) || runs.Length == 0)
            return Array.Empty<OverlayPulseItem>();

        OverlayBitmap? border = OverlayAssets.Bitmap(PickingBorderAsset);
        if (border == null || bitmap.Width <= 0 || bitmap.Height <= 0) return Array.Empty<OverlayPulseItem>();

        SourceTransform transform = layer.Transform.Normalized();
        if (transform.W < 1 || transform.H < 1) return Array.Empty<OverlayPulseItem>();
        double scaleX = transform.W / bitmap.Width;
        double scaleY = transform.H / bitmap.Height;

        var pulses = new List<OverlayPulseItem>(runs.Length);
        foreach (OverlayPulseRun run in runs)
        {
            var rect = new Rect(
                transform.X + run.LocalRect.X * scaleX,
                transform.Y + run.LocalRect.Y * scaleY,
                run.LocalRect.Width * scaleX,
                run.LocalRect.Height * scaleY);
            if (rect.Width < 1 || rect.Height < 1) continue;
            pulses.Add(new OverlayPulseItem(layer.Id, run.Asset, rect, _pulseAnimation.Alpha, border, run.SlotKey));
        }

        return pulses;
    }

    /// <summary>
    /// 2.2.8（用户：没点上一步也看不到呼吸）：**控件驱动正在显示这一层时**（例如「流与控件控制」停在
    /// 「角色 BP」控件），前面的地图步骤没填完 / 当前卡是地图卡，都不该让 BP 主面板完全没有待选高亮 ——
    /// 呼吸跟当前控件走，取 BP 自己第一个没填完的槽高亮（与 2.2.1 的呼吸口径一致）。
    /// 非控件驱动（自动阶段 / 编辑器直改可见性）仍严格按槽位计划走。
    /// </summary>
    private int PickingIndexFor(OverlaySlotPlan plan, OverlaySlotArea area, OverlayLayer layer)
    {
        int index = plan.NextIndexFor(area);
        if (index >= 0) return index;

        if (!_config.LiveDriven || !_config.IsLiveLayerVisible(layer.Id)) return -1;
        if (!TryHighlightFallbackSignature(plan, out _, out OverlaySlotArea firstUnfilled, out int firstUnfilledIndex))
            return -1;
        if (firstUnfilled != area) return -1;
        int count = plan.CountOf(area);
        return count <= 0 ? -1 : Math.Clamp(firstUnfilledIndex, 0, count - 1);
    }

    /// <summary>
    /// 2.2.8：控件驱动显示 BP 主面板 / 赛后数据时，如果当前卡不是 BP 角色槽（地图步骤没填完 / 选择阵营 /
    /// 无赛程数据），回退到"BP 自己第一个没填完的槽" —— 呼吸跟当前控件走，保证预览里始终能看到待选高亮框。
    /// 返回 false = 不需要回退（当前本来就有 BP 待选槽，或 BP 都填完了）。
    /// </summary>
    private static bool TryHighlightFallbackSignature(OverlaySlotPlan plan, out string signature,
        out OverlaySlotArea area, out int index)
    {
        signature = string.Empty;
        area = OverlaySlotArea.None;
        index = -1;

        if (plan.CurrentArea is not (OverlaySlotArea.None or OverlaySlotArea.MapBan or OverlaySlotArea.MapPick))
            return false;

        foreach (OverlaySlotAreaPlan item in plan.Areas)
        {
            if (item.Area is OverlaySlotArea.None or OverlaySlotArea.MapBan or OverlaySlotArea.MapPick) continue;
            if (item.Filled >= item.Count) continue;
            area = item.Area;
            index = item.Filled;
            signature = $"{(int)plan.CurrentArea}:{(int)area}:{item.Filled}/{item.Count}";
            return true;
        }

        return false;
    }

    private static bool TryHighlightFallbackSignature(OverlaySnapshotData snapshot, out string signature)
        => TryHighlightFallbackSignature(snapshot.SlotPlan, out signature, out _, out _);

    /// <summary>
    /// 记一个**呼吸高亮框**（1.0.61）：矩形 = 图层位图的像素坐标（已由 mapper 映射）。
    /// 它**不画进可视树** —— 图层位图只在内容变化时重建一次，呼吸只改合成 alpha。
    /// </summary>
    private void AddPickingBorder(Rect localRect, string slotKey)
        => _pulseRuns?.Add(new OverlayPulseRun(localRect, PickingBorderAsset, slotKey));

    /// <summary>一层里记录的呼吸框（本地坐标 + 素材 + 槽位键）。</summary>
    private readonly record struct OverlayPulseRun(Rect LocalRect, string Asset, string SlotKey);

    private static int ThemeVersion => 1;

    /// <summary>
    /// **pick 逐槽过渡的触发判断**（1.0.45 起，只在 UI 线程的 Render 里调用）：
    /// <list type="number">
    ///   <item>换半场 → 只把基线同步到新半场，**不播**过渡；</item>
    ///   <item>同一半场里逐槽比较**角色名**，只要有任何一格内容变了就抓住上一帧缓存里的 BpPanel 位图，
    ///         只对"变了"的槽开始一次裁剪交叉淡化（<see cref="OverlayAssignmentFade"/>，280ms）。</item>
    /// </list>
    /// <para><b>2.2.3 用户要求"角色立绘的出现和分配时的交换也要有渐变动画"</b>：触发条件从
    /// "确认版本号变化 / 空→有角色" 放宽成 **任何内容变化** ——
    /// ①出现（空→有角色，走 <c>Reveal</c> 模式：旧位图当底、新位图渐入，视觉上就是立绘渐显）；
    /// ②换角色（A→B，普通交叉淡化）；③清空（有→空，普通交叉淡化，旧立绘淡出）；
    /// ④「求生角色分配」确认后的位置交换（多格同时变，普通交叉淡化）。
    /// 变化槽取并集，同一次 Render 只 Begin 一次；ban 位（<c>SurvivorBan*</c> / <c>HunterBan*</c> / 全局禁用）完全不进这里。</para>
    /// 1.0.47 起选手 ID 恒定（格子 = 上场顺序 / 选择顺序），所以比较只看 <c>CharacterName</c>。
    /// 角色基线每次 Render 都更新，后续无关重绘不会重复触发；选择顺序 = 位置顺序时内容不变 → 不闪。
    /// </summary>
    private void ObserveAssignmentFade(OverlaySnapshotData snapshot)
    {
        string halfKey = $"{snapshot.CurrentGame}:{snapshot.CurrentHalf}";
        string[] pickCharacters = CurrentPickCharacters(snapshot);

        if (!string.Equals(halfKey, _fadeHalfKey, StringComparison.Ordinal))
        {
            _fadeHalfKey = halfKey;
            _fadeLastPickCharacters = pickCharacters;
            _assignmentFade.Reset();
            return;
        }

        // 2.2.3：任何一格 pick 角色变了（出现 / 换角色 / 清空 / 分配确认换位）都触发逐槽交叉淡化。
        List<int> changed = ChangedPickSlots(_fadeLastPickCharacters, pickCharacters);

        // Reveal（1.0.52 语义）：只要变化集合里有"空 → 有角色"的槽，就走"旧位图当底、新位图渐入"模式
        //（旧位图里那几格只有底色，用旧图当底更干净，不会一上来露个暗立绘）。
        // 纯换角色 / 纯清空 / 混合变化（没有新出现的格子）走普通交叉淡化。
        bool reveal = false;
        foreach (int index in changed)
        {
            string previous = index < _fadeLastPickCharacters.Length ? _fadeLastPickCharacters[index] : string.Empty;
            string current = index < pickCharacters.Length ? pickCharacters[index] : string.Empty;
            if (string.IsNullOrWhiteSpace(previous) && !string.IsNullOrWhiteSpace(current))
            {
                reveal = true;
                break;
            }
        }

        if (changed.Count > 0)
        {
            OverlayLayer? bpLayer = _config.For(OverlayLayerKind.BpPanel);
            // 2.2.4（用户反馈"预览里看不到立绘渐变"的根因）：不能只认 layer.Visible ——
            // 用户的工程里 BP 图层 visible=false，画面靠「流与控件控制」驱动（IsLiveLayerVisible 不看 Visible 字段），
            // 旧判断导致这类工程的立绘渐变**从来没触发过**。这里改成"图层现在真的会被画出来"：
            // 要么配置里可见（自动阶段 / 手动阶段路径），要么 live 控件正在显示它。
            bool layerShown = bpLayer != null
                              && (bpLayer.Visible
                                  || (_config.LiveDriven && _config.IsLiveLayerVisible(bpLayer.Id)));
            if (layerShown && _cache.TryGetValue(bpLayer!.Id, out CachedOverlay? cached))
            {
                var fadeSlots = new List<int>(changed.Count);
                foreach (int index in changed)
                {
                    if (TryGetPickSlotCanvasRect(bpLayer, cached.Bitmap, index, out _)) fadeSlots.Add(index);
                }

                if (fadeSlots.Count > 0)
                    _assignmentFade.Begin(cached.Bitmap, changed, fadeSlots, reveal: reveal);
            }
        }

        _fadeLastPickCharacters = pickCharacters;
    }

    /// <summary>
    /// 逐槽比较确认前后的**角色名**（选手 ID 恒定、不参与判断），返回角色变了的槽索引。
    /// </summary>
    private static List<int> ChangedPickSlots(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        int count = Math.Max(before.Count, after.Count);
        var changed = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            string previous = i < before.Count ? before[i] : string.Empty;
            string current = i < after.Count ? after[i] : string.Empty;
            if (!string.Equals(previous, current, StringComparison.Ordinal)) changed.Add(i);
        }

        return changed;
    }

    /// <summary>
    /// 当前 BpPanel 渲染的 5 个 pick 槽角色（索引 0..3 = 求生上场顺序、4 = 监管），
    /// 来源与 <see cref="AddSurvivorPicks"/> / <see cref="AddHunterPick"/> 完全一致：
    /// 求生取 <see cref="OverlaySnapshotData.SurvivorPickSlots"/>；监管优先阵容里的监管，没有阵容时回退本半场监管 pick。
    /// </summary>
    private static string[] CurrentPickCharacters(OverlaySnapshotData snapshot)
    {
        var characters = new string[PickSlotCount];
        IReadOnlyList<OverlayPickSlot> picks = snapshot.SurvivorPickSlots;
        for (int i = 0; i < MatchHalfRecord.OnFieldSurvivorCount; i++)
            characters[i] = i < picks.Count ? picks[i].CharacterName : string.Empty;

        characters[MatchHalfRecord.OnFieldSurvivorCount] = HunterPickCharacter(snapshot);
        return characters;
    }

    /// <summary>监管 pick 槽当前显示的角色（与 <see cref="AddHunterPick"/> 同一取法）。</summary>
    private static string HunterPickCharacter(OverlaySnapshotData snapshot)
    {
        OverlayLineupPlayer? hunter = snapshot.Lineup.FirstOrDefault(player => player.Camp == PlayerCamp.Hun);
        if (hunter == null && snapshot.HunterPicks.Count > 0) return snapshot.HunterPicks[0].Name;
        return hunter?.CharacterName ?? string.Empty;
    }

    /// <summary>
    /// 第 <paramref name="index"/> 个 pick 槽（0..3 = 求生 <c>SurvivorPick{index}</c>，4 = 监管 <c>HunterPick</c>）
    /// 在当前 BpPanel 位图 / 画布上的**画布坐标矩形**：
    /// 元素配置的 Rect（设计稿 1920×1080）先经 <see cref="OverlayCanvasMapper"/>
    /// 映射到位图像素，再按图层变换映射到画布坐标。元素隐藏 / 矩形不可见时返回 false（该槽跳过过渡）。
    /// </summary>
    private static bool TryGetPickSlotCanvasRect(OverlayLayer layer, OverlayBitmap bitmap, int index,
        out Rect canvasRect)
    {
        canvasRect = default;
        if (index < 0 || index > MatchHalfRecord.OnFieldSurvivorCount) return false;
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return false;

        // 0..3 = 求生 4 格；4 = 监管 pick（1.0.52 首次出现渐显也要能定位监管槽）。
        BpElement element = index < MatchHalfRecord.OnFieldSurvivorCount
            ? layer.GetBpElement(KindAt(BpElementKind.SurvivorPick0, index))
            : layer.GetBpElement(BpElementKind.HunterPick);
        if (!element.Visible) return false;

        OverlayCanvasMapper mapper = OverlayCanvasMapper.For(bitmap.Width, bitmap.Height,
            OverlayBpLayout.DesignWidth, OverlayBpLayout.DesignHeight);
        Rect mapped = mapper.Map(element.Rect);
        if (mapped.Width < 1 || mapped.Height < 1) return false;

        SourceTransform transform = layer.Transform.Normalized();
        double scaleX = transform.W / bitmap.Width;
        double scaleY = transform.H / bitmap.Height;
        canvasRect = new Rect(
            transform.X + mapped.X * scaleX,
            transform.Y + mapped.Y * scaleY,
            mapped.Width * scaleX,
            mapped.Height * scaleY);
        return canvasRect.Width >= 1 && canvasRect.Height >= 1;
    }

    /// <summary>把一组槽索引映射成画布坐标矩形（不可见的槽会被跳过）。</summary>
    private static List<Rect> PickSlotCanvasRects(OverlayLayer layer, OverlayBitmap bitmap,
        IReadOnlyList<int> slots)
    {
        var rects = new List<Rect>(slots.Count);
        foreach (int index in slots)
        {
            if (TryGetPickSlotCanvasRect(layer, bitmap, index, out Rect rect)) rects.Add(rect);
        }

        return rects;
    }

    /// <summary>
    /// 按快照版本缓存每层的**内容签名**（第 4 轮：只有内容真的变了的层才重渲染）。
    /// 快照版本不变时直接复用，所以 60fps 下没有字符串拼接开销。
    /// </summary>
    /// <summary>
    /// 2.1.8：按当前控件集合推进每个图层的 alpha（线性、入场 300ms / 离场 280ms）。
    /// 首次见到的图层直接就位（不在开场第一帧播一次「从黑里淡入」）。
    /// </summary>
    private void AdvanceLiveFades()
    {
        double nowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

        foreach (var layer in _config.Layers)
        {
            string id = layer.Id;
            double target = _config.IsLiveLayerVisible(id) ? 1.0 : 0.0;

            if (!_liveAlpha.TryGetValue(id, out double current))
            {
                _liveAlpha[id] = target;
                _liveFade.Remove(id);
                continue;
            }

            if (Math.Abs(current - target) < 0.001)
            {
                _liveAlpha[id] = target;
                _liveFade.Remove(id);
                continue;
            }

            if (!_liveFade.TryGetValue(id, out LiveFadeState? fade) || Math.Abs(fade.To - target) > 0.001)
            {
                fade = new LiveFadeState
                {
                    From = current,
                    To = target,
                    StartMs = nowMs,
                    DurationMs = target > current ? LiveFadeInMs : LiveFadeOutMs,
                };
                _liveFade[id] = fade;
            }

            double progress = (nowMs - fade.StartMs) / fade.DurationMs;
            if (progress >= 1)
            {
                _liveAlpha[id] = target;
                _liveFade.Remove(id);
            }
            else
            {
                _liveAlpha[id] = fade.From + (fade.To - fade.From) * Math.Clamp(progress, 0, 1);
            }
        }
    }

    /// <summary>2.1.8：live 驱动下的当前 alpha（没记录过就按可见性取 0/1）。</summary>
    private double LiveAlphaOf(string id)
        => _liveAlpha.TryGetValue(id, out double alpha)
            ? alpha
            : _config.IsLiveLayerVisible(id) ? 1.0 : 0.0;

    /// <summary>
    /// **摸金模式的图层过滤**（2026-11-01）：
    /// <list type="bullet">
    ///   <item>摸金模式（<see cref="OverlayConfig.LootMode"/> = true）→ **只允许**
    ///         <see cref="OverlayLayerKind.OpeningPanel"/>（「即将开始 / 技术暂停中」）与
    ///         <see cref="OverlayLayerKind.CurrentPlayerPanel"/>（「当前上场选手（摸金）」）两层；</item>
    ///   <item>普通模式 → **强制不渲染** <see cref="OverlayLayerKind.CurrentPlayerPanel"/>（即使它 Visible = true）。
    ///         摸金图层平时就躺在工程里等摸金模式，不能因为用户勾了「显示」就混进正常直播画面。</item>
    /// </list>
    /// <para>**编辑器预览不调用它**（<c>ignorePhase</c> 那条路要能编辑全部图层）。</para>
    /// </summary>
    private bool AllowsLayerKind(OverlayLayerKind kind)
        => _config.LootMode
            ? kind is OverlayLayerKind.OpeningPanel or OverlayLayerKind.CurrentPlayerPanel
                or OverlayLayerKind.LootScorePanel
            : kind is not (OverlayLayerKind.CurrentPlayerPanel or OverlayLayerKind.LootScorePanel);

    private void EnsureSignatures(OverlaySnapshotData snapshot)
    {
        // 1.0.43：元素配置变化不改变快照版本，所以额外比较元素配置的聚合版本；
        // 元素签名本身也进 BpPanel 的缓存 key（见 OverlayContentSignature）。
        // 1.0.69 P2：MapPanel 的地图元素同理（mapElements）。
        long bpElementsVersion = _config.BpElementsVersion;
        long mapElementsVersion = _config.MapElementsVersion;
        string liveOverlaySignature = _config.LiveSynthetic + "|" + _config.LiveCountdownText;
        if (_signatureVersion == snapshot.Version && _bpElementsVersion == bpElementsVersion
            && _mapElementsVersion == mapElementsVersion && _liveOverlaySignature == liveOverlaySignature)
        {
            return;
        }

        _signatureVersion = snapshot.Version;
        _bpElementsVersion = bpElementsVersion;
        _mapElementsVersion = mapElementsVersion;
        _liveOverlaySignature = liveOverlaySignature;
        _signatures.Clear();
        foreach (var kind in OverlayConfig.DefaultKinds)
            _signatures[kind] = OverlayContentSignature.For(kind, snapshot, _config.For(kind));
        _signatures[OverlayLayerKind.CustomImage] = string.Empty;
        // 2.1.6：这一层的「内容」= 合成控件种类 + 倒计时文字（其余配置由缓存 key 的 ImagePath / 尺寸管）。
        _signatures[OverlayLayerKind.OpeningPanel] = liveOverlaySignature + "|" +
            _signatures.GetValueOrDefault(OverlayLayerKind.OpeningPanel, string.Empty);
        // 2026-11-01（摸金）：这一层的「内容」= 当前上场选手名字 + 平台（设备图标靠它切换）。
        // 它不在 OverlayConfig.DefaultKinds 里（摸金模式才按需创建），所以在这里单独登记一次；
        // 名字 / 平台一变 → 快照版本变 → 这一行签名变 → 缓存 key 变 → 恰好重渲染这一层。
        string currentPlayerBg = _config.For(OverlayLayerKind.CurrentPlayerPanel)?.ImagePath is { Length: > 0 } ownBg
            ? ownBg
            : _config.For(OverlayLayerKind.ScoreHun)?.ImagePath ?? string.Empty;
        _signatures[OverlayLayerKind.CurrentPlayerPanel] =
            "loot:" + snapshot.CurrentPlayerName + "|" + snapshot.CurrentPlayerPlatform + "|bg:" + currentPlayerBg;
        string lootScoreBg = _config.For(OverlayLayerKind.LootScorePanel)?.ImagePath ?? string.Empty;
        _signatures[OverlayLayerKind.LootScorePanel] =
            "lootscore:" + snapshot.CurrentPlayerName + "|" + snapshot.CurrentLootScore + "|bg:" + lootScoreBg;
    }

    private readonly record struct OverlayCacheKey(
        string Id, OverlayLayerKind Kind, int Width, int Height, string ContentSignature, int FontVersion,
        int ThemeVersion, string ImagePath, int TeamNameFontSize);

    private sealed record CachedOverlay(OverlayCacheKey Key, OverlayBitmap Bitmap);

    /// <summary>
    /// 旧木纹/得分底图撤掉后的统一纯色底（用户指定）。
    /// 说明：用户给的是 `#C6633`（5 位十六进制，WPF/CSS 都不合法），这里按最常见的补零形式
    /// `#C66330` 处理。
    /// </summary>
    internal const string SolidLegacyBackground = "#C66330";

    /// <summary>设计画布宽（300，与「队伍二得分」同宽）。</summary>
    private const double CurrentPlayerDesignWidth = 300;

    /// <summary>设计画布高（105，与「队伍二得分」同高）。</summary>
    private const double CurrentPlayerDesignHeight = 105;

    // 2.3.0 用户参考图实测比例（571×325 的原图按像素量出来的相对位置）：
    //   标题：字高 ≈ 28% 面板高、垂直 8.6%~36.6%     → 设计 105 高时字号 ≈ 38
    //   第二行：字高 ≈ 24% 面板高、顶部 ≈ 55.7%       → 字号 ≈ 32
    //   选手名左边距 ≈ 11% 宽（设计 300 宽 ≈ 32）；图标左边 ≈ 64% 宽（≈ 192），图标 ≈ 24%~30% 高
    /// <summary>第一行「当前上场」的字号（设计稿像素；参考图：标题明显大于第二行）。</summary>
    private const double CurrentPlayerTitleFont = 38;

    /// <summary>第二行选手名的字号（设计稿像素；用户 2.3.0 二次调整：比上一版再小一点）。</summary>
    private const double CurrentPlayerNameFont = 26;

    /// <summary>第二行平台图标的边长（设计稿像素）。</summary>
    private const double CurrentPlayerIconSize = 30;

    /// <summary>选手名框最大宽（设计稿像素；超出按省略号）。</summary>
    private const double CurrentPlayerNameWidth = 170;

    /// <summary>名字与图标的间距（设计稿像素）。</summary>
    private const double CurrentPlayerIconGap = 10;

    /// <summary>第二行的**垂直中线**（设计稿像素；用户要求：整体下移，与标题中线对齐视觉重心）。</summary>
    private const double CurrentPlayerRowCenterY = 68;

    /// <summary>平台图标顶边 = 第二行中线 − 图标一半（保证与选手名中线对齐）。</summary>
    private const double CurrentPlayerIconTop = CurrentPlayerRowCenterY - CurrentPlayerIconSize / 2;

    /// <summary>
    /// **「当前上场选手（摸金）」图层**（2026-11-01，摸金模式专用）：一张牌子 = 标题 + 选手名 + 手机 / PC 图标。
    ///
    /// <para>底图：图层自己换过图就用它（控件编辑里可换），否则用内置 <c>scoreHun.png</c>
    /// —— 与「队伍二得分」**同一张底图**（<see cref="BuildTeamScore"/> 的默认背景）。</para>
    ///
    /// <para>内容：第一行「当前上场」（居中）；第二行左边选手名（空名字就画空文本，不跳版）、
    /// 右边平台图标。图标**始终画**（名字为空也画）—— 它表示"这局用手机 / PC"，与有没有填名字无关。
    /// 同时往 <c>_imageRuns</c> 登记一条探针（name = <c>FifthPersonaCurrentPlayerPlatform</c>，
    /// Subject = 平台中文名），自检据此断言图标真的画了。</para>
    ///
    /// <para>层的位置 / 尺寸由图层自己的 <see cref="OverlayLayer.Transform"/> 决定
    /// （默认复制「队伍二得分」：300×105），设计画布经 <see cref="OverlayCanvasMapper"/> 等比映射。</para>
    /// </summary>
    private void BuildCurrentPlayerPanel(Grid root, int width, int height, OverlaySnapshotData snapshot,
        OverlayLayer layer)
    {
        // 背景：本层自己换过图就用它；否则跟随「队伍二得分」当前底图；
        // 两者都没有时铺用户指定的纯色底（不再使用 scoreHun.png）。
        string? effectiveBackground = !string.IsNullOrWhiteSpace(layer.ImagePath)
            ? layer.ImagePath
            : _config.For(OverlayLayerKind.ScoreHun)?.ImagePath;
        BitmapImage? background = !string.IsNullOrWhiteSpace(effectiveBackground)
            ? OverlayImages.Load(effectiveBackground)
            : null;
        if (background != null) AddStretchedImage(root, width, height, background);
        else AddSolidBackground(root, width, height, SolidLegacyBackground);

        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height, CurrentPlayerDesignWidth, CurrentPlayerDesignHeight);
        // 用户 2.3.0 参考图：文字改成**黑色**（底图多为浅色木板 / 浅色自定义图，黑字对比度足够）。
        Brush ink = Brush("#000000");

        // 第一行：标题「当前上场」——参考图：字高约 28% 面板高、垂直中心略偏上，水平居中。
        AddText(canvas, mapper.Map(new Rect(0, 0, CurrentPlayerDesignWidth, 44)), "当前上场",
            mapper.Px(CurrentPlayerTitleFont), ink, FontWeights.Bold, TextAlignment.Center,
            centerVertically: true, name: "FifthPersonaCurrentPlayerTitle");

        // 第二行：选手名 + 手机/PC 图标作为**一个整体**——
        //   ① 整体下移、右移，让"名字 + 图标"的视觉中心对齐标题「当前上场」的中线（水平中心 x = 150）；
        //   ② 名字与图标的中线严格对齐；名字为空时只把图标居中。
        string playerName = snapshot.CurrentPlayerName ?? string.Empty;
        // +4 的安全余量：MeasureTeamNameWidth 含尾随空白，直接拿它当 TextBlock.Width 会被省略号截断。
        double nameWidth = Math.Min(CurrentPlayerNameWidth + 4,
            OverlayBpLayout.MeasureTeamNameWidth(playerName, CurrentPlayerNameFont) + 4);
        double measuredName = nameWidth;
        double groupWidth = measuredName > 0
            ? measuredName + CurrentPlayerIconGap + CurrentPlayerIconSize
            : CurrentPlayerIconSize;
        double groupLeft = (CurrentPlayerDesignWidth - groupWidth) / 2;
        double nameRowTop = CurrentPlayerRowCenterY - 26;

        AddText(canvas, mapper.Map(new Rect(groupLeft, nameRowTop,
                Math.Max(1, measuredName), 52)), playerName,
            mapper.Px(CurrentPlayerNameFont), ink, FontWeights.Bold, TextAlignment.Left,
            centerVertically: true, name: "FifthPersonaCurrentPlayerName");

        LootPlayerPlatform platform = snapshot.CurrentPlayerPlatform;
        string asset = platform.PanelIconAssetName();
        double iconLeft = measuredName > 0
            ? groupLeft + measuredName + CurrentPlayerIconGap
            : groupLeft;
        Rect iconRect = mapper.Map(new Rect(iconLeft, CurrentPlayerIconTop,
            CurrentPlayerIconSize, CurrentPlayerIconSize));

        if (OverlayAssets.Get(asset) is { } icon)
        {
            AddStretchedImageRect(canvas, iconRect, icon);
            _imageRuns?.Add(new OverlayImageRun("FifthPersonaCurrentPlayerPlatform", Stretch.Fill,
                new Int32Rect(0, 0, icon.PixelWidth, icon.PixelHeight), icon.PixelWidth, icon.PixelHeight,
                iconRect, true, iconRect, asset, platform.Label()));
        }
    }

    /// <summary>
    /// **摸金赛后数据专属控件**：551×216 背景图 + 黑色大字：
    /// 「本场得分」/「选手：得分」。
    /// </summary>
    private void BuildLootScorePanel(Grid root, int width, int height,
        OverlaySnapshotData snapshot, OverlayLayer layer)
    {
        BitmapImage? background = layer.ImagePath is { Length: > 0 }
            ? OverlayImages.Load(layer.ImagePath)
            : null;
        if (background != null) AddStretchedImage(root, width, height, background);
        else AddSolidBackground(root, width, height, SolidLegacyBackground);

        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height, 551, 216);
        Brush ink = Brush("#000000");

        AddText(canvas, mapper.Map(new Rect(0, 20, 551, 78)), "本场得分",
            mapper.Px(58), ink, FontWeights.Bold, TextAlignment.Center,
            centerVertically: true, name: "FifthPersonaLootScoreTitle");

        string player = string.IsNullOrWhiteSpace(snapshot.CurrentPlayerName)
            ? "选手"
            : snapshot.CurrentPlayerName.Trim();
        string score = snapshot.CurrentLootScore?.ToString(CultureInfo.InvariantCulture) ?? "得分";
        AddText(canvas, mapper.Map(new Rect(0, 104, 551, 76)), $"{player}：{score}",
            mapper.Px(44), ink, FontWeights.Bold, TextAlignment.Center,
            centerVertically: true, name: "FifthPersonaLootScoreText");
    }

    /// <summary>
    /// **「即将开始 / 技术暂停中」图层**（2.1.6，用户 m15059：「这是个控件，放进控件编辑里」）。
    /// 尺寸 / 位置取图层自己的 <see cref="OverlayLayer.Transform"/>（默认 520×182 贴左上角），
    /// 字号按图层高度等比缩放 —— 在控件编辑里拉大拉小，字也跟着放大缩小。
    /// 内容由「流与控件控制」决定：开场段 =「即将开始」+ 倒计时，紧急终止 =「技术暂停中」；
    /// 编辑器预览 / 阶段预览（LiveSynthetic = None）按「即将开始 + 倒计时占位」画，方便摆位。
    /// </summary>
    private void BuildOpeningPanel(Grid root, int width, int height, OverlayLayer layer)
    {
        Canvas canvas = NewCanvas(root, width, height);
        var panel = new Rect(0, 0, width, height);

        // 底板：图层自己换过图就用它；否则铺用户指定的纯色底（不再使用 scoreSur.png）。
        if (layer.ImagePath is { Length: > 0 } && OverlayAssets.Get(layer.ImagePath) is { } custom)
        {
            AddStretchedImageRect(canvas, panel, custom);
        }
        else
        {
            AddBand(canvas, panel, SolidLegacyBackground, 0);
        }

        // 字号按图层高度缩放（旧实现 182 高 ≈ 44 / 84 / 64 号字）。
        double scale = height / 182.0;
        Brush ink = Brush("#FF1E1710");

        if (_config.LiveSynthetic == LiveControlSynthetic.TechPause)
        {
            AddText(canvas, panel, "技术暂停中", 64 * scale, ink, FontWeights.Bold, TextAlignment.Center,
                centerVertically: true, name: "FifthPersonaLiveTechPause");
            return;
        }

        string countdownText = string.IsNullOrWhiteSpace(_config.LiveCountdownText) ? "05:00" : _config.LiveCountdownText;
        // 2.2.1（用户：归零后不再跳动，保持「即将开始 00:00」，然后整块控件一起渐隐）：
        // 00:00 也照常画标题 + 数字；"整块淡出"由 MainWindow 驱动 `LiveSyntheticFade`（乘在合成 alpha 上），
        // 这里不再撤数字 / 改透明度。
        AddText(canvas, new Rect(0, height * 0.10, width, height * 0.29),
            "即将开始", 44 * scale, ink, FontWeights.Bold, TextAlignment.Center,
            centerVertically: true, name: "FifthPersonaLiveOpeningTitle");

        AddText(canvas, new Rect(0, height * 0.37, width, height * 0.53),
            countdownText, 84 * scale, ink, FontWeights.Bold, TextAlignment.Center,
            centerVertically: true, name: "FifthPersonaLiveOpeningCountdown");
    }

    private OverlayBitmap RenderLayer(OverlayLayer layer, int width, int height, OverlaySnapshotData snapshot)
    {
        _texts = new List<string>(24);
        _textRuns = new List<OverlayTextRun>(24);
        _imageRuns = new List<OverlayImageRun>(16);
        _mapCards = new List<OverlayMapCardRun>(OverlayMapV2Layout.CardCount);
        _banStrips = new List<OverlayBanStripRun>(2);
        _pickBackdrops = new List<OverlayPickBackdropRun>(PickSlotCount);
        _elementBackgrounds = new List<OverlayElementBackgroundRun>(16);
        _pulseRuns = new List<OverlayPulseRun>(4);
        try
        {
            Grid root = BuildVisualTree(layer, width, height, snapshot);
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();

            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(root);
            var pixels = new byte[width * height * 4];
            target.CopyPixels(pixels, width * 4, 0);
            _renderedTexts[layer.Id] = _texts.ToArray();
            _renderedTextRuns[layer.Id] = _textRuns.ToArray();
            _renderedImageRuns[layer.Id] = _imageRuns.ToArray();
            _renderedMapCards[layer.Id] = _mapCards.ToArray();
            _renderedBanStrips[layer.Id] = _banStrips?.ToArray() ?? Array.Empty<OverlayBanStripRun>();
            _renderedPickBackdrops[layer.Id] = _pickBackdrops.ToArray();
            _renderedElementBackgrounds[layer.Id] = _elementBackgrounds.ToArray();
            _renderedPulses[layer.Id] = _pulseRuns.ToArray();
            return new OverlayBitmap(width, height, pixels);
        }
        finally
        {
            _texts = null;
            _textRuns = null;
            _imageRuns = null;
            _mapCards = null;
            _banStrips = null;
            _pickBackdrops = null;
            _elementBackgrounds = null;
            _pulseRuns = null;
        }
    }

    private Grid BuildVisualTree(OverlayLayer layer, int width, int height, OverlaySnapshotData snapshot)
    {
        var root = new Grid
        {
            Width = width,
            Height = height,
            ClipToBounds = true,
            Background = Brushes.Transparent,
        };
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);

        switch (layer.Kind)
        {
            case OverlayLayerKind.BpPanel:
                BuildBpPanel(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.ScoreGlobal:
                BuildScoreGlobal(root, width, height, snapshot);
                break;
            case OverlayLayerKind.ScoreSur:
                // 1.0.79：这两个层改成「队伍一得分 / 队伍二得分」，背景只认用户自己上传的图
                // （不再铺 scoreSur.png 皮肤，皮肤右侧的队徽 + 蓝底已去掉）。
                // 1.0.81（用户改口）：队伍一 = 求生者阵营那支队、固定左牌；队伍二 = 监管者阵营那支队、固定右牌。
                BuildTeamScore(root, width, height, snapshot, layer, PlayerCamp.Sur, mirrored: false);
                break;
            case OverlayLayerKind.ScoreHun:
                BuildTeamScore(root, width, height, snapshot, layer, PlayerCamp.Hun, mirrored: true);
                break;
            case OverlayLayerKind.MapPanel:
                BuildMapPanel(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.BpOverview:
                BuildBpOverview(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.CutScene:
                BuildCutScene(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.OpeningPanel:
                // 2.1.6（用户 m15059）：「即将开始 / 技术暂停中」按图层矩形画，位置 / 大小由控件编辑决定。
                BuildOpeningPanel(root, width, height, layer);
                break;
            case OverlayLayerKind.CurrentPlayerPanel:
                // 2026-11-01（摸金模式）：「当前上场」+ 选手名 + 手机 / PC 图标；底图沿用「队伍二得分」。
                BuildCurrentPlayerPanel(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.LootScorePanel:
                BuildLootScorePanel(root, width, height, snapshot, layer);
                break;
            case OverlayLayerKind.CustomImage:
                BuildCustomImage(root, width, height, layer);
                break;
            default:
                BuildPlaceholder(root, width, height, null, layer.DisplayName, layer);
                break;
        }

        return root;
    }

    // ---------------------------------------------------------------- BpPanel（A1）

    /// <summary>
    /// **BpPanel：完全按用户提供的真实比赛截图（1920×1080）重排**（1.0.34）。
    ///
    /// <para>画的东西与截图逐块对应：左上 3 行 × 4 格求生全局禁用 / 右上 3 行 × 1 格监管全局禁用
    /// （GAME1/2/3 小标签在行上方 + 已用格画角色图 + 还没开始的局画锁）、左下 **4 个当前 ban 格**、
    /// 右下 **2 个当前 ban 格**（1.0.39，均为 72×72；1.0.42 整组右对齐到 1906）、底部 4 张求生立绘（x 0–744，每张 186 宽，y 815–1035）+ 立绘下方居中的
    /// 选手 ID（中心 1065）、底部中央 x 744–1150 / y 815–1075 的紧凑比分带
    /// （地图名 / **两队总小分** / 阶段 / 队名 / **当前 BO 小分** / **过去 BO 战果 W·D**）、
    /// 底部右侧监管大立绘（1.0.42：x 1150–1920 贴右，y 815–1035）+ 选手 ID（中心 1535）。</para>
    ///
    /// <para>**不画**（用户明确要求）：队徽 / logo、中间的大号倒计时数字、画面正中的灰色大带、
    /// 任何内部调试文字（1.0.34 之前这里画的 "第n局 · BO3 · 进行中"、槽位计划、全局禁用用量全删了）。
    /// 不再整张铺 <c>bp.png</c> 皮肤（那张图自带上一版的占位方块与地图底图，会和截图布局打架）；
    /// 1.0.53 只把底部 pick 展示框对应的面板段裁出来做背景，再叠队伍主题色渐变，见
    /// <see cref="AddPickBackdrop"/>。</para>
    /// </summary>
    private void BuildBpPanel(Grid root, int width, int height, OverlaySnapshotData snapshot, OverlayLayer layer)
    {
        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height, OverlayBpLayout.DesignWidth,
            OverlayBpLayout.DesignHeight);

        OverlayTeamInfo survivorTeam = snapshot.TeamForCamp(PlayerCamp.Sur);
        OverlayTeamInfo hunterTeam = snapshot.TeamForCamp(PlayerCamp.Hun);
        OverlaySlotPlan plan = snapshot.SlotPlan;

        // 1.0.43：每个可显示单元的 Rect / 字号 / 显隐都从 layer.BpElements 取 ——
        // OverlayBpLayout 的常量只作为默认值来源（旧工程缺配置 → 与 1.0.42 渲染一致）。
        AddGlobalBanRows(canvas, mapper, snapshot, survivorTeam, PlayerCamp.Sur, layer, BpElementKind.GlobalBanSur);
        AddGlobalBanRows(canvas, mapper, snapshot, hunterTeam, PlayerCamp.Hun, layer, BpElementKind.GlobalBanHun);
        AddCurrentBanStrip(canvas, mapper, snapshot, plan, layer);
        AddSurvivorPicks(canvas, mapper, snapshot, plan, layer);
        AddHunterPick(canvas, mapper, snapshot, plan, layer);
        AddScoreBand(canvas, mapper, snapshot, survivorTeam, hunterTeam, layer);
    }

    /// <summary>元素文字字号：0 = 用默认值（<paramref name="fallback"/>）。BpPanel / MapPanel 通用。</summary>
    private static double ElementFont(IOverlayElement element, double fallback)
        => element.UsesDefaultFontSize ? fallback : element.FontSize;

    /// <summary>同一族元素连续编号（SurvivorPick0..3 / SurvivorId0..3 / SurvivorBan0..3 / HunterBan0..1）。</summary>
    private static BpElementKind KindAt(BpElementKind first, int offset)
        => (BpElementKind)((int)first + offset);

    /// <summary>
    /// 一片全局禁用格（左上求生 3×4 / 右上监管 3×1）：
    /// 每行一个 <c>GAME{n}</c> 标签；格子按 **(局号, 槽位号)** 从快照里取角色图；
    /// **还没开始的局**（局号 &gt; 当前局）的空格子画 <c>GlobalBanLock.png</c> 锁（截图里也是这样）。
    ///
    /// <para>1.0.43：整组作为一个元素（<paramref name="elementKind"/> = GlobalBanSur / GlobalBanHun），
    /// Rect 的左上角 / 宽高按比例映射组内格子与标签；默认 Rect = 1.0.42 的组包围盒，所以渲染不变。
    /// GAME 标签字号 22（A 段：18 → 22），标签框 24 高、贴在本行格子上沿。</para>
    /// </summary>
    private void AddGlobalBanRows(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlayTeamInfo team, PlayerCamp camp, OverlayLayer layer, BpElementKind elementKind)
    {
        BpElement group = layer.GetBpElement(elementKind);
        if (!group.Visible) return;

        // 1.0.69 P2：整组元素自己的背景（在组内所有格子 / 标签之下）。
        AddElementBackground(canvas, mapper.Map(group.Rect), group);

        bool survivor = camp == PlayerCamp.Sur;
        int columns = survivor ? OverlayBpLayout.SurvivorGlobalBanColumns : OverlayBpLayout.HunterGlobalBanColumns;
        IReadOnlyList<Rect> slots = survivor
            ? OverlayBpLayout.SurvivorGlobalBanSlots
            : OverlayBpLayout.HunterGlobalBanSlots;
        OverlayGlobalBanInfo? info = snapshot.GlobalBansFor(team.Index, camp);

        // 组内偏移 = 设计坐标相对默认组包围盒，再按当前 Rect 的宽高比例缩放（默认 1:1）。
        Rect defaultGroup = BpElement.DefaultRect(elementKind);
        double scaleX = group.Rect.Width / Math.Max(1, defaultGroup.Width);
        double scaleY = group.Rect.Height / Math.Max(1, defaultGroup.Height);
        double labelScale = Math.Min(scaleX, scaleY);
        Rect Group(Rect design, bool label = false)
        {
            double width = label ? design.Width * labelScale : design.Width * scaleX;
            double height = design.Height * scaleY;
            return new Rect(
                group.Rect.X + (design.X - defaultGroup.X) * scaleX,
                group.Rect.Y + (design.Y - defaultGroup.Y) * scaleY,
                Math.Max(1, width), Math.Max(1, height));
        }

        for (int row = 0; row < OverlayBpLayout.GlobalBanRowCount; row++)
        {
            int game = row + 1;
            Rect label = Group(survivor
                ? OverlayBpLayout.SurvivorGlobalBanLabel(row)
                : OverlayBpLayout.HunterGlobalBanLabel(row), label: true);
            AddText(canvas, mapper.Map(label), "GAME" + game.ToString(CultureInfo.InvariantCulture),
                mapper.Px(Math.Max(8, OverlayBpLayout.GameLabelFont * labelScale)),
                Brush("#F2F5F8"), FontWeights.Bold,
                TextAlignment.Left, name: "FifthPersonaGameLabel", centerVertically: true);

            IReadOnlyList<OverlayGlobalBanEntry> entries = info?.EntriesOfGame(game)
                                                            ?? Array.Empty<OverlayGlobalBanEntry>();
            // 参考截图里：已经打完的局显示角色、当前局与后面的局画锁（当前局的禁用要等这局结束才公开）。
            bool notStarted = game >= snapshot.CurrentGame;
            for (int column = 0; column < columns; column++)
            {
                Rect design = Group(slots[row * columns + column]);
                OverlayGlobalBanEntry? entry = survivor
                    ? entries.FirstOrDefault(item => item.SlotNumber == column)
                    : entries.FirstOrDefault();
                AddBanCell(canvas, mapper, design, entry?.Name, camp, snapshot, locked: entry == null && notStarted);
            }
        }
    }

    /// <summary>
    /// 当前半场的 ban 格（1.0.39）：左（求生侧）**4 格 72×72** / 右（监管侧）**2 格 72×72**。
    /// 规则在这个半场要求的槽位（<see cref="OverlaySlotPlan.CountOf"/>）以外、以及本半场没有该动作的槽位，
    /// 画一条与边框同色的斜线 = "此位不用"；要求范围内但还没填的空槽只画空边框（/ pickingBorder），两者可区分。
    ///
    /// <para>1.0.43：每一格是一个独立元素（SurvivorBan0..3 / HunterBan0..1），
    /// <c>pickingBorder</c> 跟着对应槽位元素走（不单独配置）。</para>
    /// </summary>
    private void AddCurrentBanStrip(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlaySlotPlan plan, OverlayLayer layer)
    {
        // 2.3.1（用户）：格数 = 本半场实际 ban 总数（本局 BP 设置覆盖规则后的槽位数）。
        int survivorBanCells = Math.Clamp(plan.CountOf(OverlaySlotArea.SurvivorBan), 0, 64);
        int hunterBanCells = Math.Clamp(plan.CountOf(OverlaySlotArea.HunterBan), 0, 64);
        AddBanStrip(canvas, mapper, snapshot, layer, PlayerCamp.Sur, snapshot.SurvivorBans,
            BpElementKind.SurvivorBan0, survivorBanCells,
            PickingIndexFor(plan, OverlaySlotArea.SurvivorBan, layer));

        AddBanStrip(canvas, mapper, snapshot, layer, PlayerCamp.Hun, snapshot.HunterBans,
            BpElementKind.HunterBan0, hunterBanCells,
            PickingIndexFor(plan, OverlaySlotArea.HunterBan, layer));
    }

    private void AddBanStrip(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlayLayer layer, PlayerCamp camp, IReadOnlyList<OverlayChoiceInfo> choices,
        BpElementKind firstKind, int cells, int pickingIndex)
    {
        // 空槽必须占位：不能把后面的角色往前压。这里保留每个槽的原始顺序，
        // 空名字就画空槽；否则第 1 格留空时，第 2 格的角色会顶到第 1 格。
        List<string> names = choices
            .Select(choice => string.IsNullOrWhiteSpace(choice.Name) ? string.Empty : choice.Name.Trim())
            .ToList();
        var stripRects = new List<Rect>(cells);

        for (int i = 0; i < cells; i++)
        {
            // 前 4 / 2 格继续用元素配置（默认位置与旧版一致）；多出来的格用动态默认样式。
            bool configured = i < (camp == PlayerCamp.Sur
                ? OverlayBpLayout.SurvivorBanCellCount
                : OverlayBpLayout.HunterBanCellCount);
            BpElement? element = configured ? layer.GetBpElement(KindAt(firstKind, i)) : null;
            if (element != null && !element.Visible) continue;

            int fixedCells = camp == PlayerCamp.Sur
                ? OverlayBpLayout.SurvivorBanCellCount
                : OverlayBpLayout.HunterBanCellCount;
            bool dynamicLayout = cells > fixedCells;
            Rect design = (!dynamicLayout && element != null)
                ? element.Rect
                : (camp == PlayerCamp.Sur
                    ? OverlayBpLayout.SurvivorBanSlotDynamic(i, cells)
                    : OverlayBpLayout.HunterBanSlotDynamic(i, cells));
            string? name = i < names.Count ? names[i] : null;
            if (element != null) AddElementBackground(canvas, mapper.Map(design), element);
            stripRects.Add(mapper.Map(design));
            AddBanCell(canvas, mapper, design, name, camp, snapshot, locked: false, unused: false);
            if (pickingIndex == i)
                AddPickingBorder(mapper.Map(design),
                    (camp == PlayerCamp.Sur ? "survivorBan:" : "hunterBan:") + i.ToString(CultureInfo.InvariantCulture));
        }

        _banStrips?.Add(new OverlayBanStripRun(camp, names.ToArray(), stripRects.ToArray()));
    }

    /// <summary>
    /// 一个 ban 格：半透明底 + 1px 细边（圆角 7）+ 角色图的**灰阶**版本（1.0.41，Rec.601、保留 alpha；
    /// 不再叠 <c>#73000000</c> 灰罩）；未使用槽位画同色斜线；只有全局禁用还没开始的局才画锁。
    /// </summary>
    private void AddBanCell(Canvas canvas, OverlayCanvasMapper mapper, Rect design, string? name, PlayerCamp camp,
        OverlaySnapshotData snapshot, bool locked, bool unused = false)
    {
        Rect slot = mapper.Map(design);
        AddBand(canvas, slot, OverlayBpLayout.BanCellFill, 7, OverlayBpLayout.BanCellBorder);
        if (!string.IsNullOrWhiteSpace(name))
        {
            ImageSource? image = OverlayPoolImages.Load(snapshot.ImageFor(camp, name), DecodeWidth(slot.Width));
            ImageSource? gray = OverlayGrayscale.Of(image) ?? image;
            AddFittedImage(canvas, Inset(slot, 2), gray, OverlayImageAnchor.TopCenter,
                "FifthPersonaBanImage");
        }
        else if (locked)
        {
            AddOverlayImage(canvas, slot, "GlobalBanLock.png", "FifthPersonaGlobalBanLock");
        }

        if (unused) AddUnusedDiagonal(canvas, mapper, slot);
    }

    /// <summary>未使用槽位的斜线（左上 → 右下，2px，颜色与边框完全一致 #59FFFFFF）。</summary>
    private void AddUnusedDiagonal(Canvas canvas, OverlayCanvasMapper mapper, Rect slot)
    {
        double inset = mapper.Px(OverlayBpLayout.BanUnusedInset);
        var line = new System.Windows.Shapes.Line
        {
            X1 = slot.X + inset,
            Y1 = slot.Y + inset,
            X2 = slot.X + slot.Width - inset,
            Y2 = slot.Y + slot.Height - inset,
            Stroke = Brush(OverlayBpLayout.BanCellBorder),
            StrokeThickness = Math.Max(1, mapper.Px(OverlayBpLayout.BanUnusedLineWidth)),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(line, 0);
        Canvas.SetTop(line, 0);
        canvas.Children.Add(line);
    }

    /// <summary>
    /// 底部 4 张求生立绘 + 立绘**下方居中**的选手 ID（角色图来自池子，ID 来自快照投影）。
    /// 1.0.47：**格子位置固定 = 上场顺序**（第 i 格 = on-field 第 i 名求生者）。
    /// <list type="bullet">
    ///   <item>ID 从选人一开始就显示（来自 on-field 名单；确认前后不变），空位不写占位文字；</item>
    ///   <item>立绘：未确认 / 归属没填满 = 选择顺序；确认且齐全 = 该位置选手分到的角色
    ///         （顺序由 <see cref="OverlaySnapshotData.SurvivorPickSlots"/> 投影，渲染器不自己排）；</item>
    ///   <item>**不画角色名** —— 立绘下方只有 ID。</item>
    /// </list>
    /// 每张立绘 / 每个 ID 都是独立元素（SurvivorPick0..3 / SurvivorId0..3），
    /// <c>pickingBorder</c> 跟着对应的立绘槽位（不单独配置）。
    /// </summary>
    private void AddSurvivorPicks(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlaySlotPlan plan, OverlayLayer layer)
    {
        // 1.0.47：格子位置固定 = 上场顺序；每格的内容（立绘角色 + 选手 ID）全部由快照投影，
        // 渲染器只按 i 取第 i 格 —— 确认 / 未确认的排序差异都在投影里（含 ID 一直显示）。
        IReadOnlyList<OverlayPickSlot> picks = snapshot.SurvivorPickSlots;
        int picking = PickingIndexFor(plan, OverlaySlotArea.SurvivorPick, layer);
        // 求生角色分配阶段：4 个立绘框同时登记呼吸项（共用同一 alpha，天然同步）。
        bool pulseAllSurvivorPicks = snapshot.CurrentAction == MatchStepAction.DistributeChara;
        var ids = new List<(Rect Rect, BpElement Element, string Text)>(4);

        for (int i = 0; i < 4; i++)
        {
            BpElement pick = layer.GetBpElement(KindAt(BpElementKind.SurvivorPick0, i));
            if (pick.Visible)
            {
                Rect slot = mapper.Map(pick.Rect);
                AddElementBackground(canvas, slot, pick);
                AddPlayerPortrait(canvas, slot, snapshot,
                    i < picks.Count ? picks[i].CharacterName : null, PlayerCamp.Sur,
                    "FifthPersonaSurvivorPick", i);
                if (pulseAllSurvivorPicks || picking == i)
                    AddPickingBorder(slot, "survivorPick:" + i.ToString(CultureInfo.InvariantCulture));
            }

            BpElement id = layer.GetBpElement(KindAt(BpElementKind.SurvivorId0, i));
            if (!id.Visible) continue;
            ids.Add((mapper.Map(id.Rect), id, i < picks.Count ? picks[i].PlayerId : string.Empty));
        }

        // 1.0.75：先画每个 ID 元素自己的背景（向上延伸到立绘底边 IdStripTop，用户只设了各 ID 的图时
        // 1035–1049 那条缝也不露黑），再画整条「求生ID底条」，最后画 ID 文字 ——
        // 于是底条上的图铺满 0–744 一次（不再被 4 个 ID 元素各铺一遍），而 4 个 ID 的文字仍在最上层。
        foreach (var entry in ids)
        {
            AddElementBackground(canvas, ExpandUpToIdStripTop(mapper, entry.Rect), entry.Element);
        }

        BpElement band = layer.GetBpElement(BpElementKind.SurvivorIdBand);
        if (band.Visible) AddElementBackground(canvas, mapper.Map(band.Rect), band);
        foreach (var entry in ids)
        {
            AddPlayerId(canvas, entry.Rect, entry.Text,
                mapper.Px(ElementFont(entry.Element, OverlayBpLayout.PlayerIdFont)), "FifthPersonaSurvivorId",
                entry.Element.TextColor);
        }

        // 1.0.75：4 张立绘之间补回白线（用户要求；之前是皮肤 bp.png 里烧进去的分隔线，1.0.59 裁切规则会跳过它）。
        AddSurvivorSeparators(canvas, mapper, layer);
    }

    /// <summary>
    /// 1.0.75：ID 元素的背景向上延伸到立绘底边（<see cref="OverlayBpLayout.IdStripTop"/>），
    /// 这样用户只在 4 个求生 ID / 监管 ID 元素上各设一张图时，立绘下方 1035–1049 那条缝也不会露黑。
    /// 只扩背景的绘制矩形，ID 文字仍按原矩形居中（位置不变）。
    /// </summary>
    private static Rect ExpandUpToIdStripTop(OverlayCanvasMapper mapper, Rect rect)
    {
        double top = mapper.Map(new Rect(0, OverlayBpLayout.IdStripTop, 1, 1)).Y;
        if (rect.Y <= top) return rect;
        return new Rect(rect.X, top, rect.Width, rect.Bottom - top);
    }

    /// <summary>
    /// 1.0.75：相邻求生立绘之间的**白色分隔线**。以「都可见、且确实相邻」的 SurvivorPick 元素为准
    /// （线以左侧那格的右边界为中心、高度 = 该格立绘高度），所以拖动 / 缩放元素时线跟着走；
    /// 某一格被隐藏，或用户把格子拖开留出空隙，就不画那条线（不会在空地上拉一条孤立白线）。
    /// 线只覆盖立绘高度，不压到下方的选手 ID 带。
    /// </summary>
    private void AddSurvivorSeparators(Canvas canvas, OverlayCanvasMapper mapper, OverlayLayer layer)
    {
        var slots = new List<Rect>(4);
        for (int i = 0; i < 4; i++)
        {
            BpElement pick = layer.GetBpElement(KindAt(BpElementKind.SurvivorPick0, i));
            if (pick.Visible) slots.Add(mapper.Map(pick.Rect));
        }

        slots.Sort((a, b) => a.X.CompareTo(b.X));
        double width = Math.Max(1, Math.Round(mapper.Px(OverlayBpLayout.SurvivorSeparatorWidth)));
        double maxGap = mapper.Px(OverlayBpLayout.SurvivorSeparatorWidth * 3);
        for (int i = 0; i + 1 < slots.Count; i++)
        {
            Rect left = slots[i];
            if (slots[i + 1].X - left.Right > maxGap) continue;
            var line = new System.Windows.Shapes.Rectangle
            {
                Width = width,
                Height = left.Height,
                Fill = Brush("#E6FFFFFF"),
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(line, left.Right - width / 2.0);
            Canvas.SetTop(line, left.Y);
            canvas.Children.Add(line);
        }
    }

    /// <summary>底部右侧监管大立绘（770×220，贴右边缘）+ 立绘下方居中的选手 ID（1.0.43：独立元素）。</summary>
    private void AddHunterPick(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlaySlotPlan plan, OverlayLayer layer)
    {
        OverlayLineupPlayer? hunter = snapshot.Lineup.FirstOrDefault(player => player.Camp == PlayerCamp.Hun);
        if (hunter == null && snapshot.HunterPicks.Count > 0)
        {
            hunter = new OverlayLineupPlayer(string.Empty, PlayerCamp.Hun, snapshot.HunterPicks[0].Name,
                Array.Empty<int>());
        }

        BpElement pick = layer.GetBpElement(BpElementKind.HunterPick);
        if (pick.Visible)
        {
            Rect slot = mapper.Map(pick.Rect);
            AddElementBackground(canvas, slot, pick);
            AddPlayerPortrait(canvas, slot, snapshot, hunter?.CharacterName, PlayerCamp.Hun,
                "FifthPersonaHunterPick", 0);
            if (PickingIndexFor(plan, OverlaySlotArea.HunterPick, layer) == 0)
                AddPickingBorder(slot, "hunterPick");
        }

        BpElement id = layer.GetBpElement(BpElementKind.HunterId);
        Rect idRect = mapper.Map(id.Rect);
        // 1.0.75：先画监管 ID 元素自己的背景，再画整条「监管ID底条」（含立绘下方那条缝），最后画 ID 文字 ——
        // 与求生侧同一顺序，所以底条上的图不会被 ID 元素背景盖住，ID 文字仍在最上层。
        if (id.Visible) AddElementBackground(canvas, ExpandUpToIdStripTop(mapper, idRect), id);
        BpElement band = layer.GetBpElement(BpElementKind.HunterIdBand);
        if (band.Visible) AddElementBackground(canvas, mapper.Map(band.Rect), band);
        if (id.Visible)
        {
            AddPlayerId(canvas, idRect, hunter?.PlayerId,
                mapper.Px(ElementFont(id, OverlayBpLayout.PlayerIdFont)), "FifthPersonaHunterId",
                id.TextColor);
        }
    }

    /// <summary>
    /// 一张选手立绘：**bp.png 原背景** + **队伍主题色渐变** + 角色图 + 最后画的细边（1.0.53）。
    ///
    /// <para>图层顺序（从下到上）= 背景 → 渐变 → 立绘 → 外框；所以立绘不透明处的像素完全由角色图决定，
    /// 渐变只出现在立绘的透明区 / 两侧留白。背景与渐变都走 7px 圆角，和原 <c>AddBand</c> 的槽一致。</para>
    ///
    /// <para>1.0.45：**优先全身立绘**（只取源图上 3/4、宽度不变）→ <c>Stretch=Uniform</c> 居中；
    /// 没有立绘 / 文件缺失时回退旧图标（整图）。求生 pick / 监管 pick 都是；ban 位不调用这里。</para>
    /// </summary>
    private void AddPlayerPortrait(Canvas canvas, Rect slot, OverlaySnapshotData snapshot, string? character,
        PlayerCamp camp, string name, int pickIndex)
    {
        OverlayTeamInfo team = snapshot.TeamForPickBackground(camp);
        OverlayPickBackdropRun backdrop = AddPickBackdrop(canvas, slot, camp, pickIndex, team);

        int portraitIndex = -1;
        if (!string.IsNullOrWhiteSpace(character))
        {
            // 1.0.45（用户要求）：**角色选择**优先用全身立绘 —— 源图取上 3/4（CroppedBitmap，透明底保留），
            // 再 Uniform 等比放进展示框、水平 + 垂直居中；没有立绘 / 文件缺失 / 解码失败 → 回退旧图标（整图）。
            string? fullPath = snapshot.FullImageFor(camp, character);
            // 2.1.7：立绘不按槽位缩放解码（自检按原图像素断言裁切/包围盒），内存由缓存预算兜底。
            ImageSource? full = OverlayPoolImages.Load(fullPath);
            if (full != null)
            {
                // 2.2.5（用户要求）：女王蜂 / 牙医在 **BP 主面板**改裁内容上 1/2 + 强制占满框高；
                // 其余角色、以及转场 / 赛后数据里的同名角色都保持 3/5 常规口径。
                bool overrideActive = OverlayPortraitOverrides.TryGetBpMainPanel(character, camp,
                    out double overrideRatio, out bool overrideFillHeight);
                portraitIndex = AddPickPortrait(canvas, slot, full, name, camp,
                    sourcePath: fullPath, subject: character,
                    cropRatio: overrideActive ? overrideRatio : null,
                    fillFrameHeight: overrideActive && overrideFillHeight);
            }
            else
            {
                string? iconPath = snapshot.ImageFor(camp, character);
                portraitIndex = AddPickPortrait(canvas, slot, OverlayPoolImages.Load(iconPath), name, camp,
                    portraitCrop: false, sourcePath: iconPath, subject: character);
            }
        }

        // 1.0.57（用户要求）：pick 槽**不再画任何白色描边**（bp.png 里的白边也通过 SourceInset 跳过）。
        int outlineIndex = -1;
        _pickBackdrops?.Add(backdrop with { PortraitIndex = portraitIndex, OutlineIndex = outlineIndex });
    }

    /// <summary>
    /// **pick 槽的背景 / 渐变（1.0.53）**：先铺从 bp.png 裁出来的原面板（Fill，7px 圆角），
    /// 再叠从上透明的队伍主题色渐变；两层都在立绘之前加入 canvas。
    /// 素材缺失时退回原来的 <c>#66000000</c> 暗底（仍加渐变），保证槽位不会变透明。
    /// </summary>
    private OverlayPickBackdropRun AddPickBackdrop(Canvas canvas, Rect slot, PlayerCamp camp,
        int pickIndex, OverlayTeamInfo team)
    {
        Int32Rect sourceRect = OverlayPickBackdrop.SourceRect(camp, pickIndex);
        BitmapSource? backgroundSource = OverlayPickBackdrop.BackgroundImage(sourceRect);
        if (backgroundSource != null)
        {
            double width = Math.Max(1, slot.Width);
            double height = Math.Max(1, slot.Height);
            var background = new Image
            {
                Source = backgroundSource,
                Width = width,
                Height = height,
                Stretch = Stretch.Fill,
                Clip = new RectangleGeometry(new Rect(0, 0, width, height)),
                IsHitTestVisible = false,
            };
            RenderOptions.SetBitmapScalingMode(background, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(background, slot.X);
            Canvas.SetTop(background, slot.Y);
            canvas.Children.Add(background);
        }
        else
        {
            AddBand(canvas, slot, "#66000000", OverlayPickBackdrop.CornerRadius);
        }

        int backgroundIndex = canvas.Children.Count - 1;
        var gradient = new Border
        {
            Width = Math.Max(1, slot.Width),
            Height = Math.Max(1, slot.Height),
            Background = OverlayPickBackdrop.GradientBrush(team.ThemeColor, camp),
            CornerRadius = new CornerRadius(OverlayPickBackdrop.CornerRadius),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(gradient, slot.X);
        Canvas.SetTop(gradient, slot.Y);
        canvas.Children.Add(gradient);

        int gradientIndex = canvas.Children.Count - 1;
        return new OverlayPickBackdropRun("FifthPersonaPickBackdrop", pickIndex, camp, team.ThemeColor,
            slot, sourceRect, OverlayPickBackdrop.TopColor(team.ThemeColor, camp),
            OverlayPickBackdrop.BottomColor(team.ThemeColor, camp), new Point(0, 0), new Point(0, 1),
            backgroundIndex, gradientIndex, -1, -1);
    }

    /// <summary>
    /// 立绘下方居中的选手 ID（空 ID 不画，不留占位文字）。1.0.43：矩形 / 字号来自元素配置。
    /// 1.0.75：字色改为深色（<see cref="OverlayBpLayout.PlayerIdTextColor"/>）—— ID 行是浅木纹底，白字看不清。
    /// 1.0.75 P3：元素级 <see cref="IOverlayElement.TextColor"/> 优先（编辑器里可自定义字色）。
    /// </summary>
    private void AddPlayerId(Canvas canvas, Rect rect, string? id, double fontSize, string name,
        string? textColor = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        string color = string.IsNullOrWhiteSpace(textColor) ? OverlayBpLayout.PlayerIdTextColor : textColor;
        // 2.3.1（用户）：字体行高含下方留白，按 TextBlock 中心居中会显偏下；文字再上移一点。
        AddText(canvas, rect, id.Trim(), fontSize, Brush(color), FontWeights.SemiBold,
            TextAlignment.Center, name: name, centerVertically: true,
            centerOffsetY: OverlayBpLayout.PlayerIdCenterOffsetY);
    }

    /// <summary>
    /// 底部中央的紧凑比分带（**不是**横贯屏幕的大灰带）—— **从上到下的数字语义与实拍一致**：
    /// ① 地图名 ② 两队总小分（该队所有 BO 合计）③ 阶段文字 ④ 双方队名（替代截图里的队徽，1.0.39 起自适应 28–48）
    /// ⑤ 当前 BO 两队小分 ⑥ 过去 BO 战果 <c>W{n}  D{n}</c>。
    /// **不画倒计时**（实拍中央那两个大数字是倒计时，用户明确不做）。
    ///
    /// <para>面板底 = 当前地图图（压暗） + 半透明黑；没有地图图时就是一块半透明黑，不影响文字可读性。</para>
    ///
    /// <para>1.0.43：比分带背景 + 10 个文字 / 数字元素全部从 <see cref="OverlayLayer.BpElements"/> 取
    /// Rect / 字号 / 显隐。A 段：地图名与总小分行同一水平行（中心 863）、水平居中在两个分数之间、
    /// 字号 30、过长 <c>CharacterEllipsis</c> 截断；827 那一行不再画地图名。</para>
    /// </summary>
    private void AddScoreBand(Canvas canvas, OverlayCanvasMapper mapper, OverlaySnapshotData snapshot,
        OverlayTeamInfo survivorTeam, OverlayTeamInfo hunterTeam, OverlayLayer layer)
    {
        BpElement background = layer.GetBpElement(BpElementKind.ScoreBandBackground);
        if (background.Visible)
        {
            Rect band = mapper.Map(background.Rect);
            AddElementBackground(canvas, band, background);

            // 1.0.61（用户要求「地图不透明度 100%」）：先铺不透明底色，再把地图照片画在上面（opacity=1）——
            // 中间这条带子完全不透（视频不会透出来），照片也不会被底色压暗。
            AddBand(canvas, band, "#FF101420", 0);

            ImageSource? map = OverlayPoolImages.Load(snapshot.MapImageFor(snapshot.MapName), DecodeWidth(band.Width));
            if (map is BitmapSource mapBitmap)
            {
                // UniformToFill：不管地图图片比例如何都铺满整条带子到底边。
                var art = new Image
                {
                    Source = mapBitmap,
                    Width = Math.Max(1, band.Width),
                    Height = Math.Max(1, band.Height),
                    Stretch = Stretch.UniformToFill,
                    Opacity = 1.0,   // 100% 不透明
                    Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(1, band.Width), Math.Max(1, band.Height))),
                    IsHitTestVisible = false,
                };
                RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(art, band.X);
                Canvas.SetTop(art, band.Y);
                canvas.Children.Add(art);

                // 取证：照片内容矩形 = 整条背景带（证明触底、没有留空）。
                _imageRuns?.Add(new OverlayImageRun("FifthPersonaScoreBandArt", Stretch.UniformToFill,
                    new Int32Rect(0, 0, mapBitmap.PixelWidth, mapBitmap.PixelHeight),
                    mapBitmap.PixelWidth, mapBitmap.PixelHeight, band, true, band));
            }
        }

        // ① 地图名（截图里带 "--" 装饰；没选图就不画）。A 段：与总小分同一行、居中在两个分数之间。
        string mapName = snapshot.MapName.Trim();
        BpElement mapElement = layer.GetBpElement(BpElementKind.MapName);
        if (mapElement.Visible)
        {
            Rect mapRect = mapper.Map(mapElement.Rect);
            AddElementBackground(canvas, mapRect, mapElement);
            if (mapName.Length > 0)
            {
                AddText(canvas, mapRect, "--" + mapName + "--",
                    mapper.Px(ElementFont(mapElement, OverlayBpLayout.MapNameFont)),
                    Brush("#F5D48A"), FontWeights.Bold, TextAlignment.Center,
                    name: "FifthPersonaMapName", centerVertically: true);
            }
        }

        // ② 两队总小分（左 = 求生方那支队，右 = 监管方那支队；**该队所有 BO 的小分合计**，实拍 5 / 7）
        OverlayBpScore bpScore = snapshot.BpScore;
        AddBpText(canvas, mapper, layer, BpElementKind.TotalScoreLeft,
            bpScore.TotalMinorFor(survivorTeam.Index).ToString(CultureInfo.InvariantCulture),
            OverlayBpLayout.TotalScoreFont, Brushes.White, FontWeights.Bold, TextAlignment.Center,
            "FifthPersonaTotalScoreLeft");
        AddBpText(canvas, mapper, layer, BpElementKind.TotalScoreRight,
            bpScore.TotalMinorFor(hunterTeam.Index).ToString(CultureInfo.InvariantCulture),
            OverlayBpLayout.TotalScoreFont, Brushes.White, FontWeights.Bold, TextAlignment.Center,
            "FifthPersonaTotalScoreRight");

        // ③ 阶段文字（GAME 2 SECOND HALF / GAME 4 OVERTIME）
        AddBpText(canvas, mapper, layer, BpElementKind.PhaseText, PhaseTextOf(snapshot),
            OverlayBpLayout.PhaseFont, Brush("#F2F5F8"), FontWeights.SemiBold, TextAlignment.Center,
            "FifthPersonaPhase");

        // ④ 双方队名（替代截图里的队徽；**不画 logo**）：1.0.41 自动模式 = **统一视觉宽度**
        //    （target = min(150, 较窄者@48)，反算字号；28px 下限卡住时用 ≤5% 水平缩放补正），
        //    编辑层可固定 28–48（固定模式不统一宽度）。两种模式都保留省略号兜底。
        //    1.0.43：元素字号 > 0 时以元素字号为准（不再做统一宽度的水平缩放）。
        OverlayBpLayout.OverlayTeamNameFonts teamNames = OverlayBpLayout.ResolveTeamNameFonts(
            survivorTeam.DisplayName, hunterTeam.DisplayName, layer.TeamNameFontSize);
        BpElement leftName = layer.GetBpElement(BpElementKind.TeamNameLeft);
        if (leftName.Visible)
        {
            Rect leftRect = mapper.Map(leftName.Rect);
            AddElementBackground(canvas, leftRect, leftName);
            AddText(canvas, leftRect, survivorTeam.DisplayName,
                mapper.Px(ElementFont(leftName, teamNames.LeftFontSize)), TeamBrush(survivorTeam),
                FontWeights.Bold, TextAlignment.Center, name: "FifthPersonaTeamLeft",
                centerVertically: true,
                horizontalScale: leftName.UsesDefaultFontSize ? teamNames.LeftHorizontalScale : 1);
        }

        BpElement rightName = layer.GetBpElement(BpElementKind.TeamNameRight);
        if (rightName.Visible)
        {
            Rect rightRect = mapper.Map(rightName.Rect);
            AddElementBackground(canvas, rightRect, rightName);
            AddText(canvas, rightRect, hunterTeam.DisplayName,
                mapper.Px(ElementFont(rightName, teamNames.RightFontSize)), TeamBrush(hunterTeam),
                FontWeights.Bold, TextAlignment.Center, name: "FifthPersonaTeamRight",
                centerVertically: true,
                horizontalScale: rightName.UsesDefaultFontSize ? teamNames.RightHorizontalScale : 1);
        }

        // ⑤ 当前 BO 两队小分（当前半场及其所在 BO 已打完的半场；左右按各自队伍，实拍 2 / 2）
        AddBpText(canvas, mapper, layer, BpElementKind.CurrentBoScoreLeft,
            bpScore.CurrentBoMinorFor(survivorTeam.Index).ToString(CultureInfo.InvariantCulture),
            OverlayBpLayout.CurrentBoScoreFont, Brushes.White, FontWeights.Bold, TextAlignment.Center,
            "FifthPersonaCurrentBoScoreLeft");
        AddBpText(canvas, mapper, layer, BpElementKind.CurrentBoScoreRight,
            bpScore.CurrentBoMinorFor(hunterTeam.Index).ToString(CultureInfo.InvariantCulture),
            OverlayBpLayout.CurrentBoScoreFont, Brushes.White, FontWeights.Bold, TextAlignment.Center,
            "FifthPersonaCurrentBoScoreRight");

        // ⑥ 过去 BO 战果 W/D（**左右两列各算各的**：W = 该队已赢下的 BO 数，D = 平局 BO 数，两队 D 都 +1）
        AddBpText(canvas, mapper, layer, BpElementKind.PastBoRecordLeft,
            bpScore.RecordTextFor(survivorTeam.Index), OverlayBpLayout.PastBoRecordFont,
            Brush("#D8E4F0"), FontWeights.SemiBold, TextAlignment.Center, "FifthPersonaBoRecordLeft");
        AddBpText(canvas, mapper, layer, BpElementKind.PastBoRecordRight,
            bpScore.RecordTextFor(hunterTeam.Index), OverlayBpLayout.PastBoRecordFont,
            Brush("#D8E4F0"), FontWeights.SemiBold, TextAlignment.Center, "FifthPersonaBoRecordRight");
    }

    /// <summary>按元素配置画一段比分带文字（不可见 → 不画；字号 0 → 用 <paramref name="fallbackFont"/>）。</summary>
    private void AddBpText(Canvas canvas, OverlayCanvasMapper mapper, OverlayLayer layer,
        BpElementKind kind, string text, double fallbackFont, Brush foreground, FontWeight weight,
        TextAlignment alignment, string name)
    {
        BpElement element = layer.GetBpElement(kind);
        if (!element.Visible) return;

        Rect rect = mapper.Map(element.Rect);
        AddElementBackground(canvas, rect, element);
        AddText(canvas, rect, text, mapper.Px(ElementFont(element, fallbackFont)),
            foreground, weight, alignment, name: name, centerVertically: true);
    }

    /// <summary>
    /// 阶段文字：<c>GAME {局号} FIRST/SECOND HALF</c>；加赛半场写成 <c>GAME {局号} OVERTIME</c>
    /// （局号 = 当前半场所属 BO 的**实际序号**，BO3 的加赛是第 4 局；FIRST/SECOND 由 <see cref="MatchHalf"/> 决定）。
    /// </summary>
    internal static string PhaseTextOf(OverlaySnapshotData snapshot)
    {
        string half = snapshot.CurrentIsTiebreak
            ? "OVERTIME"
            : snapshot.CurrentHalf == MatchHalf.Upper ? "FIRST HALF" : "SECOND HALF";
        return $"GAME {snapshot.CurrentGame} {half}";
    }


    /// <summary>把矩形向内收 <paramref name="inset"/> 像素（负值会夹到 1px 宽高）。</summary>
    private static Rect Inset(Rect rect, double inset) => new(rect.X + inset, rect.Y + inset,
        Math.Max(1, rect.Width - inset * 2), Math.Max(1, rect.Height - inset * 2));

    // ---------------------------------------------------------------- 比分层（A2）

    /// <summary>
    /// **BO 比分表**（1.0.92 按用户给的实拍图重做；原名「系列总比分」）。
    ///
    /// <para>结构：表头 TEAM / GAME n（每局列下再分 FIRST HALF、SECOND HALF）/ TOTAL；两行队伍。</para>
    /// <list type="bullet">
    ///   <item>左侧「TEAM」格 = 纯队伍主题色块 + **黑色队名**（用户：不做队徽、不要主题色渐变）；</item>
    ///   <item>每个半场格 = 该队那一半场的小分数字 + **阵营圆徽章**（求生 / 监管，白圆底 + 深色图标）；</item>
    ///   <item>TOTAL = 系列小分累计（实拍的 2 / 6 = 各半场小分之和）；</item>
    ///   <item>加赛列（OVERTIME）只在真的需要加赛 / 已经打了加赛时出现；</item>
    ///   <item>不再画「当前 / 进行中 / 已用 n/N 局」，也不再用内置皮肤（表头、行、分隔线全部自绘）。</item>
    /// </list>
    /// </summary>
    private void BuildScoreGlobal(Grid root, int width, int height, OverlaySnapshotData snapshot)
    {
        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height,
            OverlayBoScoreLayout.DesignWidth, OverlayBoScoreLayout.DesignHeight);

        // ---- 列：BO3 = 3 局列、BO5 = 5 局列；真的需要加赛时再追加一列 ----
        int columns = snapshot.BestOf;
        bool showTiebreak = snapshot.Series.Tiebreak.IsComplete
            || snapshot.Series.Status is SeriesStatus.NeedsTiebreak or SeriesStatus.TiebreakDecided
            || snapshot.CurrentGame > snapshot.BestOf;
        if (showTiebreak) columns++;

        // ---- 表头：深色渐变条 + 底部亮线 ----
        var headerBrush = new LinearGradientBrush(
            Color.FromRgb(0x3E, 0x37, 0x2E), Color.FromRgb(0x24, 0x21, 0x1C), 90);
        headerBrush.Freeze();
        AddSolidRect(canvas, mapper.Map(new Rect(0, 0,
            OverlayBoScoreLayout.DesignWidth, OverlayBoScoreLayout.HeaderHeight)), headerBrush);
        AddSolidRect(canvas, mapper.Map(new Rect(0, OverlayBoScoreLayout.HeaderHeight - 2,
            OverlayBoScoreLayout.DesignWidth, 2)), Brush("#FF6B5E4C"));

        // ---- 两行队伍：羊皮纸底色 ----
        for (int row = 0; row < 2; row++)
        {
            AddSolidRect(canvas, mapper.Map(new Rect(0, OverlayBoScoreLayout.RowTop(row),
                OverlayBoScoreLayout.DesignWidth, OverlayBoScoreLayout.RowHeight)), Brush("#FFC6BEAC"));
        }
        AddSolidRect(canvas, mapper.Map(new Rect(0, OverlayBoScoreLayout.RowTop(1) - 1,
            OverlayBoScoreLayout.DesignWidth, 1)), Brush("#FF9A9182"));
        AddSolidRect(canvas, mapper.Map(new Rect(0, OverlayBoScoreLayout.DesignHeight - 1,
            OverlayBoScoreLayout.DesignWidth, 1)), Brush("#FF8A8173"));

        // ---- 表体竖向分隔线（实拍里半场 / 局之间是虚线） ----
        double dashTop = OverlayBoScoreLayout.BodyTop + 8;
        double dashBottom = OverlayBoScoreLayout.DesignHeight - 8;
        void DashedSeparator(double x)
        {
            for (double y = dashTop; y < dashBottom; y += 18)
            {
                AddSolidRect(canvas, mapper.Map(new Rect(x - 1, y, 2, 9)), Brush("#FF9E9584"));
            }
        }

        for (int i = 0; i < columns; i++)
        {
            double columnX = OverlayBoScoreLayout.GameStart(i, columns);
            double columnWidth = OverlayBoScoreLayout.GameWidth(columns);
            if (i == 0) DashedSeparator(OverlayBoScoreLayout.TeamWidth);
            DashedSeparator(columnX + columnWidth / 2);
            if (i > 0) DashedSeparator(columnX);
        }

        DashedSeparator(OverlayBoScoreLayout.TotalStart);

        // ---- 表头文字：TEAM / GAME n + FIRST HALF / SECOND HALF / TOTAL ----
        AddText(canvas, mapper.Map(new Rect(0, 0,
                OverlayBoScoreLayout.TeamWidth, OverlayBoScoreLayout.HeaderHeight)),
            "TEAM", mapper.Px(OverlayBoScoreLayout.TeamFont), Brushes.White, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaBoScoreTeam", centerVertically: true);
        for (int i = 0; i < columns; i++)
        {
            bool overtime = showTiebreak && i == columns - 1;
            string title = overtime ? "OVERTIME" : $"GAME {i + 1}";
            double gameWidth = OverlayBoScoreLayout.GameWidth(columns);
            double gameX = OverlayBoScoreLayout.GameStart(i, columns);
            AddText(canvas, mapper.Map(new Rect(gameX, 2, gameWidth, 34)), title,
                mapper.Px(overtime ? OverlayBoScoreLayout.GameFont - 4 : OverlayBoScoreLayout.GameFont),
                Brushes.White, FontWeights.Bold, TextAlignment.Center,
                name: "FifthPersonaBoScoreGame" + i, centerVertically: true);
            AddText(canvas, mapper.Map(new Rect(gameX, 36, gameWidth / 2, 24)), "FIRST HALF",
                mapper.Px(OverlayBoScoreLayout.HalfFont), Brush("#FFE6DFD1"), FontWeights.SemiBold,
                TextAlignment.Center, name: "FifthPersonaBoScoreHalfA" + i, centerVertically: true);
            AddText(canvas, mapper.Map(new Rect(gameX + gameWidth / 2, 36, gameWidth / 2, 24)), "SECOND HALF",
                mapper.Px(OverlayBoScoreLayout.HalfFont), Brush("#FFE6DFD1"), FontWeights.SemiBold,
                TextAlignment.Center, name: "FifthPersonaBoScoreHalfB" + i, centerVertically: true);
            AddSolidRect(canvas, mapper.Map(new Rect(gameX - 1, 6, 2,
                OverlayBoScoreLayout.HeaderHeight - 18)), Brush("#66FFFFFF"));
        }
        AddText(canvas, mapper.Map(new Rect(OverlayBoScoreLayout.TotalStart, 0,
                OverlayBoScoreLayout.TotalWidth, OverlayBoScoreLayout.HeaderHeight)),
            "TOTAL", mapper.Px(OverlayBoScoreLayout.TotalFont), Brushes.White, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaBoScoreTotalTitle", centerVertically: true);
        AddSolidRect(canvas, mapper.Map(new Rect(OverlayBoScoreLayout.TotalStart - 1, 4, 2,
            OverlayBoScoreLayout.HeaderHeight - 12)), Brush("#AAFFFFFF"));

        // ---- 两行队伍：左侧主题色块 + 黑色队名；右侧 TOTAL = 系列小分累计 ----
        OverlayTeamInfo[] teams = { snapshot.Team1, snapshot.Team2 };
        for (int row = 0; row < 2; row++)
        {
            OverlayTeamInfo team = teams[row];
            AddSolidRect(canvas, mapper.Map(OverlayBoScoreLayout.TeamCell(row)), TeamBrush(team));
            double nameFont = FitFontSize(team.DisplayName, OverlayBoScoreLayout.NameFont,
                OverlayBoScoreLayout.TeamWidth - 28);
            AddText(canvas, mapper.Map(OverlayBoScoreLayout.TeamCell(row)), team.DisplayName,
                mapper.Px(nameFont), Brushes.Black, FontWeights.Bold, TextAlignment.Center,
                name: "FifthPersonaBoScoreTeamName" + row, centerVertically: true);

            // TOTAL 口径（实拍 2 / 6）：该队**所有半场的小分累计**（含当前 BO 已打完的半场），
            // 用 TotalMinorAll* 而不是 TotalMinor*（后者只累加已经结算完的 BO）。
            // 2.1.8：TOTAL = **已确认半场**的小分累计（未确认的半场不计入）。
            int totalMinor = snapshot.BpScore.SettledTotalMinorFor(row);
            AddText(canvas, mapper.Map(OverlayBoScoreLayout.TotalCell(row)),
                totalMinor.ToString(CultureInfo.InvariantCulture),
                mapper.Px(OverlayBoScoreLayout.TotalScoreFont), Brushes.Black, FontWeights.Bold,
                TextAlignment.Center, name: "FifthPersonaBoScoreTotal" + row, centerVertically: true);
        }

        // ---- 各局各半场：小分 + 阵营圆徽章（空位什么都不画） ----
        for (int i = 0; i < columns; i++)
        {
            bool overtime = showTiebreak && i == columns - 1;
            int boNumber = overtime ? snapshot.BestOf + 1 : i + 1;
            for (int halfIndex = 0; halfIndex < 2; halfIndex++)
            {
                MatchHalf half = halfIndex == 0 ? MatchHalf.Upper : MatchHalf.Lower;
                OverlayHalfSummary? record = snapshot.AllHalves.FirstOrDefault(item =>
                    item.BoNumber == boNumber && item.Half == half);
                // 2.2.1（用户：比分数据都要点确定才更新）：未确认半场的格子留空，不画数字 / 阵营徽章。
                if (record == null || !record.Settled) continue;
                if (record.HomeScore == 0 && record.AwayScore == 0)
                    continue;

                for (int row = 0; row < 2; row++)
                {
                    int score = row == 0 ? record.HomeScore : record.AwayScore;
                    PlayerCamp camp = row == 0 ? record.HomeCamp : record.AwayCamp;
                    Rect cell = OverlayBoScoreLayout.HalfCell(i, columns, halfIndex, row);

                    string numberText = score.ToString(CultureInfo.InvariantCulture);
                    double numberWidth = Math.Max(mapper.Px(OverlayBoScoreLayout.ScoreFont) * 0.5,
                        OverlayBpLayout.MeasureTeamNameWidth(numberText, OverlayBoScoreLayout.ScoreFont));
                    double badgeSize = OverlayBoScoreLayout.BadgeSize;
                    const double gap = 6;
                    double startX = cell.X + (cell.Width - (numberWidth + gap + badgeSize)) / 2;

                    AddText(canvas, mapper.Map(new Rect(startX, cell.Y, numberWidth, cell.Height)),
                        numberText, mapper.Px(OverlayBoScoreLayout.ScoreFont), Brushes.Black,
                        FontWeights.Bold, TextAlignment.Right,
                        name: "FifthPersonaBoScoreHalf" + i + "_" + row + "_" + halfIndex,
                        centerVertically: true);

                    double badgeX = startX + numberWidth + gap;
                    double badgeY = cell.Y + (cell.Height - badgeSize) / 2;
                    AddBand(canvas, mapper.Map(new Rect(badgeX, badgeY, badgeSize, badgeSize)),
                        "#FFF3EFE4", mapper.Px(badgeSize / 2));
                    AddOverlayImage(canvas, mapper.Map(new Rect(badgeX + badgeSize * 0.18,
                            badgeY + badgeSize * 0.18, badgeSize * 0.64, badgeSize * 0.64)),
                        camp == PlayerCamp.Sur ? "surIcon_black.png" : "hunIcon_black.png",
                        "FifthPersonaBoScoreBadge" + i + "_" + row + "_" + halfIndex);
                }
            }
        }
    }

    /// <summary>
    /// **单队得分层**（1.0.79 按用户参考图重做，原来是「求生方小分 / 监管方小分」）：
    /// <list type="bullet">
    ///   <item>左边一个大数字 = 该队**当前半场小分**；</item>
    ///   <item>右边一行队名；</item>
    ///   <item>下面一行三个小字：**总小分**（整个 BO 系列累计）+ <c>W{n}</c>（已赢下的 BO 数）
    ///         + <c>D{n}</c>（平局 BO 数）—— 与 BpPanel 的「过去 BO 战果 W{n}  D{n}」同源；</item>
    ///   <item>不再画阵营标签 / 冒号 / 对方比分 / 阶段说明（参考图右侧的队徽 + 蓝底是皮肤，用户明确说不要）。</item>
    ///   <item><b>背景（1.0.83）</b>：默认铺内置的「木板 + 钉子」底图 —— 从 neo 官方局内比分皮肤
    ///         <c>scoreSur.png</c> / <c>scoreHun.png</c> 裁掉队伍色带后剩下的木纹（用户 m07371 要求）；
    ///         用户上传过背景图时以用户的图为准（此时不铺默认木纹）。</item>
    /// </list>
    /// <para>队伍口径：<b>1.0.81（用户改口）</b> —— 队伍一 = **求生者阵营**那支队（固定左牌、<paramref name="mirrored"/> = false）、
    /// 队伍二 = **监管者阵营**那支队（固定右牌、<paramref name="mirrored"/> = true，版式左右镜像）。</para>
    /// </summary>
    private void BuildTeamScore(Grid root, int width, int height, OverlaySnapshotData snapshot,
        OverlayLayer layer, PlayerCamp camp, bool mirrored)
    {
        // 背景：用户上传过背景图时以用户的为准；否则铺用户指定的纯色底（不再使用 scoreSur/scoreHun）。
        BitmapImage? background = !string.IsNullOrWhiteSpace(layer.ImagePath)
            ? OverlayImages.Load(layer.ImagePath)
            : null;
        if (background != null)
            AddStretchedImage(root, width, height, background);
        else
            AddSolidBackground(root, width, height, SolidLegacyBackground);

        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height,
            OverlayTeamScoreLayout.DesignWidth, OverlayTeamScoreLayout.DesignHeight);

        // 1.0.81：按阵营找队伍；当前半场小分仍按队伍序号从 CurrentHalfInfo 的 Home/Away 取。
        OverlayTeamInfo team = snapshot.TeamForCamp(camp);
        int teamIndex = team.Index;
        // 2.3.1（用户）：大数字 = 该队**当前 BO** 的已确认小分（不是系列总小分 —— 总小分在下方小字里）。
        // 2.1.8 已确认口径不变：只统计当前 BO 内点了「确认」的半场。
        int settledScore = snapshot.BpScore.CurrentBoMinorFor(teamIndex);
        int currentHalfScore = settledScore;
        int totalMinor = snapshot.BpScore.TotalMinorFor(teamIndex);
        int wins = snapshot.BpScore.WinsFor(teamIndex);
        int draws = snapshot.BpScore.Draws;

        Brush text = Brush(OverlayTeamScoreLayout.TextColor);
        // 2.3.0（用户）：队伍一/二得分的队名在各自的队名框里**居中**（不再左牌右对齐 / 右牌左对齐）；
        // 大数字 / 总小分 / W / D 仍然居中。
        TextAlignment nameAlignment = OverlayTeamScoreLayout.NameAlignment(mirrored);

        // ② 队名：1.0.82（用户要求）**按名字长度自适应字号** —— 实测宽度超过队名框时等比缩字号，
        // 尽量不出现省略号；短名字仍用 36 号，长名字最低缩到 TeamNameMinFont（真放不下才省略号兜底）。
        double nameFontSize = OverlayTeamScoreLayout.TeamNameFont;
        double nameBoxWidth = OverlayTeamScoreLayout.TeamName.Width - OverlayTeamScoreLayout.TeamNamePadding;
        if (nameBoxWidth > 1 && !string.IsNullOrWhiteSpace(team.DisplayName))
        {
            double measured = OverlayBpLayout.MeasureTeamNameWidth(team.DisplayName, nameFontSize);
            if (measured > nameBoxWidth)
            {
                double fitted = nameFontSize * nameBoxWidth / measured;
                nameFontSize = Math.Max(OverlayTeamScoreLayout.TeamNameMinFont,
                    Math.Floor(fitted * 2) / 2);   // 取整到 0.5，避免字号抖动
            }
        }

        // ① 本 BO 小分（大数字）—— 当前 BO 已确认小分；示意图里在右侧一列上面。
        string bigNumberText = currentHalfScore.ToString(CultureInfo.InvariantCulture);
        // 用户 2.3.0：本局小分部分字号要随字数自适应（3 位以上不能顶出框 / 贴到队名）。
        double bigNumberFont = FitFontSize(bigNumberText, OverlayTeamScoreLayout.BigNumberFont,
            OverlayTeamScoreLayout.BigNumber.Width - 4);
        AddText(canvas, mapper.Map(OverlayTeamScoreLayout.Place(OverlayTeamScoreLayout.BigNumber, mirrored)),
            bigNumberText,
            mapper.Px(bigNumberFont), text, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaTeamScoreNumber");

        // ② 队名 —— 示意图左上大块；左牌右对齐、右牌左对齐（镜像）。
        AddText(canvas, mapper.Map(OverlayTeamScoreLayout.Place(OverlayTeamScoreLayout.TeamName, mirrored)), team.DisplayName,
            mapper.Px(nameFontSize), text, FontWeights.Bold,
            nameAlignment, name: "FifthPersonaTeamScoreName");

        // ③ 总小分 —— 示意图右侧一列下面：左边界和本局小分左边界对齐。
        AddText(canvas, mapper.Map(OverlayTeamScoreLayout.Place(OverlayTeamScoreLayout.TotalMinor, mirrored)),
            totalMinor.ToString(CultureInfo.InvariantCulture),
            mapper.Px(OverlayTeamScoreLayout.SmallFont), text, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaTeamScoreTotalMinor");

        // ④ W{n} / D{n} —— 两段小字作为**一组**，组中线 = 队名区域中线（1.0.82 用户要求「WD 中线和队名中线对齐」），
        //    和总小分同一行。右牌把整组中线镜像到 300 - WdCenterX。
        string winsText = "W" + wins.ToString(CultureInfo.InvariantCulture);
        string drawsText = "D" + draws.ToString(CultureInfo.InvariantCulture);
        double winsWidth = OverlayBpLayout.MeasureTeamNameWidth(winsText, OverlayTeamScoreLayout.SmallFont);
        double drawsWidth = OverlayBpLayout.MeasureTeamNameWidth(drawsText, OverlayTeamScoreLayout.SmallFont);
        double wdCenter = mirrored
            ? OverlayTeamScoreLayout.DesignWidth - OverlayTeamScoreLayout.WdCenterX
            : OverlayTeamScoreLayout.WdCenterX;
        double wdStart = wdCenter - (winsWidth + OverlayTeamScoreLayout.WdGap + drawsWidth) / 2;
        AddText(canvas,
            mapper.Map(new Rect(wdStart, OverlayTeamScoreLayout.WdTop, winsWidth, OverlayTeamScoreLayout.WdHeight)),
            winsText, mapper.Px(OverlayTeamScoreLayout.SmallFont), text, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaTeamScoreWins");
        AddText(canvas,
            mapper.Map(new Rect(wdStart + winsWidth + OverlayTeamScoreLayout.WdGap, OverlayTeamScoreLayout.WdTop,
                drawsWidth, OverlayTeamScoreLayout.WdHeight)),
            drawsText, mapper.Px(OverlayTeamScoreLayout.SmallFont), text, FontWeights.Bold,
            TextAlignment.Center, name: "FifthPersonaTeamScoreDraws");
    }

    // ---------------------------------------------------------------- 地图 BP / 赛后数据（A3，原「BP 总览」）

    /// <summary>
    /// **MapPanel：MapV2 一行 9 张地图卡**（1.0.61，按用户截图收尾；旧竖版 310×505 图例卡已废弃）。
    ///
    /// <para>背景 = <c>mapBpV2.png</c>（1905×220，自带 9 个卡槽），图层默认 1920×220 放在 (0,560)；
    /// 卡片位置抄自 neo <c>WidgetsWindow.xaml</c> 的 <c>MapV2Canvas</c>（1440×160），按 1920/1440、220/160
    /// 换算 —— 在 1920 宽图层上正好和背景素材里的卡槽对齐（见 <see cref="OverlayMapV2Layout"/>）。</para>
    ///
    /// <para><b>每张卡</b>：地图缩略图（**9 张都要有图**，来自 <see cref="OverlaySnapshotData.AllMapImages"/>；
    /// 缺图留空、**不写“缺图”**）+ 地图名（阿里巴巴普惠体）。
    /// <b>picked</b>：缩略图上叠由上到下（主题色 alpha≈0.90 → 透明）的渐变 + 底部“求生者” + 圆形阵营图标；
    /// <b>ban</b>：缩略图整体走 <see cref="OverlayGrayscale"/>（Rec.601、保留 alpha）+ **卡片中央**的
    /// <c>CurrentBanLock.png</c>（48px）+ 同样的渐变 + 底部“监管者” + 圆形阵营图标；
    /// 未涉及：只有缩略图 + 名字（不灰、不加锁、无渐变）。
    /// **顶部状态条 / 阵营图标不再画**（用户要求“上面的颜色和示意去掉”）。</para>
    ///
    /// <para><b>队伍映射口径（1.0.63）</b>：**每一张卡归规则派生的队伍** —— 被选中的地图 = 选图队伍
    /// （<see cref="OverlaySnapshotData.MapPickTeam"/>，来自这个 BO 的 PickMap 步骤），被 ban 的地图 =
    /// **选图队伍的对方**（<see cref="OverlaySnapshotData.MapBanTeam"/>）。阵营文字用该队在本半场的
    /// 阵营（有阵营 → “求生者”/“监管者”；阵营未知 → 队伍名）；渐变 / 阵营色取该队 ThemeColor
    /// （非法 / 为空时按阵营回退）。**不再按“pick = 队伍1、ban = 队伍2”近似。**</para>
    ///
    /// <para><b>pickingBorder</b>：仍然只在合成期叠 alpha（<see cref="AddPickingBorder"/>），不画进位图。
    /// MapBan 进行中时用“最后一张已 ban 的卡”近似当前待选；MapPick 进行中且已经有地图名时高亮该卡。</para>
    /// </summary>
    private void BuildMapPanel(Grid root, int width, int height, OverlaySnapshotData snapshot, OverlayLayer layer)
    {
        // 1.0.68（用户反馈「上边距不是还在吗」）：**不再铺 mapBpV2.png 整张皮肤** —— 那张图自带的卡片底
        // 与我们的卡片位置对不齐，会在地图图上方露出一条深色边。现在只在用户自定义了背景图时才铺；
        // 默认背景完全透明，卡片本体 = 缩略图（铺满到卡片顶）+ 底部名字/阵营带。
        if (!string.IsNullOrWhiteSpace(layer.ImagePath))
            AddBackground(root, width, height, "mapBpV2.png", layer.ImagePath);
        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height,
            OverlayMapV2Layout.DesignWidth, OverlayMapV2Layout.DesignHeight);
        OverlaySlotPlan plan = snapshot.SlotPlan;

        // 9 张固定卡：名字 → 卡号（顺序 = 用户截图，见 OverlayMapV2Layout.MapNames）。
        var cardIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < OverlayMapV2Layout.CardCount; i++)
            cardIndex[OverlayMapV2Layout.MapNames[i]] = i;

        // 2.3.0（用户）：地图全局禁用 —— 当前 BO 之前已确认半场里选过的图，在地图 BP 上灰显 + 锁，
        // 并且**不画归属队伍名 / 阵营 icon / 主题色**（它们不是"本局谁 ban 的"）。
        var globalMapBans = new HashSet<string>(
            snapshot.GlobalMapBans.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        // ban 列表：名字 → 在列表里的序号（重复只认第一个；空名字跳过）。
        var banOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int lastBanOrder = -1;
        for (int i = 0; i < snapshot.MapBans.Count; i++)
        {
            string name = (snapshot.MapBans[i] ?? string.Empty).Trim();
            if (name.Length == 0 || !banOrder.TryAdd(name, i)) continue;
            lastBanOrder = i;
        }

        string pickedName = snapshot.MapName.Trim();
        bool hasPicked = pickedName.Length > 0 && cardIndex.ContainsKey(pickedName);
        int pickedIndex = hasPicked ? cardIndex[pickedName] : -1;

        int mapPickNext = plan.NextIndexFor(OverlaySlotArea.MapPick);
        int mapBanNext = plan.NextIndexFor(OverlaySlotArea.MapBan);

        // 1.0.69（用户要求）：**左侧竖排**「第X场」（X = BO 数）。
        // 1.0.69 P2：变成 MapPanel 元素（BoLabel），位置 / 字号 / 显隐 / 背景可配。
        // 1.0.72（用户要求）：删掉「第X局」（RoundLabel），只保留「第X场」。
        string boText = "第" + ChineseNumber(snapshot.CurrentGame) + "场";   // 1.0.70：一、二、三…
        AddMapLabel(canvas, mapper, layer, OverlayMapElementKind.BoLabel, boText);

        for (int i = 0; i < OverlayMapV2Layout.CardCount; i++)
        {
            // 1.0.69 P2：每张卡都是独立元素；Visible=false → 整卡不画。
            OverlayMapElement element = layer.GetMapElement(OverlayMapElementLabels.CardKind(i));
            if (!element.Visible) continue;

            string name = OverlayMapV2Layout.MapNames[i];
            Rect defaultCard = OverlayMapV2Layout.Card(i);
            Rect design = element.Rect;
            Rect card = mapper.Map(design);
            bool picked = i == pickedIndex;
            bool globallyBanned = globalMapBans.Contains(name);
            bool localBanned = false;
            int order = -1;
            if (!picked && banOrder.TryGetValue(name, out int banIndex))
            {
                localBanned = true;
                order = banIndex;
            }

            bool banned = localBanned || globallyBanned;   // 灰色 + 锁（两者共用）

            // 卡片内部元素全部按"相对默认卡片矩形"的比例重算：默认卡（比例 = 1）与 1.0.69 完全一致，
            // 用户拖动 / 缩放一张卡时缩略图 / 名字带 / 名字 / 阵营文字 / 图标 / 锁 / 呼吸框跟着走。
            double scaleX = design.Width / Math.Max(1, defaultCard.Width);
            double scaleY = design.Height / Math.Max(1, defaultCard.Height);
            double labelScale = Math.Min(scaleX, scaleY);

            // 选图高亮：当前仍在地图 pick 且已选好图（正常投影很少停在这里）。
            // ban 高亮：当前仍在地图 ban，用“最后一张已 ban 的卡”近似当前待选。
            bool picking = (picked && mapPickNext >= 0)
                           || (banned && mapBanNext >= 0 && order == lastBanOrder);
            string state = picked ? "picked" : banned ? "banned" : "normal";

            // 卡片归属（1.0.63）：pick 卡 = **选图队伍**、ban 卡 = **选图队伍的对方**
            // （规则派生 + 本半场阵营，见 snapshot.MapPickTeam / MapBanTeam）；
            // 阵营未知时底部退回队伍名，队伍也推不出时整卡不画阵营文字 / 渐变（不再用 Team1/Team2 近似）。
            // 全局禁用卡不显示归属（用户：禁用地图去掉队伍名称、icon 和主题色）；
            // 本局 ban / pick 卡才显示队伍 chrome。
            OverlayTeamInfo? team = globallyBanned
                ? null
                : picked ? snapshot.MapPickTeam : localBanned ? snapshot.MapBanTeam : null;
            PlayerCamp? ownerCamp = globallyBanned
                ? null
                : picked ? snapshot.MapPickCamp : localBanned ? snapshot.MapBanCamp : null;
            // 2.1.8（用户第 5/6 条）：ban 卡底部不再写"求生者/监管者"，改成**队伍名 + 队徽色块**；
            // 阵营色也一律以"这张卡归属的队伍"为准（旧实现 ban 卡取 ownerCamp，会和队伍名/队徽打架 → 用户报"放反了"）。
            PlayerCamp colorCamp = team?.Camp ?? ownerCamp ?? PlayerCamp.Sur;
            string campLabel = team == null ? string.Empty : team.DisplayName;
            string teamColor = team == null ? string.Empty : TeamColorHex(team);
            string imagePath = snapshot.AllMapImageFor(name) ?? string.Empty;

            // 2.2.2（用户：添加主题色和队伍名字的时候要渐显）：把"卡归属 chrome"（状态 + 队伍名 + 主题色）
            // 拼成 key 与上一次比较 —— 普通卡 → 选中/禁用（或队伍/主题色变了）时，从 0 渐显到 1（300ms）。
            // 首次渲染只记基线（不播开场渐变）；普通卡直接清掉渐变状态。
            string chromeKey = (globallyBanned ? "globalBanned" : state) + "|" +
                               (team?.DisplayName ?? string.Empty) + "|" + teamColor;
            double chromeOpacity = 1.0;
            double chromeNowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            bool chromeVisible = team != null;
            if (!_mapChromeBaseline)
            {
                _mapChromeKeys[name] = chromeKey;
            }
            else
            {
                bool chromeChanged = !_mapChromeKeys.TryGetValue(name, out string? lastChromeKey)
                                     || !string.Equals(lastChromeKey, chromeKey, StringComparison.Ordinal);
                if (!chromeVisible) _mapChromeFadeStartMs.Remove(name);
                else if (chromeChanged) _mapChromeFadeStartMs[name] = chromeNowMs;
                _mapChromeKeys[name] = chromeKey;
            }

            if (_mapChromeFadeStartMs.TryGetValue(name, out double chromeStartMs))
            {
                double chromeProgress = Math.Clamp((chromeNowMs - chromeStartMs) / MapChromeFadeMilliseconds, 0.0, 1.0);
                chromeOpacity = chromeProgress;
                if (chromeProgress >= 1.0) _mapChromeFadeStartMs.Remove(name);
            }

            // ① 元素自己的背景（颜色 / 图片）在最下面，然后才是缩略图。
            AddElementBackground(canvas, card, element);

            // 缩略图（**每张卡都画**；被 ban 的走灰阶 Rec.601），外加 1px 细描边。
            // 1.0.68（用户反馈「上边距不是还在吗」）：池子里的地图图**四周自带透明渐隐**，一旦不铺底图，
            // 居中留白会露出透明/黑边。改用 **UniformToFill（cover）** 铺满卡片：裁进图像不透明的主体区，
            // 顶部不再有边、也不透出黑/视频。
            Rect thumbDesign = new(
                design.X + OverlayMapV2Layout.ThumbInset * scaleX,
                design.Y + OverlayMapV2Layout.ThumbTop * scaleY,
                Math.Max(1, design.Width - OverlayMapV2Layout.ThumbInset * 2 * scaleX),
                Math.Max(1, (OverlayMapV2Layout.ThumbBottom - OverlayMapV2Layout.ThumbTop) * scaleY));
            Rect thumb = mapper.Map(thumbDesign);
            ImageSource? image = OverlayPoolImages.Load(imagePath, DecodeWidth(thumb.Width));
            // 1.0.68：素材四周自带透明渐隐 —— 先铺一层**裁到图像不透明主体区的底图**（同图，zoom 进中部），
            // 再画正常缩略图。这样卡片四边不透明（不再透出黑/视频），也没有"上边距"。
            AddCoverBackdrop(canvas, thumb, image, banned);
            int imageIndex = canvas.Children.Count;
            // 1.0.75（用户反馈「红教堂地图的裁切不正」）：缩略图改为**显示完整地图画面**
            // （Uniform：整图按比例缩进卡片，不再左右裁掉地图边角）；卡片四边由上面的
            // AddCoverBackdrop（主体区 cover）填满，所以不会透出黑/视频。
            AddCoverImage(canvas, thumb, image, "FifthPersonaMapCardImage",
                grayscale: banned, sourcePath: imagePath, subject: name, stretch: Stretch.Uniform);
            AddOutline(canvas, thumb, 3, "#33FFFFFF");

            // 用户 2.3.0：全局禁用的地图再加一层灰色遮罩（仅灰阶还不够"禁用感"）。
            if (globallyBanned)
            {
                AddSolidRect(canvas, thumb, Brush("#8C808080"));
            }

            // ② 主题色渐变（仅 picked / banned）：**上浓下透明**（与角色 pick 的下浓上透明相反），
            //    盖在缩略图之上、地图名 / 锁之下。
            int gradientIndex = -1;
            Color gradientTop = default;
            Color gradientBottom = default;
            if (team != null)
            {
                gradientTop = OverlayMapV2Layout.GradientTopColor(team.ThemeColor, colorCamp);
                gradientBottom = OverlayMapV2Layout.GradientBottomColor(team.ThemeColor, colorCamp);
                Rect gradientRect = mapper.Map(thumbDesign);
                var gradient = new Border
                {
                    Width = Math.Max(1, gradientRect.Width),
                    Height = Math.Max(1, gradientRect.Height),
                    Background = OverlayMapV2Layout.GradientBrush(team.ThemeColor, colorCamp),
                    Opacity = chromeOpacity,
                    ClipToBounds = true,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(gradient, gradientRect.X);
                Canvas.SetTop(gradient, gradientRect.Y);
                canvas.Children.Add(gradient);
                gradientIndex = canvas.Children.Count - 1;
            }

            // ③ 地图名：深色底带 + 居中白字（字体走 OverlayFonts = 阿里巴巴普惠体）。
            Rect nameBandDesign = new(design.X,
                design.Y + OverlayMapV2Layout.NameTop * scaleY, design.Width,
                Math.Max(1, OverlayMapV2Layout.NameHeight * scaleY));
            AddBand(canvas, mapper.Map(nameBandDesign), "#66000000", 0);
            int nameIndex = canvas.Children.Count;
            Rect nameDesign = new(design.X + 4 * scaleX,
                design.Y + OverlayMapV2Layout.NameTop * scaleY,
                Math.Max(1, design.Width - 8 * scaleX),
                Math.Max(1, OverlayMapV2Layout.NameHeight * scaleY));
            AddText(canvas, mapper.Map(nameDesign), name,
                mapper.Px(Math.Max(8, ElementFont(element, OverlayMapV2Layout.CardNameFontSize) * labelScale)),
                Brushes.White, FontWeights.SemiBold, TextAlignment.Center,
                name: "FifthPersonaMapCardName", centerVertically: true);

            // ④ 底部阵营文字（“求生者” / “监管者”）+ 圆形阵营图标。
            // 1.0.75 P3：元素级 TextColor 优先（编辑器里可自定义字色 / 图标色）。
            string campColor = string.IsNullOrWhiteSpace(element.TextColor)
                ? OverlayMapV2Layout.CampTextColor
                : element.TextColor;
            if (team != null)
            {
                Rect campTextDesign = new(design.X + 10 * scaleX,
                    design.Y + OverlayMapV2Layout.CampTop * scaleY,
                    Math.Max(1, design.Width - 44 * scaleX),
                    Math.Max(1, OverlayMapV2Layout.CampHeight * scaleY));
                // 2.1.8（用户第 4 条 / r2q4）：队名过长**先缩字号、再折两行，不出现省略号**。
                double campFont = OverlayMapV2Layout.FitCampLabel(campLabel,
                    OverlayMapV2Layout.CampLabelFontSize * labelScale, campTextDesign.Width, out bool campWrap);
                AddText(canvas, mapper.Map(campTextDesign), campLabel, mapper.Px(Math.Max(6, campFont)),
                    Brush(campColor), FontWeights.Normal, TextAlignment.Left, wrap: campWrap,
                    name: "FifthPersonaMapCardCamp", centerVertically: true, opacity: chromeOpacity);
                Rect campIconDesign = new(design.X + design.Width - 30 * scaleX,
                    design.Y + (OverlayMapV2Layout.CampTop + 1) * scaleY,
                    Math.Max(1, 20 * scaleX), Math.Max(1, 20 * scaleY));
                // 2.2.1（用户澄清）：地图 BP 卡里的 icon 指的就是**阵营**图标（原来已经有的那部分）——
                // 文字仍是归属队伍名，右侧图标改回原来的阵营圆形图标（求生 / 监管，黑色着色）。
                AddTintedOverlayImage(canvas, mapper.Map(campIconDesign),
                    colorCamp == PlayerCamp.Sur ? "surIcon_black.png" : "hunIcon_black.png",
                    campColor, "FifthPersonaMapCardCampIcon", opacity: chromeOpacity);
                _imageRuns?.Add(new OverlayImageRun("FifthPersonaMapCardCampIconBottom", Stretch.Fill,
                    new Int32Rect(0, 0, 45, 45), 45, 45, mapper.Map(campIconDesign), true,
                    mapper.Map(campIconDesign), colorCamp == PlayerCamp.Sur ? "surIcon_black.png" : "hunIcon_black.png",
                    colorCamp.Label()));
            }

            // ⑤ 被 ban 的地图：**正中央**叠锁（在渐变之上）。
            Rect lockRect = default;
            int lockIndex = -1;
            if (banned)
            {
                double lockSize = Math.Min(OverlayMapV2Layout.LockSize * labelScale,
                    Math.Min(thumbDesign.Width, thumbDesign.Height));
                Rect lockDesign = new(thumbDesign.X + (thumbDesign.Width - lockSize) / 2,
                    thumbDesign.Y + (thumbDesign.Height - lockSize) / 2, lockSize, lockSize);
                lockRect = mapper.Map(lockDesign);
                lockIndex = canvas.Children.Count;
                // 1.0.63（用户要求）：锁要**透明底 + 纯黑**，用 OverlayAssets.LockMask 而不是原素材。
                if (OverlayAssets.LockMask is BitmapSource lockMask)
                {
                    var lockImage = new Image
                    {
                        Source = lockMask,
                        Width = Math.Max(1, lockRect.Width),
                        Height = Math.Max(1, lockRect.Height),
                        Stretch = Stretch.Uniform,
                        IsHitTestVisible = false,
                    };
                    RenderOptions.SetBitmapScalingMode(lockImage, BitmapScalingMode.HighQuality);
                    Canvas.SetLeft(lockImage, lockRect.X);
                    Canvas.SetTop(lockImage, lockRect.Y);
                    canvas.Children.Add(lockImage);

                    double lockScale = Math.Min(Math.Max(1, lockRect.Width) / lockMask.PixelWidth,
                        Math.Max(1, lockRect.Height) / lockMask.PixelHeight);
                    double lw = lockMask.PixelWidth * lockScale;
                    double lh = lockMask.PixelHeight * lockScale;
                    var lockContent = new Rect(lockRect.X + (lockRect.Width - lw) / 2,
                        lockRect.Y + (lockRect.Height - lh) / 2, lw, lh);
                    _imageRuns?.Add(new OverlayImageRun("FifthPersonaMapBanLock", Stretch.Uniform,
                        new Int32Rect(0, 0, lockMask.PixelWidth, lockMask.PixelHeight),
                        lockMask.PixelWidth, lockMask.PixelHeight, lockRect, true, lockContent,
                        string.Empty, name));
                }
            }

            // ⑥ 2.2.2（用户：地图的选择和禁用不要呼吸特效）：地图卡**不登记呼吸框**，
            // 当前待选也不再有任何高亮（用户确认"什么提示都不要"）。
            string slotKey = picked
                ? "mapPick"
                : banned ? "mapBan:" + order.ToString(CultureInfo.InvariantCulture) : string.Empty;

            _mapCards?.Add(new OverlayMapCardRun(i, name, state,
                team?.DisplayName ?? string.Empty, campLabel, teamColor,
                design, card, image != null, imagePath, banned, lockRect, gradientIndex >= 0,
                gradientTop, gradientBottom, new Point(0, 0), new Point(0, 1),
                imageIndex, gradientIndex, nameIndex, lockIndex, picking, slotKey, chromeOpacity, globallyBanned));
        }

        // 首帧只记基线：下次内容变化才开始播「chrome 渐显」。
        _mapChromeBaseline = true;
    }

    /// <summary>
    /// MapPanel 左侧的**竖排标签**（1.0.72 起只剩「第X场」）：位置 / 字号 / 显隐 / 背景全部来自
    /// <see cref="OverlayLayer.GetMapElement"/>；竖排字数不变（每个字一行，沿用 1.0.69 的行距 = 字号 + 3），
    /// 字号在编辑器里逐元素可调。默认字号 20、默认矩形见 <see cref="OverlayMapV2Layout.BoLabelRect"/>。
    /// </summary>
    private void AddMapLabel(Canvas canvas, OverlayCanvasMapper mapper, OverlayLayer layer,
        OverlayMapElementKind kind, string text)
    {
        OverlayMapElement element = layer.GetMapElement(kind);
        if (!element.Visible) return;

        Rect design = element.Rect;
        Rect defaultRect = OverlayMapElement.DefaultRect(kind);
        double scaleX = design.Width / Math.Max(1, defaultRect.Width);
        double scaleY = design.Height / Math.Max(1, defaultRect.Height);
        double fontScale = Math.Min(scaleX, scaleY);
        double fontSize = Math.Max(8, ElementFont(element, OverlayMapV2Layout.MapLabelFontSize) * fontScale);

        // 1.0.75 P2（用户反馈「整个红框部分都要统一背景」）：竖排标签的背景铺满**整条竖条高度**
        // （设计 y 0..DesignHeight），而不是只覆盖标签自己的矩形；这样用户给这个元素设一张图，
        // 上下都不会再露黑。文字仍按元素矩形排版（可单独拖动/缩放）。
        Rect background = new(design.X, 0, design.Width, OverlayMapV2Layout.DesignHeight);
        AddElementBackground(canvas, mapper.Map(background), element);

        // 1.0.75 P3：字色可自定义（元素级 TextColor 优先，默认近黑 —— 用户要求「第X场也改成黑色的」）。
        string color = string.IsNullOrWhiteSpace(element.TextColor)
            ? OverlayMapV2Layout.MapLabelTextColor
            : element.TextColor;

        // 竖排文字在矩形内**垂直居中**（矩形拉高后不会挤在顶部）。
        double lineHeight = fontSize + 3;
        double blockHeight = (text.Length - 1) * lineHeight + fontSize + 4;
        double startY = design.Y + Math.Max(0, (design.Height - blockHeight) / 2);

        AddVerticalText(canvas, mapper.Px(design.X), mapper.Px(startY),
            Math.Max(1, mapper.Px(design.Width)), text, mapper.Px(fontSize),
            Brush(color), FontWeights.Bold, "FifthPersonaMapBoLabel");
    }

    private void BuildBpOverview(Grid root, int width, int height, OverlaySnapshotData snapshot, OverlayLayer layer)
    {
        // 1.0.89（用户：BP 总览 改名「赛后数据」，按实际比赛横条重做）：
        // 整条 = 左队伍面板 + 中间内容 + 右队伍面板。按用户要求：不画队徽，左右两端是纯队伍主题色 + 黑色队名；
        // 整块背景纯黑；立绘格背景 = 上黑下队伍主题色的竖向渐变（与转场页同款）。
        // 顶部信息条：监管 ban 2 格（本局没 ban 就画锁）+ 「第 N 局 上半局 / GAME N FIRST HALF」+ 本局监管 ban 掉的 4 名求生者头像。
        if (!string.IsNullOrWhiteSpace(layer.ImagePath) && OverlayImages.Load(layer.ImagePath) is { } customBackground)
        {
            AddStretchedImage(root, width, height, customBackground);
        }

        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height,
            (int)OverlayOverviewLayout.DesignWidth, (int)OverlayOverviewLayout.DesignHeight);

        OverlayHalfInfo half = snapshot.CurrentHalfInfo;
        OverlaySlotPlan plan = snapshot.SlotPlan;

        // 2.1.8（用户第 7 条）：赛后数据只读**最近一次被确认的半场**；还没确认过任何半场时退回当前半场。
        OverlayHalfSummary? settled = snapshot.SettledHalf;

        // 2.3.1（用户）：左右队伍 / 主题色 / 立绘卡也按**上一已确认半场的选边**取；
        // 不能再用当前半场的 TeamForCamp —— 上下半场交换选边时会把队伍左右画反。
        OverlayTeamInfo survivorTeam;
        OverlayTeamInfo hunterTeam;
        if (settled != null)
        {
            bool settledHomeIsSurvivor = settled.HomeCamp == PlayerCamp.Sur;
            survivorTeam = settledHomeIsSurvivor ? snapshot.Team1 : snapshot.Team2;
            hunterTeam = settledHomeIsSurvivor ? snapshot.Team2 : snapshot.Team1;
        }
        else
        {
            survivorTeam = snapshot.TeamForCamp(PlayerCamp.Sur);
            hunterTeam = snapshot.TeamForCamp(PlayerCamp.Hun);
        }

        // 整块纯黑底。
        AddSolidRect(canvas, mapper.Map(new Rect(0, 0,
            OverlayOverviewLayout.DesignWidth, OverlayOverviewLayout.DesignHeight)), Brushes.Black);

        // 左右两端：纯队伍主题色 + 黑色队名（队徽按用户要求不画）。
        AddOverviewTeamPanel(canvas, mapper, OverlayOverviewLayout.LeftTeamPanel, survivorTeam,
            "FifthPersonaOverviewTeamLeft");
        AddOverviewTeamPanel(canvas, mapper, OverlayOverviewLayout.RightTeamPanel, hunterTeam,
            "FifthPersonaOverviewTeamRight");

        // 顶部信息条。
        AddBand(canvas, mapper.Map(OverlayOverviewLayout.TopStrip), "#FF111111", mapper.Px(6), "#33FFFFFF");

        // 2.3.1（用户）：ban 格数量跟本局 BP 设置走，不再固定 2 / 4 格。
        int hunterBanCount = settled?.HunterBanCount
                             ?? snapshot.SlotPlan.CountOf(OverlaySlotArea.HunterBan);
        int survivorBanCount = settled?.SurvivorBanCount
                               ?? snapshot.SlotPlan.CountOf(OverlaySlotArea.SurvivorBan);
        hunterBanCount = Math.Clamp(hunterBanCount, 0, 64);
        survivorBanCount = Math.Clamp(survivorBanCount, 0, 64);

        // 监管 ban：有 ban 画角色图标，没有就画锁。
        for (int i = 0; i < hunterBanCount; i++)
        {
            Rect slot = mapper.Map(OverlayOverviewLayout.HunterBanSlotDynamic(i, hunterBanCount));
            AddSolidRect(canvas, slot, Brush("#FF1E1E1E"));
            string? banned = settled != null
                ? (i < settled.HunterBans.Count ? settled.HunterBans[i] : null)
                : (i < snapshot.HunterBans.Count ? snapshot.HunterBans[i].Name : null);
            if (!string.IsNullOrWhiteSpace(banned))
            {
                AddCoverImage(canvas, slot,
                    OverlayPoolImages.Load(snapshot.ImageFor(PlayerCamp.Hun, banned), DecodeWidth(slot.Width)),
                    "FifthPersonaOverviewHunterBan" + i.ToString(CultureInfo.InvariantCulture));
                continue;
            }

            Rect lockSlot = new(slot.X + slot.Width * 0.33, slot.Y + slot.Height * 0.18,
                slot.Width * 0.34, slot.Height * 0.64);
            AddOverlayImage(canvas, lockSlot, "CurrentBanLock.png",
                "FifthPersonaOverviewHunterBanLock" + i.ToString(CultureInfo.InvariantCulture), 0.9);
        }

        // 局数 + 半场（双语）。
        int gameNumber = Math.Max(1, settled?.BoNumber ?? half.BoNumber);
        bool upperHalf = (settled?.Half ?? half.Half) == MatchHalf.Upper;
        AddText(canvas, mapper.Map(OverlayOverviewLayout.GameTitle),
            $"第{ChineseNumber(gameNumber)}局 {(upperHalf ? "上半局" : "下半局")}", mapper.Px(20), Brushes.White,
            FontWeights.Bold, TextAlignment.Center, name: "FifthPersonaOverviewGameTitle", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayOverviewLayout.GameTitleEn),
            $"GAME {gameNumber.ToString(CultureInfo.InvariantCulture)} {(upperHalf ? "FIRST HALF" : "SECOND HALF")}",
            mapper.Px(12), Brush("#D9FFFFFF"), FontWeights.SemiBold, TextAlignment.Center,
            name: "FifthPersonaOverviewGameTitleEn", centerVertically: true);

        // 顶部条右侧：本局监管 ban 掉的求生者头像（数量 = 本半场设置）。
        for (int i = 0; i < survivorBanCount; i++)
        {
            Rect slot = mapper.Map(OverlayOverviewLayout.SurvivorBanSlotDynamic(i, survivorBanCount));
            AddSolidRect(canvas, slot, Brush("#FF1E1E1E"));
            string? banned = settled != null
                ? (i < settled.SurvivorBans.Count ? settled.SurvivorBans[i] : null)
                : (i < snapshot.SurvivorBans.Count ? snapshot.SurvivorBans[i].Name : null);
            if (string.IsNullOrWhiteSpace(banned)) continue;

            // 实拍里这 4 个头像偏灰暗，用「灰度 + 裁切铺满」贴近原图。
            AddCoverImage(canvas, slot,
                OverlayPoolImages.Load(snapshot.ImageFor(PlayerCamp.Sur, banned), DecodeWidth(slot.Width)),
                "FifthPersonaOverviewSurvivorBan" + i.ToString(CultureInfo.InvariantCulture), grayscale: true);
        }

        // 4 名求生者卡：上黑下主题色渐变 + 四分之三立绘（贴底、居中）。
        string[] settledSurvivorPicks = settled?.SurvivorPicks
            .Where(name => !string.IsNullOrWhiteSpace(name)).Take(4).ToArray() ?? Array.Empty<string>();
        var survivors = snapshot.Lineup.Where(player => player.Camp == PlayerCamp.Sur).Take(4).ToList();
        int nextPick = settled != null ? -1 : PickingIndexFor(plan, OverlaySlotArea.SurvivorPick, layer);
        for (int i = 0; i < OverlayOverviewLayout.PlayerCards.Count; i++)
        {
            Rect card = mapper.Map(OverlayOverviewLayout.PlayerCards[i]);
            AddSolidRect(canvas, card,
                OverlayCutSceneLayout.CardGradientBrush(survivorTeam.ThemeColor, PlayerCamp.Sur));

            string survivorName = settled != null
                ? (i < settledSurvivorPicks.Length ? settledSurvivorPicks[i] : string.Empty)
                : (i < survivors.Count ? survivors[i].CharacterName : string.Empty);
            if (!string.IsNullOrWhiteSpace(survivorName))
            {
                string? fullPath = snapshot.FullImageFor(PlayerCamp.Sur, survivorName);
                // 用户 2.3.0：赛后数据 4 求生 + 监管立绘要"一样大" —— 统一按展示框高铺满（高一致、宽裁切）。
                AddPickPortrait(canvas, card, OverlayPoolImages.Load(fullPath),
                    "FifthPersonaOverviewPlayer" + i.ToString(CultureInfo.InvariantCulture), PlayerCamp.Sur,
                    sourcePath: fullPath, subject: survivorName, fillFrameHeight: true,
                    surface: PortraitSurface.Overview);
            }

            if (nextPick == i)
            {
                AddPickingBorder(card, "overview:survivorPick:" + i.ToString(CultureInfo.InvariantCulture));
            }
        }

        // 中央本局比分（求生逃脱数 : 监管淘汰数）。
        PlayerCamp scoreHomeCamp = settled?.HomeCamp ?? half.HomeCamp;
        int scoreHomeScore = settled?.HomeScore ?? half.HomeScore;
        int scoreAwayScore = settled?.AwayScore ?? half.AwayScore;
        int survivorScore = scoreHomeCamp == PlayerCamp.Sur ? scoreHomeScore : scoreAwayScore;
        int hunterScore = scoreHomeCamp == PlayerCamp.Sur ? scoreAwayScore : scoreHomeScore;
        string scoreText = $"{survivorScore.ToString(CultureInfo.InvariantCulture)}:" +
                           hunterScore.ToString(CultureInfo.InvariantCulture);
        // 1.0.91（用户：比分背后垫一层当前局的地图）：先铺地图素材（裁切铺满），压一层暗罩，再画比分。
        Rect scoreRect = mapper.Map(OverlayOverviewLayout.ScorePanel);
        AddCoverImage(canvas, scoreRect,
            OverlayPoolImages.Load(snapshot.MapImageFor(settled?.MapName ?? half.MapName), DecodeWidth(scoreRect.Width)),
            "FifthPersonaOverviewScoreMap");
        AddSolidRect(canvas, scoreRect, Brush("#B0000000"));
        AddText(canvas, scoreRect, scoreText,
            mapper.Px(FitFontSize(scoreText, OverlayOverviewLayout.ScoreMaxFont,
                OverlayOverviewLayout.ScorePanel.Width - 8)),
            Brushes.White, FontWeights.Bold, TextAlignment.Center,
            name: "FifthPersonaOverviewScore", centerVertically: true);

        // 监管者卡：同款渐变 + 大立绘。
        Rect hunterCard = mapper.Map(OverlayOverviewLayout.HunterCard);
        AddSolidRect(canvas, hunterCard,
            OverlayCutSceneLayout.CardGradientBrush(hunterTeam.ThemeColor, PlayerCamp.Hun));
        string? settledHunterPick = settled?.HunterPicks.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
        OverlayLineupPlayer? hunter = string.IsNullOrWhiteSpace(settledHunterPick)
            ? snapshot.Lineup.FirstOrDefault(player => player.Camp == PlayerCamp.Hun)
            : new OverlayLineupPlayer(string.Empty, PlayerCamp.Hun, settledHunterPick!, Array.Empty<int>());
        if (hunter != null)
        {
            string? hunterPath = snapshot.FullImageFor(PlayerCamp.Hun, hunter.CharacterName);
            AddPickPortrait(canvas, hunterCard, OverlayPoolImages.Load(hunterPath), "FifthPersonaOverviewHunter",
                PlayerCamp.Hun, sourcePath: hunterPath, subject: hunter.CharacterName, fillFrameHeight: true,
                surface: PortraitSurface.Overview);
        }

        if (settled == null && plan.CountOf(OverlaySlotArea.HunterPick) > 0 && nextPick < 0
            && PickingIndexFor(plan, OverlaySlotArea.HunterPick, layer) == 0)
        {
            AddPickingBorder(hunterCard, "overview:hunterPick");
        }
    }

    /// <summary>赛后数据左右两端：纯队伍主题色 + 黑色队名（1.0.89；队徽按要求不画）。</summary>
    private void AddOverviewTeamPanel(Canvas canvas, OverlayCanvasMapper mapper, Rect panelDesign,
        OverlayTeamInfo team, string name)
    {
        AddSolidRect(canvas, mapper.Map(panelDesign), TeamBrush(team));
        AddText(canvas, mapper.Map(panelDesign), team.DisplayName,
            mapper.Px(FitFontSize(team.DisplayName, OverlayOverviewLayout.TeamNameMaxFont,
                panelDesign.Width - OverlayOverviewLayout.TeamNamePadding * 2)),
            Brushes.Black, FontWeights.Bold, TextAlignment.Center, name: name, centerVertically: true);
    }

    // ---------------------------------------------------------------- 转场（A4）

    private void BuildCutScene(Grid root, int width, int height, OverlaySnapshotData snapshot, OverlayLayer layer)
    {
        // 1.0.84（用户：按实际比赛转场页重做）：顶部信息条（纯主题色 + 队名 + W/D 数字 + 中央局数/地图/半场）、
        // 左 2×2 求生者卡、右侧监管者大卡；每张卡底部一条 72px 黑带 = 选手 ID + 我们设置的最终天赋图标。
        // 不再铺 cutScene.png 皮肤（配色完全由队伍主题色决定）；用户上传的背景图仍作为最底层兜底。
        if (!string.IsNullOrWhiteSpace(layer.ImagePath) && OverlayImages.Load(layer.ImagePath) is { } customBackground)
        {
            AddStretchedImage(root, width, height, customBackground);
        }

        Canvas canvas = NewCanvas(root, width, height);
        var mapper = OverlayCanvasMapper.For(width, height,
            (int)OverlayCutSceneLayout.DesignWidth, (int)OverlayCutSceneLayout.DesignHeight);

        OverlayTeamInfo survivorTeam = snapshot.TeamForCamp(PlayerCamp.Sur);
        OverlayTeamInfo hunterTeam = snapshot.TeamForCamp(PlayerCamp.Hun);

        // 整屏黑底：卡与卡之间的缝隙 / 中央没有地图素材时的底色。
        AddSolidRect(canvas, mapper.Map(new Rect(0, 0,
            OverlayCutSceneLayout.DesignWidth, OverlayCutSceneLayout.DesignHeight)), Brushes.Black);

        // ---- 顶部信息条：左右队伍面板纯主题色 ----
        AddSolidRect(canvas, mapper.Map(OverlayCutSceneLayout.LeftPanel), TeamBrush(survivorTeam));
        AddSolidRect(canvas, mapper.Map(OverlayCutSceneLayout.RightPanel), TeamBrush(hunterTeam));

        // 中央：本局地图素材裁切铺满（比例不符就裁），再压一层暗罩让白字可读。
        Rect cutMapRect = mapper.Map(OverlayCutSceneLayout.CenterPanel);
        AddCoverImage(canvas, cutMapRect,
            OverlayPoolImages.Load(snapshot.MapImageFor(snapshot.CurrentHalfInfo.MapName), DecodeWidth(cutMapRect.Width)),
            "FifthPersonaCutMapImage");
        AddSolidRect(canvas, mapper.Map(OverlayCutSceneLayout.CenterPanel), Brush("#7A000000"));

        // 队名（队徽已去掉：原图里队徽 + 队名的位置全部给队名）+ 四个 W / D 大数字。
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.LeftTeamName), survivorTeam.DisplayName,
            mapper.Px(FitFontSize(survivorTeam.DisplayName, 66, OverlayCutSceneLayout.LeftTeamName.Width)),
            Brushes.Black, FontWeights.Bold, TextAlignment.Center,
            name: "FifthPersonaCutTeamLeft", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.RightTeamName), hunterTeam.DisplayName,
            mapper.Px(FitFontSize(hunterTeam.DisplayName, 66, OverlayCutSceneLayout.RightTeamName.Width)),
            Brushes.Black, FontWeights.Bold, TextAlignment.Center,
            name: "FifthPersonaCutTeamRight", centerVertically: true);

        OverlayBpScore score = snapshot.BpScore;
        AddCutSceneDigit(canvas, mapper, OverlayCutSceneLayout.LeftWinsNumber,
            OverlayCutSceneLayout.LeftWinsLabel, score.WinsFor(survivorTeam.Index), "W", "FifthPersonaCutLeftW");
        AddCutSceneDigit(canvas, mapper, OverlayCutSceneLayout.LeftDrawsNumber,
            OverlayCutSceneLayout.LeftDrawsLabel, score.Draws, "D", "FifthPersonaCutLeftD");
        AddCutSceneDigit(canvas, mapper, OverlayCutSceneLayout.RightWinsNumber,
            OverlayCutSceneLayout.RightWinsLabel, score.WinsFor(hunterTeam.Index), "W", "FifthPersonaCutRightW");
        AddCutSceneDigit(canvas, mapper, OverlayCutSceneLayout.RightDrawsNumber,
            OverlayCutSceneLayout.RightDrawsLabel, score.Draws, "D", "FifthPersonaCutRightD");

        // 中央：局数（第一局 / GAME 1）、地图名、半场（下半局 / SECOND HALF）。
        OverlayHalfInfo half = snapshot.CurrentHalfInfo;
        int gameNumber = Math.Max(1, half.BoNumber);
        bool upperHalf = half.Half == MatchHalf.Upper;
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.CenterGameTitle),
            $"第{ChineseNumber(gameNumber)}局", mapper.Px(30), Brushes.White, FontWeights.Bold,
            TextAlignment.Left, name: "FifthPersonaCutGameTitle", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.CenterGameTitleEn),
            $"GAME {gameNumber.ToString(CultureInfo.InvariantCulture)}", mapper.Px(16), Brush("#D9FFFFFF"),
            FontWeights.SemiBold, TextAlignment.Left, name: "FifthPersonaCutGameTitleEn", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.CenterHalfTitle),
            upperHalf ? "上半局" : "下半局", mapper.Px(30), Brushes.White, FontWeights.Bold,
            TextAlignment.Right, name: "FifthPersonaCutHalfTitle", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.CenterHalfTitleEn),
            upperHalf ? "FIRST HALF" : "SECOND HALF", mapper.Px(16), Brush("#D9FFFFFF"), FontWeights.SemiBold,
            TextAlignment.Right, name: "FifthPersonaCutHalfTitleEn", centerVertically: true);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.CenterMapName),
            half.MapDisplay,
            mapper.Px(FitFontSize(half.MapDisplay, 52, OverlayCutSceneLayout.CenterMapName.Width)),
            Brushes.White, FontWeights.Bold, TextAlignment.Center,
            name: "FifthPersonaCutMap", centerVertically: true);

        // ---- 左 2×2 求生者卡：上黑下主题色渐变 + 四分之三立绘 + 底部黑带（ID + 天赋图标） ----
        var survivors = snapshot.Lineup.Where(player => player.Camp == PlayerCamp.Sur).Take(4).ToList();
        for (int i = 0; i < OverlayCutSceneLayout.PlayerCards.Count; i++)
        {
            Rect card = mapper.Map(OverlayCutSceneLayout.PlayerCards[i]);
            Rect band = mapper.Map(OverlayCutSceneLayout.PlayerBand(i));
            AddSolidRect(canvas, card,
                OverlayCutSceneLayout.CardGradientBrush(survivorTeam.ThemeColor, PlayerCamp.Sur));
            if (i >= survivors.Count)
            {
                AddBand(canvas, band, "#FF000000", 0);
                continue;
            }

            OverlayLineupPlayer player = survivors[i];
            string? fullPath = snapshot.FullImageFor(PlayerCamp.Sur, player.CharacterName);
            // 2.2.1（用户确认）：透明包围盒为基准取内容上 3/4，等比放进立绘格、**内容下边缘贴格下边**。
            AddPickPortrait(canvas, mapper.Map(OverlayCutSceneLayout.PlayerPortrait(i)),
                OverlayPoolImages.Load(fullPath),
                "FifthPersonaCutPlayer" + i.ToString(CultureInfo.InvariantCulture), PlayerCamp.Sur,
                sourcePath: fullPath, subject: player.CharacterName,
                surface: PortraitSurface.CutScene);
            AddBand(canvas, band, "#FF000000", 0);
            AddText(canvas, mapper.Map(OverlayCutSceneLayout.BandId(OverlayCutSceneLayout.PlayerBand(i))),
                player.DisplayId, mapper.Px(32), Brushes.White, FontWeights.SemiBold, TextAlignment.Left,
                name: "FifthPersonaCutPlayerId" + i.ToString(CultureInfo.InvariantCulture), centerVertically: true);
            AddTalentIconRow(canvas, mapper, OverlayCutSceneLayout.PlayerBand(i), PlayerCamp.Sur, player.Talents,
                "FifthPersonaCutPlayerTalent" + i.ToString(CultureInfo.InvariantCulture));
        }

        // ---- 右侧监管者大卡 ----
        OverlayLineupPlayer? hunter = snapshot.Lineup.FirstOrDefault(player => player.Camp == PlayerCamp.Hun);
        AddSolidRect(canvas, mapper.Map(OverlayCutSceneLayout.HunterCard),
            OverlayCutSceneLayout.CardGradientBrush(hunterTeam.ThemeColor, PlayerCamp.Hun));
        if (hunter == null)
        {
            AddBand(canvas, mapper.Map(OverlayCutSceneLayout.HunterBand), "#FF000000", 0);
            return;
        }

        string? hunterFullPath = snapshot.FullImageFor(PlayerCamp.Hun, hunter.CharacterName);
        // 2.2.1（用户确认）：监管取内容上 3/5，等比放进立绘格、**内容下边缘贴格下边**。
        AddPickPortrait(canvas, mapper.Map(OverlayCutSceneLayout.HunterPortrait),
            OverlayPoolImages.Load(hunterFullPath), "FifthPersonaCutHunter", PlayerCamp.Hun,
            sourcePath: hunterFullPath, subject: hunter.CharacterName,
            surface: PortraitSurface.CutScene);
        AddBand(canvas, mapper.Map(OverlayCutSceneLayout.HunterBand), "#FF000000", 0);
        AddText(canvas, mapper.Map(OverlayCutSceneLayout.BandId(OverlayCutSceneLayout.HunterBand,
                OverlayCutSceneLayout.HunterIdOffsetX)),
            hunter.DisplayId, mapper.Px(32), Brushes.White, FontWeights.SemiBold, TextAlignment.Left,
            name: "FifthPersonaCutHunterId", centerVertically: true);
        // 2.2.0：监管辅助特质（用户 q11）画在监管天赋右侧，天赋行左移腾位。
        AddTalentIconRow(canvas, mapper, OverlayCutSceneLayout.HunterBand, PlayerCamp.Hun, hunter.Talents,
            "FifthPersonaCutHunterTalent", hunterTeam.TraitKey);
    }

    /// <summary>
    /// 字号自适应：给了最大字号与可用宽度，按实测文本宽度等比缩小（0.5 取整、不低于 24）。
    /// 用于转场页的队名 / 地图名 —— 尽量不用省略号，长名字自己变小。
    /// </summary>
    /// <summary>自检探针（2.3.0）：队伍一/二得分里「本局小分」的字号随字数自适应的计算结果。</summary>
    internal static double TeamScoreNumberFontForProbe(string? text)
        => FitFontSize(text, OverlayTeamScoreLayout.BigNumberFont,
            OverlayTeamScoreLayout.BigNumber.Width - 4);

    private static double FitFontSize(string? text, double maxFontSize, double maxWidth)
    {
        if (string.IsNullOrWhiteSpace(text) || maxWidth <= 1) return maxFontSize;
        double measured = OverlayBpLayout.MeasureTeamNameWidth(text, maxFontSize);
        if (measured <= maxWidth || measured <= 0.5) return maxFontSize;
        double fitted = maxFontSize * maxWidth / measured;
        return Math.Max(24, Math.Floor(fitted * 2) / 2);
    }

    /// <summary>转场页顶部的一个大数字 + 下面的 W / D 标签（黑色普惠体）。</summary>
    private void AddCutSceneDigit(Canvas canvas, OverlayCanvasMapper mapper, Rect numberDesign, Rect labelDesign,
        int value, string label, string name)
    {
        AddText(canvas, mapper.Map(numberDesign), value.ToString(CultureInfo.InvariantCulture), mapper.Px(78),
            Brushes.Black, FontWeights.Bold, TextAlignment.Center, name: name, centerVertically: true);
        AddText(canvas, mapper.Map(labelDesign), label, mapper.Px(24), Brushes.Black, FontWeights.Bold,
            TextAlignment.Center, name: name + "Label", centerVertically: true);
    }

    /// <summary>铺一块纯色 / 渐变矩形（转场页的队伍面板、卡片底色）。</summary>
    private void AddSolidRect(Canvas canvas, Rect rect, Brush brush)
    {
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Background = brush,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);
    }

    /// <summary>转场页卡底黑带里的一排**最终天赋图标**（右对齐；没设天赋就不画）。</summary>
    private void AddTalentIconRow(Canvas canvas, OverlayCanvasMapper mapper, Rect bandDesign, PlayerCamp camp,
        IReadOnlyList<int> talents, string namePrefix, string? traitKey = null)
    {
        double size = mapper.Px(OverlayCutSceneLayout.TalentIconSize);
        double gap = mapper.Px(OverlayCutSceneLayout.TalentIconGap);
        double right = mapper.Px(bandDesign.X + bandDesign.Width) - mapper.Px(OverlayCutSceneLayout.TalentIconRightPadding);
        double top = mapper.Px(bandDesign.Y +
            (bandDesign.Height - OverlayCutSceneLayout.TalentIconSize) / 2);

        // 2.2.0（用户 q11 / r2q11）：监管辅助特质图标画在**天赋图标行右侧**（转场监管大卡底部黑带最右），
        // 天赋行整体再左移一个「图标 + 间距」腾出位置；未选特质 = 不画，天赋行位置与旧版完全一致。
        // 2.2.1（用户：特质和天赋要一样大）：两套素材的透明留白比例不同（天赋可见高 ≈ 画布的 82%、特质 ≈ 67%），
        // 所以按 **alpha 内容包围盒**把特质图标等比放大到「可见内容高 = 本行天赋图标的平均可见内容高」，
        // 中心对齐在同一槽位（可轻微超出 54×54 槽位）。
        if (TraitCatalog.ByKey(traitKey) is { } trait && TraitCatalog.Get(trait, white: true) is BitmapSource traitIcon)
        {
            double targetVisible = 0.82 * size;   // 没有天赋图标时的兜底（测得天赋平均可见高 = 82% 画布）
            int measured = 0;
            double visibleSum = 0;
            for (int i = 0; i < talents.Count; i++)
            {
                if (TalentIcons.Get(camp, talents[i]) is not BitmapSource talentBitmap) continue;
                Int32Rect talentBounds = ImageAlphaBounds.Compute(talentBitmap);
                if (talentBounds.Height <= 0) continue;
                visibleSum += talentBounds.Height * size / Math.Max(1, talentBitmap.PixelHeight);
                measured++;
            }
            if (measured > 0) targetVisible = visibleSum / measured;

            Int32Rect traitBounds = ImageAlphaBounds.Compute(traitIcon);
            double traitVisibleRatio = traitBounds.Height > 0
                ? (double)traitBounds.Height / Math.Max(1, traitIcon.PixelHeight)
                : 1.0;
            double traitSize = Math.Clamp(targetVisible / Math.Max(0.05, traitVisibleRatio), size, size * 1.6);
            double centerX = right - size / 2;
            double traitLeft = centerX - traitSize / 2;
            double traitTop = top + size / 2 - traitSize / 2;
            var traitVisual = new Image
            {
                Source = traitIcon,
                Width = traitSize,
                Height = traitSize,
                Stretch = Stretch.Uniform,
                Name = namePrefix + "Trait",
                IsHitTestVisible = false,
            };
            RenderOptions.SetBitmapScalingMode(traitVisual, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(traitVisual, traitLeft);
            Canvas.SetTop(traitVisual, traitTop);
            canvas.Children.Add(traitVisual);
            _imageRuns?.Add(new OverlayImageRun(namePrefix + "Trait", Stretch.Uniform,
                new Int32Rect(0, 0, traitIcon.PixelWidth, traitIcon.PixelHeight),
                traitIcon.PixelWidth, traitIcon.PixelHeight,
                new Rect(traitLeft, traitTop, traitSize, traitSize), true,
                new Rect(traitLeft, traitTop, traitSize, traitSize),
                TraitCatalog.ResourcePath(trait, white: true), trait.DisplayName));
            right -= size + gap;
        }

        if (talents.Count == 0) return;

        double total = talents.Count * size + (talents.Count - 1) * gap;
        double left = right - total;

        for (int i = 0; i < talents.Count; i++)
        {
            if (TalentIcons.Get(camp, talents[i]) is not { } icon) continue;
            var visual = new Image
            {
                Source = icon,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Name = namePrefix + i.ToString(CultureInfo.InvariantCulture),
                IsHitTestVisible = false,
            };
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            double iconLeft = left + i * (size + gap);
            Canvas.SetLeft(visual, iconLeft);
            Canvas.SetTop(visual, top);
            canvas.Children.Add(visual);
            if (icon is BitmapSource bitmap)
            {
                _imageRuns?.Add(new OverlayImageRun(namePrefix + i.ToString(CultureInfo.InvariantCulture),
                    Stretch.Uniform, new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight),
                    bitmap.PixelWidth, bitmap.PixelHeight, new Rect(iconLeft, top, size, size), true,
                    new Rect(iconLeft, top, size, size), string.Empty, string.Empty));
            }
        }
    }

    // ---------------------------------------------------------------- 自定义层 / 占位 / 基础绘制

    private static void BuildPlaceholder(Grid root, int width, int height, string? asset, string text,
        OverlayLayer? layer = null)
    {
        AddBackground(root, width, height, asset, layer?.ImagePath);
        var label = new TextBlock
        {
            Text = text,
            FontFamily = OverlayFonts.Family,
            FontSize = Math.Max(24, Math.Min(width, height) * 0.06),
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            Name = "FifthPersonaPlaceholder",
            IsHitTestVisible = false,
        };
        label.Width = width;
        label.Height = height;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(label);
    }

    /// <summary>
    /// **元素背景**（1.0.69 P2）：颜色铺满元素矩形，图片按 <see cref="OverlayBackgroundStretch"/>
    /// 画在颜色之上、并裁切到元素矩形；两者都在该元素内容**之前**加入 canvas，所以内容盖在背景上。
    ///
    /// <para>默认（颜色空 + 图片空）**一个 WPF 子元素都不加** → 1.0.69 的渲染结果逐字节不变。
    /// 图片缺失 / 解码失败只跳过图片层，不画"缺图"文字、不影响元素内容。</para>
    /// </summary>
    private void AddElementBackground(Canvas canvas, Rect rect, IOverlayElement element)
    {
        if (!(rect.Width > 0) || !(rect.Height > 0)) return;

        bool hasColor = OverlayBackground.TryParseColor(element.BackgroundColor, out Color color);
        string imagePath = element.BackgroundImagePath;
        bool configured = hasColor || !string.IsNullOrWhiteSpace(imagePath);
        if (!configured) return;

        if (hasColor)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var fill = new Border
            {
                Width = Math.Max(1, rect.Width),
                Height = Math.Max(1, rect.Height),
                Background = brush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(fill, rect.X);
            Canvas.SetTop(fill, rect.Y);
            canvas.Children.Add(fill);
        }

        ImageSource? image = string.IsNullOrWhiteSpace(imagePath) ? null : OverlayBackground.LoadImage(imagePath);
        int imageIndex = -1;
        Rect imageRect = rect;
        if (image is BitmapSource bitmap)
        {
            int pixelWidth = Math.Max(1, bitmap.PixelWidth);
            int pixelHeight = Math.Max(1, bitmap.PixelHeight);
            var clip = new Border
            {
                Width = Math.Max(1, rect.Width),
                Height = Math.Max(1, rect.Height),
                ClipToBounds = true,
                IsHitTestVisible = false,
            };
            var visual = new Image
            {
                Source = bitmap,
                Name = "FifthPersonaElementBackground",
                IsHitTestVisible = false,
            };
            Stretch stretch = ToWpfStretch(element.BackgroundStretch);
            if (element.BackgroundStretch == OverlayBackgroundStretch.None)
            {
                // 原始尺寸居中：不设 Width / Height，Image 用自然尺寸，居中裁剪到元素矩形。
                visual.Stretch = Stretch.None;
                visual.HorizontalAlignment = HorizontalAlignment.Center;
                visual.VerticalAlignment = VerticalAlignment.Center;
            }
            else
            {
                visual.Width = Math.Max(1, rect.Width);
                visual.Height = Math.Max(1, rect.Height);
                visual.Stretch = stretch;
            }

            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            clip.Child = visual;
            Canvas.SetLeft(clip, rect.X);
            Canvas.SetTop(clip, rect.Y);
            canvas.Children.Add(clip);
            imageIndex = canvas.Children.Count - 1;
            imageRect = StretchContentRect(rect, pixelWidth, pixelHeight, element.BackgroundStretch);
            _imageRuns?.Add(new OverlayImageRun("FifthPersonaElementBackground", stretch,
                new Int32Rect(0, 0, pixelWidth, pixelHeight), pixelWidth, pixelHeight, rect, true,
                imageRect, imagePath, element.DisplayName));
        }

        _elementBackgrounds?.Add(new OverlayElementBackgroundRun(element.ElementKey, element.DisplayName,
            hasColor ? element.BackgroundColor : string.Empty,
            imagePath, element.BackgroundStretch, rect, image != null, imageIndex));
    }

    /// <summary>元素背景的拉伸方式 → WPF <see cref="Stretch"/>。</summary>
    private static Stretch ToWpfStretch(OverlayBackgroundStretch stretch) => stretch switch
    {
        OverlayBackgroundStretch.Fill => Stretch.Fill,
        OverlayBackgroundStretch.Uniform => Stretch.Uniform,
        OverlayBackgroundStretch.UniformToFill => Stretch.UniformToFill,
        OverlayBackgroundStretch.None => Stretch.None,
        _ => Stretch.Fill,
    };

    /// <summary>
    /// 图片按拉伸方式画进元素矩形后的实际内容矩形（探针 / 自检用）。
    /// <c>None</c> = 原始像素尺寸居中；<c>Uniform</c> 等比完整放进；<c>UniformToFill</c> 等比铺满（可能大于矩形）。
    /// </summary>
    private static Rect StretchContentRect(Rect rect, int pixelWidth, int pixelHeight,
        OverlayBackgroundStretch stretch)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) return rect;
        switch (stretch)
        {
            case OverlayBackgroundStretch.None:
                return new Rect(rect.X + (rect.Width - pixelWidth) / 2,
                    rect.Y + (rect.Height - pixelHeight) / 2, pixelWidth, pixelHeight);

            case OverlayBackgroundStretch.Uniform:
            {
                double scale = Math.Min(rect.Width / pixelWidth, rect.Height / pixelHeight);
                double width = pixelWidth * scale;
                double height = pixelHeight * scale;
                return new Rect(rect.X + (rect.Width - width) / 2, rect.Y + (rect.Height - height) / 2,
                    width, height);
            }

            case OverlayBackgroundStretch.UniformToFill:
            {
                double scale = Math.Max(rect.Width / pixelWidth, rect.Height / pixelHeight);
                double width = pixelWidth * scale;
                double height = pixelHeight * scale;
                return new Rect(rect.X + (rect.Width - width) / 2, rect.Y + (rect.Height - height) / 2,
                    width, height);
            }

            default:
                return rect;
        }
    }

    /// <summary>
    /// 画背景：**自定义图优先**（非核心层），失败 / 没配置时回落到内置 EmbeddedResource 皮肤。
    /// 两者都是 <c>Stretch=Fill</c>（版式底图，与内置皮肤一致），内容（文字 / 比分 / 网格）由调用方再叠上去。
    /// </summary>
    private static void AddBackground(Grid root, int width, int height, string? asset, string? customImagePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customImagePath) && OverlayImages.Load(customImagePath) is { } custom)
        {
            AddStretchedImage(root, width, height, custom);
            return;
        }

        if (asset != null && OverlayAssets.Get(asset) is { } image)
        {
            AddStretchedImage(root, width, height, image);
            return;
        }

        var fallback = new Border
        {
            Width = width,
            Height = height,
            Background = Brush(asset == null ? "#CC1A2028" : "#CC401010"),
        };
        root.Children.Add(fallback);
    }

    /// <summary>铺一层纯色底（用于旧木纹/得分皮肤撤掉后的固定底色）。</summary>
    private static void AddSolidBackground(Grid root, int width, int height, string color)
    {
        root.Children.Add(new Border
        {
            Width = width,
            Height = height,
            Background = Brush(color),
        });
    }

    /// <summary>把图拉伸铺到画布上的**指定矩形**（1.0.98：合成控件的木板底）。</summary>
    private static void AddStretchedImageRect(Canvas canvas, Rect rect, ImageSource image)
    {
        var visual = new Image
        {
            Source = image,
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(visual, rect.X);
        Canvas.SetTop(visual, rect.Y);
        canvas.Children.Add(visual);
    }

    /// <summary>铺满整层的图片（Stretch=Fill、高质量缩放、不参与命中测试）。</summary>
    private static void AddStretchedImage(Grid root, int width, int height, ImageSource image)
    {
        var visual = new Image
        {
            Source = image,
            Width = width,
            Height = height,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        root.Children.Add(visual);
    }

    /// <summary>
    /// **自定义装饰层**：只画用户上传的图片（Stretch=Fill），不读取任何赛程数据、不叠加文字。
    /// 图片文件缺失 / 解码失败时画一块占位并说明原因（不抛异常，也不挡住其它图层）。
    /// </summary>
    private static void BuildCustomImage(Grid root, int width, int height, OverlayLayer layer)
    {
        if (OverlayImages.Load(layer.ImagePath) is { } image)
        {
            AddStretchedImage(root, width, height, image);
            return;
        }

        var background = new Border
        {
            Width = width,
            Height = height,
            Background = Brush("#CC1A2028"),
        };
        root.Children.Add(background);

        var label = new TextBlock
        {
            Text = "图片层 · 图片缺失",
            FontFamily = OverlayFonts.Family,
            FontSize = Math.Max(14, Math.Min(width, height) * 0.08),
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            Name = "FifthPersonaCustomImageMissing",
            IsHitTestVisible = false,
            Width = width,
        };
        root.Children.Add(label);
    }

    /// <summary>内容画布（绝对定位；不参与命中测试）。</summary>
    private static Canvas NewCanvas(Grid root, int width, int height)
    {
        var canvas = new Canvas
        {
            Width = width,
            Height = height,
            IsHitTestVisible = false,
        };
        root.Children.Add(canvas);
        return canvas;
    }

    private TextBlock Text(string text, double fontSize, Brush foreground, FontWeight weight,
        TextAlignment alignment, string name)
    {
        _texts?.Add(text);
        var block = new TextBlock
        {
            Text = text ?? string.Empty,
            FontFamily = OverlayFonts.Family,
            FontSize = Math.Max(8, fontSize),
            FontWeight = weight,
            Foreground = foreground,
            TextAlignment = alignment,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Name = name,
            IsHitTestVisible = false,
        };
        TextOptions.SetTextFormattingMode(block, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(block, TextRenderingMode.Grayscale);
        return block;
    }

    /// <summary>在画布上放一段文字（<paramref name="rect"/> 同时决定位置与可用宽度）。</summary>
    /// <summary>
    /// 整数 → 中文数字（1.0.70，用户要求「第一个 X 用一、二、三」）：1→一 … 10→十、11→十一、20→二十；
    /// 超出 99 时退回阿拉伯数字（BO 数实际不会超过 9）。
    /// </summary>
    private static string ChineseNumber(int value)
    {
        if (value <= 0) return value.ToString(CultureInfo.InvariantCulture);
        string[] digits = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九" };
        if (value < 10) return digits[value];
        if (value == 10) return "十";
        if (value < 20) return "十" + digits[value - 10];
        if (value < 100)
        {
            int tens = value / 10;
            int ones = value % 10;
            return digits[tens] + "十" + (ones == 0 ? string.Empty : digits[ones]);
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// **竖排文字**（1.0.69，用户要求）：把每个字符单独一行竖直堆叠（地图 BP 左侧「第X场」；1.0.72 起「第X局」已删）。
    /// 复用 <see cref="AddText"/>，因此每个字都进 RenderedTexts 探针（名字 = prefix + 序号）。
    /// </summary>
    private void AddVerticalText(Canvas canvas, double left, double top, double width, string text,
        double fontSize, Brush foreground, FontWeight weight, string namePrefix)
    {
        double lineHeight = Math.Max(1, fontSize + 3);
        for (int i = 0; i < text.Length; i++)
        {
            double y = top + i * lineHeight;
            AddText(canvas, new Rect(left, y, width, fontSize + 4), text[i].ToString(), fontSize,
                foreground, weight, TextAlignment.Center, wrap: false,
                name: namePrefix + i.ToString(CultureInfo.InvariantCulture), centerVertically: true);
        }
    }

    private void AddText(Canvas canvas, Rect rect, string text, double fontSize, Brush foreground,
        FontWeight weight, TextAlignment alignment, bool wrap = false, string name = "FifthPersonaText",
        bool centerVertically = false, double horizontalScale = 1, double opacity = 1.0,
        double centerOffsetY = 0)
    {
        TextBlock block = Text(text, fontSize, foreground, weight, alignment, name);
        if (opacity < 0.999) block.Opacity = Math.Clamp(opacity, 0.0, 1.0);
        if (Math.Abs(horizontalScale - 1) > 0.0001)
        {
            // 队名统一视觉宽度：只做水平缩放（≤5%），中心不变；字号仍如实记录在 OverlayTextRun.FontSize。
            block.RenderTransformOrigin = new Point(0.5, 0.5);
            block.RenderTransform = new ScaleTransform(horizontalScale, 1);
        }
        block.Width = Math.Max(1, rect.Width);
        block.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        block.TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        Canvas.SetLeft(block, rect.X);
        double centerY = 0;
        double top;
        if (centerVertically)
        {
            // BpPanel 的比分带：表里的 y = 文字的**垂直中心**（数字/中文的墨迹高度不一样，居中才不歪）。
            block.Measure(new Size(Math.Max(1, rect.Width), double.PositiveInfinity));
            top = rect.Y + (rect.Height - block.DesiredSize.Height) / 2 + centerOffsetY;
            Canvas.SetTop(block, top);
            centerY = top + block.DesiredSize.Height / 2;
        }
        else
        {
            top = rect.Y;
            Canvas.SetTop(block, rect.Y);
        }

        _textRuns?.Add(new OverlayTextRun(text ?? string.Empty, Math.Max(8, fontSize),
            Math.Max(1, rect.Width), block.TextTrimming == TextTrimming.CharacterEllipsis, centerY,
            horizontalScale, rect.X, top));
        canvas.Children.Add(block);
    }

    /// <summary>一块圆角底色（红线上限：大面板 10 / 小格 7）。</summary>
    private void AddBand(Canvas canvas, Rect rect, string hex, double cornerRadius, string? borderHex = null)
    {
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Background = Brush(hex),
            CornerRadius = new CornerRadius(cornerRadius),
            IsHitTestVisible = false,
        };
        if (borderHex != null)
        {
            border.BorderBrush = Brush(borderHex);
            border.BorderThickness = new Thickness(1);
        }

        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);
    }

    /// <summary>空槽位的底框（半透明黑 + 1px 白边 + 小圆角 7）。</summary>
    private void AddSlotFrame(Canvas canvas, Rect rect)
    {
        // **只描边不填底**：空槽位的底色由 bp.png 等皮肤自带的占位方块提供。
        // 填一层半透明底会让整块区域变成"逐像素 alpha 混合"（60fps 下 5 层半透明叠加会超预算）；
        // 描边只有 1px，既看得出槽位边界，又不增加合成成本。
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Background = Brushes.Transparent,
            BorderBrush = Brush("#66FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);
    }

    /// <summary>
    /// 按图适配规则铺一张图（裁切后 Uniform 放进槽位；绝不非等比拉伸）。
    /// <paramref name="grayscale"/> = true 时把**裁切后的图**转灰阶（Rec.601、保留 alpha；ban 地图用）。
    /// 给了 <paramref name="sourcePath"/> / <paramref name="subject"/> 就登记一条
    /// <see cref="OverlayImageRun"/> 供自检（地图卡缩略图）。
    /// </summary>
    /// <summary>
    /// **铺满式**画图（1.0.68）：`Stretch=UniformToFill` 裁切填满矩形 —— 用于地图卡缩略图
    /// （地图素材四周自带透明渐隐，fit 居中会在上下留透明/黑边；cover 直接裁进不透明主体）。
    /// </summary>
    /// <summary>
    /// 地图卡**不透明底图**（1.0.68）：池子地图素材四周是透明渐隐，直接 fit 会露黑边；
    /// 这里把源图裁到中间不透明主体区再 `UniformToFill` 铺满卡片，保证四边不透明。
    /// </summary>
    private void AddCoverBackdrop(Canvas canvas, Rect rect, ImageSource? image, bool grayscale)
    {
        if (image is not BitmapSource bitmap) return;
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        if (width < 8 || height < 8) return;

        // 1.0.75：衬底也不再硬编码「中间 60%×70%」，改为按 alpha 主体区裁切（红教堂等偏心图不再衬歪）。
        Int32Rect core = OverlayImageCrop.SubjectRect(bitmap);
        BitmapSource backdrop = OverlayImageCrop.Crop(bitmap, core);

        if (grayscale) backdrop = OverlayGrayscale.Of(backdrop) ?? backdrop;

        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        var visual = new Image
        {
            Source = backdrop,
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        border.Child = visual;
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);
    }

    private void AddCoverImage(Canvas canvas, Rect rect, ImageSource? image, string name,
        bool grayscale = false, string? sourcePath = null, string? subject = null,
        Stretch stretch = Stretch.UniformToFill)
    {
        if (image == null) return;

        // 1.0.75（用户反馈「红教堂地图的裁切不正」）：不再对整张图直接 UniformToFill，
        // 而是先按 alpha 主体区算出「主体居中、比例=卡片」的裁切矩形，再整段铺满卡片。
        // 用户要求地图缩略图**显示完整画面**时传 <see cref="Stretch.Uniform"/>：整张图画满高度、
        // 左右留白由下层 AddCoverBackdrop（主体区 cover）填满，于是不再裁掉地图两侧。
        Int32Rect crop = default;
        ImageSource? cropped = image;
        if (stretch != Stretch.Uniform && image is BitmapSource bitmap)
        {
            double aspect = rect.Width / Math.Max(1, rect.Height);
            crop = OverlayImageCrop.FitAspect(bitmap, aspect);
            cropped = OverlayImageCrop.Crop(bitmap, crop);
        }

        ImageSource? shown = grayscale ? OverlayGrayscale.Of(cropped) ?? cropped : cropped;
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        var visual = new Image
        {
            Source = shown,
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Stretch = stretch,
            Name = name,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        border.Child = visual;
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);

        if (image is BitmapSource source && (sourcePath != null || subject != null))
        {
            Int32Rect runCrop = crop.Width > 0 && crop.Height > 0
                ? crop
                : new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight);
            _imageRuns?.Add(new OverlayImageRun(name, stretch,
                runCrop,
                source.PixelWidth, source.PixelHeight, rect, true, rect,
                sourcePath ?? string.Empty, subject ?? string.Empty, grayscale));
        }
    }

    private void AddFittedImage(Canvas canvas, Rect rect, ImageSource? image, OverlayImageAnchor anchor,
        string name = "FifthPersonaImage", bool grayscale = false, string? sourcePath = null,
        string? subject = null)
    {
        if (image == null) return;

        ImageSource? fitted = OverlayImageFit.Fit(image, rect.Width, rect.Height, anchor) ?? image;
        if (grayscale) fitted = OverlayGrayscale.Of(fitted) ?? fitted;
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        var visual = new Image
        {
            Source = fitted,
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Stretch = Stretch.Uniform,
            Name = name,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        border.Child = visual;
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);

        if (image is BitmapSource bitmap && (sourcePath != null || subject != null))
        {
            Int32Rect crop = OverlayImageFit.CropRect(bitmap.PixelWidth, bitmap.PixelHeight,
                rect.Width, rect.Height, anchor);
            _imageRuns?.Add(new OverlayImageRun(name, Stretch.Uniform, crop,
                bitmap.PixelWidth, bitmap.PixelHeight, rect, true, rect,
                sourcePath ?? string.Empty, subject ?? string.Empty, grayscale));
        }
    }

    /// <summary>
    /// **pick 立绘**：<paramref name="topThreeQuarters"/> = true（全身立绘）时先把源图裁成**上 3/4**
    /// （宽度不变，高度 <c>ceil(源高 × 0.75)</c>）；false（回退图标）时用整张源图。
    /// 再把结果 <c>Stretch=Uniform</c> 放进槽位（展示框）并水平 + 垂直居中。
    /// 槽位矩形不变（求生 186×220 / 监管 770×220）；ban 位不调用这里（仍是完整图 + 灰阶）。
    /// 记录一条 <see cref="OverlayImageRun"/>（<see cref="OverlayImageRun.CropRect"/> = 上 3/4、
    /// <see cref="OverlayImageRun.ImageRect"/> = 裁切后按 Uniform 缩放的实际内容矩形）供自检断言。
    /// 1.0.88（用户：转场页立绘被裁切后的下边界要紧贴立绘格）：<paramref name="hugBottom"/> = true 时
    /// 内容按 Uniform 缩放后**底边贴着槽位底边**、水平居中（BP 的 pick 立绘仍用居中，不受影响）。
    /// </summary>
    /// <returns>新加入 canvas 的立绘 Border 索引；没有图片时是 -1。</returns>
    /// <summary>
    /// 2.1.7：把"最终画多宽"换算成解码宽度（向上取整、NaN/0 兜底 1）——
    /// 交给 <see cref="OverlayPoolImages.Load"/> 做 <c>DecodePixelWidth</c>，省下用不到的像素。
    /// </summary>
    private static int DecodeWidth(double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return 1;
        return (int)Math.Ceiling(width);
    }

    /// <summary>
    /// **一张立绘**（2.2.1 统一定稿）：以**透明包围盒（alpha 内容）**为裁切基准 ——
    /// 求生者取内容「上 3/4」、监管者取内容「上 3/5」，再 <c>Stretch=Uniform</c> 等比放进展示框，
    /// **内容下边缘紧贴展示框下边缘**（水平居中，不留白）。
    /// 回退的旧图标（<paramref name="portraitCrop"/> = false）保持整图 + 居中（旧行为不变）。
    /// 记录一条 <see cref="OverlayImageRun"/>：<see cref="OverlayImageRun.CropRect"/> = 实际裁切矩形、
    /// <see cref="OverlayImageRun.ImageRect"/> = 缩放后的内容矩形（下边 = 展示框下边）。
    /// </summary>
    private int AddPickPortrait(Canvas canvas, Rect rect, ImageSource? image, string name,
        PlayerCamp camp, bool portraitCrop = true, string? sourcePath = null, string? subject = null,
        double? cropRatio = null, bool fillFrameHeight = false,
        PortraitSurface surface = PortraitSurface.BpMain)
    {
        if (image is not BitmapSource bitmap) return -1;

        Rect drawRect = rect;
        int sourceWidth = Math.Max(1, bitmap.PixelWidth);
        int sourceHeight = Math.Max(1, bitmap.PixelHeight);

        // 2.2.1（用户确认口径）：裁切基准 = alpha 内容包围盒（先去掉四周透明边，人最大）；
        // 求生取内容上 3/4、监管取内容上 3/5。回退图标（非全身立绘）不裁。
        // 2.2.5：BP 主面板的女王蜂 / 牙医由调用方传 cropRatio=0.5 + fillFrameHeight=true（其余不变）。
        double contentRatio = cropRatio ?? (camp == PlayerCamp.Sur ? 0.75 : 0.6);
        Int32Rect crop = new(0, 0, sourceWidth, sourceHeight);
        if (portraitCrop)
        {
            // 2.3.1（用户）：网页编辑器保存的手动裁切优先（归一化源图坐标）。
            if (!string.IsNullOrWhiteSpace(subject)
                && PortraitCropStore.TryGet(camp, subject, out PortraitCropStore.PortraitCrop manual))
            {
                PortraitCropStore.PortraitCrop n = manual.Normalized();
                int x = Math.Clamp((int)Math.Round(n.X * sourceWidth), 0, sourceWidth - 1);
                int y = Math.Clamp((int)Math.Round(n.Y * sourceHeight), 0, sourceHeight - 1);
                int w = Math.Clamp((int)Math.Round(n.W * sourceWidth), 1, sourceWidth - x);
                int h = Math.Clamp((int)Math.Round(n.H * sourceHeight), 1, sourceHeight - y);
                // 2.3.1（用户）：转场页可在 BP 主面板的裁切基础上左右各扩 N 个源图像素；
                // 只扩大裁切框，不改变其它页面 / 不改显示框尺寸。
                if (surface == PortraitSurface.CutScene && n.CutExpandPx > 0)
                {
                    int pad = Math.Max(0, (int)Math.Round(n.CutExpandPx));
                    int left = Math.Max(0, x - pad);
                    int right = Math.Min(sourceWidth, x + w + pad);
                    x = left;
                    w = Math.Max(1, right - left);
                }
                crop = new Int32Rect(x, y, w, h);
            }
            else
            {
                Int32Rect content = ImageAlphaBounds.Compute(bitmap);
                if (content.Width > 0 && content.Height > 0)
                {
                    int cropHeight = Math.Max(1, Math.Min(content.Height,
                        (int)Math.Ceiling(content.Height * contentRatio)));
                    crop = new Int32Rect(content.X, content.Y, content.Width, cropHeight);
                }
            }
        }

        BitmapSource sourceBitmap = bitmap;
        try
        {
            var cropped = new CroppedBitmap(bitmap, crop);
            cropped.Freeze();
            sourceBitmap = cropped;
        }
        catch
        {
            // 极端尺寸 / 解码器限制：退回完整源图，至少不崩、不挡其它图层。
            crop = new Int32Rect(0, 0, sourceWidth, sourceHeight);
        }

        var border = new Border
        {
            Width = Math.Max(1, drawRect.Width),
            Height = Math.Max(1, drawRect.Height),
            ClipToBounds = true,
            IsHitTestVisible = false,
        };

        // Uniform 的实际内容矩形：scale = min(宽/裁切宽, 高/裁切高)。
        // 2.2.5：fillFrameHeight = 强制"高 = 展示框高"（可能超出框宽，由 Border.ClipToBounds 裁掉两侧；
        // 用于女王蜂 / 牙医在 BP 主面板"占满立绘框高度"的用户要求）。
        double scale = fillFrameHeight
            ? Math.Max(1, drawRect.Height) / crop.Height
            : Math.Min(Math.Max(1, drawRect.Width) / crop.Width, Math.Max(1, drawRect.Height) / crop.Height);
        double imageWidth = Math.Max(1, crop.Width * scale);
        double imageHeight = Math.Max(1, crop.Height * scale);

        // 2.2.1：全身立绘内容下边缘一律贴展示框下边（hugBottom）；回退图标保持居中。
        bool hugBottom = portraitCrop;
        var visual = hugBottom
            ? new Image
            {
                Source = sourceBitmap,
                Width = imageWidth,
                Height = imageHeight,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Name = name,
                IsHitTestVisible = false,
            }
            : new Image
            {
                Source = sourceBitmap,
                Width = Math.Max(1, drawRect.Width),
                Height = Math.Max(1, drawRect.Height),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Name = name,
                IsHitTestVisible = false,
            };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

        // 用户明确要求：立绘后方不要再垫同一张立绘的模糊副本，
        // 也不要深色遮罩；直接让立绘自身透明区域透出下层。
        UIElement borderChild = visual;

        border.Child = borderChild;
        Canvas.SetLeft(border, drawRect.X);
        Canvas.SetTop(border, drawRect.Y);
        canvas.Children.Add(border);

        var imageRect = hugBottom
            ? new Rect(drawRect.X + (Math.Max(1, drawRect.Width) - imageWidth) / 2,
                drawRect.Y + Math.Max(1, drawRect.Height) - imageHeight, imageWidth, imageHeight)
            : new Rect(drawRect.X + (Math.Max(1, drawRect.Width) - imageWidth) / 2,
                drawRect.Y + (Math.Max(1, drawRect.Height) - imageHeight) / 2, imageWidth, imageHeight);

        _imageRuns?.Add(new OverlayImageRun(name, Stretch.Uniform, crop, sourceWidth, sourceHeight,
            rect, true, imageRect, sourcePath ?? string.Empty, subject ?? string.Empty));
        return canvas.Children.Count - 1;
    }

    /// <summary>只画 1px 圆角描边、不填充（1.0.41：pick 立绘的展示框最后画，压在图片上方，保证框完整可见）。</summary>
    private void AddOutline(Canvas canvas, Rect rect, double cornerRadius, string borderHex)
    {
        var border = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Background = Brushes.Transparent,
            BorderBrush = Brush(borderHex),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(cornerRadius),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(border, rect.X);
        Canvas.SetTop(border, rect.Y);
        canvas.Children.Add(border);
    }

    /// <summary>
    /// 叠一张内置素材（pickingBorder / CurrentBanLock / GlobalBanLock），铺满槽位。
    /// 给了 <paramref name="subject"/> 就登记一条 <see cref="OverlayImageRun"/> 供自检
    /// （地图卡的中央锁 / 圆形阵营图标）。
    /// </summary>
    private void AddOverlayImage(Canvas canvas, Rect rect, string asset, string name, double opacity = 1.0,
        string? subject = null)
    {
        if (OverlayAssets.Get(asset) is not { } image) return;

        var visual = new Image
        {
            Source = image,
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Stretch = Stretch.Fill,
            Opacity = opacity,
            Name = name,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        Canvas.SetLeft(visual, rect.X);
        Canvas.SetTop(visual, rect.Y);
        canvas.Children.Add(visual);

        if (subject != null)
        {
            _imageRuns?.Add(new OverlayImageRun(name, Stretch.Fill,
                new Int32Rect(0, 0, image.PixelWidth, image.PixelHeight),
                image.PixelWidth, image.PixelHeight, rect, true, rect, asset, subject));
        }
    }

    /// <summary>
    /// 1.0.75：把内置素材**按指定颜色着色**后铺满槽位（用素材自身的 alpha 作 OpacityMask）。
    /// 目前用于地图卡的圆形阵营图标 —— 用户要求「示意 icon 改成黑色」。
    /// </summary>
    private void AddTintedOverlayImage(Canvas canvas, Rect rect, string asset, string tintHex, string name,
        string? subject = null, double opacity = 1.0)
    {
        if (OverlayAssets.Get(asset) is not { } image) return;

        var mask = new ImageBrush(image) { Stretch = Stretch.Fill };
        mask.Freeze();
        var visual = new Border
        {
            Width = Math.Max(1, rect.Width),
            Height = Math.Max(1, rect.Height),
            Background = Brush(tintHex),
            OpacityMask = mask,
            Opacity = Math.Clamp(opacity, 0.0, 1.0),
            Name = name,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(visual, rect.X);
        Canvas.SetTop(visual, rect.Y);
        canvas.Children.Add(visual);

        if (subject != null)
        {
            _imageRuns?.Add(new OverlayImageRun(name, Stretch.Fill,
                new Int32Rect(0, 0, image.PixelWidth, image.PixelHeight),
                image.PixelWidth, image.PixelHeight, rect, true, rect, asset, subject));
        }
    }

    private static Brush TeamBrush(OverlayTeamInfo team) => OverlayColors.BrushOf(team.ThemeColor,
        team.Camp == PlayerCamp.Sur ? OverlayColors.Survivor : OverlayColors.Hunter);

    /// <summary>
    /// 队伍主题色的**合法 hex**（空 / 非法 → 回退阵营色）。MapV2 的卡片探针 / 渐变配色要用字符串颜色，
    /// 所以这里先经 <see cref="OverlayColors.Parse"/> 归一化。
    /// </summary>
    private static string TeamColorHex(OverlayTeamInfo team)
    {
        string fallback = team.Camp == PlayerCamp.Sur ? OverlayColors.Survivor : OverlayColors.Hunter;
        Color color = OverlayColors.Parse(team.ThemeColor, fallback);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static Brush Brush(string hex)
    {
        var brush = new SolidColorBrush(OverlayColors.Parse(hex, "#FFFFFF"));
        brush.Freeze();
        return brush;
    }
}

/// <summary>OverlaySnapshot 上的便捷查询（渲染器只读使用）。</summary>
internal static class OverlaySnapshotRenderExtensions
{
    public static OverlayTeamInfo TeamForCamp(this OverlaySnapshotData snapshot, PlayerCamp camp)
        => snapshot.Team1.Camp == camp ? snapshot.Team1 : snapshot.Team2;

    /// <summary>
    /// **pick 框渐变背景用哪支队的主题色**（1.0.53）：本半场打这个位置的队
    /// （<c>Team1.Camp == camp</c> 优先，其次 <c>Team2.Camp == camp</c>）。
    /// 两队都不匹配（异常配置 / 旧数据）时按验收要求回退：**求生用 Team1、监管用 Team2** ——
    /// 不抛异常，也不写死灰色（颜色仍来自队伍的主题色字段）。
    /// </summary>
    public static OverlayTeamInfo TeamForPickBackground(this OverlaySnapshotData snapshot, PlayerCamp camp)
        => snapshot.Team1.Camp == camp ? snapshot.Team1
            : snapshot.Team2.Camp == camp ? snapshot.Team2
            : camp == PlayerCamp.Sur ? snapshot.Team1 : snapshot.Team2;

    /// <summary>队名的颜色说明（队名为空时给占位名；BpPanel 的阵营小字用）。</summary>
    public static string NameColorText(this OverlayTeamInfo team)
        => string.IsNullOrWhiteSpace(team.Name) ? string.Empty : team.Name;
}


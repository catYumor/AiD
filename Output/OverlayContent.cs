using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.Output;

/// <summary>角色 / 地图图在槽位里的裁切锚点（方案 §五 的图适配规则）。</summary>
public enum OverlayImageAnchor
{
    /// <summary>居中裁切（地图用）。</summary>
    Center,

    /// <summary>**上半部分水平居中**裁切（ban 缩略图用；pick 立绘 1.0.45 起对全身立绘走 <see cref="OverlayImageFit.PortraitCropRect"/> 的上 3/4 规则，回退图标仍整图）。</summary>
    TopCenter,
}

/// <summary>
/// overlay 内图片的适配规则（用户 2026-10-21 确认，第 4 轮落成代码 + 自检断言）：
///
/// <list type="bullet">
///   <item>**优先适应**（<c>Stretch=Uniform</c>，不裁切）：槽位与图片纵横比差 ≤ 20% 时原样放进去；</item>
///   <item>**放不下**（比例差 &gt; 20%）时裁切：地图 → **居中裁切**；ban 缩略图 → **上半部分、水平居中**裁切
///         （<c>cropW = min(源宽, 源高 × 槽位比例)</c>，X 居中，Y = 0 —— 整图居中裁会把头裁掉）；</item>
///   <item>**BpPanel pick 立绘（1.0.45）走全身立绘**：优先取 FullImage 的**上 3/4**
///         （<see cref="PortraitCropRect"/>：X = 0、Y = 0、宽不变、高 = <c>ceil(源高 × 0.75)</c>），
///         再 Uniform 等比放进展示框、水平 + 垂直居中；没有 FullImage 时回退旧图标（整图）；
///         ban 位仍是完整图 + 灰阶；</item>
///   <item>任何图片都**不超出槽位**（调用方 <c>ClipToBounds</c>）、**不做非等比拉伸**
///         （裁切后的区域已经与槽位同比例，所以放进去是等比缩放）。</item>
/// </list>
///
/// <para>本类只算几何、不碰 WPF 渲染状态，自检可以逐条断言裁切矩形。</para>
/// </summary>
public static class OverlayImageFit
{
    /// <summary>比例差超过这个值就改裁切（方案原文"比例差 &gt; 20%"）。</summary>
    public const double AspectTolerance = 0.20;

    /// <summary>槽位（或图片）是否"比例差 &gt; 20%"，需要裁切才能填满。</summary>
    public static bool NeedsCrop(double imageWidth, double imageHeight, double slotWidth, double slotHeight)
    {
        if (!IsUsable(imageWidth, imageHeight) || !IsUsable(slotWidth, slotHeight)) return false;

        double ratio = (slotWidth / slotHeight) / (imageWidth / imageHeight);
        return ratio > 1 + AspectTolerance || ratio < 1 - AspectTolerance;
    }

    /// <summary>
    /// 算出要取的**源图矩形**（像素，左上角 + 宽高）。不需要裁切时返回整张图。
    /// 地图 <paramref name="anchor"/> = <see cref="OverlayImageAnchor.Center"/>；
    /// 角色 = <see cref="OverlayImageAnchor.TopCenter"/>（Y = 0 起，X 居中）。
    /// </summary>
    public static Int32Rect CropRect(int imageWidth, int imageHeight, double slotWidth, double slotHeight,
        OverlayImageAnchor anchor)
    {
        var full = new Int32Rect(0, 0, Math.Max(1, imageWidth), Math.Max(1, imageHeight));
        if (!NeedsCrop(imageWidth, imageHeight, slotWidth, slotHeight)) return full;

        double targetAspect = slotWidth / slotHeight;   // 槽位宽 / 高
        int cropWidth;
        int cropHeight;
        if (imageWidth / (double)imageHeight > targetAspect)
        {
            // 图比槽"更宽"：保留整高，按槽位比例收窄宽度。
            cropHeight = imageHeight;
            cropWidth = (int)Math.Round(cropHeight * targetAspect);
        }
        else
        {
            // 图比槽"更高"：保留整宽，按槽位比例收窄高度。
            cropWidth = imageWidth;
            cropHeight = (int)Math.Round(cropWidth / targetAspect);
        }

        cropWidth = Math.Clamp(cropWidth, 1, imageWidth);
        cropHeight = Math.Clamp(cropHeight, 1, imageHeight);

        int x = Math.Clamp((imageWidth - cropWidth) / 2, 0, imageWidth - cropWidth);
        int y = anchor == OverlayImageAnchor.TopCenter
            ? 0
            : Math.Clamp((imageHeight - cropHeight) / 2, 0, imageHeight - cropHeight);

        return new Int32Rect(x, y, cropWidth, cropHeight);
    }

    /// <summary>pick 立绘保留的源图高度比例（上 3/4；取整方式 = <c>ceil</c>）。</summary>
    public const double PortraitCropRatio = 0.75;

    /// <summary>
    /// **BpPanel pick 立绘的裁切矩形（1.0.43）**：源图**上 3/4** —— X = 0、Y = 0、宽度不变，
    /// 高度 = <c>ceil(源高 × 0.75)</c>（至少 1px、不超过源高）。裁出来的部分再 Uniform 塞进槽位并居中；
    /// 槽位矩形不变（求生 186×220 / 监管 770×220），ban 位不走这条规则。
    /// </summary>
    public static Int32Rect PortraitCropRect(int imageWidth, int imageHeight)
    {
        int width = Math.Max(1, imageWidth);
        int height = Math.Max(1, imageHeight);
        int cropHeight = Math.Clamp((int)Math.Ceiling(height * PortraitCropRatio), 1, height);
        return new Int32Rect(0, 0, width, cropHeight);
    }

    /// <summary>
    /// 按规则把图片变成"可以 Uniform 填进槽位"的源：需要裁切时返回 <see cref="CroppedBitmap"/>（已 Freeze），
    /// 否则原样返回。<paramref name="source"/> 为 null / 非位图时返回 null。
    /// </summary>
    public static ImageSource? Fit(ImageSource? source, double slotWidth, double slotHeight, OverlayImageAnchor anchor)
    {
        if (source is not BitmapSource bitmap) return null;

        Int32Rect rect = CropRect(bitmap.PixelWidth, bitmap.PixelHeight, slotWidth, slotHeight, anchor);
        if (rect.X == 0 && rect.Y == 0 && rect.Width == bitmap.PixelWidth && rect.Height == bitmap.PixelHeight)
            return source;

        try
        {
            var cropped = new CroppedBitmap(bitmap, rect);
            cropped.Freeze();
            return cropped;
        }
        catch
        {
            // 裁切失败（极端尺寸 / 解码器限制）：退回原图，至少不崩、不挡其它图层。
            return source;
        }
    }

    private static bool IsUsable(double width, double height)
        => double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0;
}

/// <summary>
/// **ban 角色图的灰阶滤镜**（1.0.41，用户要求把 <c>#73000000</c> 灰罩换成「黑白照片」观感）：
/// 手写 Rec.601 亮度 <c>Y = 0.299R + 0.587G + 0.114B</c>，RGB 全部写成 Y、**保留原 alpha**。
/// 不叠暗化遮罩，所以源图 (80,80,200) → 94、红 (200,80,80) → 116、纯绿 (0,255,0) → 150，
/// 与「原亮度」一致；透明像素的 alpha 原样保留（不会变成黑色方块）。
/// 结果按源图缓存：同一张角色图在多个 ban 格 / 多次重渲染时只转一次。
/// </summary>
public static class OverlayGrayscale
{
    private static readonly ConditionalWeakTable<BitmapSource, BitmapSource> Cache = new();

    /// <summary>转成灰阶（Bgra32、alpha 不变）；非位图 / 转换失败返回 null。</summary>
    public static BitmapSource? Of(ImageSource? source)
    {
        if (source is not BitmapSource bitmap) return null;
        if (Cache.TryGetValue(bitmap, out BitmapSource? cached)) return cached;

        try
        {
            BitmapSource converted = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            for (int offset = 0; offset < pixels.Length; offset += 4)
            {
                double luma = 0.299 * pixels[offset + 2] + 0.587 * pixels[offset + 1]
                              + 0.114 * pixels[offset];
                byte gray = (byte)Math.Clamp(Math.Round(luma, MidpointRounding.AwayFromZero), 0, 255);
                pixels[offset] = gray;
                pixels[offset + 1] = gray;
                pixels[offset + 2] = gray;
            }

            BitmapSource result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
                pixels, stride);
            result.Freeze();
            Cache.Add(bitmap, result);
            return result;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// 角色 / 地图缩略图的解码缓存（池子里的图片是**绝对路径**，由快照投影进来）。
/// 缺图 / 解码失败返回 null，调用方留空（**不写"缺图"文字**，用户要求）。
///
/// <para><b>2.1.7 内存优化</b>（用户要求降低内存占用）：
/// <list type="number">
///   <item><b>按显示尺寸解码</b>：调用方给出「这张图最终画多大」，这里按档位
///         （64/128/192/256/384/512/768/1024/1536/2048）做 <c>DecodePixelWidth</c>。
///         一张 810×1080 的全身立绘解码后从 **3.34 MiB** 降到 512 档的 **1.34 MiB**、256 档的 0.33 MiB；</item>
///   <item><b>字节预算 + LRU 淘汰</b>：缓存总量默认压在 <see cref="DefaultBudgetBytes"/>（64 MiB），
///         超出后淘汰最久未用的图 —— 播放时长再久也不会单调增长；</item>
///   <item>解不出来的图也记一条 null 占位（不占预算），避免反复读盘。</item>
/// </list>
/// 缓存 key 带档位：同一张图既要大图又要小图时各存一份，互不干扰。</para>
/// </summary>
public static class OverlayPoolImages
{
    /// <summary>解码后像素的缓存上限（64 MiB ≈ 10 张大立绘 / 40 张 512 档立绘）。</summary>
    public const long DefaultBudgetBytes = 64L * 1024 * 1024;

    /// <summary>允许的解码宽度档位（0 = 原图）。按显示尺寸向上取档，避免生成一堆只差几像素的副本。</summary>
    private static readonly int[] WidthBuckets = { 64, 128, 192, 256, 384, 512, 768, 1024, 1536, 2048 };

    private static readonly ByteBudgetCache<ImageSource> Cache = new(DefaultBudgetBytes);

    /// <summary>缓存条数（含「解码失败」的 null 占位；诊断用）。</summary>
    public static int LoadedCount => Cache.Count;

    /// <summary>当前缓存的解码像素估算字节数（诊断 / 自检用）。</summary>
    internal static long CachedBytes => Cache.Bytes;

    /// <summary>累计被 LRU 淘汰的条数（诊断 / 自检用）。</summary>
    internal static long Evictions => Cache.Evictions;

    /// <summary>自检用：临时改预算 / 读回默认值。</summary>
    internal static long BudgetBytes
    {
        get => Cache.BudgetBytes;
        set => Cache.BudgetBytes = value;
    }

    /// <summary>
    /// 按绝对路径取图；<paramref name="decodeWidth"/> 是"最终显示宽度"（0 = 原图）。
    /// 空路径 / 文件不存在 / 解码失败都返回 null（不抛异常）。
    /// </summary>
    public static ImageSource? Load(string? fullPath, int decodeWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return null;

        int bucket = BucketWidth(decodeWidth);
        string key = fullPath + "|" + bucket.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Cache.TryGet(key, out ImageSource? cached)) return cached;

        ImageSource? image = TryLoad(fullPath, bucket);
        Cache.Set(key, image, EstimateBytes(image));
        return image;
    }

    /// <summary>把当前缓存压缩到预算内（切流程 / 阶段变化后可以主动调一次）。</summary>
    public static int TrimToBudget() => Cache.TrimToBudget();

    /// <summary>清空缓存（自检 / 换数据目录用）。</summary>
    public static void Clear()
    {
        Cache.Clear();
    }

    /// <summary>自检用：把预算恢复默认值（避免影响后续用例）。</summary>
    internal static void ResetBudgetForProbe() => Cache.BudgetBytes = DefaultBudgetBytes;

    private static int BucketWidth(int decodeWidth)
    {
        if (decodeWidth <= 0) return 0;
        foreach (int bucket in WidthBuckets)
        {
            if (decodeWidth <= bucket) return bucket;
        }

        return WidthBuckets[^1];
    }

    private static long EstimateBytes(ImageSource? image)
    {
        if (image is not BitmapSource bitmap) return 0;

        try
        {
            return (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
        }
        catch
        {
            return 0;
        }
    }

    private static ImageSource? TryLoad(string fullPath, int bucket)
    {
        try
        {
            if (!File.Exists(fullPath)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // 按显示尺寸解码时不要带 PreservePixelFormat：调色板图（Indexed8）和 DecodePixelWidth 冲突，
            // 交给 WIC 输出标准 BGRA / Pbgra32（透明通道照旧保留，渲染只关心像素）。
            image.CreateOptions = bucket > 0
                ? BitmapCreateOptions.None
                : BitmapCreateOptions.PreservePixelFormat;
            if (bucket > 0) image.DecodePixelWidth = bucket;
            image.UriSource = new Uri(fullPath, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// 设计稿坐标（1920×1080）→ 图层实际像素的映射：**等比缩放 + 居中**。
/// 默认图层就是 1920×1080（缩放 1、偏移 0），所以自检可以直接用设计稿坐标取像素。
/// </summary>
public readonly record struct OverlayCanvasMapper(double Scale, double OffsetX, double OffsetY)
{
    public static OverlayCanvasMapper For(double width, double height,
        double designWidth = 1920, double designHeight = 1080)
    {
        double scale = Math.Min(width / designWidth, height / designHeight);
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        return new OverlayCanvasMapper(scale, (width - designWidth * scale) / 2,
            (height - designHeight * scale) / 2);
    }

    public Rect Map(Rect design) => new(
        OffsetX + design.X * Scale, OffsetY + design.Y * Scale,
        design.Width * Scale, design.Height * Scale);

    public double Px(double designPixels) => designPixels * Scale;
}

/// <summary>
/// **BpPanel 的槽位几何**（1.0.34：按用户提供的真实比赛截图 1920×1080 重排）。
///
/// <para>参考图的锚点（用户给的坐标表 + 实拍复核）：左上 3 行 × 4 格求生全局禁用、右上 3 行 × 1 格
/// 监管全局禁用、左下 **4 个当前 ban 数据格**（72×72）、右下 **2 个当前 ban 数据格**（72×72、右对齐上方）、
/// 底部 4 张求生立绘（x 0–744，每张 186 宽，y **815–1035** 贴底，ID 在立绘下方、中心 **1065**）、
/// 底部中央比分带（x 744–1150、y **815–1075**，宽 406）、底部右侧监管立绘（1.0.42：x **1150–1920**、y 815–1035，右贴画布）。
/// 右下 2 个当前 ban 格整组**右对齐到 1906**（右边距 14 = 左侧第 1 格的左边距，1.0.42 对称布局）。
/// 1.0.39：当前 BO 小分 / W·D 两行整体上移；未使用的 ban 槽画同色斜线。</para>
///
/// <para><b>不画</b>：队徽 / logo、中间的大号倒计时数字、画面正中的灰色大带、任何内部调试文字。</para>
///
/// <para>所有数值都是**设计稿像素**（1920×1080 画布），渲染时经 <see cref="OverlayCanvasMapper"/> 等比映射，
/// 所以图层被拖动缩放后相对关系不变。行距说明（实拍复核）：三行格子 y = **58 / 160 / 262**、pitch = **102**；
/// GAME1/2/3 标签在每行**上方 24px**（y = rowY - 24，框高 24）、字号 **22**（1.0.43 从 18 调大）。</para>
///
/// <para>1.0.43：地图名从"单独一行、中心 827"移到**两个总小分之间**（同一水平行、中心 863、字号 30）；
/// 每个可显示单元的 Rect / 字号 / 显隐都可在 <c>overlay.layers[*].bpElements</c> 里单独配置，
/// 本类的常量只是**默认值来源**（<see cref="EsportsDirector.Core.BpElement.CreateDefault"/> 逐项对应）。</para>
/// </summary>
public static class OverlayBpLayout
{
    public const double DesignWidth = 1920;
    public const double DesignHeight = 1080;

    // ================================================================ 左上 / 右上：全局禁用
    /// <summary>全局禁用格边长（实拍 ≈74）。</summary>
    public const double GlobalBanCell = 70.3;

    /// <summary>格子间隙（实拍 ≈6）。</summary>
    public const double GlobalBanGap = 5.7;

    /// <summary>GAME1/2/3 小标签占的高度（1.0.43：字号 22 后从 20 加高到 24，文字在带子里垂直居中）。</summary>
    public const double GlobalBanLabelHeight = 22.8;

    /// <summary>
    /// 标签在每行**上方**的距离（1.0.43：从 20 调到 24 —— 标签框加高后底边正好贴住本行格子上沿，
    /// 与上一行格子底边仍留 4px，不压到上一行）。
    /// </summary>
    public const double GlobalBanLabelOffset = 22.8;

    /// <summary>相邻两行格子顶边的距离（4 行版约 95%：58 / 154 / 250 / 346）。</summary>
    public const double GlobalBanRowPitch = 97;

    /// <summary>第 1 行格子顶边 y（实拍 ≈58）。</summary>
    public const double GlobalBanFirstRowY = 58;

    /// <summary>左上网格的左边距（实拍 ≈14）。</summary>
    public const double GlobalBanLeftX = 14;

    /// <summary>右上网格的右边距（实拍 ≈20）。</summary>
    public const double GlobalBanRightMargin = 20;

    /// <summary>行数（GAME1/2/3/4）。</summary>
    public const int GlobalBanRowCount = 4;

    /// <summary>求生全局禁用每行 4 格。</summary>
    public const int SurvivorGlobalBanColumns = 4;

    /// <summary>监管全局禁用每行 1 格。</summary>
    public const int HunterGlobalBanColumns = 1;

    /// <summary>左上求生全局禁用格（3 行 × 4 列 = 12 格，**行优先**：row * 4 + column）。</summary>
    public static IReadOnlyList<Rect> SurvivorGlobalBanSlots { get; } =
        BuildGrid(GlobalBanLeftX, SurvivorGlobalBanColumns, GlobalBanRowCount);

    /// <summary>右上监管全局禁用格（3 行 × 1 列 = 3 格，**右对齐**：右边距 20）。</summary>
    public static IReadOnlyList<Rect> HunterGlobalBanSlots { get; } =
        BuildGrid(DesignWidth - GlobalBanRightMargin - GlobalBanCell, HunterGlobalBanColumns, GlobalBanRowCount);

    /// <summary>第 <paramref name="row"/>（0 起）行格子的顶边 y。</summary>
    public static double GlobalBanRowY(int row) => GlobalBanFirstRowY + row * GlobalBanRowPitch;

    /// <summary>
    /// 左上第 <paramref name="row"/> 行的 "GAME{n}" 小标签（在格子**上方 20px**：y = rowY - 20，左对齐，x = 14）。
    /// 字号 18（<see cref="GameLabelFont"/>）、带宽 20 —— 实拍里标签就贴在行的正上方。
    /// </summary>
    public static Rect SurvivorGlobalBanLabel(int row) => new(GlobalBanLeftX,
        GlobalBanRowY(row) - GlobalBanLabelOffset, 200, GlobalBanLabelHeight);

    /// <summary>
    /// 右上第 <paramref name="row"/> 行的 "GAME{n}" 小标签（实拍：同样在格子**上方 20px**，
    /// 左边缘与格子对齐 = x 1826，所以用**左对齐**画，不再是"贴右侧"）。
    /// </summary>
    public static Rect HunterGlobalBanLabel(int row) => new(
        DesignWidth - GlobalBanRightMargin - GlobalBanCell,
        GlobalBanRowY(row) - GlobalBanLabelOffset, 150, GlobalBanLabelHeight);

    // ================================================================ 本半场 ban（72×72）
    // 2.2.7（用户要求"左右内容对调，含槽位数"）：**右侧 4 格显示被 ban 的求生角色、左侧 2 格显示被 ban 的监管角色**
    //（原先左 4 = 被 ban 的求生角色、右 2 = 被 ban 的监管角色；元素名 / 数据绑定不变，只把两组的位置对调）。
    /// <summary>当前 ban 小格的边长（用户 1.0.39 确认：72×72）。</summary>
    public const double SurvivorBanCell = 72;

    /// <summary>当前 ban 小格的间隙。</summary>
    public const double SurvivorBanGap = 6;

    /// <summary>**被 ban 的求生角色**数据格数量 = 4（2.2.7 起放在**右侧**；规则要求更少时多出的画斜线）。</summary>
    public const int SurvivorBanCellCount = 4;

    /// <summary>小图标那一行的顶边 y（≈740，在立绘 815 上方；底边 812 与立绘留 3px）。</summary>
    public const double BanRowTop = 740;

    /// <summary>当前位置 ban 格的描边色（未用斜线必须用同一个颜色）。</summary>
    public const string BanCellBorder = "#59FFFFFF";

    /// <summary>当前位置 ban 格的半透明底色。</summary>
    public const string BanCellFill = "#8C000000";

    /// <summary>ban 角色图的滤镜（1.0.41：**灰阶**，不再叠灰色遮罩；手写 Rec.601 亮度、保留 alpha）。</summary>
    public const string BanImageFilter = "GrayscaleRec601";

    /// <summary>未使用 ban 槽的斜线宽度（设计稿像素）。</summary>
    public const double BanUnusedLineWidth = 2;

    /// <summary>未使用 ban 槽的斜线两端内缩（避免盖住 1px 边框 / 圆角）。</summary>
    public const double BanUnusedInset = 7;

    /// <summary>当前 ban 行右侧整组（被 ban 的求生角色 4 格）的右边缘 = 画布右边 − 14（= 1906）。</summary>
    public const double BanRowRightEdge = DesignWidth - GlobalBanLeftX;

    /// <summary>2.2.7：**右侧**第 <paramref name="index"/> 个「被 ban 的求生角色」数据格（整组右对齐到 1906，x = 1600 / 1678 / 1756 / 1834，72×72）。</summary>
    public static Rect SurvivorBanSlot(int index)
    {
        double group = SurvivorBanCellCount * SurvivorBanCell + (SurvivorBanCellCount - 1) * SurvivorBanGap;
        double start = BanRowRightEdge - group;
        return new Rect(start + index * (SurvivorBanCell + SurvivorBanGap), BanRowTop,
            SurvivorBanCell, SurvivorBanCell);
    }

    /// <summary>2.3.1：按**本半场实际总格数**取的求生 ban 格（右侧整组仍右对齐；多了向右加，整组左移腾位）。</summary>
    public static Rect SurvivorBanSlotDynamic(int index, int total)
    {
        int count = Math.Max(0, total);
        double group = count * SurvivorBanCell + Math.Max(0, count - 1) * SurvivorBanGap;
        double start = BanRowRightEdge - group;
        return new Rect(start + index * (SurvivorBanCell + SurvivorBanGap), BanRowTop,
            SurvivorBanCell, SurvivorBanCell);
    }

    /// <summary>2.3.1：按**本半场实际总格数**取的监管 ban 格（左侧整组左对齐；多了向右加）。</summary>
    public static Rect HunterBanSlotDynamic(int index, int total)
        => HunterBanSlot(index);

    /// <summary>当前 ban 小格的边长（与求生组一致，72×72）。</summary>
    public const double HunterBanCell = 72;

    /// <summary>当前 ban 小格的间隙（与求生组一致）。</summary>
    public const double HunterBanGap = 6;

    /// <summary>**被 ban 的监管角色**数据格数量 = 2（2.2.7 起放在**左侧**；规则要求更少时多出的画斜线）。</summary>
    public const int HunterBanCellCount = 2;

    /// <summary>2.2.7：**左侧**第 <paramref name="index"/> 个「被 ban 的监管角色」数据格（左对齐 x = 14 / 92，y 740–812）。</summary>
    public static Rect HunterBanSlot(int index) => new(
        GlobalBanLeftX + index * (HunterBanCell + HunterBanGap), BanRowTop, HunterBanCell, HunterBanCell);

    // ================================================================ 底部：求生 4 张立绘 + 选手 ID
    /// <summary>求生 4 格并排总宽（4 × 186 = 744）。</summary>
    public const double SurvivorPickGroupWidth = 744;

    /// <summary>每张立绘的宽度（保持原尺寸 186；不因 GAME 95% 调整而缩放）。</summary>
    public const double SurvivorPickWidth = 186;

    /// <summary>立绘高度（保持原尺寸 220；底边压在 ID 带子上方）。</summary>
    public const double SurvivorPickHeight = 220;

    /// <summary>立绘框间距（保持相邻 = 0）。</summary>
    public const double SurvivorPickGap = 0;

    /// <summary>立绘底边 y（ID 带顶边）。</summary>
    public const double SurvivorPickBottom = 1035;

    /// <summary>立绘顶边 y（815）。</summary>
    public const double SurvivorPickTop = SurvivorPickBottom - SurvivorPickHeight;

    /// <summary>选手 ID 那一行带子的顶边 y（带子中心 = <see cref="PlayerIdCenterY"/> = 1065）。</summary>
    public const double PlayerIdTop = 1049;

    /// <summary>选手 ID 文字的垂直中心（实拍 ≈1065，**在立绘下方、贴底**）。</summary>
    public const double PlayerIdCenterY = PlayerIdTop + PlayerIdHeight / 2;

    /// <summary>选手 ID 行的高度。</summary>
    public const double PlayerIdHeight = 32;

    /// <summary>第 <paramref name="index"/> 张求生立绘（x = index × 186，四格相邻占满 0–744）。</summary>
    public static Rect SurvivorPickSlot(int index) => new(
        index * SurvivorPickWidth, SurvivorPickTop, SurvivorPickWidth, SurvivorPickHeight);

    /// <summary>
    /// 第 <paramref name="index"/> 张立绘**下方居中的**选手 ID 文本框
    /// （宽度 = 立绘宽 → 水平居中即对齐立绘；文字在这条带子里垂直居中，带子中心 = <see cref="PlayerIdCenterY"/>）。
    /// </summary>
    public static Rect SurvivorPickId(int index) => new(
        index * SurvivorPickWidth, PlayerIdTop, SurvivorPickWidth, PlayerIdHeight);

    /// <summary>
    /// 1.0.75（用户 m03266「这个ID还是有黑色的部分」）：ID 区域从**立绘底边**（<see cref="IdStripTop"/> = 1035）
    /// 一直到画布底（1080），含立绘与 ID 之间那条 14px 深色缝；底条铺满这段后 ID 区域不再露黑。
    /// </summary>
    public const double IdStripTop = SurvivorPickBottom;

    /// <summary>ID 区域高度（1035–1080 = 45；比 ID 文字带 1049–1081 更高，把上方的缝一起盖住）。</summary>
    public const double IdStripHeight = DesignHeight - IdStripTop;

    /// <summary>
    /// 1.0.75：**整条求生 ID 底条**（x 0–744，y 1035–1080），给"一张图横贯整条 ID 区域"用；
    /// 默认 Rect = (0, <see cref="IdStripTop"/>, 4×<see cref="SurvivorPickWidth"/>, <see cref="IdStripHeight"/>)。
    /// </summary>
    public static Rect SurvivorIdBand { get; } =
        new(0, IdStripTop, SurvivorPickGroupWidth, IdStripHeight);

    /// <summary>
    /// 1.0.75：相邻求生立绘之间的白线宽度（用户要求补回；1.0.59 起角色裁切会跳过皮肤里烧进图的那种白分隔线，
    /// 所以这里由渲染器**自己画**，不再依赖 bp.png）。线以「左侧那格的右边界」为中心，高度 = 立绘高度，
    /// 不覆盖下方的选手 ID 带。
    /// </summary>
    public const double SurvivorSeparatorWidth = 2;

    // ================================================================ 底部右侧：监管立绘 + 选手 ID
    /// <summary>
    /// 监管大立绘（1.0.42 对称布局：从比分带右边 **1150** 一直贴到画布右边缘 **1920**，宽 770，
    /// y 815–1035，与求生立绘同一条底边；求生贴左 0、监管贴右 1920）。
    /// 显示框固定，立绘仍 <c>Uniform</c> 完整居中：144×144 图 → 220×220、水平偏移 (770−220)/2 = 275。
    /// </summary>
    public static Rect HunterPickSlot { get; } = new(1150, 815, DesignWidth - 1150, 220);

    /// <summary>监管选手 ID（立绘下方居中；带宽 = 新槽宽 770 → 文字中心 1535 = 新槽中心）。</summary>
    public static Rect HunterPickId { get; } = new(1150, PlayerIdTop, DesignWidth - 1150, PlayerIdHeight);

    /// <summary>
    /// 1.0.75（用户 m03266）：**整条监管 ID 底条**（x 1150–1920，y 1035–1080），与求生侧对称；
    /// 给一张图就能把监管 ID 区域（含立绘下方那条缝）一次铺满。
    /// </summary>
    public static Rect HunterIdBand { get; } =
        new(1150, IdStripTop, DesignWidth - 1150, IdStripHeight);

    // ================================================================ 底部中央：比分带
    /// <summary>比分带面板（x 744–1150、y 815–1075；高 260、**底边贴到 1075**；不是横贯屏幕的大灰带）。</summary>
    public static Rect ScoreBand { get; } = new(744, 815, 406, 265);   // 1.0.60：底边贴到画布 1080

    /// <summary>比分带左列（求生侧）的 x。</summary>
    public const double ScoreBandLeftX = 752;

    /// <summary>比分带右列（监管侧）的 x。</summary>
    public const double ScoreBandRightX = 962;

    /// <summary>左右列的宽度（两列之间留 30 的中间缝）。</summary>
    public const double ScoreBandColumnWidth = 180;

    /// <summary>
    /// ① 地图名（1.0.43：用户要求**放在两个总小分之间**——与总小分行同一水平行（中心 y = 863）、
    /// 水平居中在左右两个分数之间，可用宽 240、字号 30；过长用 <c>CharacterEllipsis</c> 截断）。
    /// 原「地图名单独一行、中心 827」取消，827 这一行不再画地图名。
    /// 下面每一行的 <c>Rect</c> 都是"带子"：渲染时文字在这条带子里**垂直居中**，
    /// 所以表里的 y 与几何中心一一对应（自检比的就是中心）。
    /// </summary>
    public static Rect MapName { get; } = new(827, 835, 240, 56);

    /// <summary>
    /// ② 左列**两队总小分**（该队所有 BO 的小分合计；中心 y ≈863，实拍 5，字号 56）。
    /// 1.0.43：为了让地图名站到两个分数**之间**，左右两列各收窄到 80 宽（745–825 / 1069–1149），
    /// 中间正好留出 240 的地图名带（827–1067，中心 947 = 比分带中心）。
    /// </summary>
    public static Rect TotalScoreLeft { get; } = new(745, 835, 80, 56);

    /// <summary>② 右列**两队总小分**（1.0.43：x 1069–1149，与左列对称；中心 y ≈863，字号 56）。</summary>
    public static Rect TotalScoreRight { get; } = new(1069, 835, 80, 56);

    /// <summary>③ 阶段文字（GAME n FIRST/SECOND HALF，中心 y ≈901，居中）。</summary>
    public static Rect PhaseText { get; } = new(752, 885, 390, 32);

    /// <summary>④ 左列队名（中心 y ≈945；1.0.41 自动 = 统一视觉宽度 target≤150 / 可固定；长名按 180 带宽省略号兜底）。</summary>
    public static Rect LeftTeamName { get; } = new(ScoreBandLeftX, 927, ScoreBandColumnWidth, 36);

    /// <summary>④ 右列队名（中心 y ≈945；1.0.41 自动 = 统一视觉宽度 target≤150 / 可固定）。</summary>
    public static Rect RightTeamName { get; } = new(ScoreBandRightX, 927, ScoreBandColumnWidth, 36);

    /// <summary>⑤ 左列**当前 BO 两队小分**（当前半场及其所在 BO 已打完的半场；1.0.39 上移：中心 y = 1000，字号 52）。</summary>
    public static Rect CurrentBoScoreLeft { get; } = new(ScoreBandLeftX, 968, ScoreBandColumnWidth, 64);

    /// <summary>⑤ 右列**当前 BO 两队小分**（1.0.39 上移：中心 y = 1000，字号 52）。</summary>
    public static Rect CurrentBoScoreRight { get; } = new(ScoreBandRightX, 968, ScoreBandColumnWidth, 64);

    /// <summary>
    /// ⑥ 左列**过去 BO 战果 W/D**（1.0.39 上移：中心 y = 1032，字号 20；底边 1044，距比分带底 1075 = 31px）。
    /// 与上一行中心距 32px（≥20），与队名行 945 不重叠。
    /// </summary>
    public static Rect PastBoRecordLeft { get; } = new(ScoreBandLeftX, 1020, ScoreBandColumnWidth, 24);

    /// <summary>⑥ 右列**过去 BO 战果 W/D**（1.0.39 上移：中心 y = 1032，字号 20）。</summary>
    public static Rect PastBoRecordRight { get; } = new(ScoreBandRightX, 1020, ScoreBandColumnWidth, 24);

    // ================================================================ 字号（设计稿像素）
    /// <summary>
    /// 地图名字号（1.0.43：26 → **30**，用户要求"字号稍微调大一点"）。
    /// 放在两个总小分之间后带宽 240，长地图名由 <c>CharacterEllipsis</c> 截断。
    /// </summary>
    public const double MapNameFont = 30;

    /// <summary>行 2「两队总小分」的字号（实拍 5 / 7；数字的字形高度约为字号的 0.7，所以字号比视觉高度大）。</summary>
    public const double TotalScoreFont = 56;

    /// <summary>行 3「阶段」的字号。</summary>
    public const double PhaseFont = 24;

    /// <summary>队名自适应的目标视觉宽度（用户 1.0.41：**所有队名统一缩到同一个视觉宽度**；180px 带宽内两侧各留 15px）。</summary>
    public const double TeamNameTargetWidth = 150;

    /// <summary>队名自适应字号下限（1.0.41：仍然 [28,48]；低于 28 的长名用省略号兜底）。</summary>
    public const double TeamNameFontMin = 28;

    /// <summary>队名自适应字号上限。</summary>
    public const double TeamNameFontMax = 48;

    /// <summary>队名可用的单列带宽 = 比分带一列的宽度（TextTrimming 的兜底框宽）。</summary>
    public const double TeamNameFontBandWidth = ScoreBandColumnWidth;

    /// <summary>编辑窗口把「自动」关掉时的固定字号默认值（用户示例 40）。</summary>
    public const int TeamNameFontDefaultFixed = 40;

    /// <summary>
    /// **一对队名的最终字号 / 实测宽度 / 水平缩放**（1.0.41「统一视觉宽度」的返回值）。
    /// 自动模式：<c>target = min(150, min(w48_left, w48_right))</c>，双方按 target 反算字号；
    /// 若 28px 下限让某一侧偏宽，1.0.80 起对较宽的一侧做 ≤10% 的水平压窄，保证**实际渲染宽度**一致。
    /// 固定模式：两侧都用配置字号、缩放 = 1（不做统一宽度）。
    /// </summary>
    public readonly record struct OverlayTeamNameFonts(
        double LeftFontSize, double RightFontSize,
        double TargetWidth, double LeftWidth, double RightWidth,
        double LeftHorizontalScale, double RightHorizontalScale,
        bool Fixed)
    {
        /// <summary>左侧队名的**最终渲染宽度**（实测字宽 × 水平缩放）。</summary>
        public double LeftRenderedWidth => LeftWidth * LeftHorizontalScale;

        /// <summary>右侧队名的**最终渲染宽度**（实测字宽 × 水平缩放）。</summary>
        public double RightRenderedWidth => RightWidth * RightHorizontalScale;
    }

    /// <summary>
    /// 用与渲染器相同的字体 / 字重 / 文化实测一段队名的 advance 宽度
    /// （<see cref="FormattedText.WidthIncludingTrailingWhitespace"/>；空名字 = 0）。
    /// </summary>
    public static double MeasureTeamNameWidth(string? name, double fontSize)
    {
        string text = name ?? string.Empty;
        if (text.Length == 0 || fontSize <= 0) return 0;

        var typeface = new Typeface(OverlayFonts.Family, FontStyles.Normal, FontWeights.Bold,
            FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.White, 1.0);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>
    /// **一对队名的字号（1.0.41：统一视觉宽度）**：
    /// <list type="number">
    ///   <item>固定模式（28–48）：两侧都用该字号，**不统一宽度**；</item>
    ///   <item>自动模式：<c>w48 = Measure(name, 48)</c>，<c>target = min(150, min(w48_left, w48_right))</c>；</item>
    ///   <item><c>size = clamp(target * 48 / w48, 28, 48)</c>，取整到 0.5；</item>
    ///   <item>1.0.80：若两侧实测宽度仍有残差（换普惠体后 ≤9px），只对较宽的一侧做 **≤10% 的水平压窄**；
    ///         超过 10% 的极长名不缩放，保留 28 号 + <c>CharacterEllipsis</c> 兜底。</item>
    /// </list>
    /// </summary>
    public static OverlayTeamNameFonts ResolveTeamNameFonts(string? left, string? right, int configured)
    {
        if (configured is >= 28 and <= 48)
        {
            return new OverlayTeamNameFonts(configured, configured, 0,
                MeasureTeamNameWidth(left, configured), MeasureTeamNameWidth(right, configured), 1, 1, true);
        }

        double left48 = MeasureTeamNameWidth(left, TeamNameFontMax);
        double right48 = MeasureTeamNameWidth(right, TeamNameFontMax);
        var widths = new List<double>(2);
        if (left48 > 0) widths.Add(left48);
        if (right48 > 0) widths.Add(right48);

        double target = widths.Count == 0 ? 0 : Math.Min(TeamNameTargetWidth, widths.Min());
        if (target <= 0)
            return new OverlayTeamNameFonts(TeamNameFontMax, TeamNameFontMax, 0, 0, 0, 1, 1, false);

        double leftSize = FontSizeFor(target, left48);
        double rightSize = FontSizeFor(target, right48);
        double leftWidth = MeasureTeamNameWidth(left, leftSize);
        double rightWidth = MeasureTeamNameWidth(right, rightSize);
        // 1.0.80：字体换成阿里巴巴普惠体后，样例（ACT/FPX.ZQ、FPX.ZQ/FPX.ZQ战队）在 28px 下限处
        // 仍留 5–9px 残差（普惠体的拉丁字符比汉仪宽）。统一宽度仍以字号为主，只对**较宽的那一侧**
        // 做 ≤10% 的水平压窄来消掉残差；超过 10%（极长名）放弃缩放，交给 CharacterEllipsis 兜底。
        const double maxSqueeze = 0.10;
        double narrower = Math.Min(leftWidth, rightWidth);
        double leftScale = 1;
        double rightScale = 1;
        if (narrower > 0)
        {
            if (leftWidth > narrower + 0.5)
            {
                double scale = narrower / leftWidth;
                if (scale >= 1 - maxSqueeze) leftScale = scale;
            }

            if (rightWidth > narrower + 0.5)
            {
                double scale = narrower / rightWidth;
                if (scale >= 1 - maxSqueeze) rightScale = scale;
            }
        }

        return new OverlayTeamNameFonts(leftSize, rightSize, target, leftWidth, rightWidth,
            leftScale, rightScale, false);
    }

    /// <summary>target / (w48 / 48) = target × 48 / w48，夹在 [28,48] 后取整到 0.5。</summary>
    private static double FontSizeFor(double target, double widthAt48)
    {
        if (widthAt48 <= 0) return TeamNameFontMax;
        double raw = target * TeamNameFontMax / widthAt48;
        double clamped = Math.Clamp(raw, TeamNameFontMin, TeamNameFontMax);
        return Math.Round(clamped * 2, MidpointRounding.AwayFromZero) / 2;
    }


    /// <summary>行 5「当前 BO 两队小分」的字号（实拍 2 / 2）。</summary>
    public const double CurrentBoScoreFont = 52;

    /// <summary>行 6「过去 BO 战果 W/D」的字号（实拍 W0  D0 / W1  D0）。</summary>
    public const double PastBoRecordFont = 20;

    public const double PlayerIdFont = 30;

    /// <summary>
    /// 2.3.1（用户）：选手 ID 文字在 ID 框内**视觉**居中 —— 字体行高包含下方留白，
    /// 按 TextBlock.DesiredSize 居中会显得偏下；这里统一上移一点（设计坐标 px）。
    /// 只影响文字，不影响 ID 元素 / 底条的布局，四个求生 + 一个监管共用。
    /// </summary>
    public const double PlayerIdCenterOffsetY = -5;

    /// <summary>
    /// 选手 ID 文字的颜色（1.0.75 用户要求「选手ID字体调成黑色的」）。
    /// ID 那一行是**浅色木纹底**，白字看不清，所以改成近黑；用户给 ID 元素设的底色/背景图不影响字色。
    /// </summary>
    public const string PlayerIdTextColor = "#FF141414";

    /// <summary>
    /// GAME1/2/3 小标签的字号（1.0.43：用户要求调大，18 → **22**；标签框同步从 20 加高到 24）。
    /// 左右两侧一致。
    /// </summary>
    public const double GameLabelFont = 20.9;

    private static List<Rect> BuildGrid(double originX, int columns, int rows)
    {
        var rects = new List<Rect>(columns * rows);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                rects.Add(new Rect(originX + column * (GlobalBanCell + GlobalBanGap), GlobalBanRowY(row),
                    GlobalBanCell, GlobalBanCell));
            }
        }

        return rects;
    }
}
/// <summary>
/// **BpPanel pick 展示框的原始背景 + 队伍主题色渐变（1.0.53）**。
///
/// <para>背景来自 neo 工程 <c>bp.png</c> 底部真正画角色格的那一段：求生 4 格在
/// x = 0 / 190 / 380 / 570（每格 190 宽）、监管 1 格在 x = 1150–1920；皮肤的 alpha 从 **y = 820**
/// 才开始，所以取 y = 820–1034（215 高）。裁出来用 <c>Stretch=Fill</c> 铺进现有槽位
/// （求生 186×220 / 监管 770×220），保留面板质感与格间 ~2px 亮分隔线。</para>
///
/// <para>渐变叠在背景之上、角色立绘之下：StartPoint=(0,0) 完全透明 → EndPoint=(0,1)
/// 主题色 alpha = 0.90（230/255），把 bp.png 里烘焙的蓝 / 红底染成当前队伍主题色。
/// 两个图层都走 <see cref="CornerRadius"/> = 7（与原来的 <c>AddBand</c> / 外框一致）。</para>
/// </summary>
public static class OverlayPickBackdrop
{
    /// <summary>背景素材（EmbeddedResource，见 <see cref="OverlayAssets"/>）。</summary>
    public const string AssetName = "bp.png";

    /// <summary>
    /// 立绘相对槽位的**垂直下移量**（1.0.56，用户要求：「立绘大小改回去，位置往下动一些，白框删掉」）。
    /// 立绘仍按槽位原尺寸绘制、由槽位裁切，只把内容整体下移，底部超出的部分被槽位裁掉。
    /// </summary>
    public const double PortraitOffsetY = 8;

    /// <summary>pick 槽的圆角（与原来 <c>AddBand(..., 7)</c> 及外框一致）。</summary>
    public const double CornerRadius = 0;   // 1.0.59（用户要求）：角色展示框不加圆角

    /// <summary>bp.png 里 pick 面板真正不透明的第一行（y 815–819 是全透明）。</summary>
    public const double SourceTop = 820;

    /// <summary>从 bp.png 取的源高度（820–1034，底边 1035 与槽位一致）。</summary>
    public const double SourceHeight = 215;

    /// <summary>bp.png 求生 pick 每格宽度（面板分隔线在 189–190 等位置）。</summary>
    public const double SurvivorPanelWidth = 190;

    /// <summary>bp.png 监管 pick 面板的左边（1150–1920）。</summary>
    public const double HunterSourceX = 1162;

    /// <summary>bp.png 监管 pick 面板宽度。</summary>
    public const double HunterSourceWidth = 752;

    /// <summary>渐变顶部 alpha（0 = 完全不遮挡原背景）。</summary>
    public const double TopOpacity = 0;

    /// <summary>渐变底部 alpha（主题色；0.90，落在验收要求的 0.85–0.95 内）。</summary>
    public const double BottomOpacity = 0.90;

    /// <summary>
    /// 第 <paramref name="index"/> 个槽要裁的 bp.png 矩形：
    /// 求生 = <c>(index × 190, 820, 190, 215)</c>；监管 = <c>(1150, 820, 770, 215)</c>。
    /// </summary>
    /// <summary>
    /// bp.png 面板四周的白框线内缩量（1.0.57）：裁背景时跳过这几像素，
    /// 否则烘焙在图里的白边会跟着铺到槽位四周 —— 用户要求「白框删掉」。
    /// </summary>
    public const int SourceInset = 6;   // 1.0.59：bp.png 面板顶/右有 2px 白边 + 分隔线，inset 6 才能完全跳过

    public static Int32Rect SourceRect(PlayerCamp camp, int index)
    {
        if (camp == PlayerCamp.Sur)
        {
            int slot = Math.Clamp(index, 0, MatchHalfRecord.OnFieldSurvivorCount - 1);
            return new Int32Rect(
                (int)Math.Round(slot * SurvivorPanelWidth) + SourceInset,
                (int)Math.Round(SourceTop) + SourceInset,
                (int)Math.Round(SurvivorPanelWidth) - SourceInset * 2,
                (int)Math.Round(SourceHeight) - SourceInset * 2);
        }

        return new Int32Rect(
            (int)Math.Round(HunterSourceX) + SourceInset,
            (int)Math.Round(SourceTop) + SourceInset,
            (int)Math.Round(HunterSourceWidth) - SourceInset * 2,
            (int)Math.Round(SourceHeight) - SourceInset * 2);
    }

    /// <summary>队伍主题色（非法 / 空时按阵营回退，与渲染器其它地方一致）。</summary>
    public static Color ThemeColor(string? themeColor, PlayerCamp camp)
        => OverlayColors.Parse(themeColor, camp == PlayerCamp.Sur ? OverlayColors.Survivor : OverlayColors.Hunter);

    /// <summary>渐变顶部颜色（主题色 RGB、alpha = 0）。</summary>
    public static Color TopColor(string? themeColor, PlayerCamp camp)
        => WithAlpha(ThemeColor(themeColor, camp), TopOpacity);

    /// <summary>渐变底部颜色（主题色 RGB、alpha = 230）。</summary>
    public static Color BottomColor(string? themeColor, PlayerCamp camp)
        => WithAlpha(ThemeColor(themeColor, camp), BottomOpacity);

    /// <summary>
    /// 从上到下的主题色渐变（相对坐标 0 → 1，底部 alpha = <see cref="BottomOpacity"/>）。
    /// 返回已 Freeze 的画笔，可跨渲染线程复用。
    /// </summary>
    public static LinearGradientBrush GradientBrush(string? themeColor, PlayerCamp camp)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(TopColor(themeColor, camp), 0));
        brush.GradientStops.Add(new GradientStop(BottomColor(themeColor, camp), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 把 bp.png 的 <paramref name="sourceRect"/> 裁成一张位图（已 Freeze）。
    /// 用 <see cref="CroppedBitmap"/> 而不是 <see cref="ImageBrush"/> 的 Viewbox：
    /// 这里裁的是绝对像素矩形，CroppedBitmap 的坐标语义最直接，也便于自检逐像素核对。
    /// 素材缺失 / 裁切失败返回 null（调用方退回原来的暗底，绝不让槽位变透明）。
    /// </summary>
    public static BitmapSource? BackgroundImage(Int32Rect sourceRect)
    {
        if (OverlayAssets.Get(AssetName) is not BitmapSource image) return null;
        try
        {
            var cropped = new CroppedBitmap(image, sourceRect);
            cropped.Freeze();
            return cropped;
        }
        catch
        {
            return null;
        }
    }

    private static Color WithAlpha(Color color, double opacity)
    {
        byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255, MidpointRounding.AwayFromZero), 0, 255);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
/// <summary>
/// **单队得分层（ScoreSur / ScoreHun，1.0.79 起叫「队伍一得分 / 队伍二得分」）的版式**。
///
/// <para>按用户给的参考图（302×111 木纹牌）量出来：左边一个大数字（该队**当前半场小分**），
/// 右边一行队名，下面一行三个小字「总小分 / W / D」（总小分 = 整个 BO 系列累计小分，
/// W = 该队已赢下的 BO 数、D = 平局 BO 数，与 BpPanel 的「过去 BO 战果 W{n}  D{n}」同源）。</para>
///
/// <para>参考图的右侧队徽 + 深蓝底是内置皮肤的一部分，用户明确要求**不要**：这两层的背景
/// 只有用户自己上传的图（没传就是透明），文字统一用深色（木纹/浅色底上清晰）。
/// 设计坐标固定 300×105，实际渲染按图层尺寸等比缩放（同 BpPanel 的 mapper 语义）。</para>
///
/// <para><b>1.0.81（用户改口）</b>：队伍一 = **求生者阵营**那支队（固定左牌）、队伍二 = **监管者阵营**
/// 那支队（固定右牌）；两块牌子**镜像对称**（左牌「数字在左、队名在右」，右牌「队名在左、数字在右」），
/// 且本局小分（大数字）整体上移 4、向牌子中心方向挪 6。</para>
/// </summary>
public static class OverlayTeamScoreLayout
{
    public const double DesignWidth = 300;
    public const double DesignHeight = 105;

    /// <summary>文字颜色（参考图上的字是近黑色；浅色木纹底上可读）。</summary>
    public const string TextColor = "#FF141414";

    // ---------------------------------------------------------------- 1.0.82：按用户示意图重排
    // 示意图（左侧示例，右侧镜像对称）：
    //   左上大块「队名」；其下方居中一块「W/D」；
    //   右侧一列：上面高块 = 本局小分（大数字），下面小块 = 总小分；
    //   W/D 的中线和队名中线对齐；本局小分下边界和队名下边界对齐；总小分左边界和本局小分左边界对齐。
    // 换算方式：把示意图里元素矩形按示意牌内框 520×230 等比映射到设计 300×105。

    /// <summary>本局小分（大数字，右侧一列上面那块）。</summary>
    public static Rect BigNumber { get; } = new(220, 3, 44, 58);

    /// <summary>大数字字号（数字字形高度 ≈ 字号的 0.72）。</summary>
    public const double BigNumberFont = 58;

    /// <summary>队名区域（示意图左上大块，宽 154；左牌右对齐、右牌左对齐 —— 镜像）。</summary>
    public static Rect TeamName { get; } = new(25, 22, 154, 38);

    /// <summary>队名字号上限（名字短时就用这个字号）。</summary>
    public const double TeamNameFont = 36;

    /// <summary>
    /// 队名字号下限（1.0.82：队名按名字长度自适应字号，尽量不出现省略号）。
    /// 长队名会等比缩到能放进 <see cref="TeamName"/> 的宽度，但不小于这个字号；实在放不下才交给省略号。
    /// </summary>
    public const double TeamNameMinFont = 14;

    /// <summary>队名自适应字号时给文字框留的内边距（设计 px；避免文字贴到边框）。</summary>
    public const double TeamNamePadding = 4;

    /// <summary>总小分（右侧一列下面那块；左边界和 <see cref="BigNumber"/> 左边界对齐）。</summary>
    public static Rect TotalMinor { get; } = new(220, 70, 44, 28);

    /// <summary>W/D 这一组小字的**中线**（和队名区域中线对齐；镜像后是 300 - 这个值）。</summary>
    public const double WdCenterX = 102;

    /// <summary>W/D 这一组小字的顶边（和总小分同一行）。</summary>
    public const double WdTop = 70;

    /// <summary>W 和 D 两段文字之间的间距（设计 px）。</summary>
    public const double WdGap = 18;

    /// <summary>W/D 文字框高度（设计 px，只影响垂直排版记录）。</summary>
    public const double WdHeight = 28;

    /// <summary>小字行字号。</summary>
    public const double SmallFont = 26;

    /// <summary>
    /// 把设计坐标里的矩形按牌子**镜像**（<paramref name="mirrored"/> = 右牌）：
    /// <c>x' = DesignWidth - x - width</c>，y / 宽高不变。这样两块牌子左右对称。
    /// </summary>
    public static Rect Place(Rect rect, bool mirrored)
        => mirrored
            ? new Rect(DesignWidth - rect.X - rect.Width, rect.Y, rect.Width, rect.Height)
            : rect;

    /// <summary>
    /// 队名对齐（1.0.82 按用户示意图）：**镜像** —— 左牌右对齐（贴向画面中心那一侧）、右牌左对齐。
    /// 大数字 / 总小分 / W / D 都居中，不需要额外对齐参数。
    /// 2.3.0（用户改口）：队名也要在队名框里**居中**，不再左右镜像贴边。
    /// </summary>
    public static TextAlignment NameAlignment(bool mirrored) => TextAlignment.Center;
}

/// <summary>
/// **每一层的内容签名**（第 4 轮：内容变化时只重渲染受影响的层）。
///
/// <para>原来 overlay 位图缓存 key 里放的是**整份快照的版本号** —— 任何一处数据变化都会让 6 个可见层
/// 全部重渲染。第 4 轮各层都有真实内容后这不可接受了（用户要求"改一张卡只重渲染 BpPanel"）。
/// 这里按图层种类列出**这一层真的画上去的字段**，只有签名变了才重建可视树。</para>
///
/// <para>全部是只读投影上的纯字符串拼接；渲染时按快照版本缓存一次，不是每帧重算。</para>
/// </summary>
public static class OverlayContentSignature
{
    /// <summary>某一层在当前快照下的内容签名（不同签名 = 必须重渲染）。</summary>
    public static string For(OverlayLayerKind kind, OverlaySnapshotData snapshot, OverlayLayer? layer = null) => kind switch
    {
        OverlayLayerKind.BpPanel => BpPanel(snapshot, layer),
        OverlayLayerKind.ScoreGlobal => ScoreGlobal(snapshot),
        // 1.0.81（用户改口）：两块牌子按**阵营**取数 —— 队伍一 = 求生者阵营那支队（左）、
        // 队伍二 = 监管者阵营那支队（右）。换半场后两队阵营互换，牌子里的队也跟着换，位置（左/右）不变。
        OverlayLayerKind.ScoreSur => TeamScore(snapshot, PlayerCamp.Sur),
        OverlayLayerKind.ScoreHun => TeamScore(snapshot, PlayerCamp.Hun),
        OverlayLayerKind.MapPanel => MapPanel(snapshot, layer),
        OverlayLayerKind.BpOverview => Overview(snapshot),
        OverlayLayerKind.CutScene => CutScene(snapshot),
        _ => string.Empty,
    };

    private static string BpPanel(OverlaySnapshotData snapshot, OverlayLayer? layer)
    {
        var parts = new List<string>
        {
            Team(snapshot.Team1), Team(snapshot.Team2),
            "bo" + snapshot.BestOf, "g" + snapshot.CurrentGame,
            "active:" + snapshot.ActiveHalfKey,
            snapshot.CurrentHalfTitle, snapshot.CurrentCardTitle,
            snapshot.BpScore.SummaryText, snapshot.SeriesStatusText,
            snapshot.GameProgressText, snapshot.CurrentHalfInfo.ScoreText,
            // 1.0.34：比分带按截图重排，用上半场/下半场 + 队列区分阶段文字，用双方阵营区分左右列。
            "half:" + snapshot.CurrentHalf, "homeCamp:" + snapshot.CurrentHalfInfo.HomeCamp,
            "awayCamp:" + snapshot.CurrentHalfInfo.AwayCamp,
            "series:" + snapshot.Series.TotalMajorHome + ":" + snapshot.Series.TotalMajorAway,
            snapshot.SlotPlan.Text,
            $"cur:{snapshot.SlotPlan.CurrentArea}:{snapshot.SlotPlan.NextSlotIndex}",
            "map:" + snapshot.MapName,
        };
        // 1.0.43：BpPanel 的 31 个元素（矩形 / 字号 / 显隐）也是内容的一部分 ——
        // 改一个元素只让 BpPanel 重渲染，其它层不受影响。
        parts.Add("bpe:" + (layer?.BpElementsSignature ?? string.Empty));
        parts.AddRange(snapshot.MapBans.Select(name => "mb:" + name));
        foreach (var info in snapshot.GlobalBans)
        {
            parts.Add($"gb:{info.TeamIndex}:{info.Camp}:{info.Capacity}");
            parts.AddRange(info.Entries.Select(entry =>
                $"gbe:{entry.BoNumber}:{entry.SlotNumber}:{entry.Name}"));
        }

        AddChoices(parts, snapshot.SurvivorBans, "sb");
        AddChoices(parts, snapshot.SurvivorPicks, "sp");
        AddChoices(parts, snapshot.HunterBans, "hb");
        AddChoices(parts, snapshot.HunterPicks, "hp");
        // 立绘下方现在画的是**选手 ID + 角色**（来自阵容投影），它们变了也必须重渲染。
        AddLineup(parts, snapshot);

        // 1.0.45：pick 的**显示顺序**（确认前 = 选择顺序 / 确认后 = 上场位置）与全身立绘路径
        // 都是 BpPanel 的内容 —— 顺序变了必须重渲染一次（过渡用的就是"确认前那份位图"）。
        parts.Add("sporder:" + string.Join(",", snapshot.SurvivorPickSlots.Select(slot =>
            slot.CharacterName + "@" + slot.PlayerId)));
        foreach (var pair in snapshot.SurvivorFullImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            parts.Add("full:sur:" + pair.Key + "=" + pair.Value);
        foreach (var pair in snapshot.HunterFullImages.OrderBy(item => item.Key, StringComparer.Ordinal))
            parts.Add("full:hun:" + pair.Key + "=" + pair.Value);
        return string.Join('|', parts);
    }

    private static string ScoreGlobal(OverlaySnapshotData snapshot)
    {
        var parts = new List<string>
        {
            Team(snapshot.Team1), Team(snapshot.Team2), "bo" + snapshot.BestOf,
            "g" + snapshot.CurrentGame, snapshot.SeriesStatusText,
            "major:" + snapshot.Series.TotalMajorHome + ":" + snapshot.Series.TotalMajorAway,
            "minor:" + snapshot.Series.TotalMinorHome + ":" + snapshot.Series.TotalMinorAway,
        };

        foreach (var half in snapshot.AllHalves)
            parts.Add($"h:{half.BoNumber}:{half.Half}:{half.Settled}:{half.HomeScore}:{half.AwayScore}");
        foreach (var bo in snapshot.Series.Bos)
            parts.Add($"bo:{bo.BoNumber}:{bo.IsComplete}:{bo.HomeMajor}:{bo.AwayMajor}");
        parts.Add("tb:" + snapshot.Series.Tiebreak.IsComplete);
        return string.Join('|', parts);
    }

    private static string TeamScore(OverlaySnapshotData snapshot, PlayerCamp camp)
    {
        // 1.0.79：版式改成参考图（大数字 = 当前半场该队小分 + 队名 + 总小分 + 过去 BO 战果 W/D）。
        // 1.0.81（用户改口）：按**阵营**取队伍 —— 求生者阵营 = 队伍一（左牌）、监管者阵营 = 队伍二（右牌）；
        // 该队当前半场小分仍按队伍序号从 CurrentHalfInfo 的 Home/Away 里取（Home = 队伍1、Away = 队伍2）。
        OverlayTeamInfo team = snapshot.TeamForCamp(camp);
        int teamIndex = team.Index;
        int currentHalf = teamIndex == 0 ? snapshot.CurrentHalfInfo.HomeScore : snapshot.CurrentHalfInfo.AwayScore;
        return string.Join('|', Team(team), "camp:" + camp, "team:" + teamIndex,
            "cur:" + currentHalf,
            "boMinor:" + snapshot.BpScore.CurrentBoMinorFor(teamIndex),
            "total:" + snapshot.BpScore.TotalMinorFor(teamIndex),
            "settled:" + snapshot.BpScore.SettledTotalMinorFor(teamIndex),
            "w:" + snapshot.BpScore.WinsFor(teamIndex),
            "d:" + snapshot.BpScore.Draws,
            snapshot.CurrentHalfTitle, "bo" + snapshot.BestOf);
    }

    private static string MapPanel(OverlaySnapshotData snapshot, OverlayLayer? layer)
    {
        var parts = new List<string> { "map:" + snapshot.MapName, snapshot.SlotPlan.Text };
        parts.Add($"cur:{snapshot.SlotPlan.CurrentArea}:{snapshot.SlotPlan.NextSlotIndex}");
        parts.AddRange(snapshot.MapBans.Select(name => "mb:" + name));
        // 1.0.61：MapV2 一行 9 卡还要画队伍主题色 / 阵营，以及 9 张地图图的路径 —— 这些变了必须重渲染
        // （否则换队色 / 换图后地图层不更新）。**1.0.63**：每张卡的归属由规则派生
        // （选中卡 = 选图队伍、ban 卡 = 选图队伍的对方），归属 / 阵营一变也必须重渲染。
        // 地图图走 AllMapImageFor：9 张卡都要有图，不能只收“选中图 + ban 列表”里的那两张。
        parts.Add("t1:" + Team(snapshot.Team1));
        parts.Add("t2:" + Team(snapshot.Team2));
        parts.Add($"owner:{snapshot.MapPickActor}:{snapshot.MapBanActor}:" +
                  $"{snapshot.MapPickCamp}:{snapshot.MapBanCamp}");
        foreach (string name in OverlayMapV2Layout.MapNames)
            parts.Add("mimg:" + name + "=" + (snapshot.AllMapImageFor(name) ?? string.Empty));
        // 1.0.69 P2：MapPanel 的元素（9 卡 + 竖排「第X场」）的矩形 / 字号 / 显隐 / 背景也是内容的一部分 ——
        // 改一个地图元素只让 MapPanel 重渲染，其它层不受影响。
        parts.Add("mape:" + (layer?.MapElementsSignature ?? string.Empty));
        return string.Join('|', parts);
    }

    private static string Overview(OverlaySnapshotData snapshot)
    {
        var parts = new List<string>
        {
            Team(snapshot.Team1), Team(snapshot.Team2), "g" + snapshot.CurrentGame,
            "bo" + snapshot.BestOf, snapshot.CurrentHalfTitle, snapshot.SeriesScoreText,
            snapshot.SeriesStatusText, snapshot.CurrentHalfInfo.MapDisplay, snapshot.SlotPlan.Text,
            $"cur:{snapshot.SlotPlan.CurrentArea}:{snapshot.SlotPlan.NextSlotIndex}",
        };

        foreach (var half in snapshot.CurrentBoHalves) parts.Add("half:" + half.SummaryText);
        AddChoices(parts, snapshot.SurvivorBans, "sb");
        AddChoices(parts, snapshot.SurvivorPicks, "sp");
        AddChoices(parts, snapshot.HunterBans, "hb");
        AddChoices(parts, snapshot.HunterPicks, "hp");
        return string.Join('|', parts);
    }

    private static string CutScene(OverlaySnapshotData snapshot)
    {
        var parts = new List<string>
        {
            Team(snapshot.Team1), Team(snapshot.Team2), snapshot.SeriesScoreText,
            "bo" + snapshot.BestOf, snapshot.SeriesStatusText, "map:" + snapshot.CurrentHalfInfo.MapDisplay,
            // 2.2.0：监管辅助特质（转场监管大卡黑带最右一枚图标）变了，这一层必须重渲染。
            "trait:" + (snapshot.Team1.TraitKey ?? "-") + "/" + (snapshot.Team2.TraitKey ?? "-"),
        };
        AddLineup(parts, snapshot);
        return string.Join('|', parts);
    }

    private static string Team(OverlayTeamInfo team) => $"{team.Index}:{team.Name}:{team.ThemeColor}:{team.Camp}";

    private static void AddChoices(ICollection<string> parts, IReadOnlyList<OverlayChoiceInfo> choices, string prefix)
    {
        foreach (var choice in choices) parts.Add($"{prefix}:{choice.Camp}:{choice.Name}:{choice.IsBan}");
    }

    private static void AddLineup(ICollection<string> parts, OverlaySnapshotData snapshot)
    {
        foreach (var player in snapshot.Lineup)
            parts.Add($"p:{player.PlayerId}:{player.Camp}:{player.CharacterName}:{string.Join(',', player.Talents)}");
    }
}

/// <summary>
/// **BO 比分（原「系列总比分」）表格几何**（1.0.92 按用户给的实拍图重做，不再用内置皮肤）。
///
/// 设计稿 1600×200（8:1，与图层默认矩形一致）：表头 64 高（32%）；
/// 左「TEAM」列 288（18%）；右「TOTAL」列 312（19.5%）；中间按 BO 数均分
/// （BO3 = 3 列 / BO5 = 5 列，需要加赛时再追加一列 OVERTIME）。
/// 每局列再对半分成 FIRST HALF / SECOND HALF 两个格子。
/// </summary>
public static class OverlayBoScoreLayout
{
    public const double DesignWidth = 1600;
    public const double DesignHeight = 200;

    /// <summary>表头高度（实拍 38/119 ≈ 32%）。</summary>
    public const double HeaderHeight = 64;

    /// <summary>左下角「TEAM」列宽（实拍 100/555 ≈ 18%）。</summary>
    public const double TeamWidth = 288;

    /// <summary>右侧「TOTAL」列宽（实拍 108/555 ≈ 19.5%）。</summary>
    public const double TotalWidth = 312;

    /// <summary>两行队伍的区域起点（= 表头底部）。</summary>
    public const double BodyTop = HeaderHeight;

    /// <summary>每行队伍的高度。</summary>
    public const double RowHeight = (DesignHeight - HeaderHeight) / 2;

    // ---- 表头文字 ----
    public const double TeamFont = 38;
    public const double GameFont = 32;
    public const double HalfFont = 15;
    public const double TotalFont = 40;

    // ---- 队伍行 ----
    public const double NameFont = 36;
    public const double ScoreFont = 38;
    public const double TotalScoreFont = 52;

    /// <summary>阵营圆徽章直径。</summary>
    public const double BadgeSize = 48;

    /// <summary>中间各局列合计宽度。</summary>
    public static double GamesWidth => DesignWidth - TeamWidth - TotalWidth;

    public static double GameWidth(int columns) => GamesWidth / Math.Max(1, columns);

    public static double GameStart(int index, int columns) => TeamWidth + index * GameWidth(columns);

    public static double TotalStart => DesignWidth - TotalWidth;

    public static double RowTop(int row) => BodyTop + row * RowHeight;

    /// <summary>左「TEAM」单元格（队伍主题色块 + 队名）。</summary>
    public static Rect TeamCell(int row) => new(0, RowTop(row), TeamWidth, RowHeight);

    /// <summary>某个半场单元格：<paramref name="half"/> 0 = 上半场、1 = 下半场。</summary>
    public static Rect HalfCell(int index, int columns, int half, int row)
    {
        double width = GameWidth(columns) / 2;
        return new(GameStart(index, columns) + half * width, RowTop(row), width, RowHeight);
    }

    /// <summary>右侧「TOTAL」单元格。</summary>
    public static Rect TotalCell(int row) => new(TotalStart, RowTop(row), TotalWidth, RowHeight);
}

/// <summary>
/// **MapPanel 的槽位几何**（<c>mapBp.png</c> 是 310×505）。全部按设计稿像素给，图层缩放后按比例映射。
/// </summary>
public static class OverlayMapLegendLayout
{
    public const double DesignWidth = 310;
    public const double DesignHeight = 505;

    public static Rect Title { get; } = new(14, 10, 282, 34);

    public static Rect MapImage { get; } = new(15, 50, 280, 244);

    public static Rect MapName { get; } = new(15, 300, 280, 38);

    public static Rect PickState { get; } = new(15, 340, 280, 26);

    public static Rect BanLabel { get; } = new(15, 372, 280, 24);

    /// <summary>地图 ban 行（缩略图 54×36 + 名字），最多画 3 行。</summary>
    public static Rect BanRow(int index) => new(15, 402 + index * 32, 280, 30);

    public static Rect BanRowThumb(Rect row) => new(row.X, row.Y, 54, 30);

    public static Rect BanRowName(Rect row) => new(row.X + 60, row.Y + 4, row.Width - 60, 24);
}

/// <summary>
/// **MapPanel 的 MapV2 布局（1.0.61）**：一行 9 张地图卡，坐标抄自 neo-bpsys-wpf
/// <c>Views\Windows\WidgetsWindow.xaml</c> 的 <c>MapV2Canvas</c>（1440×160，卡片 x=50.5/204/359/…/1289，
/// 宽 149/151，高 160），按背景素材 <c>mapBpV2.png</c>（1905×220）铺到图层 1920×220 的比例换算：
/// **x / 宽 × (1920/1440)、高 × (220/160)**。这样 9 张卡的内沿与 <c>mapBpV2.png</c> 里画好的
/// 9 个卡槽（1905 宽下 x=65+205i、宽 200）在 1920 宽图层上逐像素对齐（误差 &lt; 0.5px）。
///
/// <para>卡片从上到下：**整张地图缩略图** → 地图名（阿里巴巴普惠体）→ 阵营小字 + 圆形阵营图标。
/// **顶部状态条 / 阵营图标一律不画**（1.0.61 收尾：用户要求“上面的颜色和示意去掉”）；
/// picked / banned 的主题色只通过**缩略图上的渐变**表达 —— 从顶部（主题色 alpha≈230）向下渐隐到
/// 透明（alpha 0），方向与角色 pick 的渐变（下浓上透明）相反。ban 卡的缩略图走灰阶，并在卡片
/// **中央**叠 <c>CurrentBanLock.png</c>；被选中的地图既不灰、也不加锁。</para>
///
/// <para>卡片顺序 = 用户截图：军工厂 / 红教堂 / 圣心医院 / 湖景村 / 月亮河公园 / 里奥的回忆 /
/// 永眠镇 / 唐人街 / 不归林（与 <see cref="GamePools.DefaultMaps"/> 相比湖景村与里奥的回忆互换）。</para>
/// </summary>
public static class OverlayMapV2Layout
{
    public const double DesignWidth = 1920;
    public const double DesignHeight = 220;

    /// <summary>卡片数量（固定 9 张）。</summary>
    public const int CardCount = 9;

    /// <summary>卡片地图名字号（1.0.69 的硬编码值；可在 <c>mapElements</c> 的 fontSize 里覆盖）。</summary>
    public const double CardNameFontSize = 19;

    /// <summary>左侧竖排标签字号（1.0.69 的硬编码值；可在 <c>mapElements</c> 的 fontSize 里覆盖）。</summary>
    public const double MapLabelFontSize = 20;

    /// <summary>
    /// 左侧竖排「第X场」的默认元素矩形（design px；1.0.69 的起排位置 = 左侧 2px、顶部 14px）。
    /// </summary>
    public static Rect BoLabelRect { get; } = new(2, 14, 58, 110);

    /// <summary>地图名的上边 / 高度（design px；9 张卡同一基线）。</summary>
    public const double NameTop = 168;
    public const double NameHeight = 28;

    /// <summary>阵营文字 / 圆形阵营图标所在行（design px）。</summary>
    public const double CampTop = 196;
    public const double CampHeight = 24;

    /// <summary>底部队名文字的字号（design px；2.1.8 起这个位置画队伍名而不是阵营）。</summary>
    public const double CampLabelFontSize = 14;

    /// <summary>队名过长时字号最多缩到原来的 60%，再缩就看不清了 —— 仍放不下就折两行。</summary>
    public const double CampLabelMinScale = 0.6;

    /// <summary>
    /// 量一段**黑色队名**（Normal 字重）在给定字号下的宽度（design px）。
    /// 队名过长时用它决定缩字号还是折行（用户 r2q4：先缩字号，再折两行；不要总出省略号）。
    /// </summary>
    public static double MeasureCampLabelWidth(string? label, double fontSize)
    {
        string text = label ?? string.Empty;
        if (text.Length == 0 || fontSize <= 0) return 0;

        var typeface = new Typeface(OverlayFonts.Family, FontStyles.Normal, FontWeights.Normal,
            FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.Black, 1.0);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>
    /// 地图卡底部队名的字号拟合（2.1.8，用户 r2q4）：先按原字号量宽，放不下就**等比缩字号**
    /// （最低到 60%）；缩到 60% 仍放不下才 <paramref name="wrap"/> = true，交给调用方折两行
    /// （折行仍用 60% 字号，24 高的一行放得下两行小字）。**任何情况下都不出现省略号**。
    /// </summary>
    public static double FitCampLabel(string? label, double fontSize, double maxWidth, out bool wrap)
    {
        wrap = false;
        if (string.IsNullOrEmpty(label) || fontSize <= 0 || maxWidth <= 1) return fontSize;

        double full = MeasureCampLabelWidth(label, fontSize);
        if (full <= maxWidth || full <= 0.5) return fontSize;

        double minFont = Math.Max(6, fontSize * CampLabelMinScale);
        double shrunk = Math.Max(minFont, fontSize * maxWidth / full);
        shrunk = Math.Floor(shrunk * 2) / 2;   // 半像素取整
        if (MeasureCampLabelWidth(label, shrunk) <= maxWidth) return shrunk;

        wrap = true;
        return minFont;
    }

    /// <summary>
    /// 地图卡底部「求生者 / 监管者」字样与圆形阵营图标的颜色（1.0.75 用户要求「改成黑色的」）。
    /// 卡面缩略图是浅色/亮色地图图，白色小字看不清，所以文字与图标统一用近黑。
    /// </summary>
    public const string CampTextColor = "#FF141414";

    /// <summary>
    /// 左侧竖排「第X场」的字色（1.0.75 用户要求「第X局也改成黑色的」——1.0.72 起只剩「第X场」）。
    /// 竖条默认没背景时是透明的，用户会自己铺浅色背景图，故文字用近黑。
    /// </summary>
    public const string MapLabelTextColor = "#FF141414";

    /// <summary>缩略图左右内缩（design px）。1.0.67（用户要求「不要黑色的地方」）：0 = 铺满卡片左右。</summary>
    public const double ThumbInset = 0;

    /// <summary>缩略图上边（design px）。1.0.67：0 = 铺满卡片顶部（去掉地图图上的黑边）。</summary>
    public const double ThumbTop = 0;

    /// <summary>缩略图底边（design px）：166 给地图名留 28px 的底带。</summary>
    public const double ThumbBottom = 166;

    /// <summary>被 ban 的地图中央那把锁的边长（design px；用户要求约 44–52）。</summary>
    public const double LockSize = 48;

    /// <summary>渐变顶部 alpha（主题色 alpha≈230/255 ≈ 0.90，验收要求 ≈0.9）。</summary>
    public const double GradientTopAlpha = 0.90;

    /// <summary>渐变底部 alpha（完全透明）。</summary>
    public const double GradientBottomAlpha = 0;

    /// <summary>9 张卡的矩形（design px，1920×220）。</summary>
    public static IReadOnlyList<Rect> Cards { get; } = BuildCards();

    /// <summary>
    /// 9 张地图名（**固定顺序 = 用户截图**）：军工厂 / 红教堂 / 圣心医院 / 湖景村 / 月亮河公园 /
    /// 里奥的回忆 / 永眠镇 / 唐人街 / 不归林。
    /// <para>与 <see cref="GamePools.DefaultMaps"/> 的唯一区别是**湖景村与里奥的回忆互换**（用户截图顺序）；
    /// 池子本身仍按原顺序建，渲染只按这里的固定顺序摆卡。</para>
    /// </summary>
    public static IReadOnlyList<string> MapNames { get; } =
        new[] { "军工厂", "红教堂", "圣心医院", "湖景村", "月亮河公园", "里奥的回忆", "永眠镇", "唐人街", "不归林" };

    /// <summary>第 <paramref name="index"/> 张卡（0 起）的矩形。</summary>
    public static Rect Card(int index) => Cards[index];

    /// <summary>地图缩略图（所有卡同一几何：y 0–166、左右铺满卡片 —— 1.0.67 去掉上方/左右黑边）。</summary>
    public static Rect Thumb(int index)
    {
        Rect card = Card(index);
        return new Rect(card.X + ThumbInset, ThumbTop, card.Width - ThumbInset * 2, ThumbBottom - ThumbTop);
    }

    /// <summary>主题色渐变覆盖区 = 缩略图（盖在图上、地图名 / 锁之下）。</summary>
    public static Rect GradientRect(int index) => Thumb(index);

    /// <summary>被 ban 地图中央的锁（48×48，水平居中在卡片、垂直居中在缩略图）。</summary>
    public static Rect Lock(int index)
    {
        Rect thumb = Thumb(index);
        double size = Math.Min(LockSize, Math.Min(thumb.Width, thumb.Height));
        return new Rect(thumb.X + (thumb.Width - size) / 2, thumb.Y + (thumb.Height - size) / 2, size, size);
    }

    /// <summary>地图名的深色底带（横贯整张卡）。</summary>
    public static Rect NameBand(int index)
    {
        Rect card = Card(index);
        return new Rect(card.X, NameTop, card.Width, NameHeight);
    }

    /// <summary>地图名文字框。</summary>
    public static Rect Name(int index)
    {
        Rect card = Card(index);
        return new Rect(card.X + 4, NameTop, card.Width - 8, NameHeight);
    }

    /// <summary>底部阵营文字框（“求生者” / “监管者”）。</summary>
    public static Rect CampText(int index)
    {
        Rect card = Card(index);
        return new Rect(card.X + 10, CampTop, card.Width - 44, CampHeight);
    }

    /// <summary>底部圆形阵营图标（20×20）。</summary>
    public static Rect CampIcon(int index)
    {
        Rect card = Card(index);
        return new Rect(card.X + card.Width - 30, CampTop + 1, 20, 20);
    }

    /// <summary>阵营文字（1.0.61：卡片底部写“求生者 / 监管者”，不再写“求生方 / 监管方”）。</summary>
    public static string CampTitle(PlayerCamp camp) => camp.MapCardCampLabel();

    /// <summary>队伍主题色（非法 / 空时按阵营回退，与渲染器其它地方一致）。</summary>
    public static Color ThemeColor(string? themeColor, PlayerCamp camp)
        => OverlayColors.Parse(themeColor, camp == PlayerCamp.Sur ? OverlayColors.Survivor : OverlayColors.Hunter);

    /// <summary>渐变顶部颜色：主题色 RGB、alpha = 230（≈0.90）。</summary>
    public static Color GradientTopColor(string? themeColor, PlayerCamp camp)
        => WithAlpha(ThemeColor(themeColor, camp), GradientTopAlpha);

    /// <summary>渐变底部颜色：同主题色、alpha = 0。</summary>
    public static Color GradientBottomColor(string? themeColor, PlayerCamp camp)
        => WithAlpha(ThemeColor(themeColor, camp), GradientBottomAlpha);

    /// <summary>
    /// **由上到下**的主题色渐变（相对坐标 0 → 1）：顶部 alpha≈0.90、底部透明 —— 方向与
    /// <see cref="OverlayPickBackdrop.GradientBrush"/>（下浓上透明）相反。返回已 Freeze 的画笔。
    /// </summary>
    public static LinearGradientBrush GradientBrush(string? themeColor, PlayerCamp camp)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(GradientTopColor(themeColor, camp), 0));
        brush.GradientStops.Add(new GradientStop(GradientBottomColor(themeColor, camp), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// neo `MapV2Canvas` 的原始 9 个卡片矩形（1440×160）按 1920×220 等比换算。
    /// 位置逐个抄自 WidgetsWindow.xaml：50.5 / 204 / 359 / 514 / 669 / 824 / 979 / 1134 / 1289；
    /// 宽度 149（第一张）/ 151（其余）；高度 160、Top=0。
    /// </summary>
    private static Rect[] BuildCards()
    {
        double[] lefts = { 50.5, 204, 359, 514, 669, 824, 979, 1134, 1289 };
        const double neoWidth = 1440;
        const double neoHeight = 160;
        double scaleX = DesignWidth / neoWidth;
        double scaleY = DesignHeight / neoHeight;
        var cards = new Rect[lefts.Length];
        for (int i = 0; i < lefts.Length; i++)
        {
            double width = i == 0 ? 149 : 151;
            cards[i] = new Rect(lefts[i] * scaleX, 0, width * scaleX, neoHeight * scaleY);
        }

        return cards;
    }

    private static Color WithAlpha(Color color, double opacity)
    {
        byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255, MidpointRounding.AwayFromZero), 0, 255);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}

/// <summary>
/// **赛后数据（原 BpOverview）的槽位几何**（设计 1200×200，1.0.89 起按实拍「赛后数据」横条重排）。
/// <para>
/// 实拍（788×130，等比放大到 1200×200）：整条 = 左队伍面板 + 中间内容 + 右队伍面板；
/// 中间顶部一条信息条（监管 ban 2 格 + 「第 N 局 上半局 / GAME N FIRST HALF」+ 本局监管 ban 掉的 4 名求生者头像），
/// 下面一行 4 名求生者卡 + 中央本局比分 + 监管者卡。
/// 按用户要求：**不画队徽**，左右两端是纯队伍主题色 + 黑色队名；整块背景纯黑；
/// 立绘格背景用「上黑下队伍主题色」的竖向渐变（与转场页同款，见
/// <see cref="OverlayCutSceneLayout.CardGradientBrush"/>）。
/// </para>
/// </summary>
public static class OverlayOverviewLayout
{
    public const double DesignWidth = 1200;
    public const double DesignHeight = 200;

    /// <summary>左队伍面板（纯主题色 + 黑色队名）。</summary>
    public static Rect LeftTeamPanel { get; } = new(0, 0, 176, 200);

    /// <summary>右队伍面板。</summary>
    public static Rect RightTeamPanel { get; } = new(1024, 0, 176, 200);

    /// <summary>顶部信息条（实拍是木纹；这里按「整块背景纯黑」画成深灰条 + 细边）。</summary>
    public static Rect TopStrip { get; } = new(176, 8, 848, 56);

    /// <summary>监管 ban（2 格；本局没有 ban 就画锁）。</summary>
    public static IReadOnlyList<Rect> HunterBanSlots { get; } = new[]
    {
        new Rect(184, 16, 72, 44),
        new Rect(272, 16, 72, 44),
    };

    /// <summary>顶部条中间的「第 N 局 上半局」。 </summary>
    public static Rect GameTitle { get; } = new(502, 10, 190, 26);

    /// <summary>顶部条中间的「GAME N FIRST HALF」。</summary>
    public static Rect GameTitleEn { get; } = new(502, 38, 190, 22);

    /// <summary>顶部条右侧：本局监管 ban 掉的 4 名求生者头像（1.0.89 用户说明）。</summary>
    public static IReadOnlyList<Rect> SurvivorBanSlots { get; } = new[]
    {
        new Rect(692, 16, 72, 44),
        new Rect(772, 16, 72, 44),
        new Rect(852, 16, 72, 44),
        new Rect(932, 16, 72, 44),
    };

    /// <summary>2.3.1：按实际总格数取「被 ban 的求生角色」头像格（右侧组右对齐；
    /// 超出默认 4 格时在**固定区域**内压缩格宽/间距，保证不压中间的局数标题）。</summary>
    public static Rect SurvivorBanSlotDynamic(int index, int total)
    {
        int count = Math.Max(0, total);
        const double right = 1004;
        const double left = 692;
        (double cell, double gap) = FitBanCell(count, right - left, 72, 8);
        double group = count * cell + Math.Max(0, count - 1) * gap;
        double start = right - group;
        return new Rect(start + index * (cell + gap), 16, cell, 44);
    }

    /// <summary>2.3.1：按实际总格数取「被 ban 的监管角色」头像格（左侧组左对齐；
    /// 超出默认 2 格时在**固定区域**内压缩格宽/间距，保证不压中间的局数标题）。</summary>
    public static Rect HunterBanSlotDynamic(int index, int total)
    {
        int count = Math.Max(0, total);
        const double left = 184;
        const double right = 502;
        (double cell, double gap) = FitBanCell(count, right - left, 72, 8);
        return new Rect(left + index * (cell + gap), 16, cell, 44);
    }

    /// <summary>给定区域宽度 / 目标格数，算一个不越界的格宽与间距（挤一点，但不小于 20px）。</summary>
    private static (double Cell, double Gap) FitBanCell(int count, double available, double preferredCell, double preferredGap)
    {
        if (count <= 0) return (preferredCell, preferredGap);
        double cell = preferredCell;
        double gap = preferredGap;
        if (count * cell + (count - 1) * gap > available)
        {
            gap = 2;
            cell = Math.Max(20, (available - (count - 1) * gap) / count);
        }
        return (cell, gap);
    }

    /// <summary>
    /// 4 名求生者卡（全身立绘；卡背景 = 上黑下队伍主题色渐变）。
    /// 1.0.91（用户：两侧队伍面板旁边那条黑缝不要）：卡片从 x=176 起紧贴左队伍面板，
    /// 合计 176..518，正好接上比分块，不再留 2px 黑缝。
    /// </summary>
    public static IReadOnlyList<Rect> PlayerCards { get; } = new[]
    {
        new Rect(176, 66, 85.5, 134),
        new Rect(261.5, 66, 85.5, 134),
        new Rect(347, 66, 85.5, 134),
        new Rect(432.5, 66, 85.5, 134),
    };

    /// <summary>中央本局比分（求生逃脱数 : 监管淘汰数）。</summary>
    public static Rect ScorePanel { get; } = new(518, 66, 167, 134);

    /// <summary>监管者卡（大立绘，同款渐变；1.0.91 起右边界到 1024，紧贴右队伍面板、不留黑缝）。</summary>
    public static Rect HunterCard { get; } = new(685, 66, 339, 134);

    /// <summary>队名字号上限（超宽时按实测宽度等比缩，尽量不出省略号）。</summary>
    public const double TeamNameMaxFont = 56;

    /// <summary>队名左右内边距（设计像素）。</summary>
    public const double TeamNamePadding = 12;

    /// <summary>本局比分数字的字号（设计像素；超宽时按实测再缩）。1.0.90：用户反馈太大，132 → 76。</summary>
    public const double ScoreMaxFont = 76;
}

/// <summary>
/// **CutScene（转场页）的槽位几何**（设计稿 1920×1080，1.0.84 起按实际比赛转场页重排）。
/// <para>
/// 实拍结构：顶部一条 147px 高信息条（左队伍面板 / 中央局数·地图·半场 / 右队伍面板），
/// 下面左 2×2 四名求生者卡、右侧一整块监管者卡，每张卡底部一条 72px 黑带（选手 ID + 天赋图标）。
/// 队伍面板是**纯主题色**底 + 黑色普惠体：队徽已按要求去掉，队徽+队名的位置全部放队名；
/// 两名选手的 W / D 大数字放在面板靠中央的一侧（W 在左、D 在右，两侧一致，不镜像）。
/// </para>
/// </summary>
public static class OverlayCutSceneLayout
{
    public const double DesignWidth = 1920;

    public const double DesignHeight = 1080;

    /// <summary>顶部信息条（实拍 13.6% × 1080 ≈ 147px）。</summary>
    public static Rect TopBar { get; } = new(0, 0, DesignWidth, 147);

    /// <summary>左队伍面板（0..740）。</summary>
    public static Rect LeftPanel { get; } = new(0, 0, 740, 147);

    /// <summary>中央面板（740..1184，背景 = 本局地图素材裁切铺满）。</summary>
    public static Rect CenterPanel { get; } = new(740, 0, 444, 147);

    /// <summary>右队伍面板（1184..1920）。</summary>
    public static Rect RightPanel { get; } = new(1184, 0, 736, 147);

    /// <summary>左队名（原图里队徽 + 队名的整段宽度，队徽去掉后全部给队名）。</summary>
    public static Rect LeftTeamName { get; } = new(24, 16, 430, 115);

    /// <summary>右队名（镜像位置）。</summary>
    public static Rect RightTeamName { get; } = new(1462, 16, 434, 115);

    /// <summary>左面板两个大数字（上 = 胜场 BO 数，下 = W / D 标签）：W 列 / D 列。</summary>
    public static Rect LeftWinsNumber { get; } = new(470, 6, 96, 98);

    public static Rect LeftWinsLabel { get; } = new(470, 100, 96, 30);

    public static Rect LeftDrawsNumber { get; } = new(586, 6, 96, 98);

    public static Rect LeftDrawsLabel { get; } = new(586, 100, 96, 30);

    /// <summary>右面板两个大数字（不镜像：仍是 W 在左、D 在右）。</summary>
    public static Rect RightWinsNumber { get; } = new(1238, 6, 96, 98);

    public static Rect RightWinsLabel { get; } = new(1238, 100, 96, 30);

    public static Rect RightDrawsNumber { get; } = new(1354, 6, 96, 98);

    public static Rect RightDrawsLabel { get; } = new(1354, 100, 96, 30);

    /// <summary>
    /// 中央：左侧「第一局 / GAME 1」两行（上方中文、下方英文）。
    /// 1.0.87（用户：把地图部分的文字全都往下移到垂直方向居中）：两行当一个整体，
    /// 在 147 高的顶栏里垂直居中（两行墨迹 38..110，中心 74 ≈ 顶栏中心 73.5）。
    /// </summary>
    public static Rect CenterGameTitle { get; } = new(752, 38, 120, 44);

    public static Rect CenterGameTitleEn { get; } = new(752, 84, 120, 26);

    /// <summary>
    /// 中央：地图名（白色大字，压在裁切后的地图素材上）。
    /// 1.0.86（用户：地图名字在地图部分水平居中）：矩形取「中央面板里两块文字之间」的净空，
    /// 即 872..1056（中心 964，与中央面板中心 962 基本一致），不再和中/英局数、半场文字相互压到。
    /// 1.0.87：矩形下移 31（6 → 37），文字在 147 高的顶栏里垂直居中（中心 74）。
    /// </summary>
    public static Rect CenterMapName { get; } = new(872, 37, 184, 74);

    /// <summary>中央：右侧「下半局 / SECOND HALF」两行。</summary>
    public static Rect CenterHalfTitle { get; } = new(1056, 38, 120, 44);

    public static Rect CenterHalfTitleEn { get; } = new(1056, 84, 120, 26);

    /// <summary>卡片底部黑带高（实拍 72px）。</summary>
    public const double CardBandHeight = 72;

    /// <summary>求生者卡（左 2×2，卡与卡之间留 3–4px 黑缝）：含底部黑带。</summary>
    public static IReadOnlyList<Rect> PlayerCards { get; } = new[]
    {
        new Rect(1, 147, 477, 485),
        new Rect(481, 147, 477, 485),
        new Rect(1, 632, 477, 448),
        new Rect(481, 632, 477, 448),
    };

    /// <summary>求生者立绘区（= 卡片去掉底部黑带）。</summary>
    public static Rect PlayerPortrait(int index)
    {
        Rect card = PlayerCards[index];
        return new Rect(card.X, card.Y, card.Width, Math.Max(1, card.Height - CardBandHeight));
    }

    /// <summary>求生者卡底部黑带。</summary>
    public static Rect PlayerBand(int index)
    {
        Rect card = PlayerCards[index];
        double height = Math.Min(CardBandHeight, card.Height);
        return new Rect(card.X, card.Bottom - height, card.Width, height);
    }

    /// <summary>监管者大卡（右，含底部黑带）。</summary>
    public static Rect HunterCard { get; } = new(962, 147, 958, 933);

    /// <summary>监管者立绘区。</summary>
    public static Rect HunterPortrait { get; } = new(962, 147, 958, 861);

    /// <summary>监管者卡底部黑带。</summary>
    public static Rect HunterBand { get; } = new(962, 1008, 958, 72);

    /// <summary>黑带里的选手 ID（左对齐，白色普惠体）。</summary>
    public static Rect BandId(Rect band) => BandId(band, 0);

    /// <summary>带左右微调的黑带 ID 矩形（监管者大卡的昵称要往右挪一点，见 1.0.86 用户要求）。</summary>
    public static Rect BandId(Rect band, double offsetX) =>
        new(band.X + 18 + offsetX, band.Y + 10, band.Width * 0.55, 52);

    /// <summary>监管者昵称相对求生者卡 ID 的额外右移量（设计像素，1.0.86）。</summary>
    public const double HunterIdOffsetX = 40;

    /// <summary>黑带里天赋图标行的高（方形图标，大小 = 高）。</summary>
    public const double TalentIconSize = 54;

    /// <summary>天赋图标之间的间距。</summary>
    public const double TalentIconGap = 12;

    /// <summary>天赋图标行右侧内边距（1.0.86：图标整体再往左一点，16 → 56）。</summary>
    public const double TalentIconRightPadding = 56;

    /// <summary>
    /// 卡片背景渐变：**上纯黑 → 下队伍主题色**（用户要求）。
    /// 返回已 Freeze 的画笔（相对坐标 0 → 1），两段都不透明，压在立绘下面是完整底。
    /// </summary>
    public static LinearGradientBrush CardGradientBrush(string? themeColor, PlayerCamp camp)
    {
        Color theme = OverlayColors.Parse(themeColor,
            camp == PlayerCamp.Sur ? OverlayColors.Survivor : OverlayColors.Hunter);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.34));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, theme.R, theme.G, theme.B), 1));
        brush.Freeze();
        return brush;
    }
}

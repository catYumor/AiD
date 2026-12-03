using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Core;

/// <summary>
/// 一张自定义 overlay 图片导入的结果（成功 = 相对路径；失败 = 可读原因，**不抛异常**）。
/// </summary>
public sealed record OverlayImageImportResult(bool Ok, string? RelativePath, string? Error)
{
    public static OverlayImageImportResult Success(string relativePath) => new(true, relativePath, null);

    public static OverlayImageImportResult Fail(string error) => new(false, null, error);
}

/// <summary>
/// overlay 自定义图片（背景 / 纯图片装饰层）的落盘、校验与解码。
///
/// <para><b>存储规则</b>（用户 2026-10-23 需求）：用户选中的图片**复制**到
/// <c>&lt;数据目录&gt;\overlay\images\&lt;kind&gt;-&lt;8位hash&gt;.&lt;ext&gt;</c>，
/// 工程里只存**相对数据目录的路径**（<c>overlay\images\…</c>）。这样"整个数据目录拷走"
/// 就带走了全部自定义素材，原图被移动 / 删除也不影响工程（与 pools.json 的 images\ 同一套思路）。</para>
///
/// <para><b>限制</b>：单文件 ≤ 32 MB；扩展名只接受 png / jpg / jpeg / jfif / webp / bmp；必须真的能被 WIC 解码
/// （解码失败给可读提示）。**任何失败都不改变调用方当前的背景** —— 调用方只在 <see cref="Ok"/> 时写模型。</para>
///
/// <para><b>线程</b>：<see cref="Import"/> 与 <see cref="Load"/> 都能在任意线程调用（解码出的
/// <see cref="BitmapImage"/> 已 Freeze）；渲染线程与 UI 线程共享同一份缓存。</para>
/// </summary>
public static class OverlayImages
{
    /// <summary>单张自定义图片的体积上限（1.0.75 起 32 MB：用户反馈 4 MB 的 jpg 传不上来）。</summary>
    public const long MaxBytes = 32L * 1024 * 1024;

    /// <summary>自定义装饰层的 kind 键（文件名前缀）。</summary>
    public const string CustomImageKindKey = "customImage";

    /// <summary>允许的扩展名（小写、带点）。</summary>
    public static IReadOnlyList<string> Extensions { get; } = new[] { ".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp" };

    /// <summary>相对路径的统一前缀（写进 project.json 时也用它，永远用反斜杠）。</summary>
    public const string RelativeFolder = @"overlay\images";

    /// <summary>解码后像素的缓存上限（2.1.7：48 MiB；自定义背景 / 装饰图通常只有几张，超了照样按 LRU 淘汰）。</summary>
    public const long DefaultBudgetBytes = 48L * 1024 * 1024;

    /// <summary>允许的解码宽度档位（0 = 原图）。按显示尺寸向上取档，避免生成只差几像素的副本。</summary>
    private static readonly int[] WidthBuckets = { 64, 128, 192, 256, 384, 512, 768, 1024, 1536, 2048 };

    private static readonly object Gate = new();
    private static readonly ByteBudgetCache<BitmapImage> Cache = new(DefaultBudgetBytes);
    private static readonly HashSet<string> FailedLogged = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>把当前缓存压缩到预算内（切流程 / 阶段变化后可以主动调一次）。</summary>
    public static int TrimToBudget() => Cache.TrimToBudget();

    /// <summary>自检用：把预算恢复默认值（避免影响后续用例）。</summary>
    internal static void ResetBudgetForProbe() => Cache.BudgetBytes = DefaultBudgetBytes;

    /// <summary>扩展名是否被允许（大小写不敏感；路径可以是完整的也可以是文件名）。</summary>
    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string extension = Path.GetExtension(path);
        return Extensions.Any(item => item.Equals(extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>扩展名的小写形式（不带点时补一个点；不在白名单里返回 null）。</summary>
    public static string? NormalizeExtension(string? path)
    {
        if (!IsSupportedExtension(path)) return null;
        return Path.GetExtension(path)!.ToLowerInvariant();
    }

    /// <summary>内容哈希的前 8 位（小写十六进制）。同一张图重复上传会落在同一个文件名上。</summary>
    public static string Hash8(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash)[..8].ToLowerInvariant();
    }

    /// <summary>
    /// 把 <paramref name="relativePath"/> 规范化成工程里的写法（<c>overlay\images\…</c>）。
    /// 绝对路径 / 空值 / 越出数据目录（<c>..</c>）返回 <c>null</c>，**不抛异常**。
    /// </summary>
    public static string? NormalizeRelative(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        string normalized = relativePath.Trim().Replace('/', '\\');
        if (Path.IsPathRooted(normalized)) return null;

        // 只允许落在 overlay\images 下（本轮所有自定义图片都在这里）。
        string[] parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        if (parts.Any(part => part == ".." || part == ".")) return null;
        return string.Join('\\', parts);
    }

    /// <summary>导入一张图片：校验 → 复制到数据目录 → 返回工程里要存的相对路径。</summary>
    public static OverlayImageImportResult Import(string sourcePath, string kindKey)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return OverlayImageImportResult.Fail("没有选择图片文件。");

        string extension = NormalizeExtension(sourcePath) ?? string.Empty;
        if (extension.Length == 0)
            return OverlayImageImportResult.Fail(
                $"不支持的图片格式「{Path.GetExtension(sourcePath)}」（只接受 png / jpg / jpeg / jfif / webp / bmp），未更改当前图片。");

        FileInfo info;
        try
        {
            info = new FileInfo(sourcePath);
            if (!info.Exists)
                return OverlayImageImportResult.Fail($"图片文件不存在：{sourcePath}");
        }
        catch (Exception ex)
        {
            return OverlayImageImportResult.Fail($"读取图片信息失败：{ex.Message}");
        }

        if (info.Length > MaxBytes)
        {
            return OverlayImageImportResult.Fail(
                $"图片超过 {MaxBytes / 1024.0 / 1024.0:0} MB（{info.Length / 1024.0 / 1024.0:0.0} MB），未更改当前图片。");
        }

        if (info.Length <= 0)
            return OverlayImageImportResult.Fail("图片是空文件（0 字节），未更改当前图片。");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(sourcePath);
        }
        catch (Exception ex)
        {
            return OverlayImageImportResult.Fail($"读取图片失败：{ex.Message}");
        }

        if (!TryDecode(bytes, out string? decodeError))
            return OverlayImageImportResult.Fail(decodeError + "，未更改当前图片。");

        string kind = SanitizeKindKey(kindKey);
        string hash = Hash8(bytes);
        string fileName = $"{kind}-{hash}{extension}";
        string directory;
        string destination;
        try
        {
            directory = AppPaths.EnsureOverlayImageDirectory();
            destination = Path.Combine(directory, fileName);
        }
        catch (Exception ex)
        {
            return OverlayImageImportResult.Fail(
                $"创建 overlay 图片目录失败（{AppPaths.OverlayImageDirectory}）：{ex.Message}");
        }

        // 1.0.75 起写盘分两步：正常写入失败时先换"临时文件 + 改名"，再换一个文件名重试。
        // 用户 2026-10-26 遇到过直接 WriteAllBytes 报 Access denied（目录 ACL 正常、无杀软策略），
        // 这类一次性拒绝通常重试/改名就能过去；两条路都失败时把 HRESULT 和目录一起报出来。
        if (TryPersist(destination, bytes, out string writeError))
            return OverlayImageImportResult.Success(RelativeFolder + "\\" + fileName);

        string alternateFileName = $"{kind}-{hash}-b{extension}";
        string alternateDestination = Path.Combine(directory, alternateFileName);
        if (TryPersist(alternateDestination, bytes, out _))
        {
            OverlayLog.WriteOnce("customimage:write-alternate:" + fileName,
                $"保存 overlay 图片时目标文件被拒（{destination}：{writeError}），已改用备用文件名 {alternateFileName}");
            return OverlayImageImportResult.Success(RelativeFolder + "\\" + alternateFileName);
        }

        OverlayLog.WriteOnce("customimage:write-failure:" + fileName,
            $"保存 overlay 图片失败：{destination}（{writeError}）");
        return OverlayImageImportResult.Fail($"保存图片失败：{writeError}（目录：{directory}）");
    }

    /// <summary>
    /// 按工程里的相对路径解码一张自定义图片；找不到 / 解码失败返回 <c>null</c>（每张只记一条日志）。
    /// 返回的 <see cref="BitmapImage"/> 已 Freeze，可跨线程复用。
    /// </summary>
    /// <param name="relativePath">工程里的相对路径（<c>overlay\images\…</c>）。</param>
    /// <param name="decodeWidth">最终显示宽度（0 = 原图）；2.1.7 起按它做 <c>DecodePixelWidth</c>，省内存。</param>
    public static BitmapImage? Load(string? relativePath, int decodeWidth = 0)
    {
        string? normalized = NormalizeRelative(relativePath);
        if (normalized == null) return null;

        string? fullPath = AppPaths.ResolveOverlayImage(normalized);
        if (fullPath == null)
        {
            LogFailure(normalized, "相对路径越出数据目录");
            return null;
        }

        int bucket = BucketWidth(decodeWidth);
        string key = fullPath + "|" + bucket.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Cache.TryGet(key, out BitmapImage? cached)) return cached;

        BitmapImage? image = TryLoadFile(fullPath, bucket, out string? error);
        Cache.Set(key, image, EstimateBytes(image));
        if (image == null) LogFailure(normalized, error ?? "未知原因");
        return image;
    }

    /// <summary>清空解码缓存（自检 / 换数据目录时用）。</summary>
    public static void ClearCache()
    {
        Cache.Clear();
        lock (Gate) FailedLogged.Clear();
    }

    /// <summary>
    /// **元素背景图**（1.0.69 P2）的容错加载：
    /// <list type="bullet">
    ///   <item><c>overlay\images\…</c> 相对路径 → 走 <see cref="Load"/>（跟随自检临时落点）；</item>
    ///   <item>其它相对路径 → 相对**数据目录**解析（见 <see cref="AppPaths.ResolveDataRelative"/>）；</item>
    ///   <item>绝对路径 → 容错直接解码（用户手改工程 / 工程从别处搬来）。</item>
    /// </list>
    /// 文件缺失 / 解码失败返回 <c>null</c>，**只跳过背景**（不写"缺图"、不影响元素内容），也不写失败日志。
    /// </summary>
    public static BitmapImage? LoadElementBackground(string? storedPath, int decodeWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return null;

        string trimmed = storedPath.Trim();
        if (Path.IsPathRooted(trimmed)) return LoadAbsoluteCached(trimmed, decodeWidth);

        string normalized = trimmed.Replace('/', '\\');
        if (normalized.StartsWith(RelativeFolder + "\\", StringComparison.OrdinalIgnoreCase))
            return Load(normalized, decodeWidth);

        string? fullPath = AppPaths.ResolveDataRelative(normalized);
        return fullPath == null ? null : LoadAbsoluteCached(fullPath, decodeWidth);
    }

    /// <summary>按绝对路径解码并进同一份缓存（元素背景图用；失败静默返回 null）。</summary>
    private static BitmapImage? LoadAbsoluteCached(string path, int decodeWidth)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }

        int bucket = BucketWidth(decodeWidth);
        string key = fullPath + "|" + bucket.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Cache.TryGet(key, out BitmapImage? cached)) return cached;

        BitmapImage? image = TryLoadFile(fullPath, bucket, out _);
        Cache.Set(key, image, EstimateBytes(image));
        return image;
    }

    /// <summary>解码一张图片的原始字节（只校验能不能解出来，不保留结果）。</summary>
    public static bool TryDecode(byte[] bytes, out string? error)
    {
        error = null;
        if (bytes.Length == 0)
        {
            error = "图片是空文件（0 字节）";
            return false;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                error = "图片没有可解码的帧";
                return false;
            }

            BitmapFrame frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
            {
                error = $"图片尺寸非法（{frame.PixelWidth}×{frame.PixelHeight}）";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = "图片无法解码（格式不支持或文件损坏：" + ex.GetType().Name + "）";
            return false;
        }
    }

    /// <summary>自定义图片当前占用的字节数（诊断 / 自检用；读不了返回 0）。</summary>
    public static long TotalBytesOnDisk()
    {
        try
        {
            string directory = AppPaths.OverlayImageDirectory;
            if (!Directory.Exists(directory)) return 0;
            return Directory.GetFiles(directory, "*.*", SearchOption.TopDirectoryOnly).Sum(path =>
            {
                try { return new FileInfo(path).Length; }
                catch { return 0L; }
            });
        }
        catch
        {
            return 0;
        }
    }

    private static int BucketWidth(int decodeWidth)
    {
        if (decodeWidth <= 0) return 0;
        foreach (int bucket in WidthBuckets)
        {
            if (decodeWidth <= bucket) return bucket;
        }

        return WidthBuckets[^1];
    }

    private static long EstimateBytes(BitmapImage? image)
    {
        if (image == null) return 0;

        try
        {
            return (long)image.PixelWidth * image.PixelHeight * 4;
        }
        catch
        {
            return 0;
        }
    }

    private static BitmapImage? TryLoadFile(string fullPath, int bucket, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(fullPath))
            {
                error = "文件不存在：" + fullPath;
                return null;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // 按显示尺寸解码时不要带 PreservePixelFormat：调色板图（Indexed8）和 DecodePixelWidth 冲突，
            // 交给 WIC 输出标准 BGRA / Pbgra32（透明通道照旧保留）。
            image.CreateOptions = bucket > 0
                ? BitmapCreateOptions.None
                : BitmapCreateOptions.PreservePixelFormat;
            if (bucket > 0) image.DecodePixelWidth = bucket;
            image.UriSource = new Uri(fullPath, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + "：" + ex.Message;
            return null;
        }
    }

    private static void LogFailure(string relativePath, string reason)
    {
        lock (Gate)
        {
            if (!FailedLogged.Add(relativePath)) return;
        }

        OverlayLog.WriteOnce("customimage:" + relativePath,
            $"overlay 自定义图片无法加载：{relativePath}（{reason}），该图层将显示占位提示");
    }

    /// <summary>
    /// 把图片字节写到 <paramref name="destination"/>（内容寻址：同名同大小视为已写好）。
    /// 直接写失败时改用「临时文件 + Move(overwrite)」，再失败才返回 false 并给出可读原因。
    /// </summary>
    private static bool TryPersist(string destination, byte[] bytes, out string error)
    {
        error = string.Empty;
        try
        {
            var existing = new FileInfo(destination);
            if (existing.Exists && existing.Length == bytes.Length) return true;

            string directory = Path.GetDirectoryName(destination) ?? AppPaths.OverlayImageDirectory;
            string temp = Path.Combine(directory, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, destination, overwrite: true);
                return true;
            }
            catch (Exception moveError) when (moveError is UnauthorizedAccessException or IOException)
            {
                TryDelete(temp);
                try
                {
                    // 兜底再直接写一次（也把更贴近用户操作的异常留作错误原因）。
                    File.WriteAllBytes(destination, bytes);
                    return true;
                }
                catch (Exception directError)
                {
                    error = DescribeWriteError(directError);
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            error = DescribeWriteError(ex);
            return false;
        }
    }

    private static string DescribeWriteError(Exception ex) =>
        $"{ex.Message}（{ex.GetType().Name}，HRESULT 0x{ex.HResult:X8}）";

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 临时文件删不掉不影响结果（内容寻址的文件名带随机后缀，不会和正式文件重名）。
        }
    }

    private static string SanitizeKindKey(string? kindKey)
    {
        if (string.IsNullOrWhiteSpace(kindKey)) return CustomImageKindKey;
        var builder = new System.Text.StringBuilder(kindKey.Length);
        foreach (char ch in kindKey)
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_') builder.Append(ch);
        }

        return builder.Length == 0 ? CustomImageKindKey : builder.ToString();
    }
}

using System;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Core;

/// <summary>
/// bpui 皮肤素材：**18 张 PNG 作为 EmbeddedResource 编进 exe**（见 AiD.csproj），
/// 运行时不依赖数据目录、不依赖发布目录里还有 Resources 文件夹。
///
/// <para>按文件名取图（<c>bp.png</c> / <c>scoreGlobal.png</c> / …）；第一次取时解码并
/// <see cref="Freezable.Freeze"/>，之后直接复用。缺失 / 解码失败返回 <c>null</c>，
/// 每张图只写一条 <c>artifacts\overlay.log</c>，**绝不抛异常**（overlay 不能挡住主程序）。</para>
/// </summary>
public static class OverlayAssets
{
    /// <summary>
    /// 当前实际嵌入的 overlay 素材（顺序固定，自检按它逐一检查）。
    /// 2026-12-03：移除旧项目继承且生产未使用的素材，以及已改为纯色底的
    /// scoreSur / scoreHun / 摸金得分背景。
    /// </summary>
    public static IReadOnlyList<string> FileNames { get; } = new[]
    {
        "bp.png",
        "mapBpV2.png",
        "CurrentBanLock.png",
        "GlobalBanLock.png",
        "pickingBorder.png",
        "surIcon_black.png",
        "hunIcon_black.png",
        "devicePhone.png",
        "devicePc.png",
        "devicePhone_black.png",
        "devicePc_black.png",
    };

    /// <summary>BitmapImage 形态的缓存预算（10 张剩余素材）。</summary>
    public const long DefaultImageBudgetBytes = 32L * 1024 * 1024;

    /// <summary>预乘 BGRA 字节缓存的预算（10 张剩余素材）。</summary>
    public const long DefaultBitmapBudgetBytes = 40L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly ByteBudgetCache<BitmapImage> Cache = new(DefaultImageBudgetBytes);
    private static readonly HashSet<string> MissingLogged = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ByteBudgetCache<OverlayBitmap> BitmapCache = new(DefaultBitmapBudgetBytes);
    private static readonly Assembly Assembly = typeof(OverlayAssets).Assembly;
    private static int _loadedCount;

    /// <summary>已经成功解码过的图片数量（诊断用）。</summary>
    public static int LoadedCount => Volatile.Read(ref _loadedCount);

    /// <summary>BitmapImage 缓存当前字节数（诊断 / 自检用）。</summary>
    internal static long CachedImageBytes => Cache.Bytes;

    /// <summary>BGRA 字节缓存当前字节数（诊断 / 自检用）。</summary>
    internal static long CachedBitmapBytes => BitmapCache.Bytes;

    internal static long ImageEvictions => Cache.Evictions;

    internal static long BitmapEvictions => BitmapCache.Evictions;

    /// <summary>自检用：临时改两张缓存的预算（传负数表示不改）。</summary>
    internal static void SetBudgetsForProbe(long imageBudgetBytes, long bitmapBudgetBytes)
    {
        if (imageBudgetBytes >= 0) Cache.BudgetBytes = imageBudgetBytes;
        if (bitmapBudgetBytes >= 0) BitmapCache.BudgetBytes = bitmapBudgetBytes;
    }

    /// <summary>自检用：预算恢复默认值。</summary>
    internal static void ResetBudgetsForProbe()
    {
        Cache.BudgetBytes = DefaultImageBudgetBytes;
        BitmapCache.BudgetBytes = DefaultBitmapBudgetBytes;
    }

    /// <summary>
    /// 按文件名取一张素材。找不到 / 解码失败返回 null，并且**这一张只记一次日志**。
    /// 返回的 <see cref="BitmapImage"/> 已 Freeze，可以给多个渲染线程 / UI 线程共享。
    /// </summary>
    public static BitmapImage? Get(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        if (Cache.TryGet(fileName, out BitmapImage? cached)) return cached;

        BitmapImage? image = TryLoad(fileName, out string? error);
        long bytes = image == null ? 0 : (long)image.PixelWidth * image.PixelHeight * 4;
        Cache.Set(fileName, image, bytes);
        if (image != null)
        {
            Interlocked.Increment(ref _loadedCount);
        }
        else
        {
            bool first;
            lock (Gate) first = MissingLogged.Add(fileName);
            if (first)
            {
                OverlayLog.WriteOnce("asset:" + fileName,
                    $"overlay 素材缺失 / 无法解码：{fileName}（{error ?? "嵌入资源里没有它"}）");
            }
        }

        return image;
    }

    private static BitmapSource? _lockMask;

    /// <summary>
    /// **黑色透明锁**（1.0.63，用户要求）：把 <c>CurrentBanLock.png</c>（黑底白锁）转成
    /// 「**透明底 + 纯黑锁**」——alpha 取原图亮度（Rec.601），RGB 恒为 0。
    /// 结果 Freeze 后缓存，多次使用不重复转换。
    /// </summary>
    public static BitmapSource? LockMask
    {
        get
        {
            lock (Gate)
            {
                if (_lockMask != null) return _lockMask;
                _lockMask = BuildLockMask();
                return _lockMask;
            }
        }
    }

    private static BitmapSource? BuildLockMask()
    {
        // 注意：素材是**索引色 PNG**（PreservePixelFormat 解码后 Format=Indexed8），
        // 直接 FormatConvertedBitmap 取不到像素（实测全 0）。这里复用 Bitmap() 的
        // 预乘 BGRA 转换结果（内部已处理调色板），再按亮度生成 alpha。
        OverlayBitmap? source = Bitmap("CurrentBanLock.png");
        if (source == null) return null;

        int width = source.Width;
        int height = source.Height;
        if (width <= 0 || height <= 0) return null;

        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int src = y * source.Stride + x * 4;
                int dst = (y * width + x) * 4;
                double luma = 0.299 * source.Pixels[src + 2] + 0.587 * source.Pixels[src + 1]
                              + 0.114 * source.Pixels[src];
                pixels[dst] = 0;      // B
                pixels[dst + 1] = 0;  // G
                pixels[dst + 2] = 0;  // R
                pixels[dst + 3] = (byte)Math.Clamp((int)Math.Round(luma), 0, 255);   // A
            }
        }

        var mask = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        mask.Freeze();
        return mask;
    }

    /// <summary>清空解码缓存（只给自检 / 诊断用；正常运行时素材不会变）。</summary>
    public static void ClearCache()
    {
        lock (Gate)
        {
            Cache.Clear();
            BitmapCache.Clear();
            MissingLogged.Clear();
            _lockMask = null;
            _loadedCount = 0;
        }
    }

    private static BitmapImage? TryLoad(string fileName, out string? error)
    {
        error = null;
        try
        {
            string? resourceName = Array.Find(Assembly.GetManifestResourceNames(),
                name => name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
            if (resourceName == null)
            {
                error = "嵌入资源名里没有 ." + fileName;
                return null;
            }

            using Stream? stream = Assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                error = "GetManifestResourceStream 返回 null（" + resourceName + "）";
                return null;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            image.StreamSource = stream;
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

    /// <summary>
    /// 把同一张嵌入素材解码成**预乘 alpha 的 BGRA 位图**（给合成器直接 blit，1.0.61 呼吸框用）。
    /// 每张素材只转换一次并缓存；返回的位图**只读共享**（合成线程只读 <see cref="OverlayBitmap.Pixels"/>）。
    /// 缺失 / 转换失败返回 null（每张只记一条日志），绝不抛给合成线程。
    /// </summary>
    public static OverlayBitmap? Bitmap(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        if (BitmapCache.TryGet(fileName, out OverlayBitmap? cached)) return cached;

        OverlayBitmap? result = null;
        try
        {
            if (Get(fileName) is { } image)
            {
                BitmapSource source = image.Format == PixelFormats.Pbgra32
                    ? image
                    : new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                int width = source.PixelWidth;
                int height = source.PixelHeight;
                int stride = width * 4;
                var pixels = new byte[stride * height];
                source.CopyPixels(pixels, stride, 0);
                result = new OverlayBitmap(width, height, pixels);
            }
        }
        catch (Exception ex)
        {
            OverlayLog.WriteOnce("bitmap:" + fileName,
                $"overlay 素材无法转成 BGRA 位图：{fileName}（{ex.GetType().Name}：{ex.Message}）");
        }

        BitmapCache.Set(fileName, result, result == null ? 0 : result.Pixels.Length);
        return result;
    }
    /// <summary>把嵌入资源名打印出来（诊断包里核对用）。</summary>
    public static IReadOnlyList<string> ResourceNames()
    {
        var names = Assembly.GetManifestResourceNames().Where(name =>
            name.Contains("Resources.overlay.bpui.", StringComparison.OrdinalIgnoreCase)).ToArray();
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        return names;
    }
}

/// <summary>
/// overlay 的日志（<c>artifacts\overlay.log</c>）。不用启动日志是因为字体 / 素材的降级
/// 发生在主窗口构造期；写失败不影响任何功能。
/// </summary>
public static class OverlayLog
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> OnceKeys = new(StringComparer.Ordinal);

    public static void WriteOnce(string key, string message)
    {
        lock (Gate)
        {
            if (!OnceKeys.Add(key)) return;
            try
            {
                string path = Path.Combine(AppPaths.ArtifactsDirectory, "overlay.log");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                    new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // 日志不是功能路径
            }
        }
    }
}
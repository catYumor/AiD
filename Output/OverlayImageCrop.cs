using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Output;

/// <summary>
/// 地图缩略图的**裁切计算**（1.0.75）。
///
/// <para>背景：地图池里的 PNG 四周带透明渐隐（暗角），而且**画面主体并不都在画布正中**
/// （有的偏左、有的偏右、有的偏下）。1.0.68 用的是「硬编码取中间 60%×70%」的裁法，
/// 于是像「红教堂」这种主体略偏右的图会被裁得偏，用户反馈「裁切不正」。</para>
///
/// <para>这里改成 **按 alpha 找出真正不透明的画面主体（bbox）**，再以 bbox 中心为准
/// 按卡片宽高比外扩/裁切：这样每张地图都是「画面主体居中填满卡片」，
/// 不会因为原图的透明边/偏心而裁歪。bbox 结果按 BitmapSource 缓存，渲染热路径不重复扫描。</para>
/// </summary>
internal static class OverlayImageCrop
{
    /// <summary>alpha 达到这个值才算「画面主体」（透明渐隐的边缘不算）。</summary>
    private const int OpaqueAlpha = 160;

    private static readonly Dictionary<BitmapSource, Int32Rect> BoundsCache =
        new(ReferenceEqualityComparer.Instance);
    private static readonly object CacheLock = new();

    /// <summary>整张图的不透明主体矩形（没有不透明像素时退回整图）。</summary>
    public static Int32Rect OpaqueBounds(BitmapSource bitmap)
    {
        lock (CacheLock)
        {
            if (BoundsCache.TryGetValue(bitmap, out Int32Rect cached)) return cached;
        }

        Int32Rect computed = ComputeOpaqueBounds(bitmap);
        lock (CacheLock)
        {
            BoundsCache[bitmap] = computed;
        }

        return computed;
    }

    /// <summary>
    /// 以不透明主体的中心为准，按 <paramref name="targetAspect"/>（宽÷高）算一个**能铺满卡片**的裁切矩形。
    /// 结果夹在图片范围内；夹边导致比例略偏时由调用方用 <see cref="Stretch.UniformToFill"/> 兜底。
    /// </summary>
    public static Int32Rect FitAspect(BitmapSource bitmap, double targetAspect)
    {
        Int32Rect bounds = OpaqueBounds(bitmap);
        int imageWidth = bitmap.PixelWidth;
        int imageHeight = bitmap.PixelHeight;
        if (bounds.Width <= 0 || bounds.Height <= 0) return new Int32Rect(0, 0, imageWidth, imageHeight);
        if (!double.IsFinite(targetAspect) || targetAspect <= 0) targetAspect = 1;

        double centerX = bounds.X + bounds.Width / 2.0;
        double centerY = bounds.Y + bounds.Height / 2.0;
        double width = bounds.Width;
        double height = bounds.Height;
        if (width / height < targetAspect) width = height * targetAspect;
        else height = width / targetAspect;

        // 夹进图片范围（先按图片宽夹，再按图片高夹）。
        if (width > imageWidth) { width = imageWidth; height = width / targetAspect; }
        if (height > imageHeight) { height = imageHeight; width = height * targetAspect; }

        int x = (int)Math.Round(centerX - width / 2);
        int y = (int)Math.Round(centerY - height / 2);
        int w = Math.Max(1, (int)Math.Round(width));
        int h = Math.Max(1, (int)Math.Round(height));
        x = Math.Clamp(x, 0, Math.Max(0, imageWidth - w));
        y = Math.Clamp(y, 0, Math.Max(0, imageHeight - h));
        return new Int32Rect(x, y, w, h);
    }

    /// <summary>裁出主体区（背景衬底用）：直接返回不透明 bbox，画的时候 UniformToFill 铺满卡片。</summary>
    public static Int32Rect SubjectRect(BitmapSource bitmap)
    {
        Int32Rect bounds = OpaqueBounds(bitmap);
        if (bounds.Width < 2 || bounds.Height < 2) return new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
        return bounds;
    }

    /// <summary>按裁切矩形做 <see cref="CroppedBitmap"/>；失败时退回原图。</summary>
    public static BitmapSource Crop(BitmapSource bitmap, Int32Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return bitmap;
        try
        {
            var cropped = new CroppedBitmap(bitmap, rect);
            cropped.Freeze();
            return cropped;
        }
        catch
        {
            return bitmap;
        }
    }

    private static Int32Rect ComputeOpaqueBounds(BitmapSource bitmap)
    {
        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        if (width <= 0 || height <= 0) return new Int32Rect(0, 0, 1, 1);

        BitmapSource source = bitmap;
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            source = converted;
        }

        int stride = width * 4;
        byte[] pixels;
        try
        {
            pixels = new byte[(long)stride * height > int.MaxValue ? 0 : stride * height];
            if (pixels.Length == 0) return new Int32Rect(0, 0, width, height);
            source.CopyPixels(pixels, stride, 0);
        }
        catch
        {
            return new Int32Rect(0, 0, width, height);
        }

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                if (pixels[row + x * 4 + 3] < OpaqueAlpha) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0 || maxY < 0) return new Int32Rect(0, 0, width, height);
        return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }
}

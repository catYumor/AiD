using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Core;

/// <summary>
/// **透明包围盒（alpha 包围盒）计算**（1.0.46）。
///
/// <para>wiki 抓下来的全身立绘是 810×1080 的透明底 PNG，但人物只占画面中间一部分
/// （左右各约 20–25% 的透明边）。如果直接按整张图裁「上 3/4」再 Uniform 塞进展示框，
/// 人物会显得很小 —— 所以先裁掉四周全透明的像素，再按内容做"上 3/4 + 居中"。</para>
///
/// <para>只读、无副作用；对全透明图返回整张图（调用方按整张处理，不会崩）。</para>
/// </summary>
public static class ImageAlphaBounds
{
    /// <summary>alpha 阈值（0–255）：低于它的像素视为透明边。</summary>
    public const int AlphaThreshold = 8;

    /// <summary>
    /// 2.1.8（用户第 8 条：立绘"宽度按整图比例，高度去透明"）：**保留源图整宽**，
    /// 只把上下透明边裁掉。返回的矩形 X=0、Width=源宽，Y/Height = 不透明内容的上下界。
    /// 全透明时退回整张图（不裁）。
    /// </summary>
    public static Int32Rect ContentRows(BitmapSource? source)
    {
        if (source == null) return default;
        Int32Rect bounds = Compute(source);
        int width = Math.Max(1, source.PixelWidth);
        int height = Math.Max(1, source.PixelHeight);
        if (bounds.Height <= 0 || bounds.Height >= height)
        {
            return new Int32Rect(0, 0, width, height);
        }
        return new Int32Rect(0, Math.Clamp(bounds.Y, 0, height - 1),
            width, Math.Clamp(bounds.Height, 1, height));
    }

    /// <summary>
    /// 计算不透明内容的包围盒（像素坐标）。全透明 / 无法读取像素时返回整张图。
    /// </summary>
    public static Int32Rect Compute(BitmapSource? source)
    {
        if (source == null) return default;
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width <= 0 || height <= 0) return default;

        try
        {
            BitmapSource bgra = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            var pixels = new byte[width * height * 4];
            bgra.CopyPixels(pixels, width * 4, 0);

            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    if (pixels[row + x * 4 + 3] < AlphaThreshold) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }

            if (maxX < minX || maxY < minY)
                return new Int32Rect(0, 0, width, height);   // 全透明

            return new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }
        catch
        {
            return new Int32Rect(0, 0, width, height);
        }
    }

    /// <summary>
    /// 在透明包围盒内取**上 3/4**（高 = <c>ceil(包围盒高 × 0.75)</c>），宽不变 ——
    /// 即角色立绘展示框使用的裁切区。包围盒全透明时退化为整张图的上 3/4。
    /// </summary>
    public static Int32Rect TopThreeQuartersOfContent(BitmapSource? source)
        => TopFractionOfContent(source, 0.75);

    /// <summary>
    /// 2.2.5（用户要求：女王蜂 / 牙医在 BP 主面板改裁"内容上 1/2"）：通用版本 ——
    /// 在透明包围盒内保留**上 <paramref name="fraction"/>**（高 = <c>ceil(包围盒高 × fraction)</c>），宽不变。
    /// </summary>
    public static Int32Rect TopFractionOfContent(BitmapSource? source, double fraction)
    {
        Int32Rect bounds = Compute(source);
        if (bounds.Width <= 0 || bounds.Height <= 0) return bounds;
        double clamped = double.IsFinite(fraction) ? Math.Clamp(fraction, 0.05, 1.0) : 0.75;
        int cropHeight = Math.Clamp(
            (int)Math.Ceiling(bounds.Height * clamped), 1, bounds.Height);
        return new Int32Rect(bounds.X, bounds.Y, bounds.Width, cropHeight);
    }
}

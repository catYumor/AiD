using System;

namespace EsportsDirector.Output;

/// <summary>
/// BGRA 帧缩放器（录制端在「录制分辨率 ≠ 合成画布」时使用）。
///
/// 只做**缩小**（1920×1080 → 1280×720）：按面积平均（box filter），每个目标像素取源图对应矩形内的
/// 所有像素求平均 —— 比最近邻干净（不会整片闪烁的锯齿），又不像双三次那样慢。
/// 目标尺寸固定后 x / y 的取样区间只算一次，所以本类是**实例**而不是静态方法：
/// 录制器在第一次拿到帧时建一次、之后每帧复用。
///
/// 线程约定：实例只在录制器的锁内使用（<see cref="Mp4RecorderSink"/> 的 Submit 已经串行化）。
/// </summary>
public sealed class BgraFrameScaler
{
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly int _destinationWidth;
    private readonly int _destinationHeight;
    private readonly int _destinationStride;
    private readonly int[] _x0;
    private readonly int[] _x1;
    private readonly int[] _y0;
    private readonly int[] _y1;
    private readonly float[] _weightX;
    private readonly float[] _weightY;

    public BgraFrameScaler(int sourceWidth, int sourceHeight, int destinationWidth, int destinationHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "源尺寸必须为正数");
        if (destinationWidth <= 0 || destinationHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(destinationWidth), "目标尺寸必须为正数");

        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
        _destinationWidth = destinationWidth;
        _destinationHeight = destinationHeight;
        _destinationStride = destinationWidth * 4;

        _x0 = new int[destinationWidth];
        _x1 = new int[destinationWidth];
        _weightX = new float[destinationWidth];
        for (int x = 0; x < destinationWidth; x++)
        {
            // 目标像素 x 覆盖的源区间 [x*sw/dw, (x+1)*sw/dw)；用整数边界，1.5× 缩小就是 1/2 像素交替。
            _x0[x] = x * sourceWidth / destinationWidth;
            _x1[x] = (x + 1) * sourceWidth / destinationWidth;
            if (_x1[x] <= _x0[x]) _x1[x] = _x0[x] + 1;
            if (_x1[x] > sourceWidth) _x1[x] = sourceWidth;
            _weightX[x] = 1f / (_x1[x] - _x0[x]);
        }

        _y0 = new int[destinationHeight];
        _y1 = new int[destinationHeight];
        _weightY = new float[destinationHeight];
        for (int y = 0; y < destinationHeight; y++)
        {
            _y0[y] = y * sourceHeight / destinationHeight;
            _y1[y] = (y + 1) * sourceHeight / destinationHeight;
            if (_y1[y] <= _y0[y]) _y1[y] = _y0[y] + 1;
            if (_y1[y] > sourceHeight) _y1[y] = sourceHeight;
            _weightY[y] = 1f / (_y1[y] - _y0[y]);
        }
    }

    public int DestinationStride => _destinationStride;

    public int DestinationWidth => _destinationWidth;

    public int DestinationHeight => _destinationHeight;

    /// <summary>
    /// 把 <paramref name="source"/>（BGRA，自上而下，行间距 <paramref name="sourceStride"/>）
    /// 缩放到 <paramref name="destination"/>。目标缓冲必须至少 <c>DestinationStride × DestinationHeight</c> 字节。
    /// </summary>
    public void Scale(byte[] source, int sourceStride, byte[] destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        int minimumSourceStride = _sourceWidth * 4;
        if (sourceStride < minimumSourceStride)
            throw new ArgumentException($"源行间距 {sourceStride} 小于 {_sourceWidth}×4", nameof(sourceStride));

        int required = _destinationStride * _destinationHeight;
        if (destination.Length < required)
            throw new ArgumentException($"目标缓冲 {destination.Length} 字节，至少需要 {required}", nameof(destination));

        for (int y = 0; y < _destinationHeight; y++)
        {
            int y0 = _y0[y];
            int y1 = _y1[y];
            float weightY = _weightY[y];
            int destinationRow = y * _destinationStride;

            for (int x = 0; x < _destinationWidth; x++)
            {
                int x0 = _x0[x];
                int x1 = _x1[x];
                float weight = _weightX[x] * weightY;

                int blue = 0, green = 0, red = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    int index = sy * sourceStride + x0 * 4;
                    for (int sx = x0; sx < x1; sx++)
                    {
                        blue += source[index];
                        green += source[index + 1];
                        red += source[index + 2];
                        index += 4;
                    }
                }

                int offset = destinationRow + x * 4;
                destination[offset] = (byte)(blue * weight);
                destination[offset + 1] = (byte)(green * weight);
                destination[offset + 2] = (byte)(red * weight);
                destination[offset + 3] = 255;   // 合成画布本来就是不透明黑，缩放后保持不透明
            }
        }
    }
}
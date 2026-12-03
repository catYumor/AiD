using System.Windows;

namespace EsportsDirector.Core;

/// <summary>
/// 场景合成器：把当前场景里的可见视频源 + overlay 图层按各自的**变换矩形**画进**一张** BGRA 画布。
///
/// 为什么需要它：在此之前"合成"是 WPF 视觉树干的（每个源一个 Image，靠 Canvas.Left/Top 摆放），
/// 手里根本不存在一帧成品 —— 而编码器/NDI/Spout/ffmpeg 要的正是"一帧"。
///
/// 语义（1.0.21 起完全按 OBS 的源变换来）：
///   * 画布固定 1920×1080；源在自己的 <see cref="SceneItem.Transform"/> 矩形里绘制
///     （X/Y = 左上角，W/H = 画布坐标下的尺寸，内部最近邻缩放到该尺寸）；
///   * **没有被任何源覆盖的地方 alpha = 0**（透明）。画布大于源时，周围是透明的，
///     不是被拉伸的源、也不再是"不透明黑"；
///   * 超出画布的矩形部分天然被裁掉 —— 合成缓冲只有 1920×1080，越界坐标不会被写入，
///     所以推流 / 录制只含画布内内容；
///   * 半开区间：矩形 <c>(X,Y,W,H)</c> 占 <c>[X, X+W) × [Y, Y+H)</c>，右下角像素不属于源。
///
/// 1.0.29 overlay 底座：视频源画完之后按 <see cref="OverlayDrawItem.ZIndex"/> 升序叠加
/// **已经渲染好的** overlay 位图（带预乘 alpha），按变换矩形摆放、画布外裁掉、alpha 混合。
/// 合成线程绝不重建 WPF 可视树；这里只做内存位图搬运（见 Output/OverlayRenderer）。
///
/// 实现是**纯软件最近邻 + 逐像素 alpha**，取舍：
///   * 好处：无依赖、可离线验证、能在任意线程跑（不需要 UI 线程 / D3D 设备）；
///   * 代价：1080p 全画布重绘大约十几毫秒 CPU（1:1 时有整行 memcpy 快路径会快得多），
///     画质是最近邻（缩小时会有锯齿）。
///
/// 线程约定：<see cref="Compose"/> 由输出的合成线程调用；传入的项数组必须是
/// **UI 线程预先做好的不可变快照**（不要传 ObservableCollection，见 DEVELOPMENT.md §6.15）。
/// 每项的 <see cref="SceneItem.Transform"/> 是引用类型，读取时拿到的是一份完整快照。
/// </summary>
public sealed class SceneCompositor
{
    public const int DefaultWidth = 1920;
    public const int DefaultHeight = 1080;

    private int[] _xLookup = new int[DefaultWidth];
    private int[] _overlayXLookup = new int[DefaultWidth];

    public SceneCompositor(int width = DefaultWidth, int height = DefaultHeight)
    {
        Width = Math.Max(2, width);
        Height = Math.Max(2, height);
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride => Width * 4;

    public int RequiredBytes => Stride * Height;

    /// <summary>
    /// 默认是否把 overlay 叠进画布（默认 true）。预览开关的“按 sink 覆盖”由 <see cref="OutputHub"/>
    /// 通过 <see cref="Compose(IReadOnlyList{SceneItem}?, IReadOnlyList{OverlayDrawItem}?, byte[], bool?)"/>
    /// 显式传入；这个属性只给直接使用合成器的调用方（自检 / 离线工具）用。
    /// </summary>
    public bool IncludeOverlay { get; set; } = true;

    /// <summary>最近一次合成真的画了几个 overlay 图层（诊断 / 自检用）。</summary>
    public int LastOverlayDrawn { get; private set; }

    /// <summary>
    /// 最近一次合成真的画了几个**呼吸叠加项**（1.0.61：当前待选高亮框，跟着所属图层之后画）。
    /// 0 = 这一帧没有任何待选高亮框（自检用它证明"画了/没画"）。
    /// </summary>
    public int LastPulseDrawn { get; private set; }

    /// <summary>合成一帧到 destination（BGRA、自上而下、stride = Width*4）；返回真正画进去的视频项数。</summary>
    public int Compose(IReadOnlyList<SceneItem>? items, byte[] destination)
        => Compose(items, null, destination);

    /// <summary>
    /// 合成一帧（视频源 + overlay）。<paramref name="includeOverlay"/> 为 null 时用
    /// <see cref="IncludeOverlay"/>；返回视频源画入的项数（overlay 数看 <see cref="LastOverlayDrawn"/>）。
    /// </summary>
    public int Compose(IReadOnlyList<SceneItem>? items, IReadOnlyList<OverlayDrawItem>? overlays,
        byte[] destination, bool? includeOverlay = null)
    {
        LastOverlayDrawn = 0;
        LastPulseDrawn = 0;
        int drawn = ComposeBase(items, destination);
        if (includeOverlay ?? IncludeOverlay)
            LastOverlayDrawn = ApplyOverlays(overlays, destination);
        return drawn;
    }

    /// <summary>只画视频源（清屏 + 按变换 blit），返回画入的视频项数。</summary>
    public int ComposeBase(IReadOnlyList<SceneItem>? items, byte[] destination)
    {
        if (destination.Length < RequiredBytes)
            throw new ArgumentException($"目标缓冲太小：需要 {RequiredBytes} 字节，实际 {destination.Length}", nameof(destination));

        Clear(destination);

        if (items == null || items.Count == 0) return 0;

        int drawn = 0;
        for (int i = 0; i < items.Count; i++)
        {
            SceneItem item = items[i];
            if (!item.Visible) continue;
            if (item.Source is not VideoSource video) continue;

            SourceTransform transform = item.Transform;

            // 在源锁内直接读它的最新帧，不额外复制
            if (video.WithLatestFrame(snapshot =>
                {
                    Blit(snapshot, transform, destination);
                    return true;
                }, false))
            {
                drawn++;
            }
        }

        return drawn;
    }

    /// <summary>
    /// 按 ZIndex 升序把 overlay 位图叠到**已有画布**上（alpha 混合；画布外裁掉）。
    /// 返回真的画进去的图层数。输入列表不可变；本方法只读。
    /// </summary>
    public int ApplyOverlays(IReadOnlyList<OverlayDrawItem>? overlays, byte[] destination)
    {
        if (destination.Length < RequiredBytes)
            throw new ArgumentException($"目标缓冲太小：需要 {RequiredBytes} 字节，实际 {destination.Length}", nameof(destination));
        if (overlays == null || overlays.Count == 0)
        {
            LastOverlayDrawn = 0;
            LastPulseDrawn = 0;
            return 0;
        }

        // 图层通常很少（8 个），复制一份再排序，避免依赖调用方顺序，也不改原列表。
        // 1.0.45 起就一直用**稳定**排序：同一 ZIndex 的多个 overlay 按调用方给的先后画
        //（例如先画新位图、再叠裁剪后的旧位图）；Array.Sort 不保证相等键的相对顺序。
        var ordered = new OverlayDrawItem[overlays.Count];
        for (int i = 0; i < overlays.Count; i++) ordered[i] = overlays[i];
        for (int i = 1; i < ordered.Length; i++)
        {
            OverlayDrawItem current = ordered[i];
            int j = i - 1;
            while (j >= 0 && ordered[j].ZIndex > current.ZIndex)
            {
                ordered[j + 1] = ordered[j];
                j--;
            }

            ordered[j + 1] = current;
        }

        int drawn = 0;
        int pulsesDrawn = 0;
        for (int i = 0; i < ordered.Length; i++)
        {
            if (!BlitOverlay(ordered[i], destination)) continue;
            drawn++;
            // 1.0.61：呼吸叠加项**紧跟它所属的图层**画（下一个更高 ZIndex 的层在之后才画），
            // 所以高亮框永远在该层之上、在更高层之下，位置 / 大小 / 颜色与原来完全一致，只多了一个 alpha。
            pulsesDrawn += BlitPulses(ordered[i], destination);
        }

        LastOverlayDrawn = drawn;
        LastPulseDrawn = pulsesDrawn;
        return drawn;
    }

    /// <summary>
    /// 把画布清成**透明**（alpha = 0）。这是"画布大于源时其余区域透明"的数据面：
    /// 预览里看到的是底层舞台（黑），H.264 / MP4 没有 alpha 通道，编码后按黑处理。
    /// </summary>
    public void Clear(byte[] destination)
    {
        if (destination.Length < RequiredBytes)
            throw new ArgumentException($"目标缓冲太小：需要 {RequiredBytes} 字节，实际 {destination.Length}", nameof(destination));

        Array.Clear(destination, 0, RequiredBytes);
    }

    private void Blit(VideoFrameSnapshot source, SourceTransform transform, byte[] destination)
    {
        if (source.Width <= 0 || source.Height <= 0) return;
        transform = transform.Normalized();
        if (transform.W < SourceTransform.MinimumSize || transform.H < SourceTransform.MinimumSize) return;

        // 目标像素**中心**落在 [X, X+W) 内才算被覆盖；这样整数矩形不会多画一列 / 一行，
        // 半开区间才对得上（(X+W, ·) 那一列必须保持 alpha=0）。
        int x0 = Math.Max(0, (int)Math.Ceiling(transform.X - 0.5));
        int y0 = Math.Max(0, (int)Math.Ceiling(transform.Y - 0.5));
        int x1 = Math.Min(Width, (int)Math.Ceiling(transform.X + transform.W - 0.5));
        int y1 = Math.Min(Height, (int)Math.Ceiling(transform.Y + transform.H - 0.5));
        if (x1 <= x0 || y1 <= y0) return;

        // 快路径：源 1:1 画（没有缩放）且左上角是整数 —— 整行 memcpy，再补 alpha=255。
        // 部分在画布外也能走：从 dstX0 / dstY0 对应的源偏移开始拷。
        if (transform.W == source.Width && transform.H == source.Height
            && transform.X == Math.Floor(transform.X) && transform.Y == Math.Floor(transform.Y))
        {
            int originX = (int)transform.X;
            int originY = (int)transform.Y;
            int rowBytes = (x1 - x0) * 4;
            for (int y = y0; y < y1; y++)
            {
                int sourceOffset = (y - originY) * source.Stride + (x0 - originX) * 4;
                int destinationOffset = y * Stride + x0 * 4;
                Buffer.BlockCopy(source.Buffer, sourceOffset, destination, destinationOffset, rowBytes);
                SetAlphaOpaque(destination, destinationOffset, rowBytes);
            }

            return;
        }

        // 通用路径：最近邻采样（每列预先算好源 x 偏移，避免逐像素除法）。
        // 缩放比按"矩形尺寸 / 源尺寸"算：矩形比源大 = 放大，小 = 缩小，语义与 OBS 的 scale 一致。
        int spanWidth = x1 - x0;
        if (_xLookup.Length < spanWidth) _xLookup = new int[spanWidth];
        double sourcePerCanvasX = source.Width / transform.W;
        for (int i = 0; i < spanWidth; i++)
        {
            int sx = (int)Math.Floor((x0 + i + 0.5 - transform.X) * sourcePerCanvasX);
            if (sx < 0) sx = 0;
            else if (sx >= source.Width) sx = source.Width - 1;
            _xLookup[i] = sx * 4;
        }

        double sourcePerCanvasY = source.Height / transform.H;
        for (int y = y0; y < y1; y++)
        {
            int sy = (int)Math.Floor((y + 0.5 - transform.Y) * sourcePerCanvasY);
            if (sy < 0) sy = 0;
            else if (sy >= source.Height) sy = source.Height - 1;

            int sourceRow = sy * source.Stride;
            int destinationRow = y * Stride + x0 * 4;
            for (int i = 0; i < spanWidth; i++)
            {
                int s = sourceRow + _xLookup[i];
                int d = destinationRow + i * 4;
                destination[d] = source.Buffer[s];
                destination[d + 1] = source.Buffer[s + 1];
                destination[d + 2] = source.Buffer[s + 2];
                destination[d + 3] = 0xFF;
            }
        }
    }

    /// <summary>
    /// **呼吸叠加项**（1.0.61）：在这一层自己的位图（以及逐槽交叉淡化的旧位图）之后、下一个更高
    /// ZIndex 图层之前，按**画布矩形**把缓存好的小位图叠上去（走现有最近邻缩放 + alpha 混合路径）。
    /// 合成 alpha = 层 alpha × 呼吸 alpha —— 层淡入淡出时高亮框一起淡，绝不会比它所属的层更亮。
    /// 返回真的画进去的叠加项数量。
    /// </summary>
    private int BlitPulses(OverlayDrawItem layer, byte[] destination)
    {
        if (!layer.HasPulses) return 0;

        double layerAlpha = Math.Clamp(layer.Alpha, 0.0, 1.0);
        if (layerAlpha <= 0) return 0;

        int drawn = 0;
        for (int i = 0; i < layer.Pulses.Count; i++)
        {
            OverlayPulseItem pulse = layer.Pulses[i];
            if (!pulse.IsVisible || !pulse.HasUsableRect) continue;

            var transform = new SourceTransform(pulse.Rect.X, pulse.Rect.Y, pulse.Rect.Width, pulse.Rect.Height);
            double alpha = layerAlpha * Math.Clamp(pulse.Alpha, 0.0, 1.0);
            if (BlitOverlayBitmap(pulse.Bitmap, transform, alpha, null, destination)) drawn++;
        }

        return drawn;
    }
    /// <summary>
    /// 一个 overlay 图层：预乘 alpha 的 BGRA 位图按变换矩形叠到画布（超出画布裁掉）。
    /// <para><see cref="OverlayDrawItem.Alpha"/> &lt; 1 时先把源整体缩放（**预乘 alpha 的四个通道一起缩**）
    /// 再混合 —— 这就是阶段淡入淡出；alpha = 0 的层这一帧直接跳过（不产生任何像素写入）。</para>
    ///
    /// <para><b>1.0.48 逐槽交叉淡化</b>：先整张画**新位图**（alpha = <see cref="OverlayDrawItem.Alpha"/>），
    /// 再把 <see cref="OverlayDrawItem.OldBitmap"/> **裁剪到 <see cref="OverlayDrawItem.ChangedRects"/>
    /// 的矩形列表**上、以 alpha = Alpha × OldAlpha 叠加。只有变化槽的矩形内会写旧位图，
    /// 其它区域全程保持新位图（未变化的格子不变暗、不闪烁）。</para>
    /// </summary>
    private bool BlitOverlay(OverlayDrawItem layer, byte[] destination)
    {
        OverlayBitmap bitmap = layer.Bitmap;
        SourceTransform transform = layer.Transform.Normalized();
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return false;

        bool drewNew = BlitOverlayBitmap(bitmap, transform, layer.Alpha, null, destination);

        if (drewNew && layer.HasOldOverlay && layer.OldBitmap is { } oldBitmap)
        {
            double oldAlpha = Math.Clamp(layer.Alpha, 0.0, 1.0) * Math.Clamp(layer.OldAlpha, 0.0, 1.0);
            BlitOverlayBitmap(oldBitmap, transform, oldAlpha, layer.ChangedRects, destination);
        }

        return drewNew;
    }

    /// <summary>
    /// 把一张位图按变换矩形叠进画布。<paramref name="clipRects"/> = null 时整张画；
    /// 非 null 时**只画这些画布坐标矩形内的像素**（逐像素裁剪，与整张画的采样规则完全一致）。
    /// 返回 true = 至少写了画布内的一块区域。
    /// </summary>
    private bool BlitOverlayBitmap(OverlayBitmap bitmap, SourceTransform transform, double alpha,
        IReadOnlyList<Rect>? clipRects, byte[] destination)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return false;

        int alphaScale = (int)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255);
        if (alphaScale <= 0) return false;
        EnsureScaledTables(alphaScale);

        int layerX0 = Math.Max(0, (int)Math.Ceiling(transform.X - 0.5));
        int layerY0 = Math.Max(0, (int)Math.Ceiling(transform.Y - 0.5));
        int layerX1 = Math.Min(Width, (int)Math.Ceiling(transform.X + transform.W - 0.5));
        int layerY1 = Math.Min(Height, (int)Math.Ceiling(transform.Y + transform.H - 0.5));
        if (layerX1 <= layerX0 || layerY1 <= layerY0) return false;

        bool oneToOne = transform.W == bitmap.Width && transform.H == bitmap.Height
                        && transform.X == Math.Floor(transform.X)
                        && transform.Y == Math.Floor(transform.Y);

        if (clipRects == null || clipRects.Count == 0)
        {
            BlitOverlayRegion(bitmap, transform, alphaScale, oneToOne,
                layerX0, layerY0, layerX1, layerY1, destination);
            return true;
        }

        bool any = false;
        for (int i = 0; i < clipRects.Count; i++)
        {
            Rect clip = clipRects[i];
            if (!double.IsFinite(clip.X) || !double.IsFinite(clip.Y)
                || !double.IsFinite(clip.Width) || !double.IsFinite(clip.Height)) continue;

            int x0 = Math.Max(layerX0, (int)Math.Ceiling(clip.X - 0.5));
            int y0 = Math.Max(layerY0, (int)Math.Ceiling(clip.Y - 0.5));
            int x1 = Math.Min(layerX1, (int)Math.Ceiling(clip.X + clip.Width - 0.5));
            int y1 = Math.Min(layerY1, (int)Math.Ceiling(clip.Y + clip.Height - 0.5));
            if (x1 <= x0 || y1 <= y0) continue;

            BlitOverlayRegion(bitmap, transform, alphaScale, oneToOne, x0, y0, x1, y1, destination);
            any = true;
        }

        return any;
    }

    /// <summary>
    /// 画一块已经裁好的目标区域（<paramref name="x0"/>/<paramref name="y0"/>/<paramref name="x1"/>/<paramref name="y1"/>
    /// 是画布像素的半开区间）。1:1 且整行不透明时走整行 memcpy，否则逐像素混合。
    /// </summary>
    private void BlitOverlayRegion(OverlayBitmap bitmap, SourceTransform transform, int alphaScale,
        bool oneToOne, int x0, int y0, int x1, int y1, byte[] destination)
    {
        if (oneToOne)
        {
            int originX = (int)transform.X;
            int originY = (int)transform.Y;
            int rowBytes = (x1 - x0) * 4;
            for (int y = y0; y < y1; y++)
            {
                int sy = y - originY;
                int sourceOffset = sy * bitmap.Stride + (x0 - originX) * 4;
                int destinationOffset = y * Stride + x0 * 4;

                if (alphaScale == 255 && bitmap.IsRowOpaque(sy))
                {
                    // 整行不透明且不透明叠加：直接覆盖（连 alpha=255 一起拷），比逐像素混合快一个数量级。
                    Buffer.BlockCopy(bitmap.Pixels, sourceOffset, destination, destinationOffset, rowBytes);
                    continue;
                }

                if (alphaScale == 255)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        int s = sourceOffset + (x - x0) * 4;
                        int d = destinationOffset + (x - x0) * 4;
                        BlendPixel(bitmap.Pixels, s, destination, d);
                    }
                }
                else
                {
                    for (int x = x0; x < x1; x++)
                    {
                        int s = sourceOffset + (x - x0) * 4;
                        int d = destinationOffset + (x - x0) * 4;
                        BlendPixelScaled(bitmap.Pixels, s, destination, d, alphaScale);
                    }
                }
            }

            return;
        }

        int spanWidth = x1 - x0;
        if (_overlayXLookup.Length < spanWidth) _overlayXLookup = new int[spanWidth];
        double sourcePerCanvasX = bitmap.Width / transform.W;
        for (int i = 0; i < spanWidth; i++)
        {
            int sx = (int)Math.Floor((x0 + i + 0.5 - transform.X) * sourcePerCanvasX);
            if (sx < 0) sx = 0;
            else if (sx >= bitmap.Width) sx = bitmap.Width - 1;
            _overlayXLookup[i] = sx * 4;
        }

        double sourcePerCanvasY = bitmap.Height / transform.H;
        for (int y = y0; y < y1; y++)
        {
            int sy = (int)Math.Floor((y + 0.5 - transform.Y) * sourcePerCanvasY);
            if (sy < 0) sy = 0;
            else if (sy >= bitmap.Height) sy = bitmap.Height - 1;

            int sourceRow = sy * bitmap.Stride;
            int destinationRow = y * Stride + x0 * 4;
            for (int i = 0; i < spanWidth; i++)
            {
                int s = sourceRow + _overlayXLookup[i];
                int d = destinationRow + i * 4;
                if (alphaScale == 255) BlendPixel(bitmap.Pixels, s, destination, d);
                else BlendPixelScaled(bitmap.Pixels, s, destination, d, alphaScale);
            }
        }
    }

    // ---- 混合用的查表（第 4 轮性能优化）----
    // 半透明 overlay 是每帧最费的一条路：原来每个像素 4 次 `/ 255`（JIT 会展开成乘+移位），
    // 6 层 1920×1080 半透明叠加在忙的机器上会顶到 / 超过 16.6ms 帧预算。
    // 这里把 `(dst × (255−alpha) + 127) / 255` 预先算成 256×256 的表（64 KB，L2 常驻），
    // 每像素只剩查表 + 加法；**结果与逐像素算式逐字节一致**（自检里有半透明像素断言兜着）。
    private static readonly byte[] InverseBlend = BuildInverseBlendTable();

    private readonly byte[] _scaledColor = new byte[256];
    private readonly byte[] _scaledAlpha = new byte[256];
    private int _scaledFor = -1;

    private static byte[] BuildInverseBlendTable()
    {
        var table = new byte[256 * 256];
        for (int alpha = 0; alpha < 256; alpha++)
        {
            int inverse = 255 - alpha;
            int row = alpha << 8;
            for (int value = 0; value < 256; value++)
                table[row + value] = (byte)((value * inverse + 127) / 255);
        }

        return table;
    }

    /// <summary>按 <paramref name="scale"/> 预计算"源值 × scale / 255"（淡入淡出的 alpha / 颜色通道共用）。</summary>
    private void EnsureScaledTables(int scale)
    {
        if (_scaledFor == scale) return;
        for (int value = 0; value < 256; value++)
        {
            _scaledColor[value] = (byte)((value * scale + 127) / 255);
            _scaledAlpha[value] = (byte)((value * scale + 127) / 255);
        }

        _scaledFor = scale;
    }

    /// <summary>预乘 alpha 的 source-over：dst = src + dst × (1 − src.a)。</summary>
    private void BlendPixel(byte[] source, int s, byte[] destination, int d)
    {
        int alpha = source[s + 3];
        if (alpha == 0) return;
        if (alpha == 0xFF)
        {
            destination[d] = source[s];
            destination[d + 1] = source[s + 1];
            destination[d + 2] = source[s + 2];
            destination[d + 3] = 0xFF;
            return;
        }

        int row = alpha << 8;
        int blue = source[s] + InverseBlend[row + destination[d]];
        int green = source[s + 1] + InverseBlend[row + destination[d + 1]];
        int red = source[s + 2] + InverseBlend[row + destination[d + 2]];
        int outAlpha = alpha + InverseBlend[row + destination[d + 3]];
        destination[d] = (byte)(blue > 255 ? 255 : blue);
        destination[d + 1] = (byte)(green > 255 ? 255 : green);
        destination[d + 2] = (byte)(red > 255 ? 255 : red);
        destination[d + 3] = (byte)(outAlpha > 255 ? 255 : outAlpha);
    }

    /// <summary>
    /// 先把源缩放 <paramref name="scale"/>/255 再按预乘 alpha 混合（淡入淡出）。
    /// **预乘 alpha 的位图四个通道都要一起缩**：颜色已经是预乘过的，只缩 alpha 会让颜色偏亮。
    /// </summary>
    private void BlendPixelScaled(byte[] source, int s, byte[] destination, int d, int scale)
    {
        int alpha = source[s + 3];
        if (alpha == 0) return;

        alpha = _scaledAlpha[alpha];
        if (alpha == 0) return;

        int blue = _scaledColor[source[s]];
        int green = _scaledColor[source[s + 1]];
        int red = _scaledColor[source[s + 2]];

        if (alpha >= 0xFF)
        {
            destination[d] = (byte)blue;
            destination[d + 1] = (byte)green;
            destination[d + 2] = (byte)red;
            destination[d + 3] = 0xFF;
            return;
        }

        int row = alpha << 8;
        blue += InverseBlend[row + destination[d]];
        green += InverseBlend[row + destination[d + 1]];
        red += InverseBlend[row + destination[d + 2]];
        int outAlpha = alpha + InverseBlend[row + destination[d + 3]];
        destination[d] = (byte)(blue > 255 ? 255 : blue);
        destination[d + 1] = (byte)(green > 255 ? 255 : green);
        destination[d + 2] = (byte)(red > 255 ? 255 : red);
        destination[d + 3] = (byte)(outAlpha > 255 ? 255 : outAlpha);
    }

    private static void SetAlphaOpaque(byte[] buffer, int offset, int byteCount)
    {
        for (int i = 3; i < byteCount; i += 4) buffer[offset + i] = 0xFF;
    }
}
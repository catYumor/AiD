namespace EsportsDirector.Core;

/// <summary>
/// 源在画布上的**变换矩形**（OBS 的 obs_transform：pos + scale，这里直接存画布坐标下的
/// X / Y / W / H，语义更贴近"场景项的位置与大小"）。
///
/// 约定（与 OBS 一致，也是自检断言的基准）：
///   * 坐标系是画布坐标（1920×1080），不是预览像素；预览只是画布的等比显示。
///   * 矩形是**半开区间** <c>[X, X+W) × [Y, Y+H)</c>：右下角那个像素不属于源。
///   * W / H 至少为 1（源可以被拖得很小，但不能变成 0 或负数）。
///   * X / Y **允许为负**：源超出画布的部分在合成时被裁掉（推流 / 录制只含画布内内容）。
///   * <see cref="LockAspect"/> 为 true 时，缩放永远保持宽高比（界面上的 Shift 是临时覆盖）。
///
/// 为什么是 record class 而不是 struct：合成线程会读 <see cref="SceneItem.Transform"/>，
/// 而 UI 线程在拖动时会整体写一次。引用赋值是原子的，读到的永远是**一个完整快照**；
/// 4 个 double 的 struct 逐字段拷贝在跨线程时理论上可能读到一个"半新半旧"的矩形。
///
/// 所有几何计算都集中在 <see cref="SourceTransformEditor"/> 的纯函数里（可离线断言）。
/// </summary>
public sealed record SourceTransform(double X, double Y, double W, double H, bool LockAspect = false)
{
    /// <summary>画布默认宽度（与 <see cref="DirectorScene.CanvasWidth"/> 相同；这里保留一份常量供纯函数使用）。</summary>
    public const double DefaultCanvasWidth = 1920;

    /// <summary>画布默认高度。</summary>
    public const double DefaultCanvasHeight = 1080;

    /// <summary>源的最小边长（画布坐标）。</summary>
    public const double MinimumSize = 1.0;

    /// <summary>铺满整张画布的变换（"拉伸到屏幕"）。</summary>
    public static SourceTransform FullCanvas { get; } =
        new(0, 0, DefaultCanvasWidth, DefaultCanvasHeight);

    /// <summary>右 / 下边界（不含），便于断言与命中测试。</summary>
    public double Right => X + W;

    public double Bottom => Y + H;

    /// <summary>四个边界都是有限数、且 W/H 不小于 1。</summary>
    public bool IsUsable
        => IsFinite(X) && IsFinite(Y) && IsFinite(W) && IsFinite(H) && W >= MinimumSize && H >= MinimumSize;

    /// <summary>
    /// 默认变换 = **原始尺寸、左上角对齐 (0,0)**（1.0.22 用户要求：不再默认居中；
    /// 1920×1080 画布上 640×360 的源从 (0,0) 开始，而不是落在 (640,360)）。
    /// 取不到原始尺寸时退回铺满画布。
    /// </summary>
    public static SourceTransform ForNative(int nativeWidth, int nativeHeight,
        double canvasWidth = DefaultCanvasWidth, double canvasHeight = DefaultCanvasHeight)
    {
        if (nativeWidth <= 0 || nativeHeight <= 0)
            return new SourceTransform(0, 0, canvasWidth, canvasHeight);

        double width = Math.Min(nativeWidth, canvasWidth * 1000);   // 只防溢出，不改变语义
        double height = Math.Min(nativeHeight, canvasHeight * 1000);
        return new SourceTransform(0, 0, width, height);
    }

    /// <summary>
    /// 从工程文件读回：**四个字段都齐全且可用**才采用，否则用"原始尺寸 + 左上角 (0,0)"，
    /// 旧工程（只有 x / y / scaleX / scaleY）与缺字段工程都不会崩。
    /// </summary>
    public static SourceTransform FromPersisted(double? x, double? y, double? w, double? h, bool lockAspect,
        int nativeWidth, int nativeHeight,
        double canvasWidth = DefaultCanvasWidth, double canvasHeight = DefaultCanvasHeight)
    {
        if (x.HasValue && y.HasValue && w.HasValue && h.HasValue)
        {
            var candidate = new SourceTransform(x.Value, y.Value, w.Value, h.Value, lockAspect);
            return candidate.IsUsable ? candidate : ForNative(nativeWidth, nativeHeight, canvasWidth, canvasHeight);
        }

        return ForNative(nativeWidth, nativeHeight, canvasWidth, canvasHeight);
    }

    /// <summary>把矩形夹成合法值（W/H ≥ 1；NaN / ∞ 收敛）。坐标允许为负。</summary>
    public SourceTransform Normalized()
    {
        if (IsUsable) return this;

        double x = IsFinite(X) ? X : 0;
        double y = IsFinite(Y) ? Y : 0;
        double w = IsFinite(W) ? Math.Max(W, MinimumSize) : MinimumSize;
        double h = IsFinite(H) ? Math.Max(H, MinimumSize) : MinimumSize;
        return new SourceTransform(x, y, w, h, LockAspect);
    }

    public override string ToString()
        => $"({X:0.##},{Y:0.##}) {W:0.##}×{H:0.##}" + (LockAspect ? " 锁定比例" : string.Empty);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}

/// <summary>画布坐标系里的一个点（鼠标命中测试 / 拖动量的单位）。</summary>
public readonly record struct CanvasPoint(double X, double Y);

/// <summary>选择框上的手柄。对应 OBS 的 8 个缩放手柄 + "点中画面本体"（移动）。</summary>
public enum TransformHandle
{
    /// <summary>没点中（空白处 → 取消选中）。</summary>
    None = 0,

    /// <summary>点在矩形内部 → 拖动移动。</summary>
    Body,

    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
}

/// <summary>
/// 预览里的变换编辑逻辑。**全部是纯函数**（不碰 WPF、不碰鼠标、不碰场景），
/// 所以自检可以直接用数字断言命中 / 拖动 / 缩放 / 夹取，不需要真的点鼠标。
///
/// 坐标换算的前提：预览是画布的**等比显示**，鼠标事件的像素坐标要先除以
/// <c>预览像素宽 / 1920</c> 才是画布坐标；手柄在屏幕上看起来是固定大小（约 10px），
/// 换算到画布坐标要反过来除以同一个比例。
/// </summary>
public static class SourceTransformEditor
{
    /// <summary>手柄在屏幕上看到的半边长（像素）。预览里画 10px 见方的手柄就用它。</summary>
    public const double HandlePixels = 5.0;

    /// <summary>
    /// **边缘 / 中线磁吸阈值**（画布坐标，默认 16）：拖动源或拖手柄缩放时，离画布边缘或中线
    /// 小于等于它就自动对齐。主窗口的预览拖动里按住 Alt 可以临时关掉（Alt 是"精细调整"）。
    /// </summary>
    public const double SnapThreshold = 16.0;

    /// <summary>预览像素 → 画布坐标（<paramref name="previewScale"/> = 预览宽 / 画布宽）。</summary>
    public static CanvasPoint ToCanvas(double previewX, double previewY, double previewScale)
        => previewScale > 0
            ? new CanvasPoint(previewX / previewScale, previewY / previewScale)
            : new CanvasPoint(previewX, previewY);

    /// <summary>画布坐标 → 预览像素（自检里验证双向换算）。</summary>
    public static CanvasPoint ToPreview(double canvasX, double canvasY, double previewScale)
        => new(canvasX * previewScale, canvasY * previewScale);

    /// <summary>屏幕上的手柄半径（像素）换算成画布坐标里的半径。</summary>
    public static double HandleRadius(double previewScale)
        => previewScale > 0 ? HandlePixels / previewScale : HandlePixels;

    /// <summary>
    /// 命中测试：先看 8 个手柄（角优先于边），再看矩形本体，最后是空白。
    /// <paramref name="handleRadius"/> 是**画布坐标**里的手柄半边长（见 <see cref="HandleRadius"/>）。
    /// </summary>
    public static TransformHandle HitTest(SourceTransform rect, double canvasX, double canvasY, double handleRadius)
    {
        rect = rect.Normalized();
        double radius = Math.Max(0, handleRadius);

        foreach (var (handle, cx, cy) in Handles(rect))
        {
            if (Math.Abs(canvasX - cx) <= radius && Math.Abs(canvasY - cy) <= radius) return handle;
        }

        return canvasX >= rect.X && canvasX <= rect.Right && canvasY >= rect.Y && canvasY <= rect.Bottom
            ? TransformHandle.Body
            : TransformHandle.None;
    }

    /// <summary>
    /// 拖动画面本体：整体平移（X / Y 允许变成负数 = 超出画布、被裁掉）。
    /// <paramref name="snap"/> = true 时按 <see cref="SnapThreshold"/> 吸附画布边缘 / 中线（Alt 可临时关掉）。
    /// </summary>
    public static SourceTransform Move(SourceTransform rect, double deltaX, double deltaY,
        bool snap = false, double canvasWidth = SourceTransform.DefaultCanvasWidth,
        double canvasHeight = SourceTransform.DefaultCanvasHeight, double threshold = SnapThreshold)
    {
        SourceTransform normalized = rect.Normalized();
        var moved = normalized with { X = normalized.X + deltaX, Y = normalized.Y + deltaY };
        return snap ? SnapToCanvas(moved, canvasWidth, canvasHeight, threshold) : moved;
    }

    /// <summary>
    /// 把矩形吸附到画布：**左/上边、右/下边、水平/垂直中线**里最近的候选（阈值内）。
    /// 只改位置、不改尺寸；阈值是画布坐标（默认 16），见 <see cref="SnapThreshold"/>。
    /// </summary>
    public static SourceTransform SnapToCanvas(SourceTransform rect,
        double canvasWidth = SourceTransform.DefaultCanvasWidth,
        double canvasHeight = SourceTransform.DefaultCanvasHeight, double threshold = SnapThreshold)
    {
        SourceTransform normalized = rect.Normalized();
        if (threshold <= 0 || canvasWidth <= 0 || canvasHeight <= 0) return normalized;

        return normalized with
        {
            X = SnapAxis(normalized.X, normalized.W, canvasWidth, threshold),
            Y = SnapAxis(normalized.Y, normalized.H, canvasHeight, threshold),
        };
    }

    /// <summary>一根轴上找最近的吸附位置：0 / 居中 / 右（下）边 / 左（上）边贴中线 / 右（下）边贴中线。</summary>
    private static double SnapAxis(double position, double size, double canvasSize, double threshold)
    {
        Span<double> candidates = stackalloc double[5]
        {
            0,
            (canvasSize - size) / 2,
            canvasSize - size,
            canvasSize / 2,
            canvasSize / 2 - size,
        };

        double best = position;
        double bestDistance = threshold + 1;
        foreach (double candidate in candidates)
        {
            double distance = Math.Abs(position - candidate);
            if (distance > threshold || distance >= bestDistance) continue;
            best = candidate;
            bestDistance = distance;
        }

        return best;
    }

    /// <summary>
    /// 缩放的磁吸：只把**正在拖的那条边**贴到画布边缘 / 中线（对边保持不动），
    /// 所以不会把源整体挪走；保持比例的缩放直接跳过（见 <see cref="Resize"/>）。
    /// </summary>
    private static SourceTransform SnapResize(SourceTransform rect, TransformHandle handle,
        double canvasWidth, double canvasHeight, double threshold)
    {
        if (threshold <= 0) return rect;

        double left = rect.X;
        double top = rect.Y;
        double right = rect.Right;
        double bottom = rect.Bottom;

        if (handle is TransformHandle.TopLeft or TransformHandle.Left or TransformHandle.BottomLeft)
            left = SnapEdge(left, 0, canvasWidth / 2, threshold);
        if (handle is TransformHandle.TopRight or TransformHandle.Right or TransformHandle.BottomRight)
            right = SnapEdge(right, canvasWidth, canvasWidth / 2, threshold);
        if (handle is TransformHandle.TopLeft or TransformHandle.Top or TransformHandle.TopRight)
            top = SnapEdge(top, 0, canvasHeight / 2, threshold);
        if (handle is TransformHandle.BottomLeft or TransformHandle.Bottom or TransformHandle.BottomRight)
            bottom = SnapEdge(bottom, canvasHeight, canvasHeight / 2, threshold);

        double width = Math.Max(SourceTransform.MinimumSize, right - left);
        double height = Math.Max(SourceTransform.MinimumSize, bottom - top);
        return new SourceTransform(left, top, width, height, rect.LockAspect);
    }

    /// <summary>一条边贴到边缘 / 中线里最近的那个候选（阈值内）。</summary>
    private static double SnapEdge(double value, double edge, double middle, double threshold)
    {
        double best = value;
        double bestDistance = threshold + 1;

        foreach (double candidate in new[] { edge, middle })
        {
            double distance = Math.Abs(value - candidate);
            if (distance > threshold || distance >= bestDistance) continue;
            best = candidate;
            bestDistance = distance;
        }

        return best;
    }

    /// <summary>
    /// 拖手柄缩放。<paramref name="deltaX"/> / <paramref name="deltaY"/> 是**相对按下时**的累计位移
    /// （不是逐帧增量），所以结果不会累积漂移。对角手柄固定对角，单边手柄固定对边。
    ///
    /// <paramref name="keepAspect"/>（Shift）= 保持宽高比：
    ///   * 角手柄：按位移较大的那一轴求比例，另一轴跟着走；
    ///   * 边手柄：另一轴以中线为锚点同步缩放。
    /// 结果统一夹到 W / H ≥ 1；X / Y 不夹（负值是合法的裁切）。
    /// </summary>
    public static SourceTransform Resize(SourceTransform rect, TransformHandle handle,
        double deltaX, double deltaY, bool keepAspect, bool snap = false,
        double canvasWidth = SourceTransform.DefaultCanvasWidth,
        double canvasHeight = SourceTransform.DefaultCanvasHeight, double threshold = SnapThreshold)
    {
        rect = rect.Normalized();
        bool left = handle is TransformHandle.TopLeft or TransformHandle.Left or TransformHandle.BottomLeft;
        bool right = handle is TransformHandle.TopRight or TransformHandle.Right or TransformHandle.BottomRight;
        bool top = handle is TransformHandle.TopLeft or TransformHandle.Top or TransformHandle.TopRight;
        bool bottom = handle is TransformHandle.BottomLeft or TransformHandle.Bottom or TransformHandle.BottomRight;
        bool horizontal = left || right;
        bool vertical = top || bottom;
        if (!horizontal && !vertical) return rect;

        double newWidth = rect.W + (right ? deltaX : left ? -deltaX : 0);
        double newHeight = rect.H + (bottom ? deltaY : top ? -deltaY : 0);

        bool aspect = keepAspect || rect.LockAspect;
        if (aspect)
        {
            double scale;
            if (horizontal && vertical)
            {
                // |dx|/W 与 |dy|/H 哪个更大就用哪个（乘开避免除法）
                bool useWidth = Math.Abs(deltaX) * rect.H >= Math.Abs(deltaY) * rect.W;
                scale = useWidth ? newWidth / rect.W : newHeight / rect.H;
            }
            else if (horizontal)
            {
                scale = newWidth / rect.W;
            }
            else
            {
                scale = newHeight / rect.H;
            }

            scale = Math.Max(scale, SourceTransform.MinimumSize / Math.Max(rect.W, rect.H));
            newWidth = rect.W * scale;
            newHeight = rect.H * scale;
        }

        newWidth = Math.Max(SourceTransform.MinimumSize, newWidth);
        newHeight = Math.Max(SourceTransform.MinimumSize, newHeight);

        double x = rect.X;
        double y = rect.Y;
        if (left) x = rect.Right - newWidth;
        else if (!right && aspect) x = rect.X + (rect.W - newWidth) / 2;

        if (top) y = rect.Bottom - newHeight;
        else if (!bottom && aspect) y = rect.Y + (rect.H - newHeight) / 2;

        var result = new SourceTransform(x, y, newWidth, newHeight, rect.LockAspect);

        // 缩放的磁吸只在**不保持比例**时做：保持比例时强行贴边会把另一轴的比例弄坏。
        return snap && !aspect ? SnapResize(result, handle, canvasWidth, canvasHeight, threshold) : result;
    }

    /// <summary>8 个手柄的中心点（画布坐标）。顺序即命中优先级：四角 → 四边。</summary>
    public static IReadOnlyList<(TransformHandle Handle, double X, double Y)> Handles(SourceTransform rect)
    {
        rect = rect.Normalized();
        double midX = rect.X + rect.W / 2;
        double midY = rect.Y + rect.H / 2;
        return new[]
        {
            (TransformHandle.TopLeft, rect.X, rect.Y),
            (TransformHandle.TopRight, rect.Right, rect.Y),
            (TransformHandle.BottomRight, rect.Right, rect.Bottom),
            (TransformHandle.BottomLeft, rect.X, rect.Bottom),
            (TransformHandle.Top, midX, rect.Y),
            (TransformHandle.Right, rect.Right, midY),
            (TransformHandle.Bottom, midX, rect.Bottom),
            (TransformHandle.Left, rect.X, midY),
        };
    }
}
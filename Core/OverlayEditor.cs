namespace EsportsDirector.Core;

/// <summary>图层在"编辑面板"上的层级调整动作（上移 / 下移 / 置顶 / 置底）。</summary>
public enum OverlayZMove
{
    Up,
    Down,
    Top,
    Bottom,
}

/// <summary>一次命中测试的结果：命中的图层 + 手柄（<see cref="TransformHandle.Body"/> = 画面本体）。</summary>
public readonly record struct OverlayHit(OverlayLayer Layer, TransformHandle Handle);

/// <summary>
/// overlay 图层的**分类规则**与**纯几何 / 纯排序操作**。
///
/// <para><b>核心 / 非核心</b>（用户 2026-10-23 需求）：核心组件 = 赛程阶段主面板与系列总比分
/// （<c>BpPanel</c> / <c>ScoreGlobal</c>），背景**固定用内置皮肤**；
/// 其余（<c>ScoreSur</c> / <c>ScoreHun</c> / <c>MapPanel</c> / <c>BpOverview</c> / <c>CutScene</c> /
/// 自定义图片层）允许换背景。1.0.79 起两个单队得分层也放开（用户上传木纹底）。
/// 这个判定只在这里实现一份，界面按钮与模型写入都调它。</para>
///
/// <para><b>为什么单独一层</b>：拖动 / 缩放全部复用 <see cref="SourceTransformEditor"/> 的纯函数
/// （Shift 锁比例、Alt 关磁吸、16px 边缘 / 中线吸附都是它已有的语义），本类只负责
/// "命中哪个图层 / 手柄"、"Z 序怎么挪"这些 overlay 特有的部分。全部是纯函数或纯状态机，
/// 自检可以离线断言，不需要真的点鼠标。</para>
/// </summary>
public static class OverlayEditor
{
    /// <summary>选择框手柄在**屏幕上**的边长（px，用户要求 8×8；画布坐标里要除以预览比例）。</summary>
    public const double HandleScreenPixels = 8.0;

    /// <summary>手柄的屏幕圆角（px，用户要求圆角 2）。</summary>
    public const double HandleCornerRadiusPixels = 2.0;

    /// <summary>选中图层的描边色（用户指定 #0071e3）。</summary>
    public const string AccentColor = "#0071E3";

    /// <summary>命中测试的宽容半径（屏幕 px；比 8px 的手柄略大一点，方便点击）。</summary>
    public const double HitSlopPixels = 3.0;

    /// <summary>
    /// 核心组件（背景不可替换）：赛程阶段主面板 + 系列总比分。
    /// <para>**1.0.79**：两个单队得分层（<c>ScoreSur</c> / <c>ScoreHun</c>，现在叫「队伍一得分 / 队伍二得分」）
    /// 不再算核心 —— 用户要求自己上传木纹图当底、并且不带内置皮肤（原来内置皮肤右侧有队徽 + 蓝底）。
    /// </para>
    /// </summary>
    public static bool IsCore(OverlayLayerKind kind) => kind is
        OverlayLayerKind.BpPanel or OverlayLayerKind.ScoreGlobal;

    /// <summary>这个种类允许自定义背景 / 图片吗（核心层不允许；含自定义图片层）。</summary>
    public static bool CanCustomizeBackground(OverlayLayerKind kind) => !IsCore(kind);

    /// <summary>只有自定义装饰层可以删除（内置的 8 层不能删，只能隐藏）。</summary>
    public static bool CanDelete(OverlayLayer layer) => layer.Kind == OverlayLayerKind.CustomImage;

    /// <summary>画布坐标里的命中半径（预览比例越小，画布坐标半径越大）。</summary>
    public static double HitRadius(double previewScale)
        => previewScale > 0
            ? (HandleScreenPixels / 2 + HitSlopPixels) / previewScale
            : HandleScreenPixels / 2 + HitSlopPixels;

    /// <summary>
    /// 按 ZIndex **从高到低**命中测试：先看是不是点中了某个可见图层的 8 个手柄，
    /// 再看是不是点在图层本体里。重叠时 ZIndex 高者优先（用户要求）。
    /// </summary>
    public static OverlayHit? HitTest(OverlayConfig config, double canvasX, double canvasY, double handleRadius)
    {
        ArgumentNullException.ThrowIfNull(config);

        foreach (var layer in TopDown(config))
        {
            TransformHandle handle = SourceTransformEditor.HitTest(
                layer.Transform, canvasX, canvasY, Math.Max(0, handleRadius));
            if (handle != TransformHandle.None) return new OverlayHit(layer, handle);
        }

        return null;
    }

    /// <summary>
    /// 可见图层按 ZIndex 从高到低排（同 Z 时"后加的在上"，与 <see cref="Output.OverlayRenderer"/>
    /// 的绘制顺序一致：Z 升序绘制，后画的盖住先画的）。
    /// </summary>
    public static IReadOnlyList<OverlayLayer> TopDown(OverlayConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Layers
            .Where(layer => layer.Visible)
            .OrderByDescending(layer => layer.ZIndex)
            .ThenByDescending(layer => config.Layers.IndexOf(layer))
            .ToList();
    }

    /// <summary>
    /// 调整一个图层的 Z 序。做法是：先把当前图层按 Z 升序排成一条"叠放次序"，挪动目标，
    /// 再按 0 / 10 / 20 … 重新编号 —— 这样无论原来 Z 多乱，操作后都是一个干净的递增序列，
    /// 也保证"上移 / 下移 / 置顶 / 置底"的语义稳定。返回 true = 真的变了。
    /// </summary>
    public static bool MoveZ(OverlayConfig config, OverlayLayer layer, OverlayZMove move)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(layer);

        var ordered = config.Layers
            .OrderBy(item => item.ZIndex)
            .ThenBy(item => config.Layers.IndexOf(item))
            .ToList();
        int index = ordered.IndexOf(layer);
        if (index < 0) return false;

        int target = move switch
        {
            OverlayZMove.Up => Math.Min(ordered.Count - 1, index + 1),
            OverlayZMove.Down => Math.Max(0, index - 1),
            OverlayZMove.Top => ordered.Count - 1,
            OverlayZMove.Bottom => 0,
            _ => index,
        };

        if (target == index) return false;

        ordered.RemoveAt(index);
        ordered.Insert(target, layer);
        for (int i = 0; i < ordered.Count; i++) ordered[i].ZIndex = i * 10;
        return true;
    }

    /// <summary>是否已经在最上层 / 最下层（界面按钮可用性用）。</summary>
    public static bool IsAtTop(OverlayConfig config, OverlayLayer layer)
        => IsAtEdge(config, layer, top: true);

    public static bool IsAtBottom(OverlayConfig config, OverlayLayer layer)
        => IsAtEdge(config, layer, top: false);

    private static bool IsAtEdge(OverlayConfig config, OverlayLayer layer, bool top)
    {
        var ordered = config.Layers
            .OrderBy(item => item.ZIndex)
            .ThenBy(item => config.Layers.IndexOf(item))
            .ToList();
        int index = ordered.IndexOf(layer);
        if (index < 0) return true;
        return top ? index == ordered.Count - 1 : index == 0;
    }

    /// <summary>预览角落那行小字：图层名 + <c>X,Y W×H</c>（画布坐标，四舍五入到整像素）。</summary>
    public static string Caption(OverlayLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        SourceTransform transform = layer.Transform.Normalized();
        return $"{layer.DisplayName}  {Math.Round(transform.X)},{Math.Round(transform.Y)} " +
               $"{Math.Round(transform.W)}×{Math.Round(transform.H)}";
    }
}

/// <summary>
/// **一次 overlay 编辑会话**（纯状态机，不碰 WPF）：选中了哪一层、正在拖哪个手柄、
/// 按下时的初始矩形是什么。界面层只负责把鼠标坐标喂进来 + 把选中框画出来。
///
/// <para>几何全部走 <see cref="SourceTransformEditor"/>：<see cref="DragTo"/> 用
/// <c>Move</c> / <c>Resize</c>（累计位移，不逐帧漂移），方向键微调用 <c>Move(…, snap: false)</c>。</para>
/// </summary>
public sealed class OverlayEditSession
{
    private OverlayLayer? _dragLayer;
    private TransformHandle _dragHandle = TransformHandle.None;
    private SourceTransform? _dragStartTransform;
    private double _dragStartX;
    private double _dragStartY;

    /// <summary>编辑态是否开启（关闭 = 不画选择框、不响应命中）。</summary>
    public bool Enabled { get; private set; }

    /// <summary>当前选中的图层（null = 没选中）。</summary>
    public OverlayLayer? Selected { get; private set; }

    /// <summary>正在拖动（移动 / 缩放）的图层（null = 没在拖）。</summary>
    public OverlayLayer? DragLayer => _dragLayer;

    /// <summary>正在拖的手柄（<see cref="TransformHandle.None"/> = 没在拖）。</summary>
    public TransformHandle DragHandle => _dragHandle;

    /// <summary>按下时那份矩形（自检断言"变化量 = 鼠标位移"用）。</summary>
    public SourceTransform? DragStartTransform => _dragStartTransform;

    public bool IsDragging => _dragLayer != null;

    /// <summary>开关编辑态：关闭时清掉选中与拖动状态。</summary>
    public void SetEnabled(bool enabled)
    {
        Enabled = enabled;
        if (!enabled) Reset();
    }

    /// <summary>只清选中 / 拖动（不动 <see cref="Enabled"/>）。</summary>
    public void Reset()
    {
        Selected = null;
        EndDrag();
    }

    /// <summary>选中某一层（null = 取消选中）。</summary>
    public void Select(OverlayLayer? layer) => Selected = layer;

    /// <summary>
    /// 点一下（鼠标按下）：先看**已选中层的手柄**（缩放优先），再按 ZIndex 从高到低找图层，
    /// 空白处返回 null（调用方据此取消选中）。**不改变**会话状态，只回答"点到了什么"。
    /// </summary>
    public OverlayHit? Pick(OverlayConfig config, double canvasX, double canvasY, double handleRadius)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (Selected is { Visible: true } selected)
        {
            TransformHandle handle = SourceTransformEditor.HitTest(
                selected.Transform, canvasX, canvasY, Math.Max(0, handleRadius));
            if (handle != TransformHandle.None) return new OverlayHit(selected, handle);
        }

        return OverlayEditor.HitTest(config, canvasX, canvasY, handleRadius);
    }

    /// <summary>开始拖动：<paramref name="handle"/> = Body 时移动，其它值 = 缩放。</summary>
    public void BeginDrag(OverlayLayer layer, TransformHandle handle, double canvasX, double canvasY)
    {
        ArgumentNullException.ThrowIfNull(layer);
        Selected = layer;
        _dragLayer = layer;
        _dragHandle = handle;
        _dragStartTransform = layer.Transform;
        _dragStartX = canvasX;
        _dragStartY = canvasY;
    }

    /// <summary>
    /// 拖到某个画布坐标：位移按"相对按下时"的累计值算（不会累积漂移）。
    /// <paramref name="keepAspect"/> = Shift 锁比例；<paramref name="snap"/> = 16px 边缘 / 中线磁吸
    /// （按住 Alt 时传 false）。返回 true = 矩形真的变了。
    /// </summary>
    public bool DragTo(double canvasX, double canvasY, bool keepAspect, bool snap)
    {
        if (_dragLayer == null || _dragStartTransform == null || _dragHandle == TransformHandle.None) return false;

        double deltaX = canvasX - _dragStartX;
        double deltaY = canvasY - _dragStartY;
        SourceTransform next = _dragHandle == TransformHandle.Body
            ? SourceTransformEditor.Move(_dragStartTransform, deltaX, deltaY, snap)
            : SourceTransformEditor.Resize(_dragStartTransform, _dragHandle, deltaX, deltaY, keepAspect, snap);

        if (next == _dragLayer.Transform) return false;
        _dragLayer.Transform = next;
        return true;
    }

    /// <summary>结束拖动（保留选中）。</summary>
    public void EndDrag()
    {
        _dragLayer = null;
        _dragHandle = TransformHandle.None;
        _dragStartTransform = null;
    }

    /// <summary>方向键微调（1px / Shift 10px；不做磁吸 —— 微调就是要精确）。返回 true = 变了。</summary>
    public bool Nudge(double deltaX, double deltaY)
    {
        if (Selected == null) return false;
        SourceTransform next = SourceTransformEditor.Move(Selected.Transform, deltaX, deltaY, snap: false);
        if (next == Selected.Transform) return false;
        Selected.Transform = next;
        return true;
    }
}

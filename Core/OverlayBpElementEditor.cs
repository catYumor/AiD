using System.Windows;

namespace EsportsDirector.Core;

/// <summary>一次 BpPanel 子元素命中：哪个元素 + 哪个手柄（<see cref="TransformHandle.Body"/> = 元素本体）。</summary>
public readonly record struct BpElementHit(BpElementKind Kind, TransformHandle Handle);

/// <summary>
/// **BpPanel 子元素编辑会话**（1.0.43，纯状态机，不碰 WPF）：选中了哪个元素、正在拖哪个手柄、
/// 按下时的初始矩形。几何全部复用 <see cref="SourceTransformEditor"/>，所以层拖动已经验证过的
/// 16px 磁吸 / Shift 锁比例 / Alt 关吸附在这里是**同一套语义**。
///
/// <para>坐标是**设计稿坐标**（1920×1080，<see cref="BpElement.Rect"/> 的坐标系）；
/// 界面层负责把预览画布坐标换算进来（整层可能被移动 / 缩放）。</para>
///
/// <para>命中优先级：选中元素的手柄 → 元素本体（按 <see cref="HitOrder"/>，文字 / 数字在前，
/// 图片 / ban / 整组在后）→ <c>null</c>（调用方再决定是不是拖整层）。</para>
/// </summary>
public sealed class BpElementEditSession
{
    private BpElement? _dragElement;
    private OverlayLayer? _dragLayer;
    private TransformHandle _dragHandle = TransformHandle.None;
    private Rect _dragStartRect;
    private double _dragStartX;
    private double _dragStartY;

    /// <summary>当前选中的 BpPanel 图层（null = 没有选中元素）。</summary>
    public OverlayLayer? Layer { get; private set; }

    /// <summary>当前选中的元素种类（null = 没有选中元素）。</summary>
    public BpElementKind? SelectedKind { get; private set; }

    /// <summary>选中的元素对象（没有选中时 null）。</summary>
    public BpElement? Selected
        => Layer != null && SelectedKind is { } kind ? Layer.GetBpElement(kind) : null;

    /// <summary>正在拖的元素（null = 没在拖）。</summary>
    public BpElement? DragElement => _dragElement;

    /// <summary>正在拖的图层（拖动期间层本身不变，只用来给界面刷数字）。</summary>
    public OverlayLayer? DragLayer => _dragLayer;

    /// <summary>正在拖的手柄（<see cref="TransformHandle.None"/> = 没在拖）。</summary>
    public TransformHandle DragHandle => _dragHandle;

    /// <summary>按下时那份矩形（自检断言"变化量 = 鼠标位移"用）。</summary>
    public Rect DragStartRect => _dragStartRect;

    public bool IsDragging => _dragElement != null;

    /// <summary>
    /// 元素命中的先后顺序（= 绘制顺序的**逆序**：最后画的先命中）。
    /// 文字 / 数字在最前（它们小、压在背景上）；比分带背景在文字之后；然后是 ID / 立绘 / ban / 整组。
    /// </summary>
    public static IReadOnlyList<BpElementKind> HitOrder { get; } = new[]
    {
        BpElementKind.MapName,
        BpElementKind.TotalScoreLeft, BpElementKind.TotalScoreRight,
        BpElementKind.PhaseText,
        BpElementKind.TeamNameLeft, BpElementKind.TeamNameRight,
        BpElementKind.CurrentBoScoreLeft, BpElementKind.CurrentBoScoreRight,
        BpElementKind.PastBoRecordLeft, BpElementKind.PastBoRecordRight,
        BpElementKind.ScoreBandBackground,
        BpElementKind.SurvivorId0, BpElementKind.SurvivorId1,
        BpElementKind.SurvivorId2, BpElementKind.SurvivorId3, BpElementKind.HunterId,
        BpElementKind.SurvivorPick0, BpElementKind.SurvivorPick1,
        BpElementKind.SurvivorPick2, BpElementKind.SurvivorPick3, BpElementKind.HunterPick,
        BpElementKind.SurvivorBan0, BpElementKind.SurvivorBan1,
        BpElementKind.SurvivorBan2, BpElementKind.SurvivorBan3,
        BpElementKind.HunterBan0, BpElementKind.HunterBan1,
        BpElementKind.GlobalBanSur, BpElementKind.GlobalBanHun,
    };

    /// <summary>清空选中与拖动状态（换图层 / 关窗口时用）。</summary>
    public void Clear()
    {
        EndDrag();
        Layer = null;
        SelectedKind = null;
    }

    /// <summary>选中某个元素（<paramref name="layer"/> 必须是 BpPanel；其它图层一律清空）。</summary>
    public void Select(OverlayLayer? layer, BpElementKind? kind)
    {
        if (layer is not { Kind: OverlayLayerKind.BpPanel } || kind == null)
        {
            Clear();
            return;
        }

        Layer = layer;
        SelectedKind = kind;
    }

    /// <summary>
    /// 在设计稿坐标下命中一个元素：先看已选中元素的手柄（缩放优先），再按 <see cref="HitOrder"/>
    /// 找第一个包含该点的可见元素。**不改变**会话状态，只回答"点到了什么"。
    /// </summary>
    public BpElementHit? Pick(OverlayLayer layer, double x, double y, double handleRadius)
    {
        if (layer.Kind != OverlayLayerKind.BpPanel) return null;

        if (SelectedKind is { } selected && ReferenceEquals(Layer, layer))
        {
            BpElement element = layer.GetBpElement(selected);
            if (element.Visible)
            {
                TransformHandle handle = SourceTransformEditor.HitTest(
                    ToTransform(element.Rect), x, y, Math.Max(0, handleRadius));
                if (handle != TransformHandle.None) return new BpElementHit(selected, handle);
            }
        }

        foreach (var kind in HitOrder)
        {
            BpElement element = layer.GetBpElement(kind);
            if (!element.Visible) continue;
            if (Contains(element.Rect, x, y)) return new BpElementHit(kind, TransformHandle.Body);
        }

        return null;
    }

    /// <summary>开始拖动：<paramref name="handle"/> = Body 时移动，其它值 = 缩放。</summary>
    public void BeginDrag(OverlayLayer layer, BpElementKind kind, TransformHandle handle,
        double designX, double designY)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.Kind != OverlayLayerKind.BpPanel || handle == TransformHandle.None) return;

        Select(layer, kind);
        _dragElement = layer.GetBpElement(kind);
        _dragLayer = layer;
        _dragHandle = handle;
        _dragStartRect = _dragElement.Rect;
        _dragStartX = designX;
        _dragStartY = designY;
    }

    /// <summary>
    /// 拖到某个设计稿坐标：位移按"相对按下时"的累计值算（不会累积漂移）。
    /// <paramref name="keepAspect"/> = Shift 锁比例；<paramref name="snap"/> = 16px 边缘 / 中线磁吸
    /// （按住 Alt 时传 false）。返回 true = 矩形真的变了。
    /// </summary>
    public bool DragTo(double designX, double designY, bool keepAspect, bool snap)
    {
        if (_dragElement == null || _dragHandle == TransformHandle.None) return false;

        double deltaX = designX - _dragStartX;
        double deltaY = designY - _dragStartY;
        SourceTransform start = ToTransform(_dragStartRect);
        SourceTransform next = _dragHandle == TransformHandle.Body
            ? SourceTransformEditor.Move(start, deltaX, deltaY, snap)
            : SourceTransformEditor.Resize(start, _dragHandle, deltaX, deltaY, keepAspect, snap);

        var rect = new Rect(next.X, next.Y, next.W, next.H);
        if (rect == _dragElement.Rect) return false;
        _dragElement.Rect = rect;
        return true;
    }

    /// <summary>结束拖动（保留选中）。</summary>
    public void EndDrag()
    {
        _dragElement = null;
        _dragLayer = null;
        _dragHandle = TransformHandle.None;
        _dragStartRect = default;
    }

    /// <summary>方向键微调（1px / Shift 10px；不做磁吸）。返回 true = 变了。</summary>
    public bool Nudge(double deltaX, double deltaY)
    {
        BpElement? selected = Selected;
        if (selected == null) return false;

        SourceTransform next = SourceTransformEditor.Move(ToTransform(selected.Rect), deltaX, deltaY, snap: false);
        var rect = new Rect(next.X, next.Y, next.W, next.H);
        if (rect == selected.Rect) return false;
        selected.Rect = rect;
        return true;
    }

    /// <summary>元素配置的显示文字（预览底部小字 / 状态栏）。</summary>
    public string Caption()
    {
        BpElement? selected = Selected;
        if (selected == null) return string.Empty;
        Rect rect = selected.Rect;
        return $"{selected.Kind.DisplayName()}  {Math.Round(rect.X)},{Math.Round(rect.Y)} " +
               $"{Math.Round(rect.Width)}×{Math.Round(rect.Height)}" +
               (selected.UsesDefaultFontSize ? " · 默认字号" : $" · {selected.FontSize:0.#} 号");
    }

    private static SourceTransform ToTransform(Rect rect)
        => new(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height));

    private static bool Contains(Rect rect, double x, double y)
        => x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height;
}

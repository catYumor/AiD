using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using EsportsDirector.Core;
using EsportsDirector.Output;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;

namespace EsportsDirector.UI;

/// <summary>
/// **overlay 独立编辑器**（1.0.33，用户要求）：从控制台的「overlay 编辑」按钮打开一个非模态窗口，
/// 左侧是**内联**图层控件列表，右侧是 16:9 的“推流预览”——但只画**纯黑底 + overlay 图层**，
/// 不显示真实视频 / 摄像头内容（黑底只是示例，方便看清 overlay 的位置与背景）。
///
/// <para><b>不产生输出</b>：选择框 / 手柄只画在窗口自己的 <c>SelectionCanvas</c> 上；
/// 录制 / 推流仍由主窗口的 <see cref="Output.OutputHub"/> 用同一份工程模型合成。
/// 编辑只写 <c>project.Overlay.Layers</c> 的 transform / visible / zIndex / image，
/// **不碰赛程与任何游戏数据**。</para>
///
/// <para><b>几何</b>：命中 / 拖动 / 缩放 / 16px 磁吸 / 方向键微调全部复用 Core 里的纯逻辑
/// （<see cref="OverlayEditSession"/> / <see cref="OverlayEditor"/> / <see cref="SourceTransformEditor"/>），
/// 本类只负责坐标换算、画选择框、建左侧控件行。</para>
///
/// <para><b>预览合成</b>：复用主窗口的 <see cref="Output.OverlayRenderer"/>（同一份位图缓存），
/// 把它的图层按 ZIndex 叠到一张不透明黑画布上；所以“角落是纯黑、图层处是该层像素”是数据面事实，
/// 不是靠 WPF 背景色猜的（自检直接读这块 BGRA 缓冲）。</para>
///
/// <para><b>持久化</b>：点「保存」或关闭窗口时调用 <see cref="MainWindow.SaveProject"/>
/// （内部就是 <see cref="DirectorProject.Save"/>）；拖动 / 改值期间**不写盘**。</para>
/// </summary>
public partial class OverlayEditorWindow : Window
{
    private const int CanvasWidth = 1920;
    private const int CanvasHeight = 1080;

    private readonly MainWindow _main;
    private readonly OverlayEditSession _session = new();
    private readonly BpElementEditSession _elementSession = new();
    private readonly MapElementEditSession _mapElementSession = new();
    private readonly SceneCompositor _compositor = new(CanvasWidth, CanvasHeight);
    private readonly byte[] _blackBase;
    private readonly byte[] _canvas;
    private readonly WriteableBitmap _bitmap;
    private readonly List<Rectangle> _boxes = new();
    private readonly List<Rectangle> _handles = new();
    private readonly List<ButtonBase> _buttons = new();
    private readonly List<LayerRow> _rows = new();
    private readonly List<BpElementRow> _elementRows = new();
    private readonly List<MapElementRow> _mapElementRows = new();
    private readonly HashSet<OverlayLayer> _layerSubscriptions = new();
    private readonly HashSet<INotifyPropertyChanged> _elementSubscriptions = new();

    private OverlayConfig? _config;
    private OverlaySnapshot? _snapshot;
    private int _batchDepth;

    /// <summary>
    /// 2.2.8：编辑器右侧预览的呼吸帧定时器 —— 预览里只要有待选高亮框（<see cref="OverlayRenderer.Pulse"/> 活跃），
    /// 就按 60fps 推进 alpha 并重画预览。主窗口的直播预览/输出有自己的定时器；两者共用同一个渲染器，
    /// 主窗口定时器在跑时这里只重画、不重复推进相位（否则呼吸速度会翻倍）。
    /// </summary>
    private DispatcherTimer? _pulseTimer;
    private long _pulseLastTicks;
    private bool _probePointerActive;
    private bool _bpElementsCollapsed;
    private bool _mapElementsCollapsed;

    // ---- 1.0.71：撤回 / 重做（整份 overlay 配置快照，最简单的"整窗口撤销"） ----
    private const int UndoLimit = 60;
    private readonly List<UndoStep> _undoSteps = new();
    private readonly List<UndoStep> _redoSteps = new();
    private JsonElement? _lastConfigJson;
    private bool _undoFlushQueued;
    private bool _restoring;

    /// <summary>自检探针用的撤回轨迹（只记最近几十步，正常使用不读它）。</summary>
    private readonly System.Text.StringBuilder _undoDebug = new();

    private sealed record UndoStep(string Label, JsonElement Config);

    /// <summary>1.0.43：选中子元素时的描边色（橙色，与整层的 #0071e3 明确区分）。</summary>
    private static readonly Brush ElementAccentBrush = Freeze(0xF5, 0xA6, 0x23);

    private Rectangle? _elementBox;
    private readonly List<Rectangle> _elementHandles = new();

    /// <summary>选中层描边色（与主窗口 1.0.32 的编辑态一致：用户指定 #0071e3）。</summary>
    private static readonly Brush AccentBrush = Freeze(0x00, 0x71, 0xE3);

    /// <summary>未选中层的选择框（半透明白，压在黑底上仍能看出图层边界）。</summary>
    private static readonly Brush IdleBrush = Freeze(0xFF, 0xFF, 0xFF, 0x99);

    /// <summary>手柄边框（深色）：白底 8×8 手柄在黑底上仍然有轮廓。</summary>
    private static readonly Brush HandleBorderBrush = Freeze(0x1A, 0x1A, 0x1A);

    public OverlayEditorWindow(MainWindow main)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        InitializeComponent();

        // 无系统标题栏 + 自定义 chrome（与控制台 / 规则编辑同一份实现）。
        WindowChromeHelper.Attach(this);
        WindowPlacement.ClampToWorkArea(this);
        EditorChrome.AttachWindowDrag(this, ChromeHost);

        _blackBase = new byte[_compositor.RequiredBytes];
        for (int i = 3; i < _blackBase.Length; i += 4) _blackBase[i] = 0xFF;
        _canvas = new byte[_compositor.RequiredBytes];
        Buffer.BlockCopy(_blackBase, 0, _canvas, 0, _canvas.Length);

        _bitmap = new WriteableBitmap(CanvasWidth, CanvasHeight, 96, 96, PixelFormats.Bgra32, null);
        PreviewImage.Source = _bitmap;
        PushCanvasToBitmap();

        AttachModel();
        RefreshRows();
        RefreshPreview();

        Loaded += (_, _) =>
        {
            UpdatePreviewAspect();
            RefreshRows();
            RefreshPreview();
        };
        SizeChanged += (_, _) => RefreshSelectionVisuals();
        PreviewHost.SizeChanged += (_, _) => UpdatePreviewAspect();
        PreviewPane.SizeChanged += (_, _) => RefreshSelectionVisuals();
        Closed += (_, _) =>
        {
            StopPulseTimer();
            DetachModel();
        };
        PreviewKeyDown += OnWindowPreviewKeyDown;
        UpdateUndoButtons();
    }

    // ================================================================ 撤回 / 重做（1.0.71）

    /// <summary>
    /// 模型任何一处改动后调用：下一个后台调度片一次性比较"改动前的快照"和"现在的快照"，
    /// 真的变了才记一步撤回。这样每个改模型的地方都不用自己前后拍快照，
    /// 连续属性变化（数字框输入 / 拖动）也只会合成一步。
    /// </summary>
    private void NoteConfigChanged(string label)
    {
        if (_restoring || _config == null || _undoFlushQueued) return;
        _undoFlushQueued = true;
        UndoDebug("queued「" + label + "」");
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _undoFlushQueued = false;
            FlushUndo(label);
        }));
    }

    private void FlushUndo(string label)
    {
        if (_restoring || _config == null) return;

        // 拖动还没结束：松手时 EndDrag/EndElementDrag/EndMapElementDrag 会再叫一次。
        if (_session.IsDragging || _elementSession.IsDragging || _mapElementSession.IsDragging)
        {
            UndoDebug("flush skip-drag「" + label + "」");
            return;
        }

        JsonElement current = _config.ToJsonElement();
        bool changed = _lastConfigJson is { } last && last.GetRawText() != current.GetRawText();
        if (changed)
        {
            _undoSteps.Add(new UndoStep(label, _lastConfigJson!.Value));
            if (_undoSteps.Count > UndoLimit) _undoSteps.RemoveAt(0);
            _redoSteps.Clear();
            UpdateUndoButtons();
        }

        _lastConfigJson = current;
        UndoDebug($"flush「{label}」changed={changed} undo={_undoSteps.Count} redo={_redoSteps.Count}");
    }

    private void ResetUndoHistory()
    {
        _undoSteps.Clear();
        _redoSteps.Clear();
        _lastConfigJson = _config?.ToJsonElement();
        _undoDebug.Clear();
        UndoDebug($"reset undo=0 redo=0 baseline={_lastConfigJson?.GetRawText().Length ?? -1}ch");
        UpdateUndoButtons();
    }

    private void UndoDebug(string message)
    {
        _undoDebug.Append(" · ").Append(message);
        if (_undoDebug.Length > 4000) _undoDebug.Remove(0, _undoDebug.Length - 4000);
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        // 焦点在数字框里时优先让 TextBox 自己撤销文字（不抢 Ctrl+Z）。
        if (Keyboard.FocusedElement is TextBoxBase) return;

        if (e.Key == Key.Z)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) Redo();
            else Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
        }
    }

    private void Undo()
    {
        if (_restoring || _undoSteps.Count == 0 || _config == null)
        {
            UndoDebug($"undo early restoring={_restoring} undo={_undoSteps.Count} config={_config != null}");
            return;
        }
        UndoStep step = _undoSteps[^1];
        _undoSteps.RemoveAt(_undoSteps.Count - 1);
        _redoSteps.Add(new UndoStep(step.Label, _config.ToJsonElement()));
        UndoDebug($"undo「{step.Label}」snapshot={step.Config.GetRawText().Length}ch");
        RestoreConfig(step.Config);
        SetEditorStatus("已撤回：" + step.Label);
        UpdateUndoButtons();
    }

    private void Redo()
    {
        if (_restoring || _redoSteps.Count == 0 || _config == null)
        {
            UndoDebug($"redo early restoring={_restoring} redo={_redoSteps.Count} config={_config != null}");
            return;
        }
        UndoStep step = _redoSteps[^1];
        _redoSteps.RemoveAt(_redoSteps.Count - 1);
        _undoSteps.Add(new UndoStep(step.Label, _config.ToJsonElement()));
        UndoDebug($"redo「{step.Label}」snapshot={step.Config.GetRawText().Length}ch");
        RestoreConfig(step.Config);
        SetEditorStatus("已重做：" + step.Label);
        UpdateUndoButtons();
    }

    /// <summary>把一份快照灌回当前 <see cref="OverlayConfig"/>（同一个实例，主窗口 / 预览共用）。</summary>
    private void RestoreConfig(JsonElement snapshot)
    {
        if (_config == null) return;

        OverlayLayerKind? selectedKind = _session.Selected?.Kind;
        BpElementKind? bpKind = _elementSession.SelectedKind;
        OverlayMapElementKind? mapKind = _mapElementSession.SelectedKind;

        _restoring = true;
        _batchDepth++;
        try
        {
            _session.Reset();
            _elementSession.Clear();
            _mapElementSession.Clear();
            _config.CopyFrom(snapshot, new List<string>());
            RebindLayerSubscriptions();
            _lastConfigJson = _config.ToJsonElement();
        }
        catch (Exception ex)
        {
            UndoDebug("restore FAILED: " + ex.GetType().Name + ": " + ex.Message);
            SetEditorStatus("撤回失败（配置未变）：" + ex.Message);
        }
        finally
        {
            _batchDepth--;
            _restoring = false;
        }

        UndoDebug("restore done");

        RefreshRows();
        RefreshPreview();

        if (selectedKind is { } kind && _config.For(kind) is { } layer)
        {
            SelectLayer(layer);
            if (kind == OverlayLayerKind.BpPanel && bpKind is { } bpElement) SelectElement(bpElement);
            else if (kind == OverlayLayerKind.MapPanel && mapKind is { } mapElement) SelectMapElement(mapElement);
        }
    }

    private void UpdateUndoButtons()
    {
        if (UndoButton != null)
        {
            UndoButton.IsEnabled = _undoSteps.Count > 0;
            UndoButton.Content = _undoSteps.Count > 0 ? $"↶ 撤回（{_undoSteps.Count}）" : "↶ 撤回";
        }

        if (RedoButton != null)
        {
            RedoButton.IsEnabled = _redoSteps.Count > 0;
            RedoButton.Content = _redoSteps.Count > 0 ? $"↷ 重做（{_redoSteps.Count}）" : "↷ 重做";
        }
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnRedoClick(object sender, RoutedEventArgs e) => Redo();

    private static Brush Freeze(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    // ================================================================ 模型订阅

    private void AttachModel()
    {
        DetachModel();
        _config = _main.Project.Overlay;
        _snapshot = _main.OverlaySnapshotForProbe;

        _config.PropertyChanged += OnConfigPropertyChanged;
        _config.Layers.CollectionChanged += OnLayersChanged;
        RebindLayerSubscriptions();
        if (_snapshot != null) _snapshot.SnapshotChanged += OnSnapshotChanged;
        ResetUndoHistory();
    }

    private void DetachModel()
    {
        if (_config != null)
        {
            _config.PropertyChanged -= OnConfigPropertyChanged;
            _config.Layers.CollectionChanged -= OnLayersChanged;
        }

        if (_snapshot != null) _snapshot.SnapshotChanged -= OnSnapshotChanged;
        _snapshot = null;
        _config = null;
        _elementSession.Clear();
        _elementRows.Clear();
        _mapElementSession.Clear();
        _mapElementRows.Clear();

        foreach (var layer in _layerSubscriptions) layer.PropertyChanged -= OnLayerPropertyChanged;
        _layerSubscriptions.Clear();

        foreach (var element in _elementSubscriptions) element.PropertyChanged -= OnElementPropertyChanged;
        _elementSubscriptions.Clear();
    }

    private void RebindLayerSubscriptions()
    {
        foreach (var layer in _layerSubscriptions) layer.PropertyChanged -= OnLayerPropertyChanged;
        _layerSubscriptions.Clear();
        foreach (var element in _elementSubscriptions) element.PropertyChanged -= OnElementPropertyChanged;
        _elementSubscriptions.Clear();
        if (_config == null) return;

        foreach (var layer in _config.Layers)
        {
            layer.PropertyChanged += OnLayerPropertyChanged;
            _layerSubscriptions.Add(layer);

            if (layer.Kind == OverlayLayerKind.BpPanel)
            {
                foreach (var element in layer.BpElements.Values)
                {
                    element.PropertyChanged += OnElementPropertyChanged;
                    _elementSubscriptions.Add(element);
                }
            }
            else if (layer.Kind == OverlayLayerKind.MapPanel)
            {
                foreach (var element in layer.MapElements.Values)
                {
                    element.PropertyChanged += OnElementPropertyChanged;
                    _elementSubscriptions.Add(element);
                }
            }
        }
    }

    /// <summary>换工程时由控制台调用：重新绑模型（界面不留副本）。</summary>
    internal void Reload()
    {
        if (_session.IsDragging) EndDrag();
        if (_elementSession.IsDragging) EndElementDrag();
        if (_mapElementSession.IsDragging) EndMapElementDrag();
        _session.Reset();
        _elementSession.Clear();
        _mapElementSession.Clear();
        AttachModel();
        RefreshRows();
        RefreshPreview();
    }

    private void OnConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_batchDepth > 0) return;
        RefreshPreview();
        NoteConfigChanged("调整 overlay 设置");
    }

    private void OnLayersChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RebindLayerSubscriptions();
        if (_batchDepth > 0) return;
        RefreshRows();
        RefreshPreview();
        NoteConfigChanged(e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add
            ? "添加图层"
            : e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove
                ? "删除图层"
                : "调整图层");
    }

    private void OnLayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_batchDepth > 0) return;

        RefreshPreview();

        // 拖动 / 缩放期间不重建成整块列表（每个鼠标事件都重建会闪、也会丢焦点）；
        // 只把选中行 / 选中元素的 X/Y/W/H 数字刷成最新值。
        if (_elementSession.IsDragging) UpdateSelectedElementNumbers();
        else if (_mapElementSession.IsDragging) UpdateSelectedMapElementNumbers();
        else if (_session.IsDragging) UpdateSelectedNumbers();
        else RefreshRows();

        NoteConfigChanged("调整图层");
    }

    private void OnElementPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_batchDepth > 0) return;
        RefreshPreview();
        NoteConfigChanged("调整元素");
    }

    private void OnSnapshotChanged(object? sender, EventArgs e)
    {
        if (_batchDepth > 0) return;
        RefreshPreview();
    }

    /// <summary>批量改模型（Z 序 / 换图 / 增删层）：期间不逐次刷界面，结束后统一刷一次。</summary>
    private void RunBatch(Action action)
    {
        _batchDepth++;
        try
        {
            action();
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0)
            {
                RefreshRows();
                RefreshPreview();
                NoteConfigChanged("调整图层");
            }
        }
    }

    // ================================================================ 右侧预览（黑底 + overlay）

    /// <summary>
    /// 黑底 + overlay 的合成：先整块填不透明黑，再把主窗口同一份
    /// <see cref="OverlayRenderer"/> 渲染出来的图层按 ZIndex alpha 叠上去。
    /// 1.0.75：这里用 <see cref="OverlayRenderer.RenderEditorPreview"/> —— 编辑器预览**不受阶段过滤影响**
    /// （否则赛前/局间会把 BP 主面板、转场等层淡成 0，预览就是一片黑）；
    /// 直播输出仍走 <see cref="OverlayRenderer.Render"/>，阶段淡入淡出行为不变。
    /// 拖动期间 renderer 处于 DeferResize（旧位图按新矩形缩放），松手后才重建一次。
    /// </summary>
    private void RefreshPreview()
    {
        try
        {
            var renderer = _main.OverlayRendererForProbe;
            if (renderer != null)
            {
                OverlayRenderFrame frame = renderer.RenderEditorPreview();
                Buffer.BlockCopy(_blackBase, 0, _canvas, 0, _canvas.Length);
                _compositor.ApplyOverlays(frame.Items, _canvas);
            }
            else
            {
                Buffer.BlockCopy(_blackBase, 0, _canvas, 0, _canvas.Length);
            }
        }
        catch (Exception ex)
        {
            Buffer.BlockCopy(_blackBase, 0, _canvas, 0, _canvas.Length);
            SetEditorStatus("预览刷新失败（已按黑底显示）：" + ex.Message);
        }

        PushCanvasToBitmap();
        RefreshSelectionVisuals();
        UpdateSelectionText();
        StartPulseTimerIfNeeded();
    }

    /// <summary>2.2.8：有待选高亮框就启动 60fps 呼吸帧定时器；没有就停掉。</summary>
    private void StartPulseTimerIfNeeded()
    {
        var renderer = _main.OverlayRendererForProbe;
        if (renderer?.Pulse.IsActive != true)
        {
            StopPulseTimer();
            return;
        }

        if (_pulseTimer != null) return;

        _pulseLastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _pulseTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / 60.0),
        };
        _pulseTimer.Tick += OnPulseTick;
        _pulseTimer.Start();
    }

    private void StopPulseTimer()
    {
        if (_pulseTimer == null) return;

        _pulseTimer.Stop();
        _pulseTimer.Tick -= OnPulseTick;
        _pulseTimer = null;
    }

    private void OnPulseTick(object? sender, EventArgs e)
    {
        var renderer = _main.OverlayRendererForProbe;
        if (renderer == null)
        {
            StopPulseTimer();
            return;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double elapsed = (now - _pulseLastTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _pulseLastTicks = now;

        // 主窗口的直播/预览定时器在跑时，相位由它推进；这里只重画（否则同一份渲染器的呼吸会 double speed）。
        if (!_main.OverlayFadeTimerActiveForProbe) renderer.AdvancePulse(elapsed);

        RefreshPreview();
        if (!renderer.Pulse.IsActive) StopPulseTimer();
    }

    /// <summary>探针 / 自检用：呼吸帧定时器是否在跑。</summary>
    internal bool PulseTimerActiveForProbe => _pulseTimer != null;

    private void PushCanvasToBitmap()
    {
        _bitmap.WritePixels(new Int32Rect(0, 0, CanvasWidth, CanvasHeight), _canvas, CanvasWidth * 4, 0);
    }

    /// <summary>
    /// 右侧预览固定 **16:9**：按可用宽 / 高里先顶到的那一边写 Border 尺寸（与主窗口 UpdatePreviewAspect
    /// 同一套规则），于是黑底画布本身就是 16:9，而不是被 Viewbox 居中留出不可见的黑边。
    /// </summary>
    private void UpdatePreviewAspect()
    {
        if (PreviewHost == null || PreviewPane == null || PreviewHost.RowDefinitions.Count < 2) return;

        double availableWidth = PreviewHost.ActualWidth;
        double availableHeight = PreviewHost.RowDefinitions[1].ActualHeight;
        if (!(availableWidth > 0) || !(availableHeight > 0)) return;

        double width = Math.Min(availableWidth, availableHeight * 16.0 / 9.0);
        double height = width * 9.0 / 16.0;
        PreviewPane.Width = Math.Max(1, Math.Floor(width));
        PreviewPane.Height = Math.Max(1, Math.Floor(height));
    }

    /// <summary>预览的显示比例（预览像素 / 画布单位），手柄按“屏幕上 8px”换算。</summary>
    internal double PreviewScale()
    {
        try
        {
            GeneralTransform transform = PreviewCanvas.TransformToAncestor(PreviewPane);
            Rect bounds = transform.TransformBounds(new Rect(0, 0, CanvasWidth, CanvasHeight));
            return bounds.Width / CanvasWidth;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// 每个可见图层一个选择框 + 8 个手柄：选中层 #0071e3 / 2px，其它层半透明白 / 1px；
    /// 手柄白底、圆角 2、屏幕 8×8（画布坐标按预览比例换算）。**只画在覆盖层 Kanvas 上**。
    /// </summary>
    private void RefreshSelectionVisuals()
    {
        if (_config == null || SelectionCanvas == null) return;

        var visible = _config.Layers
            .Where(layer => layer.Visible)
            .OrderBy(layer => layer.ZIndex)
            .ThenBy(layer => _config.Layers.IndexOf(layer))
            .ToList();
        EnsureVisuals(visible.Count);

        double scale = PreviewScale();
        if (!(scale > 0)) scale = 1;
        double stroke = 1.0 / scale;
        double handleSize = OverlayEditor.HandleScreenPixels / scale;
        double handleCorner = OverlayEditor.HandleCornerRadiusPixels / scale;

        for (int i = 0; i < _boxes.Count; i++)
        {
            Rectangle box = _boxes[i];
            if (i >= visible.Count)
            {
                box.Visibility = Visibility.Collapsed;
                continue;
            }

            OverlayLayer layer = visible[i];
            SourceTransform rect = layer.Transform.Normalized();
            bool selected = ReferenceEquals(layer, _session.Selected);

            box.Visibility = Visibility.Visible;
            box.Width = Math.Max(0.5, rect.W);
            box.Height = Math.Max(0.5, rect.H);
            box.Stroke = selected ? AccentBrush : IdleBrush;
            box.StrokeThickness = selected ? stroke * 2 : stroke;
            Panel.SetZIndex(box, selected ? 1000 : 0);
            Canvas.SetLeft(box, rect.X);
            Canvas.SetTop(box, rect.Y);

            var handles = SourceTransformEditor.Handles(rect);
            for (int h = 0; h < handles.Count; h++)
            {
                Rectangle visual = _handles[i * 8 + h];
                visual.Visibility = Visibility.Visible;
                visual.Width = handleSize;
                visual.Height = handleSize;
                visual.RadiusX = handleCorner;
                visual.RadiusY = handleCorner;
                visual.Fill = Brushes.White;
                visual.Stroke = HandleBorderBrush;
                visual.StrokeThickness = stroke;
                Panel.SetZIndex(visual, selected ? 1001 : 1);
                Canvas.SetLeft(visual, handles[h].X - handleSize / 2);
                Canvas.SetTop(visual, handles[h].Y - handleSize / 2);
            }
        }

        for (int i = visible.Count * 8; i < _handles.Count; i++)
            _handles[i].Visibility = Visibility.Collapsed;

        RefreshElementSelectionVisual(scale, stroke, handleSize, handleCorner);
    }

    /// <summary>
    /// 1.0.43：选中的 BpPanel 子元素单独画一个橙色框 + 8 个手柄（压在整层选择框之上）。
    /// 1.0.69 P2：MapPanel 的元素复用同一套橙框 / 手柄（1.0.72 起 10 个）。
    /// 元素坐标在设计稿里，需要先映射到整层的实际像素 / 画布坐标。
    /// </summary>
    private void RefreshElementSelectionVisual(double scale, double stroke, double handleSize, double handleCorner)
    {
        if (SelectionCanvas == null) return;
        EnsureElementVisuals();

        OverlayLayer? layer = null;
        IOverlayElement? element = null;
        if (_elementSession.Selected is { } bpElement)
        {
            layer = _elementSession.Layer;
            element = bpElement;
        }
        else if (_mapElementSession.Selected is { } mapElement)
        {
            layer = _mapElementSession.Layer;
            element = mapElement;
        }

        bool show = layer is { Visible: true } && element is { Visible: true }
                    && ReferenceEquals(_session.Selected, layer);
        if (_elementBox == null) return;

        if (!show || layer == null || element == null)
        {
            _elementBox.Visibility = Visibility.Collapsed;
            foreach (var handle in _elementHandles) handle.Visibility = Visibility.Collapsed;
            return;
        }

        Rect rect = DesignRectToCanvas(layer, element.Rect);
        _elementBox.Visibility = Visibility.Visible;
        _elementBox.Width = Math.Max(0.5, rect.Width);
        _elementBox.Height = Math.Max(0.5, rect.Height);
        _elementBox.Stroke = ElementAccentBrush;
        _elementBox.StrokeThickness = stroke * 2;
        Panel.SetZIndex(_elementBox, 2000);
        Canvas.SetLeft(_elementBox, rect.X);
        Canvas.SetTop(_elementBox, rect.Y);

        var handles = SourceTransformEditor.Handles(
            new SourceTransform(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height)));
        for (int i = 0; i < _elementHandles.Count; i++)
        {
            Rectangle visual = _elementHandles[i];
            visual.Visibility = Visibility.Visible;
            visual.Width = handleSize;
            visual.Height = handleSize;
            visual.RadiusX = handleCorner;
            visual.RadiusY = handleCorner;
            visual.Fill = Brushes.White;
            visual.Stroke = ElementAccentBrush;
            visual.StrokeThickness = stroke;
            Panel.SetZIndex(visual, 2001);
            Canvas.SetLeft(visual, handles[i].X - handleSize / 2);
            Canvas.SetTop(visual, handles[i].Y - handleSize / 2);
        }
    }

    private void EnsureElementVisuals()
    {
        if (SelectionCanvas == null || _elementBox != null) return;

        _elementBox = new Rectangle { Fill = null, IsHitTestVisible = false, SnapsToDevicePixels = true };
        SelectionCanvas.Children.Add(_elementBox);

        for (int i = 0; i < 8; i++)
        {
            var handle = new Rectangle { Fill = Brushes.White, IsHitTestVisible = false };
            SelectionCanvas.Children.Add(handle);
            _elementHandles.Add(handle);
        }
    }

    private void EnsureVisuals(int boxCount)
    {
        if (SelectionCanvas == null) return;

        while (_boxes.Count < boxCount)
        {
            var box = new Rectangle { Fill = null, IsHitTestVisible = false, SnapsToDevicePixels = true };
            SelectionCanvas.Children.Add(box);
            _boxes.Add(box);

            for (int i = 0; i < 8; i++)
            {
                var handle = new Rectangle { Fill = Brushes.White, IsHitTestVisible = false };
                SelectionCanvas.Children.Add(handle);
                _handles.Add(handle);
            }
        }
    }

    private void UpdateSelectionText()
    {
        if (SelectionText == null) return;

        if (_elementSession.Selected is { } element)
        {
            SelectionText.Text = "元素：" + _elementSession.Caption();
            return;
        }

        if (_mapElementSession.Selected is { } mapElement)
        {
            SelectionText.Text = "元素：" + _mapElementSession.Caption();
            return;
        }

        SelectionText.Text = _session.Selected is { } selected
            ? OverlayEditor.Caption(selected)
            : "未选中图层（点画布上的图层或左侧列表行选中）";
    }

    // ================================================================ 画布交互

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point point = e.GetPosition(PreviewCanvas);
        bool forceLayer = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        HandlePointerDown(point.X, point.Y, forceLayer);
        PreviewCanvas.Focus();
        e.Handled = true;
    }

    /// <summary>
    /// 鼠标按下：
    /// <list type="number">
    ///   <item>选中 BpPanel 时，**子元素优先**（已选中元素的手柄 → 元素本体；命中优先级见
    ///         <see cref="BpElementEditSession.HitOrder"/>）；</item>
    ///   <item>否则走原有整层命中（选中层 8 个手柄优先 → ZIndex 从高到低）；</item>
    ///   <item>按住 **Ctrl** 强制整层拖动/缩放（避免大元素盖住整层手柄时无法调层）。</item>
    /// </list>
    /// </summary>
    private void HandlePointerDown(double canvasX, double canvasY, bool forceLayer = false)
    {
        if (_config == null) return;

        OverlayLayer? bp = _config.For(OverlayLayerKind.BpPanel);
        bool bpSelected = ReferenceEquals(_session.Selected, bp);
        if (!forceLayer && bpSelected && bp is { Visible: true })
        {
            (double designX, double designY) = CanvasToDesign(bp, canvasX, canvasY);
            BpElementHit? elementHit = _elementSession.Pick(bp, designX, designY, ElementHitRadius(bp));
            if (elementHit is { } child)
            {
                _main.OverlayRendererForProbe?.BeginInteractiveEdit();
                _elementSession.BeginDrag(bp, child.Kind, child.Handle, designX, designY);
                CapturePreviewMouse();
                RefreshSelectionVisuals();
                PaintRows();
                UpdateSelectionText();
                SetEditorStatus($"BpPanel 元素「{child.Kind.DisplayName()}」{DragVerb(child.Handle)}" +
                                $"（Ctrl+拖动 = 整层）");
                return;
            }
        }

        OverlayLayer? map = _config.For(OverlayLayerKind.MapPanel);
        bool mapSelected = ReferenceEquals(_session.Selected, map);
        if (!forceLayer && mapSelected && map is { Visible: true })
        {
            (double designX, double designY) = CanvasToDesign(map, canvasX, canvasY);
            MapElementHit? elementHit = _mapElementSession.Pick(map, designX, designY, ElementHitRadius(map));
            if (elementHit is { } child)
            {
                _main.OverlayRendererForProbe?.BeginInteractiveEdit();
                _mapElementSession.BeginDrag(map, child.Kind, child.Handle, designX, designY);
                CapturePreviewMouse();
                RefreshSelectionVisuals();
                PaintRows();
                UpdateSelectionText();
                SetEditorStatus($"MapPanel 元素「{child.Kind.DisplayName()}」{DragVerb(child.Handle)}" +
                                $"（Ctrl+拖动 = 整层）");
                return;
            }
        }

        double radius = OverlayEditor.HitRadius(PreviewScale());
        OverlayHit? hit = _session.Pick(_config, canvasX, canvasY, radius);
        if (hit is not { } target)
        {
            _session.Select(null);
            _elementSession.Clear();
            _mapElementSession.Clear();
            RefreshSelectionVisuals();
            PaintRows();
            UpdateSelectionText();
            return;
        }

        if (_elementSession.Layer != null && !ReferenceEquals(target.Layer, _elementSession.Layer))
            _elementSession.Clear();
        if (_mapElementSession.Layer != null && !ReferenceEquals(target.Layer, _mapElementSession.Layer))
            _mapElementSession.Clear();

        _main.OverlayRendererForProbe?.BeginInteractiveEdit();
        _session.BeginDrag(target.Layer, target.Handle, canvasX, canvasY);
        CapturePreviewMouse();

        RefreshSelectionVisuals();
        PaintRows();
        UpdateSelectionText();
    }

    /// <summary>只在窗口真的激活时抢鼠标捕获：自检的离屏窗口 CaptureMouse 会立刻丢捕获。</summary>
    private void CapturePreviewMouse()
    {
        Window? host = Window.GetWindow(PreviewCanvas);
        if (!_probePointerActive && !PreviewCanvas.IsMouseCaptured && (host == null || host.IsActive))
            PreviewCanvas.CaptureMouse();
    }

    private static string DragVerb(TransformHandle handle)
        => handle == TransformHandle.Body ? "移动" : "缩放";

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_elementSession.IsDragging && !_mapElementSession.IsDragging && !_session.IsDragging) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndActiveDrag();
            return;
        }

        Point point = e.GetPosition(PreviewCanvas);
        bool keepAspect = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool snap = (Keyboard.Modifiers & ModifierKeys.Alt) == 0;   // Alt = 临时关掉 16px 磁吸
        DragActiveTo(point.X, point.Y, keepAspect, snap);
        e.Handled = true;
    }

    /// <summary>把预览画布坐标喂给当前正在拖的会话（元素拖 / 整层拖共用一条路径）。</summary>
    private void DragActiveTo(double canvasX, double canvasY, bool keepAspect, bool snap)
    {
        if (_elementSession.IsDragging)
        {
            OverlayLayer? layer = _elementSession.DragLayer;
            if (layer == null) return;
            (double designX, double designY) = CanvasToDesign(layer, canvasX, canvasY);
            _elementSession.DragTo(designX, designY, keepAspect, snap);
            return;
        }

        if (_mapElementSession.IsDragging)
        {
            OverlayLayer? layer = _mapElementSession.DragLayer;
            if (layer == null) return;
            (double designX, double designY) = CanvasToDesign(layer, canvasX, canvasY);
            _mapElementSession.DragTo(designX, designY, keepAspect, snap);
            return;
        }

        if (_session.IsDragging) _session.DragTo(canvasX, canvasY, keepAspect, snap);
    }

    private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_elementSession.IsDragging && !_mapElementSession.IsDragging && !_session.IsDragging) return;
        EndActiveDrag();
        e.Handled = true;
    }

    private void OnPreviewLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_elementSession.IsDragging || _mapElementSession.IsDragging || _session.IsDragging) EndActiveDrag();
    }

    private void EndActiveDrag()
    {
        if (_elementSession.IsDragging) EndElementDrag();
        else if (_mapElementSession.IsDragging) EndMapElementDrag();
        else EndDrag();
    }

    /// <summary>结束拖动：关掉 DeferResize，再按最终尺寸重建一次 overlay 位图（拖动期间 0 次）。</summary>
    private void EndDrag()
    {
        if (!_session.IsDragging) return;

        _session.EndDrag();
        _main.OverlayRendererForProbe?.EndInteractiveEdit();
        if (PreviewCanvas != null && PreviewCanvas.IsMouseCaptured) PreviewCanvas.ReleaseMouseCapture();
        RefreshPreview();
        RefreshRows();
        NoteConfigChanged("拖动图层");
    }

    /// <summary>
    /// 结束子元素拖动：拖动期间 <c>DeferResize</c> 让 BpPanel 复用旧位图（0 次重建），
    /// 松手后恢复并按最终元素矩形重建 **1 次**。
    /// </summary>
    private void EndElementDrag()
    {
        if (!_elementSession.IsDragging) return;

        _elementSession.EndDrag();
        _main.OverlayRendererForProbe?.EndInteractiveEdit();
        if (PreviewCanvas != null && PreviewCanvas.IsMouseCaptured) PreviewCanvas.ReleaseMouseCapture();
        RefreshPreview();
        RefreshRows();
        NoteConfigChanged("拖动元素");
    }

    /// <summary>
    /// 结束 MapPanel 子元素拖动（1.0.69 P2）：拖动期间同样复用旧位图（0 次重建），
    /// 松手后恢复并按最终元素矩形重建 **1 次**。
    /// </summary>
    private void EndMapElementDrag()
    {
        if (!_mapElementSession.IsDragging) return;

        _mapElementSession.EndDrag();
        _main.OverlayRendererForProbe?.EndInteractiveEdit();
        if (PreviewCanvas != null && PreviewCanvas.IsMouseCaptured) PreviewCanvas.ReleaseMouseCapture();
        RefreshPreview();
        RefreshRows();
        NoteConfigChanged("拖动元素");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ApplyNudgeForKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>方向键微调：1px；Shift+方向 10px（选中元素时微调元素，否则微调整层；不走磁吸）。</summary>
    private bool ApplyNudgeForKey(Key key, ModifierKeys modifiers)
    {
        bool bpElement = _elementSession.Selected != null;
        bool mapElement = _mapElementSession.Selected != null;
        if (!bpElement && !mapElement && _session.Selected == null) return false;

        double step = (modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
        double dx = key switch { Key.Left => -step, Key.Right => step, _ => 0 };
        double dy = key switch { Key.Up => -step, Key.Down => step, _ => 0 };
        if (dx == 0 && dy == 0) return false;

        if (bpElement)
        {
            bool changed = false;
            RunBatch(() => changed = _elementSession.Nudge(dx, dy));
            return changed;
        }

        if (mapElement)
        {
            bool changed = false;
            RunBatch(() => changed = _mapElementSession.Nudge(dx, dy));
            return changed;
        }

        return _session.Nudge(dx, dy);
    }

    /// <summary>选中某一层（null = 取消选中）；选择框 / 行高亮 / 底部小字一起刷新。</summary>
    private void SelectLayer(OverlayLayer? layer)
    {
        _session.Select(layer);
        if (layer is not { Kind: OverlayLayerKind.BpPanel }) _elementSession.Clear();
        if (layer is not { Kind: OverlayLayerKind.MapPanel }) _mapElementSession.Clear();
        RefreshSelectionVisuals();
        PaintRows();
        UpdateSelectionText();
    }

    /// <summary>选中 BpPanel 的一个子元素（同时保证 BpPanel 整层是选中层）。</summary>
    private void SelectElement(BpElementKind kind)
    {
        OverlayLayer? bp = _config?.For(OverlayLayerKind.BpPanel);
        if (bp == null) return;

        _session.Select(bp);
        _elementSession.Select(bp, kind);
        _mapElementSession.Clear();
        RefreshSelectionVisuals();
        PaintRows();
        UpdateSelectionText();
        SetEditorStatus("BpPanel 元素：" + _elementSession.Caption());
    }

    /// <summary>选中 MapPanel 的一个子元素（同时保证 MapPanel 整层是选中层）。</summary>
    private void SelectMapElement(OverlayMapElementKind kind)
    {
        OverlayLayer? map = _config?.For(OverlayLayerKind.MapPanel);
        if (map == null) return;

        _session.Select(map);
        _mapElementSession.Select(map, kind);
        _elementSession.Clear();
        RefreshSelectionVisuals();
        PaintRows();
        UpdateSelectionText();
        SetEditorStatus("MapPanel 元素：" + _mapElementSession.Caption());
    }

    // ================================================================ 左侧图层列表（inline，不是 Popup）

    private void RefreshRows()
    {
        if (LayersPanel == null || _config == null) return;

        double offset = LayerScroll?.VerticalOffset ?? 0;
        LayersPanel.Children.Clear();
        _rows.Clear();
        _buttons.Clear();

        var ordered = _config.Layers
            .OrderByDescending(layer => layer.ZIndex)
            .ThenByDescending(layer => _config.Layers.IndexOf(layer))
            .ToList();

        foreach (var layer in ordered)
        {
            LayerRow row = BuildRow(layer);
            _rows.Add(row);
            LayersPanel.Children.Add(row.Root);
        }

        LayerCountText.Text = $"图层（{_config.Layers.Count}）";
        if (offset > 0 && LayerScroll != null) LayerScroll.ScrollToVerticalOffset(offset);
        RefreshBpElementRows();
        RefreshMapElementRows();
        PaintRows();
        UpdateSelectionText();
    }

    private LayerRow BuildRow(OverlayLayer layer)
    {
        var root = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = EditorChrome.Brush("EdBorderSoft", Brushes.DimGray),
            Padding = new Thickness(4, 4, 4, 4),
            Cursor = Cursors.Hand,
            Tag = layer,
        };
        root.MouseLeftButtonDown += (_, e) =>
        {
            SelectLayer(layer);
            if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) != null) return;
            e.Handled = true;
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var visible = new CheckBox
        {
            IsChecked = layer.Visible,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Tag = new OverlayEditorAction(layer, "visible"),
        };
        visible.SetResourceReference(StyleProperty, "EdCheckBox");
        visible.Click += OnVisibleClick;
        _buttons.Add(visible);
        Grid.SetColumn(visible, 0);
        top.Children.Add(visible);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 4, 0) };
        var name = new TextBlock
        {
            Text = layer.DisplayName,
            FontSize = (double)FindResource("EdFontCaption"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        name.SetResourceReference(StyleProperty, "EdTextBase");
        nameStack.Children.Add(name);

        var status = new TextBlock
        {
            Text = RowStatusText(layer),
            FontSize = (double)FindResource("EdFontMicro"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        status.SetResourceReference(StyleProperty, "EdDimText");
        nameStack.Children.Add(status);
        Grid.SetColumn(nameStack, 1);
        top.Children.Add(nameStack);

        var zButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        zButtons.Children.Add(RowButton("上移", layer, "up", OnZClick));
        zButtons.Children.Add(RowButton("下移", layer, "down", OnZClick));
        zButtons.Children.Add(RowButton("置顶", layer, "top", OnZClick));
        zButtons.Children.Add(RowButton("置底", layer, "bottom", OnZClick));
        Grid.SetColumn(zButtons, 2);
        top.Children.Add(zButtons);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var row = new LayerRow(layer, root, visible, name)
        {
            CoreLockText = layer.IsCore,
        };
        foreach (var button in zButtons.Children.OfType<Button>()) row.ZButtons.Add(button);

        // ---- 第二行：背景（核心层禁用 + 小字；非核心可上传 / 恢复默认；自定义层可删） ----
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(20, 3, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (layer.IsCore)
        {
            var upload = RowButton("上传背景", layer, "upload", OnUploadClick);
            upload.IsEnabled = false;
            actions.Children.Add(upload);
            row.Upload = upload;
            actions.Children.Add(MicroText("核心组件背景固定"));
        }
        else
        {
            var upload = RowButton(layer.IsCustom ? "更换图片" : "上传背景", layer, "upload", OnUploadClick);
            actions.Children.Add(upload);
            row.Upload = upload;

            if (layer.IsCustom)
            {
                var delete = RowButton("删除", layer, "delete", OnDeleteClick);
                actions.Children.Add(delete);
                row.Delete = delete;
            }
            else
            {
                var reset = RowButton("恢复默认", layer, "reset", OnResetClick);
                reset.IsEnabled = layer.ImagePath != null;
                actions.Children.Add(reset);
                row.HasReset = true;
            }

            actions.Children.Add(MicroText(RowImageText(layer)));
        }

        Grid.SetRow(actions, 1);
        grid.Children.Add(actions);

        // ---- 第三行：X / Y / W / H 数字输入（拖动之外的精确编辑方式） ----
        var numbers = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(20, 3, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        SourceTransform rect = layer.Transform.Normalized();
        numbers.Children.Add(MicroLabel("X"));
        numbers.Children.Add(NumberBox(layer, "x", rect.X));
        numbers.Children.Add(MicroLabel("Y"));
        numbers.Children.Add(NumberBox(layer, "y", rect.Y));
        numbers.Children.Add(MicroLabel("W"));
        numbers.Children.Add(NumberBox(layer, "w", rect.W));
        numbers.Children.Add(MicroLabel("H"));
        numbers.Children.Add(NumberBox(layer, "h", rect.H));
        row.Numbers = numbers.Children.OfType<TextBox>().ToArray();
        Grid.SetRow(numbers, 2);
        grid.Children.Add(numbers);

        // ---- 第四行（只有 BpPanel 有，且只在选中时显示）：队名字号「自动 / 28–48」 ----
        if (layer.Kind == OverlayLayerKind.BpPanel)
        {
            var teamNameSettings = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(20, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            var auto = new CheckBox
            {
                Content = "自动",
                IsChecked = layer.TeamNameFontSize == OverlayLayer.TeamNameFontAuto,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Focusable = false,
                Tag = layer,
            };
            auto.SetResourceReference(StyleProperty, "EdCheckBox");
            auto.Click += OnTeamNameAutoClick;
            _buttons.Add(auto);
            teamNameSettings.Children.Add(auto);

            teamNameSettings.Children.Add(MicroLabel("队名字号"));
            TextBox fontBox = EditorChrome.TextBox(
                layer.TeamNameFontSize > 0
                    ? layer.TeamNameFontSize.ToString(CultureInfo.InvariantCulture)
                    : "自动", 62);
            fontBox.Margin = new Thickness(0, 0, 6, 0);
            fontBox.IsEnabled = layer.TeamNameFontSize > 0;
            fontBox.Tag = layer;
            fontBox.LostFocus += OnTeamNameFontCommit;
            fontBox.KeyDown += OnTeamNameFontKeyDown;
            teamNameSettings.Children.Add(fontBox);
            teamNameSettings.Children.Add(MicroText("0/自动 · 固定 28–48"));

            Grid.SetRow(teamNameSettings, 3);
            grid.Children.Add(teamNameSettings);
            row.Settings = teamNameSettings;
            row.TeamNameAuto = auto;
            row.TeamNameBox = fontBox;
        }

        root.Child = grid;
        return row;
    }

    private static string RowStatusText(OverlayLayer layer)
        => $"z{layer.ZIndex} · {(layer.Visible ? "显示" : "隐藏")} · " +
           (layer.IsCore ? "核心组件" : layer.IsCustom ? "自定义图片" : "内置图层");

    private static string RowImageText(OverlayLayer layer)
    {
        if (layer.ImagePath == null) return "内置背景";
        string file = Path.GetFileName(layer.ImagePath.Replace('\\', '/'));
        return file.Length == 0 ? "自定义背景" : file;
    }

    private Button RowButton(string text, OverlayLayer layer, string action, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            Tag = new OverlayEditorAction(layer, action),
            Height = 20,
            Padding = new Thickness(5, 0, 5, 0),
            Margin = new Thickness(3, 0, 0, 0),
            FontSize = (double)FindResource("EdFontMicro"),
            Focusable = false,
        };
        button.SetResourceReference(StyleProperty, "EdBoButton");
        button.Click += handler;
        _buttons.Add(button);
        return button;
    }

    /// <summary>元素行里的一个小按钮（背景图片选择 / 清空；Tag = 元素本身）。</summary>
    private Button ElementActionButton(string text, IOverlayElement element, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            Tag = element,
            Height = 20,
            Padding = new Thickness(5, 0, 5, 0),
            Margin = new Thickness(3, 0, 0, 0),
            FontSize = (double)FindResource("EdFontMicro"),
            Focusable = false,
        };
        button.SetResourceReference(StyleProperty, "EdBoButton");
        button.Click += handler;
        _buttons.Add(button);
        return button;
    }

    private TextBlock MicroText(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = (double)FindResource("EdFontMicro"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150,
            IsHitTestVisible = false,
        };
        block.SetResourceReference(StyleProperty, "EdDimText");
        return block;
    }

    private TextBlock MicroLabel(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = (double)FindResource("EdFontMicro"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 3, 0),
            IsHitTestVisible = false,
        };
        block.SetResourceReference(StyleProperty, "EdDimText");
        return block;
    }

    private TextBox NumberBox(OverlayLayer layer, string axis, double value)
    {
        TextBox box = EditorChrome.TextBox(value.ToString("0.##", CultureInfo.InvariantCulture), 48);
        box.Margin = new Thickness(0, 0, 6, 0);
        box.Tag = new OverlayEditorNumber(layer, axis);
        box.LostFocus += OnNumberCommit;
        box.KeyDown += OnNumberKeyDown;
        return box;
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        for (var node = source; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T match) return match;
        }

        return null;
    }

    private void PaintRows()
    {
        bool bpSelected = _session.Selected is { Kind: OverlayLayerKind.BpPanel };
        if (BpElementCard != null)
            BpElementCard.Visibility = bpSelected ? Visibility.Visible : Visibility.Collapsed;

        bool mapSelected = _session.Selected is { Kind: OverlayLayerKind.MapPanel };
        if (MapElementCard != null)
            MapElementCard.Visibility = mapSelected ? Visibility.Visible : Visibility.Collapsed;

        foreach (var row in _rows)
        {
            bool selected = ReferenceEquals(row.Layer, _session.Selected);
            row.Root.Background = selected
                ? EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue)
                : Brushes.Transparent;
            row.Root.BorderBrush = selected
                ? EditorChrome.Brush("EdAccent", Brushes.SteelBlue)
                : EditorChrome.Brush("EdBorderSoft", Brushes.DimGray);
            row.VisibleToggle.IsChecked = row.Layer.Visible;
            if (row.Settings != null)
            {
                row.Settings.Visibility = selected && row.Layer.Kind == OverlayLayerKind.BpPanel
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        PaintElementRows();
    }

    private void PaintElementRows()
    {
        foreach (var row in _elementRows)
        {
            bool selected = _elementSession.SelectedKind == row.Element.Kind;
            row.Root.Background = selected
                ? EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue)
                : Brushes.Transparent;
            row.VisibleToggle.IsChecked = row.Element.Visible;
            if (row.FontBox != null && !row.FontBox.IsFocused)
            {
                row.FontBox.Text = row.Element.UsesDefaultFontSize
                    ? "默认"
                    : row.Element.FontSize.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }

        foreach (var row in _mapElementRows)
        {
            bool selected = _mapElementSession.SelectedKind == row.Element.Kind;
            row.Root.Background = selected
                ? EditorChrome.Brush("EdAccentDim", Brushes.SteelBlue)
                : Brushes.Transparent;
            row.VisibleToggle.IsChecked = row.Element.Visible;
            if (row.FontBox != null && !row.FontBox.IsFocused)
            {
                row.FontBox.Text = row.Element.UsesDefaultFontSize
                    ? "默认"
                    : row.Element.FontSize.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }
    }

    // ================================================================ 元素背景编辑（1.0.69 P2）

    /// <summary>
    /// 一行元素的**背景编辑器**（颜色 / 拉伸方式 / 图片选择 / 清空 / 当前文件名）。
    /// BpPanel 的 31 行与 MapPanel 的 11 行共用；所有修改都走产品同一条提交路径（先改模型，再重渲染 1 次）。
    /// </summary>
    private StackPanel BuildElementBackgroundPanel(IOverlayElement element, out ElementBackgroundControls controls)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(20, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        panel.Children.Add(MicroLabel("颜色"));
        TextBox colorBox = EditorChrome.TextBox(element.BackgroundColor, 72);
        colorBox.Margin = new Thickness(0, 0, 4, 0);
        colorBox.Tag = element;
        colorBox.LostFocus += OnElementBackgroundColorCommit;
        colorBox.KeyDown += OnElementBackgroundColorKeyDown;
        panel.Children.Add(colorBox);

        // 1.0.75 P3（用户要求「字体颜色也可以自定义」）：元素级字色；空 = 用默认色。
        // 只有渲染器真的会用到字色的元素才显示这一项（BP 的选手 ID、地图卡阵营字样、左侧「第X场」）。
        TextBox? textColorBox = null;
        if (SupportsTextColor(element))
        {
            panel.Children.Add(MicroLabel("字色"));
            textColorBox = EditorChrome.TextBox(element.TextColor, 72);
            textColorBox.Margin = new Thickness(0, 0, 4, 0);
            textColorBox.Tag = element;
            textColorBox.LostFocus += OnElementTextColorCommit;
            textColorBox.KeyDown += OnElementTextColorKeyDown;
            panel.Children.Add(textColorBox);
        }

        panel.Children.Add(MicroLabel("拉伸"));
        var stretch = new ComboBox
        {
            Width = 98,
            Height = 20,
            FontSize = (double)FindResource("EdFontMicro"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            Background = EditorChrome.Brush("EdTrack", Brushes.Black),
            Foreground = EditorChrome.Brush("EdText", Brushes.White),
            BorderBrush = EditorChrome.Brush("EdBorder", Brushes.DimGray),
            Focusable = false,
            Tag = element,
        };
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, EditorChrome.Brush("EdPanelBg", Brushes.Black)));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 1, 4, 1)));
        stretch.ItemContainerStyle = itemStyle;
        foreach (var option in OverlayBackgroundLabels.All) stretch.Items.Add(option.DisplayName());
        stretch.SelectedIndex = (int)element.BackgroundStretch;
        stretch.SelectionChanged += OnElementBackgroundStretchChanged;
        panel.Children.Add(stretch);

        Button choose = ElementActionButton("图片", element, OnElementBackgroundImageClick);
        panel.Children.Add(choose);

        Button clear = ElementActionButton("清空", element, OnElementBackgroundImageClearClick);
        clear.IsEnabled = !string.IsNullOrWhiteSpace(element.BackgroundImagePath);
        panel.Children.Add(clear);

        TextBlock imageText = MicroText(ElementImageCaption(element.BackgroundImagePath));
        imageText.MaxWidth = 78;
        imageText.Margin = new Thickness(4, 0, 0, 0);
        panel.Children.Add(imageText);

        controls = new ElementBackgroundControls(colorBox, textColorBox, imageText, choose, clear, stretch);
        return panel;
    }

    private void OnElementTextColorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitElementTextColor(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnElementTextColorCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitElementTextColor(box);
    }

    private void CommitElementTextColor(TextBox box)
    {
        if (box.Tag is not IOverlayElement element) return;

        string text = box.Text.Trim();
        string? color = null;
        if (text.Length > 0)
        {
            color = OverlayBackground.NormalizeColor(text);
            if (color == null)
            {
                SetEditorStatus("输入无效：元素字色填十六进制（如 #FF141414）或留空表示用默认色。");
                RefreshRows();
                return;
            }
        }

        string next = color ?? string.Empty;
        if (string.Equals(element.TextColor, next, StringComparison.Ordinal)) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.TextColor = next);
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」字色 → " +
                        $"{(next.Length == 0 ? "默认" : next)}" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private static string ElementScopeName(IOverlayElement element)
        => element is BpElement ? "BpPanel" : "MapPanel";

    /// <summary>
    /// 1.0.75 P3：这个元素的字色能不能自定义（渲染器真的会用到 <see cref="IOverlayElement.TextColor"/> 的元素）。
    /// BP：选手 ID 5 个（求生 4 + 监管 1）；地图 BP：9 张卡的阵营字样/图标 + 左侧「第X场」。
    /// </summary>
    private static bool SupportsTextColor(IOverlayElement element)
    {
        if (element is OverlayMapElement) return true;
        if (element is not BpElement bp) return false;

        return bp.Kind is BpElementKind.SurvivorId0 or BpElementKind.SurvivorId1
            or BpElementKind.SurvivorId2 or BpElementKind.SurvivorId3 or BpElementKind.HunterId;
    }

    private static string ElementImageCaption(string? path)
    {
        string name = OverlayBackground.FileName(path);
        return name.Length == 0 ? "无" : name;
    }

    private void OnElementBackgroundColorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitElementBackgroundColor(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnElementBackgroundColorCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitElementBackgroundColor(box);
    }

    private void CommitElementBackgroundColor(TextBox box)
    {
        if (box.Tag is not IOverlayElement element) return;

        string text = box.Text.Trim();
        string? color = null;
        if (text.Length > 0)
        {
            color = OverlayBackground.NormalizeColor(text);
            if (color == null)
            {
                SetEditorStatus("输入无效：元素背景颜色填十六进制（如 #66000000）或留空表示不加颜色背景。");
                RefreshRows();
                return;
            }
        }

        string next = color ?? string.Empty;
        if (string.Equals(element.BackgroundColor, next, StringComparison.Ordinal)) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.BackgroundColor = next);
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」背景颜色 → " +
                        $"{(next.Length == 0 ? "无" : next)}" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private void OnElementBackgroundImageClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: IOverlayElement element }) ChooseElementBackgroundImage(element);
    }

    private void ChooseElementBackgroundImage(IOverlayElement element)
    {
        string? file = PickImageFile();
        if (string.IsNullOrWhiteSpace(file)) return;

        string kindKey = element is BpElement ? "bpElement" : "mapElement";
        OverlayImageImportResult result = OverlayImages.Import(file, kindKey);
        if (!result.Ok || string.IsNullOrWhiteSpace(result.RelativePath))
        {
            SetEditorStatus("元素背景图片未更改：" + (result.Error ?? "未知原因"));
            return;
        }

        string relative = result.RelativePath!;
        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.BackgroundImagePath = relative);
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」背景图片 → {relative}" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private void OnElementBackgroundImageClearClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: IOverlayElement element }) return;
        if (string.IsNullOrWhiteSpace(element.BackgroundImagePath)) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.BackgroundImagePath = string.Empty);
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」背景图片已清空" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private void OnElementBackgroundStretchChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { Tag: IOverlayElement element } combo) return;
        int index = combo.SelectedIndex;
        if (index < 0 || index >= OverlayBackgroundLabels.All.Count) return;

        OverlayBackgroundStretch next = OverlayBackgroundLabels.All[index];
        if (element.BackgroundStretch == next) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.BackgroundStretch = next);
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」背景拉伸 → {next.DisplayName()}" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    // ================================================================ BpPanel 元素列表（1.0.43）

    /// <summary>
    /// 重建「BpPanel 元素」列表（31 行）：选中 BpPanel 时显示，可折叠、独立滚动。
    /// 每行 = 中文名 + 显隐 + X/Y/W/H + 字号（文字类）+ 背景（颜色 / 拉伸 / 图片）。
    /// 所有修改都走产品同一条提交路径。
    /// </summary>
    private void RefreshBpElementRows()
    {
        if (BpElementsPanel == null) return;

        double offset = BpElementScroll?.VerticalOffset ?? 0;
        BpElementsPanel.Children.Clear();
        _elementRows.Clear();

        OverlayLayer? bp = _config?.For(OverlayLayerKind.BpPanel);
        int count = BpElementLabels.All.Count;
        if (BpElementHeader != null) BpElementHeader.Text = $"BpPanel 元素（{count}）";
        if (bp == null) return;

        foreach (var kind in BpElementLabels.All)
        {
            BpElement element = bp.GetBpElement(kind);
            BpElementRow row = BuildBpElementRow(element);
            _elementRows.Add(row);
            BpElementsPanel.Children.Add(row.Root);
        }

        if (offset > 0 && BpElementScroll != null) BpElementScroll.ScrollToVerticalOffset(offset);
    }

    private BpElementRow BuildBpElementRow(BpElement element)
    {
        Rect rect = element.Rect;
        var root = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = EditorChrome.Brush("EdBorderSoft", Brushes.DimGray),
            Padding = new Thickness(2, 2, 2, 2),
            Cursor = Cursors.Hand,
            Tag = element,
        };
        root.MouseLeftButtonDown += (_, e) =>
        {
            SelectElement(element.Kind);
            e.Handled = true;
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var visible = new CheckBox
        {
            IsChecked = element.Visible,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Tag = element,
        };
        visible.SetResourceReference(StyleProperty, "EdCheckBox");
        visible.Click += OnBpElementVisibleClick;
        _buttons.Add(visible);
        Grid.SetColumn(visible, 0);
        top.Children.Add(visible);

        var name = new TextBlock
        {
            Text = element.Kind.DisplayName(),
            FontSize = (double)FindResource("EdFontMicro"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 4, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        name.SetResourceReference(StyleProperty, "EdTextBase");
        Grid.SetColumn(name, 1);
        top.Children.Add(name);

        TextBox? fontBox = null;
        if (element.Kind.IsText())
        {
            TextBlock fontLabel = MicroLabel("字号");
            fontLabel.Margin = new Thickness(0, 0, 3, 0);
            Grid.SetColumn(fontLabel, 2);
            top.Children.Add(fontLabel);

            fontBox = EditorChrome.TextBox(
                element.UsesDefaultFontSize ? "默认" : element.FontSize.ToString("0.##", CultureInfo.InvariantCulture), 46);
            fontBox.Margin = new Thickness(0, 0, 2, 0);
            fontBox.Tag = element;
            fontBox.LostFocus += OnBpElementFontCommit;
            fontBox.KeyDown += OnBpElementFontKeyDown;
            Grid.SetColumn(fontBox, 3);
            top.Children.Add(fontBox);
        }

        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var numbers = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(20, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        numbers.Children.Add(MicroLabel("X"));
        TextBox xBox = ElementNumberBox(element, "x", rect.X);
        numbers.Children.Add(xBox);
        numbers.Children.Add(MicroLabel("Y"));
        TextBox yBox = ElementNumberBox(element, "y", rect.Y);
        numbers.Children.Add(yBox);
        numbers.Children.Add(MicroLabel("W"));
        TextBox wBox = ElementNumberBox(element, "w", rect.Width);
        numbers.Children.Add(wBox);
        numbers.Children.Add(MicroLabel("H"));
        TextBox hBox = ElementNumberBox(element, "h", rect.Height);
        numbers.Children.Add(hBox);
        Grid.SetRow(numbers, 1);
        grid.Children.Add(numbers);

        StackPanel background = BuildElementBackgroundPanel(element, out ElementBackgroundControls backgroundControls);
        Grid.SetRow(background, 2);
        grid.Children.Add(background);

        root.Child = grid;
        return new BpElementRow(element, root, visible, fontBox, new[] { xBox, yBox, wBox, hBox },
            backgroundControls);
    }

    private TextBox ElementNumberBox(IOverlayElement element, string axis, double value)
    {
        TextBox box = EditorChrome.TextBox(value.ToString("0.##", CultureInfo.InvariantCulture), 52);
        box.Margin = new Thickness(0, 0, 4, 0);
        box.Tag = new ElementNumberTarget(element, axis);
        box.LostFocus += OnBpElementNumberCommit;
        box.KeyDown += OnBpElementNumberKeyDown;
        return box;
    }

    // ================================================================ MapPanel 元素列表（1.0.69 P2）

    /// <summary>
    /// 重建「地图 BP 元素」列表（11 行：9 张卡 + 2 个竖排标签）：选中 MapPanel 时显示，可折叠、独立滚动。
    /// 每行 = 中文名 + 显隐 + 字号 + X/Y/W/H + 背景（颜色 / 拉伸 / 图片 / 清空）。
    /// </summary>
    private void RefreshMapElementRows()
    {
        if (MapElementsPanel == null) return;

        double offset = MapElementScroll?.VerticalOffset ?? 0;
        MapElementsPanel.Children.Clear();
        _mapElementRows.Clear();

        OverlayLayer? map = _config?.For(OverlayLayerKind.MapPanel);
        int count = OverlayMapElementLabels.All.Count;
        if (MapElementHeader != null) MapElementHeader.Text = $"地图 BP 元素（{count}）";
        if (map == null) return;

        foreach (var kind in OverlayMapElementLabels.All)
        {
            OverlayMapElement element = map.GetMapElement(kind);
            MapElementRow row = BuildMapElementRow(element);
            _mapElementRows.Add(row);
            MapElementsPanel.Children.Add(row.Root);
        }

        if (offset > 0 && MapElementScroll != null) MapElementScroll.ScrollToVerticalOffset(offset);
    }

    private MapElementRow BuildMapElementRow(OverlayMapElement element)
    {
        Rect rect = element.Rect;
        var root = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = EditorChrome.Brush("EdBorderSoft", Brushes.DimGray),
            Padding = new Thickness(2, 2, 2, 2),
            Cursor = Cursors.Hand,
            Tag = element,
        };
        root.MouseLeftButtonDown += (_, e) =>
        {
            SelectMapElement(element.Kind);
            e.Handled = true;
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var visible = new CheckBox
        {
            IsChecked = element.Visible,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            Tag = element,
        };
        visible.SetResourceReference(StyleProperty, "EdCheckBox");
        visible.Click += OnBpElementVisibleClick;
        _buttons.Add(visible);
        Grid.SetColumn(visible, 0);
        top.Children.Add(visible);

        var name = new TextBlock
        {
            Text = element.Kind.DisplayName(),
            FontSize = (double)FindResource("EdFontMicro"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 4, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        name.SetResourceReference(StyleProperty, "EdTextBase");
        Grid.SetColumn(name, 1);
        top.Children.Add(name);

        TextBlock fontLabel = MicroLabel("字号");
        fontLabel.Margin = new Thickness(0, 0, 3, 0);
        Grid.SetColumn(fontLabel, 2);
        top.Children.Add(fontLabel);

        TextBox fontBox = EditorChrome.TextBox(
            element.UsesDefaultFontSize ? "默认" : element.FontSize.ToString("0.##", CultureInfo.InvariantCulture), 46);
        fontBox.Margin = new Thickness(0, 0, 2, 0);
        fontBox.Tag = element;
        fontBox.LostFocus += OnBpElementFontCommit;
        fontBox.KeyDown += OnBpElementFontKeyDown;
        Grid.SetColumn(fontBox, 3);
        top.Children.Add(fontBox);

        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var numbers = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(20, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        numbers.Children.Add(MicroLabel("X"));
        TextBox xBox = ElementNumberBox(element, "x", rect.X);
        numbers.Children.Add(xBox);
        numbers.Children.Add(MicroLabel("Y"));
        TextBox yBox = ElementNumberBox(element, "y", rect.Y);
        numbers.Children.Add(yBox);
        numbers.Children.Add(MicroLabel("W"));
        TextBox wBox = ElementNumberBox(element, "w", rect.Width);
        numbers.Children.Add(wBox);
        numbers.Children.Add(MicroLabel("H"));
        TextBox hBox = ElementNumberBox(element, "h", rect.Height);
        numbers.Children.Add(hBox);
        Grid.SetRow(numbers, 1);
        grid.Children.Add(numbers);

        StackPanel background = BuildElementBackgroundPanel(element, out ElementBackgroundControls backgroundControls);
        Grid.SetRow(background, 2);
        grid.Children.Add(background);

        root.Child = grid;
        return new MapElementRow(element, root, visible, fontBox, new[] { xBox, yBox, wBox, hBox },
            backgroundControls);
    }

    private void OnMapElementsCollapseClick(object sender, RoutedEventArgs e)
    {
        _mapElementsCollapsed = !_mapElementsCollapsed;
        if (MapElementScroll != null)
            MapElementScroll.Visibility = _mapElementsCollapsed ? Visibility.Collapsed : Visibility.Visible;
        if (MapElementCollapseButton != null)
            MapElementCollapseButton.Content = _mapElementsCollapsed ? "展开" : "收起";
    }

    private void UpdateSelectedMapElementNumbers()
    {
        MapElementRow? row = _mapElementRows.FirstOrDefault(item =>
            item.Element.Kind == _mapElementSession.SelectedKind);
        if (row == null || row.Numbers.Length != 4) return;

        Rect rect = row.Element.Rect;
        row.Numbers[0].Text = rect.X.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[1].Text = rect.Y.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[2].Text = rect.Width.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[3].Text = rect.Height.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateSelectionText();
    }

    private void OnBpElementsCollapseClick(object sender, RoutedEventArgs e)
    {
        _bpElementsCollapsed = !_bpElementsCollapsed;
        if (BpElementScroll != null)
            BpElementScroll.Visibility = _bpElementsCollapsed ? Visibility.Collapsed : Visibility.Visible;
        if (BpElementCollapseButton != null)
            BpElementCollapseButton.Content = _bpElementsCollapsed ? "展开" : "收起";
    }

    private void OnBpElementVisibleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: IOverlayElement element } checkBox) return;

        bool visible = checkBox.IsChecked == true;
        if (element.Visible == visible) return;
        element.Visible = visible;
        SetEditorStatus($"{ElementScopeName(element)} 元素「{element.DisplayName}」{(visible ? "已显示" : "已隐藏")}");
        PaintElementRows();
    }

    private void OnBpElementNumberKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitBpElementNumber(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnBpElementNumberCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitBpElementNumber(box);
    }

    private void CommitBpElementNumber(TextBox box)
    {
        if (box.Tag is not ElementNumberTarget target) return;
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            SetEditorStatus("输入无效：元素的 X / Y / W / H 只接受数字。");
            RefreshRows();
            return;
        }

        Rect rect = target.Element.Rect;
        Rect next = target.Axis switch
        {
            "x" => new Rect(value, rect.Y, rect.Width, rect.Height),
            "y" => new Rect(rect.X, value, rect.Width, rect.Height),
            "w" => new Rect(rect.X, rect.Y, Math.Max(1, value), rect.Height),
            "h" => new Rect(rect.X, rect.Y, rect.Width, Math.Max(1, value)),
            _ => rect,
        };
        if (next == rect) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => target.Element.Rect = next);
        SetEditorStatus($"{ElementScopeName(target.Element)} 元素「{target.Element.DisplayName}」→ " +
                        $"{next.X:0.##},{next.Y:0.##} {next.Width:0.##}×{next.Height:0.##}" +
                        $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private void OnBpElementFontKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitBpElementFont(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnBpElementFontCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitBpElementFont(box);
    }

    private void CommitBpElementFont(TextBox box)
    {
        if (box.Tag is not IOverlayElement element) return;

        string text = box.Text.Trim();
        double value = 0;
        if (text.Length > 0 && !text.Equals("默认", StringComparison.Ordinal)
                            && !text.Equals("自动", StringComparison.Ordinal))
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || !double.IsFinite(value) || value < 0 || value > 300)
            {
                SetEditorStatus("输入无效：元素字号填「默认」或 0–300 的数字。");
                RefreshRows();
                return;
            }
        }

        if (Math.Abs(element.FontSize - value) < 1e-9) return;

        int rendersBefore = RenderCountForProbe;
        RunBatch(() => element.FontSize = value);
        SetEditorStatus(value <= 0
            ? $"{ElementScopeName(element)} 元素「{element.DisplayName}」字号 = 默认"
            : $"{ElementScopeName(element)} 元素「{element.DisplayName}」字号 = {value:0.##}" +
              $"（重渲染 {RenderCountForProbe - rendersBefore} 次）");
    }

    private void UpdateSelectedElementNumbers()
    {
        BpElementRow? row = _elementRows.FirstOrDefault(item =>
            item.Element.Kind == _elementSession.SelectedKind);
        if (row == null || row.Numbers.Length != 4) return;

        Rect rect = row.Element.Rect;
        row.Numbers[0].Text = rect.X.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[1].Text = rect.Y.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[2].Text = rect.Width.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[3].Text = rect.Height.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateSelectionText();
    }

    // ================================================================ 坐标换算（元素配置 ↔ 预览画布）

    /// <summary>
    /// 元素设计稿的尺寸：BpPanel = 1920×1080；MapPanel = 1920×220（见 <see cref="OverlayMapV2Layout"/>）。
    /// </summary>
    private static (double Width, double Height) DesignSize(OverlayLayerKind kind)
        => kind == OverlayLayerKind.MapPanel
            ? (OverlayMapV2Layout.DesignWidth, OverlayMapV2Layout.DesignHeight)
            : (OverlayBpLayout.DesignWidth, OverlayBpLayout.DesignHeight);

    /// <summary>
    /// 元素矩形（设计稿）→ 预览画布坐标：先经 <see cref="OverlayCanvasMapper"/> 映射到
    /// 图层位图，再按整层的 transform 放到画布上（默认整层 0,0,1920,1080 / 0,860,1920,220 → 恒等）。
    /// </summary>
    private static Rect DesignRectToCanvas(OverlayLayer layer, Rect design)
    {
        SourceTransform transform = layer.Transform.Normalized();
        int width = Math.Clamp((int)Math.Round(transform.W), 1, 8192);
        int height = Math.Clamp((int)Math.Round(transform.H), 1, 8192);
        (double designWidth, double designHeight) = DesignSize(layer.Kind);
        OverlayCanvasMapper mapper = OverlayCanvasMapper.For(width, height, designWidth, designHeight);
        Rect mapped = mapper.Map(design);
        double scaleX = transform.W / width;
        double scaleY = transform.H / height;
        return new Rect(transform.X + mapped.X * scaleX, transform.Y + mapped.Y * scaleY,
            mapped.Width * scaleX, mapped.Height * scaleY);
    }

    /// <summary>预览画布坐标 → 元素设计稿坐标（<see cref="DesignRectToCanvas"/> 的逆运算）。</summary>
    private static (double X, double Y) CanvasToDesign(OverlayLayer layer, double canvasX, double canvasY)
    {
        SourceTransform transform = layer.Transform.Normalized();
        int width = Math.Clamp((int)Math.Round(transform.W), 1, 8192);
        int height = Math.Clamp((int)Math.Round(transform.H), 1, 8192);
        double localX = (canvasX - transform.X) / Math.Max(1, transform.W) * width;
        double localY = (canvasY - transform.Y) / Math.Max(1, transform.H) * height;
        (double designWidth, double designHeight) = DesignSize(layer.Kind);
        OverlayCanvasMapper mapper = OverlayCanvasMapper.For(width, height, designWidth, designHeight);
        double scale = mapper.Scale > 0 ? mapper.Scale : 1;
        return ((localX - mapper.OffsetX) / scale, (localY - mapper.OffsetY) / scale);
    }

    /// <summary>元素手柄的命中半径（设计稿坐标；按预览比例与整层缩放换算）。</summary>
    private double ElementHitRadius(OverlayLayer layer)
    {
        double preview = PreviewScale();
        if (!(preview > 0)) preview = 1;
        SourceTransform transform = layer.Transform.Normalized();
        int width = Math.Clamp((int)Math.Round(transform.W), 1, 8192);
        (double designWidth, _) = DesignSize(layer.Kind);
        double layerScale = width / designWidth;
        if (!(layerScale > 0)) layerScale = 1;
        return OverlayEditor.HitRadius(preview) / layerScale;
    }

    private void UpdateSelectedNumbers()
    {
        LayerRow? row = _rows.FirstOrDefault(item => ReferenceEquals(item.Layer, _session.Selected));
        if (row == null || row.Numbers.Length != 4) return;

        SourceTransform rect = row.Layer.Transform.Normalized();
        row.Numbers[0].Text = rect.X.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[1].Text = rect.Y.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[2].Text = rect.W.ToString("0.##", CultureInfo.InvariantCulture);
        row.Numbers[3].Text = rect.H.ToString("0.##", CultureInfo.InvariantCulture);
    }

    // ================================================================ 队名字号（BpPanel 专用）

    private void OnTeamNameAutoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: OverlayLayer layer }) return;
        ApplyTeamNameFontAuto(layer, autoIsChecked: ((CheckBox)sender).IsChecked == true);
    }

    private void ApplyTeamNameFontAuto(OverlayLayer layer, bool autoIsChecked)
    {
        int next = autoIsChecked
            ? OverlayLayer.TeamNameFontAuto
            : (layer.TeamNameFontSize > 0
                ? layer.TeamNameFontSize
                : OverlayLayer.TeamNameFontDefaultFixed);
        if (layer.TeamNameFontSize == next) return;

        RunBatch(() => layer.TeamNameFontSize = next);
        SetEditorStatus(next == OverlayLayer.TeamNameFontAuto
            ? $"overlay：{layer.DisplayName} 队名字号 = 自动（28–48 内按 180px 实测取最大）"
            : $"overlay：{layer.DisplayName} 队名字号 = 固定 {next}");
    }

    private void OnTeamNameFontKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitTeamNameFontSize(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnTeamNameFontCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitTeamNameFontSize(box);
    }

    private void CommitTeamNameFontSize(TextBox box)
    {
        if (box.Tag is not OverlayLayer layer || layer.Kind != OverlayLayerKind.BpPanel) return;

        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            || value < 0)
        {
            SetEditorStatus("输入无效：队名字号填 0（自动）或 28–48 的整数。");
            RefreshRows();
            return;
        }

        int next = OverlayLayer.NormalizeTeamNameFontSize(value);
        if (layer.TeamNameFontSize == next)
        {
            SetEditorStatus($"overlay：{layer.DisplayName} 队名字号已经是 {(next == 0 ? "自动" : next.ToString(CultureInfo.InvariantCulture))}");
            return;
        }

        RunBatch(() => layer.TeamNameFontSize = next);
        SetEditorStatus(next == OverlayLayer.TeamNameFontAuto
            ? $"overlay：{layer.DisplayName} 队名字号 = 自动"
            : $"overlay：{layer.DisplayName} 队名字号 = 固定 {next}");
    }

    // ================================================================ 行操作

    private void OnVisibleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: OverlayEditorAction action }) return;
        action.Layer.Visible = !action.Layer.Visible;
        SetEditorStatus($"overlay：{action.Layer.DisplayName} {(action.Layer.Visible ? "已显示" : "已隐藏")}");
    }

    private void OnZClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OverlayEditorAction action }) return;

        OverlayZMove? move = action.Action switch
        {
            "up" => OverlayZMove.Up,
            "down" => OverlayZMove.Down,
            "top" => OverlayZMove.Top,
            "bottom" => OverlayZMove.Bottom,
            _ => null,
        };
        if (move is not { } target || _config == null) return;

        bool changed = false;
        RunBatch(() => changed = OverlayEditor.MoveZ(_config, action.Layer, target));
        SetEditorStatus(changed
            ? $"overlay：{action.Layer.DisplayName} → z{action.Layer.ZIndex}"
            : $"overlay：{action.Layer.DisplayName} 已经在{(target is OverlayZMove.Top or OverlayZMove.Up ? "最上" : "最下")}层");
    }

    private void OnUploadClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OverlayEditorAction action }) return;

        if (action.Layer.IsCore)
        {
            SetEditorStatus($"核心组件背景固定，不能更换（{action.Layer.DisplayName}）。");
            return;
        }

        string? file = PickImageFile();
        if (string.IsNullOrWhiteSpace(file)) return;
        ApplyBackground(action.Layer, file);
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OverlayEditorAction action }) return;
        ResetBackground(action.Layer);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OverlayEditorAction action }) return;
        DeleteLayer(action.Layer);
    }

    private void OnAddImageLayerClick(object sender, RoutedEventArgs e)
    {
        string? file = PickImageFile();
        if (string.IsNullOrWhiteSpace(file)) return;
        AddImageLayer(file);
    }

    private string? PickImageFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择控件图片",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.bmp|所有文件|*.*",
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>“+ 添加图片层”的产品实现（对话框之后调它；自检也走这里）。</summary>
    internal OverlayLayer? AddImageLayer(string sourcePath)
    {
        OverlayLayer? added = null;
        RunBatch(() => added = _main.AddCustomOverlayLayerFromFile(sourcePath));
        if (added != null)
        {
            SelectLayer(added);
            SetEditorStatus($"已添加图片层「{added.DisplayName}」→ {added.ImagePath}");
        }
        else
        {
            SetEditorStatus(_main.StatusMessage);
        }

        return added;
    }

    /// <summary>上传背景 / 更换图片的产品实现（对话框之后调它；自检也走这里）。</summary>
    internal bool ApplyBackground(OverlayLayer layer, string sourcePath)
    {
        bool ok = false;
        RunBatch(() => ok = _main.ApplyOverlayImageToLayer(layer, sourcePath));
        SetEditorStatus(ok
            ? $"overlay：{(layer.IsCustom ? "图片" : "背景")}已更换 → {layer.ImagePath}"
            : _main.StatusMessage);
        return ok;
    }

    /// <summary>恢复默认背景（清引用、回落内置皮肤；不删文件）。</summary>
    internal bool ResetBackground(OverlayLayer layer)
    {
        bool ok = false;
        RunBatch(() => ok = _main.ResetOverlayImage(layer));
        SetEditorStatus(ok ? $"overlay：{layer.DisplayName} 已恢复内置背景" : _main.StatusMessage);
        return ok;
    }

    /// <summary>删除自定义图片层（内置层拒绝；图片文件保留）。</summary>
    internal bool DeleteLayer(OverlayLayer layer)
    {
        bool ok = false;
        RunBatch(() => ok = _main.DeleteCustomOverlayLayer(layer));
        if (ok)
        {
            if (ReferenceEquals(_session.Selected, layer)) _session.Select(null);
            PaintRows();
            SetEditorStatus($"overlay：已删除自定义图层「{layer.DisplayName}」（图片文件保留）");
        }
        else
        {
            SetEditorStatus(_main.StatusMessage);
        }

        return ok;
    }

    private void OnNumberKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            CommitNumber(box);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshRows();
            e.Handled = true;
        }
    }

    private void OnNumberCommit(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitNumber(box);
    }

    private void CommitNumber(TextBox box)
    {
        if (box.Tag is not OverlayEditorNumber target) return;
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            SetEditorStatus("输入无效：X / Y / W / H 只接受数字。");
            RefreshRows();
            return;
        }

        SourceTransform rect = target.Layer.Transform.Normalized();
        SourceTransform next = target.Axis switch
        {
            "x" => rect with { X = value },
            "y" => rect with { Y = value },
            "w" => rect with { W = Math.Max(1, value) },
            "h" => rect with { H = Math.Max(1, value) },
            _ => rect,
        };

        if (next == target.Layer.Transform) return;
        RunBatch(() => target.Layer.Transform = next);
        SetEditorStatus($"overlay：{target.Layer.DisplayName} → {next}");
    }

    // ================================================================ 导出 / 导入 overlay 包（1.0.74）

    private void OnExportBundleClick(object sender, RoutedEventArgs e)
    {
        if (_config == null) return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出控件包（含图片文件）",
            Filter = "overlay 包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            FileName = OverlayBundle.SuggestFileName(),
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
        };

        bool? accepted;
        try
        {
            accepted = dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            SetEditorStatus("打开导出对话框失败：" + ex.Message);
            return;
        }

        if (accepted != true) return;
        ApplyBundleExportResult(OverlayBundle.Export(_config, dialog.FileName));
    }

    private void OnImportBundleClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入控件包（含图片文件）",
            Filter = "overlay 包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        bool? accepted;
        try
        {
            accepted = dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            SetEditorStatus("打开导入对话框失败：" + ex.Message);
            return;
        }

        if (accepted != true) return;
        ApplyBundleImportResult(OverlayBundle.Import(dialog.FileName));
    }

    /// <summary>把导出结果显示到状态栏（自检直接调这个，绕开系统文件对话框）。</summary>
    internal OverlayBundleResult ApplyBundleExportResult(OverlayBundleResult result)
    {
        SetEditorStatus(result.Ok ? "overlay 包：" + result.Message : "导出 overlay 失败：" + result.Message);
        return result;
    }

    /// <summary>
    /// 把导入结果灌进当前配置（自检 / 产品共用）：包里的 overlay 段替换整个 overlay 配置，
    /// 并在撤回栈里记一步「导入 overlay 包」——用户按 Ctrl+Z 能回到导入前的整套布局。
    /// </summary>
    internal OverlayBundleImportResult ApplyBundleImportResult(OverlayBundleImportResult result)
    {
        if (!result.Ok || result.Overlay is not { } overlay)
        {
            SetEditorStatus("导入 overlay 失败：" + result.Message);
            return result;
        }

        if (_config == null) return result;

        JsonElement before = _config.ToJsonElement();
        RestoreConfig(overlay);
        JsonElement after = _config.ToJsonElement();
        if (before.GetRawText() != after.GetRawText())
        {
            _undoSteps.Add(new UndoStep("导入 overlay 包", before));
            if (_undoSteps.Count > UndoLimit) _undoSteps.RemoveAt(0);
            _redoSteps.Clear();
            UpdateUndoButtons();
        }

        _lastConfigJson = after;
        SetEditorStatus("已导入：" + result.Message);
        return result;
    }

    internal OverlayBundleResult ExportBundleForProbe(string path) => OverlayBundle.Export(_config, path);

    internal OverlayBundleImportResult ImportBundleForProbe(string path) => ApplyBundleImportResult(OverlayBundle.Import(path));

    // ================================================================ 保存 / 关闭

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveProject("已保存");

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void SaveProject(string prefix)
    {
        _main.SaveProject();
        SetEditorStatus(prefix + " · " + _main.StatusMessage);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // 拖动中途关窗：先结束交互态，避免共享的 OverlayRenderer 一直停在 DeferResize。
        if (_session.IsDragging) EndDrag();
        if (_elementSession.IsDragging) EndElementDrag();
        if (_mapElementSession.IsDragging) EndMapElementDrag();
        // 与主窗口关窗保存同一策略：AutoSaveOnClose=false 只用于自检 / 截图，不写用户工程。
        if (_main.AutoSaveOnClose) SaveProject("关闭时已保存");
    }

    private void SetEditorStatus(string text)
    {
        if (EditorStatusText != null) EditorStatusText.Text = text;
    }

    // ================================================================ 探针 / 自检钩子

    /// <summary>点击某一行某动作的按钮 / 显隐开关（走产品同一条 Click 路径）。</summary>
    internal ButtonBase? LayerButtonForProbe(string layerId, string action)
        => _buttons.FirstOrDefault(button =>
            button.Tag is OverlayEditorAction tag
            && string.Equals(tag.Layer.Id, layerId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(tag.Action, action, StringComparison.OrdinalIgnoreCase));

    internal bool ClickLayerButtonForProbe(string layerId, string action)
    {
        ButtonBase? button = LayerButtonForProbe(layerId, action);
        if (button == null) return false;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return true;
    }

    /// <summary>
    /// 每行的实测状态：名称 / 显隐开关 / 4 个 Z 序按钮 / 上传是否可点 / 是否有「核心组件背景固定」
    /// 小字 / 是否有恢复默认 / 是否有删除 / 是否选中。
    /// </summary>
    internal IReadOnlyList<(string Id, string Name, bool HasVisibleToggle, int ZButtons, bool UploadEnabled,
        bool CoreLockText, bool HasReset, bool HasDelete, bool Selected)> LayerRowsForProbe
        => _rows.Select(row => (
            row.Layer.Id,
            row.NameText.Text,
            true,
            row.ZButtons.Count,
            row.Upload?.IsEnabled ?? false,
            row.CoreLockText,
            row.HasReset,
            row.Delete != null,
            ReferenceEquals(_session.Selected, row.Layer))).ToList();

    internal int LayerRowCountForProbe => _rows.Count;

    // ---- 1.0.39 队名字号设置探针（走产品里同一条 Click / Commit 路径） ----
    internal bool BpTeamNameFontSettingsVisibleForProbe
    {
        get
        {
            LayerRow? row = _rows.FirstOrDefault(item => item.Layer.Kind == OverlayLayerKind.BpPanel);
            return row?.Settings is { Visibility: Visibility.Visible };
        }
    }

    internal CheckBox? BpTeamNameAutoCheckForProbe
        => _rows.FirstOrDefault(item => item.Layer.Kind == OverlayLayerKind.BpPanel)?.TeamNameAuto;

    internal TextBox? BpTeamNameFontBoxForProbe
        => _rows.FirstOrDefault(item => item.Layer.Kind == OverlayLayerKind.BpPanel)?.TeamNameBox;

    internal FrameworkElement? BpTeamNameSettingsForProbe
        => _rows.FirstOrDefault(item => item.Layer.Kind == OverlayLayerKind.BpPanel)?.Settings;

    internal bool CommitBpTeamNameFontForProbe()
    {
        TextBox? box = BpTeamNameFontBoxForProbe;
        if (box == null) return false;
        CommitTeamNameFontSize(box);
        return true;
    }

    internal bool SetBpTeamNameAutoForProbe(bool auto)
    {
        LayerRow? row = _rows.FirstOrDefault(item => item.Layer.Kind == OverlayLayerKind.BpPanel);
        if (row == null) return false;
        row.TeamNameAuto!.IsChecked = auto;
        ApplyTeamNameFontAuto(row.Layer, auto);
        return true;
    }

    // ---- 1.0.43 BpPanel 元素列表 / 子元素预览探针（走产品里同一条提交 / 拖动路径） ----

    internal FrameworkElement BpElementCardForProbe => BpElementCard;

    internal int BpElementRowCountForProbe => _elementRows.Count;

    internal BpElementKind? SelectedBpElementForProbe => _elementSession.SelectedKind;

    internal string BpElementCaptionForProbe => _elementSession.Caption();

    internal BpElement? SelectedBpElementObjectForProbe => _elementSession.Selected;

    internal bool BpElementSessionDraggingForProbe => _elementSession.IsDragging;

    internal IReadOnlyList<(BpElementKind Kind, string Name, double X, double Y, double W, double H,
        double FontSize, bool Visible, bool Selected)> BpElementRowsForProbe
        => _elementRows.Select(row => (
            row.Element.Kind,
            row.Element.Kind.DisplayName(),
            row.Element.Rect.X,
            row.Element.Rect.Y,
            row.Element.Rect.Width,
            row.Element.Rect.Height,
            row.Element.FontSize,
            row.Element.Visible,
            _elementSession.SelectedKind == row.Element.Kind)).ToList();

    internal BpElementKind[] BpElementKindsForProbe => _elementRows.Select(row => row.Element.Kind).ToArray();

    internal bool SelectBpElementForProbe(BpElementKind kind)
    {
        SelectElement(kind);
        return _elementSession.SelectedKind == kind;
    }

    internal TextBox? BpElementNumberBoxForProbe(BpElementKind kind, string axis)
    {
        BpElementRow? row = _elementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row == null) return null;
        int index = axis.ToLowerInvariant() switch { "x" => 0, "y" => 1, "w" => 2, "h" => 3, _ => -1 };
        return index < 0 ? null : row.Numbers[index];
    }

    internal bool CommitBpElementNumberForProbe(BpElementKind kind, string axis, double value)
    {
        TextBox? box = BpElementNumberBoxForProbe(kind, axis);
        if (box == null) return false;
        box.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        CommitBpElementNumber(box);
        return true;
    }

    internal bool CommitBpElementFontForProbe(BpElementKind kind, double value)
    {
        BpElementRow? row = _elementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row?.FontBox == null) return false;
        row.FontBox.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        CommitBpElementFont(row.FontBox);
        return true;
    }

    internal bool SetBpElementVisibleForProbe(BpElementKind kind, bool visible)
    {
        BpElementRow? row = _elementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row == null) return false;
        if (row.Element.Visible != visible)
        {
            row.VisibleToggle.IsChecked = visible;
            row.VisibleToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        return row.Element.Visible == visible;
    }

    internal BpElementKind? PointerDownBpElementForProbe(double canvasX, double canvasY, bool forceLayer = false)
    {
        PointerDownForProbe(canvasX, canvasY, forceLayer);
        return _elementSession.SelectedKind;
    }

    internal int BpElementHandleCountForProbe
        => _elementHandles.Count(handle => handle.Visibility == Visibility.Visible);

    internal Color? SelectedElementStrokeForProbe
        => (_elementBox?.Stroke as SolidColorBrush)?.Color;

    internal double SelectedElementHandleScreenSizeForProbe
        => _elementHandles.Count > 0 && _elementHandles[0].Visibility == Visibility.Visible
            ? _elementHandles[0].Width * PreviewScale()
            : 0;

    internal bool ClickBpElementCollapseForProbe()
    {
        if (BpElementCollapseButton == null) return false;
        BpElementCollapseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return BpElementScroll != null && BpElementScroll.Visibility == Visibility.Collapsed;
    }

    // ---- 1.0.69 P2 MapPanel 元素列表 / 子元素预览探针（走产品里同一条提交 / 拖动路径） ----

    internal FrameworkElement MapElementCardForProbe => MapElementCard;

    internal int MapElementRowCountForProbe => _mapElementRows.Count;

    internal OverlayMapElementKind? SelectedMapElementForProbe => _mapElementSession.SelectedKind;

    internal string MapElementCaptionForProbe => _mapElementSession.Caption();

    internal OverlayMapElement? SelectedMapElementObjectForProbe => _mapElementSession.Selected;

    internal bool MapElementSessionDraggingForProbe => _mapElementSession.IsDragging;

    internal IReadOnlyList<(OverlayMapElementKind Kind, string Name, double X, double Y, double W, double H,
        double FontSize, bool Visible, bool Selected, string BackgroundColor, string BackgroundImage,
        OverlayBackgroundStretch BackgroundStretch)> MapElementRowsForProbe
        => _mapElementRows.Select(row => (
            row.Element.Kind,
            row.Element.Kind.DisplayName(),
            row.Element.Rect.X,
            row.Element.Rect.Y,
            row.Element.Rect.Width,
            row.Element.Rect.Height,
            row.Element.FontSize,
            row.Element.Visible,
            _mapElementSession.SelectedKind == row.Element.Kind,
            row.Element.BackgroundColor,
            row.Element.BackgroundImagePath,
            row.Element.BackgroundStretch)).ToList();

    internal OverlayMapElementKind[] MapElementKindsForProbe
        => _mapElementRows.Select(row => row.Element.Kind).ToArray();

    internal bool SelectMapElementForProbe(OverlayMapElementKind kind)
    {
        SelectMapElement(kind);
        return _mapElementSession.SelectedKind == kind;
    }

    internal TextBox? MapElementNumberBoxForProbe(OverlayMapElementKind kind, string axis)
    {
        MapElementRow? row = _mapElementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row == null) return null;
        int index = axis.ToLowerInvariant() switch { "x" => 0, "y" => 1, "w" => 2, "h" => 3, _ => -1 };
        return index < 0 ? null : row.Numbers[index];
    }

    internal bool CommitMapElementNumberForProbe(OverlayMapElementKind kind, string axis, double value)
    {
        TextBox? box = MapElementNumberBoxForProbe(kind, axis);
        if (box == null) return false;
        box.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        CommitBpElementNumber(box);
        return true;
    }

    internal bool CommitMapElementFontForProbe(OverlayMapElementKind kind, double value)
    {
        MapElementRow? row = _mapElementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row?.FontBox == null) return false;
        row.FontBox.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        CommitBpElementFont(row.FontBox);
        return true;
    }

    internal bool SetMapElementVisibleForProbe(OverlayMapElementKind kind, bool visible)
    {
        MapElementRow? row = _mapElementRows.FirstOrDefault(item => item.Element.Kind == kind);
        if (row == null) return false;
        if (row.Element.Visible != visible)
        {
            row.VisibleToggle.IsChecked = visible;
            row.VisibleToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        return row.Element.Visible == visible;
    }

    internal OverlayMapElementKind? PointerDownMapElementForProbe(double canvasX, double canvasY,
        bool forceLayer = false)
    {
        PointerDownForProbe(canvasX, canvasY, forceLayer);
        return _mapElementSession.SelectedKind;
    }

    internal bool ClickMapElementCollapseForProbe()
    {
        if (MapElementCollapseButton == null) return false;
        MapElementCollapseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return MapElementScroll != null && MapElementScroll.Visibility == Visibility.Collapsed;
    }

    // ---- 1.0.69 P2 元素背景探针（颜色 / 路径 / 拉伸 + 渲染出来的背景 run） ----

    /// <summary>按元素 JSON 键（如 <c>totalScoreLeft</c> / <c>mapCard0</c>）找回元素（Bp 与 Map 都查）。</summary>
    private IOverlayElement? FindElementForProbe(string? elementKey)
    {
        if (string.IsNullOrWhiteSpace(elementKey)) return null;

        OverlayLayer? bp = _config?.For(OverlayLayerKind.BpPanel);
        if (bp != null)
        {
            foreach (var kind in BpElementLabels.All)
            {
                if (kind.JsonName().Equals(elementKey, StringComparison.OrdinalIgnoreCase))
                    return bp.GetBpElement(kind);
            }
        }

        OverlayLayer? map = _config?.For(OverlayLayerKind.MapPanel);
        if (map != null)
        {
            foreach (var kind in OverlayMapElementLabels.All)
            {
                if (kind.JsonName().Equals(elementKey, StringComparison.OrdinalIgnoreCase))
                    return map.GetMapElement(kind);
            }
        }

        return null;
    }

    internal (string Color, string ImagePath, OverlayBackgroundStretch Stretch)? ElementBackgroundForProbe(
        string elementKey)
    {
        IOverlayElement? element = FindElementForProbe(elementKey);
        if (element == null) return null;
        return (element.BackgroundColor, element.BackgroundImagePath, element.BackgroundStretch);
    }

    internal bool SetElementBackgroundForProbe(string elementKey, string? color, string? imagePath,
        OverlayBackgroundStretch? stretch = null)
    {
        IOverlayElement? element = FindElementForProbe(elementKey);
        if (element == null) return false;

        RunBatch(() =>
        {
            element.BackgroundColor = color ?? string.Empty;
            element.BackgroundImagePath = imagePath ?? string.Empty;
            if (stretch is { } value) element.BackgroundStretch = value;
        });
        return true;
    }

    /// <summary>最近一次渲染里某层的元素背景 run（颜色 / 图片 / 拉伸 / 是否落图）。</summary>
    internal IReadOnlyList<OverlayElementBackgroundRun> ElementBackgroundRunsForProbe(string? layerId)
        => _main.OverlayRendererForProbe?.RenderedElementBackgrounds(layerId)
           ?? Array.Empty<OverlayElementBackgroundRun>();

    /// <summary>行里是否有一句可见小字（用来证明「核心组件背景固定」不是 ToolTip）。</summary>
    internal bool LayerPanelContainsTextForProbe(string text)
        => LayersPanel != null && PanelContainsText(LayersPanel, text);

    private static bool PanelContainsText(DependencyObject root, string text)
    {
        switch (root)
        {
            case TextBlock block when string.Equals(block.Text, text, StringComparison.Ordinal):
                return true;
            case Panel panel:
                foreach (UIElement child in panel.Children)
                {
                    if (PanelContainsText(child, text)) return true;
                }

                break;
            case Border { Child: { } borderChild }:
                if (PanelContainsText(borderChild, text)) return true;
                break;
            case ContentControl { Content: UIElement content }:
                if (PanelContainsText(content, text)) return true;
                break;
            case Decorator { Child: { } decoratorChild }:
                if (PanelContainsText(decoratorChild, text)) return true;
                break;
        }

        return false;
    }

    internal void SelectLayerForProbe(OverlayLayer? layer) => SelectLayer(layer);

    internal OverlayLayer? SelectedLayerForProbe => _session.Selected;

    internal OverlayLayer? AddImageLayerForProbe(string sourcePath) => AddImageLayer(sourcePath);

    internal bool ApplyBackgroundForProbe(OverlayLayer layer, string sourcePath) => ApplyBackground(layer, sourcePath);

    internal bool ResetBackgroundForProbe(OverlayLayer layer) => ResetBackground(layer);

    internal OverlayEditSession SessionForProbe => _session;

    internal void RefreshForProbe()
    {
        RefreshRows();
        RefreshPreview();
    }

    internal int BoxCountForProbe => _boxes.Count(box => box.Visibility == Visibility.Visible);

    internal int HandleCountForProbe => _handles.Count(handle => handle.Visibility == Visibility.Visible);

    internal (byte B, byte G, byte R, byte A) PreviewPixelAtForProbe(int x, int y)
    {
        int offset = Math.Clamp(y, 0, CanvasHeight - 1) * CanvasWidth * 4
                     + Math.Clamp(x, 0, CanvasWidth - 1) * 4;
        return (_canvas[offset], _canvas[offset + 1], _canvas[offset + 2], _canvas[offset + 3]);
    }

    internal int RenderCountForProbe => _main.OverlayRendererForProbe?.RenderCount ?? 0;

    internal bool DeferResizeForProbe => _main.OverlayRendererForProbe?.DeferResize ?? false;

    internal Color? SelectedStrokeForProbe
    {
        get
        {
            int index = VisibleLayerIndex(_session.Selected);
            if (index < 0 || index >= _boxes.Count) return null;
            return (_boxes[index].Stroke as SolidColorBrush)?.Color;
        }
    }

    /// <summary>选中层手柄在**屏幕上**的边长（px）：画布宽度 × 预览比例。</summary>
    internal double SelectedHandleScreenSizeForProbe
    {
        get
        {
            int index = VisibleLayerIndex(_session.Selected);
            if (index < 0 || index * 8 >= _handles.Count) return 0;
            return _handles[index * 8].Width * PreviewScale();
        }
    }

    internal IReadOnlyList<string> SelectedHandleFactsForProbe
    {
        get
        {
            int index = VisibleLayerIndex(_session.Selected);
            if (index < 0) return Array.Empty<string>();

            var facts = new List<string>();
            for (int h = 0; h < 8; h++)
            {
                int handleIndex = index * 8 + h;
                if (handleIndex >= _handles.Count) break;
                Rectangle handle = _handles[handleIndex];
                facts.Add($"{handle.Visibility}:{handle.Width:0.##}x{handle.Height:0.##}:白底={ReferenceEquals(handle.Fill, Brushes.White)}");
            }

            return facts;
        }
    }

    private int VisibleLayerIndex(OverlayLayer? layer)
    {
        if (layer == null || _config == null) return -1;
        return _config.Layers
            .Where(item => item.Visible)
            .OrderBy(item => item.ZIndex)
            .ThenBy(item => _config.Layers.IndexOf(item))
            .ToList()
            .IndexOf(layer);
    }

    internal OverlayLayer? PointerDownForProbe(double canvasX, double canvasY, bool forceLayer = false)
    {
        _probePointerActive = true;
        try
        {
            HandlePointerDown(canvasX, canvasY, forceLayer);
        }
        finally
        {
            _probePointerActive = false;
        }

        return _session.Selected;
    }

    internal void PointerMoveForProbe(double canvasX, double canvasY, bool keepAspect, bool snap)
        => DragActiveTo(canvasX, canvasY, keepAspect, snap);

    internal void PointerUpForProbe() => EndActiveDrag();

    internal bool HandleNudgeKeyForProbe(Key key, bool shift)
        => ApplyNudgeForKey(key, shift ? ModifierKeys.Shift : ModifierKeys.None);

    internal Button SaveButtonForProbe => SaveButton;

    internal Button CloseButtonForProbe => ChromeCloseButton;

    // ---- 1.0.71：撤回 / 重做 探针 ----
    internal Button UndoButtonForProbe => UndoButton;

    /// <summary>「导出包」按钮（1.0.74）。</summary>
    internal Button ExportBundleButtonForProbe => ExportBundleButton;

    /// <summary>「导入包」按钮（1.0.74）。</summary>
    internal Button ImportBundleButtonForProbe => ImportBundleButton;

    internal Button RedoButtonForProbe => RedoButton;

    internal int UndoDepthForProbe => _undoSteps.Count;

    internal int RedoDepthForProbe => _redoSteps.Count;

    internal bool UndoEnabledForProbe => UndoButton.IsEnabled;

    internal bool RedoEnabledForProbe => RedoButton.IsEnabled;

    internal string? UndoLabelForProbe => _undoSteps.Count > 0 ? _undoSteps[^1].Label : null;

    /// <summary>撤回轨迹（1.0.71 自检失败时定位用）。</summary>
    internal string UndoDebugForProbe => _undoDebug.ToString();

    internal string EditorStatusForProbe => EditorStatusText?.Text ?? string.Empty;

    /// <summary>让后台调度里的撤回记录立刻落盘（自检里属性改动是同步的，需要主动跑一轮）。</summary>
    internal void FlushUndoForProbe()
    {
        FlushUndo("自检改动");
        Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    }

    internal bool ClickUndoForProbe()
    {
        if (!UndoButton.IsEnabled) return false;
        UndoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return true;
    }

    internal bool ClickRedoForProbe()
    {
        if (!RedoButton.IsEnabled) return false;
        RedoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return true;
    }

    internal Grid DragHandleForProbe => ChromeHost;

    internal FrameworkElement LeftPanelForProbe => LeftPanelCard;

    internal System.Windows.Controls.ScrollViewer LayerScrollForProbe => LayerScroll;

    internal FrameworkElement RightPreviewForProbe => PreviewPane;

    internal FrameworkElement PreviewCanvasForProbe => PreviewCanvas;

    internal bool PreviewIsUniformForProbe => PreviewViewbox.Stretch == Stretch.Uniform;

    internal (double Width, double Height) PreviewCanvasSizeForProbe => (PreviewCanvas.Width, PreviewCanvas.Height);

    private sealed class LayerRow
    {
        public LayerRow(OverlayLayer layer, Border root, CheckBox visibleToggle, TextBlock nameText)
        {
            Layer = layer;
            Root = root;
            VisibleToggle = visibleToggle;
            NameText = nameText;
        }

        public OverlayLayer Layer { get; }

        public Border Root { get; }

        public CheckBox VisibleToggle { get; }

        public TextBlock NameText { get; }

        public List<Button> ZButtons { get; } = new();

        public TextBox[] Numbers { get; set; } = Array.Empty<TextBox>();

        /// <summary>BpPanel 的队名字号设置行（未选中 / 其它图层时 Collapsed）。</summary>
        public StackPanel? Settings { get; set; }

        public CheckBox? TeamNameAuto { get; set; }

        public TextBox? TeamNameBox { get; set; }

        public Button? Upload { get; set; }

        public Button? Delete { get; set; }

        public bool HasReset { get; set; }

        public bool CoreLockText { get; set; }
    }

    /// <summary>「BpPanel 元素」列表的一行（1.0.43）。</summary>
    private sealed class BpElementRow
    {
        public BpElementRow(BpElement element, Border root, CheckBox visibleToggle, TextBox? fontBox,
            TextBox[] numbers, ElementBackgroundControls background)
        {
            Element = element;
            Root = root;
            VisibleToggle = visibleToggle;
            FontBox = fontBox;
            Numbers = numbers;
            Background = background;
        }

        public BpElement Element { get; }

        public Border Root { get; }

        public CheckBox VisibleToggle { get; }

        /// <summary>字号输入框（只有文字类有；图片 / 整组 / 背景为 null）。</summary>
        public TextBox? FontBox { get; }

        /// <summary>X / Y / W / H 四个输入框。</summary>
        public TextBox[] Numbers { get; }

        /// <summary>背景编辑控件（颜色 / 图片 / 拉伸）。</summary>
        public ElementBackgroundControls Background { get; }
    }

    /// <summary>「地图 BP 元素」列表的一行（1.0.69 P2；11 行）。</summary>
    private sealed class MapElementRow
    {
        public MapElementRow(OverlayMapElement element, Border root, CheckBox visibleToggle, TextBox fontBox,
            TextBox[] numbers, ElementBackgroundControls background)
        {
            Element = element;
            Root = root;
            VisibleToggle = visibleToggle;
            FontBox = fontBox;
            Numbers = numbers;
            Background = background;
        }

        public OverlayMapElement Element { get; }

        public Border Root { get; }

        public CheckBox VisibleToggle { get; }

        public TextBox FontBox { get; }

        public TextBox[] Numbers { get; }

        public ElementBackgroundControls Background { get; }
    }

    /// <summary>元素背景编辑区的控件（颜色框 / 字色框 / 文件名 / 选择 / 清空 / 拉伸下拉）。</summary>
    private sealed record ElementBackgroundControls(TextBox ColorBox, TextBox? TextColorBox, TextBlock ImageText,
        Button ImageButton, Button ClearButton, ComboBox StretchBox);

    private sealed record OverlayEditorAction(OverlayLayer Layer, string Action);

    private sealed record OverlayEditorNumber(OverlayLayer Layer, string Axis);

    /// <summary>元素列表里的一个数字框（元素 + 轴；BpPanel / MapPanel 共用）。</summary>
    private sealed record ElementNumberTarget(IOverlayElement Element, string Axis);
}
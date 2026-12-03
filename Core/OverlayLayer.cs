using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;

namespace EsportsDirector.Core;

/// <summary>
/// 画布内叠加层（overlay）的图层种类。**不开独立窗口**：每一种都是合成画布上的一个图层，
/// 由 <see cref="Output.OverlayRenderer"/> 渲染成带 alpha 的位图，再由
/// <see cref="SceneCompositor"/> 按 ZIndex 叠在视频源之上（见 docs/BPUI-PORT-PLAN.md 路线 C）。
/// </summary>
public enum OverlayLayerKind
{
    BpPanel,
    ScoreGlobal,
    ScoreSur,
    ScoreHun,
    MapPanel,
    BpOverview,
    CutScene,

    /// <summary>
    /// **「即将开始 / 技术暂停中」**（2.1.6，用户 m15059：「这是个控件，放进控件编辑里」）。
    /// 由「流与控件控制」决定显隐与文案：开场段显示「即将开始」+ 倒计时，紧急终止显示「技术暂停中」；
    /// 位置 / 尺寸 / 底图都跟其它图层一样在控件编辑里改（默认贴左上角 520×182）。
    /// </summary>
    OpeningPanel,

    /// <summary>
    /// **自定义装饰层**（用户 2026-10-23 需求）：只画一张用户上传的图片（<c>Stretch=Fill</c>），
    /// 不读取任何赛程数据；可拖动 / 缩放 / 显隐 / 删除，ZIndex 与其它层一起参与叠放。
    /// 一个工程里可以有多个 —— 用 <see cref="OverlayLayer.Id"/> 区分（种类枚举只有这一个值）。
    /// </summary>
    CustomImage,

    /// <summary>
    /// **当前上场选手（摸金）**（2026-11-01）：摸金模式专用的第二层 —— 「当前上场」标题 +
    /// 选手名 + 手机 / PC 平台图标，底图沿用「队伍二得分」那张木纹板。
    ///
    /// <para>它**只在摸金模式下渲染**（<see cref="OverlayConfig.LootMode"/> = true），普通模式即使
    /// <see cref="OverlayLayer.Visible"/> = true 也强制不画；反过来摸金模式只画它和
    /// <see cref="OpeningPanel"/> 两层。图层由 <see cref="OverlayConfig.EnsureCurrentPlayerLayer"/>
    /// 按需创建（默认取「队伍二得分」的位置 / 尺寸 / 背景图，ZIndex + 1，不勾可见）。</para>
    /// </summary>
    CurrentPlayerPanel,

    /// <summary>摸金模式赛后数据专属控件：背景为「摸金得分背景」，黑字显示本场得分 / 选手：得分。</summary>
    LootScorePanel,
}

/// <summary>图层种类的界面名（**只用于显示 / 日志，不参与持久化**）。</summary>
public static class OverlayLayerKindLabels
{
    public static string DisplayName(this OverlayLayerKind kind) => kind switch
    {
        OverlayLayerKind.BpPanel => "角色 BP",
        OverlayLayerKind.ScoreGlobal => "BO 比分",
        // 1.0.79（用户要求）：不再按阵营叫「求生方小分 / 监管方小分」，改成按队伍序号
        // 「队伍一得分 / 队伍二得分」—— 名字固定、位置固定（左 / 右）。
        // 1.0.81（用户改口）：固定**求生者阵营 = 队伍一（左牌）**、**监管者阵营 = 队伍二（右牌）**；
        // 换半场两队阵营互换时，牌子里的队也跟着换，左/右位置和名字都不变。
        OverlayLayerKind.ScoreSur => "队伍一得分",
        OverlayLayerKind.ScoreHun => "队伍二得分",
        OverlayLayerKind.MapPanel => "地图 BP",
        OverlayLayerKind.BpOverview => "赛后数据",
        OverlayLayerKind.CutScene => "转场",
        // 2.1.6：紧急终止时同一张板显示「技术暂停中」，界面名仍按用户说法叫「即将开始」。
        OverlayLayerKind.OpeningPanel => "即将开始",
        OverlayLayerKind.CustomImage => "图片层",
        // 2026-11-01（摸金模式）：这是"当前上场的是谁 + 手机 / PC"那一层，只在摸金模式下渲染。
        OverlayLayerKind.CurrentPlayerPanel => "当前上场选手（摸金）",
        OverlayLayerKind.LootScorePanel => "摸金得分",
        _ => kind.ToString(),
    };

    /// <summary>工程 JSON 里的 camelCase 名（读入时大小写不敏感）。</summary>
    public static string JsonName(this OverlayLayerKind kind)
        => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());
}

/// <summary>
/// 一个 overlay 图层：种类 + 可见性 + 层级 + 复用既有 <see cref="SourceTransform"/> 的变换矩形。
/// <para>**纯显示**：图层不写回赛程；位置 / 尺寸只是画布坐标，超出画布部分由合成器裁掉。</para>
/// </summary>
public sealed class OverlayLayer : ObservableObject
{
    private bool _visible;
    private int _zIndex;
    private SourceTransform _transform;
    private OverlayPhase[] _phases;
    private string? _imagePath;
    private string _name;
    private int _teamNameFontSize;
    private readonly Dictionary<BpElementKind, BpElement> _bpElements;
    private int _bpElementsVersion;
    private string? _bpElementsSignature;
    private readonly Dictionary<OverlayMapElementKind, OverlayMapElement> _mapElements;
    private int _mapElementsVersion;
    private string? _mapElementsSignature;

    public OverlayLayer(OverlayLayerKind kind, bool visible, int zIndex, SourceTransform transform,
        IEnumerable<OverlayPhase>? phases = null, string? id = null, string? imagePath = null, string? name = null)
    {
        Kind = kind;
        Id = string.IsNullOrWhiteSpace(id) ? DefaultId(kind) : id.Trim();
        _name = string.IsNullOrWhiteSpace(name) ? DefaultNameFor(kind) : name.Trim();
        _visible = visible;
        _zIndex = zIndex;
        _transform = (transform ?? SourceTransform.FullCanvas).Normalized();
        _phases = phases == null
            ? OverlayPhaseDefaults.Normalize(OverlayPhaseDefaults.For(kind))
            : OverlayPhaseDefaults.Normalize(phases);
        _imagePath = OverlayEditor.IsCore(kind) ? null : OverlayImages.NormalizeRelative(imagePath);

        // 1.0.43：BpPanel 的每个可显示单元都有独立配置（默认值 = 1.0.42 的常量）。
        _bpElements = BpElement.CreateDefaults();
        foreach (var element in _bpElements.Values) element.PropertyChanged += OnBpElementChanged;

        // 1.0.69 P2：MapPanel 的元素（9 卡 + 竖排「第X场」）也有独立配置（默认值 = 1.0.69 的布局；1.0.72 删掉「第X局」）。
        _mapElements = OverlayMapElement.CreateDefaults();
        foreach (var element in _mapElements.Values) element.PropertyChanged += OnMapElementChanged;
    }

    public OverlayLayerKind Kind { get; }

    /// <summary>
    /// 稳定标识（1.0.32）：内置层 = 种类名的 camelCase（<c>bpPanel</c> …），
    /// 自定义层 = <c>customImage-xxxxxxxx</c>（持久化进 project.json 的 <c>id</c>）。
    /// overlay 位图缓存 / 阶段 alpha 都按它索引 —— 所以可以有多个同种类的自定义层。
    /// </summary>
    public string Id { get; }

    /// <summary>核心组件（背景固定）：BpPanel / ScoreGlobal（1.0.79 起两个单队得分层可换背景）。</summary>
    public bool IsCore => OverlayEditor.IsCore(Kind);

    /// <summary>自定义装饰层（纯图片，可删除）。</summary>
    public bool IsCustom => Kind == OverlayLayerKind.CustomImage;

    /// <summary>界面显示名（内置层 = 种类中文名；自定义层 = 可编辑的名字，默认「图片层」）。</summary>
    public string DisplayName => IsCustom ? _name : Kind.DisplayName();

    /// <summary>自定义层的名字（内置层改它没有意义，显示名仍用种类名）。</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public bool Visible
    {
        get => _visible;
        set => Set(ref _visible, value);
    }

    /// <summary>队名字号「自动」值（1.0.39：BpPanel 专用）。</summary>
    public const int TeamNameFontAuto = 0;

    /// <summary>队名固定字号下限。</summary>
    public const int TeamNameFontMin = 28;

    /// <summary>队名固定字号上限。</summary>
    public const int TeamNameFontMax = 48;

    /// <summary>把界面「自动」关掉时的固定字号默认值。</summary>
    public const int TeamNameFontDefaultFixed = 40;

    /// <summary>
    /// **BpPanel 专用**队名字号选项（1.0.39，持久化到 <c>overlay.layers[*].teamNameFontSize</c>）：
    /// <c>0</c> = 自动（渲染时用 <c>FormattedText</c> 在 28–48 里取能放进 180px 的最大字号）；
    /// <c>28–48</c> = 固定字号。其它图层的这个值没有语义，但也不影响渲染。
    /// </summary>
    public int TeamNameFontSize
    {
        get => _teamNameFontSize;
        set => Set(ref _teamNameFontSize, NormalizeTeamNameFontSize(value));
    }

    /// <summary>0 保持自动；其它值夹到 28–48（负数 / 非法值 = 自动）。</summary>
    public static int NormalizeTeamNameFontSize(int value)
        => value <= 0 ? TeamNameFontAuto : Math.Clamp(value, TeamNameFontMin, TeamNameFontMax);

    /// <summary>
    /// **BpPanel 元素配置**（1.0.43）：31 个元素（文字 / 数字 / ID / ID 底条 2 个 / 图片 / 全局禁用整组 / 比分带背景），
    /// 每个都有自己的画布矩形 + 字号 + 显隐。默认值 = 1.0.42 的硬编码常量；旧工程缺该配置时照常渲染。
    /// </summary>
    public IReadOnlyDictionary<BpElementKind, BpElement> BpElements => _bpElements;

    /// <summary>元素配置的变更计数（渲染器据此判断"要不要重新算内容签名"）。</summary>
    public int BpElementsVersion => _bpElementsVersion;

    /// <summary>取一个元素（始终存在；极端情况下补一份默认值，渲染不会因为缺键而空白）。</summary>
    public BpElement GetBpElement(BpElementKind kind)
    {
        if (_bpElements.TryGetValue(kind, out BpElement? element)) return element;
        element = BpElement.CreateDefault(kind);
        element.PropertyChanged += OnBpElementChanged;
        _bpElements[kind] = element;
        return element;
    }

    /// <summary>
    /// 元素配置的稳定签名（渲染缓存 key 的一部分）。按枚举顺序拼 31 个元素的
    /// 矩形 / 字号 / 显隐 / 背景（颜色 / 图片 / 拉伸）；只有**真的改了**才重算，避免 60fps 下反复拼字符串。
    /// </summary>
    public string BpElementsSignature
    {
        get
        {
            if (_bpElementsSignature != null) return _bpElementsSignature;

            var builder = new System.Text.StringBuilder(1024);
            foreach (var kind in BpElementLabels.All)
            {
                BpElement element = GetBpElement(kind);
                AppendElementSignature(builder, kind.JsonName(), element);
            }

            return _bpElementsSignature = builder.ToString();
        }
    }

    /// <summary>
    /// 元素签名的一行（矩形 / 字号 / 显隐 / 背景颜色 / 背景图片 / 拉伸方式）。
    /// BpPanel 与 MapPanel 共用；背景变了同样要重渲染，所以必须进签名。
    /// </summary>
    private static void AppendElementSignature(System.Text.StringBuilder builder, string key,
        IOverlayElement element)
    {
        builder.Append(key).Append(':')
            .Append(element.Rect.X.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
            .Append(element.Rect.Y.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
            .Append(element.Rect.Width.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
            .Append(element.Rect.Height.ToString("0.###", CultureInfo.InvariantCulture))
            .Append(":f").Append(element.FontSize.ToString("0.###", CultureInfo.InvariantCulture))
            .Append(":v").Append(element.Visible ? '1' : '0')
            .Append(":bg").Append(element.BackgroundColor)
            .Append('|').Append(element.BackgroundImagePath)
            .Append('|').Append(element.BackgroundStretch.JsonName())
            .Append(":tc").Append(element.TextColor)
            .Append(';');
    }

    /// <summary>把某个元素恢复成默认矩形 / 字号 / 显隐（界面"恢复默认"用；自检也用）。</summary>
    public void ResetBpElement(BpElementKind kind)
    {
        BpElement element = GetBpElement(kind);
        BpElement defaults = BpElement.CreateDefault(kind);
        element.Rect = defaults.Rect;
        element.FontSize = defaults.FontSize;
        element.Visible = true;
    }

    /// <summary>把所有 BpPanel 元素恢复默认（不动图层本身的位置 / 背景）。</summary>
    public void ResetBpElements()
    {
        foreach (var kind in BpElementLabels.All) ResetBpElement(kind);
    }

    private void OnBpElementChanged(object? sender, PropertyChangedEventArgs e)
    {
        _bpElementsVersion++;
        _bpElementsSignature = null;
        Raise(nameof(BpElements));
    }

    /// <summary>
    /// **MapPanel 元素配置**（1.0.69 P2 / 1.0.72）：10 个元素（9 张固定地图卡 + 左侧竖排「第X场」），
    /// 每个都有自己的画布矩形 + 字号 + 显隐 + 背景。默认值 = 1.0.69 的布局；旧工程缺该配置时照常渲染。
    /// </summary>
    public IReadOnlyDictionary<OverlayMapElementKind, OverlayMapElement> MapElements => _mapElements;

    /// <summary>地图元素配置的变更计数（渲染器据此判断"要不要重新算内容签名"）。</summary>
    public int MapElementsVersion => _mapElementsVersion;

    /// <summary>取一个地图元素（始终存在；极端情况下补一份默认值，渲染不会因为缺键而空白）。</summary>
    public OverlayMapElement GetMapElement(OverlayMapElementKind kind)
    {
        if (_mapElements.TryGetValue(kind, out OverlayMapElement? element)) return element;
        element = OverlayMapElement.CreateDefault(kind);
        element.PropertyChanged += OnMapElementChanged;
        _mapElements[kind] = element;
        return element;
    }

    /// <summary>
    /// 地图元素配置的稳定签名（渲染缓存 key 的一部分）。按枚举顺序拼 10 个元素的
    /// 矩形 / 字号 / 显隐 / 背景；只有**真的改了**才重算，避免 60fps 下反复拼字符串。
    /// </summary>
    public string MapElementsSignature
    {
        get
        {
            if (_mapElementsSignature != null) return _mapElementsSignature;

            var builder = new System.Text.StringBuilder(512);
            foreach (var kind in OverlayMapElementLabels.All)
            {
                OverlayMapElement element = GetMapElement(kind);
                AppendElementSignature(builder, kind.JsonName(), element);
            }

            return _mapElementsSignature = builder.ToString();
        }
    }

    /// <summary>把某个地图元素恢复成默认矩形 / 字号 / 显隐（背景保持用户设置；界面"恢复默认"用）。</summary>
    public void ResetMapElement(OverlayMapElementKind kind)
    {
        OverlayMapElement element = GetMapElement(kind);
        OverlayMapElement defaults = OverlayMapElement.CreateDefault(kind);
        element.Rect = defaults.Rect;
        element.FontSize = defaults.FontSize;
        element.Visible = true;
    }

    /// <summary>把所有 MapPanel 元素恢复默认（不动图层本身的位置 / 背景）。</summary>
    public void ResetMapElements()
    {
        foreach (var kind in OverlayMapElementLabels.All) ResetMapElement(kind);
    }

    private void OnMapElementChanged(object? sender, PropertyChangedEventArgs e)
    {
        _mapElementsVersion++;
        _mapElementsSignature = null;
        Raise(nameof(MapElements));
    }

    public int ZIndex
    {
        get => _zIndex;
        set => Set(ref _zIndex, value);
    }

    /// <summary>画布坐标下的位置 / 尺寸（W/H 至少 1；X/Y 可以为负 = 超出画布、被裁掉）。</summary>
    public SourceTransform Transform
    {
        get => _transform;
        set => Set(ref _transform, (value ?? SourceTransform.FullCanvas).Normalized());
    }

    /// <summary>
    /// 自定义图片的**相对数据目录**路径（<c>overlay\images\…</c>）：
    /// **非核心层** = 背景图（null = 用内置皮肤 / 空背景）；**自定义层** = 图层内容本身。
    /// 核心层（BpPanel / 三个比分）的 setter **永远写不进**（保持 null）—— 与界面上禁用的按钮一致，
    /// 保证"核心组件背景固定"在模型层也成立，而不是只靠按钮禁用来挡。
    /// </summary>
    public string? ImagePath
    {
        get => _imagePath;
        set
        {
            if (IsCore) return;
            Set(ref _imagePath, OverlayImages.NormalizeRelative(value));
        }
    }

    /// <summary>
    /// **自动模式**下这个图层在哪些阶段可见（默认值见 <see cref="OverlayPhaseDefaults"/>）。
    /// 自动模式的可见性 = <c>Visible &amp;&amp; phase ∈ Phases</c>，再乘淡入淡出的 alpha；
    /// 手动模式不看这个集合（用户选的阶段直接生效）。**不写进 project.json**（本轮只持久化 manualMode / manualPhase）。
    /// </summary>
    public IReadOnlyList<OverlayPhase> Phases
    {
        get => _phases;
        set => Set(ref _phases, OverlayPhaseDefaults.Normalize(value ?? Array.Empty<OverlayPhase>()));
    }

    /// <summary>这个图层在 <paramref name="phase"/> 阶段允许显示吗（**不看** <see cref="Visible"/>）。</summary>
    public bool AllowsPhase(OverlayPhase phase) => Array.IndexOf(_phases, phase) >= 0;

    /// <summary>阶段集合的可读文字（诊断 / 自检打印用）。</summary>
    public string PhasesText => string.Join(" / ", _phases.Select(phase => phase.Label()));

    public OverlayLayer Clone()
    {
        var clone = new OverlayLayer(Kind, Visible, ZIndex, Transform, Phases, Id, ImagePath, _name);
        clone.TeamNameFontSize = TeamNameFontSize;
        foreach (var (kind, element) in _bpElements)
            CopyElementProperties(clone.GetBpElement(kind), element);

        foreach (var (kind, element) in _mapElements)
            CopyElementProperties(clone.GetMapElement(kind), element);

        return clone;
    }

    /// <summary>把元素配置（矩形 / 字号 / 显隐 / 背景三件套）整体复制到另一份元素对象。</summary>
    private static void CopyElementProperties(IOverlayElement target, IOverlayElement source)
    {
        target.Rect = source.Rect;
        target.FontSize = source.FontSize;
        target.Visible = source.Visible;
        target.BackgroundColor = source.BackgroundColor;
        target.BackgroundImagePath = source.BackgroundImagePath;
        target.BackgroundStretch = source.BackgroundStretch;
    }

    /// <summary>
    /// 内置层的默认 id = 种类名的 camelCase；自定义层每次生成一个唯一 id
    /// （<c>customImage-8位十六进制</c>，读工程时也要有，缺了就补一个）。
    /// </summary>
    public static string DefaultId(OverlayLayerKind kind)
        => kind == OverlayLayerKind.CustomImage
            ? OverlayLayerKind.CustomImage.JsonName() + "-" + Guid.NewGuid().ToString("N")[..8]
            : kind.JsonName();

    private static string DefaultNameFor(OverlayLayerKind kind) => kind.DisplayName();
}

/// <summary>
/// overlay 配置：8 个图层的布局 + “预览里是否隐藏 overlay”。
/// <para>它是 <c>project.json</c> 顶层 <c>overlay</c> 段的模型；缺段 / 坏数据都回落到
/// <see cref="CreateDefault"/>，且**只影响 overlay**（schedule 段照常读写）。</para>
/// </summary>
public sealed class OverlayConfig : ObservableObject
{
    /// <summary>手动模式下"没有存过 / 存坏了"时用的阶段（BP 阶段：此时 overlay 内容最全）。</summary>
    public static OverlayPhase DefaultManualPhase => OverlayPhase.BanPick;

    private bool _previewHidden;
    private bool _manualMode;
    private OverlayPhase _manualPhase = DefaultManualPhase;

    public OverlayConfig()
    {
        Layers = new ObservableCollection<OverlayLayer>();
    }

    /// <summary>图层（顺序不承担层级语义；叠放顺序只看 <see cref="OverlayLayer.ZIndex"/>）。</summary>
    public ObservableCollection<OverlayLayer> Layers { get; }

    /// <summary>
    /// **只控预览**：true = 预览 sink 不请求 overlay；录制 / 推流 sink 始终请求 overlay。
    /// 持久化进 project.json 的 overlay 段（键名 <c>previewHidden</c>）。
    /// </summary>
    public bool PreviewHidden
    {
        get => _previewHidden;
        set => Set(ref _previewHidden, value);
    }

    /// <summary>
    /// **手动 / 自动**（用户 2026-10-23 需求）：true = overlay 不再跟随赛程，固定用
    /// <see cref="ManualPhase"/>；false = 跟随 <see cref="OverlaySnapshotData.Phase"/>。
    /// 持久化进 project.json 的 overlay 段（键名 <c>manualMode</c>；缺字段 = false）。
    /// </summary>
    public bool ManualMode
    {
        get => _manualMode;
        set => Set(ref _manualMode, value);
    }

    /// <summary>
    /// 手动模式下的阶段（持久化键名 <c>manualPhase</c>，值 = 阶段名的 camelCase，
    /// 例：<c>"inMatch"</c>）。**只在 <see cref="ManualMode"/> = true 时生效**。
    /// </summary>
    public OverlayPhase ManualPhase
    {
        get => _manualPhase;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : DefaultManualPhase;
            Set(ref _manualPhase, normalized);
        }
    }

    /// <summary>当前**生效**的阶段：手动模式用手动阶段，否则用快照推出来的自动阶段。</summary>
    public OverlayPhase EffectivePhase(OverlayPhase automatic) => ManualMode ? ManualPhase : automatic;

    private bool _liveDriven;
    private string[] _liveLayerIds = Array.Empty<string>();

    /// <summary>
    /// **由「流与控件控制」驱动**（1.0.96）：true = 每帧的可见性不再看阶段 / 手动开关，
    /// 只看 <see cref="LiveLayerIds"/>（当前控件对应的图层 Id）。**不持久化**（运行时状态）。
    /// </summary>
    public bool LiveDriven
    {
        get => _liveDriven;
        set => Set(ref _liveDriven, value);
    }

    /// <summary>当前控件对应的图层 Id（<see cref="LiveDriven"/> = true 时才生效）。</summary>
    public string[] LiveLayerIds
    {
        get => _liveLayerIds;
        set => Set(ref _liveLayerIds, value ?? Array.Empty<string>());
    }

    private LiveControlSynthetic _liveSynthetic;
    private string _liveCountdownText = string.Empty;

    /// <summary>
    /// 当前控件是**合成控件**时由渲染器直接画的种类（开场倒计时 / 技术暂停中）。
    /// 只在 <see cref="LiveDriven"/> = true 时生效；<see cref="LiveControlSynthetic.None"/> = 不画。
    /// </summary>
    public LiveControlSynthetic LiveSynthetic
    {
        get => _liveSynthetic;
        set => Set(ref _liveSynthetic, value);
    }

    /// <summary>合成控件里的倒计时文本（<c>MM:SS</c>，1.0.96）。</summary>
    public string LiveCountdownText
    {
        get => _liveCountdownText;
        set => Set(ref _liveCountdownText, value ?? string.Empty);
    }

    private double _liveSyntheticFade = 1.0;

    /// <summary>
    /// 2.2.1（用户：归零后整块控件一起渐隐）：合成控件的**整体不透明度**（0–1，1 = 正常）。
    /// 只乘在「即将开始 / 技术暂停中」这一层的合成 alpha 上，所以背景木板、汉字、数字一起淡出。
    /// **不持久化**（运行时状态）。
    /// </summary>
    public double LiveSyntheticFade
    {
        get => _liveSyntheticFade;
        set => Set(ref _liveSyntheticFade, Math.Clamp(value, 0.0, 1.0));
    }

    /// <summary>某一层在当前控件里是否该显示（大小写不敏感）。</summary>
    public bool IsLiveLayerVisible(string id)
    {
        string[] ids = _liveLayerIds;
        for (int i = 0; i < ids.Length; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    // ---------------------------------------------------------------- 摸金模式（2026-11-01）

    private bool _lootMode;

    /// <summary>
    /// **摸金模式开关**（**运行态，不持久化**：<see cref="ToJsonElement"/> 与 <see cref="CopyFrom"/>
    /// 都不读写它，所以打开 / 关闭摸金模式不会改动 project.json）。
    ///
    /// <para>它只影响**渲染过滤**（见 <see cref="Output.OverlayRenderer"/>）：
    /// true = 只允许 <see cref="OverlayLayerKind.OpeningPanel"/> 与
    /// <see cref="OverlayLayerKind.CurrentPlayerPanel"/> 两层；false = 强制不渲染
    /// <see cref="OverlayLayerKind.CurrentPlayerPanel"/>。控件编辑的编辑器预览（忽略阶段过滤那条路）
    /// **不**受它影响，照旧显示全部图层。</para>
    /// </summary>
    public bool LootMode
    {
        get => _lootMode;
        set => Set(ref _lootMode, value);
    }

    /// <summary>摸金「当前上场选手」图层没有「队伍二得分」可参考时的默认变换（300×105，贴右下对称位置）。</summary>
    private static SourceTransform DefaultCurrentPlayerTransform => new(1560, 700, 300, 105);

    /// <summary>
    /// **取（没有就建）摸金模式的「当前上场选手」图层**（2026-11-01）。
    ///
    /// <para>已有该种类图层就直接返回它（用户可能在控件编辑里拖过位置 / 换过底图，不覆盖）；
    /// 否则按**「队伍二得分」（<see cref="OverlayLayerKind.ScoreHun"/>）的当前变换 / 自定义背景图**
    /// 复制一份新的：位置 / 尺寸完全对齐那张牌子，ZIndex = 队伍二得分 + 1（压在上面），
    /// 默认**不勾可见**（显隐由「流与控件控制」按摸金流程驱动），阶段 = 全部阶段、
    /// Id = 默认（<c>currentPlayerPanel</c>）。加入 <see cref="Layers"/> 后返回。</para>
    ///
    /// <para>没有队伍二得分图层（用户删过 / 自造配置）时用默认 300×105 @ (1560,700)、ZIndex 21 + 1。</para>
    /// </summary>
    public OverlayLayer EnsureCurrentPlayerLayer()
    {
        if (For(OverlayLayerKind.CurrentPlayerPanel) is { } existing) return existing;

        OverlayLayer? scoreHun = For(OverlayLayerKind.ScoreHun);
        SourceTransform transform = scoreHun?.Transform ?? DefaultCurrentPlayerTransform;
        int zIndex = (scoreHun?.ZIndex ?? 21) + 1;

        // 底图**不复制**：这个图层默认 ImagePath 为空，渲染时实时取「队伍二得分」当前的底图
        //（没换过 = 内置 scoreHun.png）；用户单独给这一层换图时才写自己的 ImagePath。
        var layer = new OverlayLayer(OverlayLayerKind.CurrentPlayerPanel, false, zIndex, transform,
            OverlayPhaseLabels.All, OverlayLayer.DefaultId(OverlayLayerKind.CurrentPlayerPanel));

        Layers.Add(layer);
        return layer;
    }

    /// <summary>摸金赛后数据「摸金得分」专属控件（551×216，居中；底图 / 黑字由渲染器绘制）。</summary>
    public OverlayLayer EnsureLootScoreLayer()
    {
        if (For(OverlayLayerKind.LootScorePanel) is { } existing) return existing;
        var layer = new OverlayLayer(OverlayLayerKind.LootScorePanel, false, 70,
            new SourceTransform(684, 432, 551, 216), OverlayPhaseLabels.All,
            OverlayLayer.DefaultId(OverlayLayerKind.LootScorePanel));
        Layers.Add(layer);
        return layer;
    }



    public OverlayLayer? For(OverlayLayerKind kind) => Layers.FirstOrDefault(layer => layer.Kind == kind);

    /// <summary>
    /// 所有图层 BpPanel 元素配置的聚合版本（渲染器每帧只读这个数；变了才重算内容签名）。
    /// 图层增删也会改变它 —— 乘加哈希，顺序无关地覆盖"任意一层任一元素被改"。
    /// </summary>
    public long BpElementsVersion
    {
        get
        {
            long hash = 17;
            foreach (var layer in Layers) hash = unchecked(hash * 31 + layer.BpElementsVersion);
            return hash;
        }
    }

    /// <summary>
    /// 所有图层 MapPanel 元素配置的聚合版本（渲染器每帧只读这个数；变了才重算内容签名）。
    /// 与 <see cref="BpElementsVersion"/> 同一套乘加哈希。
    /// </summary>
    public long MapElementsVersion
    {
        get
        {
            long hash = 17;
            foreach (var layer in Layers) hash = unchecked(hash * 31 + layer.MapElementsVersion);
            return hash;
        }
    }

    /// <summary>按稳定 id 找图层（overlay 位图缓存 / 自检查找用；找不到返回 null）。</summary>
    public OverlayLayer? ForId(string? id)
        => string.IsNullOrWhiteSpace(id)
            ? null
            : Layers.FirstOrDefault(layer => string.Equals(layer.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>下一个可用的 ZIndex（当前最大 + 10；空表 = 0）。</summary>
    public int NextZIndex() => Layers.Count == 0 ? 0 : Layers.Max(layer => layer.ZIndex) + 10;

    /// <summary>
    /// 新增一个**自定义装饰层**（用户 2026-10-23 需求）：默认 640×360 居中、ZIndex 最上、可见、
    /// 在所有阶段都显示（不读赛程数据）。<paramref name="relativePath"/> 是
    /// <see cref="OverlayImages"/> 导入后返回的相对路径。
    /// </summary>
    public OverlayLayer AddCustomImageLayer(string? relativePath, double width = 640, double height = 360,
        string? name = null)
    {
        double w = double.IsFinite(width) && width >= SourceTransform.MinimumSize ? width : 640;
        double h = double.IsFinite(height) && height >= SourceTransform.MinimumSize ? height : 360;
        var transform = new SourceTransform(
            (SourceTransform.DefaultCanvasWidth - w) / 2,
            (SourceTransform.DefaultCanvasHeight - h) / 2, w, h);

        // 默认名「图片层 N」：左侧控件列表要能一眼区分多个自定义层（用户要求显示中文图层名）。
        name ??= $"图片层 {Layers.Count(item => item.IsCustom) + 1}";
        var layer = new OverlayLayer(OverlayLayerKind.CustomImage, true, NextZIndex(), transform,
            OverlayPhaseLabels.All, OverlayLayer.DefaultId(OverlayLayerKind.CustomImage),
            OverlayImages.NormalizeRelative(relativePath), name);
        Layers.Add(layer);
        return layer;
    }

    /// <summary>删除一个图层（只有自定义层允许；内置 7 层返回 false，界面上也没有删除按钮）。</summary>
    public bool RemoveLayer(OverlayLayer? layer)
        => layer is { Kind: OverlayLayerKind.CustomImage } && Layers.Remove(layer);

    /// <summary>
    /// 写一个图层的自定义图片（<paramref name="relativePath"/> = null 表示恢复默认背景）：
    /// 核心组件直接拒绝并给可读原因；路径非法也拒绝。**失败时不改任何东西。**
    /// </summary>
    public bool TrySetImage(OverlayLayer? layer, string? relativePath, out string? error)
    {
        error = null;
        if (layer == null)
        {
            error = "图层不存在，未更改图片。";
            return false;
        }

        if (!Layers.Contains(layer))
        {
            error = "图层不在当前工程里，未更改图片。";
            return false;
        }

        if (layer.IsCore)
        {
            error = $"核心组件背景固定，不能更换（{layer.DisplayName}），未更改图片。";
            return false;
        }

        string? normalized = OverlayImages.NormalizeRelative(relativePath);
        if (!string.IsNullOrWhiteSpace(relativePath) && normalized == null)
        {
            error = "图片路径非法（必须是数据目录下的相对路径），未更改图片。";
            return false;
        }

        layer.ImagePath = normalized;
        return true;
    }

    /// <summary>方案 §五 表里的默认布局（8 层；CutScene / OpeningPanel 默认不可见）。</summary>
    public static OverlayConfig CreateDefault()
    {
        var config = new OverlayConfig();
        config.AddDefaultLayers();
        return config;
    }

    /// <summary>清空并恢复默认布局 + 默认自动模式。加载坏数据 / 用户点“恢复默认”都走这里。</summary>
    public void ResetToDefault()
    {
        PreviewHidden = false;
        ManualMode = false;
        ManualPhase = DefaultManualPhase;
        ResetLayersToDefault();
    }

    /// <summary>只把图层恢复成默认布局（不动 previewHidden / manualMode / manualPhase）。</summary>
    private void ResetLayersToDefault()
    {
        Layers.Clear();
        AddDefaultLayers();
    }

    private void AddDefaultLayers()
    {
        Layers.Add(new OverlayLayer(OverlayLayerKind.BpPanel, true, 0,
            new SourceTransform(0, 0, 1920, 1080)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.ScoreGlobal, true, 10,
            new SourceTransform(160, 860, 1600, 200)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.ScoreSur, true, 20,
            new SourceTransform(60, 700, 300, 105)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.ScoreHun, true, 21,
            new SourceTransform(1560, 700, 300, 105)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.MapPanel, true, 30,
            new SourceTransform(0, 860, 1920, 220)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.BpOverview, true, 40,
            new SourceTransform(360, 60, 1200, 200)));
        Layers.Add(new OverlayLayer(OverlayLayerKind.CutScene, false, 50,
            new SourceTransform(0, 0, 1920, 1080)));
        // 2.1.6（用户 m15059）：「即将开始 / 技术暂停中」也做成正式图层 —— 位置 / 大小 / 底图都能在控件编辑里改。
        // 默认贴左上角 520×182（= 旧实现写死的尺寸），默认不勾可见（实际显隐由「流与控件控制」驱动）。
        Layers.Add(new OverlayLayer(OverlayLayerKind.OpeningPanel, false, 60,
            new SourceTransform(0, 0, 520, 182)));
    }

    /// <summary>方案表里的 8 个种类（自检 / 默认布局断言用；2.1.6 起含「即将开始」）。</summary>
    public static IReadOnlyList<OverlayLayerKind> DefaultKinds { get; } = new[]
    {
        OverlayLayerKind.BpPanel,
        OverlayLayerKind.ScoreGlobal,
        OverlayLayerKind.ScoreSur,
        OverlayLayerKind.ScoreHun,
        OverlayLayerKind.MapPanel,
        OverlayLayerKind.BpOverview,
        OverlayLayerKind.CutScene,
        OverlayLayerKind.OpeningPanel,
    };

    /// <summary>
    /// 写进 project.json 的顶层 overlay 段（总是完整写出 7 层 + 手动模式，便于人工检查）。
    /// 键顺序固定为 <c>previewHidden / manualMode / manualPhase / layers</c>。
    /// </summary>
    public JsonElement ToJsonElement()
    {
        var root = new JsonObject
        {
            ["previewHidden"] = PreviewHidden,
            ["manualMode"] = ManualMode,
            ["manualPhase"] = ManualPhase.JsonName(),
            ["layers"] = JsonSerializer.SerializeToNode(Layers.Select(LayerDto.From).ToList(), JsonOptions),
        };

        return JsonDocument.Parse(root.ToJsonString(JsonOptions)).RootElement.Clone();
    }

    /// <summary>
    /// 从工程文件的 overlay 段恢复。**不抛异常**：
    /// <list type="bullet">
    ///   <item>段缺失（老工程）→ 保持当前默认值，不写警告；</item>
    ///   <item>段不是对象 / JSON 形状错误 → 全部回默认 + 一条可读警告；</item>
    ///   <item>个别图层缺字段 / 未知种类 → 该层用默认值，其余层照常恢复 + 可读警告。</item>
    /// </list>
    /// </summary>
    public void CopyFrom(JsonElement? element, ICollection<string> warnings)
    {
        if (element is not { } section) return;

        if (section.ValueKind != JsonValueKind.Object)
        {
            ResetToDefault();
            warnings.Add("overlay 段不是对象，已用默认布局");
            return;
        }

        // 手动 / 自动先独立读（见 ReadManualSettings）：类型坏了只回这一项，不牵连图层。
        ReadManualSettings(section, warnings);

        OverlayDto? dto;
        try
        {
            dto = section.Deserialize<OverlayDto>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            ResetToDefault();
            warnings.Add("overlay 段数据损坏，已用默认布局：" + ex.Message);
            return;
        }

        if (dto == null)
        {
            ResetToDefault();
            warnings.Add("overlay 段内容为空，已用默认布局");
            return;
        }

        PreviewHidden = dto.PreviewHidden ?? false;
        ResetLayersToDefault();

        if (dto.Layers == null || dto.Layers.Count == 0)
        {
            warnings.Add("overlay 段没有 layers，已用默认布局");
            return;
        }

        var defaults = CreateDefault();
        var seenKinds = new HashSet<OverlayLayerKind>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layerDto in dto.Layers)
        {
            if (!TryParseKind(layerDto.Kind, out var kind))
            {
                warnings.Add($"overlay 段里有未知图层「{layerDto.Kind}」，已忽略");
                continue;
            }

            // 自定义装饰层：可以有多个，按 id 区分（不参与内置种类的去重）。
            if (kind == OverlayLayerKind.CustomImage)
            {
                ReadCustomLayer(layerDto, seenIds, warnings);
                continue;
            }

            if (!seenKinds.Add(kind))
            {
                warnings.Add($"overlay 段里图层 {kind} 重复，只采用第一份");
                continue;
            }

            var target = For(kind);
            if (target == null)
            {
                // 2026-11-01（摸金模式）：「当前上场选手」层不在默认 8 层里（进入摸金模式时才按需创建），
                // 但用户可能在控件编辑里拖过位置 / 换过底图 —— 工程文件里存过它就复建一份，
                // 位置 / 尺寸 / 背景都照文件恢复。没有这个键（普通工程）时行为一点不变。
                if (kind is OverlayLayerKind.CurrentPlayerPanel or OverlayLayerKind.LootScorePanel)
                {
                    target = kind == OverlayLayerKind.CurrentPlayerPanel
                        ? EnsureCurrentPlayerLayer()
                        : EnsureLootScoreLayer();
                }
                else
                {
                    continue;
                }
            }

            // 默认布局里没有这个种类时（摸金层）用它自己刚建出来的那份当兜底（= 队伍二得分的快照）。
            var fallback = defaults.For(kind) ?? target;

            bool transformOk = TryReadTransform(layerDto, out var transform);
            if (!transformOk)
            {
                warnings.Add($"overlay 图层 {kind} 的变换不完整 / 非法，已用默认 {fallback.Transform}");
                transform = fallback.Transform;
            }

            // 1.0.61：老工程的 MapPanel 默认 (0,815,1920,220) 正好把 BpPanel 的整排 pick（815–1035）
            // 连同呼吸白框一起盖住；默认上移到 BpPanel 中部的空档 (0,440,1920,220)。
            // 只迁移“还是老默认”的那一份，用户自己拖动 / 缩放到别处的坐标不动。
            if (kind == OverlayLayerKind.MapPanel && transform == new SourceTransform(0, 815, 1920, 220) || transform == new SourceTransform(0, 560, 1920, 220) || transform == new SourceTransform(0, 440, 1920, 220))
            {
                transform = new SourceTransform(0, 860, 1920, 220);
                warnings.Add("overlay 图层 MapPanel 还是旧默认位置，已移到底部满宽 (0,860,1920,220)：" +
                             "旧位置会整排盖住 BpPanel 的角色 pick");
            }

            target.Visible = layerDto.Visible ?? fallback.Visible;
            target.ZIndex = layerDto.ZIndex ?? fallback.ZIndex;
            target.Transform = transform;
            target.TeamNameFontSize = OverlayLayer.TeamNameFontAuto;

            // 1.0.39：BpPanel 专用队名字号（0 = 自动；固定值 28–48）。坏值只回落这一项，不影响其它字段。
            if (layerDto.TeamNameFontSize is int teamNameFontSize)
            {
                if (kind != OverlayLayerKind.BpPanel)
                {
                    warnings.Add($"overlay 图层 {kind} 不是 BpPanel，已忽略 teamNameFontSize={teamNameFontSize}");
                }
                else
                {
                    if (teamNameFontSize != 0
                        && (teamNameFontSize < OverlayLayer.TeamNameFontMin
                            || teamNameFontSize > OverlayLayer.TeamNameFontMax))
                    {
                        warnings.Add($"overlay 图层 BpPanel 的 teamNameFontSize={teamNameFontSize} " +
                                     $"超出 0/28–48，已夹到 {OverlayLayer.NormalizeTeamNameFontSize(teamNameFontSize)}");
                    }

                    target.TeamNameFontSize = teamNameFontSize;
                }
            }

            // 1.0.43：BpPanel 元素配置（缺键 = 默认；坏值只回落这一项）。
            if (layerDto.BpElements is { } bpElements)
            {
                if (kind != OverlayLayerKind.BpPanel)
                {
                    warnings.Add($"overlay 图层 {kind} 不是 BpPanel，已忽略 bpElements");
                }
                else if (bpElements.Count == 0)
                {
                    warnings.Add("overlay 图层 BpPanel 的 bpElements 为空，已用默认元素配置");
                }
                else
                {
                    ReadBpElements(bpElements, target, warnings);
                }
            }

            // 1.0.69 P2：MapPanel 元素配置（缺键 = 默认；坏值只回落这一项）。
            if (layerDto.MapElements is { } mapElements)
            {
                if (kind != OverlayLayerKind.MapPanel)
                {
                    warnings.Add($"overlay 图层 {kind} 不是 MapPanel，已忽略 mapElements");
                }
                else if (mapElements.Count == 0)
                {
                    warnings.Add("overlay 图层 MapPanel 的 mapElements 为空，已用默认元素配置");
                }
                else
                {
                    ReadMapElements(mapElements, target, warnings);
                }
            }

            // 背景图：核心层写了也忽略（"核心组件背景固定"在模型层也成立）；非核心层读相对路径。
            if (!string.IsNullOrWhiteSpace(layerDto.Image))
            {
                if (OverlayEditor.IsCore(kind))
                {
                    warnings.Add($"overlay 图层 {kind} 是核心组件，背景固定，已忽略自定义背景");
                }
                else if (OverlayImages.NormalizeRelative(layerDto.Image) is { } image)
                {
                    target.ImagePath = image;
                }
                else
                {
                    warnings.Add($"overlay 图层 {kind} 的自定义背景路径非法（{layerDto.Image}），已回落到内置皮肤");
                }
            }
        }

        foreach (var kind in DefaultKinds)
        {
            if (seenKinds.Contains(kind)) continue;
            if (kind == OverlayLayerKind.OpeningPanel)
            {
                // 2.1.6：老工程里还没有这一层 —— 补一个默认的（贴左上角 520×182、不勾可见），
                // 只加这一层，不动用户已有的位置 / 大小 / 显隐。
                Layers.Add(new OverlayLayer(OverlayLayerKind.OpeningPanel, false, 60,
                    new SourceTransform(0, 0, 520, 182)));
                continue;
            }

            warnings.Add($"overlay 段缺少图层 {kind}，已补默认布局");
        }
    }

    /// <summary>
    /// 读一条自定义装饰层（<c>kind = "customImage"</c>）：缺图片路径 → 忽略该层 + 可读警告；
    /// id 缺失 / 重复 → 补一个唯一 id + 可读警告；变换缺失 → 640×360 居中。
    /// </summary>
    private void ReadCustomLayer(LayerDto dto, HashSet<string> seenIds, ICollection<string> warnings)
    {
        string? image = OverlayImages.NormalizeRelative(dto.Image);
        if (image == null)
        {
            warnings.Add($"overlay 段里的自定义图片层缺少可用的图片路径（{dto.Image ?? "空"}），已忽略该层");
            return;
        }

        string id = string.IsNullOrWhiteSpace(dto.Id)
            ? OverlayLayer.DefaultId(OverlayLayerKind.CustomImage)
            : dto.Id.Trim();
        if (!seenIds.Add(id))
        {
            string regenerated = OverlayLayer.DefaultId(OverlayLayerKind.CustomImage);
            warnings.Add($"overlay 段里的自定义图片层 id「{id}」重复，已改用 {regenerated}");
            id = regenerated;
            seenIds.Add(id);
        }

        if (!TryReadTransform(dto, out var transform))
        {
            transform = new SourceTransform(
                (SourceTransform.DefaultCanvasWidth - 640) / 2,
                (SourceTransform.DefaultCanvasHeight - 360) / 2, 640, 360);
            warnings.Add($"overlay 自定义图片层 {id} 的变换不完整 / 非法，已用默认 640×360 居中");
        }

        Layers.Add(new OverlayLayer(OverlayLayerKind.CustomImage, dto.Visible ?? true,
            dto.ZIndex ?? NextZIndex(), transform, OverlayPhaseLabels.All, id, image, dto.Name));
    }

    /// <summary>
    /// 读 BpPanel 的 <c>bpElements</c>：缺键 / 未知元素 / 坏矩形 / 坏字号都只回落**那一项**，
    /// 其余元素照常恢复（与 overlay 段其它字段同一套容错策略）。
    /// </summary>
    private static void ReadBpElements(Dictionary<string, BpElementDto> dto, OverlayLayer layer,
        ICollection<string> warnings)
    {
        foreach (var (key, value) in dto)
        {
            if (!BpElementLabels.TryParse(key, out BpElementKind kind))
            {
                warnings.Add($"overlay 图层 BpPanel 的 bpElements 里有未知元素「{key}」，已忽略");
                continue;
            }

            if (value == null)
            {
                warnings.Add($"overlay 图层 BpPanel 的元素 {kind} 内容为空，已用默认值");
                continue;
            }

            BpElement element = layer.GetBpElement(kind);
            // 1.0.60：老工程里"没改过"的比分带默认是 (744,815,406,260)——底边 1075 离画布底 5px；
             // 用户要求地图完全到底 → 默认改 265，这里把旧默认一并迁移（用户改过的坐标不动）。
             if (kind == BpElementKind.ScoreBandBackground
                 && value.X == 744 && value.Y == 815 && value.W == 406 && value.H == 260)
             {
                 value.H = 265;
             }

            // 2.2.7：本局 ban 位左右对调 —— 老工程里"没挪过"的 6 个 ban 元素（旧默认坐标）迁到新默认位置；
            // 用户自己在控件编辑里挪过的坐标保持不动。
            if (value.X is double banX && value.Y == 740 && value.W == 72 && value.H == 72
                && BpElement.DefaultRect(kind) is { Y: 740, Width: 72, Height: 72 } newDefault
                && kind is BpElementKind.SurvivorBan0 or BpElementKind.SurvivorBan1
                    or BpElementKind.SurvivorBan2 or BpElementKind.SurvivorBan3
                    or BpElementKind.HunterBan0 or BpElementKind.HunterBan1)
            {
                double oldX = kind switch
                {
                    BpElementKind.SurvivorBan0 => 14,
                    BpElementKind.SurvivorBan1 => 92,
                    BpElementKind.SurvivorBan2 => 170,
                    BpElementKind.SurvivorBan3 => 248,
                    BpElementKind.HunterBan0 => 1756,
                    _ => 1834,
                };
                if (Math.Abs(banX - oldX) < 0.01)
                {
                    value.X = newDefault.X;
                }
            }

            // 2026-11-28 回滚：求生立绘框曾被错误缩到 176.7×209 并加间距；
            // 只把"仍是我们那个错误默认值"的工程恢复成原 186×220 相邻布局，用户自己拖过的保持不动。
            if (kind is BpElementKind.SurvivorPick0 or BpElementKind.SurvivorPick1
                or BpElementKind.SurvivorPick2 or BpElementKind.SurvivorPick3
                or BpElementKind.SurvivorId0 or BpElementKind.SurvivorId1
                or BpElementKind.SurvivorId2 or BpElementKind.SurvivorId3)
            {
                bool isPick = kind is BpElementKind.SurvivorPick0 or BpElementKind.SurvivorPick1
                    or BpElementKind.SurvivorPick2 or BpElementKind.SurvivorPick3;
                int index = kind switch
                {
                    BpElementKind.SurvivorPick1 or BpElementKind.SurvivorId1 => 1,
                    BpElementKind.SurvivorPick2 or BpElementKind.SurvivorId2 => 2,
                    BpElementKind.SurvivorPick3 or BpElementKind.SurvivorId3 => 3,
                    _ => 0,
                };
                double erroneousX = index switch
                {
                    1 => 189.1,
                    2 => 378.2,
                    3 => 567.3,
                    _ => 0,
                };
                bool erroneous = isPick
                    ? value.Y == 826 && value.W == 176.7 && value.H == 209
                    : value.Y == 1049 && value.W == 176.7 && value.H == 32;
                if (erroneous && value.X is double currentX && Math.Abs(currentX - erroneousX) < 0.01)
                {
                    Rect restored = BpElement.DefaultRect(kind);
                    value.X = restored.X;
                    value.Y = restored.Y;
                    value.W = restored.Width;
                    value.H = restored.Height;
                }
            }

            // 全局禁用组扩到 4 行后，GAME 框/文字按 95% 缩放：
            // 旧默认组 (302 高) 与错误中间版 (386 高) 都迁到新的 384.1 高组。
            if ((kind is BpElementKind.GlobalBanSur or BpElementKind.GlobalBanHun)
                && value.Y == 34 && value.H is 302 or 386
                && value.W is double groupWidth
                && Math.Abs(groupWidth - (kind == BpElementKind.GlobalBanSur ? 314 : 74)) < 0.01)
            {
                Rect modern = BpElement.DefaultRect(kind);
                value.X = modern.X;
                value.Y = modern.Y;
                value.W = modern.Width;
                value.H = modern.Height;
            }
 
            ReadElementCore(value, element, "BpPanel", kind.ToString(), warnings);
        }
    }

    /// <summary>
    /// 读 BpPanel / MapPanel 元素 DTO 的公共字段（矩形 / 字号 / 显隐 / 背景）：缺字段 = 默认，
    /// 坏值只回落**这一项**并给一条可读警告，其余元素照常恢复。
    /// </summary>
    private static void ReadElementCore(BpElementDto value, IOverlayElement element,
        string layerName, string elementName, ICollection<string> warnings)
    {
        if (value.X is double x && value.Y is double y && value.W is double w && value.H is double h)
        {
            bool usable = double.IsFinite(x) && double.IsFinite(y)
                          && double.IsFinite(w) && double.IsFinite(h) && w >= 1 && h >= 1;
            if (usable)
            {
                element.Rect = new Rect(x, y, w, h);
            }
            else
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 矩形非法" +
                             $"（{x},{y} {w}×{h}），已用默认 {element.Rect}");
            }
        }
        else if (value.X != null || value.Y != null || value.W != null || value.H != null)
        {
            warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 矩形不完整，已用默认 {element.Rect}");
        }

        if (value.FontSize is double fontSize)
        {
            if (double.IsFinite(fontSize) && fontSize >= 0 && fontSize <= 300)
            {
                element.FontSize = fontSize;
            }
            else
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 字号 {fontSize} 非法（0 或 1–300），已用默认");
                element.FontSize = 0;
            }
        }

        if (value.Visible is bool visible) element.Visible = visible;

        // 1.0.69 P2：背景三件套（缺键 / 空 = 无背景；坏值只回落这一项）。
        if (!string.IsNullOrWhiteSpace(value.BackgroundColor))
        {
            string? color = OverlayBackground.NormalizeColor(value.BackgroundColor);
            if (color == null)
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 背景颜色「{value.BackgroundColor}」" +
                             "无法识别，已按无颜色背景处理");
            }
            else
            {
                element.BackgroundColor = color;
            }
        }

        if (!string.IsNullOrWhiteSpace(value.BackgroundImage))
        {
            string? image = OverlayBackground.NormalizeImagePath(value.BackgroundImage);
            if (image == null)
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 背景图片路径非法" +
                             $"（{value.BackgroundImage}），已按无图片背景处理");
            }
            else
            {
                element.BackgroundImagePath = image;
            }
        }

        if (!string.IsNullOrWhiteSpace(value.BackgroundStretch))
        {
            if (OverlayBackgroundLabels.TryParse(value.BackgroundStretch, out var stretch))
            {
                element.BackgroundStretch = stretch;
            }
            else
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 背景拉伸方式" +
                             $"「{value.BackgroundStretch}」无法识别，已用默认 Fill");
                element.BackgroundStretch = OverlayBackground.DefaultStretch;
            }
        }

        // 1.0.75 P3：文字颜色（缺键 / 空 = 用默认色；坏值只回落这一项）。
        if (!string.IsNullOrWhiteSpace(value.TextColor))
        {
            string? textColor = OverlayBackground.NormalizeColor(value.TextColor);
            if (textColor == null)
            {
                warnings.Add($"overlay 图层 {layerName} 的元素 {elementName} 文字颜色「{value.TextColor}」" +
                             "无法识别，已按默认颜色处理");
            }
            else
            {
                element.TextColor = textColor;
            }
        }
    }

    /// <summary>
    /// 读 MapPanel 的 <c>mapElements</c>：缺键 / 未知元素 / 坏矩形 / 坏字号 / 坏背景都只回落**那一项**，
    /// 其余元素照常恢复（与 <c>bpElements</c> 同一套容错策略）。
    /// </summary>
    private static void ReadMapElements(Dictionary<string, BpElementDto> dto, OverlayLayer layer,
        ICollection<string> warnings)
    {
        foreach (var (key, value) in dto)
        {
            // 1.0.72（用户要求）：地图 BP 左侧只保留「第X场」，「第X局」元素已删除 ——
            // 旧工程里残留的 roundLabel 项**静默忽略**（不当成未知元素报警告）。
            if (key.Equals("roundLabel", StringComparison.OrdinalIgnoreCase)) continue;

            if (!OverlayMapElementLabels.TryParse(key, out OverlayMapElementKind kind))
            {
                warnings.Add($"overlay 图层 MapPanel 的 mapElements 里有未知元素「{key}」，已忽略");
                continue;
            }

            if (value == null)
            {
                warnings.Add($"overlay 图层 MapPanel 的元素 {kind} 内容为空，已用默认值");
                continue;
            }

            OverlayMapElement element = layer.GetMapElement(kind);
            ReadElementCore(value, element, "MapPanel", kind.ToString(), warnings);
        }
    }

    private static bool TryParseKind(string? text, out OverlayLayerKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!Enum.TryParse(text, ignoreCase: true, out kind)) return false;
        return Enum.IsDefined(kind);
    }

    /// <summary>
    /// 读 <c>manualMode</c> / <c>manualPhase</c> 两个键。**刻意不走 DTO 反序列化**：
    /// 这两个值类型坏了（例如 <c>"manualPhase": 3</c>）也只回落到默认 + 一条可读警告，
    /// **不牵连 layers / previewHidden**（用户要求：坏值回落默认 + 可读警告，不影响其它段）。
    /// 缺字段 = 不报警告、保持默认（<c>manualMode = false</c> / <c>manualPhase = BP阶段</c>）。
    /// </summary>
    private void ReadManualSettings(JsonElement section, ICollection<string> warnings)
    {
        ManualMode = false;
        ManualPhase = DefaultManualPhase;

        if (TryGetProperty(section, "manualMode", out var modeElement)
            && modeElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (modeElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
                ManualMode = modeElement.GetBoolean();
            else
                warnings.Add($"overlay 段的 manualMode 不是 true/false（收到 {DescribeKind(modeElement)}），已用默认 false");
        }

        if (TryGetProperty(section, "manualPhase", out var phaseElement)
            && phaseElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (phaseElement.ValueKind == JsonValueKind.String
                && OverlayPhaseLabels.TryParse(phaseElement.GetString(), out var phase))
            {
                ManualPhase = phase;
            }
            else
            {
                string raw = phaseElement.ValueKind == JsonValueKind.String
                    ? phaseElement.GetString() ?? string.Empty
                    : DescribeKind(phaseElement);
                warnings.Add($"overlay 段的 manualPhase「{raw}」无法识别，已用默认 {DefaultManualPhase.Label()}");
            }
        }
    }

    /// <summary>按名字取属性（先精确、再大小写不敏感），缺键返回 false。</summary>
    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value)) return true;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>坏值的可读类型说明（警告里用，不打印整段 JSON）。</summary>
    private static string DescribeKind(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => "数字",
        JsonValueKind.String => "字符串",
        JsonValueKind.Array => "数组",
        JsonValueKind.Object => "对象",
        JsonValueKind.True or JsonValueKind.False => "布尔",
        _ => element.ValueKind.ToString(),
    };

    private static bool TryReadTransform(LayerDto dto, out SourceTransform transform)
    {
        transform = SourceTransform.FullCanvas;
        if (dto.X is not double x || dto.Y is not double y || dto.W is not double w || dto.H is not double h)
            return false;

        var candidate = new SourceTransform(x, y, w, h, dto.LockAspect ?? false);
        if (!candidate.IsUsable) return false;
        transform = candidate;
        return true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        // 内置层没有 id / name / image 三个键时不写 null（老工程读新工程也只会看到熟悉的字段）。
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class OverlayDto
    {
        [JsonPropertyName("previewHidden")] public bool? PreviewHidden { get; set; }
        [JsonPropertyName("layers")] public List<LayerDto>? Layers { get; set; }
    }

    private sealed class LayerDto
    {
        [JsonPropertyName("kind")] public string? Kind { get; set; }

        /// <summary>自定义层的稳定 id（内置层不写；缺字段 = 读入时生成）。</summary>
        [JsonPropertyName("id")] public string? Id { get; set; }

        /// <summary>自定义层的名字（内置层不写）。</summary>
        [JsonPropertyName("name")] public string? Name { get; set; }

        /// <summary>自定义图片的相对路径（非核心层的背景图 / 自定义层的内容，核心层永不写）。</summary>
        [JsonPropertyName("image")] public string? Image { get; set; }

        [JsonPropertyName("visible")] public bool? Visible { get; set; }
        [JsonPropertyName("zIndex")] public int? ZIndex { get; set; }
        [JsonPropertyName("x")] public double? X { get; set; }
        [JsonPropertyName("y")] public double? Y { get; set; }
        [JsonPropertyName("w")] public double? W { get; set; }
        [JsonPropertyName("h")] public double? H { get; set; }
        [JsonPropertyName("lockAspect")] public bool? LockAspect { get; set; }

        /// <summary>BpPanel 专用队名字号：0 / 缺省 = 自动，28–48 = 固定（只对 BpPanel 写出）。</summary>
        [JsonPropertyName("teamNameFontSize")] public int? TeamNameFontSize { get; set; }

        /// <summary>BpPanel 元素配置（1.0.43；只对 BpPanel 写出，键 = 元素 camelCase 名）。</summary>
        [JsonPropertyName("bpElements")] public Dictionary<string, BpElementDto>? BpElements { get; set; }

        /// <summary>MapPanel 元素配置（1.0.69 P2；只对 MapPanel 写出，键 = 元素 camelCase 名）。</summary>
        [JsonPropertyName("mapElements")] public Dictionary<string, BpElementDto>? MapElements { get; set; }

        public static LayerDto From(OverlayLayer layer) => new()
        {
            Kind = layer.Kind.JsonName(),
            Id = layer.IsCustom ? layer.Id : null,
            Name = layer.IsCustom ? layer.DisplayName : null,
            Image = layer.ImagePath,
            Visible = layer.Visible,
            ZIndex = layer.ZIndex,
            X = layer.Transform.X,
            Y = layer.Transform.Y,
            W = layer.Transform.W,
            H = layer.Transform.H,
            LockAspect = layer.Transform.LockAspect,
            TeamNameFontSize = layer.Kind == OverlayLayerKind.BpPanel && layer.TeamNameFontSize > 0
                 ? layer.TeamNameFontSize
                 : null,
            BpElements = layer.Kind == OverlayLayerKind.BpPanel
                ? layer.BpElements.ToDictionary(pair => pair.Key.JsonName(), pair => BpElementDto.From(pair.Value))
                : null,
            MapElements = layer.Kind == OverlayLayerKind.MapPanel
                ? layer.MapElements.ToDictionary(pair => pair.Key.JsonName(), pair => BpElementDto.From(pair.Value))
                : null,
         };
    }

    /// <summary>
    /// BpPanel / MapPanel 单个元素的持久化形状（缺字段 = 默认）。
    /// 背景字段（1.0.69 P2）：<c>backgroundColor</c> / <c>backgroundImage</c> / <c>backgroundStretch</c>；
    /// 没有背景 / 默认 Fill 时不写键，旧版 1.0.69 读到新工程只会忽略未知键。
    /// </summary>
    private sealed class BpElementDto
    {
        [JsonPropertyName("x")] public double? X { get; set; }
        [JsonPropertyName("y")] public double? Y { get; set; }
        [JsonPropertyName("w")] public double? W { get; set; }
        [JsonPropertyName("h")] public double? H { get; set; }

        /// <summary>0 / 缺省 = 默认字号；1–300 = 固定字号。</summary>
        [JsonPropertyName("fontSize")] public double? FontSize { get; set; }

        [JsonPropertyName("visible")] public bool? Visible { get; set; }

        /// <summary>背景颜色（#AARRGGBB / #RRGGBB；空 = 无颜色背景）。</summary>
        [JsonPropertyName("backgroundColor")] public string? BackgroundColor { get; set; }

        /// <summary>背景图片（相对数据目录；绝对路径容错；空 = 无图片背景）。</summary>
        [JsonPropertyName("backgroundImage")] public string? BackgroundImage { get; set; }

        /// <summary>背景图片拉伸方式（fill / uniform / uniformToFill / none；缺省 = fill）。</summary>
        [JsonPropertyName("backgroundStretch")] public string? BackgroundStretch { get; set; }

        /// <summary>文字颜色（#AARRGGBB / #RRGGBB；空 = 用默认色）。1.0.75 P3 用户自定义。</summary>
        [JsonPropertyName("textColor")] public string? TextColor { get; set; }

        public static BpElementDto From(IOverlayElement element) => new()
        {
            X = element.Rect.X,
            Y = element.Rect.Y,
            W = element.Rect.Width,
            H = element.Rect.Height,
            FontSize = element.FontSize,
            Visible = element.Visible,
            BackgroundColor = string.IsNullOrWhiteSpace(element.BackgroundColor) ? null : element.BackgroundColor,
            BackgroundImage = string.IsNullOrWhiteSpace(element.BackgroundImagePath) ? null : element.BackgroundImagePath,
            BackgroundStretch = element.BackgroundStretch == OverlayBackground.DefaultStretch
                ? null
                : element.BackgroundStretch.JsonName(),
            TextColor = string.IsNullOrWhiteSpace(element.TextColor) ? null : element.TextColor,
        };
    }
}

/// <summary>
/// 一张已经渲染好的 overlay 图层位图（BGRA，**预乘 alpha / Pbgra32**）。
/// 合成器只做位图搬运与 alpha 混合，绝不在每帧重建 WPF 可视树。
/// </summary>
public sealed class OverlayBitmap
{
    private bool[]? _opaqueRows;

    public OverlayBitmap(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "overlay 位图尺寸必须为正");
        Width = width;
        Height = height;
        Stride = width * 4;
        if (pixels.Length < Stride * height)
            throw new ArgumentException($"overlay 位图数据太小：需要 {Stride * height} 字节，实际 {pixels.Length}", nameof(pixels));
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    /// <summary>BGRA、预乘 alpha、自上而下。</summary>
    public byte[] Pixels { get; }

    /// <summary>这一行是否全部 alpha=255（合成器可走整行 memcpy 快路径）。</summary>
    public bool IsRowOpaque(int y)
    {
        if (y < 0 || y >= Height) return false;

        bool[] rows = _opaqueRows ??= BuildOpaqueRows();
        return rows[y];
    }

    private bool[] BuildOpaqueRows()
    {
        var rows = new bool[Height];
        for (int y = 0; y < Height; y++)
        {
            int offset = y * Stride;
            bool opaque = true;
            for (int x = 0; x < Width; x++)
            {
                if (Pixels[offset + x * 4 + 3] == 0xFF) continue;
                opaque = false;
                break;
            }

            rows[y] = opaque;
        }

        return rows;
    }

    /// <summary>纯色位图（自检像素断言用）。alpha &lt; 255 时按预乘 alpha 写入。</summary>
    public static OverlayBitmap Solid(int width, int height, byte b, byte g, byte r, byte a = 0xFF)
    {
        var pixels = new byte[width * height * 4];
        byte pb = (byte)(b * a / 255);
        byte pg = (byte)(g * a / 255);
        byte pr = (byte)(r * a / 255);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pb;
            pixels[i + 1] = pg;
            pixels[i + 2] = pr;
            pixels[i + 3] = a;
        }

        return new OverlayBitmap(width, height, pixels);
    }

    public override string ToString() => $"{Width}x{Height} BGRA（预乘 alpha）";
}

/// <summary>
/// **呼吸 / 脉冲动画叠加项**（1.0.61）：一张小位图 + 画布坐标矩形 + 当前 alpha。
///
/// <para><b>为什么独立于图层位图</b>：待选高亮框（<c>pickingBorder.png</c>）要每秒在 0.25 ↔ 1.0 之间往复，
/// 但图层位图只在内容变化时重建一次。渲染器把边框从图层位图里**拿掉**，只记录
/// "本地矩形 + 素材名"，每帧由 <see cref="OverlayPulseAnimation"/> 的累计时间算出 alpha；
/// 合成器在对应图层画完之后按矩形画这张**已经缓存好的**素材位图（走现有最近邻缩放路径），
/// 所以 60fps 呼吸期间 <c>OverlayRenderer.RenderCount</c> 完全不增长。</para>
///
/// <para><see cref="Rect"/> 是**画布坐标**（1920×1080 画布，不含层内偏移）；
/// <see cref="LayerId"/> 指出它属于哪个图层（合成时紧跟该层、在更高 ZIndex 的层之下）；
/// <see cref="SlotKey"/> 用于检测"当前待选槽位变了" → 重置呼吸相位。</para>
/// </summary>
public sealed record OverlayPulseItem(
    string LayerId,
    string Asset,
    Rect Rect,
    double Alpha,
    OverlayBitmap Bitmap,
    string SlotKey = "")
{
    /// <summary>这一帧是否真的会画（alpha &gt; 0 且位图有效）。</summary>
    public bool IsVisible => Alpha > 0 && Bitmap.Width > 0 && Bitmap.Height > 0;

    /// <summary>矩形坐标都是有限数、宽高 ≥ 1（否则合成器跳过，不崩）。</summary>
    public bool HasUsableRect
        => double.IsFinite(Rect.X) && double.IsFinite(Rect.Y)
           && double.IsFinite(Rect.Width) && double.IsFinite(Rect.Height)
           && Rect.Width >= 1 && Rect.Height >= 1;

    public override string ToString()
        => $"{Asset}@{Rect.X:0.#},{Rect.Y:0.#} {Rect.Width:0.#}×{Rect.Height:0.#} alpha {Alpha:0.000}";
}

/// <summary>
/// 合成器要画的一个 overlay 图层（位图 + 变换 + 层级 + **合成 alpha**）。
///
/// <para><see cref="Alpha"/> 是阶段淡入淡出的结果（0..1）：<c>0</c> = 这一帧不画
/// （阶段不命中 / 已淡出），<c>1</c> = 原样叠加，中间值按预乘 alpha 缩放后再混合。
/// 它**只影响合成**，不参与位图缓存 key —— 所以切换阶段不会重渲染可视树。</para>
///
/// <para><b>1.0.48 逐槽交叉淡化</b>：<see cref="OldBitmap"/> / <see cref="ChangedRects"/> /
/// <see cref="OldAlpha"/> 三个字段描述"新位图之上再叠一份**只在变化槽矩形内**的旧位图"。
/// 合成顺序 = 先整张新位图（alpha = <see cref="Alpha"/>），再把旧位图裁剪到
/// <see cref="ChangedRects"/>（画布坐标）、以 <see cref="Alpha"/> × <see cref="OldAlpha"/> 叠加。
/// 未变化的格子完全没有旧位图写入，所以全程 = 新位图（不变暗、不闪烁）。</para>
/// </summary>
public sealed record OverlayDrawItem(
    OverlayLayerKind Kind,
    SourceTransform Transform,
    OverlayBitmap Bitmap,
    int ZIndex,
    double Alpha = 1.0,
    string Id = "")
{
    /// <summary>
    /// 交叉淡化的**旧位图**（1.0.48）。null = 这一帧不做逐槽淡化（常规单份位图）。
    /// 过渡期间它来自缓存（确认前那次渲染），绝不逐帧重建。
    /// </summary>
    public OverlayBitmap? OldBitmap { get; init; }

    /// <summary>
    /// 旧位图只在这些**画布坐标**矩形内叠加（= 角色变了的 pick 槽）。
    /// 空数组 / 没有 <see cref="OldBitmap"/> 时整条旧位图路径不执行。
    /// </summary>
    public IReadOnlyList<Rect> ChangedRects { get; init; } = Array.Empty<Rect>();

    /// <summary>旧位图的合成 alpha（0..1；与 <see cref="Alpha"/> 相乘后使用）。</summary>
    public double OldAlpha { get; init; }

    /// <summary>
    /// **呼吸叠加项**（1.0.61）：本层位图（以及逐槽交叉淡化的旧位图）画完之后，再按画布矩形叠上去的
    /// 小位图。它只影响合成 alpha，**不参与位图缓存 key**；空数组 = 这一层没有动画叠加项。
    /// </summary>
    public IReadOnlyList<OverlayPulseItem> Pulses { get; init; } = Array.Empty<OverlayPulseItem>();

    /// <summary>这一帧有没有呼吸叠加项要画。</summary>
    public bool HasPulses => Pulses.Count > 0;

    /// <summary>这一帧是否真的会画"旧位图裁剪叠加"（旧位图 + 非空矩形 + alpha &gt; 0）。</summary>
    public bool HasOldOverlay => OldBitmap is { Width: > 0, Height: > 0 } && OldAlpha > 0 && ChangedRects.Count > 0;

    /// <summary>这一帧是否真的会被画进画布（alpha &gt; 0）。</summary>
    public bool IsVisible => Alpha > 0;

    public override string ToString() => $"{Kind} z{ZIndex} {Transform} alpha {Alpha:0.000}" +
        (HasOldOverlay ? $" + 旧位图@[{string.Join(",", ChangedRects.Select(rect => $"{rect.X:0.#},{rect.Y:0.#},{rect.Width:0.#}×{rect.Height:0.#}"))}] alpha {OldAlpha:0.000}" : string.Empty) +
        (HasPulses ? $" + 呼吸框×{Pulses.Count}" : string.Empty);
}

/// <summary>
/// 一次渲染结果 = 当前所有可见图层的不可变快照。
/// <see cref="Version"/> 是数据版本；合成线程只读这份对象，不访问 WPF。
/// </summary>
public sealed class OverlayRenderFrame
{
    public static OverlayRenderFrame Empty { get; } =
        new(0, Array.Empty<OverlayDrawItem>(), 0, 0, 0, OverlayPhase.Idle, false);

    public OverlayRenderFrame(long version, IReadOnlyList<OverlayDrawItem> items,
        int renderedLayers, double renderMilliseconds, int totalRenderCount,
        OverlayPhase phase = OverlayPhase.Idle, bool animating = false,
        IReadOnlyList<OverlayPulseItem>? pulses = null)
    {
        Version = version;
        Items = items;
        Pulses = pulses ?? Array.Empty<OverlayPulseItem>();
        RenderedLayers = renderedLayers;
        RenderMilliseconds = renderMilliseconds;
        TotalRenderCount = totalRenderCount;
        Phase = phase;
        IsAnimating = animating;
    }

    public long Version { get; }

    /// <summary>所有**已渲染**的图层（含当前阶段 alpha = 0 的层：它们在缓存里，合成时跳过）。</summary>
    public IReadOnlyList<OverlayDrawItem> Items { get; }

    /// <summary>
    /// 这一帧所有图层的**呼吸叠加项**（1.0.61，按图层 ZIndex 升序展开）：画布坐标矩形 + 当前 alpha。
    /// 它只是给自检 / 诊断看的扁平列表；合成按 <see cref="OverlayDrawItem.Pulses"/> 紧跟各自图层绘制。
    /// </summary>
    public IReadOnlyList<OverlayPulseItem> Pulses { get; }

    /// <summary>这一帧的呼吸叠加项数量（0 = 当前没有待选高亮框）。</summary>
    public int PulseCount => Pulses.Count;

    /// <summary>这一帧有没有呼吸叠加项。</summary>
    public bool HasPulses => Pulses.Count > 0;

    /// <summary>这一帧生效的阶段（自动 = 快照阶段 / 手动 = 用户选的阶段）。</summary>
    public OverlayPhase Phase { get; }

    /// <summary>这一帧是不是还在淡入淡出过程中。</summary>
    public bool IsAnimating { get; }

    /// <summary>本次调用**真的**重建了几个图层的 WPF 可视树（缓存命中时为 0）。</summary>
    public int RenderedLayers { get; }

    public double RenderMilliseconds { get; }

    /// <summary>自渲染器创建以来累计的图层重渲染次数。</summary>
    public int TotalRenderCount { get; }

    /// <summary>这一帧**真的会画进画布**的图层（alpha &gt; 0），按 ZIndex 升序。</summary>
    public IReadOnlyList<OverlayDrawItem> VisibleItems
        => Items.Where(item => item.IsVisible).OrderBy(item => item.ZIndex).ToList();

    /// <summary>这一帧可见的图层数（alpha &gt; 0）。</summary>
    public int VisibleCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].IsVisible) count++;
            }

            return count;
        }
    }

    /// <summary>有没有任何一层会真的画出来（全被阶段隐藏时 = false，合成线程就不必重算）。</summary>
    public bool HasItems
    {
        get
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].IsVisible) return true;
            }

            return false;
        }
    }

    public int Count => Items.Count;

    public override string ToString()
        => $"overlay v{Version} · {Phase.Label()} · {Items.Count} 层（可见 {VisibleCount}）· " +
           $"本次重渲染 {RenderedLayers} 层 · 累计 {TotalRenderCount} 次" +
           (IsAnimating ? " · 淡入淡出中" : string.Empty) +
           (HasPulses ? $" · 呼吸框 {Pulses.Count}" : string.Empty);
}
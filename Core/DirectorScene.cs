using System.Collections.ObjectModel;

namespace EsportsDirector.Core;

/// <summary>
/// 场景里的一项：引用某个源 + 自己的可见性与**变换矩形**。
/// 模型与 OBS 的场景项一致（visible / pos / size），画布坐标系是 1920×1080。
///
/// 1.0.21 起变换是"画布坐标下的 X/Y/W/H"（<see cref="SourceTransform"/>），不再是
/// "按源尺寸乘一个缩放系数"：源默认保持**原始尺寸、左上角对齐 (0,0)**，画布比源大的地方合成结果是
/// alpha=0（透明），拖动 / 缩放直接改这个矩形（见 <see cref="SourceTransformEditor"/>）。
/// </summary>
public sealed class SceneItem : ObservableObject
{
    private bool _visible = true;
    private SourceTransform _transform;

    public SceneItem(DirectorSource source)
    {
        Source = source;
        _transform = DefaultTransform(source);
    }

    public DirectorSource Source { get; }

    public Guid SourceId => Source.Id;

    public string Name => Source.Name;

    public bool Visible
    {
        get => _visible;
        set => Set(ref _visible, value);
    }

    /// <summary>
    /// 画布坐标下的变换矩形。整体替换（引用原子赋值），合成线程读到的永远是一个完整快照。
    /// 写入时统一夹到 W/H ≥ 1；X/Y 允许为负（超出画布的部分被裁掉）。
    /// </summary>
    public SourceTransform Transform
    {
        get => _transform;
        set => Set(ref _transform, (value ?? SourceTransform.FullCanvas).Normalized());
    }

    public double X
    {
        get => _transform.X;
        set => Transform = _transform with { X = value };
    }

    public double Y
    {
        get => _transform.Y;
        set => Transform = _transform with { Y = value };
    }

    public double W
    {
        get => _transform.W;
        set => Transform = _transform with { W = value };
    }

    public double H
    {
        get => _transform.H;
        set => Transform = _transform with { H = value };
    }

    /// <summary>锁定宽高比（工程里持久化；界面上的 Shift 是临时保持比例）。</summary>
    public bool LockAspect
    {
        get => _transform.LockAspect;
        set => Transform = _transform with { LockAspect = value };
    }

    /// <summary>一次写完矩形（自检 / 场景初始化用，避免 4 次 PropertyChanged）。</summary>
    public void SetTransform(double x, double y, double w, double h, bool lockAspect = false)
        => Transform = new SourceTransform(x, y, w, h, lockAspect);

    /// <summary>
    /// 默认变换：**原始尺寸、左上角对齐 (0,0)**（1.0.22 用户要求）。取不到原始尺寸时退回铺满画布。
    /// 工程文件缺 w/h 字段时也走这里（见 <see cref="SourceTransform.FromPersisted"/>）。
    /// </summary>
    public static SourceTransform DefaultTransform(DirectorSource source)
    {
        if (source is IVideoFrameProvider provider)
        {
            var (width, height) = provider.NativeSize;
            if (width > 0 && height > 0)
                return SourceTransform.ForNative(width, height, DirectorScene.CanvasWidth, DirectorScene.CanvasHeight);
        }

        return new SourceTransform(0, 0, DirectorScene.CanvasWidth, DirectorScene.CanvasHeight);
    }

    /// <summary>
    /// "拉伸铺满画布"（OBS 的 Stretch to screen）：X=Y=0、W/H = 画布尺寸。
    /// 旧行为（把源拉满画布）在这里保留成一个显式动作，而不是新建场景项的默认值。
    /// </summary>
    public void FitToCanvas()
        => Transform = new SourceTransform(0, 0, DirectorScene.CanvasWidth, DirectorScene.CanvasHeight);

    /// <summary>恢复默认变换（原始尺寸、左上角 (0,0)）。</summary>
    public void ResetTransform() => Transform = DefaultTransform(Source);

    /// <summary>复制一份场景项（同源、同可见性、同变换）。供"复制 / 克隆场景项"使用。</summary>
    public SceneItem Clone()
        => new(Source)
        {
            Visible = Visible,
            Transform = Transform,
        };
}

/// <summary>
/// 视频源对外暴露原始尺寸的小接口（场景项用它算默认变换 = 原始尺寸 + 左上角 (0,0)）。
/// </summary>
public interface IVideoFrameProvider
{
    (int Width, int Height) NativeSize { get; }
}

/// <summary>
/// 场景。对应 OBS 的 obs_scene：一个 1920x1080 的画布，里面是若干带变换的场景项。
/// </summary>
public sealed class DirectorScene : ObservableObject
{
    public const double CanvasWidth = 1920;
    public const double CanvasHeight = 1080;

    private string _name;

    public DirectorScene(string name) => _name = name;

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public ObservableCollection<SceneItem> Items { get; } = new();

    public SceneItem Add(DirectorSource source)
    {
        var existing = Items.FirstOrDefault(i => i.SourceId == source.Id);
        if (existing != null) return existing;

        var item = new SceneItem(source);
        Items.Add(item);
        return item;
    }

    public void Remove(DirectorSource source)
    {
        var item = Items.FirstOrDefault(i => i.SourceId == source.Id);
        if (item != null) Items.Remove(item);
    }
}
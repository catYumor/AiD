namespace EsportsDirector.Core;

/// <summary>
/// 所有源的基类。对应 OBS 的 obs_source：有名字、有开关、有音频/视频能力标志、
/// 有自己的状态文本，并且可以被加到场景里。
/// </summary>
public abstract class DirectorSource : ObservableObject, IDisposable
{
    private string _name;
    private bool _enabled = true;
    private string _status = string.Empty;

    protected DirectorSource(string name) => _name = name;

    /// <summary>源的唯一 id（OBS 里也是 uuid）。</summary>
    public Guid Id { get; } = Guid.NewGuid();

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
                Raise(nameof(DisplayName));
        }
    }

    /// <summary>
    /// 界面显示名：只留来源文件 / 应用本身的名字。
    /// 旧工程里自动加过的「 · 音频 / · 声音 / · 音乐」等类型尾巴在显示层去掉，
    /// 不改模型里的 Name，避免破坏唯一名和已有工程。
    /// </summary>
    public string DisplayName
    {
        get
        {
            string name = _name?.Trim() ?? string.Empty;
            string[] suffixes =
            {
                " · 音频", " · 声音", " · 音乐", " · 音效",
                " 音频", " 声音", " 音乐", " 音效",
            };
            foreach (string suffix in suffixes)
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    name = name[..^suffix.Length].TrimEnd();
                    break;
                }
            }
            return name;
        }
    }

    public abstract SourceKind Kind { get; }

    /// <summary>种类的中文名（界面直接绑它，省掉一个转换器）。</summary>
    public virtual string KindText => Kind.DisplayName() + "  " + Kind.Glyph();

    /// <summary>该源是否提供视频（可被场景渲染）。</summary>
    public virtual bool HasVideo => false;

    /// <summary>该源是否提供音频（会被混音器读取）。</summary>
    public virtual bool HasAudio => false;

    /// <summary>
    /// 列表行里是否显示 ⚙（打开这个源的设置）。目前只有本地媒体源（视频文件 / 图片文件）有设置：
    /// 换文件、改「循环播放 / 播完即停」。
    /// </summary>
    public virtual bool HasSettings => false;

    /// <summary>OBS 的 "source active"：关掉后不采集、不参与混音。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (Set(ref _enabled, value)) OnEnabledChanged(value);
        }
    }

    /// <summary>给状态栏/列表显示的一句话状态，例如 "1920x1080 @ 60fps" 或 "已停止：设备被占用"。</summary>
    public string Status
    {
        get => _status;
        protected set => Set(ref _status, value);
    }

    public bool IsDisposed { get; private set; }

    protected virtual void OnEnabledChanged(bool enabled) { }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeCore() { }
}

using EsportsDirector.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EsportsDirector.Core;

/// <summary>
/// 音频源基类。对应 OBS 的 obs_source（带 AUDIO 标志）+ obs_source_get_volume / muted / monitoring。
///
/// 结构完全照 OBS 的分层来：
///   采集设备 (IWaveIn) → 环形缓冲 → [混音线程拉取] 声道映射 → 重采样到 48k → 推子增益 → 电平表
/// 每个源一条独立链路，音量只作用在自己这条链上，所以天然可以逐个单独调节。
/// </summary>
public abstract class AudioSourceBase : DirectorSource
{
    public const int MixSampleRate = 48000;
    public const int MixChannels = 2;

    private readonly TimeSpan _bufferDuration;
    private IWaveIn? _capture;
    private BufferedWaveProvider? _ring;
    private volatile ISampleProvider? _tail;
    private int _restartAttempts;

    protected AudioSourceBase(string name, TimeSpan? bufferDuration = null) : base(name)
        => _bufferDuration = bufferDuration ?? TimeSpan.FromMilliseconds(300);

    public override bool HasAudio => true;

    /// <summary>post-fader 电平表（OBS 默认也是 post-fader）。</summary>
    public PeakMeter Meter { get; } = new();

    private double _volumeDb;
    /// <summary>推子音量（dB）。0 = 原始增益，-100 = -∞。</summary>
    public double VolumeDb
    {
        get => _volumeDb;
        set
        {
            if (Set(ref _volumeDb, Math.Clamp(value, VolumeMath.MinDb, VolumeMath.MaxDb)))
            {
                Raise(nameof(VolumeText));
                Raise(nameof(FaderPosition));
                Raise(nameof(EffectiveGain));
            }
        }
    }

    private bool _muted;
    public bool Muted
    {
        get => _muted;
        set
        {
            if (Set(ref _muted, value))
            {
                Raise(nameof(EffectiveGain));
                Raise(nameof(MuteText));
            }
        }
    }

    private MonitoringType _monitoring = MonitoringType.MonitorAndOutput;
    /// <summary>OBS 的 monitoring：是否把这一路送进监听输出。</summary>
    public MonitoringType Monitoring
    {
        get => _monitoring;
        set => Set(ref _monitoring, value);
    }

    /// <summary>推子位置 0..1（三次曲线）。</summary>
    public double FaderPosition
    {
        get => VolumeMath.DbToFader(VolumeDb);
        set => VolumeDb = VolumeMath.FaderToDb(value);
    }

    public string VolumeText => VolumeMath.FormatDb(VolumeDb);

    public string MuteText => Muted ? "取消静音" : "静音";

    /// <summary>实际乘到样本上的线性增益（含静音/禁用）。</summary>
    public double EffectiveGain => (Enabled && !Muted) ? VolumeMath.DbToMul(VolumeDb) * PlaybackGain : 0.0;

    private double _playbackGain = 1.0;

    /// <summary>
    /// 流程播放淡入淡出增益（只由 AudioFlowPlayer 改；不写推子、不持久化）。
    /// 默认 1，不改变用户推子 / 电平；fade 时只衰减最终输出。
    /// </summary>
    public double PlaybackGain
    {
        get => _playbackGain;
        set
        {
            if (!Set(ref _playbackGain, Math.Clamp(value, 0.0, 1.0))) return;
            Raise(nameof(EffectiveGain));
        }
    }

    /// <summary>采集格式描述，给界面显示用。</summary>
    public string CaptureFormatText { get; private set; } = "未启动";

    public bool IsRunning => _capture != null;

    /// <summary>由子类提供具体采集对象（已初始化、WaveFormat 可读、但尚未 StartRecording）。</summary>
    protected abstract IWaveIn CreateCapture();

    /// <summary>当前采集对象（子类做诊断/特化用）。</summary>
    protected IWaveIn? Capture => _capture;

    /// <summary>子类可覆盖：采集结束后的额外处理（例如进程退出）。</summary>
    protected virtual void OnCaptureStopped(Exception? error) { }

    public void Start()
    {
        if (IsDisposed || _capture != null) return;
        try
        {
            IWaveIn capture = CreateCapture();

            // 有些采集对象（进程回环）必须先激活设备才能知道采集格式，
            // 所以要在建环形缓冲之前先 Prepare，且这一波必须完成在 StartRecording 之前。
            if (capture is IPreparableCapture preparable) preparable.Prepare();

            var ring = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = _bufferDuration,
                DiscardOnBufferOverflow = true,   // 防止延迟越积越大（OBS 也是丢旧不丢新）
                ReadFully = true,                 // 欠载补零：混音是"求和"，缺样必须算静音
            };

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;

            _capture = capture;
            _ring = ring;
            CaptureFormatText = capture is ProcessLoopbackCapture pl && !string.IsNullOrEmpty(pl.CaptureFormatText)
                ? pl.CaptureFormatText
                : DescribeFormat(capture.WaveFormat);
            BuildChain(ring);
            capture.StartRecording();
            _restartAttempts = 0;
            Status = "运行中 · " + CaptureFormatText;
        }
        catch (Exception ex)
        {
            Status = "启动失败：" + ex.Message;
            Cleanup();
        }
    }

    public void Stop()
    {
        var capture = _capture;
        Cleanup();
        if (capture != null)
        {
            try { capture.StopRecording(); } catch { /* 设备已消失，忽略 */ }
            try { capture.Dispose(); } catch { }
        }
        Status = "已停止";
    }

    private void Cleanup()
    {
        _tail = null;
        var capture = _capture;
        if (capture != null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
        }
        _capture = null;
        _ring = null;
        Meter.Reset();
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var ring = _ring;
        if (ring == null || e.BytesRecorded <= 0) return;
        try { ring.AddSamples(e.Buffer, 0, e.BytesRecorded); }
        catch { /* 环形缓冲在关闭瞬间可能已被释放 */ }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        Status = e.Exception == null ? "采集已停止" : "采集中断：" + e.Exception.Message;
        OnCaptureStopped(e.Exception);
    }

    /// <summary>在混音线程被调用：把 post-fader 的立体声 48k 样本写进 destination[0..count)。</summary>
    public void Read(float[] destination, int count)
    {
        var tail = _tail;
        if (tail == null)
        {
            Array.Clear(destination, 0, count);
            return;
        }

        int read;
        try
        {
            read = tail.Read(destination, 0, count);
        }
        catch (Exception ex)
        {
            Status = "音频链路异常：" + ex.Message;
            read = 0;
        }

        if (read < count) Array.Clear(destination, read, count - read);
    }

    /// <summary>采集格式 → 混音内部格式（48k 立体声 float）的链路。</summary>
    private void BuildChain(BufferedWaveProvider ring)
    {
        ISampleProvider sp = ring.ToSampleProvider();
        sp = new ChannelMapSampleProvider(sp, ChannelMapMode.ToStereo, MixChannels);
        if (sp.WaveFormat.SampleRate != MixSampleRate)
            sp = new WdlResamplingSampleProvider(sp, MixSampleRate);
        sp = new GainSampleProvider(sp, Meter, () => (float)EffectiveGain);
        _tail = sp;
    }

    protected static string DescribeFormat(WaveFormat format)
        => $"{format.SampleRate} Hz · {format.Channels} ch · {format.BitsPerSample} bit {format.Encoding}";

    protected override void OnEnabledChanged(bool enabled)
    {
        if (enabled && _capture == null) Start();
        Raise(nameof(EffectiveGain));
    }

    /// <summary>设备被拔出/占用时的自动重连（OBS 会重新枚举并重连源）。</summary>
    protected void ScheduleRestart()
    {
        if (IsDisposed || !Enabled) return;
        if (Interlocked.Increment(ref _restartAttempts) > 10) return;
        var timer = new System.Timers.Timer(1500) { AutoReset = false };
        timer.Elapsed += (_, _) =>
        {
            timer.Dispose();
            if (IsDisposed || !Enabled || _capture != null) return;
            Stop();
            Start();
        };
        timer.Start();
    }

    protected override void DisposeCore() => Stop();
}

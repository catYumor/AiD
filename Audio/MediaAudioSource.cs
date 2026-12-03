using System.Diagnostics;
using EsportsDirector.Core;
using NAudio.Wave;

namespace EsportsDirector.Audio;

/// <summary>
/// **本地媒体文件的声音**（2.1.0，用户 m13695：「视频的音频自动同步到音频流」）。
///
/// <para>它是一路普通的 <see cref="AudioSourceBase"/>：进主混音器、在「音频流」面板里是一个带推子 /
/// 静音 / 电平表的源，工程里单独存一项（<c>media_audio</c>）。它和一条视频文件源建立
/// <see cref="LinkedVideoSourceId"/> 关联 —— 添加视频文件时自动配对创建，删视频时级联删除。</para>
///
/// <para><b>播放门控</b>：和视频一样，只有「列表里勾选显示 + 当前被流与控件控制选中」时才真正出声
/// （<see cref="SetPlaybackGate"/>）；暂停时解码线程空转等待，混音拿到的是静音，音画同开同停。</para>
///
/// <para><b>解码</b>：用 NAudio 的 <see cref="MediaFoundationReader"/>（系统 Media Foundation）解码成 PCM，
/// 再交给基类的环形缓冲 / 重采样 / 推子链路 —— 不自己读环形缓冲，遵守 §6.2 的单消费者约定。</para>
/// </summary>
public sealed class MediaAudioSource : AudioSourceBase
{
    /// <summary>还没开始播放时的状态（自检 / 界面共用）。</summary>
    public const string WaitingStatus = "等待显示（勾选并选中该流后开始播放）";

    /// <summary>门控关掉后的状态。</summary>
    public const string PausedStatus = "已暂停（视频未显示时不播放）";

    /// <summary>打不开文件时的状态前缀。</summary>
    public const string OpenFailedPrefix = "打开失败：";

    private string _filePath;
    private volatile bool _shouldPlay;
    private bool _loop;
    private MediaAudioCapture? _capture;

    public MediaAudioSource(string name, string filePath, bool loop = true)
        : base(name, TimeSpan.FromMilliseconds(600))
    {
        _filePath = filePath;
        _loop = loop;
        Status = WaitingStatus;
    }

    public override SourceKind Kind => SourceKind.MediaAudio;

    /// <summary>媒体文件路径（工程里存它）。</summary>
    public string FilePath => _filePath;

    /// <summary>跟随视频的循环方式：循环播放时 EOF 回到 0 继续，否则播完就停。</summary>
    public bool Loop => _loop;

    /// <summary>当前视频文件源的门控是否打开（诊断 / 自检用）。</summary>
    public bool ShouldPlay => _shouldPlay;

    /// <summary>
    /// 配对的那条**视频文件源**的 <see cref="DirectorSource.Id"/>；null = 独立音频源。
    /// 与窗口联动音频（<c>ApplicationAudioSource.LinkedVideoSourceId</c>）同一套模型：
    /// 只在音频源一侧记、不双向存状态，读工程时用旧 id → 新实例重映射。
    /// </summary>
    public Guid? LinkedVideoSourceId { get; internal set; }

    /// <summary>改循环方式（跟视频那边 ⚙ 里的播放方式保持一致）。</summary>
    public void SetLoop(bool loop) => _loop = loop;

    /// <summary>换文件（视频那边换文件时一起换）。</summary>
    public void SetFile(string filePath)
    {
        if (string.Equals(_filePath, filePath, StringComparison.OrdinalIgnoreCase)) return;
        bool wasPlaying = IsRunning;
        Stop();
        _filePath = filePath;
        Status = _shouldPlay ? "已停止" : WaitingStatus;
        if (wasPlaying && _shouldPlay) Start();
    }

    /// <summary>
    /// 播放门控：true = 视频正在显示（流与控件控制选中它，优先级高于列表勾选），开始 / 继续出声；
    /// false = 暂停（解码线程停住，混音输出静音，但源本身还在混音器里）。
    /// </summary>
    public void SetPlaybackGate(bool play)
    {
        if (_shouldPlay == play) return;
        _shouldPlay = play;
        if (!play)
        {
            PlaybackRestartPending = true;
            return;
        }

        // 2.3.1：视频重新开始播放时，联动音频也从头开始（不能停在上次的暂停位置）。
        if (PlaybackRestartPending && Enabled)
        {
            PlaybackRestartPending = false;
            Stop();
            Start();
            return;
        }

        if (!IsRunning && Enabled) Start();
    }

    /// <summary>下次门控打开时是否要从头重播（视频那边关掉门控时置 true）。</summary>
    internal bool PlaybackRestartPending { get; private set; } = true;

    protected override IWaveIn CreateCapture()
    {
        var capture = new MediaAudioCapture(_filePath, _loop, () => _shouldPlay);
        _capture = capture;
        return capture;
    }

    /// <summary>这个媒体文件里到底有没有声音（没有就不自动配音频源）。</summary>
    public static bool HasAudioTrack(string filePath)
    {
        try
        {
            using var reader = new MediaFoundationReader(filePath);
            return reader.WaveFormat is { SampleRate: > 0, Channels: > 0 };
        }
        catch (Exception ex)
        {
            Trace.WriteLine("[MediaAudio] 探测音轨失败 " + filePath + ": " + ex.Message);
            return false;
        }
    }
}

/// <summary>
/// 把 <see cref="MediaFoundationReader"/> 解出来的 PCM 按真实时间喂给 <see cref="AudioSourceBase"/> 的
/// 环形缓冲 —— 做成一个假的 <see cref="IWaveIn"/>，这样重采样 / 推子 / 电平表 / 静音全部复用现成链路。
/// </summary>
internal sealed class MediaAudioCapture : IWaveIn
{
    private const int ChunkMilliseconds = 20;

    private readonly string _filePath;
    private readonly bool _loop;
    private readonly Func<bool> _shouldPlay;
    private Thread? _thread;
    private volatile bool _running;

    public MediaAudioCapture(string filePath, bool loop, Func<bool> shouldPlay)
    {
        _filePath = filePath;
        _loop = loop;
        _shouldPlay = shouldPlay;

        // 先在 UI 线程把格式读出来（WaveFormat 要在 StartRecording 之前可用）。
        using var probe = new MediaFoundationReader(filePath);
        WaveFormat = probe.WaveFormat;
    }

    public WaveFormat WaveFormat { get; set; }

    public event EventHandler<WaveInEventArgs>? DataAvailable;

    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void StartRecording()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(DecodeLoop)
        {
            IsBackground = true,
            Name = "ED-MediaAudio",
        };
        _thread.Start();
    }

    public void StopRecording()
    {
        _running = false;
        var thread = _thread;
        if (thread != null && !thread.Join(TimeSpan.FromSeconds(2)))
        {
            Trace.WriteLine("[MediaAudio] 解码线程未在 2 秒内退出：" + _filePath);
        }

        _thread = null;
    }

    private void DecodeLoop()
    {
        try
        {
            using var reader = new MediaFoundationReader(_filePath);
            reader.Position = 0;

            int bytesPerSecond = Math.Max(1, reader.WaveFormat.AverageBytesPerSecond);
            int chunk = Math.Max(2048, bytesPerSecond * ChunkMilliseconds / 1000);
            var buffer = new byte[chunk];
            var clock = Stopwatch.StartNew();
            long submitted = 0;
            bool playing = true;

            while (_running)
            {
                if (!_shouldPlay())
                {
                    // 门控关：停住但线程留着；恢复时重新对齐节拍（否则会把暂停时长补播出来）。
                    if (playing)
                    {
                        playing = false;
                        submitted = 0;
                        clock.Restart();
                    }

                    Thread.Sleep(20);
                    continue;
                }

                if (!playing)
                {
                    playing = true;
                    clock.Restart();
                    submitted = 0;
                }

                int read = reader.Read(buffer, 0, chunk);
                if (read <= 0)
                {
                    if (_loop)
                    {
                        reader.Position = 0;
                        submitted = 0;
                        clock.Restart();
                        continue;
                    }

                    break;
                }

                DataAvailable?.Invoke(this, new WaveInEventArgs(buffer, read));
                submitted += read;

                double dueMs = submitted * 1000.0 / bytesPerSecond;
                double waitMs = dueMs - clock.Elapsed.TotalMilliseconds;
                if (waitMs > 1)
                {
                    Thread.Sleep((int)Math.Min(waitMs, 40));
                }
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine("[MediaAudio] " + _filePath + ": " + ex);
        }
        finally
        {
            _running = false;
            try { RecordingStopped?.Invoke(this, new StoppedEventArgs()); } catch { }
        }
    }

    public void Dispose() => StopRecording();
}

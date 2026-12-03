using NAudio.Wave;
using EsportsDirector.Audio;

namespace EsportsDirector.Core;

/// <summary>
/// 2.3.2（用户要求，方案 B）：独立音频文件源。
///
/// <para>和 <see cref="Audio.MediaAudioSource"/> 的区别：它不跟视频配对，不随场景显隐自动播放，
/// 只响应显式的 <see cref="Play"/> / <see cref="StopPlayback"/>；停止后再次 Play 一定从头开始。</para>
///
/// <para>解码仍复用现有的 <see cref="MediaAudioCapture"/>（MediaFoundationReader → PCM），
/// 所以 48k/2ch/float 重采样、推子、电平表、混音、录制 / 推流全部沿用既有链路。</para>
/// </summary>
public sealed class AudioFileSource : AudioSourceBase
{
    private string _filePath;
    private bool _loop;
    private bool _playbackLoop;
    private volatile bool _playRequested;
    private volatile bool _finished;

    public AudioFileSource(string name, string filePath, bool loop = false)
        : base(name, TimeSpan.FromMilliseconds(600))
    {
        _filePath = filePath;
        _loop = loop;
        _playbackLoop = loop;
        Status = "未播放";
    }

    public override SourceKind Kind => SourceKind.AudioFile;

    public string FilePath => _filePath;

    public bool Loop => _loop;

    /// <summary>一次性播放是否已经播完（循环模式恒为 false）。</summary>
    public bool IsFinished => _finished;

    /// <summary>当前是否处于“被调用播放”状态（诊断 / UI 用）。</summary>
    public bool IsPlayRequested => _playRequested;

    /// <summary>调用时播放：从文件头开始；如果正在播则忽略，如果已经播完/停止则重新打开文件。</summary>
    public void Play()
    {
        if (IsDisposed || !Enabled) return;
        if (_playRequested && IsRunning) return;

        if (IsRunning) Stop();
        _finished = false;
        _playRequested = true;
        Status = "播放中";
        Start();
    }

    /// <summary>停止播放；下一次 Play 一定从头开始（不会停在上次位置）。</summary>
    public void StopPlayback()
    {
        _playRequested = false;
        _finished = false;
        if (IsRunning) Stop();
        Status = "已停止";
    }

    /// <summary>改循环方式；正在播放时从当前位置重新打开（保持可听见的立即生效）。</summary>
    public void SetLoop(bool loop)
    {
        _loop = loop;
        SetPlaybackLoop(loop);
    }

    /// <summary>
    /// 流程播放专用的循环覆盖（不写工程里的用户循环设置）。
    /// 列表循环的多条音频需要“播完即停”以推进下一条；单条时 loop=true。
    /// </summary>
    public void SetPlaybackLoop(bool loop)
    {
        if (_playbackLoop == loop) return;
        _playbackLoop = loop;
        if (!_playRequested) return;
        StopPlayback();
        Play();
    }

    /// <summary>换文件；不自动播放，等下一次 Play。</summary>
    public void SetFile(string filePath)
    {
        if (string.Equals(_filePath, filePath, StringComparison.OrdinalIgnoreCase)) return;
        StopPlayback();
        _filePath = filePath;
        Status = "未播放";
    }

    protected override IWaveIn CreateCapture()
        => new MediaAudioCapture(_filePath, _playbackLoop, () => _playRequested);

    protected override void OnCaptureStopped(Exception? error)
    {
        // 一次性播放到 EOF：线程退出，保留“播完”状态；下次 Play 会重新打开文件。
        if (_playRequested)
        {
            _playRequested = false;
            _finished = true;
            Status = "播放完毕";
        }
    }

    protected override void OnEnabledChanged(bool enabled)
    {
        // 与其它音频源不同：启用不等于开始播放。只处理关闭时停播。
        if (!enabled && _playRequested) StopPlayback();
        Raise(nameof(EffectiveGain));
    }
}

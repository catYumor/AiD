using EsportsDirector.Core;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// 计数器 sink：只统计"收到了什么"，不消费也不阻塞。
///
/// 用途是验证**扇出与时间戳**：同一个音频块/同一帧视频必须原样送到每一个注册的 sink，
/// 且时间戳必须单调递增、与采样位置一致。它记录累加校验和，
/// 所以两个 sink 的校验和必须完全相等 —— 这能抓出"某个 sink 少拿了数据"这类问题。
/// </summary>
public sealed class CountingSink : IAudioSink, IVideoSink
{
    private long _audioBlocks;
    private long _audioFrames;
    private double _audioSum;
    private long _lastAudioPosition = -1;
    private long _lastAudioStreamTime = -1;
    private long _audioOrderErrors;
    private long _audioTimeErrors;
    private long _audioTimeMismatches;
    private long _videoFrames;
    private long _videoBytes;
    private long _videoHash;
    private long _lastVideoIndex = -1;
    private long _lastVideoStreamTime = -1;
    private long _videoOrderErrors;
    private long _videoTimeErrors;

    public CountingSink(string name) => Name = name;

    public string Name { get; }

    public bool IsActive => true;

    public long AudioBlocks => Interlocked.Read(ref _audioBlocks);

    public long AudioFrames => Interlocked.Read(ref _audioFrames);

    public double AudioSum => _audioSum;

    /// <summary>块序号不衔接的次数（扇出丢块会在这里露馅）。</summary>
    public long AudioOrderErrors => Interlocked.Read(ref _audioOrderErrors);

    /// <summary>音频时间戳不单调的次数。</summary>
    public long AudioTimeErrors => Interlocked.Read(ref _audioTimeErrors);

    /// <summary>时间戳与采样位置对不上的次数（应当为 0，容差 1 帧）。</summary>
    public long AudioTimeMismatches => Interlocked.Read(ref _audioTimeMismatches);

    public long LastAudioStreamTime100Ns { get; private set; }

    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    public long VideoBytes => Interlocked.Read(ref _videoBytes);

    public long VideoHash => Interlocked.Read(ref _videoHash);

    public long VideoOrderErrors => Interlocked.Read(ref _videoOrderErrors);

    public long VideoTimeErrors => Interlocked.Read(ref _videoTimeErrors);

    public long LastVideoStreamTime100Ns { get; private set; }

    /// <summary>最近一次收到的视频帧尺寸（用于断言"拿到的是 1920x1080 画布"）。</summary>
    public int LastVideoWidth { get; private set; }

    public int LastVideoHeight { get; private set; }

    public void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition, long streamTime100Ns)
    {
        Interlocked.Increment(ref _audioBlocks);
        Interlocked.Add(ref _audioFrames, frames);
        LastAudioStreamTime100Ns = streamTime100Ns;

        // 块的采样位置必须严格衔接
        long expectedPosition = _lastAudioPosition + frames;
        if (_lastAudioPosition >= 0 && samplePosition != expectedPosition) _audioOrderErrors++;
        _lastAudioPosition = samplePosition;

        // 时间戳必须单调
        if (_lastAudioStreamTime >= 0 && streamTime100Ns < _lastAudioStreamTime) _audioTimeErrors++;
        _lastAudioStreamTime = streamTime100Ns;

        // 时间戳必须与采样位置一致（容差 1 帧，换算取整导致）
        long expectedTime = StreamClock.FramesTo100Ns(samplePosition, 48000);
        long drift = Math.Abs(streamTime100Ns - expectedTime);
        if (drift > StreamClock.FramesTo100Ns(1, 48000)) _audioTimeMismatches++;

        double sum = 0;
        for (int i = 0; i < interleavedStereo.Length; i++) sum += interleavedStereo[i];
        _audioSum += sum;
    }

    public void Submit(VideoFrameSnapshot frame, long frameIndex)
    {
        Interlocked.Increment(ref _videoFrames);
        Interlocked.Add(ref _videoBytes, (long)frame.Stride * frame.Height);
        LastVideoWidth = frame.Width;
        LastVideoHeight = frame.Height;
        LastVideoStreamTime100Ns = frame.PresentationTime100Ns;

        if (_lastVideoIndex >= 0 && frameIndex <= _lastVideoIndex) _videoOrderErrors++;
        _lastVideoIndex = frameIndex;

        if (_lastVideoStreamTime >= 0 && frame.PresentationTime100Ns < _lastVideoStreamTime) _videoTimeErrors++;
        _lastVideoStreamTime = frame.PresentationTime100Ns;

        // 稀疏采样校验和：每 997 个字节取一个，足够区分"内容不同"又不拖慢合成线程
        long hash = 0;
        byte[] buffer = frame.Buffer;
        int limit = frame.Stride * frame.Height;
        for (int i = 0; i < limit; i += 997) hash += buffer[i] * (i + 1L);
        Interlocked.Add(ref _videoHash, hash);
    }

    public string Describe()
        => $"{Name}：音频块 {AudioBlocks}（帧 {AudioFrames}，样本和 {AudioSum:0.###}，序号错误 {AudioOrderErrors}，" +
           $"时间戳错误 {AudioTimeErrors}，时间戳与采样位置不符 {AudioTimeMismatches}，末块时间戳 {StreamClock.ToSeconds(LastAudioStreamTime100Ns):0.000}s）；" +
           $"视频帧 {VideoFrames}（{LastVideoWidth}x{LastVideoHeight}，字节 {VideoBytes}，校验和 {VideoHash}，" +
           $"序号错误 {VideoOrderErrors}，时间戳错误 {VideoTimeErrors}，末帧时间戳 {StreamClock.ToSeconds(LastVideoStreamTime100Ns):0.000}s）";
}

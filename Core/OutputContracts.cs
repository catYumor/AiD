namespace EsportsDirector.Core;

/// <summary>
/// 音频输出端。对应 OBS 里挂在混音器后面的一个 audio output（监听、编码器轨道、录制…）。
///
/// 契约（很重要，违反会静默出错）：
///   * 由 <c>AudioEngine</c> 的**唯一拉取线程**调用，样本是 48 kHz / 2ch / float32 交织；
///   * **必须当场把数据拷走**：<paramref name="interleavedStereo"/> 是调用方复用的缓冲，
///     返回后内容就会被下一块覆盖；
///   * **不许阻塞**（它直接跑在音频时序上）；要排队就自己开一个有界队列，
///     满了丢旧数据，绝不能反过来把引擎拖住；
///   * 抛异常会被引擎吞掉并忽略这一块（一个 sink 出问题不能拖垮整条音频链）。
/// </summary>
public interface IAudioSink
{
    /// <summary>显示名（诊断包里会列出来）。</summary>
    string Name { get; }

    /// <summary>当前会不会消费数据（false 时引擎仍然调用，实现应当快速返回）。</summary>
    bool IsActive { get; }

    /// <param name="interleavedStereo">48k/2ch/float32 交织样本。</param>
    /// <param name="frames">本次的帧数（样本数 = frames × 2）。</param>
    /// <param name="samplePosition">自引擎启动以来的累计帧序号。</param>
    /// <param name="streamTime100Ns">这一块**起点**的媒体时间戳（100ns 单位，同一台 <see cref="StreamClock"/>）。</param>
    void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition, long streamTime100Ns);
}

/// <summary>
/// 视频输出端。对应 OBS 里挂在场景渲染后面的一个 video output。
///
/// 契约：由合成线程调用，<paramref name="frame"/> 的缓冲**只在本回调内有效**；
/// 需要留存必须自己拷走；不许阻塞（合成线程按目标帧率循环）。
/// </summary>
public interface IVideoSink
{
    string Name { get; }

    bool IsActive { get; }

    /// <summary>
    /// 这一路输出要不要 overlay。默认 true —— **录制 / 推流 / 普通视频端始终包含 overlay**；
    /// 只有预览端会在用户点「隐藏 overlay」时把它改成 false（见 <see cref="OutputHub"/> 的按 sink 合成）。
    /// </summary>
    bool IncludeOverlay => true;

    void Submit(VideoFrameSnapshot frame, long frameIndex);
}

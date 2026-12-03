using System.Diagnostics;

namespace EsportsDirector.Core;

/// <summary>
/// 媒体时钟：给音频块与视频帧提供**同一条时间轴**上的时间戳。
///
/// 单位用 100 纳秒（0.1 µs），与 Windows 的 REFERENCE_TIME / DirectShow / Media Foundation 一致，
/// 这样将来交给编码器或 muxer 时不需要换单位。
///
/// 为什么需要它：在 0.2.3 之前，音频只有"第几个采样"，视频只有"第几帧"，
/// 两者之间没有可比的时间，输出层既无法判断"这帧该配哪段音频"，也无法判断"输出是不是落后了"。
///
/// 时间基准是 QPC（<see cref="Stopwatch.GetTimestamp"/>）：单调、不受系统时间调整影响。
/// **单位换算都用整数运算**，避免长时间运行后的浮点漂移。
/// </summary>
public sealed class StreamClock
{
    private const long TicksPerSecond = 10_000_000L;   // 100ns 为单位

    private long _startQpc;

    public StreamClock() => Reset();

    /// <summary>当前 QPC 计数（不做任何换算，用于记录"某个事件发生的硬件时刻"）。</summary>
    public static long QpcNow => Stopwatch.GetTimestamp();

    public static long QpcFrequency => Stopwatch.Frequency;

    /// <summary>时间轴起点（QPC 计数）。</summary>
    public long StartQpc => Interlocked.Read(ref _startQpc);

    /// <summary>重置起点（例如换设备/重新开始输出时）。</summary>
    public void Reset() => Interlocked.Exchange(ref _startQpc, QpcNow);

    /// <summary>自起点以来经过的 100ns 数。</summary>
    public long StreamTime100Ns => FromQpc(QpcNow);

    /// <summary>把一个 QPC 时刻换算到本时间轴。</summary>
    public long FromQpc(long qpc)
    {
        long delta = qpc - Interlocked.Read(ref _startQpc);
        if (delta <= 0) return 0;
        // 整数换算：delta * 10^7 / 频率（先乘后除，long 在 30 万年跨度内不会溢出）
        return delta / QpcFrequency * TicksPerSecond + delta % QpcFrequency * TicksPerSecond / QpcFrequency;
    }

    public static long SecondsTo100Ns(double seconds) => (long)Math.Round(seconds * TicksPerSecond);

    public static double ToSeconds(long time100Ns) => time100Ns / (double)TicksPerSecond;

    /// <summary>音频帧序号 → 时间戳（按给定采样率）。</summary>
    public static long FramesTo100Ns(long frames, int sampleRate)
        => sampleRate <= 0 ? 0 : frames / sampleRate * TicksPerSecond + frames % sampleRate * TicksPerSecond / sampleRate;

    /// <summary>时间戳 → 音频帧序号（按给定采样率）。</summary>
    public static long ToFrames(long time100Ns, int sampleRate)
        => time100Ns <= 0 || sampleRate <= 0 ? 0 : time100Ns / TicksPerSecond * sampleRate + time100Ns % TicksPerSecond * sampleRate / TicksPerSecond;
}

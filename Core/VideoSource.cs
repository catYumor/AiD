using System.Buffers;
using System.Diagnostics;

namespace EsportsDirector.Core;

/// <summary>
/// 一帧 BGRA 视频的传输载体。字节数组来自 ArrayPool，谁拿到谁 Dispose。
/// 参考 OBS 的 video_frame：帧有独立生命周期，消费者负责释放。
/// </summary>
public sealed class VideoFrame : IDisposable
{
    private byte[]? _data;

    internal VideoFrame(byte[] data, int width, int height, int stride, long index)
    {
        _data = data;
        Width = width;
        Height = height;
        Stride = stride;
        Index = index;
    }

    public byte[] Data => _data ?? throw new ObjectDisposedException(nameof(VideoFrame));

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public long Index { get; }

    public bool IsDisposed => _data == null;

    /// <summary>
    /// 把帧缓冲的所有权交出去（不再归还池）。调用方接管后自行归还。
    /// </summary>
    public byte[] DetachBuffer()
    {
        var data = Interlocked.Exchange(ref _data, null);
        return data ?? throw new ObjectDisposedException(nameof(VideoFrame));
    }

    public void Dispose()
    {
        var data = Interlocked.Exchange(ref _data, null);
        if (data != null) ArrayPool<byte>.Shared.Return(data);
    }
}

/// <summary>
/// 源身上"最新一帧"的只读视图。
///
/// **只在 <see cref="VideoSource.WithLatestFrame{T}"/> 的回调内有效**：
/// 回调返回后缓冲可能被采集线程回收并复用，绝对不要保存引用、也不要跨线程传递。
/// 这样设计是为了让"一份采集数据被多个消费者（预览、合成器、将来的编码器）同时读取"，
/// 而不必给每个消费者复制一份。
/// </summary>
public sealed class VideoFrameSnapshot
{
    internal VideoFrameSnapshot(byte[] buffer, int width, int height, int stride, long index, long captureQpc)
    {
        Buffer = buffer;
        Width = width;
        Height = height;
        Stride = stride;
        Index = index;
        CaptureQpc = captureQpc;
    }

    public byte[] Buffer { get; }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    /// <summary>该源的帧序号（从 1 开始）。</summary>
    public long Index { get; }

    /// <summary>采集时刻（<see cref="Stopwatch.GetTimestamp"/> 计数），供输出层打时间戳。</summary>
    public long CaptureQpc { get; }

    /// <summary>
    /// 媒体时间戳（100ns 单位，同一条 <see cref="StreamClock"/>）。
    /// 采集源发布时是 0；由**输出层**（合成线程）在扇出前打上，所以下游拿到的帧总是带时间戳的。
    /// </summary>
    public long PresentationTime100Ns { get; internal set; }

    public override string ToString() => $"{Width}x{Height} stride={Stride} #{Index}";
}

/// <summary>
/// 视频源基类。对应 OBS 的 obs_source（带 VIDEO 标志）。
///
/// 帧的流向（0.2.2 起从"单一订阅者交接"改为"多消费者只读最新帧"）：
///   采集线程：D3D/GDI → 池化缓冲 → <see cref="PublishFrame"/> 原子替换"最新帧"槽 → 通知 <see cref="FramePublished"/>
///   消费者（UI 预览 / 场景合成器 / 将来的编码器）：<see cref="WithLatestFrame{T}"/> 在锁内读取并当场用完
/// 槽里只保留最新一帧，旧缓冲在没有任何消费者持有时归还 ArrayPool。
/// </summary>
public abstract class VideoSource : DirectorSource, IVideoFrameProvider
{
    private readonly object _frameLock = new();
    private VideoFrameSnapshot? _latest;
    private long _frameCount;
    private int _width;
    private int _height;
    private long _fpsWindowStartTicks = Environment.TickCount64;
    private long _fpsWindowFrames;
    private long _lastFrameTick = Environment.TickCount64;

    protected VideoSource(string name) : base(name) { }

    public override bool HasVideo => true;

    /// <summary>有新帧发布（在采集线程触发）。只做"通知"，数据要用 <see cref="WithLatestFrame{T}"/> 取。</summary>
    public event Action<VideoSource>? FramePublished;

    public bool HasFrame
    {
        get
        {
            lock (_frameLock) return _latest != null;
        }
    }

    public long FrameCount => Interlocked.Read(ref _frameCount);

    public int FrameWidth => _width;

    public int FrameHeight => _height;

    /// <summary>最近一秒实测帧率（**只管"新内容帧"**：WGC 对静态窗口不会重复给帧，所以静态时它很低）。</summary>
    public double MeasuredFps { get; private set; }

    /// <summary>距最后一个新帧过了多久（WGC 静态窗口 / GDI 被遮挡保留上一帧时用它写状态）。</summary>
    public TimeSpan TimeSinceLastFrame
        => TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref _lastFrameTick)));

    /// <summary>源的原始尺寸（场景项用它算"铺满画布"的初始缩放）。</summary>
    public virtual (int Width, int Height) NativeSize => (_width, _height);

    /// <summary>
    /// 在锁内读取最新一帧：回调执行期间采集线程不会替换缓冲，所以可以直接读 <c>snapshot.Buffer</c>。
    /// 回调必须**快速且不阻塞**（它在采集线程的替换路径上会短暂持锁）。
    /// </summary>
    public T WithLatestFrame<T>(Func<VideoFrameSnapshot, T> reader, T fallback)
    {
        lock (_frameLock)
        {
            var snapshot = _latest;
            return snapshot == null ? fallback : reader(snapshot);
        }
    }

    /// <summary>采集线程调用：把这一帧放进"最新帧"槽并通知消费者。</summary>
    protected void PublishFrame(VideoFrame frame)
    {
        long index = Interlocked.Increment(ref _frameCount);
        var snapshot = new VideoFrameSnapshot(frame.DetachBuffer(), frame.Width, frame.Height, frame.Stride, index, Stopwatch.GetTimestamp());

        VideoFrameSnapshot? previous;
        lock (_frameLock)
        {
            previous = _latest;
            _latest = snapshot;
        }

        // 此时已无消费者持有旧缓冲（消费者都在锁内读），可以安全归还
        if (previous != null) ArrayPool<byte>.Shared.Return(previous.Buffer);

        frame.Dispose();   // 缓冲已交出，这里是空操作

        _width = frame.Width;
        _height = frame.Height;
        Interlocked.Exchange(ref _lastFrameTick, Environment.TickCount64);
        UpdateFps(frame);
        FramePublished?.Invoke(this);
    }

    private void UpdateFps(VideoFrame frame)
    {
        _fpsWindowFrames++;
        long now = Environment.TickCount64;
        long elapsed = now - Interlocked.Read(ref _fpsWindowStartTicks);
        if (elapsed < 1000) return;

        MeasuredFps = _fpsWindowFrames * 1000.0 / elapsed;
        Interlocked.Exchange(ref _fpsWindowStartTicks, now);
        _fpsWindowFrames = 0;
        Status = DescribeStatus($"{frame.Width}x{frame.Height} @ {MeasuredFps:0.0} fps");
    }

    /// <summary>
    /// 把"尺寸 @ 帧率"包成源自己的状态文字。基类原样返回；
    /// GDI 源追加取帧路径（屏幕 BitBlt / PrintWindow / 保留上一帧），WGC 源追加后端名。
    /// </summary>
    protected virtual string DescribeStatus(string sizeFps) => sizeFps;

    public abstract void Start();

    public abstract void Stop();

    protected void ResetStats()
    {
        Interlocked.Exchange(ref _frameCount, 0);
        _fpsWindowFrames = 0;
        Interlocked.Exchange(ref _fpsWindowStartTicks, Environment.TickCount64);
        Interlocked.Exchange(ref _lastFrameTick, Environment.TickCount64);
        MeasuredFps = 0;
    }

    protected override void DisposeCore()
    {
        lock (_frameLock)
        {
            if (_latest != null)
            {
                ArrayPool<byte>.Shared.Return(_latest.Buffer);
                _latest = null;
            }
        }
    }
}

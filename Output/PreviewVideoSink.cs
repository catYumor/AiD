using System.Diagnostics;
using EsportsDirector.Core;

namespace EsportsDirector.Output;

/// <summary>
/// 推流预览的视频端：**预览和录制 / 推流拿到的是同一张合成画布**（用户要求"三者画面必须一致"）。
///
/// 以前的预览是逐个源摆 <c>Image</c>（WPF 视觉树自己合成），和输出层那张 BGRA 画布是两条路；
/// 现在预览改成挂在 <see cref="OutputHub"/> 上的一个普通 <see cref="IVideoSink"/>：
/// 合成线程产出那一帧 → 本类拷走 → UI 线程写进一个 WriteableBitmap → 预览里显示。
/// 这样"预览里看到的"就是"推流 / 录制编码的那一帧"，包括画布外裁切与透明区。
///
/// 线程模型：
///   * <see cref="Submit"/> 在合成线程；只做一次 memcpy（默认最多 30 次/秒，60 fps 合成时
///     每 2 帧取 1 帧，预览不需要 60 帧）；
///   * <see cref="TryCopyTo"/> 在 UI 线程；锁内 memcpy，持锁约 1 ms —— 合成线程最多等这么久，
///     相比 16.6 ms 的帧预算可以忽略。
///   * <see cref="FrameReady"/> 在合成线程触发；订阅者只能做非阻塞的 BeginInvoke，不能同步等 UI。
/// </summary>
public sealed class PreviewVideoSink : IVideoSink
{
    /// <summary>预览刷新上限：60 fps 合成时每 2 帧取 1 帧（省一次 8 MB 拷贝与一次纹理上传）。</summary>
    public const int DefaultMaxFps = 30;

    private readonly object _lock = new();
    private readonly int _maxFps;
    private byte[] _buffer;
    private int _width;
    private int _height;
    private int _stride;
    private long _version;
    private long _lastCopyTicks;
    private long _copies;
    private long _skipped;
    private volatile bool _active = true;
    private volatile bool _includeOverlay = true;

    public PreviewVideoSink(int width = SceneCompositor.DefaultWidth,
        int height = SceneCompositor.DefaultHeight, int maxFps = DefaultMaxFps)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        _stride = _width * 4;
        _buffer = new byte[_stride * _height];
        _maxFps = Math.Max(1, maxFps);
    }

    public string Name => "推流预览";

    public bool IsActive => _active;

    /// <summary>
    /// 预览是否要 overlay。**只影响预览**：录制 / 推流 sink 用接口默认值 true。
    /// 由 MainWindow 的「overlay / 隐藏 overlay」按钮切换；合成层会按 sink 分别出帧。
    /// </summary>
    public bool IncludeOverlay
    {
        get => _includeOverlay;
        set => _includeOverlay = value;
    }

    /// <summary>真的拷到预览缓冲的帧数（30 fps 节流后的数字）。</summary>
    public long Copies => Interlocked.Read(ref _copies);

    /// <summary>因为节流而没拷的帧数（合成 60 fps、预览 30 fps 时大约等于 Copies）。</summary>
    public long Skipped => Interlocked.Read(ref _skipped);

    public int Width
    {
        get { lock (_lock) return _width; }
    }

    public int Height
    {
        get { lock (_lock) return _height; }
    }

    /// <summary>当前一帧需要的目标缓冲字节数（含行间距）；UI 按它分配拷贝缓冲。</summary>
    public int RequiredBytes
    {
        get { lock (_lock) return _stride * _height; }
    }

    /// <summary>有新画面可读（在合成线程触发）。</summary>
    public event Action? FrameReady;

    public void Submit(VideoFrameSnapshot frame, long frameIndex)
    {
        if (!_active) return;

        long now = Stopwatch.GetTimestamp();
        long interval = Stopwatch.Frequency / _maxFps;
        if (Interlocked.Read(ref _lastCopyTicks) != 0
            && now - Interlocked.Read(ref _lastCopyTicks) < interval)
        {
            Interlocked.Increment(ref _skipped);
            return;
        }

        int width = Math.Max(1, frame.Width);
        int height = Math.Max(1, frame.Height);
        int stride = Math.Max(width * 4, frame.Stride);

        lock (_lock)
        {
            if (_width != width || _height != height || _stride != stride)
            {
                _width = width;
                _height = height;
                _stride = stride;
                _buffer = new byte[stride * height];
            }

            int bytes = Math.Min(frame.Stride * frame.Height, _buffer.Length);
            Buffer.BlockCopy(frame.Buffer, 0, _buffer, 0, bytes);
            _version++;
        }

        Interlocked.Exchange(ref _lastCopyTicks, now);
        Interlocked.Increment(ref _copies);

        try { FrameReady?.Invoke(); }
        catch { /* 订阅者出错不能拖垮合成线程 */ }
    }

    /// <summary>
    /// 把最近一帧拷到调用方的缓冲（UI 线程用）。返回 false = 还没有任何帧。
    /// <paramref name="version"/> 单调递增，UI 可以用它跳过"没有新画面"的刷新。
    /// </summary>
    public bool TryCopyTo(byte[] destination, out int width, out int height, out int stride, out long version)
    {
        lock (_lock)
        {
            width = _width;
            height = _height;
            stride = _stride;
            version = _version;
            if (_version == 0 || destination.Length < _stride * _height) return false;

            Buffer.BlockCopy(_buffer, 0, destination, 0, _stride * _height);
            return true;
        }
    }

    /// <summary>停止接收（从 OutputHub 移除之前调用，避免还在往 UI 排刷新）。</summary>
    public void Stop() => _active = false;
}
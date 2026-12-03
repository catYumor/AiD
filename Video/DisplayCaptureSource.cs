using System.Buffers;
using System.Diagnostics;
using EsportsDirector.Core;
using EsportsDirector.Platform;

namespace EsportsDirector.Video;

/// <summary>
/// **整屏 / 整块显示器采集**（OBS 的 <c>monitor_capture</c>）：从屏幕 DC 用 BitBlt 抄一块显示器矩形，
/// 走与窗口 GDI 回退完全相同的 GDI 路径（<see cref="GdiInterop"/>），所以：
/// <list type="bullet">
///   <item>不需要 Windows.Graphics.Capture（Low 完整性下也能用）；</item>
///   <item>有独立的采集线程 / 帧率 / <see cref="VideoSource.NativeSize"/>，能推流 / 录制 / 预览；</item>
///   <item>代价是抓不到独占全屏与硬件覆盖层，且会把鼠标指针以外的桌面内容照原样抄进来。</item>
/// </list>
///
/// <para>源尺寸 = 该显示器的物理分辨率（PerMonitorV2 下 BitBlt 的坐标就是物理像素）。
/// 显示器被拔掉 / 分辨率变了不会崩：取帧失败时保留上一帧并在状态里写原因。</para>
/// </summary>
public sealed class DisplayCaptureSource : VideoSource
{
    private readonly DisplayInfo _display;
    private volatile int _targetFps;
    private Thread? _thread;
    private volatile bool _running;

    private IntPtr _memDc = IntPtr.Zero;
    private IntPtr _bitmap = IntPtr.Zero;
    private IntPtr _originalBitmap = IntPtr.Zero;
    private int _bitmapWidth;
    private int _bitmapHeight;

    // ------------------------------------------------ 诊断（采集线程写，界面 / 自检读）
    private volatile string _lastCapturePath = "未知";
    private double _lastCaptureMs;
    private double _maxCaptureMs;
    private double _totalCaptureMs;
    private long _frames;

    public DisplayCaptureSource(string name, DisplayInfo display, int targetFps = 30)
        : base(name)
    {
        _display = display;
        _targetFps = Math.Clamp(targetFps, 1, 144);
        Status = "未启动";
    }

    public override SourceKind Kind => SourceKind.DisplayCapture;

    /// <summary>这块源采的是哪块显示器（枚举时的快照：序号 / 设备名 / 物理边界）。</summary>
    public DisplayInfo Display => _display;

    /// <summary>屏幕物理分辨率（不是预览像素）。</summary>
    public override (int Width, int Height) NativeSize => (_display.Width, _display.Height);

    /// <summary>采集端目标帧率（跟随输出目标帧率，见 <see cref="DirectorProject.ApplyCaptureFps"/>）。</summary>
    public int TargetFps => _targetFps;

    public void SetTargetFps(int fps)
    {
        int normalized = OutputRate.Normalize(fps);
        if (_targetFps == normalized) return;
        _targetFps = normalized;
        if (_running) Status = $"采集整屏中（BitBlt，目标 {_targetFps} fps）";
    }

    /// <summary>最近一帧的取帧路径（正常是「显示器 BitBlt」，失败时写原因）。</summary>
    public string LastCapturePath => _lastCapturePath;

    public double LastCaptureMs => _lastCaptureMs;

    public double AverageCaptureMs => Interlocked.Read(ref _frames) == 0 ? 0 : _totalCaptureMs / Interlocked.Read(ref _frames);

    public double MaxCaptureMs => _maxCaptureMs;

    public long CaptureFrames => Interlocked.Read(ref _frames);

    public override void Start()
    {
        if (_running || IsDisposed) return;
        if (_thread is { IsAlive: true }) return;

        _running = true;
        ResetStats();
        ResetCaptureStats();
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "ED-DisplayCapture",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        Status = $"采集整屏中（BitBlt，目标 {_targetFps} fps）";
    }

    public override void Stop()
    {
        _running = false;
        var thread = _thread;
        if (thread != null && !thread.Join(TimeSpan.FromSeconds(2)))
        {
            // 线程还卡在 GDI 调用里：不能在这里删 DC（它还在用），让它退出时自己收。
            Status = "已停止（采集线程仍在 GDI 调用里退出）";
            return;
        }

        _thread = null;
        ReleaseGdiObjects();
        Status = "已停止";
    }

    private void ResetCaptureStats()
    {
        _frames = 0;
        _totalCaptureMs = 0;
        _lastCaptureMs = 0;
        _maxCaptureMs = 0;
        _lastCapturePath = "未知";
    }

    private void CaptureLoop()
    {
        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;

        GdiInterop.timeBeginPeriod(1);
        try
        {
            while (_running && !IsDisposed)
            {
                int interval = Math.Max(1, 1000 / Math.Max(1, _targetFps));
                long now = clock.ElapsedMilliseconds;
                if (now < nextFrameAt)
                {
                    int wait = (int)Math.Min(nextFrameAt - now, 50);
                    if (wait > 0) Thread.Sleep(wait);
                    continue;
                }

                // 与窗口 GDI 采集同一条节拍规则：**不补帧**，否则慢一帧会积欠账。
                nextFrameAt = now + interval;

                try
                {
                    CaptureOnce();
                }
                catch (Exception ex)
                {
                    Status = "整屏取帧失败：" + ex.Message;
                    Thread.Sleep(200);
                }
            }
        }
        finally
        {
            GdiInterop.timeEndPeriod(1);
            _running = false;
            ReleaseGdiObjects();
        }
    }

    private void CaptureOnce()
    {
        int width = _display.Width;
        int height = _display.Height;
        if (width <= 0 || height <= 0) return;

        EnsureGdiObjects(width, height);

        var stopwatch = Stopwatch.StartNew();
        IntPtr screenDc = GdiInterop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            HoldLastFrame("拿不到屏幕 DC");
            return;
        }

        bool captured;
        try
        {
            captured = GdiInterop.BitBlt(_memDc, 0, 0, width, height,
                screenDc, _display.Bounds.Left, _display.Bounds.Top,
                GdiInterop.SRCCOPY | GdiInterop.CAPTUREBLT);
        }
        finally
        {
            GdiInterop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        stopwatch.Stop();
        if (!captured)
        {
            HoldLastFrame("屏幕 BitBlt 失败");
            return;
        }

        int stride = width * 4;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(stride * height);
        var info = GdiInterop.CreateBitmapInfo(width, height);
        int lines = GdiInterop.GetDIBits(_memDc, _bitmap, 0, (uint)height, buffer, ref info, GdiInterop.DIB_RGB_COLORS);
        if (lines == 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            HoldLastFrame("GetDIBits 失败");
            return;
        }

        // GDI 的 32bpp DIB 不写 alpha（全 0），直接给 WPF / 合成器会整幅透明。
        for (int i = 3; i < stride * height; i += 4) buffer[i] = 0xFF;

        _lastCapturePath = "显示器 BitBlt";
        _lastCaptureMs = stopwatch.Elapsed.TotalMilliseconds;
        _totalCaptureMs += _lastCaptureMs;
        _maxCaptureMs = Math.Max(_maxCaptureMs, _lastCaptureMs);
        Interlocked.Increment(ref _frames);

        PublishFrame(new VideoFrame(buffer, width, height, stride, FrameCount));
    }

    private void HoldLastFrame(string reason)
    {
        _lastCapturePath = reason;
        if (FrameCount == 0) Status = "整屏取帧失败：" + reason;
    }

    private void EnsureGdiObjects(int width, int height)
    {
        if (_memDc != IntPtr.Zero && _bitmapWidth == width && _bitmapHeight == height) return;

        ReleaseGdiObjects();

        IntPtr screenDc = GdiInterop.GetDC(IntPtr.Zero);
        try
        {
            _memDc = GdiInterop.CreateCompatibleDC(screenDc);
            _bitmap = GdiInterop.CreateCompatibleBitmap(screenDc, width, height);
        }
        finally
        {
            GdiInterop.ReleaseDC(IntPtr.Zero, screenDc);
        }

        _originalBitmap = GdiInterop.SelectObject(_memDc, _bitmap);
        _bitmapWidth = width;
        _bitmapHeight = height;
    }

    private void ReleaseGdiObjects()
    {
        if (_memDc != IntPtr.Zero && _originalBitmap != IntPtr.Zero)
        {
            GdiInterop.SelectObject(_memDc, _originalBitmap);
            _originalBitmap = IntPtr.Zero;
        }

        if (_bitmap != IntPtr.Zero)
        {
            GdiInterop.DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            GdiInterop.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        _bitmapWidth = _bitmapHeight = 0;
    }

    protected override string DescribeStatus(string sizeFps) => sizeFps + " · " + _lastCapturePath;

    protected override void DisposeCore() => Stop();
}

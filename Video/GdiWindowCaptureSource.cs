using System.Buffers;
using System.Diagnostics;
using EsportsDirector.Core;
using EsportsDirector.Platform;

namespace EsportsDirector.Video;

/// <summary>窗口视频捕捉的方式，对应 OBS window_capture 的 "method" 设置。</summary>
public enum WindowCaptureMethod
{
    /// <summary>先试 WGC，被系统拒绝时自动退回 BitBlt（OBS 的 Auto 也是这个思路）。</summary>
    Auto = 0,

    /// <summary>Windows.Graphics.Capture（Windows 10 1903+），能抓被遮挡窗口与硬件加速内容。</summary>
    Wgc = 1,

    /// <summary>GDI BitBlt / PrintWindow（Windows 7+），无需任何授权，但抓不到独占全屏。</summary>
    BitBlt = 2,
}

public static class WindowCaptureMethodExtensions
{
    public static string DisplayName(this WindowCaptureMethod method) => method switch
    {
        WindowCaptureMethod.Auto => "自动（优先 WGC，失败退 BitBlt）",
        WindowCaptureMethod.Wgc => "Windows.Graphics.Capture",
        WindowCaptureMethod.BitBlt => "BitBlt / PrintWindow",
        _ => method.ToString(),
    };
}

/// <summary>
/// 用 GDI 抓窗口（窗口可见时从屏幕 BitBlt；被遮挡时才用 PrintWindow，失败再退窗口 DC）。
///
/// <para>**为什么不再无条件先 PrintWindow**：PrintWindow 会同步给目标窗口发 WM_PRINT，
/// 对 GPU 合成的窗口可能每次都卡几百毫秒甚至更久；而且 Low 完整性进程发消息会被 UIPI 拒绝，
/// 于是每帧都先白等一次失败再退 BitBlt —— 实测这正是"画面 0.3 fps"这类症状的放大器之一。
/// 现在按"窗口是否真的露在最上面"选路：
///   可见 → 屏幕 BitBlt（快、内容正确）；
///   被遮挡 → PrintWindow（能拿到被遮挡窗口自己的内容），失败/太慢则降级；
///   都被挡住 → 宁可保留上一帧，也**不把盖在上面的窗口当成目标**（用户报的"抓到了 AiD 自己/前台窗口"）。</para>
///
/// <para>采集线程的节拍也改了：落后时不补帧。旧写法用 <c>nextFrame * interval</c> 追进度，
/// 一次 3 秒的 PrintWindow 会积累几百帧欠账，之后每一轮都立刻再抓、永远追不上，
/// 帧率就被单帧耗时锁死在 0.3 fps 左右。</para>
/// </summary>
public sealed class GdiWindowCaptureSource : VideoSource
{
    /// <summary>PrintWindow 单帧超过这个毫秒数就算"慢"（GPU 合成窗口常见几百 ms）。</summary>
    private const double SlowPrintWindowMs = 400;

    /// <summary>连续失败多少次后暂时不再尝试 PrintWindow。</summary>
    private const int PrintWindowFailuresBeforeCooldown = 3;

    /// <summary>降级持续多久（之后可以再试，窗口可能变回普通 GDI 窗口）。</summary>
    private const long PrintWindowCooldownMs = 30_000;

    private readonly IntPtr _hwnd;
    private readonly string _windowTitle;
    private readonly string _windowClass;
    private readonly string _processName;
    private volatile int _targetFps;
    private readonly string? _fallbackNote;

    private Thread? _thread;
    private volatile bool _running;
    private IntPtr _memDc = IntPtr.Zero;
    private IntPtr _bitmap = IntPtr.Zero;
    private IntPtr _originalBitmap = IntPtr.Zero;
    private int _bitmapWidth;
    private int _bitmapHeight;

    // ------------------------------------------------ 诊断（采集线程写，界面 / 自检读）
    private volatile string _lastCapturePath = "未知";
    private volatile bool _lastWindowOccluded;
    private volatile bool _lastFrameHeld;
    private volatile bool _lastFrameTrusted = true;
    private double _lastCaptureMs;
    private double _maxCaptureMs;
    private double _totalCaptureMs;
    private double _lastPrintWindowMs;
    private long _frames;
    private long _screenFrames;
    private long _printWindowFrames;
    private long _windowDcFrames;
    private long _heldFrames;
    private long _occludedFrames;
    private long _slowPrintWindowCount;
    private long _printWindowFailures;
    private long _printWindowDisabledUntilTick;

    public GdiWindowCaptureSource(string name, IntPtr hwnd, string windowTitle, string windowClass, string processName,
        int targetFps = 30, string? fallbackNote = null)
        : base(name)
    {
        _hwnd = hwnd;
        _windowTitle = windowTitle;
        _windowClass = windowClass;
        _processName = processName;
        _targetFps = Math.Clamp(targetFps, 1, 144);
        _fallbackNote = fallbackNote;
        Status = "未启动";
    }

    public override SourceKind Kind => SourceKind.WindowCapture;

    public IntPtr Handle => _hwnd;

    /// <summary>窗口当前的物理像素尺寸（含非客户区，不含投影）。</summary>
    public override (int Width, int Height) NativeSize
    {
        get
        {
            if (!NativeMethods.IsWindow(_hwnd)) return (FrameWidth, FrameHeight);
            RECT bounds = GdiInterop.GetCaptureBounds(_hwnd);
            return bounds.Width > 0 && bounds.Height > 0 ? (bounds.Width, bounds.Height) : (FrameWidth, FrameHeight);
        }
    }

    public string WindowTitle => _windowTitle;

    public string WindowClass => _windowClass;

    /// <summary>
    /// GDI 回退路径的目标取帧帧率。**跟随输出的目标帧率**（见 <see cref="Core.OutputRate"/>）：
    /// 60 帧输出时采集也必须按 60 抓，否则输出层每帧拿到的是同一份画面（"60 帧的壳、30 帧的内容"）。
    /// 采集线程每轮现读这个值，所以改了下一帧就生效，不用重启采集。
    /// </summary>
    public int TargetFps => _targetFps;

    /// <summary>把采集节奏改成 <paramref name="fps"/>（收敛到合法输出帧率）。只影响节拍，不动别的状态。</summary>
    public void SetTargetFps(int fps)
    {
        int normalized = Core.OutputRate.Normalize(fps);
        if (_targetFps == normalized) return;
        _targetFps = normalized;
        if (_running)
            Status = $"捕捉中（BitBlt，目标 {_targetFps} fps）" + (_fallbackNote == null ? string.Empty : " · " + _fallbackNote);
    }

    public string ProcessName => _processName;

    public string ObsWindowId => $"{_windowTitle}:{_windowClass}:{_processName}";

    /// <summary>最近一帧的取帧路径（屏幕 BitBlt / PrintWindow / 窗口 DC BitBlt / 保留上一帧）。</summary>
    public string LastCapturePath => _lastCapturePath;

    /// <summary>最近一帧实际露在最上面（没被别的窗口盖住）。</summary>
    public bool LastWindowOccluded => _lastWindowOccluded;

    /// <summary>最近一帧是否只是保留了上一帧（没拿到新内容）。</summary>
    public bool LastFrameHeld => _lastFrameHeld;

    /// <summary>最近一帧的内容是否可信（保留帧 / 窗口 DC 全黑时不可信）。</summary>
    public bool LastFrameTrusted => _lastFrameTrusted;

    /// <summary>最近一帧从开始取帧到发布的总耗时（毫秒）。</summary>
    public double LastCaptureMs => _lastCaptureMs;

    public double AverageCaptureMs => Interlocked.Read(ref _frames) == 0 ? 0 : _totalCaptureMs / Interlocked.Read(ref _frames);

    public double MaxCaptureMs => _maxCaptureMs;

    /// <summary>最近一次 PrintWindow 调用的耗时（毫秒；没调用过是 0）。</summary>
    public double LastPrintWindowMs => _lastPrintWindowMs;

    public long ScreenBitBltFrames => Interlocked.Read(ref _screenFrames);

    public long PrintWindowFrames => Interlocked.Read(ref _printWindowFrames);

    public long WindowDcFrames => Interlocked.Read(ref _windowDcFrames);

    public long HeldFrames => Interlocked.Read(ref _heldFrames);

    public long OccludedFrames => Interlocked.Read(ref _occludedFrames);

    public long SlowPrintWindowCount => Interlocked.Read(ref _slowPrintWindowCount);

    /// <summary>PrintWindow 现在是不是被降级停用了（失败/太慢之后的冷却期）。</summary>
    public bool PrintWindowCoolingDown => Environment.TickCount64 < Interlocked.Read(ref _printWindowDisabledUntilTick);

    public uint TargetProcessId
    {
        get
        {
            NativeMethods.GetWindowThreadProcessId(_hwnd, out uint pid);
            return pid;
        }
    }

    /// <summary>自检用：目标窗口现在是否被别的窗口挡住（判定规则与采集线程完全一致）。</summary>
    internal static bool IsWindowOccludedForProbe(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) return true;
        return !GdiInterop.IsWindowUnoccluded(hwnd, GdiInterop.GetCaptureBounds(hwnd));
    }

    public override void Start()
    {
        if (_running || IsDisposed) return;
        if (!NativeMethods.IsWindow(_hwnd))
        {
            Status = "窗口已关闭";
            return;
        }

        // 上一轮的采集线程可能还卡在 PrintWindow 里：那份 DC 不能复用，也不能再开一条线程抢它。
        if (_thread is { IsAlive: true }) return;

        _running = true;
        ResetStats();
        ResetCaptureStats();
        _thread = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Name = "ED-GdiCapture",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
        Status = $"捕捉中（BitBlt，目标 {_targetFps} fps）" + (_fallbackNote == null ? string.Empty : " · " + _fallbackNote);
    }

    public override void Stop()
    {
        _running = false;
        var thread = _thread;
        if (thread != null && !thread.Join(TimeSpan.FromSeconds(2)))
        {
            // 线程还卡在 GDI 调用里：**不能在这里删 DC**（它还在用），让它退出时自己收。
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
        _screenFrames = 0;
        _printWindowFrames = 0;
        _windowDcFrames = 0;
        _heldFrames = 0;
        _occludedFrames = 0;
        _slowPrintWindowCount = 0;
        _printWindowFailures = 0;
        _totalCaptureMs = 0;
        _lastCaptureMs = 0;
        _maxCaptureMs = 0;
        _lastPrintWindowMs = 0;
        _lastCapturePath = "未知";
        _lastWindowOccluded = false;
        _lastFrameHeld = false;
        _lastFrameTrusted = true;
        Interlocked.Exchange(ref _printWindowDisabledUntilTick, 0);
    }

    private void CaptureLoop()
    {
        var clock = Stopwatch.StartNew();
        long nextFrameAt = 0;

        // 1 ms 定时器精度：默认 15.6 ms 的 Sleep 粒度会把 30 fps 的节拍拖成 ~22 fps。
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

                // **不补帧**：下一帧定在"现在 + 间隔"。否则一次 3 秒的 PrintWindow 会累积几百帧欠账，
                // 之后每轮都立刻再抓、永远追不上，帧率被单帧耗时锁死（0.3 fps 的放大机制）。
                nextFrameAt = now + interval;

                try
                {
                    if (!NativeMethods.IsWindow(_hwnd))
                    {
                        Status = "被捕捉的窗口已关闭";
                        break;
                    }

                    if (NativeMethods.IsIconic(_hwnd))
                    {
                        Status = "窗口已最小化，GDI 方式抓不到画面";
                        Thread.Sleep(200);
                        continue;
                    }

                    CaptureOnce();
                }
                catch (Exception ex)
                {
                    Status = "取帧失败：" + ex.Message;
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
        RECT bounds = GdiInterop.GetCaptureBounds(_hwnd);
        int width = bounds.Width;
        int height = bounds.Height;
        if (width <= 0 || height <= 0) return;

        EnsureGdiObjects(width, height);

        // 关键判断：屏幕 BitBlt 只能抄"露在最上面"的那个窗口。被挡住时抄到的是盖它的窗口，
        // 必须改走 PrintWindow（能拿到被遮挡窗口自己的内容）或保留上一帧。
        bool occluded = !GdiInterop.IsWindowUnoccluded(_hwnd, bounds);
        _lastWindowOccluded = occluded;
        if (occluded) Interlocked.Increment(ref _occludedFrames);

        var stopwatch = Stopwatch.StartNew();
        bool captured;
        string path;
        bool needsContentCheck = false;

        if (!occluded)
        {
            captured = CaptureFromScreen(bounds);
            path = captured ? "屏幕 BitBlt" : "屏幕 BitBlt 失败";
        }
        else if (!PrintWindowCoolingDown)
        {
            captured = CaptureWithPrintWindow(out bool printed);
            path = printed ? "PrintWindow" : "PrintWindow 失败";
            needsContentCheck = printed;   // PrintWindow 也可能"成功但全黑"（GPU 合成窗口），照样要验内容
        }
        else
        {
            captured = false;
            path = "被遮挡（PrintWindow 已降级）";
        }

        if (!captured && occluded)
        {
            // 第三选择：目标窗口自己的 DC。传统 GDI 窗口即使被遮挡也能画出内容；
            // GPU 合成窗口这里通常是全黑，下面会检查并丢弃。
            captured = CaptureFromWindowDc(bounds);
            path = captured ? "窗口 DC BitBlt" : "被遮挡：GDI 拿不到内容";
            needsContentCheck = captured;
        }

        stopwatch.Stop();

        if (!captured)
        {
            HoldLastFrame(path);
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

        // GDI 的 32bpp DIB 不写 alpha（全 0），直接给 WPF 会整幅透明，这里补成不透明
        for (int i = 3; i < stride * height; i += 4) buffer[i] = 0xFF;

        if (needsContentCheck && !HasVisibleContent(buffer, width, height, stride, out double litRatio, out double averageLuma))
        {
            ArrayPool<byte>.Shared.Return(buffer);
            HoldLastFrame($"抓到近全黑（非黑 {litRatio:P2} · 平均亮度 {averageLuma:0.0}，GPU 合成窗口常见）");
            return;
        }

        // 先记路径 / 耗时：PublishFrame 里的 DescribeStatus 要把它拼进状态文字
        _lastCapturePath = path;
        _lastFrameHeld = false;
        _lastFrameTrusted = true;
        _lastCaptureMs = stopwatch.Elapsed.TotalMilliseconds;
        _totalCaptureMs += _lastCaptureMs;
        _maxCaptureMs = Math.Max(_maxCaptureMs, _lastCaptureMs);
        Interlocked.Increment(ref _frames);

        if (path == "屏幕 BitBlt") Interlocked.Increment(ref _screenFrames);
        else if (path == "PrintWindow") Interlocked.Increment(ref _printWindowFrames);
        else if (path == "窗口 DC BitBlt") Interlocked.Increment(ref _windowDcFrames);

        PublishFrame(new VideoFrame(buffer, width, height, stride, FrameCount));
    }

    private bool CaptureFromScreen(RECT bounds)
    {
        IntPtr screenDc = GdiInterop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        try
        {
            return GdiInterop.BitBlt(_memDc, 0, 0, bounds.Width, bounds.Height,
                screenDc, bounds.Left, bounds.Top, GdiInterop.SRCCOPY | GdiInterop.CAPTUREBLT);
        }
        finally
        {
            GdiInterop.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private bool CaptureFromWindowDc(RECT bounds)
    {
        IntPtr windowDc = GdiInterop.GetWindowDC(_hwnd);
        if (windowDc == IntPtr.Zero) return false;

        try
        {
            return GdiInterop.BitBlt(_memDc, 0, 0, bounds.Width, bounds.Height,
                windowDc, 0, 0, GdiInterop.SRCCOPY | GdiInterop.CAPTUREBLT);
        }
        finally
        {
            GdiInterop.ReleaseDC(_hwnd, windowDc);
        }
    }

    /// <summary>
    /// PrintWindow（PW_RENDERFULLCONTENT）。**每次都计时**：超过 <see cref="SlowPrintWindowMs"/>
    /// 或连续失败就降级 30 秒，之后只抓窗口可见时的屏幕 BitBlt —— 避免每帧都白等几百 ms。
    /// </summary>
    private bool CaptureWithPrintWindow(out bool printed)
    {
        var stopwatch = Stopwatch.StartNew();
        printed = GdiInterop.PrintWindow(_hwnd, _memDc, GdiInterop.PW_RENDERFULLCONTENT);
        stopwatch.Stop();
        _lastPrintWindowMs = stopwatch.Elapsed.TotalMilliseconds;

        if (!printed)
        {
            long failures = Interlocked.Increment(ref _printWindowFailures);
            if (failures >= PrintWindowFailuresBeforeCooldown)
                DisablePrintWindow($"连续失败 {failures} 次（Low 完整性下会被 UIPI 拒绝 / 窗口不响应 WM_PRINT）");
            return false;
        }

        Interlocked.Exchange(ref _printWindowFailures, 0);

        if (_lastPrintWindowMs > SlowPrintWindowMs)
        {
            long slow = Interlocked.Increment(ref _slowPrintWindowCount);
            if (slow >= 2) DisablePrintWindow($"单帧 {_lastPrintWindowMs:F0} ms（超过 {SlowPrintWindowMs:F0} ms）");
        }

        return true;
    }

    private void DisablePrintWindow(string reason)
    {
        Interlocked.Exchange(ref _printWindowDisabledUntilTick, Environment.TickCount64 + PrintWindowCooldownMs);
        Status = $"PrintWindow 已降级（{reason}）：之后只抓窗口可见时的屏幕 BitBlt";
    }

    /// <summary>没拿到新画面时保留上一帧（不要发布盖住目标窗口的内容）。</summary>
    private void HoldLastFrame(string reason)
    {
        Interlocked.Increment(ref _heldFrames);
        _lastFrameHeld = true;
        _lastFrameTrusted = false;
        _lastCapturePath = reason;

        if (FrameCount == 0)
        {
            Status = _lastWindowOccluded
                ? "窗口被遮挡：GDI 拿不到被遮挡内容（把窗口露出来；Medium 完整性下可用 WGC）"
                : "抓不到画面：" + reason;
        }
        else if ((Interlocked.Read(ref _heldFrames) & 15) == 1)
        {
            Status = $"窗口被遮挡：显示最后画面（{TimeSinceLastFrame.TotalSeconds:0.0}s 前；GDI 抓不到被遮挡内容）";
        }
    }

    /// <summary>
    /// 粗查一帧里有没有可见内容（PrintWindow / 窗口 DC 回退路径用；每 8 像素取一个点）。
    /// 阈值刻意比"非黑 0.5%"严：Chromium / GPU 合成窗口的窗口 DC 常常只有一条边框是亮的，
    /// 0.5% 会让一帧几乎全黑的画面通过，用户看到的就是"预览黑了"。
    /// 这里要求非黑 ≥ 2% **且** 平均亮度 ≥ 4；真正的游戏 / 界面画面远高于这条线。
    /// </summary>
    private static bool HasVisibleContent(byte[] buffer, int width, int height, int stride, out double litRatio, out double averageLuma)
    {
        long samples = 0;
        long lit = 0;
        double sum = 0;
        for (int y = 0; y < height; y += 8)
        {
            int row = y * stride;
            for (int x = 0; x < width; x += 8)
            {
                int index = row + x * 4;
                if (index + 2 >= buffer.Length) continue;
                int luma = (buffer[index + 2] * 299 + buffer[index + 1] * 587 + buffer[index] * 114) / 1000;
                if (luma > 8) lit++;
                sum += luma;
                samples++;
            }
        }

        litRatio = samples == 0 ? 0 : (double)lit / samples;
        averageLuma = samples == 0 ? 0 : sum / samples;
        return litRatio >= 0.02 && averageLuma >= 4;
    }

    protected override string DescribeStatus(string sizeFps)
    {
        string text = sizeFps + " · " + _lastCapturePath;
        if (_lastWindowOccluded)
        {
            text += " · 窗口被遮挡";
            if (PrintWindowCoolingDown) text += " · PrintWindow 已降级";
        }
        return text;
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

    protected override void DisposeCore() => Stop();
}
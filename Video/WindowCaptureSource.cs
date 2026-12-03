using System.Buffers;
using System.Runtime.InteropServices;
using EsportsDirector.Core;
using EsportsDirector.Platform;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace EsportsDirector.Video;

/// <summary>
/// 窗口捕捉源（对应 OBS 的 window_capture，method=Windows 10 (1903+) / WGC）。
///
/// 数据通路：
///   GraphicsCaptureItem(HWND) → Direct3D11CaptureFramePool → 帧的 IDirect3DTexture2D
///   → CopyResource 到 staging 纹理 → Map 读回 BGRA → 池化 byte[] → 预览控件
///
/// 走 WGC 而不是 BitBlt/PrintWindow 的原因（和 OBS 换用 WGC 的原因一样）：
///   * 游戏用独占/Flip 呈现时 BitBlt 抓到黑屏；
///   * 窗口被遮挡、被其他窗口盖住时依然能抓到内容；
///   * 由 DWM 合成，不触发被捕捉窗口的重绘。
/// 代价是要自己处理 D3D 设备与帧池的重建（窗口缩放时）。
/// </summary>
public sealed class WindowCaptureSource : VideoSource
{
    private static readonly object DeviceLock = new();
    private static ID3D11Device? _d3dDevice;
    private static ID3D11DeviceContext? _context;
    private static IDirect3DDevice? _winrtDevice;

    private readonly IntPtr _hwnd;
    private readonly string _windowTitle;
    private readonly string _windowClass;
    private readonly string _processName;

    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _staging;
    private int _stagingWidth;
    private int _stagingHeight;
    private SizeInt32 _lastSize;
    private volatile bool _running;
    private System.Threading.Timer? _idleStatusTimer;

    public WindowCaptureSource(string name, IntPtr hwnd, string windowTitle, string windowClass, string processName)
        : base(name)
    {
        _hwnd = hwnd;
        _windowTitle = windowTitle;
        _windowClass = windowClass;
        _processName = processName;
        Status = "未启动";
    }

    public override SourceKind Kind => SourceKind.WindowCapture;

    public IntPtr Handle => _hwnd;

    public override (int Width, int Height) NativeSize
    {
        get
        {
            if (_item != null) return (_item.Size.Width, _item.Size.Height);
            if (!NativeMethods.IsWindow(_hwnd)) return (FrameWidth, FrameHeight);
            RECT bounds = GdiInterop.GetCaptureBounds(_hwnd);
            return bounds.Width > 0 && bounds.Height > 0 ? (bounds.Width, bounds.Height) : (FrameWidth, FrameHeight);
        }
    }

    public string WindowTitle => _windowTitle;

    public string WindowClass => _windowClass;

    public string ProcessName => _processName;

    /// <summary>OBS 风格的窗口标识（标题:类名:进程名），便于与 OBS 场景备份对照/迁移。</summary>
    public string ObsWindowId => $"{_windowTitle}:{_windowClass}:{_processName}";

    public static bool IsSupported
    {
        get
        {
            try { return GraphicsCaptureSession.IsSupported(); }
            catch { return false; }
        }
    }

    /// <summary>
    /// 只试探"能不能为这个窗口建捕捉项"，不启动会话。
    /// 系统级拒绝（E_ACCESSDENIED）就发生在这一步，所以这一步就是最准的可用性探测。
    /// </summary>
    public static (bool Ok, string Error) Probe(IntPtr hwnd)
    {
        if (!IsSupported) return (false, "本系统不支持 Windows.Graphics.Capture");
        if (!NativeMethods.IsWindow(hwnd)) return (false, "窗口已关闭");

        try
        {
            var item = CaptureInterop.CreateItemForWindow(hwnd);
            _ = item.Size;
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>把探测失败的原始原因写进状态（用户显式选了 WGC 时用）。</summary>
    public void NoteProbeFailure(string error)
        => Status = "WGC 不可用：" + error;

    /// <summary>窗口所属进程 id（应用程序音频捕捉要用它做进程回环）。</summary>
    public uint TargetProcessId
    {
        get
        {
            NativeMethods.GetWindowThreadProcessId(_hwnd, out uint pid);
            return pid;
        }
    }

    public override void Start()
    {
        if (_running || IsDisposed) return;

        if (!IsSupported)
        {
            Status = "本系统不支持 Windows.Graphics.Capture";
            return;
        }

        if (!NativeMethods.IsWindow(_hwnd))
        {
            Status = "窗口已关闭";
            return;
        }

        string step = "初始化";
        try
        {
            step = "创建 D3D11 设备";
            EnsureDevice();

            step = "创建 GraphicsCaptureItem(CreateForWindow)";
            _item = CaptureInterop.CreateItemForWindow(_hwnd);
            _item.Closed += OnItemClosed;
            _lastSize = _item.Size;

            step = "创建帧池(CreateFreeThreaded)";
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice!,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                _item.Size);
            _framePool.FrameArrived += OnFrameArrived;

            step = "创建捕捉会话";
            _session = _framePool.CreateCaptureSession(_item);

            step = "关闭光标捕捉";
            _session.IsCursorCaptureEnabled = false;

            // 关于捕捉时的黄色边框：Windows 提供了 GraphicsCaptureSession.IsBorderRequired，
            // 但它需要系统授权（GraphicsCaptureAccessKind.Borderless），而那个授权只发给
            // 在包清单里声明了 graphicsCaptureWithoutBorder 能力的打包应用——
            // 未打包程序调用必然失败。既然拿了也没用，这里不再调用，也就避免了依赖 20348+ 的 SDK 投影
            // （本项目把目标框架降到 19041，好让 Windows 10 2004+ 也能跑）。

            step = "StartCapture";
            _session.StartCapture();
            _running = true;
            ResetStats();
            Status = $"捕捉中 · {_item.Size.Width}x{_item.Size.Height}";
            StartIdleStatusTimer();
        }
        catch (Exception ex)
        {
            Status = $"启动失败（{step}）：{ex.Message}";
            ReleaseCaptureObjects();
            _running = false;
        }
    }

    public override void Stop()
    {
        _running = false;
        ReleaseCaptureObjects();
        Status = "已停止";
    }

    private void ReleaseCaptureObjects()
    {
        _idleStatusTimer?.Dispose();
        _idleStatusTimer = null;

        if (_session != null)
        {
            try { _session.Dispose(); } catch { }
            _session = null;
        }

        if (_framePool != null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
            try { _framePool.Dispose(); } catch { }
            _framePool = null;
        }

        if (_item != null)
        {
            _item.Closed -= OnItemClosed;
            _item = null;
        }

        _staging?.Dispose();
        _staging = null;
        _stagingWidth = _stagingHeight = 0;
    }

    private static void EnsureDevice()
    {
        lock (DeviceLock)
        {
            if (_d3dDevice != null) return;

            Result result = D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                null!,   // null = 让运行时自己挑 feature level（显式写 11_1 在部分系统上会 E_INVALIDARG）
                out ID3D11Device device,
                out ID3D11DeviceContext context);
            result.CheckError();

            using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
            var winrt = CaptureInterop.CreateDirect3DDevice(dxgiDevice.NativePointer);

            _d3dDevice = device;
            _context = context;
            _winrtDevice = winrt;
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        _running = false;
        Status = "被捕捉的窗口已关闭";
    }

    /// <summary>
    /// WGC **只在被捕捉窗口的内容真的变化时**才给新帧（这是 Windows 的行为，不是采集卡死）：
    /// 静态窗口上 <c>MeasuredFps</c> 会低到 0.3 甚至 0 —— 旧状态文字"1920x1032 @ 0.3 fps"
    /// 看起来像"捕捉坏了"。这里每秒看一次最后帧龄，超过 1.5 秒就改写成「静止」，
    /// 数据本身不造假（FrameCount / MeasuredFps 仍是真实新内容帧）。
    /// </summary>
    private void StartIdleStatusTimer()
    {
        _idleStatusTimer?.Dispose();
        _idleStatusTimer = new System.Threading.Timer(_ => UpdateIdleStatus(), null, 1000, 1000);
    }

    private void UpdateIdleStatus()
    {
        if (!_running || IsDisposed) return;

        try
        {
            if (NativeMethods.IsIconic(_hwnd))
            {
                Status = "窗口已最小化，WGC 暂停出新帧";
                return;
            }

            TimeSpan age = TimeSinceLastFrame;
            if (age < TimeSpan.FromSeconds(1.5)) return;

            Status = $"捕捉中 · {_lastSize.Width}x{_lastSize.Height} · 静止（画面无变化，最后更新 {age.TotalSeconds:0.0}s 前）";
        }
        catch
        {
            // 定时器线程上的异常不能冒泡（否则整个进程会被带崩）
        }
    }

    protected override string DescribeStatus(string sizeFps) => sizeFps + " · WGC";

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (!_running) return;

        try
        {
            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;

            var size = frame.ContentSize;
            if (size.Width <= 0 || size.Height <= 0) return;

            if (size.Width != _lastSize.Width || size.Height != _lastSize.Height)
            {
                // 窗口大小变了：按 WGC 的规定重建帧池，本帧丢弃
                _lastSize = size;
                sender.Recreate(_winrtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                return;
            }

            IntPtr texturePtr = CaptureInterop.GetTextureFromSurface(frame.Surface, typeof(ID3D11Texture2D).GUID);
            using var texture = new ID3D11Texture2D(texturePtr);
            CopyFrameToPooledBuffer(texture, size.Width, size.Height);
        }
        catch (Exception ex)
        {
            Status = "取帧失败：" + ex.Message;
        }
    }

    private unsafe void CopyFrameToPooledBuffer(ID3D11Texture2D texture, int width, int height)
    {
        var context = _context!;

        if (_staging == null || _stagingWidth != width || _stagingHeight != height)
        {
            _staging?.Dispose();
            _staging = _d3dDevice!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None,
            });
            _stagingWidth = width;
            _stagingHeight = height;
        }

        context.CopyResource(_staging!, texture);

        MappedSubresource mapped = context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            int stride = width * 4;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(stride * height);

            fixed (byte* destination = buffer)
            {
                if (mapped.RowPitch == stride)
                {
                    Buffer.MemoryCopy((void*)mapped.DataPointer, destination, (long)stride * height, (long)stride * height);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        Buffer.MemoryCopy(
                            (void*)(mapped.DataPointer + y * mapped.RowPitch),
                            destination + (long)y * stride,
                            stride,
                            stride);
                    }
                }
            }

            var frame = new VideoFrame(buffer, width, height, stride, FrameCount);
            PublishFrame(frame);
        }
        finally
        {
            context.Unmap(_staging!, 0);
        }
    }

    protected override void DisposeCore()
    {
        _running = false;
        ReleaseCaptureObjects();
    }
}

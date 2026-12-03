using System.Buffers;
using System.Diagnostics;
using EsportsDirector.Core;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// 测试图案视频源：**不依赖任何设备**，产生逐像素可预测的画面。
///
/// 存在的意义：合成器与输出层以前只能靠"抓真实窗口"来验证，那样既慢又不确定
/// （窗口内容会变、可能最小化、还要有人开着窗口）。有了它就能离线断言具体像素值。
///
/// 图案约定（BGRA）：
///   B = x 方向渐变（x=0 → 0，x=width-1 → 255）
///   G = y 方向渐变（y=0 → 0，y=height-1 → 255）
///   R = 常数 128
///   A = 255
/// 另有一个 16×16 的白色方块（标记），位置 = (frameIndex*8 mod (width-16), height/2)，
/// 用来验证"位置/缩放/叠加顺序"是否正确。
/// </summary>
public sealed class TestPatternVideoSource : VideoSource
{
    public const int MarkerSize = 16;
    public const byte MarkerValue = 0xFF;
    public const byte ConstantRed = 128;

    private readonly int _fps;
    private Thread? _thread;
    private volatile bool _running;
    private long _renderedFrames;

    public TestPatternVideoSource(string name, int width = 320, int height = 240, int fps = 30) : base(name)
    {
        Width = Math.Max(2, width);
        Height = Math.Max(2, height);
        _fps = Math.Clamp(fps, 1, 120);
        Status = $"测试图案 {Width}x{Height}";
    }

    public int Width { get; }

    public int Height { get; }

    public override SourceKind Kind => SourceKind.TestPattern;

    public override (int Width, int Height) NativeSize => (Width, Height);

    /// <summary>按约定算出 (x,y) 处的期望颜色（不含标记方块）。</summary>
    public static (byte B, byte G, byte R) ExpectedPixel(int x, int y, int width, int height)
    {
        byte b = width <= 1 ? (byte)0 : (byte)((long)x * 255 / (width - 1));
        byte g = height <= 1 ? (byte)0 : (byte)((long)y * 255 / (height - 1));
        return (b, g, ConstantRed);
    }

    /// <summary>标记方块在某一帧里的左上角（源坐标）。</summary>
    public static int ExpectedMarkerX(long frameIndex, int width)
        => (int)(frameIndex * 8 % Math.Max(1, width - MarkerSize));

    public override void Start()
    {
        if (_running || IsDisposed) return;
        _running = true;
        ResetStats();
        _thread = new Thread(Loop) { IsBackground = true, Name = "ED-TestPattern" };
        _thread.Start();
        Status = $"测试图案 {Width}x{Height} @ {_fps} fps";
    }

    public override void Stop()
    {
        _running = false;
        _thread?.Join(TimeSpan.FromMilliseconds(800));
        _thread = null;
        Status = "已停止";
    }

    /// <summary>手工产出一帧（不起线程、完全确定）。供自检断言具体像素用。</summary>
    public void RenderOnce()
    {
        long frameIndex = _renderedFrames;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Width * 4 * Height);
        Render(buffer, frameIndex);
        _renderedFrames++;
        PublishFrame(new VideoFrame(buffer, Width, Height, Width * 4, frameIndex));
    }

    private void Loop()
    {
        int interval = Math.Max(1, 1000 / _fps);
        var clock = Stopwatch.StartNew();
        long nextFrame = 0;

        while (_running && !IsDisposed)
        {
            long target = nextFrame * interval;
            long elapsed = clock.ElapsedMilliseconds;
            if (elapsed < target)
            {
                int wait = (int)Math.Min(target - elapsed, 20);
                if (wait > 0) Thread.Sleep(wait);
                continue;
            }

            nextFrame++;
            RenderOnce();
        }

        _running = false;
    }

    private void Render(byte[] buffer, long frameIndex)
    {
        int stride = Width * 4;

        for (int y = 0; y < Height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < Width; x++)
            {
                int offset = row + x * 4;
                var (b, g, r) = ExpectedPixel(x, y, Width, Height);
                buffer[offset] = b;
                buffer[offset + 1] = g;
                buffer[offset + 2] = r;
                buffer[offset + 3] = 0xFF;
            }
        }

        // 居中的白色标记方块
        int markerX = ExpectedMarkerX(frameIndex, Width);
        int markerY = Height / 2;
        for (int y = markerY; y < Math.Min(Height, markerY + MarkerSize); y++)
        {
            int row = y * stride;
            for (int x = markerX; x < Math.Min(Width, markerX + MarkerSize); x++)
            {
                int offset = row + x * 4;
                buffer[offset] = MarkerValue;
                buffer[offset + 1] = MarkerValue;
                buffer[offset + 2] = MarkerValue;
                buffer[offset + 3] = 0xFF;
            }
        }
    }

    protected override void DisposeCore()
    {
        _running = false;
        _thread?.Join(TimeSpan.FromMilliseconds(500));
        _thread = null;
        base.DisposeCore();
    }
}

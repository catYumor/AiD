using System.Diagnostics;
using EsportsDirector.Audio;
using EsportsDirector.Core;

namespace EsportsDirector.Output;

/// <summary>
/// 输出层：把"混音成品"与"合成后的一帧"扇出给多个输出端。
///
/// 分层位置：<c>Output</c> 在 <c>Core</c> 与 <c>Audio</c> 之上（它同时用到两者），
/// 契约（<see cref="IAudioSink"/> / <see cref="IVideoSink"/>）留在 Core，因为 Audio 与 UI 都要用它们。
///
/// 两个挂点为什么不在同一个地方：
///   * **音频扇出在 <see cref="AudioEngine"/> 的拉取线程里** —— 那是源环形缓冲的唯一消费者，
///     任何新输出都必须挂在这一层，否则会和监听互相偷样本（见 DEVELOPMENT.md §6.2）。
///   * **视频扇出在本类的合成线程里** —— 它是"合成后那一帧"的唯一生产者。
///   本类把两者包成同一个入口（<see cref="AddAudioSink"/> / <see cref="AddVideoSink"/>），调用方只需要认识 OutputHub。
///
/// 场景快照：<see cref="UpdateScene"/> 必须在 UI 线程调用（它做一次不可变数组拷贝），
/// 合成线程只读这个数组，绝不遍历 <c>ObservableCollection</c>（见 §6.15）。
/// </summary>
public sealed class OutputHub : IDisposable
{
    private readonly AudioEngine _engine;
    private readonly object _videoSinkLock = new();

    // 2.3.2（用户要求）：转场视频 → 游戏画面之间的白屏。必须叠在最终合成画布上，
    // 这样预览 / 录制 / 推流拿到的是同一帧。
    private volatile bool _whiteFlashActive;
    // 白屏峰值：不直接拉到纯白，避免过曝刺眼；0.65 大约是把画面提成浅灰白。
    private const double WhiteFlashPeak = 0.65;
    private long _whiteFlashStartTicks;
    private long _whiteFlashTotalTicks;
    private long _whiteFlashRiseTicks;
    private long _whiteFlashHoldTicks;
    private long _whiteFlashFadeTicks;
    private long _whiteFlashTriggerCount;
    private readonly List<IVideoSink> _videoSinkList = new();
    private IVideoSink[] _videoSinks = Array.Empty<IVideoSink>();
    private volatile SceneItem[] _sceneItems = Array.Empty<SceneItem>();
    private volatile OverlayRenderFrame _overlayFrame = OverlayRenderFrame.Empty;
    private readonly AutoResetEvent _wakeup = new(false);
    private Thread? _videoThread;
    private volatile bool _running;
    private long _framesComposed;
    private long _framesSkipped;
    private long _framesDelivered;
    private long _idleTicks;
    private long _composeTicksTotal;
    private long _composeSamples;
    private bool _canvasClean;
    private int _targetFps = OutputRate.ComposeFps(OutputRate.DefaultRecordFps, OutputRate.DefaultStreamFps);

    public OutputHub(AudioEngine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Compositor = new SceneCompositor();
    }

    public SceneCompositor Compositor { get; }

    /// <summary>与音频共用的媒体时钟。</summary>
    public StreamClock Clock => _engine.Clock;

    /// <summary>最近一帧的合成耗时（毫秒），用于观察合成线程有没有接近饱和。</summary>
    public double LastComposeMilliseconds { get; private set; }

    /// <summary>
    /// **平均**单帧合成耗时（毫秒）。与 <see cref="LastComposeMilliseconds"/> 的区别：
    /// "最近一帧"会被偶发的 GC / 调度抖动带偏，判断"60 帧跑不跑得住"要看窗口内的平均值
    /// （帧预算：30 fps = 33.3 ms，60 fps = 16.6 ms）。只统计真的重算过像素的帧。
    /// </summary>
    public double AverageComposeMilliseconds
    {
        get
        {
            long samples = Interlocked.Read(ref _composeSamples);
            return samples == 0 ? 0 : Interlocked.Read(ref _composeTicksTotal) * 1000.0 / Stopwatch.Frequency / samples;
        }
    }

    /// <summary>参与 <see cref="AverageComposeMilliseconds"/> 平均的采样帧数。</summary>
    public long ComposeSamples => Interlocked.Read(ref _composeSamples);

    /// <summary>最近一帧"视频时间戳 − 音频时间戳"的差值（100ns）。正数=视频超前，是 A/V 同步的体检指标。</summary>
    public long LastAvOffset100Ns { get; private set; }

    /// <summary>
    /// 目标合成帧率（默认 = max(录制 30, 推流 60) = 60，合法值 30 / 60）。
    /// **单一来源是 <see cref="DirectorProject.TargetFps"/>**（由录制 / 推流两项设置派生），
    /// 由 `MainWindow` 同步到这里，不要在别处再写死 30。
    /// 非法值在这里收敛到最近的合法帧率（见 <see cref="OutputRate.Normalize"/>），免得传下去变成
    /// "1000/0 除零"或者"60.5 帧"这种下游看不懂的值。
    /// </summary>
    public int TargetFps
    {
        get => _targetFps;
        set => _targetFps = OutputRate.Normalize(value);
    }

    /// <summary>
    /// 按工程里的两项独立设置刷新合成帧率：**<c>max(录制, 推流)</c>（且 ≥30）**。
    /// 这是"单一合成、两种消费速率"的接缝 —— 录制器 / 推流器各自按自己的设置抽帧与编码，
    /// 合成层只按这个最大值出一次帧（见 <see cref="OutputRate.ComposeFps"/>）。
    /// </summary>
    public void ApplyOutputSettings(int recordFps, int streamFps)
        => TargetFps = OutputRate.ComposeFps(recordFps, streamFps);

    /// <summary>真的重算过像素的帧数（只在场景里有可画的东西时才增加）。</summary>
    public long FramesComposed => Interlocked.Read(ref _framesComposed);

    /// <summary>因为合成线程来不及而跳过的帧数（背压策略：宁可丢帧也不堆积）。</summary>
    public long FramesSkipped => Interlocked.Read(ref _framesSkipped);

    /// <summary>真的交给了至少一个视频输出端的帧数 —— **这个才是"输出了多少帧"**。</summary>
    public long FramesDelivered => Interlocked.Read(ref _framesDelivered);

    /// <summary>空转节拍数：没有输出端、或场景里暂时没画面（此时不重算像素，只是重复送同一帧）。</summary>
    public long IdleTicks => Interlocked.Read(ref _idleTicks);

    /// <summary>当前场景快照里的项数（诊断用）。</summary>
    public int SceneItemCount => _sceneItems.Length;

    public bool IsRunning => _running;

    /// <summary>注册音频输出（转发到 <see cref="AudioEngine"/> 的扇出点；监听已经默认在里面）。</summary>
    public void AddAudioSink(IAudioSink sink) => _engine.AddAudioSink(sink);

    public void RemoveAudioSink(IAudioSink sink) => _engine.RemoveAudioSink(sink);

    public IReadOnlyList<IAudioSink> AudioSinks => _engine.AudioSinks;

    /// <summary>注册视频输出。</summary>
    public void AddVideoSink(IVideoSink sink)
    {
        lock (_videoSinkLock)
        {
            if (_videoSinkList.Contains(sink)) return;
            _videoSinkList.Add(sink);
            _videoSinks = _videoSinkList.ToArray();
        }

        _wakeup.Set();   // 让正在空转的合成线程立刻醒来
    }

    public void RemoveVideoSink(IVideoSink sink)
    {
        lock (_videoSinkLock)
        {
            if (_videoSinkList.Remove(sink)) _videoSinks = _videoSinkList.ToArray();
        }
    }

    public IReadOnlyList<IVideoSink> VideoSinks => _videoSinks;

    /// <summary>更新场景快照（**必须在 UI 线程调用**）。</summary>
    public void UpdateScene(IEnumerable<SceneItem>? items)
    {
        _sceneItems = items == null ? Array.Empty<SceneItem>() : items.ToArray();
        _wakeup.Set();   // 场景可能从"没东西可画"变成"有东西可画"
    }

    /// <summary>当前 overlay 快照（不可变；合成线程只读）。</summary>
    public OverlayRenderFrame OverlayFrame => _overlayFrame;

    /// <summary>
    /// 更新 overlay 图层快照（**必须在 UI 线程调用**）。传入的是 <see cref="OverlayRenderer.Render"/>
    /// 产出的不可变帧：合成线程只做位图叠加，绝不访问 WPF 可视树。
    /// </summary>
    public void UpdateOverlays(OverlayRenderFrame? frame)
    {
        _overlayFrame = frame ?? OverlayRenderFrame.Empty;
        _wakeup.Set();   // 可能从"没有 overlay"变成"有 overlay"
    }

    /// <summary>最近一次合成真的画了几个 overlay 图层（诊断用）。</summary>
    public int LastOverlayDrawn => Compositor.LastOverlayDrawn;

    /// <summary>
    /// 触发一次白屏转场（默认 100ms 变白 + 40ms 保持 + 160ms 淡出，共 300ms）。
    /// 只影响画面，不影响音频；所有视频 sink 都会拿到白屏帧。
    /// </summary>
    public void TriggerWhiteFlash(double riseMs = 100, double holdMs = 40, double fadeMs = 160)
    {
        long tick = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        _whiteFlashRiseTicks = (long)Math.Max(0, riseMs) * Stopwatch.Frequency / 1000;
        _whiteFlashHoldTicks = (long)Math.Max(0, holdMs) * Stopwatch.Frequency / 1000;
        _whiteFlashFadeTicks = (long)Math.Max(0, fadeMs) * Stopwatch.Frequency / 1000;
        _whiteFlashTotalTicks = _whiteFlashRiseTicks + _whiteFlashHoldTicks + _whiteFlashFadeTicks;
        _whiteFlashStartTicks = tick;
        _whiteFlashActive = _whiteFlashTotalTicks > 0;
        if (_whiteFlashActive) Interlocked.Increment(ref _whiteFlashTriggerCount);
    }

    public bool WhiteFlashActive => _whiteFlashActive;

    public long WhiteFlashTriggerCount => Interlocked.Read(ref _whiteFlashTriggerCount);

    public void Start()
    {
        if (_running) return;
        _running = true;
        _videoThread = new Thread(VideoLoop)
        {
            IsBackground = true,
            Name = "ED-Compositor",
            Priority = ThreadPriority.BelowNormal,
        };
        _videoThread.Start();
    }

    public void Stop()
    {
        _running = false;
        _videoThread?.Join(TimeSpan.FromMilliseconds(1000));
        _videoThread = null;
    }

    /// <summary>
    /// 合成线程：按目标帧率产出一帧，推给所有视频 sink。
    ///
    /// 节拍用**微秒**算（<c>nextFrame * 1_000_000 / fps</c>），不用 <c>1000 / fps</c> 的整数毫秒：
    /// 后者对 60 fps 会算出 <c>16 ms</c>（= 62.5 帧/秒）、对 30 fps 算出 <c>33 ms</c>（= 30.3 帧/秒），
    /// 于是"目标 60"实测成 62.5，帧率设置就不准了（自检里实测到的就是这个偏差）。
    /// 与 <see cref="StreamClock"/> 一样用整数换算，长时间跑也不会漂。
    /// </summary>
    private void VideoLoop()
    {
        const long MicrosecondsPerSecond = 1_000_000L;

        byte[] canvas = new byte[Compositor.RequiredBytes];
        byte[] baseCanvas = new byte[Compositor.RequiredBytes];
        long freq = Stopwatch.Frequency;
        long startTicks = Stopwatch.GetTimestamp();
        long nextFrame = 0;
        long frameIndex = 0;

        // 注意初始为 false：new byte[] 的 alpha 是 0（透明黑），必须先清一次才是"不透明黑"
        _canvasClean = false;

        while (_running)
        {
            // ① 一个视频输出端都没有：不做任何像素工作（以前这里会白清 7.9 MiB × N/s）
            if (_videoSinks.Length == 0)
            {
                Interlocked.Increment(ref _idleTicks);
                _wakeup.WaitOne(100);
                startTicks = Stopwatch.GetTimestamp();
                nextFrame = 0;
                continue;
            }

            // 注意：帧率来自单一来源（DirectorProject.TargetFps → 这里），不要在本类里写死 30。
            // TargetFps 的 setter 已经收敛到 30 / 60，这里再夹一次是为了防止有人绕过 setter（反射/字段）。
            int fps = Math.Clamp(TargetFps, 1, 120);

            // 从线程开始（或从"没有输出端"重新开始）到现在的微秒数（先乘后除的整数换算）
            long nowTicks = Stopwatch.GetTimestamp();
            long deltaTicks = nowTicks - startTicks;
            if (deltaTicks < 0) deltaTicks = 0;
            long elapsedUs = deltaTicks / freq * MicrosecondsPerSecond
                             + deltaTicks % freq * MicrosecondsPerSecond / freq;

            long intervalUs = MicrosecondsPerSecond / fps;
            long targetUs = nextFrame * MicrosecondsPerSecond / fps;

            if (elapsedUs < targetUs)
            {
                // AutoResetEvent 只接受毫秒，最多等 20 ms，醒来再核对一次（不会把节拍睡过头）
                long waitUs = Math.Min(targetUs - elapsedUs, 20_000);
                int waitMs = (int)Math.Max(1, waitUs / 1000);
                _wakeup.WaitOne(waitMs);
                continue;
            }

            // 背压：已经落后超过一个间隔就跳过，绝不排队堆积
            if (elapsedUs - targetUs > intervalUs)
            {
                Interlocked.Increment(ref _framesSkipped);
                nextFrame = elapsedUs * fps / MicrosecondsPerSecond;
            }

            nextFrame++;

            SceneItem[] items = _sceneItems;
            OverlayRenderFrame overlayFrame = _overlayFrame;
            IVideoSink[] sinks = _videoSinks;

            // 按 sink 决定要不要 overlay：预览可以隐藏，录制 / 推流恒为 true。
            bool anyWantsOverlay = false;
            bool anyWantsBase = false;
            for (int i = 0; i < sinks.Length; i++)
            {
                if (!sinks[i].IsActive) continue;
                if (sinks[i].IncludeOverlay) anyWantsOverlay = true;
                else anyWantsBase = true;
            }

            bool overlayWanted = overlayFrame.HasItems && Compositor.IncludeOverlay && anyWantsOverlay;
            bool mixed = overlayWanted && anyWantsBase;

            // ② 只有"真的有东西要画"才重算像素；否则画布保持不动，反复送同一份（内容冻结）
            if (AnyDrawable(items, overlayFrame, overlayWanted))
            {
                long composeStart = Stopwatch.GetTimestamp();

                if (mixed)
                {
                    // 视频只 blit 一次到 baseCanvas，再复制给带 overlay 的画布并叠层 —— 不重复解码 / 缩放视频。
                    Compositor.ComposeBase(items, baseCanvas);
                    Buffer.BlockCopy(baseCanvas, 0, canvas, 0, Compositor.RequiredBytes);
                    Compositor.ApplyOverlays(overlayFrame.Items, canvas);
                }
                else if (overlayWanted)
                {
                    Compositor.Compose(items, overlayFrame.Items, canvas, includeOverlay: true);
                }
                else
                {
                    Compositor.Compose(items, null, canvas, includeOverlay: false);
                }

                long composeTicks = Stopwatch.GetTimestamp() - composeStart;
                LastComposeMilliseconds = composeTicks * 1000.0 / Stopwatch.Frequency;
                Interlocked.Add(ref _composeTicksTotal, composeTicks);
                Interlocked.Increment(ref _composeSamples);
                Interlocked.Increment(ref _framesComposed);
                _canvasClean = false;
            }
            else
            {
                // 场景非空但暂时没画面 → 清一次把上一帧的残留擦掉；清过之后就不再动它
                if (!_canvasClean)
                {
                    Compositor.Clear(canvas);
                    _canvasClean = true;
                }

                Interlocked.Increment(ref _idleTicks);
            }

            // 2.3.2：白屏叠加必须在最终画布上、在打时间戳 / 交给 sink 之前完成。
            if (_whiteFlashActive)
            {
                long flashNow = Stopwatch.GetTimestamp();
                long elapsed = flashNow - _whiteFlashStartTicks;
                if (elapsed >= _whiteFlashTotalTicks)
                {
                    _whiteFlashActive = false;
                }
                else
                {
                    double alpha;
                    if (elapsed < _whiteFlashRiseTicks)
                    {
                        double p = _whiteFlashRiseTicks <= 0 ? 1 : elapsed / (double)_whiteFlashRiseTicks;
                        alpha = 1 - (1 - p) * (1 - p);
                    }
                    else if (elapsed < _whiteFlashRiseTicks + _whiteFlashHoldTicks)
                    {
                        alpha = 1;
                    }
                    else
                    {
                        double p = _whiteFlashFadeTicks <= 0
                            ? 1
                            : (elapsed - _whiteFlashRiseTicks - _whiteFlashHoldTicks) / (double)_whiteFlashFadeTicks;
                        alpha = 1 - p * p;
                    }

                    ApplyWhiteFlash(canvas, Compositor.Stride, Compositor.Height, Math.Clamp(alpha, 0, 1));
                    if (mixed)
                        ApplyWhiteFlash(baseCanvas, Compositor.Stride, Compositor.Height, Math.Clamp(alpha, 0, 1));
                }
            }

            long captureQpc = Stopwatch.GetTimestamp();

            // 打时间戳：与音频块同一条时钟（这就是"音视频对齐"的基准）
            long presentationTime = Clock.FromQpc(captureQpc);
            LastAvOffset100Ns = presentationTime - _engine.LastAudioStreamTime100Ns;

            if (sinks.Length == 0) continue;

            frameIndex++;
            var canvasSnapshot = new VideoFrameSnapshot(canvas, Compositor.Width, Compositor.Height,
                Compositor.Stride, frameIndex, captureQpc)
            {
                PresentationTime100Ns = presentationTime,
            };
            VideoFrameSnapshot? baseSnapshot = null;
            if (mixed)
            {
                baseSnapshot = new VideoFrameSnapshot(baseCanvas, Compositor.Width, Compositor.Height,
                    Compositor.Stride, frameIndex, captureQpc)
                {
                    PresentationTime100Ns = presentationTime,
                };
            }

            int delivered = 0;
            for (int i = 0; i < sinks.Length; i++)
            {
                try
                {
                    if (!sinks[i].IsActive) continue;

                    // mixed 时，隐藏 overlay 的 sink 拿到 base；其它 sink 拿到叠好 overlay 的画布。
                    VideoFrameSnapshot snapshot = mixed && !sinks[i].IncludeOverlay
                        ? baseSnapshot!
                        : canvasSnapshot;
                    sinks[i].Submit(snapshot, frameIndex);
                    delivered++;
                }
                catch
                {
                    // 单个 sink 出错不能拖垮合成线程
                }
            }

            // ③ 计数语义修正：Delivered 才是"真的送出多少帧"
            if (delivered > 0) Interlocked.Increment(ref _framesDelivered);
        }

        _running = false;
    }

    /// <summary>
    /// 场景里有没有"能画出东西"的项（可见视频源有最新帧，或本次要叠 overlay）。
    /// 这个检查很便宜，先在合成之前做。
    /// </summary>
    /// <summary>把一张 BGRA 画布按 alpha 混向白色（A 保持不透明）。</summary>
    private static void ApplyWhiteFlash(byte[] buffer, int stride, int height, double alpha)
    {
        if (alpha <= 0) return;
        byte white = (byte)Math.Clamp((int)(alpha * 255 * WhiteFlashPeak), 0, 255);
        int inv = 255 - white;
        int length = Math.Min(buffer.Length, stride * height);
        for (int i = 0; i + 3 < length; i += 4)
        {
            // B, G, R；A 置为不透明，避免把底下透明区带入白屏
            buffer[i] = (byte)((buffer[i] * inv + 255 * white) / 255);
            buffer[i + 1] = (byte)((buffer[i + 1] * inv + 255 * white) / 255);
            buffer[i + 2] = (byte)((buffer[i + 2] * inv + 255 * white) / 255);
            buffer[i + 3] = 255;
        }
    }

    private static bool AnyDrawable(SceneItem[] items, OverlayRenderFrame overlayFrame, bool includeOverlay)
    {
        if (includeOverlay && overlayFrame.HasItems) return true;

        for (int i = 0; i < items.Length; i++)
        {
            SceneItem item = items[i];
            if (!item.Visible) continue;
            if (item.Source is VideoSource video && video.HasFrame) return true;
        }

        return false;
    }

    public void Dispose()
    {
        Stop();
        _wakeup.Dispose();
    }
}

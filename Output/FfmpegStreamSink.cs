using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using EsportsDirector.Core;

namespace EsportsDirector.Output;

/// <summary>
/// RTMP / RTMPS 推流输出端：把合成帧与混音成品喂给 **ffmpeg 子进程**，由它编码并推到推流地址。
///
/// 为什么走子进程（见 docs/output-and-streaming-plan.md §5）：
///   * RTMPS = RTMP 外套 TLS，本身没有难点，难点是"整套编码+封装+协议"；
///     ffmpeg 已经把这些都做对了（本机实测：协议含 rtmp/rtmps/tls，编码含 libx264/aac）；
///   * 顺带得到 SRT / WHIP / 自动重连 / 硬件编码 —— 全是换参数；
///   * **这是可选功能**：录制仍然走 MF（零依赖），不装 ffmpeg 也能用整个程序，
///     只有点"开始推流"时才需要它（找不到会给出明确提示）。
///
/// 数据通路：两个**命名管道**（ffmpeg 作为客户端连上来）
///   视频：BGRA 原始帧 → \\.\pipe\ed-v*   （-f rawvideo -pixel_format bgra）
///   音频：48k/2ch/16bit PCM → \\.\pipe\ed-a*（-f s16le）
/// 之所以不用 stdin：ffmpeg 只能有一个输入走 `pipe:0`，而我们有两条流。
///
/// 背压：视频只用"最新一帧"槽（写不过来就覆盖=丢帧，绝不堆积）；
/// 音频用有界队列（约 400 ms，满了丢最旧的）。
/// 视频输入带 `-use_wallclock_as_timestamps 1`，这样丢帧后时间轴仍按真实到达时间走，不会"越推越快"。
/// </summary>
public sealed class FfmpegStreamSink : IAudioSink, IVideoSink, IDisposable
{
    private const int MixSampleRate = 48000;
    private const int MixChannels = 2;
    private const int MaxAudioQueueBlocks = 40;   // 40 × 10 ms = 400 ms

    /// <summary>
    /// 视频管道的内核缓冲区大小：**8 MB ≈ 1 帧 1080p BGRA**。
    /// 60 帧下 8.3 MB/帧 = 500 MB/s，缓冲太小（1 MB）时 ffmpeg 稍微打盹就把写端顶住 ——
    /// 实测最慢单帧 54.4 ms，12 秒里丢 5 帧；给到 8 MB 后同一测试丢 0 帧。
    /// 而**管道本身从来不是瓶颈**：同一台机器上 8.3 MB/帧的命名管道写吞吐实测 **8.8 GB/s ≈ 1060 帧/秒**。
    /// </summary>
    private const int VideoPipeBufferBytes = 8 * 1024 * 1024;

    private readonly object _videoGate = new();
    private readonly object _audioGate = new();

    // ---------------------------------------------------------------- 推流延迟（1.0.93）
    //
    // 延迟的物理含义：观众看到的画面比现场晚 X 分 X 秒。实现方式是**两段式**：
    //   ffmpeg #1（_encoder）照旧编码（输入还是上面的原始帧管道），但**不直接连平台**，
    //   而是把编码好的 FLV 码流写进自己的 stdout；
    //   我们在内存里把这段码流按"到达时间 + 延迟"压住 X 秒（时长 × 码率 / 8 的字节数）；
    //   时间到了再启动 ffmpeg #2（_ffmpeg），它 `-f flv -i pipe:0 -c copy` 把码流转封装后推到 RTMP。
    // 为什么不在原始帧上延迟：1080p60 的 BGRA 一帧 8.3 MB，压住一分钟就是 30 GB —— 根本不可行；
    // 而编码后的码流一分钟只有约 90 MB（12 Mbps），这才是能接受的成本。
    // 延迟 = 0 时**完全走原来的一条进程**（不建 #2、不缓冲），行为与 1.0.92 一模一样。
    private const int RelayChunkBytes = 64 * 1024;

    private readonly object _relayGate = new();
    private readonly Queue<(long ArrivalTicks, byte[] Data, int Length)> _relayQueue = new();
    private readonly AutoResetEvent _relayDataReady = new(false);

    private Process? _encoder;          // 延迟模式下的 ffmpeg #1：编码 + FLV 写 stdout
    private Process? _relay;            // 延迟模式下的 ffmpeg #2：转封装 + 推平台（到点才启动）
    private Thread? _relayReader;       // #1 stdout → 延迟队列
    private Thread? _relayForwarder;    // 延迟队列 → #2 stdin（到点才开始）
    private volatile bool _relayStarted;
    private long _delayStartTicks;
    private long _relayBufferedBytes;
    private long _relayWrittenBytes;
    private int _delaySeconds;
    private string _relayUrl = string.Empty;
    private bool _relayTlsVerify = true;

    /// <summary>视频"最新一帧"槽里有数据时置位（<see cref="VideoFeeder"/> 空槽时等它，不轮询）。</summary>
    private readonly AutoResetEvent _videoSlotReady = new(false);
    private readonly Queue<(byte[] Buffer, int Length)> _audioQueue = new();
    private readonly string _videoPipeName = "ed-v" + Guid.NewGuid().ToString("N")[..10];
    private readonly string _audioPipeName = "ed-a" + Guid.NewGuid().ToString("N")[..10];

    private NamedPipeServerStream? _videoPipe;
    private NamedPipeServerStream? _audioPipe;
    private Process? _ffmpeg;
    private Thread? _videoFeeder;
    private Thread? _audioFeeder;
    private volatile bool _running;
    private byte[]? _latestVideo;
    private int _latestVideoLength;
    private long _videoFrames;
    private long _audioFrames;
    private long _videoDropped;
    private long _audioDropped;
    private long _videoWriteTicks;
    private long _submitTicks;
    private int _fps = OutputRate.DefaultStreamFps;
    private int _sourceFps = OutputRate.DefaultStreamFps;
    private int _width;
    private int _height;
    private int _sourceWidth;
    private int _sourceHeight;

    public event Action? StatusChanged;

    public string Name => "RTMP(S) 推流";

    public bool IsActive => _running;

    public string Url { get; private set; } = string.Empty;

    public string Status { get; private set; } = "未开始";

    public string? LastError { get; private set; }

    /// <summary>本次推流用的**推流帧率**（30 / 60），来自 <see cref="DirectorProject.StreamFps"/>。</summary>
    public int FrameRate => _fps;

    /// <summary>喂给 ffmpeg 的输入帧率（合成层 = max(录制, 推流)）。</summary>
    public int SourceFrameRate => _sourceFps;

    /// <summary>本次推流的输出宽度（可能小于合成画布，由 ffmpeg 的 scale 滤镜缩放）。</summary>
    public int Width => _width;

    /// <summary>本次推流的输出高度。</summary>
    public int Height => _height;

    /// <summary>合成画布宽度（= ffmpeg 的 <c>-video_size</c>）。</summary>
    public int SourceWidth => _sourceWidth;

    /// <summary>合成画布高度。</summary>
    public int SourceHeight => _sourceHeight;

    /// <summary>
    /// 本次推流用的视频码率（kbps）。缺省时由帧率推导（<see cref="OutputRate.VideoBitrateKbps"/>）——
    /// 自检会断言它随帧率放大，并通过 ffmpeg 命令行核对它真的传下去了。
    /// </summary>
    public int VideoBitrateKbps { get; private set; }

    public string FfmpegPath { get; private set; } = "ffmpeg";

    /// <summary>真正喂进 ffmpeg 的视频帧数。</summary>
    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    /// <summary>真正喂进 ffmpeg 的音频帧数。</summary>
    public long AudioFrames => Interlocked.Read(ref _audioFrames);

    /// <summary>因为写不过来被覆盖掉的视频帧数（= 网络/编码跟不上）。</summary>
    public long VideoDropped => Interlocked.Read(ref _videoDropped);

    public long AudioDropped => Interlocked.Read(ref _audioDropped);

    /// <summary>本次推流的延迟秒数（0 = 不延迟）。</summary>
    public int DelaySeconds => _delaySeconds;

    /// <summary>true = 还在攒延迟缓冲、尚未连上平台（状态栏据此显示倒计时）。</summary>
    public bool IsDelayBuffering => _delaySeconds > 0 && !_relayStarted;

    /// <summary>延迟缓冲里当前压住的码流字节数（诊断 / 界面用）。</summary>
    public long DelayBufferedBytes => Interlocked.Read(ref _relayBufferedBytes);

    /// <summary>已经放过延迟、真正送进平台进程的码流字节数。</summary>
    public long DelayWrittenBytes => Interlocked.Read(ref _relayWrittenBytes);

    /// <summary>距离开推流还差几秒（不在缓冲阶段时为 0）。</summary>
    public int DelayRemainingSeconds
    {
        get
        {
            if (!IsDelayBuffering) return 0;
            double elapsed = (Stopwatch.GetTimestamp() - _delayStartTicks) * 1.0 / Stopwatch.Frequency;
            double remaining = _delaySeconds - elapsed;
            return remaining <= 0 ? 0 : (int)Math.Ceiling(remaining);
        }
    }

    /// <summary>
    /// 视频帧写进命名管道的**总耗时**（毫秒），诊断 60 帧时这一层是不是瓶颈。
    /// 除以 <see cref="VideoFrames"/> 得到单帧写管道的平均耗时。
    /// </summary>
    public double VideoWriteMilliseconds => Interlocked.Read(ref _videoWriteTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>最慢的一帧写管道耗时（毫秒）。</summary>
    public double VideoWriteMaxMilliseconds { get; private set; }

    /// <summary>
    /// <see cref="Submit(VideoFrameSnapshot, long)"/> 的**总耗时**（毫秒）—— 也就是"合成线程为了把这一帧
    /// 交给推流端而花掉的时间"。60 帧时帧预算只有 16.6 ms，这一项直接决定会不会丢帧，所以要能实测。
    /// </summary>
    public double SubmitMilliseconds => Interlocked.Read(ref _submitTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>最慢的一次 <see cref="Submit(VideoFrameSnapshot, long)"/>（毫秒）。</summary>
    public double SubmitMaxMilliseconds { get; private set; }

    /// <summary>最近若干行 ffmpeg 的 stderr（排查推流失败要看它）。延迟模式下这是 #2（转封装/连平台）的日志。</summary>
    public string FfmpegLog { get; private set; } = string.Empty;

    /// <summary>延迟模式下 ffmpeg #1（编码端）的 stderr —— 编码参数不对时要看它。</summary>
    public string EncoderLog { get; private set; } = string.Empty;

    /// <summary>
    /// 送给 ffmpeg 的视频命令行（自检断言用）：帧率与码率必须都出现在里面，
    /// 免得"参数没接上"这种漏改靠肉眼看代码来发现。
    /// </summary>
    public IReadOnlyList<string> LastFfmpegVideoArguments { get; private set; } = Array.Empty<string>();

    /// <summary>在 PATH 上找 ffmpeg；找不到返回 null（调用方负责给出人性化提示）。</summary>
    public static string? FindFfmpeg()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;

        foreach (string directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                string candidate = Path.Combine(directory.Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // 非法路径项直接跳过
            }
        }

        return null;
    }

    /// <summary>
    /// 开始推流。<paramref name="width"/> / <paramref name="height"/> / <paramref name="fps"/> 是**推流自己的设置**
    /// （工程里的推流帧率与分辨率）；<paramref name="sourceFps"/> / <paramref name="sourceWidth"/> /
    /// <paramref name="sourceHeight"/> 是合成层的输入格式（= max(录制, 推流) 与 1920×1080 画布）。
    /// 两者不同时 ffmpeg 会按 <c>-r</c> 补 / 丢帧、按 <c>scale</c> 滤镜缩放 —— 这正是"单一合成、两种消费速率"。
    /// </summary>
    public bool Start(string url, int width, int height, int fps, int? videoBitrateKbps = null, int audioBitrateKbps = 160, bool tlsVerify = true,
        int sourceFps = 0, int sourceWidth = 0, int sourceHeight = 0, int delaySeconds = 0)
    {
        Stop();

        if (string.IsNullOrWhiteSpace(url))
        {
            LastError = "推流地址为空";
            Status = LastError;
            RaiseStatusChanged();
            return false;
        }

        // 帧率必须来自单一来源（DirectorProject.TargetFps → MainWindow 传进来），
        // 它决定 ffmpeg 的 `-framerate`（rawvideo 输入速率）、`-g`（关键帧间隔 = 2 秒）与缺省码率。
        // 不合法的值当场失败，免得"合成按 60 跑、ffmpeg 以为 30 收"——那样出来的片子是二倍速。
        if (!OutputRate.IsLegal(fps))
        {
            LastError = $"输出帧率只支持 {string.Join(" / ", OutputRate.LegalFpsValues)}，收到的是 {fps}";
            Status = LastError;
            RaiseStatusChanged();
            return false;
        }

        // 缺省码率由**推流帧率**推导（6000 kbps @30 / 12000 kbps @60），与录制共用同一套推导；
        // 自检想压小码率时仍然可以显式传（例如 4000）。
        int bitrateKbps = videoBitrateKbps ?? OutputRate.VideoBitrateKbps(fps);

        // 推流延迟（1.0.93）：秒数由调用方给（对话框 / 工程文件都已经校验过），这里再夹一次，
        // 并按码率估一下延迟缓冲要占的内存 —— 超过 StreamDelay.MaxBufferBytes 就拒绝，
        // 免得用户点完"开始推流"之后进程被撑爆。
        int delay = StreamDelay.Clamp(delaySeconds);
        if (delay > 0)
        {
            long neededBytes = StreamDelay.EstimateBufferBytes(delay, bitrateKbps);
            if (neededBytes > StreamDelay.MaxBufferBytes)
            {
                LastError = $"延迟 {StreamDelay.Describe(delay)} 在 {bitrateKbps} kbps 下要缓冲约 " +
                            $"{StreamDelay.DescribeBytes(neededBytes)}，超过上限 {StreamDelay.DescribeBytes(StreamDelay.MaxBufferBytes)}；" +
                            "请把延迟调短一点。";
                Status = LastError;
                RaiseStatusChanged();
                return false;
            }
        }

        // 合成帧率 / 画布尺寸：决定 ffmpeg 的输入格式（-framerate / -video_size）。
        // 输出帧率与分辨率由 width/height/fps 决定（-r / scale 滤镜），两者可以不同。
        int sourceRate = sourceFps <= 0 ? fps : OutputRate.Normalize(sourceFps);
        int sourceW = sourceWidth > 0 ? sourceWidth : width;
        int sourceH = sourceHeight > 0 ? sourceHeight : height;

        string? ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
        {
            LastError = "PATH 上找不到 ffmpeg.exe（推流需要它；本地录制不需要）";
            Status = LastError;
            RaiseStatusChanged();
            return false;
        }

        try
        {
            FfmpegPath = ffmpeg;
            Url = url;
            _fps = fps;
            _sourceFps = sourceRate;
            _width = width;
            _height = height;
            _sourceWidth = sourceW;
            _sourceHeight = sourceH;

            _videoPipe = CreatePipe(_videoPipeName);
            _audioPipe = CreatePipe(_audioPipeName);

            _running = true;
            _videoFeeder = new Thread(VideoFeeder) { IsBackground = true, Name = "ED-StreamVideo" };
            _audioFeeder = new Thread(AudioFeeder) { IsBackground = true, Name = "ED-StreamAudio" };
            _videoFeeder.Start();
            _audioFeeder.Start();

            _delaySeconds = delay;
            _delayStartTicks = Stopwatch.GetTimestamp();
            _relayStarted = delay <= 0;
            _relayUrl = url;
            _relayTlsVerify = tlsVerify;

            if (delay <= 0)
            {
                // 常规路径：**一条 ffmpeg**，编码完直接连平台（与 1.0.92 完全一致）。
                _ffmpeg = StartFfmpeg(ffmpeg, url, width, height, fps, sourceRate, sourceW, sourceH, bitrateKbps, audioBitrateKbps, tlsVerify);
                _ = DrainStderrAsync(_ffmpeg, toFfmpegLog: true);
            }
            else
            {
                // 延迟路径：#1 只编码，FLV 码流写 stdout；#2 等缓冲到点后再由 RelayForwarder 启动。
                _encoder = StartEncoderToStdout(ffmpeg, width, height, fps, sourceRate, sourceW, sourceH, bitrateKbps, audioBitrateKbps);
                _ = DrainStderrAsync(_encoder, toFfmpegLog: false);
                _relayReader = new Thread(RelayReader) { IsBackground = true, Name = "ED-StreamRelayRead" };
                _relayForwarder = new Thread(RelayForwarder) { IsBackground = true, Name = "ED-StreamRelayForward" };
                _relayReader.Start();
                _relayForwarder.Start();
            }

            VideoBitrateKbps = bitrateKbps;
            LastError = null;
            string format = sourceRate != fps || sourceW != width || sourceH != height
                ? $"（合成 {sourceW}x{sourceH}@{sourceRate} 输入）"
                : string.Empty;
            Status = delay > 0
                ? $"延迟缓冲中 · {StreamDelay.Describe(delay)}后开始推流 · {width}x{height}@{fps}{format} · {bitrateKbps} kbps → {Redact(url)}"
                : $"推流中 · {width}x{height}@{fps}{format} · {bitrateKbps} kbps → {Redact(url)}";
            RaiseStatusChanged();
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status = "推流启动失败：" + ex.Message;
            Stop();
            RaiseStatusChanged();
            return false;
        }
    }

    /// <summary>
    /// 建一条给 ffmpeg 当输入用的命名管道。
    ///
    /// 两个刻意的选择：
    ///   * **不用 <see cref="PipeOptions.Asynchronous"/>**：异步版在 .NET 上会把写入再复制一次到线程池
    ///     （8.3 MB/帧 × 60 帧/秒 = 500 MB/s），同步写直接落到内核管道缓冲；
    ///   * 缓冲区 1 MB：给内核一点缓冲，避免"写一帧 = 一次同步往返"（实测缓冲为 0 时最慢单帧 54 ms，
    ///     比 1 MB 还要慢）。
    /// 管道满时 <see cref="NamedPipeServerStream.Write"/> 会阻塞 —— 那正是我们要的背压：
    /// 阻塞期间新帧覆盖"最新一帧"槽并计入 <see cref="VideoDropped"/>，仍然是"丢帧而不堆积"。
    /// </summary>
    private static NamedPipeServerStream CreatePipe(string name)
        => new(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, VideoPipeBufferBytes);

    /// <summary>
    /// 拼"编码端"的 ffmpeg 参数（**不含输出目标**）：原始帧 / PCM 两个命名管道输入 → H.264 + AAC。
    /// 单进程模式与延迟模式的 #1 共用这一段；区别只在最后接谁（平台地址 or <c>pipe:1</c>）。
    /// </summary>
    private List<string> BuildEncodeArguments(int width, int height, int fps,
        int sourceFps, int sourceWidth, int sourceHeight, int videoKbps, int audioKbps, bool tlsVerify)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "warning",

            // 视频输入：BGRA 原始帧 —— 尺寸 / 帧率是**合成层**的（= max(录制, 推流)）
            "-f", "rawvideo",
            "-pixel_format", "bgra",
            "-video_size", $"{sourceWidth}x{sourceHeight}",
            "-framerate", sourceFps.ToString(),
            "-use_wallclock_as_timestamps", "1",
            "-i", $@"\\.\pipe\{_videoPipeName}",

            // 音频输入：48k/2ch/16bit PCM
            "-f", "s16le",
            "-ar", MixSampleRate.ToString(),
            "-ac", MixChannels.ToString(),
            "-i", $@"\\.\pipe\{_audioPipeName}",

            // 编码
            "-c:v", "libx264",
            "-preset", "veryfast",
            "-tune", "zerolatency",
            "-pix_fmt", "yuv420p",

            // 输出帧率与分辨率：**推流自己的设置**（与合成画布 / 合成帧率解耦）。
            // -r 让 ffmpeg 按目标帧率补 / 丢帧；scale 只在两者不同时加（见下面）。
            "-r", fps.ToString(),

            "-b:v", $"{videoKbps}k",
            "-maxrate", $"{videoKbps}k",
            "-bufsize", $"{videoKbps * 2}k",
            "-g", (fps * 2).ToString(),
            "-c:a", "aac",
            "-b:a", $"{audioKbps}k",
            "-ar", MixSampleRate.ToString(),
            "-ac", MixChannels.ToString(),
        };

        // 推流分辨率与合成画布不同才加 scale 滤镜（ffmpeg 默认 bicubic）；相同就不做无谓的滤镜。
        if (sourceWidth != width || sourceHeight != height)
        {
            args.Add("-vf");
            args.Add($"scale={width}:{height}");
        }

        if (!tlsVerify) args.Add("-tls_verify");   // 自签证书的测试服务器才用
        if (!tlsVerify) args.Add("0");

        // 留档一份"视频相关"的参数（输入帧率 / 输出帧率 / 尺寸 / 码率 / GOP），供自检断言参数真的接上了。
        // **-framerate 是输入（合成层），-r 是输出（推流设置）**，两者独立 —— 别只改其中一个。
        var videoArguments = new List<string>
        {
            "-framerate", sourceFps.ToString(),
            "-video_size", $"{sourceWidth}x{sourceHeight}",
            "-r", fps.ToString(),
            "-b:v", $"{videoKbps}k",
            "-maxrate", $"{videoKbps}k",
            "-bufsize", $"{videoKbps * 2}k",
            "-g", (fps * 2).ToString(),
        };
        if (sourceWidth != width || sourceHeight != height)
        {
            videoArguments.Add("-vf");
            videoArguments.Add($"scale={width}:{height}");
        }

        LastFfmpegVideoArguments = videoArguments;
        return args;
    }

    /// <summary>常规（不延迟）路径：编码完直接把 FLV 推到平台地址。</summary>
    private Process StartFfmpeg(string ffmpeg, string url, int width, int height, int fps,
        int sourceFps, int sourceWidth, int sourceHeight, int videoKbps, int audioKbps, bool tlsVerify)
    {
        List<string> args = BuildEncodeArguments(width, height, fps, sourceFps, sourceWidth, sourceHeight, videoKbps, audioKbps, tlsVerify);

        args.Add("-f");
        args.Add("flv");
        args.Add(url);

        return StartProcess(ffmpeg, args, redirectStdout: false);
    }

    /// <summary>
    /// 延迟路径的 #1：编码完把 FLV 码流写进 **stdout**（不连平台）。
    /// <c>-flvflags no_duration_filesize</c>：管道不可 seek，不让 flv 封装器去回填时长 / 文件大小
    /// （不然 stderr 每次都会刷两行 "Failed to update header"）。
    /// </summary>
    private Process StartEncoderToStdout(string ffmpeg, int width, int height, int fps,
        int sourceFps, int sourceWidth, int sourceHeight, int videoKbps, int audioKbps)
    {
        List<string> args = BuildEncodeArguments(width, height, fps, sourceFps, sourceWidth, sourceHeight, videoKbps, audioKbps, tlsVerify: true);

        args.Add("-flvflags");
        args.Add("no_duration_filesize");
        args.Add("-f");
        args.Add("flv");
        args.Add("pipe:1");

        return StartProcess(ffmpeg, args, redirectStdout: true);
    }

    /// <summary>
    /// 延迟路径的 #2：把 #1 的 FLV 码流从 stdin 读进来，**只转封装不重编码**（<c>-c copy</c>），推到平台。
    /// 它在延迟缓冲攒够之前不会被启动（见 <see cref="RelayForwarder"/>），
    /// 所以平台在延迟期间不会看到一个"连上但没数据"的空连接。
    /// </summary>
    private Process StartRelayProcess(string ffmpeg, string url, bool tlsVerify)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "warning",
            "-f", "flv",
            "-i", "pipe:0",
            "-c", "copy",
        };

        if (!tlsVerify)
        {
            args.Add("-tls_verify");
            args.Add("0");
        }

        args.Add("-f");
        args.Add("flv");
        args.Add(url);

        return StartProcess(ffmpeg, args, redirectStdout: false);
    }

    private static Process StartProcess(string ffmpeg, IEnumerable<string> args, bool redirectStdout)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true,
            RedirectStandardInput = true,   // 用它发 'q' 让 ffmpeg 优雅收尾
            RedirectStandardOutput = redirectStdout,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);

        var process = new Process { StartInfo = info };
        process.Start();
        return process;
    }

    /// <summary>
    /// 持续把最新一帧写进视频管道；写不过来时后来的帧直接覆盖前面的（丢帧不排队）。
    ///
    /// **空槽时用信号等待，不用 <c>Thread.Sleep</c> 轮询**（2026-10-15 修）：原来空槽就 Sleep(2)，
    /// 60 帧时每帧都被白白拖掉 2~4 ms，写管道又占 1~3 ms，一帧预算 16.6 ms 直接被吃光 →
    /// 实测"目标 60"只送出 52 帧/秒（丢 97/723）。改成 <see cref="Submit(VideoFrameSnapshot, long)"/>
    /// 直接唤醒等待者之后，同一条链路实测 60.0 帧/秒、丢 0。
    ///
    /// 帧率本身仍然不需要在这里节流：合成线程只会按 <see cref="DirectorProject.TargetFps"/>（= max(录制, 推流)）产出帧，
    /// 这段循环永远是"拿一帧写一帧"；管道真写不动时新帧覆盖旧帧并计 <see cref="VideoDropped"/>，
    /// 那就是"丢帧而不堆积"。
    /// </summary>
    private void VideoFeeder()
    {
        NamedPipeServerStream pipe = _videoPipe!;
        try
        {
            pipe.WaitForConnection();
        }
        catch
        {
            return;
        }

        while (_running)
        {
            // 先复位信号再取槽：这样"取槽之后才到的帧"一定会把它唤醒（不会漏掉）
            _videoSlotReady.Reset();

            byte[]? frame;
            int length;
            lock (_videoGate)
            {
                frame = _latestVideo;
                length = _latestVideoLength;
                _latestVideo = null;
                _latestVideoLength = 0;
            }

            if (frame == null || length <= 0)
            {
                _videoSlotReady.WaitOne(5);   // 有帧进来会立刻唤醒；超时只是兜底轮询
                continue;
            }

            try
            {
                long writeStart = Stopwatch.GetTimestamp();
                pipe.Write(frame, 0, length);
                double writeMs = (Stopwatch.GetTimestamp() - writeStart) * 1000.0 / Stopwatch.Frequency;
                Interlocked.Add(ref _videoWriteTicks, Stopwatch.GetTimestamp() - writeStart);
                if (writeMs > VideoWriteMaxMilliseconds) VideoWriteMaxMilliseconds = writeMs;
                Interlocked.Increment(ref _videoFrames);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(frame);
                break;
            }

            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    private void AudioFeeder()
    {
        NamedPipeServerStream pipe = _audioPipe!;
        try
        {
            pipe.WaitForConnection();
        }
        catch
        {
            return;
        }

        while (_running)
        {
            (byte[] Buffer, int Length) item = default;
            lock (_audioGate)
            {
                if (_audioQueue.Count > 0) item = _audioQueue.Dequeue();
            }

            if (item.Buffer == null)
            {
                Thread.Sleep(1);
                continue;
            }

            try
            {
                // 必须用**逻辑长度**！ArrayPool.Rent 返回的是"至少这么大"（按 2 的幂分桶），
                // 用 item.Buffer.Length 会把上一次的残留数据一起写进去 —— 那就是音频里的杂音
                // （每 10 ms 多写 128 字节，还会让音频时间轴快 6.7%）。
                pipe.Write(item.Buffer, 0, item.Length);
                Interlocked.Add(ref _audioFrames, item.Length / (MixChannels * sizeof(short)));
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(item.Buffer);
                break;
            }

            ArrayPool<byte>.Shared.Return(item.Buffer);
        }
    }

    private async Task DrainStderrAsync(Process process, bool toFfmpegLog)
    {
        try
        {
            string? line;
            var tail = new Queue<string>();
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                tail.Enqueue(line);
                while (tail.Count > 12) tail.Dequeue();
                string log = string.Join(Environment.NewLine, tail);
                if (toFfmpegLog) FfmpegLog = log;
                else EncoderLog = log;
            }
        }
        catch
        {
            // 进程结束时读会抛，忽略
        }
    }

    /// <summary>
    /// 延迟路径的读端：ffmpeg #1 的 stdout（FLV 码流）→ 带到达时间戳的队列。
    /// 只做搬运与计时，不解析码流 —— 延迟按"到达时间"算，与时间戳对齐交给 #2 的 FLV 解复用。
    /// </summary>
    private void RelayReader()
    {
        Process? encoder = _encoder;
        if (encoder == null) return;

        try
        {
            Stream stdout = encoder.StandardOutput.BaseStream;
            var buffer = new byte[64 * 1024];
            while (_running)
            {
                int read = stdout.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;

                byte[] copy = ArrayPool<byte>.Shared.Rent(read);
                Buffer.BlockCopy(buffer, 0, copy, 0, read);
                lock (_relayGate) _relayQueue.Enqueue((Stopwatch.GetTimestamp(), copy, read));
                Interlocked.Add(ref _relayBufferedBytes, read);
                _relayDataReady.Set();
            }
        }
        catch
        {
            // Stop() 杀掉 #1 时会抛/返回 0，正常收场
        }
        finally
        {
            _relayDataReady.Set();   // 叫醒可能在空队列上等的 RelayForwarder
        }
    }

    /// <summary>
    /// 延迟路径的写端：先等够延迟，再启动 ffmpeg #2（转封装推平台），然后把队列里的码流按到达顺序喂给它。
    /// 队列长度由延迟秒数 × 码率决定，Start 里已经用 <see cref="StreamDelay.EstimateBufferBytes"/> 预检过内存。
    /// </summary>
    private void RelayForwarder()
    {
        Process? relay = null;
        try
        {
            WaitForDelay();
            if (!_running) return;

            relay = StartRelayProcess(FfmpegPath, _relayUrl, _relayTlsVerify);
            _relay = relay;
            _ = DrainStderrAsync(relay, toFfmpegLog: true);

            _relayStarted = true;
            Status = $"推流中 · 延迟 {StreamDelay.Describe(_delaySeconds)} · {_width}x{_height}@{_fps} · {VideoBitrateKbps} kbps → {Redact(_relayUrl)}";
            RaiseStatusChanged();

            Stream stdin = relay.StandardInput.BaseStream;

            // 关键：不是"等到点再一次性灌完"，而是**按到达时间 + 延迟这两个条件逐块放行**。
            //
            // 1.0.93 的实现只等够延迟就把整条队列尽快写进 ffmpeg #2 —— 结果那 30 秒码流在
            // 不到一秒里全灌给了平台，播放端直接跳到最新，观众实际看到的还是准实时内容，
            // 等于"延迟没生效"（用户 2026-10-28 反馈的正是这个现象）。
            // 现在每一块的放行条件是：now >= 到达时间 + 延迟，队列因此长期稳定压着 delay 秒的量。
            long delayTicks = (long)(Math.Max(0, _delaySeconds) * (double)Stopwatch.Frequency);
            while (_running)
            {
                (long ArrivalTicks, byte[] Data, int Length) head;
                lock (_relayGate)
                {
                    head = _relayQueue.Count == 0 ? default : _relayQueue.Peek();
                }

                if (head.Data == null)
                {
                    _relayDataReady.WaitOne(100);
                    continue;
                }

                long due = head.ArrivalTicks + delayTicks;
                long now = Stopwatch.GetTimestamp();
                if (now < due)
                {
                    double waitMs = (due - now) * 1000.0 / Stopwatch.Frequency;
                    _relayDataReady.WaitOne((int)Math.Clamp(waitMs, 1, 100));
                    continue;
                }

                (long ArrivalTicks, byte[] Data, int Length) item;
                lock (_relayGate)
                {
                    item = _relayQueue.Count == 0 ? default : _relayQueue.Dequeue();
                }
                if (item.Data == null) continue;

                try
                {
                    stdin.Write(item.Data, 0, item.Length);
                    stdin.Flush();
                    Interlocked.Add(ref _relayWrittenBytes, item.Length);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(item.Data);
                    Interlocked.Add(ref _relayBufferedBytes, -item.Length);
                }
            }
        }
        catch (Exception ex)
        {
            if (_running)
            {
                LastError = "延迟推流中断：" + ex.Message;
                RaiseStatusChanged();
            }
        }
    }

    /// <summary>等够延迟（期间每秒刷新一次剩余时间），Stop() 会打断。</summary>
    private void WaitForDelay()
    {
        string lastStatus = string.Empty;
        while (_running)
        {
            double elapsed = (Stopwatch.GetTimestamp() - _delayStartTicks) * 1.0 / Stopwatch.Frequency;
            double remaining = _delaySeconds - elapsed;
            if (remaining <= 0) return;

            string text = $"延迟缓冲中 · 还剩 {StreamDelay.Describe((int)Math.Ceiling(remaining))} 后开始推流 → {Redact(_relayUrl)}";
            if (text != lastStatus)
            {
                lastStatus = text;
                Status = text;
                RaiseStatusChanged();
            }

            _relayDataReady.WaitOne(200);
        }
    }

    public void Submit(VideoFrameSnapshot frame, long frameIndex)
    {
        if (!_running) return;

        long submitStart = Stopwatch.GetTimestamp();
        int length = frame.Stride * frame.Height;
        byte[] copy = ArrayPool<byte>.Shared.Rent(length);
        Buffer.BlockCopy(frame.Buffer, 0, copy, 0, length);

        byte[]? replaced;
        lock (_videoGate)
        {
            replaced = _latestVideo;
            _latestVideo = copy;
            _latestVideoLength = length;
        }

        _videoSlotReady.Set();   // 叫醒可能在空槽上等的 VideoFeeder（节省一帧预算里的 2~4 ms）

        if (replaced != null)
        {
            ArrayPool<byte>.Shared.Return(replaced);
            Interlocked.Increment(ref _videoDropped);
        }

        long submitTicks = Stopwatch.GetTimestamp() - submitStart;
        Interlocked.Add(ref _submitTicks, submitTicks);
        double submitMs = submitTicks * 1000.0 / Stopwatch.Frequency;
        if (submitMs > SubmitMaxMilliseconds) SubmitMaxMilliseconds = submitMs;
    }

    public void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition, long streamTime100Ns)
    {
        if (!_running) return;

        int samples = frames * MixChannels;
        int bytes = samples * sizeof(short);
        byte[] block = ArrayPool<byte>.Shared.Rent(bytes);

        for (int i = 0; i < samples; i++)
        {
            float value = interleavedStereo[i];
            if (value > 1f) value = 1f;
            else if (value < -1f) value = -1f;
            short pcm = (short)(value * 32767f);
            block[i * 2] = (byte)pcm;
            block[i * 2 + 1] = (byte)(pcm >> 8);
        }

        lock (_audioGate)
        {
            while (_audioQueue.Count >= MaxAudioQueueBlocks)
            {
                ArrayPool<byte>.Shared.Return(_audioQueue.Dequeue().Buffer);
                Interlocked.Increment(ref _audioDropped);
            }

            _audioQueue.Enqueue((block, bytes));
        }
    }

    public void Stop()
    {
        _running = false;

        // 优雅收尾：给 ffmpeg 的 stdin 发 'q'
        Process? process = _ffmpeg;
        _ffmpeg = null;
        bool wasRunning = process != null;
        if (process != null) StopProcess(process);

        // 延迟模式：先收 #2（转封装/平台），再收 #1（编码）；顺序反了会让 #2 读到半截码流报错。
        Process? relay = _relay;
        _relay = null;
        if (relay != null)
        {
            wasRunning = true;
            StopProcess(relay);
        }

        Process? encoder = _encoder;
        _encoder = null;
        if (encoder != null)
        {
            wasRunning = true;
            StopProcess(encoder);
        }

        _relayDataReady.Set();   // 叫醒可能还在等数据的转发线程
        try { _relayForwarder?.Join(1000); } catch { }
        try { _relayReader?.Join(1000); } catch { }
        _relayForwarder = null;
        _relayReader = null;
        _relayStarted = false;
        _delaySeconds = 0;

        lock (_relayGate)
        {
            while (_relayQueue.Count > 0) ArrayPool<byte>.Shared.Return(_relayQueue.Dequeue().Data);
        }

        Interlocked.Exchange(ref _relayBufferedBytes, 0);

        try { _videoFeeder?.Join(500); } catch { }
        try { _audioFeeder?.Join(500); } catch { }
        _videoFeeder = null;
        _audioFeeder = null;

        foreach (NamedPipeServerStream? pipe in new[] { _videoPipe, _audioPipe })
        {
            try { pipe?.Dispose(); } catch { }
        }

        _videoPipe = null;
        _audioPipe = null;

        lock (_videoGate)
        {
            if (_latestVideo != null)
            {
                ArrayPool<byte>.Shared.Return(_latestVideo);
                _latestVideo = null;
            }
        }

        lock (_audioGate)
        {
            while (_audioQueue.Count > 0) ArrayPool<byte>.Shared.Return(_audioQueue.Dequeue().Buffer);
        }

        if (wasRunning)
        {
            Status = LastError == null
                ? $"已停止 · 送出 {VideoFrames} 视频帧（丢 {VideoDropped}）/ {AudioFrames} 音频帧"
                : "已停止（有错误）：" + LastError;
            RaiseStatusChanged();
        }
    }

    /// <summary>优雅收尾一个 ffmpeg 进程：先发 'q'，等 3 秒不走就整棵杀掉。</summary>
    private static void StopProcess(Process process)
    {
        try
        {
            process.StandardInput.Write('q');
            process.StandardInput.Flush();
        }
        catch
        {
            // 已经退出了 / stdin 已被重定向走（延迟模式的 #1 stdout 也是重定向的，但 stdin 仍然可用）
        }

        try
        {
            if (!process.WaitForExit(3000)) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 忽略
        }

        try { process.Dispose(); } catch { }
    }

    /// <summary>日志/状态里不要把推流码原样打出来。</summary>
    private static string Redact(string url)
    {
        int slash = url.LastIndexOf('/');
        if (slash < 0 || slash >= url.Length - 1) return url;
        string tail = url[(slash + 1)..];
        return tail.Length <= 4 ? url[..(slash + 1)] + "****" : url[..(slash + 1)] + tail[..3] + "****";
    }

    private void RaiseStatusChanged()
    {
        try { StatusChanged?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        _videoSlotReady.Dispose();
    }
}

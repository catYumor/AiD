using System.Buffers;
using System.Diagnostics;
using EsportsDirector.Core;
using Vortice.MediaFoundation;

namespace EsportsDirector.Video;

/// <summary>
/// **本地视频文件源**（OBS 的 <c>ffmpeg_source</c>）：用 Media Foundation 的 SourceReader 逐帧解码，
/// 输出 BGRA 帧（RGB32），走和窗口 / 显示器捕捉完全相同的 <see cref="VideoSource"/> 通道 ——
/// 所以能预览、能进场景合成、能录制 / 推流。
///
/// <para><b>播放选项</b>（1.0.95，用户在「视频流」里导入视频时选）：</para>
/// <list type="bullet">
///   <item><see cref="Loop"/> = true：循环播放（到结尾回到 0 继续）；</item>
///   <item><see cref="Loop"/> = false：播完即停（到结尾保留最后一帧，状态写「播放完毕」）。</item>
/// </list>
///
/// <para><b>节拍</b>：按解码出来的采样时间戳（100ns）配平到墙上时钟，和源文件本身的帧率一致；
/// 解码 / 等待都在自己的后台线程，UI 与合成线程只读「最新帧」。</para>
///
/// <para><b>音频</b>：本版只出画面（媒体文件的声音不参与混音）—— 需求只要求画面，
/// 这一点在 docs/DEVELOPMENT.md 的变更条目里如实记录。</para>
/// </summary>
public sealed class MediaVideoSource : VideoSource
{
    /// <summary>EOF 之后保留最后一帧时的状态文案（自检与界面共用，避免两处字符串漂移）。</summary>
    public const string FinishedStatus = "播放完毕（播完即停）";

    /// <summary>打不开文件时的状态前缀（自检用它断言错误路径不崩）。</summary>
    public const string OpenFailedPrefix = "打开失败：";

    /// <summary>门控没打开（列表没勾选 / 当前没被选中）时的状态（2.1.0）。</summary>
    public const string WaitingStatus = "等待显示（勾选并选中该流后开始播放）";

    /// <summary>播过之后被门控暂停（还停在那一帧）的状态（2.1.0）。</summary>
    public const string PausedStatus = "已暂停（未显示时不播放）";

    private Thread? _thread;
    private volatile bool _shouldPlay;
    private volatile bool _running;
    private volatile string _filePath;
    private volatile bool _loop;
    private volatile bool _finished;
    private volatile bool _restartOnNextPlay;
    private int _restartCount;
    private long _decodedFrames;
    private (int Width, int Height) _native = (0, 0);

    public MediaVideoSource(string name, string filePath, bool loop = true) : base(name)
    {
        _filePath = filePath;
        _loop = loop;
        Status = "未开始播放";
    }

    public override SourceKind Kind => SourceKind.MediaVideo;

    /// <summary>视频文件的绝对路径（工程文件里存它）。</summary>
    public string FilePath => _filePath;

    /// <summary>循环播放（true）/ 播完即停（false）。</summary>
    public bool Loop => _loop;

    /// <summary>播完即停时，是否已经播到结尾（界面上可据此显示「重播」）。</summary>
    public bool IsFinished => _finished;

    /// <summary>已经解出并发布过多少帧（诊断 / 自检用）。</summary>
    public long DecodedFrames => Interlocked.Read(ref _decodedFrames);

    /// <summary>从头重播过几次（诊断 / 自检用；每次门控从关到开都会加 1）。</summary>
    public int RestartCount => Volatile.Read(ref _restartCount);

    /// <summary>播放门控是否打开（诊断 / 自检用）。</summary>
    public bool ShouldPlay => _shouldPlay;

    /// <summary>
    /// 播放门控（2.3.1 用户修正）：「流与控件控制当前选中的那一路」优先于「视频流列表勾选」——
    /// 只要被流与控件控制选中，不管视频流里是否勾选都播放；不再看 <see cref="DirectorSource.Enabled"/>。
    /// <para>false = 停播；**下次再开时一律从头重播**（用户要求：流控件离开这个视频后，下次直接从头开始）。
    /// 门控开着却没被选中时不启动，避免后台解码。</para>
    /// </summary>
    public void SetPlaybackGate(bool play)
    {
        if (_shouldPlay == play) return;
        _shouldPlay = play;
        if (!play)
        {
            // 离开播放：下次重新播放必须从头开始（不是停在上次的暂停帧）。
            _restartOnNextPlay = true;
            return;
        }

        // 2.3.1：每次重新打开门控都从头开始；已经播完的也从 0 开始。
        if (_restartOnNextPlay || _finished)
        {
            _restartOnNextPlay = false;
            Restart();
            return;
        }

        if (!_running && !IsDisposed) Start();
    }

    public override (int Width, int Height) NativeSize => _native.Width > 0 ? _native : base.NativeSize;

    /// <summary>列表行里显示 ⚙（1.0.95：换文件 / 改循环方式）。</summary>
    public override bool HasSettings => true;

    /// <summary>
    /// 改播放选项：循环 ⇄ 播完即停。不重新打开文件（下一帧开始生效）；
    /// 已经播完的源会被重新启动 —— 用户勾「循环播放」后应当接着播。
    /// </summary>
    public void SetLoop(bool loop)
    {
        if (_loop == loop) return;
        _loop = loop;
        if (loop && _finished)
        {
            _finished = false;
            if (!_running) Start();
        }
    }

    /// <summary>换一个文件（保留名字 / 工程里的位置）。会停掉当前播放并重新开始。</summary>
    public void SetFile(string filePath)
    {
        if (string.Equals(_filePath, filePath, StringComparison.OrdinalIgnoreCase)) return;
        Stop();
        _filePath = filePath;
        _native = (0, 0);
        _finished = false;
        Start();
    }

    /// <summary>从头重播（播完即停之后界面上的「重播」走这里）。</summary>
    public void Restart()
    {
        if (IsDisposed) return;
        Interlocked.Increment(ref _restartCount);
        Stop();
        _finished = false;
        Start();
    }

    public override void Start()
    {
        if (_running || IsDisposed) return;
        if (_thread is { IsAlive: true }) return;
        if (string.IsNullOrWhiteSpace(_filePath))
        {
            Status = "未选择视频文件";
            return;
        }

        _running = true;
        _finished = false;
        _thread = new Thread(DecodeLoop)
        {
            IsBackground = true,
            Name = "ED-MediaVideo",
        };
        _thread.Start();
    }

    public override void Stop()
    {
        _running = false;
        var thread = _thread;
        if (thread != null && !thread.Join(TimeSpan.FromSeconds(3)))
        {
            // 解码线程卡在 MF 调用里：不能在这里释放 reader（它还在用），退出时自己收。
            Status = "已停止（解码线程仍在退出）";
            return;
        }

        _thread = null;
        if (!_finished) Status = "已停止";
    }

    private void DecodeLoop()
    {
        EnsureMediaFoundation();
        IMFSourceReader? reader = null;
        try
        {
            reader = OpenReader();
            if (reader == null) return;

            var clock = Stopwatch.StartNew();
            long epochTicks = clock.ElapsedTicks;
            bool epochStarted = false;

            while (_running && !IsDisposed)
            {
                // 门控关着：停在这里但保留 reader / 最后一帧；恢复时重新对齐节拍。
                if (!_shouldPlay)
                {
                    string pauseStatus = DecodedFrames > 0 ? PausedStatus : WaitingStatus;
                    if (Status != pauseStatus) Status = pauseStatus;
                    Thread.Sleep(30);
                    epochStarted = false;
                    continue;
                }

                SourceReaderFlag flags;
                long timestamp;
                int actualStream;
                IMFSample? sample;
                sample = reader.ReadSample(
                    SourceReaderIndex.FirstVideoStream,
                    SourceReaderControlFlag.None,
                    out actualStream,
                    out flags,
                    out timestamp);

                if ((flags & SourceReaderFlag.EndOfStream) != 0)
                {
                    sample?.Dispose();
                    if (_loop)
                    {
                        SeekToStart(reader);
                        epochStarted = false;
                        continue;
                    }

                    _finished = true;
                    Status = FinishedStatus;

                    // 2.1.2：播完即停之后**线程留着等命令**，不再直接 break。
                    // 修的是一个偶发问题：测试里 WaitFor(IsFinished) 返回时线程可能还没退出，
                    // 此时 SetLoop(true) 会走到 SetLoop 里的 `if (!_running) Start()` ——
                    // `_running` 还是 true → Start() 被挡住 → 线程接着退出 → 改成循环后永远不再播。
                    // 现在用 `_loop` 逐帧轮询：期间用户点「循环播放」就原地续上，Stop() 也能立刻退出。
                    while (_running && !_loop && !IsDisposed) Thread.Sleep(20);

                    if (!_running || IsDisposed) break;

                    _finished = false;
                    SeekToStart(reader);
                    epochStarted = false;
                    continue;
                }

                if (sample == null)
                {
                    // 不是错误：没有新画面（比如音频流在走）。稍等再读，避免空转吃满 CPU。
                    if (!_running) break;
                    Thread.Sleep(2);
                    continue;
                }

                try
                {
                    // 按采样时间戳配平到墙上时钟（epoch = 本次播放 / 循环段的起点）。
                    if (!epochStarted)
                    {
                        epochStarted = true;
                        epochTicks = clock.ElapsedTicks;
                    }

                    if (timestamp > 0)
                    {
                        double dueSec = timestamp / 10_000_000.0;
                        double elapsedSec = (clock.ElapsedTicks - epochTicks) / (double)Stopwatch.Frequency;
                        double waitSec = dueSec - elapsedSec;
                        if (waitSec > 0.002 && _running)
                        {
                            int waitMs = (int)Math.Min(waitSec * 1000, 50);
                            if (waitMs > 0) Thread.Sleep(waitMs);
                        }
                    }

                    if (!PublishSample(sample)) break;
                }
                finally
                {
                    sample.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            Status = OpenFailedPrefix + ex.Message;
            Trace.WriteLine("[MediaVideo] " + _filePath + ": " + ex);
        }
        finally
        {
            try { reader?.Dispose(); } catch { }
            _running = false;
        }
    }

    /// <summary>打开 SourceReader 并把输出格式固定成 RGB32（= BGRA，自上而下）。</summary>
    private IMFSourceReader? OpenReader()
    {
        using IMFAttributes attributes = MediaFactory.MFCreateAttributes(2);
        attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);

        IMFSourceReader reader = MediaFactory.MFCreateSourceReaderFromURL(_filePath, attributes);

        // 只要第一条视频流：先全关，再单独开视频流（音频流不读）。
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

        (int width, int height) = QueryNativeSize(reader);
        if (width <= 0 || height <= 0)
        {
            reader.Dispose();
            Status = OpenFailedPrefix + "这个文件里没有视频画面";
            return null;
        }

        using IMFMediaType outputType = MediaFactory.MFCreateMediaType();
        outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
        MediaFactory.MFSetAttributeSize(outputType, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
        MediaFactory.MFSetAttributeRatio(outputType, MediaTypeAttributeKeys.FrameRate, 30, 1);
        outputType.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(width * 4));
        reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputType);

        _native = (width, height);
        Status = DescribeStatus("播放中");
        return reader;
    }

    private static (int Width, int Height) QueryNativeSize(IMFSourceReader reader)
    {
        try
        {
            using IMFMediaType native = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0);
            MediaFactory.MFGetAttributeSize(native, MediaTypeAttributeKeys.FrameSize, out uint width, out uint height);
            return ((int)width, (int)height);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>把一个解码出来的采样拷成 BGRA 帧并发布。返回 false = 应当结束播放。</summary>
    private bool PublishSample(IMFSample sample)
    {
        IMFMediaBuffer buffer = sample.ConvertToContiguousBuffer();
        try
        {
            buffer.Lock(out IntPtr pointer, out int maxLength, out int currentLength);
            try
            {
                int width = _native.Width;
                int height = _native.Height;
                if (width <= 0 || height <= 0 || currentLength <= 0) return true;

                int stride = width * 4;
                int bytes = stride * height;
                byte[] data = ArrayPool<byte>.Shared.Rent(bytes);
                if (currentLength >= bytes)
                {
                    System.Runtime.InteropServices.Marshal.Copy(pointer, data, 0, bytes);
                }
                else
                {
                    // 缓冲长度不足（部分解码器只给可见区域）：整帧刷黑再逐行拷。
                    Array.Clear(data, 0, bytes);
                    int rows = Math.Min(height, currentLength / stride);
                    if (rows > 0) System.Runtime.InteropServices.Marshal.Copy(pointer, data, 0, rows * stride);
                }

                // MF 的 RGB32 是 BGRX：alpha 通道是 0（有的解码器写 255），统一补成不透明，
                // 否则合成画布上会变成透明（预览是黑底、录制出来发灰）。
                for (int i = 3; i < bytes; i += 4) data[i] = 0xFF;

                long index = Interlocked.Increment(ref _decodedFrames);
                PublishFrame(new VideoFrame(data, width, height, stride, index));
                return true;
            }
            finally
            {
                buffer.Unlock();
            }
        }
        catch (Exception ex)
        {
            Status = "解码失败：" + ex.Message;
            Trace.WriteLine("[MediaVideo] publish: " + ex);
            return false;
        }
        finally
        {
            buffer.Dispose();
        }
    }

    private static void SeekToStart(IMFSourceReader reader)
    {
        try
        {
            reader.SetCurrentPosition(0);
        }
        catch (Exception ex)
        {
            Trace.WriteLine("[MediaVideo] seek(0) 失败：" + ex.Message);
        }
    }

    private static bool _mediaFoundationStarted;

    private static void EnsureMediaFoundation()
    {
        if (_mediaFoundationStarted) return;
        MediaFactory.MFStartup(false);
        _mediaFoundationStarted = true;
    }

    protected override void DisposeCore()
    {
        Stop();
        base.DisposeCore();
    }
}

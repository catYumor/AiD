using System.IO;
using System.Runtime.InteropServices;
using EsportsDirector.Core;
using Vortice.MediaFoundation;

namespace EsportsDirector.Output;

/// <summary>
/// MP4 录制输出端：把合成帧与混音成品编码（H.264 + AAC）并封装成 MP4 文件。
///
/// 为什么用 Media Foundation 而不是 ffmpeg 子进程：
///   * **保持"零外部依赖"** —— MF 是系统组件（Win10 自带 H.264 编码器 `mfh264enc.dll`），
///     单文件发布的可迁移性不受影响（见 DEVELOPMENT.md §6 与 output-and-streaming-plan.md §5.1）；
///   * SinkWriter 接受的就是 **100 ns 时间戳**，与 <see cref="StreamClock"/> 同量纲，不需要换单位。
///
/// 输入约定：
///   * 视频：BGRA（= MF 的 RGB32），**自上而下**（用负 stride 告诉 MF）；
///   * 音频：48 kHz / 2ch / float32 → 这里转成 16bit PCM（MF 的 AAC 编码器只吃 PCM）。
///
/// 线程约定：音频从引擎拉取线程来、视频从合成线程来，而 MF 对象不是线程安全的，
/// 所以所有写入都用一把锁串行化。契约要求 sink 不阻塞 —— 这里的耗时就是编码本身的耗时
/// （实测 1080p BGRA → H.264 的拷贝+编码是每帧几毫秒），必要时由合成线程的背压跳帧兜底。
/// </summary>
public sealed class Mp4RecorderSink : IAudioSink, IVideoSink, IDisposable
{
    private const int MixSampleRate = 48000;
    private const int MixChannels = 2;
    private const long TicksPerSecond = 10_000_000L;
    private static bool _mfStarted;

    private readonly object _gate = new();
    private IMFSinkWriter? _writer;
    private int _videoStream = -1;
    private int _audioStream = -1;
    private int _fps = OutputRate.DefaultRecordFps;
    private int _sourceFps = OutputRate.DefaultRecordFps;
    private int _decimateStep = 1;
    private int _width;
    private int _height;
    private int _videoBitrateBitsPerSecond;
    private long _baseTime100Ns = -1;
    private long _videoFrames;
    private long _receivedFrames;
    private long _audioFrames;
    private BgraFrameScaler? _scaler;
    private byte[]? _scaledBuffer;
    private int _scalerSourceWidth;
    private int _scalerSourceHeight;
    private byte[] _audioScratch = new byte[480 * MixChannels * sizeof(short)];

    public event Action? StatusChanged;

    public string Name => "MP4 录制";

    public bool IsActive
    {
        get
        {
            lock (_gate) return _writer != null;
        }
    }

    public string OutputPath { get; private set; } = string.Empty;

    public long VideoFrames => Interlocked.Read(ref _videoFrames);

    public long AudioFrames => Interlocked.Read(ref _audioFrames);

    public string? LastError { get; private set; }

    /// <summary>本次录制实际用的**录制帧率**（30 / 60），来自 <see cref="DirectorProject.RecordFps"/>。</summary>
    public int FrameRate
    {
        get
        {
            lock (_gate) return _fps;
        }
    }

    /// <summary>合成层（<see cref="OutputHub"/>）交给本录制端的输入帧率（= max(录制, 推流)）。</summary>
    public int SourceFrameRate
    {
        get
        {
            lock (_gate) return _sourceFps;
        }
    }

    /// <summary>
    /// 抽帧步长：合成 <c>60</c> / 录制 <c>30</c> → <c>2</c>（每 2 帧取 1）。
    /// 音频**不经过这里**：它照常按 48 kHz 与自己的时间戳写入，所以抽帧不会让声音变速 / 漂移。
    /// </summary>
    public int DecimateStep
    {
        get
        {
            lock (_gate) return _decimateStep;
        }
    }

    /// <summary>本次录制的输出宽度（录制分辨率，可能与合成画布不同）。</summary>
    public int Width
    {
        get
        {
            lock (_gate) return _width;
        }
    }

    /// <summary>本次录制的输出高度。</summary>
    public int Height
    {
        get
        {
            lock (_gate) return _height;
        }
    }

    /// <summary>交给本录制端的合成帧总数（含被抽掉的）。</summary>
    public long FramesReceived => Interlocked.Read(ref _receivedFrames);

    /// <summary>
    /// 本次录制实际用的视频码率（bit/s）。缺省时由帧率推导
    /// （<see cref="OutputRate.VideoBitrateBitsPerSecond"/>）—— 自检会断言它随帧率放大。
    /// </summary>
    public int VideoBitrateBitsPerSecond
    {
        get
        {
            lock (_gate) return _videoBitrateBitsPerSecond;
        }
    }

    public string Status { get; private set; } = "未开始";

    /// <summary>
    /// 开始录制。返回是否成功；失败原因在 <see cref="LastError"/> 与 <see cref="Status"/>。
    ///
    /// <paramref name="width"/> / <paramref name="height"/> 是**录制分辨率**（工程里的录制设置，
    /// 1920×1080 或 1280×720），不一定等于合成画布；与画布不同时
    /// <see cref="Submit(VideoFrameSnapshot, long)"/> 会用 <see cref="BgraFrameScaler"/> 缩放。
    ///
    /// <paramref name="fps"/> 必须是合法录制帧率（<c>30</c> / <c>60</c>，见 <see cref="OutputRate"/>）——
    /// 它同时决定 MF 的 <c>FrameRate</c> 属性、每帧 <c>SampleDuration</c>（<c>1/fps</c>）与**抽帧步长**。
    /// **传给它的值请直接用 <see cref="DirectorProject.RecordFps"/>**，不要在这里再写一个 30；
    /// 不合法的值会当场启动失败，而不是悄悄按另一个帧率录。
    ///
    /// <paramref name="sourceFps"/> 是合成层（<see cref="OutputHub"/>）的实际出帧率（= max(录制, 推流)）。
    /// 合成 60 / 录制 30 时步长 2（每 2 帧取 1）；不传（0）时按 <paramref name="fps"/> 处理，等于不抽帧。
    /// 抽帧只丢视频帧，**音频块与它的时间戳原样写入**，所以不会变速 / 漂移。
    ///
    /// <paramref name="videoBitrate"/> 的缺省值由**录制帧率**推导（<see cref="OutputRate.VideoBitrateBitsPerSecond"/>，
    /// 6000 kbps @30 / 12000 kbps @60），单位是 bit/s（MF 要的单位）；推流用自己那一份推导。
    /// </summary>
    public bool Start(string path, int width, int height, int fps, int? videoBitrate = null, int audioBitrate = 160_000, int sourceFps = 0)
    {
        Stop();

        if (!OutputRate.IsLegal(fps))
        {
            LastError = $"输出帧率只支持 {string.Join(" / ", OutputRate.LegalFpsValues)}，收到的是 {fps}";
            Status = "录制启动失败：" + LastError;
            RaiseStatusChanged();
            return false;
        }

        int bitrate = videoBitrate ?? OutputRate.VideoBitrateBitsPerSecond(fps);

        // 合成帧率决定抽帧步长：60 / 30 = 2。合成层按 max(录制, 推流) 出帧，
        // 所以正常路径下 sourceFps ≥ fps；万一调用方传错（source < fps），按不抽帧处理，
        // 绝不让"录制 60 却按 30 的步长丢一半帧"这种更坏的情况发生。
        int source = sourceFps <= 0 ? fps : OutputRate.Normalize(sourceFps);
        if (source < fps) source = fps;
        int decimateStep = Math.Max(1, source / fps);

        try
        {
            EnsureMediaFoundation();

            IMFSinkWriter writer = MediaFactory.MFCreateSinkWriterFromURL(path, null, null);

            // ---- 视频：输出 H.264，输入 RGB32（= BGRA）----
            using (IMFMediaType videoOut = CreateVideoType(VideoFormatGuids.H264, width, height, fps, bitrate, true))
            {
                _videoStream = writer.AddStream(videoOut);
            }

            using (IMFMediaType videoIn = CreateVideoType(VideoFormatGuids.Rgb32, width, height, fps, 0, false))
            {
                // 负 stride = 自上而下（我们的合成画布就是自上而下的 BGRA）
                // 正 stride = 自上而下（本机 MF 实测：负 stride 会把画面上下颠倒；见自检 record 的像素断言）。
                videoIn.Set(MediaTypeAttributeKeys.DefaultStride, unchecked((uint)(width * 4)));
                writer.SetInputMediaType(_videoStream, videoIn, null);
            }

            // ---- 音频：输出 AAC，输入 16bit PCM ----
            using (IMFMediaType audioOut = MediaFactory.MFCreateMediaType())
            {
                audioOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                audioOut.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
                audioOut.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)MixSampleRate);
                audioOut.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)MixChannels);
                audioOut.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
                audioOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(audioBitrate / 8));
                audioOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)audioBitrate);
                _audioStream = writer.AddStream(audioOut);
            }

            using (IMFMediaType audioIn = MediaFactory.MFCreateMediaType())
            {
                audioIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                audioIn.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
                audioIn.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)MixSampleRate);
                audioIn.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)MixChannels);
                audioIn.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u);
                audioIn.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)(MixChannels * sizeof(short)));
                audioIn.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)(MixSampleRate * MixChannels * sizeof(short)));
                writer.SetInputMediaType(_audioStream, audioIn, null);
            }

            writer.BeginWriting();

            lock (_gate)
            {
                _writer = writer;
                _fps = fps;   // 已经校验过是合法帧率（30 / 60），这里不再夹
                _sourceFps = source;
                _decimateStep = decimateStep;
                _width = width;
                _height = height;
                _scaler = null;            // 源尺寸要到第一帧才知道；Submit 里按需建
                _scaledBuffer = null;
                _scalerSourceWidth = 0;
                _scalerSourceHeight = 0;
                _videoBitrateBitsPerSecond = bitrate;
                _baseTime100Ns = -1;
                OutputPath = path;
                Interlocked.Exchange(ref _videoFrames, 0);
                Interlocked.Exchange(ref _receivedFrames, 0);
                Interlocked.Exchange(ref _audioFrames, 0);
            }

            LastError = null;
            Status = $"录制中 · {width}x{height}@{fps} · 合成 {source} fps 抽帧 1/{decimateStep} · " +
                     $"视频 {bitrate / 1000} kbps · 音频 {audioBitrate / 1000} kbps";
            RaiseStatusChanged();
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status = "录制启动失败：" + ex.Message;
            lock (_gate)
            {
                _writer = null;
                _videoStream = _audioStream = -1;
            }

            RaiseStatusChanged();
            return false;
        }
    }

    public void Submit(VideoFrameSnapshot frame, long frameIndex)
    {
        lock (_gate)
        {
            if (_writer == null || _videoStream < 0) return;

            // ① 按**录制帧率**抽帧：合成 60 / 录制 30 → 每 2 帧取 1（取每组的第一帧）。
            //    时间戳仍然沿用合成帧的真实 presentation time，所以抽帧后每秒 30 帧、时间轴不变。
            long received = Interlocked.Increment(ref _receivedFrames);
            if (_decimateStep > 1 && (received - 1) % _decimateStep != 0) return;

            // ② 按**录制分辨率**缩放（录制设置与合成画布不同时）。缩放只影响这一帧的像素，
            //    不影响时间戳；音频走另一条 Submit，完全不受这里影响。
            byte[] buffer = frame.Buffer;
            int stride = frame.Stride;
            if (frame.Width != _width || frame.Height != _height)
            {
                EnsureScaler(frame.Width, frame.Height);
                _scaler!.Scale(frame.Buffer, frame.Stride, _scaledBuffer!);
                buffer = _scaledBuffer!;
                stride = _width * 4;
            }

            long time = Normalize(frame.PresentationTime100Ns);
            WriteSample(_videoStream, buffer, stride * _height, time, TicksPerSecond / _fps);
            Interlocked.Increment(ref _videoFrames);
        }
    }

    /// <summary>按源帧尺寸建（或复用）缩放器与目标缓冲。只在锁内调用。</summary>
    private void EnsureScaler(int sourceWidth, int sourceHeight)
    {
        if (_scaler != null && _scalerSourceWidth == sourceWidth && _scalerSourceHeight == sourceHeight) return;

        _scaler = new BgraFrameScaler(sourceWidth, sourceHeight, _width, _height);
        _scaledBuffer = new byte[_width * _height * 4];
        _scalerSourceWidth = sourceWidth;
        _scalerSourceHeight = sourceHeight;
    }

    public void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition, long streamTime100Ns)
    {
        lock (_gate)
        {
            if (_writer == null || _audioStream < 0) return;

            int samples = frames * MixChannels;
            int bytes = samples * sizeof(short);
            if (_audioScratch.Length < bytes) _audioScratch = new byte[bytes];

            for (int i = 0; i < samples; i++)
            {
                float value = interleavedStereo[i];
                if (value > 1f) value = 1f;
                else if (value < -1f) value = -1f;

                short pcm = (short)(value * 32767f);
                _audioScratch[i * 2] = (byte)pcm;
                _audioScratch[i * 2 + 1] = (byte)(pcm >> 8);
            }

            long time = Normalize(streamTime100Ns);
            WriteSample(_audioStream, _audioScratch, bytes, time, frames * TicksPerSecond / MixSampleRate);
            Interlocked.Add(ref _audioFrames, frames);
        }
    }

    public void Stop()
    {
        IMFSinkWriter? writer;
        lock (_gate)
        {
            writer = _writer;
            _writer = null;
            _videoStream = _audioStream = -1;
        }

        if (writer == null) return;

        try
        {
            writer.Finalize();   // 写 moov 等索引，必须调用，否则文件不完整
        }
        catch (Exception ex)
        {
            LastError = "收尾失败（文件可能不完整）：" + ex.Message;
        }
        finally
        {
            try { writer.Dispose(); } catch { }
        }

        Status = LastError == null
            ? $"已停止 · {Width}x{Height}@{FrameRate} · 视频 {VideoFrames} 帧" +
              $"（合成 {FramesReceived} 帧，抽帧 1/{DecimateStep}）/ 音频 {AudioFrames} 帧 → {Path.GetFileName(OutputPath)}"
            : "已停止（有错误）：" + LastError;
        RaiseStatusChanged();
    }

    /// <summary>把时间戳平移到 0 起（录制可以从会话中途开始，MF 要求从 0 附近开始）。</summary>
    private long Normalize(long time100Ns)
    {
        if (_baseTime100Ns < 0) _baseTime100Ns = time100Ns;
        long relative = time100Ns - _baseTime100Ns;
        return relative < 0 ? 0 : relative;
    }

    private void WriteSample(int streamIndex, byte[] data, int length, long time100Ns, long duration100Ns)
    {
        IMFSinkWriter? writer = _writer;
        if (writer == null) return;

        using IMFMediaBuffer buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out IntPtr pointer, out _, out _);
        Marshal.Copy(data, 0, pointer, length);
        buffer.Unlock();
        buffer.CurrentLength = length;

        using IMFSample sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time100Ns;
        sample.SampleDuration = duration100Ns;
        writer.WriteSample(streamIndex, sample);
    }

    private static IMFMediaType CreateVideoType(Guid subtype, int width, int height, int fps, int bitrate, bool compressed)
    {
        IMFMediaType type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, (uint)VideoInterlaceMode.Progressive);
        MediaFactory.MFSetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
        MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
        MediaFactory.MFSetAttributeRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
        if (compressed) type.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
        return type;
    }

    private static void EnsureMediaFoundation()
    {
        if (_mfStarted) return;
        MediaFactory.MFStartup(false);
        _mfStarted = true;
    }

    private void RaiseStatusChanged()
    {
        try { StatusChanged?.Invoke(); } catch { }
    }

    public void Dispose() => Stop();
}

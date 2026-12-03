using System.Diagnostics;
using System.Runtime.InteropServices;
using EsportsDirector.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EsportsDirector.Audio;

/// <summary>
/// 音频引擎。对应 OBS 里的 "audio output"：一个固定速率的拉取线程按真实时间从混音器取数据，
/// 然后把每一块**扇出**给所有注册的音频输出端（<see cref="IAudioSink"/>）。
///
/// 关键结构（0.2.3 起）：
///   * 拉取线程是源环形缓冲的**唯一消费者**，也是**音频输出的唯一扇出点**；
///   * 监听（<see cref="MonitorOutput"/>）只是其中一个 sink，默认就注册着；
///   * 想加推流/录制，就往这里 <see cref="AddAudioSink"/> 注册，**不要**去读源的环形缓冲（见 DEVELOPMENT.md §6.2）；
///   * 没有开监听时拉取线程照样在跑，所以电平表/源状态不会"冻住"（等于 OBS 的 dummy device）。
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private const int BlockFrames = 480;      // 10 ms
    private const int SampleRate = AudioSourceBase.MixSampleRate;
    private const int Channels = AudioSourceBase.MixChannels;

    private readonly float[] _block = new float[BlockFrames * Channels];
    private readonly object _sinkLock = new();
    private readonly List<IAudioSink> _sinkList = new();
    private IAudioSink[] _sinks = Array.Empty<IAudioSink>();
    private Thread? _pullThread;
    private volatile bool _running;
    private long _pulledFrames;

    public AudioEngine()
    {
        Mixer = new AudioMixer();
        Monitor = new MonitorOutput();
        AddAudioSink(Monitor);   // 监听是默认的（也是目前唯一现成的）音频输出端
    }

    /// <summary>媒体时钟：音频块与合成帧共用这一条时间轴（见 DEVELOPMENT.md §7.9）。</summary>
    public StreamClock Clock { get; } = new();

    public AudioMixer Mixer { get; }

    public MonitorOutput Monitor { get; }

    /// <summary>自引擎启动以来已扇出的帧数（也是音频时间轴的帧序号来源）。</summary>
    public long PulledFrames => Interlocked.Read(ref _pulledFrames);

    /// <summary>最后一块音频的时间戳（100ns）；合成线程用它算 A/V 偏移。</summary>
    public long LastAudioStreamTime100Ns => Interlocked.Read(ref _lastAudioStreamTime);

    private long _lastAudioStreamTime;

    public IReadOnlyList<IAudioSink> AudioSinks => _sinks;

    public void AddAudioSink(IAudioSink sink)
    {
        lock (_sinkLock)
        {
            if (_sinkList.Contains(sink)) return;
            _sinkList.Add(sink);
            _sinks = _sinkList.ToArray();
        }
    }

    public void RemoveAudioSink(IAudioSink sink)
    {
        lock (_sinkLock)
        {
            if (_sinkList.Remove(sink)) _sinks = _sinkList.ToArray();
        }
    }

    public void Start()
    {
        if (_running) return;
        Clock.Reset();
        _running = true;
        _pullThread = new Thread(PullLoop)
        {
            IsBackground = true,
            Name = "ED-AudioPull",
            Priority = ThreadPriority.AboveNormal,
        };
        _pullThread.Start();
    }

    public void Stop()
    {
        _running = false;
        _pullThread?.Join(500);
        _pullThread = null;
    }

    private void PullLoop()
    {
        var clock = Stopwatch.StartNew();

        while (_running)
        {
            long targetFrames = (long)(clock.Elapsed.TotalSeconds * SampleRate);
            long pulled = Interlocked.Read(ref _pulledFrames);
            if (pulled + BlockFrames > targetFrames)
            {
                Thread.Sleep(1);
                continue;
            }

            // 混音成品：48k/2ch/float32（已含主增益）
            Mixer.ReadSamples(_block, _block.Length);

            var sinks = _sinks;
            long streamTime = StreamClock.FramesTo100Ns(pulled, SampleRate);
            Interlocked.Exchange(ref _lastAudioStreamTime, streamTime);
            for (int i = 0; i < sinks.Length; i++)
            {
                try
                {
                    sinks[i].Submit(_block.AsSpan(0, _block.Length), BlockFrames, pulled, streamTime);
                }
                catch
                {
                    // 单个 sink 出错不能拖垮音频时序
                }
            }

            Interlocked.Add(ref _pulledFrames, BlockFrames);
        }
    }

    /// <summary>把监听输出挂到指定设备上（null = 默认设备）。</summary>
    public void StartMonitoring(string? deviceId) => Monitor.Start(deviceId);

    public void StopMonitoring() => Monitor.Stop();

    public void Dispose()
    {
        Stop();
        Monitor.Dispose();
    }
}

/// <summary>
/// 监听输出（WASAPI 渲染）。它现在是一个普通的 <see cref="IAudioSink"/>：
/// 引擎把混音成品推进来，这里先落到自己的环形缓冲，再由末端链路
/// （重采样 → 声道映射 → WasapiOut）适配到设备混音格式播放。
/// 用环形缓冲是为了让"引擎的固定节拍"和"设备自己的时钟"解耦；溢出就丢旧数据，保证延迟不涨。
/// </summary>
public sealed class MonitorOutput : IAudioSink, IDisposable
{
    private const int SampleRate = AudioSourceBase.MixSampleRate;
    private const int Channels = AudioSourceBase.MixChannels;

    private BufferedWaveProvider? _ring;
    private WasapiOut? _output;
    private MMDevice? _device;
    private byte[] _submitScratch = new byte[BlockFrames * Channels * sizeof(float)];
    private string _status = "未启动";
    private string? _lastError;
    private long _receivedFrames;

    // 自检专用：不打开任何音频端点，但仍然按设备节拍把监听链路拉空。
    // 需求（2026-10-21）：--selftest 默认静音，--selftest all 强制静音 —— 监听测试也必须能在
    // 没有扬声器输出、也绝不会发声的前提下验证"混音结果确实进了监听 sink"。
    private volatile bool _silentSelfTest;
    private Thread? _silentThread;

    private const int BlockFrames = 480;

    public event Action? StatusChanged;

    public string Name => "监听输出";

    public bool IsActive => IsRunning;

    /// <summary>从引擎收到过多少帧（不管有没有真的送去播放）。用于验证扇出。</summary>
    public long ReceivedFrames => Interlocked.Read(ref _receivedFrames);

    /// <summary>最后一块音频的媒体时间戳（100ns）。</summary>
    public long LastStreamTime100Ns { get; private set; }

    public string Status
    {
        get => _status;
        private set { _status = value; StatusChanged?.Invoke(); }
    }

    public string? LastError => _lastError;

    public string? DeviceId { get; private set; }

    public bool IsRunning => _output != null || _silentSelfTest;

    /// <summary>自检用：当前是否走"内部空 sink"（没有打开任何输出设备）。</summary>
    public bool IsSilentSelfTest => _silentSelfTest;

    public AudioMixer? Mixer { get; private set; }

    public void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition, long streamTime100Ns)
    {
        // 先计数：这是"引擎推给监听多少帧"，与有没有真的在播放无关（扇出验证要用）
        Interlocked.Add(ref _receivedFrames, frames);
        LastStreamTime100Ns = streamTime100Ns;

        var ring = _ring;
        if (ring == null) return;   // 没开监听：直接丢，不做任何分配

        int bytes = frames * Channels * sizeof(float);
        if (bytes > _submitScratch.Length) _submitScratch = new byte[bytes];   // 正常不会发生（引擎固定 480 帧）

        MemoryMarshal.AsBytes(interleavedStereo.Slice(0, frames * Channels)).CopyTo(_submitScratch);
        try
        {
            ring.AddSamples(_submitScratch, 0, bytes);
        }
        catch
        {
            // 关闭瞬间的竞态，忽略
        }
    }

    /// <summary>
    /// **自检专用监听**：走与 <see cref="Start"/> 相同的环形缓冲，但末端不是 WASAPI 设备，
    /// 而是一个按 48k/2ch 节拍把数据读走并丢弃的后台线程。
    /// 这样"引擎 → 监听 sink → 监听链路"的扇出仍然被真实执行，却不会有任何端点被驱动。
    /// </summary>
    public void StartSilentForTest()
    {
        Stop();
        _ring = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels))
        {
            BufferDuration = TimeSpan.FromMilliseconds(400),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };

        var ring = _ring;
        _silentSelfTest = true;
        DeviceId = null;
        _lastError = null;
        Status = $"监听中（静音自检 · 内部空 sink） · {SampleRate} Hz/{Channels} ch";

        var thread = new Thread(() =>
        {
            var scratch = new byte[BlockFrames * Channels * sizeof(float)];
            var clock = Stopwatch.StartNew();
            long pulled = 0;
            while (_silentSelfTest)
            {
                long target = (long)(clock.Elapsed.TotalSeconds * SampleRate);
                if (pulled + BlockFrames > target)
                {
                    Thread.Sleep(2);
                    continue;
                }

                try
                {
                    while (ring.BufferedBytes >= scratch.Length) ring.Read(scratch, 0, scratch.Length);
                }
                catch
                {
                    // 停止瞬间的竞态，忽略
                }

                pulled += BlockFrames;
            }
        })
        {
            IsBackground = true,
            Name = "ED-MonitorSilentSelfTest",
        };

        _silentThread = thread;
        thread.Start();
    }

    public void Start(string? deviceId)
    {
        Stop();
        try
        {
            var device = AudioDevices.Open(DataFlow.Render, deviceId)
                         ?? throw new InvalidOperationException("没有可用的音频输出设备");
            _device = device;
            DeviceId = device.ID;

            var mixFormat = device.AudioClient.MixFormat;
            _ring = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels))
            {
                BufferDuration = TimeSpan.FromMilliseconds(400),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };

            ISampleProvider chain = _ring.ToSampleProvider();

            if (chain.WaveFormat.SampleRate != mixFormat.SampleRate)
                chain = new WdlResamplingSampleProvider(chain, mixFormat.SampleRate);

            if (chain.WaveFormat.Channels != mixFormat.Channels)
            {
                var mode = mixFormat.Channels == 1 ? ChannelMapMode.ToMono : ChannelMapMode.ToOutputChannels;
                chain = new ChannelMapSampleProvider(chain, mode, mixFormat.Channels);
            }

            IWaveProvider provider = BuildDeviceProvider(chain, mixFormat);

            var output = new WasapiOut(device, AudioClientShareMode.Shared, false, 60);
            output.Init(provider);
            output.Play();

            _output = output;
            _lastError = null;
            Status = $"监听中 · {device.FriendlyName} · {mixFormat.SampleRate} Hz/{mixFormat.Channels} ch";
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            Status = "监听失败：" + ex.Message;
            Stop();
        }
    }

    public void Stop()
    {
        _silentSelfTest = false;
        var silentThread = _silentThread;
        _silentThread = null;
        if (silentThread != null)
        {
            try { silentThread.Join(500); } catch { }
        }

        var output = _output;
        _output = null;
        if (output != null)
        {
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
        }

        _ring = null;
        _device?.Dispose();
        _device = null;

        if (_lastError == null) Status = "监听已停止";
    }

    /// <summary>WAVE_FORMAT_EXTENSIBLE 的 IEEE float 子格式 GUID（与普通 IEEE float 字节布局一致）。</summary>
    private static readonly Guid SubFormatIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    /// <summary>
    /// 把混音链路（48k 立体声 float）适配成设备混音格式。
    /// 设备常见两种：普通 IEEE float，以及 WAVE_FORMAT_EXTENSIBLE（同一份 float 数据换个标签）。
    /// 两者都按 float 走，避免不必要的 16bit 量化；其余情况退到 16/24bit PCM。
    /// </summary>
    private static IWaveProvider BuildDeviceProvider(ISampleProvider chain, WaveFormat mixFormat)
    {
        switch (mixFormat.Encoding)
        {
            case WaveFormatEncoding.IeeeFloat:
                return new SampleToWaveProvider(chain);

            case WaveFormatEncoding.Extensible:
            {
                Guid subFormat = (mixFormat as WaveFormatExtensible)?.SubFormat ?? Guid.Empty;
                if (subFormat == SubFormatIeeeFloat || mixFormat.BitsPerSample == 32)
                    return new RetaggedWaveProvider(new SampleToWaveProvider(chain), mixFormat);
                if (mixFormat.BitsPerSample == 16)
                    return new RetaggedWaveProvider(new SampleToWaveProvider16(chain), mixFormat);
                if (mixFormat.BitsPerSample == 24)
                    return new RetaggedWaveProvider(new SampleToWaveProvider24(chain), mixFormat);
                throw new NotSupportedException($"监听设备混音格式不支持：{mixFormat}");
            }

            case WaveFormatEncoding.Pcm when mixFormat.BitsPerSample == 16:
                return new SampleToWaveProvider16(chain);

            case WaveFormatEncoding.Pcm when mixFormat.BitsPerSample == 24:
                return new SampleToWaveProvider24(chain);

            default:
                throw new NotSupportedException($"监听设备混音格式不支持：{mixFormat}");
        }
    }

    public void Dispose() => Stop();
}

using System.Runtime.InteropServices;
using NAudio.Wave;

namespace EsportsDirector.Audio;

/// <summary>采集对象需要在 StartRecording 之前先"准备"（激活设备、确定格式）。</summary>
public interface IPreparableCapture
{
    /// <summary>同步完成设备激活并确定 <see cref="IWaveIn.WaveFormat"/>；失败时抛异常。</summary>
    void Prepare();
}

/// <summary>
/// 按窗口/进程抓音频（进程回环）。对应 OBS 的 wasapi_process_output_capture。
///
/// 实现要点：
///   * 设备路径是虚拟设备 <c>VAD\Process_Loopback</c>，只能通过 ActivateAudioInterfaceAsync 激活，
///     激活参数用 PROPVARIANT(VT_BLOB) 包 AUDIOCLIENT_ACTIVATION_PARAMS；
///   * 激活回调必须在一个 MTA 线程上等待，否则在 WPF 的 STA UI 线程上等待会死锁 ——
///     所以整个"激活 → 采集"都跑在同一个专用 MTA 线程上；
///   * 用 EVENTCALLBACK + SetEventHandle 驱动，不轮询；
///   * 目标进程没有声音时 WASAPI 会给出 AUDCLNT_BUFFERFLAGS_SILENT 的空包，
///     这里照样往上送零样本，保证时间轴连续（否则混音时这一路会被当成"卡住"）。
/// </summary>
public sealed class ProcessLoopbackCapture : IWaveIn, IPreparableCapture
{
    private readonly uint _processId;
    private readonly WasapiInterop.ProcessLoopbackMode _mode;
    private readonly uint _bufferMilliseconds;

    private Thread? _thread;
    private readonly ManualResetEventSlim _prepared = new(false);
    private readonly ManualResetEventSlim _startSignal = new(false);
    private volatile bool _running;
    private volatile bool _startRequested;
    private volatile bool _disposed;
    private Exception? _prepareException;

    private IntPtr _bufferEvent = IntPtr.Zero;
    private WasapiInterop.IAudioClient? _audioClient;
    private WasapiInterop.IAudioCaptureClient? _captureClient;
    private WasapiInterop.WAVEFORMATEX _captureFormat;
    private WaveFormat _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public ProcessLoopbackCapture(uint processId, WasapiInterop.ProcessLoopbackMode mode = WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree, uint bufferMilliseconds = 20)
    {
        _processId = processId;
        _mode = mode;
        _bufferMilliseconds = bufferMilliseconds;
    }

    public uint ProcessId => _processId;

    /// <summary>Prepare 之后才是真实采集格式。</summary>
    public WaveFormat WaveFormat
    {
        get => _waveFormat;
        set => _waveFormat = value;
    }

    public string CaptureFormatText { get; private set; } = "未准备";

    /// <summary>收到的数据包数（诊断用：区分"没数据"和"全是静音包"）。</summary>
    public long PacketsReceived => Interlocked.Read(ref _packetsReceived);

    /// <summary>其中被标记为 SILENT 的包数。</summary>
    public long SilentPackets => Interlocked.Read(ref _silentPackets);

    /// <summary>累计字节数。</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    private long _packetsReceived;
    private long _silentPackets;
    private long _bytesReceived;

    public event EventHandler<WaveInEventArgs>? DataAvailable;

    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void Prepare()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != null) return;

        _thread = new Thread(WorkerThread)
        {
            IsBackground = true,
            Name = $"ED-ProcessLoopback-{_processId}",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();

        if (!_prepared.Wait(TimeSpan.FromSeconds(8)))
            throw new TimeoutException("进程回环激活超时（8 秒）");
        if (_prepareException != null)
            throw new InvalidOperationException("进程回环激活失败：" + _prepareException.Message, _prepareException);
    }

    public void StartRecording()
    {
        Prepare();
        _startRequested = true;
        _startSignal.Set();
    }

    public void StopRecording()
    {
        _running = false;
        _startSignal.Set();
        var thread = _thread;
        if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
            thread.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    private void WorkerThread()
    {
        Exception? failure = null;
        WasapiInterop.CoInitializeEx(IntPtr.Zero, WasapiInterop.COINIT_MULTITHREADED);
        try
        {
            Activate();
            _prepared.Set();

            // 等 StartRecording 发令，期间保持 COM 组件存活
            _startSignal.Wait(TimeSpan.FromSeconds(30));
            if (!_startRequested) return;

            _running = true;
            CaptureLoop();
        }
        catch (Exception ex)
        {
            failure = ex;
            if (!_prepared.IsSet)
            {
                _prepareException = ex;
                _prepared.Set();
            }
        }
        finally
        {
            try { _audioClient?.Stop(); } catch { }
            if (_bufferEvent != IntPtr.Zero)
            {
                WasapiInterop.CloseHandle(_bufferEvent);
                _bufferEvent = IntPtr.Zero;
            }

            _audioClient = null;
            _captureClient = null;
            WasapiInterop.CoUninitialize();

            if (_startRequested)
                RecordingStopped?.Invoke(this, new StoppedEventArgs(failure));
        }
    }

    private void Activate()
    {
        var activationParams = new WasapiInterop.AUDIOCLIENT_ACTIVATION_PARAMS
        {
            ActivationType = WasapiInterop.AudioClientActivationType.ProcessLoopback,
            ProcessLoopbackParams = new WasapiInterop.AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
            {
                TargetProcessId = _processId,
                ProcessLoopbackMode = _mode,
            },
        };

        int paramsSize = Marshal.SizeOf<WasapiInterop.AUDIOCLIENT_ACTIVATION_PARAMS>();
        IntPtr blob = Marshal.AllocHGlobal(paramsSize);
        try
        {
            Marshal.StructureToPtr(activationParams, blob, false);
            var propVariant = new WasapiInterop.PROPVARIANT
            {
                vt = WasapiInterop.VT_BLOB,
                blobSize = (uint)paramsSize,
                blobData = blob,
            };

            var handler = new ActivationCompletionHandler();
            Guid iid = WasapiInterop.IID_IAudioClient;
            WasapiInterop.ActivateAudioInterfaceAsync(
                WasapiInterop.VirtualAudioDeviceProcessLoopback,
                ref iid,
                ref propVariant,
                handler,
                out _);

            var operation = handler.Wait(5000);
            operation.GetActivateResult(out int activateResult, out object activated);
            Marshal.ThrowExceptionForHR(activateResult);

            _audioClient = (WasapiInterop.IAudioClient)activated;
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }

        InitializeAudioClient(_audioClient!);

        Guid captureIid = WasapiInterop.IID_IAudioCaptureClient;
        int hr = _audioClient!.GetService(ref captureIid, out object service);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        _captureClient = (WasapiInterop.IAudioCaptureClient)service;

        _bufferEvent = WasapiInterop.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);
        if (_bufferEvent == IntPtr.Zero)
            throw new InvalidOperationException("CreateEvent 失败：" + Marshal.GetLastWin32Error());

        hr = _audioClient.SetEventHandle(_bufferEvent);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>
    /// 进程回环的 Initialize 有几个容易踩的点（照微软 ApplicationLoopback 示例的做法）：
    ///   * 必须带 AUDCLNT_STREAMFLAGS_LOOPBACK；
    ///   * hnsPeriodicity 共享模式必须为 0（文档明确写了）；
    ///   * 示例用 hnsBufferDuration = 0（交给引擎决定最小缓冲），
    ///     本文再补 20ms/100ms 两档做兜底；
    ///   * 必须带 AUTOCONVERTPCM（+SRC_DEFAULT_QUALITY），否则虚拟设备只认它自己的格式；
    ///   * 格式要传一个具体值，不能传 0 声道/0 采样率来"表示用混音格式"。
    /// 不同机器可接受的格式组合不一样，所以按候选列表逐个试，全失败时把每个 HRESULT 报出来。
    /// </summary>
    private void InitializeAudioClient(WasapiInterop.IAudioClient client)
    {
        uint flags = WasapiInterop.AUDCLNT_STREAMFLAGS_LOOPBACK
                     | WasapiInterop.AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                     | WasapiInterop.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                     | WasapiInterop.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;

        var attempts = new List<string>();
        foreach (var candidate in BuildFormatCandidates())
        {
            foreach (long duration in new[] { 0L, _bufferMilliseconds * 10_000L, 100 * 10_000L })
            {
                var format = candidate;
                int hr = client.Initialize(
                    WasapiInterop.AUDCLNT_SHAREMODE_SHARED,
                    flags,
                    duration,
                    0,
                    ref format,
                    IntPtr.Zero);

                attempts.Add($"0x{hr:X8} @{duration / 10_000}ms {format}");
                if (hr < 0) continue;

                _captureFormat = format;
                _waveFormat = ToWaveFormat(format);
                CaptureFormatText = format.ToString();
                return;
            }
        }

        throw new InvalidOperationException(
            $"进程回环 Initialize 全部失败（进程 {_processId}）：{string.Join(" | ", attempts)}");
    }

    private List<WasapiInterop.WAVEFORMATEX> BuildFormatCandidates()
    {
        // 首选 48k 立体声 float：正好等于混音器内部格式，整条链路不用再转一次。
        // 后面几个是微软示例的参数组合（44.1k/16bit PCM），作为兜底。
        return new List<WasapiInterop.WAVEFORMATEX>
        {
            WasapiInterop.WAVEFORMATEX.Create(WasapiInterop.WAVE_FORMAT_IEEE_FLOAT, 2, 48000, 32),
            WasapiInterop.WAVEFORMATEX.Create(WasapiInterop.WAVE_FORMAT_PCM, 2, 48000, 16),
            WasapiInterop.WAVEFORMATEX.Create(WasapiInterop.WAVE_FORMAT_PCM, 2, 44100, 16),
            WasapiInterop.WAVEFORMATEX.Create(WasapiInterop.WAVE_FORMAT_IEEE_FLOAT, 2, 44100, 32),
        };
    }

    private static WaveFormat ToWaveFormat(WasapiInterop.WAVEFORMATEX format)
        => format.wFormatTag switch
        {
            WasapiInterop.WAVE_FORMAT_IEEE_FLOAT => WaveFormat.CreateIeeeFloatWaveFormat((int)format.nSamplesPerSec, format.nChannels),
            _ => new WaveFormat((int)format.nSamplesPerSec, format.wBitsPerSample, format.nChannels),
        };

    private void CaptureLoop()
    {
        int blockAlign = _captureFormat.nBlockAlign;
        byte[] buffer = new byte[Math.Max(blockAlign * 4800, blockAlign * 1024)];

        int hr = _audioClient!.Start();
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        while (_running && !_disposed)
        {
            uint wait = WasapiInterop.WaitForSingleObject(_bufferEvent, 200);
            if (wait == WasapiInterop.WAIT_TIMEOUT) continue;
            if (wait != WasapiInterop.WAIT_OBJECT_0) break;

            _captureClient!.GetNextPacketSize(out uint packetFrames);
            while (packetFrames > 0 && _running && !_disposed)
            {
                hr = _captureClient.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _);
                if (hr < 0) break;

                if (frames > 0)
                {
                    int bytes = (int)frames * blockAlign;
                    if (bytes > buffer.Length) buffer = new byte[bytes];

                    bool silent = (flags & WasapiInterop.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                    if (silent)
                    {
                        Array.Clear(buffer, 0, bytes);
                        Interlocked.Increment(ref _silentPackets);
                    }
                    else
                    {
                        Marshal.Copy(data, buffer, 0, bytes);
                    }

                    Interlocked.Increment(ref _packetsReceived);
                    Interlocked.Add(ref _bytesReceived, bytes);
                    DataAvailable?.Invoke(this, new WaveInEventArgs(buffer, bytes));
                }

                _captureClient.ReleaseBuffer(frames);
                _captureClient.GetNextPacketSize(out packetFrames);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRecording();
        _prepared.Dispose();
        _startSignal.Dispose();
    }
}

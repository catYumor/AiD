using EsportsDirector.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace EsportsDirector.Audio;

/// <summary>
/// 音频输入捕捉源：麦克风等采集端点。对应 OBS 的 wasapi_input_capture。
/// </summary>
public sealed class AudioInputSource : AudioSourceBase
{
    private MMDevice? _device;

    public AudioInputSource(string name, string? deviceId) : base(name)
    {
        DeviceId = deviceId;
    }

    public string? DeviceId { get; }

    public override SourceKind Kind => SourceKind.AudioInput;

    protected override IWaveIn CreateCapture()
    {
        var device = AudioDevices.Open(DataFlow.Capture, DeviceId)
                     ?? throw new InvalidOperationException("没有可用的音频输入设备");
        _device = device;
        return new WasapiCapture(device);
    }

    protected override void OnCaptureStopped(Exception? error)
    {
        if (error != null) ScheduleRestart();
    }

    protected override void DisposeCore()
    {
        base.DisposeCore();
        _device?.Dispose();
        _device = null;
    }
}

/// <summary>
/// 音频输出捕捉源：整个输出设备（扬声器/耳机）的回环。对应 OBS 的 wasapi_output_capture。
/// 抓到的是"这个设备上正在播放的所有声音"，用来抓那些没有独立进程可抓的声音（例如系统提示音）。
/// </summary>
public sealed class AudioOutputLoopbackSource : AudioSourceBase
{
    private MMDevice? _device;

    public AudioOutputLoopbackSource(string name, string? deviceId) : base(name)
    {
        DeviceId = deviceId;
    }

    public string? DeviceId { get; }

    public override SourceKind Kind => SourceKind.AudioOutputLoopback;

    protected override IWaveIn CreateCapture()
    {
        var device = AudioDevices.Open(DataFlow.Render, DeviceId)
                     ?? throw new InvalidOperationException("没有可用的音频输出设备");
        _device = device;
        return new WasapiLoopbackCapture(device);
    }

    protected override void OnCaptureStopped(Exception? error)
    {
        if (error != null) ScheduleRestart();
    }

    protected override void DisposeCore()
    {
        base.DisposeCore();
        _device?.Dispose();
        _device = null;
    }
}

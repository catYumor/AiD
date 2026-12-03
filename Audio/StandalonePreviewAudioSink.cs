using System;
using EsportsDirector.Core;

namespace EsportsDirector.Audio;

/// <summary>
/// 独立预览窗口专用的音频输出端。
///
/// <para>它和推流 / 录制一样挂在 <see cref="AudioEngine"/> 的音频扇出点，收到的是同一份
/// 48kHz / 2ch / float 混音成品；不读任何音频源的环形缓冲，不会和监听互相偷样本。</para>
///
/// <para>内部复用 <see cref="MonitorOutput"/> 的 WASAPI 渲染链路，但使用**独立实例**：
/// 独立窗口开关不会改变主窗口的「监听：开 / 关」，也不会影响推流端。</para>
/// </summary>
public sealed class StandalonePreviewAudioSink : IAudioSink, IDisposable
{
    private readonly MonitorOutput _output = new();
    private readonly string? _deviceId;
    private bool _started;

    public StandalonePreviewAudioSink(string? deviceId)
    {
        _deviceId = deviceId;
    }

    public string Name => "独立预览音频";

    public bool IsActive => _started && _output.IsRunning;

    public string Status => _output.Status;

    public string? LastError => _output.LastError;

    /// <summary>打开独立窗口时调用；失败时 <see cref="IsActive"/> 保持 false，不抛异常。</summary>
    public void Start()
    {
        if (_started) return;
        _output.Start(_deviceId);
        _started = _output.IsRunning;
    }

    public void Submit(ReadOnlySpan<float> interleavedStereo, int frames, long samplePosition,
        long streamTime100Ns)
        => _output.Submit(interleavedStereo, frames, samplePosition, streamTime100Ns);

    public void Stop() => _output.Stop();

    public void Dispose()
    {
        _started = false;
        _output.Dispose();
    }
}

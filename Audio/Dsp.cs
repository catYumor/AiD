using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EsportsDirector.Audio;

/// <summary>
/// 声道映射。两处用途：
///   1) 采集端（可能是 1/2/6/8 声道）统一成混音器内部的立体声；
///   2) 混音器输出（立体声）适配监听设备的混音格式（可能是 6/8 声道）。
/// </summary>
public enum ChannelMapMode
{
    /// <summary>转成 2 声道：单声道复制到左右，多声道取前两路。</summary>
    ToStereo,

    /// <summary>转成 N 声道：前两路放左右，其余填零（不做环绕上混）。</summary>
    ToOutputChannels,

    /// <summary>下混成单声道（取平均）。</summary>
    ToMono,
}

public sealed class ChannelMapSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly ChannelMapMode _mode;
    private float[] _temp = Array.Empty<float>();

    public ChannelMapSampleProvider(ISampleProvider source, ChannelMapMode mode, int outputChannels)
    {
        _source = source;
        _mode = mode;
        int channels = mode switch
        {
            ChannelMapMode.ToStereo => 2,
            ChannelMapMode.ToMono => 1,
            _ => Math.Max(1, outputChannels),
        };
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, channels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int inCh = _source.WaveFormat.Channels;
        int outCh = WaveFormat.Channels;
        if (inCh == outCh && _mode != ChannelMapMode.ToMono)
            return _source.Read(buffer, offset, count);

        int frames = count / outCh;
        int needed = frames * inCh;
        if (_temp.Length < needed) _temp = new float[needed];

        int read = _source.Read(_temp, 0, needed);
        int framesRead = read / inCh;

        if (_mode == ChannelMapMode.ToMono)
        {
            for (int f = 0; f < framesRead; f++)
            {
                float sum = 0f;
                for (int c = 0; c < inCh; c++) sum += _temp[f * inCh + c];
                buffer[offset + f] = sum / inCh;
            }
            return framesRead;
        }

        for (int f = 0; f < framesRead; f++)
        {
            int srcBase = f * inCh;
            int dstBase = offset + f * outCh;
            for (int c = 0; c < outCh; c++)
            {
                buffer[dstBase + c] = c switch
                {
                    < 2 when inCh == 1 => _temp[srcBase],
                    < 2 when c < inCh => _temp[srcBase + c],
                    _ => 0f,
                };
            }
        }

        return framesRead * outCh;
    }
}

/// <summary>
/// 把字节布局相同的流"改标"成另一个 WaveFormat。
/// 用途：WASAPI 共享模式的监听设备混音格式常常是 WAVE_FORMAT_EXTENSIBLE 的 32bit float，
/// 而 SampleToWaveProvider 产出的是"普通" IEEE float —— 两者字节完全一样，
/// 但 Initialize 要求格式匹配，所以这里换个标签，不做任何数据转换。
/// </summary>
public sealed class RetaggedWaveProvider : IWaveProvider
{
    private readonly IWaveProvider _inner;

    public RetaggedWaveProvider(IWaveProvider inner, WaveFormat waveFormat)
    {
        _inner = inner;
        WaveFormat = waveFormat;
    }

    public WaveFormat WaveFormat { get; }

    public int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
}

/// <summary>
/// 推子增益 + 电平表取样。OBS 里音量是在混音时逐样本乘上去的，
/// 这里把它做成链路末端的一环，好处是：改音量立即生效，且电平表读到的是 post-fader 电平。
/// </summary>
public sealed class GainSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly Core.PeakMeter _meter;
    private readonly Func<float> _gainProvider;

    public GainSampleProvider(ISampleProvider source, Core.PeakMeter meter, Func<float> gainProvider)
    {
        _source = source;
        _meter = meter;
        _gainProvider = gainProvider;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        float gain = _gainProvider();
        if (gain == 0f)
        {
            Array.Clear(buffer, offset, read);
        }
        else if (gain != 1f)
        {
            for (int i = 0; i < read; i++) buffer[offset + i] *= gain;
        }

        if (_meter != null && read > 0)
            _meter.Process(buffer.AsSpan(offset, read));

        return read;
    }
}

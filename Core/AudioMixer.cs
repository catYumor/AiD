using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EsportsDirector.Core;

/// <summary>
/// 音频混音器。对应 OBS 的 obs_mix / 6 条 mixer 通道里的第 1 条。
///
/// 关键约定：混音内部固定为 48 kHz / 立体声 / 32bit float。
/// 所有源在自己的链路里重采样到这个格式，所以：
///   * 采集设备换采样率不影响别的源；
///   * 监听设备换采样率只影响输出末端的一个重采样器；
///   * 每个源一条独立增益，互不影响 —— 这就是"单独调节不同音频输入源音量"的实现位置。
/// </summary>
public sealed class AudioMixer : IWaveProvider
{
    private readonly object _sync = new();
    private AudioSourceBase[] _snapshot = Array.Empty<AudioSourceBase>();
    private readonly List<AudioSourceBase> _sources = new();

    private float[] _accum = new float[8192];
    private float[] _scratch = new float[8192];
    private float[] _byteScratch = new float[8192];   // 兼容 IWaveProvider 的字节出口

    public AudioMixer()
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioSourceBase.MixSampleRate, AudioSourceBase.MixChannels);
    }

    public WaveFormat WaveFormat { get; }

    public PeakMeter MasterMeter { get; } = new();

    private double _masterVolumeDb;
    public double MasterVolumeDb
    {
        get => _masterVolumeDb;
        set => _masterVolumeDb = Math.Clamp(value, VolumeMath.MinDb, VolumeMath.MaxDb);
    }

    public bool MasterMuted { get; set; }

    /// <summary>
    /// 参与混音的过滤条件（对应 OBS 的 monitoring：设为"监听关"的源不进监听混音）。
    /// 为 null 表示全部参与。
    /// </summary>
    public Func<AudioSourceBase, bool>? IncludeFilter { get; set; }

    public double MasterEffectiveGain => MasterMuted ? 0.0 : VolumeMath.DbToMul(MasterVolumeDb);

    public IReadOnlyList<AudioSourceBase> Sources => _snapshot;

    public void Add(AudioSourceBase source)
    {
        lock (_sync)
        {
            if (_sources.Contains(source)) return;
            _sources.Add(source);
            _snapshot = _sources.ToArray();
        }
    }

    public void Remove(AudioSourceBase source)
    {
        lock (_sync)
        {
            if (!_sources.Remove(source)) return;
            _snapshot = _sources.ToArray();
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int samples = count / sizeof(float);
        if (samples <= 0) return 0;

        if (_byteScratch.Length < samples) _byteScratch = new float[samples];
        MixInto(_byteScratch, samples);
        Buffer.BlockCopy(_byteScratch, 0, buffer, offset, samples * sizeof(float));
        return samples * sizeof(float);
    }

    /// <summary>
    /// 给输出层用的浮点读取入口（48k/2ch/float32 交织，已含主增益，已喂主电平表）。
    /// 这是"混音成品"的正式出口：扇出给各个 <c>IAudioSink</c> 的就是它填出来的数据。
    /// </summary>
    public void ReadSamples(float[] destination, int sampleCount)
    {
        if (sampleCount <= 0) return;
        MixInto(destination, sampleCount);
    }

    private void MixInto(float[] destination, int samples)
    {
        if (_accum.Length < samples)
        {
            _accum = new float[samples];
            _scratch = new float[samples];
        }

        Array.Clear(destination, 0, samples);

        var sources = _snapshot;
        var filter = IncludeFilter;
        for (int i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            if (source.IsDisposed) continue;
            if (filter != null && !filter(source)) continue;

            // 每个源读进自己的 scratch（post-fader），然后求和 —— OBS 的多源混音就是这个语义。
            Array.Clear(_scratch, 0, samples);
            source.Read(_scratch, samples);
            for (int s = 0; s < samples; s++) destination[s] += _scratch[s];
        }

        double master = MasterEffectiveGain;
        if (master == 0.0)
        {
            Array.Clear(destination, 0, samples);
        }
        else if (master != 1.0)
        {
            float g = (float)master;
            for (int s = 0; s < samples; s++) destination[s] *= g;
        }

        if (master != 0.0) MasterMeter.Process(destination.AsSpan(0, samples));
    }

    /// <summary>把混音结果包成可被重采样/声道映射的采样提供者（输出末端用）。</summary>
    public ISampleProvider ToSampleProvider() => new WaveToSampleProvider(this);
}

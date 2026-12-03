namespace EsportsDirector.Core;

/// <summary>
/// 电平表数据（OBS 的 obs_volmeter 简化版）。
/// 音频线程写、UI 线程读；字段都是 32 位 float，读写原子，允许轻微竞争（下一帧就修正）。
/// 峰值保持 1.5 秒，之后按 20 dB/s 衰减。
/// </summary>
public sealed class PeakMeter
{
    private const float HoldSeconds = 1.5f;
    private const float DecayDbPerSecond = 20f;

    private float _peakL, _peakR;       // 当前显示峰值（线性）
    private float _holdL, _holdR;       // 峰值保持
    private float _holdTimer;
    private float _lastInstantL, _lastInstantR;
    private long _samplesSeen;
    private double _sumSquares;
    private long _rmsSamples;

    /// <summary>当前峰值（线性增益，1.0 = 0 dBFS）。</summary>
    public float PeakLeft => _peakL;
    public float PeakRight => _peakR;

    /// <summary>峰值保持标记（线性）。</summary>
    public float HoldLeft => _holdL;
    public float HoldRight => _holdR;

    /// <summary>是否曾经收到过非静音数据，用于判断源是否真的在出声。</summary>
    public bool HasSignal => _samplesSeen > 0;

    public bool IsClipping => _peakL >= 1.0f || _peakR >= 1.0f;

    /// <summary>音频线程调用：传入交织立体声样本（post-fader）。</summary>
    public void Process(ReadOnlySpan<float> interleavedStereo)
    {
        float iL = 0f, iR = 0f;
        for (int i = 0; i + 1 < interleavedStereo.Length; i += 2)
        {
            float l = Math.Abs(interleavedStereo[i]);
            float r = Math.Abs(interleavedStereo[i + 1]);
            if (l > iL) iL = l;
            if (r > iR) iR = r;
        }

        _samplesSeen += interleavedStereo.Length / 2;
        _lastInstantL = iL;
        _lastInstantR = iR;

        double sum = 0;
        for (int i = 0; i < interleavedStereo.Length; i++)
        {
            double v = interleavedStereo[i];
            sum += v * v;
        }
        _sumSquares += sum;
        _rmsSamples += interleavedStereo.Length;

        if (iL >= _peakL) { _peakL = iL; if (iL >= _holdL) _holdL = iL; }
        if (iR >= _peakR) { _peakR = iR; if (iR >= _holdR) _holdR = iR; }
        if (iL > 0f || iR > 0f) _holdTimer = HoldSeconds;
    }

    /// <summary>UI 线程按固定间隔调用，做衰减与峰值保持计时。</summary>
    public void Decay(float elapsedSeconds)
    {
        if (elapsedSeconds <= 0f) return;
        float factor = (float)Math.Pow(10.0, -DecayDbPerSecond * elapsedSeconds / 20.0);

        _peakL *= factor;
        _peakR *= factor;
        if (_peakL < 1e-6f) _peakL = 0f;
        if (_peakR < 1e-6f) _peakR = 0f;

        _holdTimer -= elapsedSeconds;
        if (_holdTimer <= 0f)
        {
            _holdL *= factor;
            _holdR *= factor;
            if (_holdL < 1e-6f) _holdL = 0f;
            if (_holdR < 1e-6f) _holdR = 0f;
        }
    }

    public void Reset()
    {
        _peakL = _peakR = _holdL = _holdR = 0f;
        _holdTimer = 0f;
        _samplesSeen = 0;
    }

    /// <summary>供自检/诊断使用：最近一次 Process 的瞬时峰值。</summary>
    public (float L, float R) LastInstant => (_lastInstantL, _lastInstantR);

    /// <summary>取走并清零累计 RMS（自检用来量化"这一路到底有多响"）。</summary>
    public double TakeRms()
    {
        double sum = Interlocked.Exchange(ref _sumSquares, 0.0);
        long count = Interlocked.Exchange(ref _rmsSamples, 0L);
        return count == 0 ? 0.0 : Math.Sqrt(sum / count);
    }

    public void ResetRms()
    {
        Interlocked.Exchange(ref _sumSquares, 0.0);
        Interlocked.Exchange(ref _rmsSamples, 0L);
    }
}

using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 主输出那条推子的数据上下文。存在的唯一理由：**主输出必须和每一路源用同一个
/// <see cref="AudioMixerStrip"/> 模板**（同宽 / 同标签行高 / 同推子高度 / 同静音按钮），
/// 而混音条的绑定目标本来是 <see cref="AudioSourceBase"/>，主输出却挂在
/// <see cref="AudioMixer"/> 上。这里把混音器的 MasterVolumeDb / MasterMuted / MasterMeter
/// 投影成混音条认识的那几个属性，于是两边只差"标题是主输出、不能移除、固定在左列"。
///
/// 单一来源仍然是 <see cref="AudioMixer"/>：这里不存音量的副本，FaderPosition / Muted
/// 都是直读直写混音器，界面换工程时只换 <see cref="Attach"/> 进来的引用。
/// </summary>
public sealed class MasterMixerChannel : ObservableObject
{
    private AudioMixer? _mixer;
    private string _kindText = "未启动";

    private double _shownFader = double.NaN;
    private string _shownVolume = string.Empty;
    private bool? _shownMuted;
    private string _shownMute = string.Empty;

    /// <summary>混音条第一行：固定写「主输出」。</summary>
    public string Name => "主输出";

    /// <summary>混音条统一绑定 DisplayName；主输出没有来源后缀，直接等于 Name。</summary>
    public string DisplayName => Name;

    /// <summary>混音条第二行：设备采样率 / 未启动（原来那条 MasterFormatText 的文字）。</summary>
    public string KindText
    {
        get => _kindText;
        set => Set(ref _kindText, value);
    }

    /// <summary>主电平表（与 AudioSourceBase.Meter 同类型，直接绑）。</summary>
    public PeakMeter? Meter => _mixer?.MasterMeter;

    /// <summary>推子位置 0..1（三次曲线，和每一路源同一套 VolumeMath）。</summary>
    public double FaderPosition
    {
        get => _mixer == null ? 1.0 : VolumeMath.DbToFader(_mixer.MasterVolumeDb);
        set
        {
            if (_mixer == null) return;
            _mixer.MasterVolumeDb = VolumeMath.FaderToDb(value);
            _shownFader = FaderPosition;
            _shownVolume = VolumeText;
            Raise(nameof(FaderPosition));
            Raise(nameof(VolumeText));
        }
    }

    public string VolumeText => _mixer == null ? "0.0 dB" : VolumeMath.FormatDb(_mixer.MasterVolumeDb);

    public bool Muted
    {
        get => _mixer?.MasterMuted ?? false;
        set
        {
            if (_mixer == null) return;
            _mixer.MasterMuted = value;
            _shownMuted = value;
            _shownMute = MuteText;
            Raise(nameof(Muted));
            Raise(nameof(MuteText));
        }
    }

    public string MuteText => Muted ? "取消静音" : "静音";

    /// <summary>换工程 / 首次挂载：把数据上下文接到新的混音器上（不保留旧引用）。</summary>
    public void Attach(AudioMixer mixer)
    {
        _mixer = mixer;
        Raise(nameof(Meter));
        Refresh(force: true);
    }

    /// <summary>
    /// 外部（自检 / 以后的热键）直接改混音器时把界面同步回来。只在值真的变了时抛通知，
    /// 所以可以每帧调（主窗口的 33ms 定时器就是每帧调一次）。
    /// </summary>
    public void Refresh(bool force = false)
    {
        if (_mixer == null) return;

        double fader = FaderPosition;
        if (force || double.IsNaN(_shownFader) || Math.Abs(fader - _shownFader) > 1e-6)
        {
            _shownFader = fader;
            Raise(nameof(FaderPosition));
        }

        string volume = VolumeText;
        if (force || volume != _shownVolume)
        {
            _shownVolume = volume;
            Raise(nameof(VolumeText));
        }

        bool muted = Muted;
        if (force || _shownMuted != muted)
        {
            _shownMuted = muted;
            Raise(nameof(Muted));
        }

        string muteText = MuteText;
        if (force || muteText != _shownMute)
        {
            _shownMute = muteText;
            Raise(nameof(MuteText));
        }
    }
}
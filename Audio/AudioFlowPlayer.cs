using System.Windows.Threading;
using EsportsDirector.Core;
using EsportsDirector.UI.Flow;

namespace EsportsDirector.Audio;

/// <summary>
/// 按右栏流程状态驱动五路音频提示位。
///
/// <list type="bullet">
///   <item>赛前 / BP / 场间：状态切换做淡入淡出；</item>
///   <item>游戏音乐 / 转场视频音乐：起止硬切，不做渐变（用户明确要求）；</item>
///   <item>BP / 场间多条绑定：列表循环，或每个 BO 在赛前选一条后 BO 内循环；</item>
///   <item>绑定到文件源时控制 Play / Stop；现场设备源只做播放增益（fade），采集不停，推子电平不受影响。</item>
/// </list>
/// </summary>
public sealed class AudioFlowPlayer : IDisposable
{
    private const double FadeSeconds = 0.6;
    private const double FadeStepSeconds = 0.033;

    private readonly DirectorProject _project;
    private readonly DispatcherTimer _timer;
    private readonly List<FadeJob> _fades = new();

    private AudioSourceBase? _activeSource;
    private string _activeSourceName = string.Empty;
    private AudioCueKind? _activeCue;
    private int _activeBo;
    private int _listIndex;

    public AudioFlowPlayer(DirectorProject project)
    {
        _project = project;
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public bool IsActive => _activeSource != null;

    public string ActiveCueText => _activeCue?.Label() ?? "无";
    public string ActiveSourceText => _activeSourceName;

    /// <summary>流程状态变化时调用；同一状态重复调用不会重启音频。</summary>
    public void ApplyFlow(FlowStepKind kind, int boNumber)
    {
        AudioCueKind? cue = CueFor(kind);
        if (cue == null)
        {
            StopActive(fade: _activeCue is not (AudioCueKind.Gameplay or AudioCueKind.TransitionVideo));
            return;
        }

        AudioCueBinding binding = _project.AudioFlow[cue.Value];
        string? sourceName = ResolveSourceName(binding, boNumber, ref _listIndex);
        AudioSourceBase? source = FindSource(sourceName);
        if (source == null)
        {
            StopActive(fade: _activeCue is not (AudioCueKind.Gameplay or AudioCueKind.TransitionVideo));
            return;
        }

        // 同一条音频持续播放：MapBp → RoleBp、PostGame → BoScore 不要重启。
        if (_activeSource == source
            && _activeCue == cue
            && string.Equals(_activeSourceName, sourceName, StringComparison.OrdinalIgnoreCase)
            && _activeBo == boNumber)
        {
            return;
        }

        bool hard = IsHard(cue.Value);
        StopActive(fade: _activeCue is not (AudioCueKind.Gameplay or AudioCueKind.TransitionVideo));
        StartSource(cue.Value, binding, source, sourceName!, boNumber, hard);
    }

    /// <summary>绑定 / 循环方式 / 每 BO 选择变化后按当前状态重算。</summary>
    public void Refresh(FlowStepKind kind, int boNumber)
    {
        if (_activeSource != null)
            StopActive(fade: _activeCue is not (AudioCueKind.Gameplay or AudioCueKind.TransitionVideo));
        ApplyFlow(kind, boNumber);
    }

    public void StopAll()
    {
        StopActive(fade: false);
        foreach (FadeJob job in _fades.ToList())
        {
            job.Source.PlaybackGain = 0;
            StopHardware(job.Source);
        }
        _fades.Clear();
    }

    public void Dispose()
    {
        _timer.Stop();
        StopAll();
    }

    private static AudioCueKind? CueFor(FlowStepKind kind) => kind switch
    {
        FlowStepKind.PreMatch => AudioCueKind.PreMatch,
        FlowStepKind.MapBp or FlowStepKind.RoleBp => AudioCueKind.Bp,
        FlowStepKind.PostGame or FlowStepKind.BoScore => AudioCueKind.Intermission,
        FlowStepKind.Gameplay => AudioCueKind.Gameplay,
        FlowStepKind.TransitionVideo => AudioCueKind.TransitionVideo,
        _ => null,
    };

    private static bool IsHard(AudioCueKind cue)
        => cue is AudioCueKind.Gameplay or AudioCueKind.TransitionVideo;

    private static string? ResolveSourceName(AudioCueBinding binding, int boNumber, ref int listIndex)
    {
        if (binding.SourceNames.Count == 0) return null;
        if (binding.IsPerBoMode) return binding.SourceForBo(boNumber);
        if (binding.SourceNames.Count == 1) return binding.SourceNames[0];
        listIndex = Math.Clamp(listIndex, 0, binding.SourceNames.Count - 1);
        return binding.SourceNames[listIndex];
    }

    private AudioSourceBase? FindSource(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _project.Sources.OfType<AudioSourceBase>().FirstOrDefault(source =>
            !source.IsDisposed && string.Equals(source.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private void StartSource(AudioCueKind cue, AudioCueBinding binding, AudioSourceBase source,
        string sourceName, int boNumber, bool hard)
    {
        if (!source.Enabled) return;

        bool listLoop = binding.AllowsMultiple
                        && binding.SourceNames.Count > 1
                        && !binding.IsPerBoMode;
        if (source is AudioFileSource file)
        {
            file.SetPlaybackLoop(!listLoop);
        }

        _activeSource = source;
        _activeSourceName = sourceName;
        _activeCue = cue;
        _activeBo = boNumber;
        _listIndex = binding.SourceNames.ToList().FindIndex(name =>
            string.Equals(name, sourceName, StringComparison.OrdinalIgnoreCase));
        if (_listIndex < 0) _listIndex = 0;

        source.PlaybackGain = 0;
        if (source is AudioFileSource fileSource)
        {
            if (!fileSource.IsPlayRequested) fileSource.Play();
        }
        else if (source is MediaAudioSource media)
        {
            media.SetPlaybackGate(true);
        }

        if (hard)
        {
            source.PlaybackGain = 1;
            return;
        }
        AddFade(source, 1.0, FadeSeconds, null);
    }

    private void StopActive(bool fade)
    {
        AudioSourceBase? source = _activeSource;
        _activeSource = null;
        _activeCue = null;
        _activeSourceName = string.Empty;
        if (source == null) return;

        if (fade)
        {
            AddFade(source, 0.0, FadeSeconds, () =>
            {
                if (ReferenceEquals(_activeSource, source)) return;
                StopHardware(source);
                if (source is AudioFileSource) source.PlaybackGain = 1;
            });
        }
        else
        {
            source.PlaybackGain = 0;
            StopHardware(source);
            if (source is AudioFileSource) source.PlaybackGain = 1;
        }
    }

    private void StopHardware(AudioSourceBase source)
    {
        try
        {
            if (source is AudioFileSource file) file.StopPlayback();
            else if (source is MediaAudioSource media) media.SetPlaybackGate(false);
        }
        catch
        {
            // 源正在删除 / 设备已消失：不阻塞流程。
        }
    }

    private void AddFade(AudioSourceBase source, double target, double seconds, Action? done)
    {
        _fades.RemoveAll(job => ReferenceEquals(job.Source, source));
        _fades.Add(new FadeJob(source, source.PlaybackGain, target, Math.Max(0.001, seconds), done));
    }

    private void Tick()
    {
        if (_fades.Count == 0)
        {
            CheckListAdvance();
            return;
        }

        foreach (FadeJob job in _fades.ToList())
        {
            job.Elapsed += FadeStepSeconds;
            double progress = Math.Clamp(job.Elapsed / job.Duration, 0.0, 1.0);
            job.Source.PlaybackGain = job.From + (job.To - job.From) * progress;
            if (progress < 1.0) continue;

            _fades.Remove(job);
            job.Done?.Invoke();
        }

        CheckListAdvance();
    }

    private void CheckListAdvance()
    {
        if (_activeCue is not (AudioCueKind.Bp or AudioCueKind.Intermission)) return;
        if (_activeSource is not AudioFileSource file || !file.IsFinished) return;

        AudioCueBinding binding = _project.AudioFlow[_activeCue.Value];
        if (binding.IsPerBoMode || binding.SourceNames.Count <= 1) return;

        _listIndex = (_listIndex + 1) % binding.SourceNames.Count;
        string nextName = binding.SourceNames[_listIndex];
        AudioSourceBase? next = FindSource(nextName);
        if (next == null) return;

        AudioSourceBase? old = _activeSource;
        _activeSource = null;
        if (old != null) StopHardware(old);
        StartSource(_activeCue.Value, binding, next, nextName, _activeBo, hard: false);
    }

    private sealed class FadeJob
    {
        public FadeJob(AudioSourceBase source, double from, double to, double duration, Action? done)
        {
            Source = source;
            From = from;
            To = to;
            Duration = duration;
            Done = done;
        }

        public AudioSourceBase Source { get; }
        public double From { get; }
        public double To { get; }
        public double Duration { get; }
        public double Elapsed { get; set; }
        public Action? Done { get; }
    }
}

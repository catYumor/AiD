using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsportsDirector.Core;

/// <summary>直播流程里的音频提示位。名称就是视频/音频流选择里显示的名字。</summary>
public enum AudioCueKind
{
    PreMatch,
    Bp,
    Intermission,
    Gameplay,
    TransitionVideo,
}

public static class AudioCueKinds
{
    public static readonly AudioCueKind[] All =
    [
        AudioCueKind.PreMatch,
        AudioCueKind.Bp,
        AudioCueKind.Intermission,
        AudioCueKind.Gameplay,
        AudioCueKind.TransitionVideo,
    ];

    public static string Label(this AudioCueKind cue) => cue switch
    {
        AudioCueKind.PreMatch => "赛前背景音乐",
        AudioCueKind.Bp => "BP背景音乐",
        AudioCueKind.Intermission => "场间背景音乐",
        AudioCueKind.Gameplay => "游戏音乐",
        AudioCueKind.TransitionVideo => "转场视频音乐",
        _ => string.Empty,
    };

    /// <summary>BP / 场间可以绑定多条音频，其余只允许一条。</summary>
    public static bool AllowsMultiple(this AudioCueKind cue)
        => cue is AudioCueKind.Bp or AudioCueKind.Intermission;
}

/// <summary>多条音频时的循环方式。</summary>
public enum AudioMultiMode
{
    /// <summary>表单循环：按列表顺序播放，播完一条接下一條，循环。</summary>
    ListLoop,

    /// <summary>每 BO 切换，BO 内循环：每个 BO 的赛前准备里选一条，当前 BO 内循环。</summary>
    PerBoLoop,
}

/// <summary>赛前准备里显示的「每 BO 选择」下拉项。</summary>
public sealed record AudioBoChoice(
    AudioCueKind Cue,
    string Title,
    IReadOnlyList<string> Sources,
    string Selected);

/// <summary>一个音频提示位的绑定。</summary>
public sealed class AudioCueBinding : ObservableObject
{
    private readonly List<string> _sources = new();
    private readonly Dictionary<int, string> _perBo = new();
    private AudioMultiMode _multiMode = AudioMultiMode.ListLoop;

    public AudioCueBinding(AudioCueKind cue) => Cue = cue;

    public AudioCueKind Cue { get; }

    public bool AllowsMultiple => Cue.AllowsMultiple();

    public IReadOnlyList<string> SourceNames => _sources;

    public bool HasSources => _sources.Count > 0;

    public AudioMultiMode MultiMode
    {
        get => _multiMode;
        set
        {
            if (!AllowsMultiple || !Set(ref _multiMode, value)) return;
            Raise(nameof(IsPerBoMode));
            Raise(nameof(SourceForBo));
        }
    }

    public bool IsPerBoMode => AllowsMultiple && _multiMode == AudioMultiMode.PerBoLoop;

    public string? SourceForBo(int boNumber)
    {
        if (_sources.Count == 0) return null;
        if (IsPerBoMode && _perBo.TryGetValue(boNumber, out string? selected)
            && _sources.Contains(selected, StringComparer.OrdinalIgnoreCase))
        {
            return selected;
        }
        return _sources[0];
    }

    public string? PerBoSource(int boNumber)
        => _perBo.TryGetValue(boNumber, out string? value) ? value : null;

    public void SetPerBoSource(int boNumber, string? sourceName)
    {
        int bo = Math.Clamp(boNumber, 1, 99);
        if (string.IsNullOrWhiteSpace(sourceName)
            || !_sources.Contains(sourceName, StringComparer.OrdinalIgnoreCase))
        {
            _perBo.Remove(bo);
        }
        else
        {
            _perBo[bo] = _sources.First(name =>
                string.Equals(name, sourceName, StringComparison.OrdinalIgnoreCase));
        }
        Raise(nameof(SourceForBo));
    }

    public void SetSources(IEnumerable<string>? sourceNames)
    {
        List<string> next = Clean(sourceNames);
        if (!AllowsMultiple && next.Count > 1) next = next.Take(1).ToList();
        _sources.Clear();
        _sources.AddRange(next);
        _perBo.Clear();
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(SourceForBo));
    }

    public void AddSource(string sourceName)
    {
        string name = sourceName?.Trim() ?? string.Empty;
        if (name.Length == 0) return;
        if (_sources.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        if (!AllowsMultiple)
        {
            _sources.Clear();
            _perBo.Clear();
        }
        _sources.Add(name);
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(SourceForBo));
    }

    public void RemoveSource(string sourceName)
    {
        int removed = _sources.RemoveAll(name =>
            string.Equals(name, sourceName, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return;
        _perBo.Clear();
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(SourceForBo));
    }

    public void Clear()
    {
        _sources.Clear();
        _perBo.Clear();
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(SourceForBo));
    }

    internal void CopyFrom(AudioCueBinding other)
    {
        _sources.Clear();
        _sources.AddRange(other._sources);
        _perBo.Clear();
        foreach (var pair in other._perBo) _perBo[pair.Key] = pair.Value;
        _multiMode = other._multiMode;
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(MultiMode));
        Raise(nameof(IsPerBoMode));
        Raise(nameof(SourceForBo));
    }

    internal AudioCueDto ToDto() => new()
    {
        Sources = _sources.ToList(),
        Mode = _multiMode == AudioMultiMode.PerBoLoop ? "perBo" : "list",
        PerBo = _perBo.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
    };

    internal void CopyFrom(AudioCueDto? dto)
    {
        _sources.Clear();
        _perBo.Clear();
        if (dto != null)
        {
            _sources.AddRange(Clean(dto.Sources));
            if (!AllowsMultiple && _sources.Count > 1) _sources.RemoveRange(1, _sources.Count - 1);
            _multiMode = AllowsMultiple && string.Equals(dto.Mode, "perBo", StringComparison.OrdinalIgnoreCase)
                ? AudioMultiMode.PerBoLoop
                : AudioMultiMode.ListLoop;
            if (dto.PerBo != null)
            {
                foreach (var pair in dto.PerBo)
                {
                    if (!int.TryParse(pair.Key, out int bo) || string.IsNullOrWhiteSpace(pair.Value)) continue;
                    string? matched = _sources.FirstOrDefault(name =>
                        string.Equals(name, pair.Value.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (matched != null) _perBo[Math.Clamp(bo, 1, 99)] = matched;
                }
            }
        }
        else
        {
            _multiMode = AudioMultiMode.ListLoop;
        }
        Raise(nameof(SourceNames));
        Raise(nameof(HasSources));
        Raise(nameof(MultiMode));
        Raise(nameof(IsPerBoMode));
        Raise(nameof(SourceForBo));
    }

    private static List<string> Clean(IEnumerable<string>? names)
    {
        var result = new List<string>();
        if (names == null) return result;
        foreach (string raw in names)
        {
            string name = raw?.Trim() ?? string.Empty;
            if (name.Length == 0) continue;
            if (result.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            result.Add(name);
        }
        return result;
    }
}

/// <summary>五个音频提示位的绑定集合；持久化到工程 <c>audioFlow</c> 段。</summary>
public sealed class AudioFlowState : ObservableObject
{
    public AudioFlowState()
    {
        Bindings = AudioCueKinds.All.Select(cue => new AudioCueBinding(cue)).ToArray();
        foreach (AudioCueBinding binding in Bindings)
            binding.PropertyChanged += (_, _) => Raise(nameof(Bindings));
    }

    public IReadOnlyList<AudioCueBinding> Bindings { get; }

    public AudioCueBinding this[AudioCueKind cue] => Bindings[(int)cue];

    public AudioCueBinding PreMatch => this[AudioCueKind.PreMatch];
    public AudioCueBinding Bp => this[AudioCueKind.Bp];
    public AudioCueBinding Intermission => this[AudioCueKind.Intermission];
    public AudioCueBinding Gameplay => this[AudioCueKind.Gameplay];
    public AudioCueBinding TransitionVideo => this[AudioCueKind.TransitionVideo];

    public bool HasAny => Bindings.Any(binding => binding.HasSources);

    public string? SourceFor(AudioCueKind cue, int boNumber) => this[cue].SourceForBo(boNumber);

    public void CopyFrom(AudioFlowState other)
    {
        for (int i = 0; i < Bindings.Count; i++) Bindings[i].CopyFrom(other.Bindings[i]);
        Raise(nameof(Bindings));
    }

    public JsonElement ToJsonElement()
    {
        var dto = new AudioFlowDto();
        foreach (AudioCueBinding binding in Bindings)
        {
            switch (binding.Cue)
            {
                case AudioCueKind.PreMatch: dto.PreMatch = binding.ToDto(); break;
                case AudioCueKind.Bp: dto.Bp = binding.ToDto(); break;
                case AudioCueKind.Intermission: dto.Intermission = binding.ToDto(); break;
                case AudioCueKind.Gameplay: dto.Gameplay = binding.ToDto(); break;
                case AudioCueKind.TransitionVideo: dto.TransitionVideo = binding.ToDto(); break;
            }
        }
        return JsonSerializer.SerializeToElement(dto);
    }

    public void Restore(JsonElement? element, ICollection<string>? warnings = null)
    {
        AudioFlowDto? dto = null;
        if (element is { } value)
        {
            try { dto = JsonSerializer.Deserialize<AudioFlowDto>(value.GetRawText()); }
            catch (Exception ex)
            {
                warnings?.Add("audioFlow：" + ex.Message);
            }
        }
        PreMatch.CopyFrom(dto?.PreMatch);
        Bp.CopyFrom(dto?.Bp);
        Intermission.CopyFrom(dto?.Intermission);
        Gameplay.CopyFrom(dto?.Gameplay);
        TransitionVideo.CopyFrom(dto?.TransitionVideo);
        Raise(nameof(Bindings));
    }
}

internal sealed class AudioFlowDto
{
    [JsonPropertyName("preMatch")] public AudioCueDto? PreMatch { get; set; }
    [JsonPropertyName("bp")] public AudioCueDto? Bp { get; set; }
    [JsonPropertyName("intermission")] public AudioCueDto? Intermission { get; set; }
    [JsonPropertyName("gameplay")] public AudioCueDto? Gameplay { get; set; }
    [JsonPropertyName("transitionVideo")] public AudioCueDto? TransitionVideo { get; set; }
}

internal sealed class AudioCueDto
{
    [JsonPropertyName("sources")] public List<string> Sources { get; set; } = new();
    [JsonPropertyName("mode")] public string Mode { get; set; } = "list";
    [JsonPropertyName("perBo")] public Dictionary<string, string>? PerBo { get; set; }
}

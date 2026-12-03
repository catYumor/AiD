using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EsportsDirector.Audio;
using EsportsDirector.Platform;
using EsportsDirector.Video;
using NAudio.CoreAudioApi;

namespace EsportsDirector.Core;

/// <summary>
/// 工程（= OBS 的 scene collection）：场景列表 + 源列表 + 混音器 + 监听设置。
/// 界面只跟这个对象打交道，源自己不知道自己被谁引用了。
/// </summary>
public sealed class DirectorProject : ObservableObject
{
    /// <summary>schedule 段超过这个字节数就写日志提示（不阻断保存）。</summary>
    internal const int ScheduleSizeWarningBytes = 256 * 1024;

    private DirectorScene? _currentScene;
    private string? _monitorDeviceId;
    private string? _projectPath;
    private int _recordFps = OutputRate.DefaultRecordFps;
    private int _streamFps = OutputRate.DefaultStreamFps;
    private int _recordHeight = OutputRate.DefaultHeight;
    private int _streamHeight = OutputRate.DefaultHeight;
    private int _streamDelaySeconds;
    private int? _streamBitrateKbpsOverride;

    public DirectorProject()
    {
        Audio = new AudioEngine();
        // OBS 的 monitoring 语义：设为"监听关"的源不进监听混音
        Audio.Mixer.IncludeFilter = source => source.Monitoring != MonitoringType.None;
        Scenes.Add(new DirectorScene("主场景"));
        _currentScene = Scenes[0];
    }

    public AudioEngine Audio { get; }

    public ObservableCollection<DirectorScene> Scenes { get; } = new();

    public ObservableCollection<DirectorSource> Sources { get; } = new();

    /// <summary>
    /// 赛前信息：固定 2 支队伍（队名 / 主题色 / 求生者与监管者名单 / 上场序号）。
    /// 工程文件里存这一份；Excel 模板**只**含队名与 ID，不含上场信息。
    /// </summary>
    public PreMatchInfo PreMatch { get; } = new();

    /// <summary>
    /// **赛制规则**（BO 定义 / 每 BO 的步骤与数量 / 阵营 / 天赋 / 全局禁用规则）。
    ///
    /// **1.0.17 起与角色 / 地图池解耦**：规则存在 <c>%APPDATA%\AiD\rules.json</c>
    /// （见 <see cref="AppPaths.GameRulesPath"/> 与 <see cref="MatchRulesFile"/>），
    /// 池子单独存在 <see cref="Pools"/>（<c>pools.json</c>）。改规则不会动到池子文件，也不会动到 <c>project.json</c>。
    ///
    /// **这是给其它组件读的单一来源**（与 <see cref="PreMatch"/> 同一套做法）：
    /// 界面上的编辑动作只是往这里的模型属性写值，别的组件读 <c>_project.Rules</c> / <c>_project.Pools</c> /
    /// <c>_project.Schedule</c> 即可 —— 控件上没有第二份状态。规则内容变化时
    /// <see cref="MatchRuleSet"/> 会抛 <c>PropertyChanged</c>。
    /// </summary>
    public MatchRuleSet Rules { get; } = MatchRuleSet.CreateDefault();

    /// <summary>
    /// **角色与地图池**（名称 / 稳定 id / 图片相对路径 / 全局禁用名额），存在
    /// <c>%APPDATA%\AiD\pools.json</c>（见 <see cref="AppPaths.GamePoolsPath"/> 与 <see cref="MatchPoolsFile"/>）。
    /// 与 <see cref="Rules"/> 各自独立读写：一边坏了另一边照常可用；「游戏信息编辑」改的就是它。
    /// </summary>
    public GamePools Pools { get; } = GamePools.CreateDefault();

    /// <summary>赛程 / 对局记录：每个半场一条 + 按"队伍 × 阵营"分桶的全局禁用（见 <see cref="MatchSchedule"/>）。</summary>
    public MatchSchedule Schedule { get; } = new();

    /// <summary>
    /// overlay（画布内叠加层）的布局配置：8 个图层的可见性 / ZIndex / 变换 + 预览是否隐藏。
    /// **只读数据投影在 <see cref="OverlaySnapshot"/>**；这里只是持久化配置，不参与赛程写入。
    /// </summary>
    public OverlayConfig Overlay { get; } = OverlayConfig.CreateDefault();

    /// <summary>
    /// **「流与控件控制」的状态**（1.0.96，用户需求）：开场 / 等待 / BP / 游戏内 / 赛后五段的
    /// 当前段 + 段内控件序号 + 四路流绑定。持久化到 <c>project.json</c> 的 <c>liveControl</c> 段。
    /// </summary>
    public LiveControlState LiveControl { get; } = new();

    /// <summary>五路音频提示位的绑定与每 BO 选择（3.2.6）。</summary>
    public AudioFlowState AudioFlow { get; } = new();

    private int _openingCountdownSeconds = DefaultOpeningCountdownSeconds;

    /// <summary>开场倒计时默认秒数（5 分钟）。</summary>
    public const int DefaultOpeningCountdownSeconds = 300;

    /// <summary>开场倒计时输入的上下限（0 = 不倒计时；最长 2 小时）。</summary>
    public const int MaxOpeningCountdownSeconds = 7200;

    /// <summary>
    /// **开场倒计时秒数**（1.0.96，赛程卡片里在「禁用求生者」之前输入）。持久化到
    /// <c>project.json</c> 的 <c>openingCountdownSeconds</c>；0 表示不显示倒计时。
    /// </summary>
    public int OpeningCountdownSeconds
    {
        get => _openingCountdownSeconds;
        set
        {
            if (!Set(ref _openingCountdownSeconds, Math.Clamp(value, 0, MaxOpeningCountdownSeconds))) return;
            Raise(nameof(OpeningCountdownText));
        }
    }

    /// <summary>开场倒计时的 mm:ss 文本（自检 / 诊断用）。</summary>
    public string OpeningCountdownText => FormatCountdown(OpeningCountdownSeconds);

    /// <summary>把秒数格式化成 <c>mm:ss</c>（&gt; 99 分钟时是 <c>100:00</c> 这种三位）。</summary>
    public static string FormatCountdown(int seconds)
    {
        int total = Math.Max(0, seconds);
        return $"{total / 60:00}:{total % 60:00}";
    }

    // ---------------------------------------------------------------- 摸金模式（2026-11-01，纯新增）

    private bool _lootModeUsedLastSession;

    /// <summary>
    /// **上次进入过摸金模式**（启动提示标记，持久化到 project.json 的 <c>lootModeUsed</c> 键，缺省 false）。
    ///
    /// <para>它是给下次启动用的：进入摸金模式会把普通赛程 / 赛前数据清掉，所以下次启动时界面要能提示
    /// "上次进入过摸金模式，普通数据已被清空"。值由界面在进入 / 退出摸金模式时写，**不影响渲染**。</para>
    /// </summary>
    public bool LootModeUsedLastSession
    {
        get => _lootModeUsedLastSession;
        set => Set(ref _lootModeUsedLastSession, value);
    }

    /// <summary>
    /// 规则 + 池子是否已载入。工程加载会在 preMatch / schedule **之前**载入它们
    /// （赛程依赖规则决定卡片结构、依赖 preMatch 的选手 ID）；主窗口据此避免重复载入。
    /// </summary>
    internal bool GameDataLoaded { get; private set; }

    /// <summary>最近一次工程加载成功恢复的赛程半场数（自检 / 诊断用）。</summary>
    internal int LastScheduleRestoredHalves { get; private set; }

    /// <summary>最近一次工程加载因规则 / 槽位不一致跳过的项数（自检 / 诊断用）。</summary>
    internal int LastScheduleSkippedItems { get; private set; }

    /// <summary>最近一次保存写入的 schedule 段 UTF-8 字节数（空赛程 = 0；自检 / 诊断用）。</summary>
    internal int LastSavedScheduleBytes { get; private set; }

    /// <summary>
    /// 读**两个**文件（默认 <c>%APPDATA%\AiD\rules.json</c> + <c>pools.json</c>）。
    /// **不抛异常**：文件不存在 / 读坏了都用内置默认值，可读原因写进 <see cref="LoadWarnings"/>。
    /// 用 <see cref="MatchRuleSet.CopyFrom"/> / <see cref="GamePools.CopyFrom"/> 把内容拷进**已有的实例**，
    /// 所以界面的绑定不会断。
    ///
    /// <para>**老 rules.json 自动拆分**：如果 <c>pools.json</c> 还不存在、而 rules.json 顶层还带着 <c>pools</c>
    /// （或 <c>rules</c> 里还有全局禁用名额），这里会把池子写到 pools.json，并把 rules.json 改写成只含规则的新格式。
    /// 拆分时还会按 id **补一次**默认池后来新增的项（老文件没有 <c>defaultsVersion</c>），
    /// 之后用户在 pools.json 里主动删掉的项不会再被补回来。两个文件任意一个损坏时，另一个仍然照常加载。</para>
    /// </summary>
    public void LoadGameRules(string? path = null) => LoadGameData(path, null);

    /// <summary>
    /// 读 rules.json + pools.json（路径都可覆盖；<paramref name="poolsPath"/> 为 null 时：
    /// 默认规则路径 → 默认 pools 路径；自定义规则路径 → 同目录下的 <c>pools.json</c>，便于自检隔离）。
    /// </summary>
    public void LoadGameData(string? rulesPath = null, string? poolsPath = null)
    {
        string rulesTarget = string.IsNullOrWhiteSpace(rulesPath) ? AppPaths.GameRulesPath : rulesPath!;
        string poolsTarget = ResolvePoolsPath(rulesTarget, poolsPath);

        var loadedRules = MatchRulesFile.Load(rulesTarget, out var ruleNotes, out var legacyPools);
        Rules.CopyFrom(loadedRules);

        bool poolsExist = File.Exists(poolsTarget);
        if (!poolsExist && legacyPools != null)
        {
            // 老规则文件：先写 pools.json，成功后再把 rules.json 重写成"只有规则"。
            // 顺序是有意的：先落池子，即使第二步失败，数据也已经在新文件里，下次启动会再试重写。
            //
            // 老文件没有 defaultsVersion，所以这次拆分就是它**唯一一次**默认池升级：
            // 按 id 补上后来并入默认池的项（求生 神童 / 默剧艺人、监管 心兽 / 牙医），再连同版本号一起落盘。
            int mergedDefaults = legacyPools.MergeMissingDefaults();
            if (mergedDefaults > 0)
                ruleNotes.Add($"老 rules.json 里的池子已按 id 补入 {mergedDefaults} 个新增默认项（现在 {legacyPools.Describe()}）");

            if (MatchPoolsFile.Save(legacyPools, poolsTarget, out var poolsError))
            {
                Pools.CopyFrom(legacyPools);
                ruleNotes.Add($"已把老 rules.json 里的池子拆到 {Path.GetFileName(poolsTarget)}（含全局禁用名额）");
                ruleNotes.Add(MatchRulesFile.Save(Rules, rulesTarget, out var rewriteError)
                    ? "老 rules.json 已改写成只含赛制规则的新格式"
                    : "拆分后重写 rules.json 失败（下次启动会再试）：" + rewriteError);
            }
            else
            {
                Pools.CopyFrom(legacyPools);
                ruleNotes.Add("拆分池子失败（本次仍用内存里的旧池）：" + poolsError);
            }
        }
        else
        {
            if (poolsExist)
            {
                var loadedPools = MatchPoolsFile.Load(poolsTarget, out var poolNotes);
                Pools.CopyFrom(loadedPools);
                foreach (var note in poolNotes) LoadWarnings.Add(PrefixPoolNote(note));
            }
            else
            {
                Pools.CopyFrom(GamePools.CreateDefault());
                LoadWarnings.Add($"池子：池子文件不存在，用内置默认池：{poolsTarget}");
            }

            if (legacyPools != null)
                ruleNotes.Add("rules.json 里仍带着旧的 pools，已忽略（pools.json 优先）");
        }

        foreach (var note in ruleNotes) LoadWarnings.Add("规则：" + note);

        Schedule.ApplyRules(Rules, Pools);
        GameDataLoaded = true;
    }

    /// <summary>
    /// **只读 pools.json**（独立入口；不影响 rules.json / 规则对象）。读坏了用内置默认池并写提示，不抛异常。
    /// </summary>
    public void LoadGamePools(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? AppPaths.GamePoolsPath : path!;
        var loadedPools = MatchPoolsFile.Load(target, out var notes);
        Pools.CopyFrom(loadedPools);

        foreach (var note in notes) LoadWarnings.Add(PrefixPoolNote(note));
        Schedule.ApplyRules(Rules, Pools);
    }

    /// <summary>写**规则**文件（默认 <c>rules.json</c>）。返回是否写成功，失败原因写进 <see cref="LoadWarnings"/>（不抛异常）。</summary>
    public bool SaveGameRules(string? path = null)
    {
        if (MatchRulesFile.Save(Rules, path, out var error)) return true;

        if (!string.IsNullOrEmpty(error)) LoadWarnings.Add(error);
        return false;
    }

    /// <summary>写**池子**文件（默认 <c>pools.json</c>）。返回是否写成功，失败原因写进 <see cref="LoadWarnings"/>（不抛异常）。</summary>
    public bool SaveGamePools(string? path = null)
    {
        if (MatchPoolsFile.Save(Pools, path, out var error)) return true;

        if (!string.IsNullOrEmpty(error)) LoadWarnings.Add(error);
        return false;
    }

    /// <summary>两个文件各写一次（返回是否**都**成功；任一个失败都不影响另一个的写入）。</summary>
    public bool SaveGameData(string? rulesPath = null, string? poolsPath = null)
    {
        string rulesTarget = string.IsNullOrWhiteSpace(rulesPath) ? AppPaths.GameRulesPath : rulesPath!;
        bool rulesOk = SaveGameRules(rulesTarget);
        bool poolsOk = SaveGamePools(poolsPath ?? ResolvePoolsPath(rulesTarget, null));
        return rulesOk && poolsOk;
    }

    private static string PrefixPoolNote(string note)
        => note.StartsWith("池子", StringComparison.Ordinal) ? note : "池子：" + note;

    /// <summary>
    /// 池子文件的落点：显式给了就用它；否则默认规则路径配默认 pools 路径，
    /// 自定义规则路径配**同目录**下的 pools.json（自检 / 临时目录不会碰用户的真实 pools.json）。
    /// </summary>
    private static string ResolvePoolsPath(string rulesPath, string? poolsPath)
    {
        if (!string.IsNullOrWhiteSpace(poolsPath)) return poolsPath!;

        try
        {
            string fullRules = Path.GetFullPath(rulesPath);
            if (string.Equals(fullRules, Path.GetFullPath(AppPaths.GameRulesPath), StringComparison.OrdinalIgnoreCase))
                return AppPaths.GamePoolsPath;

            string? directory = Path.GetDirectoryName(fullRules);
            if (!string.IsNullOrEmpty(directory)) return Path.Combine(directory, MatchPoolsFile.DefaultFileName);
        }
        catch
        {
            // 非法路径：交给 MatchPoolsFile 的默认落点（读的时候会给出可读提示，不抛）
        }

        return AppPaths.GamePoolsPath;
    }

    /// <summary>加载工程时没能还原的源，界面拿去提示用户。</summary>
    public List<string> LoadWarnings { get; } = new();

    public string? ProjectPath
    {
        get => _projectPath;
        private set => Set(ref _projectPath, value);
    }

    public DirectorScene? CurrentScene
    {
        get => _currentScene;
        set
        {
            if (Set(ref _currentScene, value)) CurrentSceneChanged?.Invoke();
        }
    }

    public string? MonitorDeviceId
    {
        get => _monitorDeviceId;
        set => Set(ref _monitorDeviceId, value);
    }

    /// <summary>
    /// **录制帧率**（默认 <c>30</c>，合法值 30 / 60）。写进工程文件的键是 <c>recordFps</c>。
    ///
    /// 与 <see cref="StreamFps"/> **互相独立**：录制 30 + 推流 60 是默认组合，
    /// 合成层按 <see cref="TargetFps"/>（= max）出帧，录制器再按自己的 30 帧抽帧。
    /// 非法值在写入时就用 <see cref="OutputRate.Normalize"/> 收敛，读到的永远是合法值。
    /// </summary>
    public int RecordFps
    {
        get => _recordFps;
        set => SetFps(ref _recordFps, value, nameof(RecordFps));
    }

    /// <summary>**推流帧率**（默认 <c>60</c>，合法值 30 / 60）。写进工程文件的键是 <c>streamFps</c>。</summary>
    public int StreamFps
    {
        get => _streamFps;
        set
        {
            bool automaticBitrate = !_streamBitrateKbpsOverride.HasValue;
            SetFps(ref _streamFps, value, nameof(StreamFps));
            if (automaticBitrate) Raise(nameof(StreamBitrateKbps));
        }
    }

    /// <summary>
    /// **录制分辨率高度**（默认 1080，合法值 720 / 1080）。宽度由 16:9 推出（<see cref="OutputRate.WidthForHeight"/>）。
    /// 与合成画布（固定 1920×1080）解耦：不相同时录制器自己缩放。写进工程文件的键是 <c>recordHeight</c>。
    /// </summary>
    public int RecordHeight
    {
        get => _recordHeight;
        set => Set(ref _recordHeight, OutputRate.NormalizeHeight(value));
    }

    /// <summary>**推流分辨率高度**（默认 1080，合法值 720 / 1080）。写进工程文件的键是 <c>streamHeight</c>。</summary>
    public int StreamHeight
    {
        get => _streamHeight;
        set => Set(ref _streamHeight, OutputRate.NormalizeHeight(value));
    }

    /// <summary>
    /// **推流延迟**（1.0.93 新增，单位秒；0 = 不延迟，默认 0；合法区间 0–3599 = 59 分 59 秒）。
    /// 写进工程文件的键是 <c>streamDelaySeconds</c>。
    ///
    /// 语义：点「开始推流」后先把编码好的码流在内存里压住这么久，时间到了才开始往平台送 ——
    /// 观众看到的画面因此比现场晚 X 分 X 秒（解说/导播的"延迟推流"）。实现见
    /// <see cref="Output.FfmpegStreamSink"/>；解析 / 校验 / 格式化统一走 <see cref="StreamDelay"/>。
    /// 越界值在写入时也夹到合法区间，读到的永远是能用的数。
    /// </summary>
    public int StreamDelaySeconds
    {
        get => _streamDelaySeconds;
        set => Set(ref _streamDelaySeconds, StreamDelay.Clamp(value));
    }

    /// <summary>
    /// **推流视频码率的可选手动覆盖**（kbps）。null = 自动按推流帧率推导
    /// （<see cref="OutputRate.VideoBitrateKbps"/>：30fps 6000 / 60fps 12000）。
    /// 写进工程文件的键是 <c>streamBitrateKbps</c>；不写 = 自动。
    /// </summary>
    public int? StreamBitrateKbpsOverride
    {
        get => _streamBitrateKbpsOverride;
        set
        {
            int? normalized = value.HasValue
                ? OutputRate.NormalizeStreamBitrate(value.Value)
                : null;
            if (!Set(ref _streamBitrateKbpsOverride, normalized)) return;
            Raise(nameof(StreamBitrateKbps));
            Raise(nameof(IsStreamBitrateAutomatic));
        }
    }

    /// <summary>当前实际推流码率（kbps）：手动覆盖优先，否则按推流帧率自动推导。</summary>
    [JsonIgnore]
    public int StreamBitrateKbps => _streamBitrateKbpsOverride ?? OutputRate.VideoBitrateKbps(StreamFps);

    /// <summary>当前是否使用自动推流码率。</summary>
    [JsonIgnore]
    public bool IsStreamBitrateAutomatic => !_streamBitrateKbpsOverride.HasValue;

    /// <summary>
    /// **合成（输出）帧率 = max(录制, 推流)**（且 ≥30）—— 派生值，**只读**。
    /// 旧的 <c>TargetFps</c> 语义保留在这里：界面不再直接设置它，而是分别设置
    /// <see cref="RecordFps"/> / <see cref="StreamFps"/>，由这一个属性算出合成层要按多快出帧。
    /// 两个设置里只要有一个变化且 max 跟着变，本属性就会抛 <c>PropertyChanged</c>，
    /// `MainWindow` 据此同步 `OutputHub`（与之前完全同一条订阅路径）。
    /// </summary>
    public int TargetFps => OutputRate.ComposeFps(_recordFps, _streamFps);

    /// <summary>
    /// 写帧率设置：先收敛到 30 / 60，再判断 max 有没有变（变了才补抛 <see cref="TargetFps"/> 的通知），
    /// 最后把采集端的节拍也跟过来（GDI 回退路径按自己的节奏抓帧，不跟就会变成
    /// "60 帧的输出层反复送同一份 30 帧画面"）。
    /// </summary>
    private void SetFps(ref int field, int value, string propertyName)
    {
        int normalized = OutputRate.Normalize(value);
        int composeBefore = TargetFps;
        if (!Set(ref field, normalized, propertyName)) return;

        if (TargetFps != composeBefore) Raise(nameof(TargetFps));
        ApplyCaptureFps();
    }

    /// <summary>把采集端目标帧率同步成当前的合成帧率（= max(录制, 推流)）。</summary>
    private void ApplyCaptureFps()
    {
        int compose = TargetFps;
        foreach (var source in Sources)
        {
            if (source is GdiWindowCaptureSource gdi) gdi.SetTargetFps(compose);
            else if (source is DisplayCaptureSource display) display.SetTargetFps(compose);
        }
    }

    public event Action? SourcesChanged;

    public event Action? CurrentSceneChanged;

    public event Action<VideoSource>? VideoSourceAdded;

    public event Action<VideoSource>? VideoSourceRemoved;

    // ---------------------------------------------------------------- 源管理

    public string UniqueName(string baseName)
    {
        if (Sources.All(s => s.Name != baseName)) return baseName;
        for (int i = 2; i < 1000; i++)
        {
            string candidate = $"{baseName} {i}";
            if (Sources.All(s => s.Name != candidate)) return candidate;
        }

        return baseName + " " + Guid.NewGuid().ToString("N")[..4];
    }

    /// <summary>
    /// 加一个窗口捕捉源。<paramref name="fps"/> 是**采集端**的目标取帧率，与输出帧率分开：
    /// 不传就跟随本工程的 <see cref="TargetFps"/>（"输出多少帧，采集就按多少帧抓"），
    /// 这样 60 帧输出时不会出现"60 帧的壳、30 帧的内容"。
    /// </summary>
    public VideoSource AddWindowCapture(WindowInfo window, WindowCaptureMethod method = WindowCaptureMethod.Auto, int fps = 0)
    {
        string name = UniqueName(ShortName(window.ProcessName));
        var source = WindowCaptureFactory.Create(name, window, method, fps > 0 ? fps : TargetFps);
        RegisterSource(source);
        CurrentScene?.Add(source);
        source.Start();
        VideoSourceAdded?.Invoke(source);
        SourcesChanged?.Invoke();
        return source;
    }

    /// <summary>
    /// 加一个**整屏 / 整块显示器**捕捉源（OBS 的 monitor_capture）：走屏幕 BitBlt，
    /// 与窗口 GDI 回退同一条路；尺寸 = 该显示器的物理分辨率。
    /// </summary>
    public DisplayCaptureSource AddDisplayCapture(DisplayInfo display, int fps = 0)
    {
        string name = UniqueName($"显示器 {display.Index}");
        var source = new DisplayCaptureSource(name, display, fps > 0 ? fps : TargetFps);
        RegisterSource(source);
        CurrentScene?.Add(source);
        source.Start();
        VideoSourceAdded?.Invoke(source);
        SourcesChanged?.Invoke();
        return source;
    }

    /// <summary>
    /// 加一个**本地视频文件**源（OBS 的 ffmpeg_source，1.0.95）。<paramref name="loop"/> = 循环播放，
    /// 否则播完即停；播放选项之后可在行内 ⚙ 里改（<see cref="MediaVideoSource.SetLoop"/>）。
    /// </summary>
    public MediaVideoSource AddMediaVideo(string filePath, bool loop = true)
    {
        string name = UniqueName(MediaName(filePath, "视频"));
        var source = new MediaVideoSource(name, filePath, loop);
        RegisterSource(source);
        CurrentScene?.Add(source);
        source.Start();
        VideoSourceAdded?.Invoke(source);
        SourcesChanged?.Invoke();

        // 2.1.0（用户 m13695）：「视频的音频自动同步到音频流」—— 文件带音轨时顺手配对一路媒体音频。
        SyncMediaAudioFor(source);
        return source;
    }

    /// <summary>
    /// 加一路「媒体音频」源（2.1.0）。正常由视频文件源自动配对创建（<see cref="SyncMediaAudioFor"/>），
    /// 不立即 <c>Start()</c>：播放门控由「列表勾选显示 + 当前被流与控件控制选中」决定。
    /// </summary>
    public MediaAudioSource AddMediaAudio(string filePath, MediaVideoSource? linkedVideo = null, bool loop = true)
    {
        string name = UniqueName(MediaName(filePath, "媒体"));
        var source = new MediaAudioSource(name, filePath, loop)
        {
            LinkedVideoSourceId = linkedVideo?.Id,
        };

        Sources.Add(source);
        Audio.Mixer.Add(source);
        SourcesChanged?.Invoke();
        return source;
    }

    /// <summary>这条视频文件配对的媒体音频源（0 或 1 路）。</summary>
    public IReadOnlyList<MediaAudioSource> MediaAudioSourcesFor(VideoSource video)
        => Sources.OfType<MediaAudioSource>()
            .Where(audio => audio.LinkedVideoSourceId == video.Id)
            .ToList();

    /// <summary>
    /// 按视频文件当前状态同步它的媒体音频源：文件有音轨 → 没有就补一路、有就更新文件/循环方式；
    /// 文件没音轨 → 把配对的那路删掉。换文件（<c>EditMediaSource</c>）后也走这里。
    /// </summary>
    public void SyncMediaAudioFor(MediaVideoSource video)
    {
        List<MediaAudioSource> existing = MediaAudioSourcesFor(video).ToList();

        if (!MediaAudioSource.HasAudioTrack(video.FilePath))
        {
            foreach (var audio in existing) Remove(audio);
            return;
        }

        if (existing.Count == 0)
        {
            AddMediaAudio(video.FilePath, video, video.Loop);
            return;
        }

        foreach (var audio in existing)
        {
            if (!string.Equals(audio.FilePath, video.FilePath, StringComparison.OrdinalIgnoreCase))
                audio.SetFile(video.FilePath);
            audio.SetLoop(video.Loop);
        }
    }

    /// <summary>加一个**本地图片文件**源（OBS 的 image_source，1.0.95）。</summary>
    public ImageFileSource AddMediaImage(string filePath)
    {
        string name = UniqueName(MediaName(filePath, "图片"));
        var source = new ImageFileSource(name, filePath);
        RegisterSource(source);
        CurrentScene?.Add(source);
        source.Start();
        VideoSourceAdded?.Invoke(source);
        SourcesChanged?.Invoke();
        return source;
    }

    /// <summary>媒体源的名字：文件名（不带扩展名），空就退成「视频」/「图片」，再由 UniqueName 去重。</summary>
    private static string MediaName(string filePath, string fallback)
    {
        try
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            return string.IsNullOrWhiteSpace(name) ? fallback : name;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// 2.3.2（方案 B）：加一路独立音频文件源。**不自动 Start** —— 它是“按调用播放”的，
    /// 由 UI / 自动化显式 Play；这样加入音频流本身不会出声。
    /// </summary>
    public AudioFileSource AddAudioFile(string filePath, bool loop = false)
    {
        string name = UniqueName(Path.GetFileNameWithoutExtension(filePath));
        var source = new AudioFileSource(name, filePath, loop);
        Sources.Add(source);
        Audio.Mixer.Add(source);
        SourcesChanged?.Invoke();
        return source;
    }

    public AudioSourceBase AddAudioInput(string? deviceId, string displayName)
    {
        var source = new AudioInputSource(UniqueName(displayName), deviceId);
        RegisterAudioSource(source);
        return source;
    }

    public AudioSourceBase AddAudioOutputLoopback(string? deviceId, string displayName)
    {
        var source = new AudioOutputLoopbackSource(UniqueName(displayName), deviceId);
        RegisterAudioSource(source);
        return source;
    }

    /// <summary>
    /// 手动添加的"应用音频"（控制台里的应用程序音频捕捉）：按**进程名**命名，与窗口捕捉没有关联，
    /// 删视频源不会动它。与"窗口音频 / 联动窗口音频"在混音条上用 <see cref="ApplicationAudioSource.KindText"/> 区分。
    /// </summary>
    public AudioSourceBase AddApplicationAudio(WindowInfo window, WasapiInterop.ProcessLoopbackMode mode = WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree)
    {
        string baseName = ShortName(window.ProcessName);
        var source = new ApplicationAudioSource(UniqueName(baseName), window.ProcessId, window.ProcessName, window.Title, window.ClassName, mode);
        RegisterAudioSource(source);
        return source;
    }

    /// <summary>
    /// 添加"窗口音频"（音频流 ＋ → 窗口音频）：只抓这个窗口所属进程的声音，**不带画面**。
    /// 名字用窗口标题（例如 <c>DeepSeek Harness · 音频</c>），与手动加的"应用音频"一眼能分开。
    /// 与视频源的关联不在这里建立 —— 那是 <see cref="AddLinkedApplicationAudio"/>。
    /// </summary>
    public ApplicationAudioSource AddWindowAudio(WindowInfo window, WasapiInterop.ProcessLoopbackMode mode = WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree)
    {
        var source = new ApplicationAudioSource(UniqueName(WindowAudioName(window)),
            window.ProcessId, window.ProcessName, window.Title, window.ClassName, mode)
        {
            WindowScoped = true,
        };
        RegisterAudioSource(source);
        return source;
    }

    /// <summary>
    /// 给一条**刚添加的窗口捕捉源**配一路自动联动的音频（"添加窗口捕捉时勾了同时捕捉此窗口的音频"）。
    /// 关联模型：只在音频源一侧记 <c>LinkedVideoSourceId = video.Id</c>，不双向存状态；
    /// 删除视频源时 <see cref="Remove"/> 按这个字段查出联动音频并一起删。
    /// 系统不支持进程回环时返回 null（画面照加，音频不加）。
    /// </summary>
    public ApplicationAudioSource? AddLinkedApplicationAudio(VideoSource video, WindowInfo window,
        WasapiInterop.ProcessLoopbackMode mode = WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree)
    {
        if (!Diagnostics.WindowsCapabilities.SupportsProcessLoopback) return null;

        var source = new ApplicationAudioSource(UniqueName(WindowAudioName(window)),
            window.ProcessId, window.ProcessName, window.Title, window.ClassName, mode)
        {
            WindowScoped = true,
            LinkedVideoSourceId = video.Id,
        };
        RegisterAudioSource(source);
        return source;
    }

    /// <summary>这条视频源自动联动出来的音频源（可能 0 或 1 路；按源集合实时查，不另存一份映射）。</summary>
    public IReadOnlyList<ApplicationAudioSource> LinkedAudioSourcesFor(VideoSource video)
        => Sources.OfType<ApplicationAudioSource>()
            .Where(audio => audio.LinkedVideoSourceId == video.Id)
            .ToList();

    /// <summary>窗口音频的显示名：窗口标题（标题为空时退回进程名），不再追加「· 音频」。</summary>
    private static string WindowAudioName(WindowInfo window)
    {
        string title = window.Title?.Trim() ?? string.Empty;
        if (title.Length == 0) title = ShortName(window.ProcessName);
        return title;
    }

    /// <summary>进程名去掉 .exe，够短又认得出来（混音条只有 100 多像素宽）。</summary>
    private static string ShortName(string processName)
        => processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;

    private void RegisterAudioSource(AudioSourceBase source)
    {
        Sources.Add(source);
        Audio.Mixer.Add(source);
        source.Start();
        SourcesChanged?.Invoke();
    }

    private void RegisterSource(DirectorSource source) => Sources.Add(source);

    public void Remove(DirectorSource source)
    {
        // 删除窗口捕捉源时，**自动联动**出来的那路音频一起删；用户手动加的独立音频源不受影响
        // （只认 LinkedVideoSourceId，手动源的该字段为 null）。
        if (source is VideoSource video)
        {
            VideoSourceRemoved?.Invoke(video);
            foreach (var linked in LinkedAudioSourcesFor(video)) Remove(linked);
            foreach (var linkedMedia in MediaAudioSourcesFor(video)) Remove(linkedMedia);
        }

        if (source is AudioSourceBase audio) Audio.Mixer.Remove(audio);

        foreach (var scene in Scenes) scene.Remove(source);
        Sources.Remove(source);
        source.Dispose();
        SourcesChanged?.Invoke();
    }

    public DirectorScene AddScene(string? name = null)
    {
        var scene = new DirectorScene(name ?? UniqueSceneName());
        Scenes.Add(scene);
        SourcesChanged?.Invoke();
        return scene;
    }

    private string UniqueSceneName()
    {
        for (int i = 1; i < 1000; i++)
        {
            string candidate = "场景 " + i;
            if (Scenes.All(s => s.Name != candidate)) return candidate;
        }

        return "场景 " + Guid.NewGuid().ToString("N")[..4];
    }

    public void RemoveScene(DirectorScene scene)
    {
        if (Scenes.Count <= 1) return;   // 至少留一个场景
        Scenes.Remove(scene);
        if (CurrentScene == scene) CurrentScene = Scenes[0];
    }

    // ---------------------------------------------------------------- 保存 / 读取

    public void Save(string path)
    {
        LastSavedScheduleBytes = 0;
        JsonElement? scheduleElement = null;

        // 空赛程**不写这个键**：老工程 / 还没开始填的工程保持原文件形状，不会因为保存一次就多出一个空洞。
        // 非空时复用 MatchScheduleJson 的 DTO / 序列化设置（与「导出赛程」同一个格式）。
        if (!IsScheduleEmpty(Schedule))
        {
            try
            {
                scheduleElement = MatchScheduleJson.ToJsonElement(Schedule);
                LastSavedScheduleBytes = Encoding.UTF8.GetByteCount(scheduleElement.Value.GetRawText());
                if (LastSavedScheduleBytes > ScheduleSizeWarningBytes)
                {
                    LogProjectNote($"工程里的 schedule 段 {LastSavedScheduleBytes / 1024} KB，" +
                                   $"超过提示阈值 {ScheduleSizeWarningBytes / 1024} KB；照常保存（{path}）");
                }
            }
            catch (Exception ex)
            {
                // 赛程序列化失败不拖垮整个工程：其余段照常写，原因进日志。
                LogProjectNote("序列化工程里的 schedule 段失败，已跳过赛程（其它内容照常保存）：" + ex.Message);
            }
        }

        var dto = new ProjectDto
        {
            Version = 1,
            CurrentScene = CurrentScene?.Name,
            MonitorDeviceId = MonitorDeviceId,
            MasterVolumeDb = Audio.Mixer.MasterVolumeDb,
            MasterMuted = Audio.Mixer.MasterMuted,
            TargetFps = TargetFps,          // 派生值（= max(录制, 推流)），写出方便旧工具 / 诊断阅读
            RecordFps = RecordFps,
            StreamFps = StreamFps,
            RecordHeight = RecordHeight,
            StreamHeight = StreamHeight,
            StreamDelaySeconds = StreamDelaySeconds,
            StreamBitrateKbps = StreamBitrateKbpsOverride,
            OpeningCountdownSeconds = OpeningCountdownSeconds,
            LootModeUsed = LootModeUsedLastSession,   // 摸金模式启动提示标记（DTO 键 lootModeUsed）
            LiveControl = LiveControl.ToJsonElement(),
            AudioFlow = AudioFlow.ToJsonElement(),
            PreMatch = PreMatchDto.From(PreMatch),
            Schedule = scheduleElement,
            Overlay = Overlay.ToJsonElement(),
        };

        foreach (var source in Sources)
        {
            var sourceDto = new SourceDto
            {
                Id = source.Id,
                Kind = source.Kind.ObsId(),
                Name = source.Name,
                Enabled = source.Enabled,
            };

            switch (source)
            {
                case WindowCaptureSource window:
                    sourceDto.Settings["windowTitle"] = window.WindowTitle;
                    sourceDto.Settings["windowClass"] = window.WindowClass;
                    sourceDto.Settings["processName"] = window.ProcessName;
                    sourceDto.Settings["processId"] = window.TargetProcessId.ToString();
                    sourceDto.Settings["method"] = "wgc";
                    break;
                case GdiWindowCaptureSource gdi:
                    sourceDto.Settings["windowTitle"] = gdi.WindowTitle;
                    sourceDto.Settings["windowClass"] = gdi.WindowClass;
                    sourceDto.Settings["processName"] = gdi.ProcessName;
                    sourceDto.Settings["processId"] = gdi.TargetProcessId.ToString();
                    sourceDto.Settings["method"] = "bitblt";
                    break;
                case DisplayCaptureSource display:
                    sourceDto.Settings["displayDevice"] = display.Display.DeviceName;
                    sourceDto.Settings["displayIndex"] = display.Display.Index.ToString();
                    sourceDto.Settings["displayBounds"] = $"{display.Display.Bounds.Left},{display.Display.Bounds.Top},{display.Display.Width},{display.Display.Height}";
                    break;
                case MediaVideoSource mediaVideo:
                    sourceDto.Settings["file"] = mediaVideo.FilePath;
                    sourceDto.Settings["loop"] = mediaVideo.Loop ? "true" : "false";
                    break;
                case MediaAudioSource mediaAudio:
                    sourceDto.Settings["file"] = mediaAudio.FilePath;
                    sourceDto.Settings["loop"] = mediaAudio.Loop ? "true" : "false";
                    if (mediaAudio.LinkedVideoSourceId is Guid linkedMediaVideoId)
                        sourceDto.Settings["linkedVideoSourceId"] = linkedMediaVideoId.ToString();
                    break;
                case AudioFileSource audioFile:
                    sourceDto.Settings["file"] = audioFile.FilePath;
                    sourceDto.Settings["loop"] = audioFile.Loop ? "true" : "false";
                    break;
                case ImageFileSource mediaImage:
                    sourceDto.Settings["file"] = mediaImage.FilePath;
                    break;
                case AudioInputSource input:
                    sourceDto.Settings["deviceId"] = input.DeviceId ?? string.Empty;
                    break;
                case AudioOutputLoopbackSource loopback:
                    sourceDto.Settings["deviceId"] = loopback.DeviceId ?? string.Empty;
                    break;
                case ApplicationAudioSource app:
                    sourceDto.Settings["processId"] = app.ProcessId.ToString();
                    sourceDto.Settings["processName"] = app.ProcessName;
                    sourceDto.Settings["windowTitle"] = app.WindowTitle;
                    sourceDto.Settings["windowClass"] = app.WindowClass;
                    sourceDto.Settings["mode"] = app.Mode.ToString();
                    // 联动关系只存在音频源一侧：存视频源的 id（**本次运行**的 Guid，读回时由 Load 重新映射）。
                    if (app.LinkedVideoSourceId is Guid linkedId)
                        sourceDto.Settings["linkedVideoSourceId"] = linkedId.ToString();
                    if (app.WindowScoped) sourceDto.Settings["windowScoped"] = "true";
                    break;
            }

            if (source is AudioSourceBase audioSource)
            {
                sourceDto.VolumeDb = audioSource.VolumeDb;
                sourceDto.Muted = audioSource.Muted;
                sourceDto.Monitoring = (int)audioSource.Monitoring;
            }

            dto.Sources.Add(sourceDto);
        }

        foreach (var scene in Scenes)
        {
            var sceneDto = new SceneDto { Name = scene.Name };
            foreach (var item in scene.Items)
            {
                // 1.0.21：场景项存"画布坐标下的变换矩形"（X/Y/W/H）。不再写 scaleX/scaleY ——
                // 读回时 W/H 齐全就照用，缺字段走"原始尺寸 + 左上角 (0,0)"（见 SourceTransform.FromPersisted）。
                SourceTransform transform = item.Transform;
                sceneDto.Items.Add(new ItemDto
                {
                    SourceId = item.SourceId,
                    Visible = item.Visible,
                    X = transform.X,
                    Y = transform.Y,
                    W = transform.W,
                    H = transform.H,
                    LockAspect = transform.LockAspect,
                });
            }

            dto.Scenes.Add(sceneDto);
        }

        var options = new JsonSerializerOptions { WriteIndented = true };
        string json = JsonSerializer.Serialize(dto, options);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, json);
        ProjectPath = path;
    }

    public static DirectorProject Load(string path) => Load(path, null, null);

    /// <summary>
    /// 读工程文件。**加载顺序固定为 rules → pools → preMatch → schedule**（赛程依赖规则决定卡片结构、
    /// 依赖赛前名单解析选手 ID）；<paramref name="rulesPath"/> / <paramref name="poolsPath"/> 只给自检 /
    /// 测试隔离用，null = <see cref="AppPaths"/> 的默认落点。
    /// </summary>
    public static DirectorProject Load(string path, string? rulesPath, string? poolsPath)
    {
        var project = new DirectorProject();
        project.LoadWarnings.Clear();

        var options = new JsonSerializerOptions { WriteIndented = true };
        string projectText = File.ReadAllText(path);
        ProjectDto dto;
        bool scheduleSyntaxDamaged = false;
        bool overlaySyntaxDamaged = false;
        string scheduleSyntaxNote = string.Empty;
        string overlaySyntaxNote = string.Empty;

        try
        {
            dto = JsonSerializer.Deserialize<ProjectDto>(projectText, options)
                  ?? throw new InvalidDataException("工程文件内容为空");
        }
        catch (JsonException ex)
        {
            // 整份 JSON 只因 schedule / overlay 段语法坏掉而读不动时：把坏段换成 null 再读一次，
            // 让其它段照常加载（两段互不影响；两段都坏时一起剥掉）。
            if (!TryRecoverProject(projectText, options, out dto,
                    out bool strippedSchedule, out bool strippedOverlay))
                throw;

            scheduleSyntaxDamaged = strippedSchedule;
            overlaySyntaxDamaged = strippedOverlay;
            if (strippedSchedule)
                scheduleSyntaxNote = "赛程：工程里的 schedule 段不是合法 JSON，已跳过该段（其它内容照常加载）：" + ex.Message;
            if (strippedOverlay)
                overlaySyntaxNote = "overlay：工程里的 overlay 段不是合法 JSON，已跳过该段并用默认布局（其它内容照常加载）：" + ex.Message;
        }

        // 先规则 / 池子，再 preMatch，最后 schedule —— 顺序是需求里写死的。
        project.LoadGameData(rulesPath, poolsPath);

        project.Scenes.Clear();
        project.ProjectPath = path;

        var windows = WindowEnumerator.Enumerate();
        var byId = new Dictionary<Guid, DirectorSource>();
        var loaded = new List<(SourceDto Dto, DirectorSource Source)>();

        foreach (var sourceDto in dto.Sources)
        {
            try
            {
                DirectorSource? source = sourceDto.Kind switch
                {
                    "window_capture" => ResolveWindow(project, sourceDto, windows),
                    "monitor_capture" => ResolveDisplay(project, sourceDto),
                    "wasapi_input_capture" => new AudioInputSource(sourceDto.Name, Get(sourceDto, "deviceId")),
                    "wasapi_output_capture" => new AudioOutputLoopbackSource(sourceDto.Name, Get(sourceDto, "deviceId")),
                    "wasapi_process_output_capture" => ResolveApplicationAudio(project, sourceDto),
                    "ffmpeg_source" => ResolveMediaVideo(project, sourceDto),
                    "image_source" => ResolveMediaImage(project, sourceDto),
                    "media_audio" => ResolveMediaAudio(project, sourceDto),
                    "audio_file" => ResolveAudioFile(project, sourceDto),
                    _ => null,
                };

                if (source == null)
                {
                    project.LoadWarnings.Add($"无法还原源「{sourceDto.Name}」（{sourceDto.Kind}）");
                    continue;
                }

                source.Enabled = sourceDto.Enabled;
                if (source is AudioSourceBase audio)
                {
                    audio.VolumeDb = sourceDto.VolumeDb;
                    audio.Muted = sourceDto.Muted;
                    audio.Monitoring = (MonitoringType)sourceDto.Monitoring;
                    project.Sources.Add(audio);
                    project.Audio.Mixer.Add(audio);
                    // 独立音频文件是“按调用播放”，读工程时不能自动出声。
                    if (audio is not AudioFileSource) audio.Start();
                }
                else
                {
                    project.Sources.Add(source);
                }

                byId[sourceDto.Id] = source;
                loaded.Add((sourceDto, source));
            }
            catch (Exception ex)
            {
                project.LoadWarnings.Add($"还原源「{sourceDto.Name}」失败：{ex.Message}");
            }
        }

        // 联动音频的 id 重映射：工程文件存的是**上次运行**的视频源 Guid，而本次 Load 出来的是新 Guid。
        // 用 byId（旧 Guid → 新实例）把音频源的 LinkedVideoSourceId 改成本次的视频源 id；
        // 视频源没还原出来（窗口找不到）时清空关联，这路音频退化成独立的"窗口音频"。
        foreach (var (sourceDto, loadedSource) in loaded)
        {
            // 2.1.0：媒体音频也存了「上次运行的视频源 Guid」，同样要重映射到本次的实例。
            if (loadedSource is MediaAudioSource mediaAudioSource)
            {
                if (mediaAudioSource.LinkedVideoSourceId is not Guid oldMediaVideoId) continue;

                mediaAudioSource.LinkedVideoSourceId = byId.TryGetValue(oldMediaVideoId, out var linkedMedia) && linkedMedia is VideoSource
                    ? linkedMedia.Id
                    : null;
                continue;
            }

            if (loadedSource is not ApplicationAudioSource app) continue;

            app.WindowScoped = Get(sourceDto, "windowScoped") == "true" || app.LinkedVideoSourceId != null;
            if (app.LinkedVideoSourceId is not Guid oldVideoId) continue;

            app.LinkedVideoSourceId = byId.TryGetValue(oldVideoId, out var linked) && linked is VideoSource
                ? linked.Id
                : null;
        }

        // 2.1.0：老工程（1.0.95 ~ 2.0.0）的视频文件源没有配对音频 —— 读回时按文件补一路，
        // 让「视频的音频自动进音频流」对老工程同样成立。
        foreach (var mediaVideo in project.Sources.OfType<MediaVideoSource>().ToList())
        {
            if (project.MediaAudioSourcesFor(mediaVideo).Count > 0) continue;
            project.SyncMediaAudioFor(mediaVideo);
        }

        foreach (var sceneDto in dto.Scenes)
        {
            var scene = new DirectorScene(sceneDto.Name);
            foreach (var itemDto in sceneDto.Items)
            {
                if (!byId.TryGetValue(itemDto.SourceId, out var source)) continue;
                var item = scene.Add(source);
                item.Visible = itemDto.Visible;

                // 缺 x/y/w/h（旧工程只存过 x/y/scaleX/scaleY）→ 默认 = 原始尺寸 + 左上角 (0,0)；
                // 四个字段齐全且可用才采用。非法值同样退回默认，老工程不崩。
                var (nativeWidth, nativeHeight) = source is IVideoFrameProvider provider
                    ? provider.NativeSize
                    : (0, 0);
                item.Transform = SourceTransform.FromPersisted(
                    itemDto.X, itemDto.Y, itemDto.W, itemDto.H, itemDto.LockAspect,
                    nativeWidth, nativeHeight,
                    DirectorScene.CanvasWidth, DirectorScene.CanvasHeight);
            }

            project.Scenes.Add(scene);
        }

        if (project.Scenes.Count == 0) project.Scenes.Add(new DirectorScene("主场景"));
        project.CurrentScene = project.Scenes.FirstOrDefault(s => s.Name == dto.CurrentScene) ?? project.Scenes[0];
        project.MonitorDeviceId = dto.MonitorDeviceId;
        project.Audio.Mixer.MasterVolumeDb = dto.MasterVolumeDb;
        project.Audio.Mixer.MasterMuted = dto.MasterMuted;

        // 输出设置（录制 / 推流各自一套）：
        //   缺字段（老工程）→ 保持默认（录制 30 / 推流 60 / 均 1080p），老工程不会崩；
        //   有值就写进模型（模型自己会把非法值夹到 30/60 与 720/1080）。
        // 旧的 targetFps 键**不再作为设置读入**：它现在是派生值（max），新文件仍然写出去给旧读者看。
        if (dto.RecordFps.HasValue) project.RecordFps = dto.RecordFps.Value;
        if (dto.StreamFps.HasValue) project.StreamFps = dto.StreamFps.Value;
        if (dto.RecordHeight.HasValue) project.RecordHeight = dto.RecordHeight.Value;
        if (dto.StreamHeight.HasValue) project.StreamHeight = dto.StreamHeight.Value;

        // 推流延迟（1.0.93）：老工程没有这个键 → 默认 0（不延迟）；有值就按 StreamDelay 夹到 0–3599 秒。
        if (dto.StreamDelaySeconds.HasValue) project.StreamDelaySeconds = dto.StreamDelaySeconds.Value;
        // 推流码率覆盖（新增）：缺字段 = 自动（null），不改变老工程行为。
        project.StreamBitrateKbpsOverride = dto.StreamBitrateKbps;

        // 赛前信息：老工程文件里没有这个字段（dto.PreMatch == null）时保持默认的 2 支空队伍，不报错也不崩
        if (dto.PreMatch != null) dto.PreMatch.ApplyTo(project.PreMatch);

        // 3.3：选图方按 BO 独立保存；老工程只有全局 mapPickTeamIndex 时仍同步所有 BO。
        if (dto.PreMatch?.MapPickTeamByBo != null)
        {
            for (int bo = 1; bo <= 6 && bo <= dto.PreMatch.MapPickTeamByBo.Length; bo++)
                project.Rules.ApplyMapPickTeamToBo(bo, MapBpOwnership.ActorForTeamIndex(project.PreMatch.MapPickTeamForBo(bo)));
        }
        else if (dto.PreMatch?.MapPickTeamIndex.HasValue == true)
        {
            project.Rules.ApplyMapPickTeam(project.PreMatch.MapPickActor);
        }

        // overlay：老工程没有 overlay 键 → 默认布局；有键就恢复（坏数据只影响这一段）。
        // 它排在 schedule 之前恢复：两者完全独立，互不读写对方的状态。
        if (overlaySyntaxDamaged)
        {
            project.LoadWarnings.Add(overlaySyntaxNote);
            LogProjectNote(overlaySyntaxNote);
        }
        else
        {
            project.RestoreOverlay(dto.Overlay);
        }

        // 流与控件控制（1.0.96）：老工程没有这两个键 → 保持默认（开场 / 自动 / 未绑定 / 300 秒）。
        if (dto.OpeningCountdownSeconds is int countdownSeconds)
            project.OpeningCountdownSeconds = countdownSeconds;
        project.RestoreLiveControl(dto.LiveControl);
        project.AudioFlow.Restore(dto.AudioFlow, project.LoadWarnings);

        // 摸金模式（2026-11-01）：老工程没有这个键 → false（从没进过摸金模式）。
        project.LootModeUsedLastSession = dto.LootModeUsed;

        // 赛程：老工程没有 schedule 键 → 保持空赛程；有键就恢复（损坏只影响这一段，不抛异常）。
        // 语法坏掉的那一段在解析阶段已经剥掉，这里只补可读警告（放在最后，状态栏显示的就是它）。
        if (scheduleSyntaxDamaged)
        {
            project.LoadWarnings.Add(scheduleSyntaxNote);
            LogProjectNote(scheduleSyntaxNote);
        }
        else if (dto.Schedule is { } scheduleElement)
        {
            project.RestoreSchedule(scheduleElement);
        }

        foreach (var video in project.Sources.OfType<VideoSource>())
        {
            video.Start();
            project.VideoSourceAdded?.Invoke(video);
        }

        return project;
    }

    /// <summary>
    /// 把工程里的 <c>liveControl</c> 段恢复进**已有的** <see cref="LiveControl"/> 实例。**不抛异常**：
    /// 段缺失 = 默认；坏值 = 逐项回默认 + 可读警告（只影响这一段）。
    /// </summary>
    private void RestoreLiveControl(JsonElement? element)
    {
        if (element == null) return;

        var warnings = new List<string>();
        LiveControl.CopyFrom(element, warnings);
        foreach (string warning in warnings)
        {
            string message = "liveControl：" + warning;
            LoadWarnings.Add(message);
            LogProjectNote(message);
        }
    }

    /// <summary>
    /// 把工程里的 overlay 段恢复进**已有的** <see cref="Overlay"/> 实例。**不抛异常**：
    /// 段缺失 = 默认布局；坏数据 = 默认布局 + 可读警告（只影响 overlay，schedule 照常加载）。
    /// </summary>
    private void RestoreOverlay(JsonElement? element)
    {
        if (element == null) return;

        var warnings = new List<string>();
        Overlay.CopyFrom(element, warnings);
        foreach (string warning in warnings)
        {
            string message = "overlay：" + warning;
            LoadWarnings.Add(message);
            LogProjectNote(message);
        }
    }

    /// <summary>
    /// 把工程里的 schedule 段恢复进**已有的** <see cref="Schedule"/> 实例。**不抛异常**：
    /// 段损坏 → 空赛程 + 可读警告；结构 / 规则 / 名单变化 → 尽量恢复 + 警告（状态栏消费 <see cref="LoadWarnings"/>，
    /// 明细同时写 <c>artifacts\project.log</c>）。
    /// </summary>
    private void RestoreSchedule(JsonElement element)
    {
        LastScheduleRestoredHalves = 0;
        LastScheduleSkippedItems = 0;

        var loaded = MatchScheduleJson.FromJsonElement(element, out var error);
        if (error != null)
        {
            string message = "赛程：工程里的 schedule 段损坏，已按空赛程处理（其它内容照常加载）：" + error;
            LoadWarnings.Add(message);
            LogProjectNote(message);
            return;
        }

        if (IsScheduleEmpty(loaded))
        {
            LogProjectNote("赛程：工程里的 schedule 段是空赛程");
            return;
        }

        var notes = new List<string>();
        int skipped = ReconcileSchedule(loaded, notes);

        Schedule.CopyFrom(loaded);
        Schedule.ApplyRules(Rules, Pools);

        LastScheduleRestoredHalves = Schedule.Halves.Count;
        LastScheduleSkippedItems = skipped;

        int unknownPlayerIds = CountUnknownPlayerIds(Schedule);
        if (unknownPlayerIds > 0)
            notes.Add($"{unknownPlayerIds} 个选手 ID 不在当前赛前名单里（保留原值，界面上会显示为未找到）");

        if (notes.Count == 0)
        {
            LogProjectNote($"赛程：已从工程恢复 {Schedule.Halves.Count} 个半场、" +
                           $"{Schedule.GlobalBans.TotalCount} 条全局禁用");
            return;
        }

        string detail = string.Join("；", notes.Take(4));
        if (notes.Count > 4) detail += $"；…共 {notes.Count} 项提示";
        string summary = $"赛程：恢复 {Schedule.Halves.Count} 个半场、跳过 {skipped} 项" +
                         $"（当前规则 / 赛前名单与保存时不一致）：{detail}";
        LoadWarnings.Add(summary);
        LogProjectNote(summary);
        foreach (var note in notes) LogProjectNote("  · " + note);
    }

    /// <summary>
    /// 赛程 ↔ 当前 rules.json / preMatch 的**最大努力对齐**：
    /// <list type="bullet">
    ///   <item>超出当前赛制用到的 BO 定义 → 跳过整个半场（不清空其余记录）；</item>
    ///   <item>每半场槽位数比当前规则多 → 只保留前 N 个（顺序不变），多出来的逐条跳过；</item>
    ///   <item>加赛标记按当前规则修正；规则没有 BO 定义时**原样保留**，不把它当成"全不匹配"清掉。</item>
    /// </list>
    /// 返回跳过的项数（半场 / 槽位条目 / 地图禁用各算一项）。
    /// </summary>
    private int ReconcileSchedule(MatchSchedule loaded, List<string> notes)
    {
        int skipped = 0;

        if (loaded.BestOf != PreMatch.BestOf)
        {
            notes.Add($"保存的赛制是 BO{loaded.BestOf}，当前赛前信息是 BO{PreMatch.BestOf}；按当前赛制恢复");
            loaded.BestOf = PreMatch.BestOf;
        }

        var usages = Rules.BuildUsage(PreMatch.BestOf);
        if (usages.Count == 0)
        {
            notes.Add($"当前规则没有任何 BO 定义，{loaded.Halves.Count} 个半场原样保留");
            return skipped;
        }

        var usageByGame = usages.ToDictionary(u => u.GameNumber);
        var kept = new List<MatchHalfRecord>();

        foreach (var record in loaded.Halves)
        {
            if (!usageByGame.TryGetValue(record.BoNumber, out var usage))
            {
                skipped++;
                notes.Add($"{record.Title}：超出当前规则可用的 {usages.Count} 局，已跳过");
                continue;
            }

            if (record.IsTiebreak != usage.IsTiebreak)
            {
                notes.Add($"{record.Title}：加赛标记按当前规则改成{(usage.IsTiebreak ? "加赛" : "非加赛")}");
                record.IsTiebreak = usage.IsTiebreak;
            }

            int mapBanLimit = usage.Bo.CountSteps(MatchStepAction.BanMap, record.Half);
            if (record.MapBans.Count > mapBanLimit)
            {
                int extra = record.MapBans.Count - mapBanLimit;
                skipped += extra;
                notes.Add($"{record.Title}：保存 {record.MapBans.Count} 个地图禁用、" +
                          $"当前规则 {mapBanLimit} 个，跳过 {extra} 个");
                record.MapBans.RemoveRange(mapBanLimit, extra);
            }

            skipped += TrimChoices(record, record.Home, usage, notes);
            skipped += TrimChoices(record, record.Away, usage, notes);
            kept.Add(record);
        }

        if (kept.Count != loaded.Halves.Count)
        {
            loaded.Halves.Clear();
            foreach (var record in kept) loaded.Halves.Add(record);
        }

        return skipped;
    }

    /// <summary>把某一队某半场的 ban / pick 截到当前规则的槽位数（保留前 N 个，顺序不变）。</summary>
    private static int TrimChoices(MatchHalfRecord record, MatchTeamHalf side, MatchBoUsage usage, List<string> notes)
    {
        int skipped = 0;
        string team = ReferenceEquals(record.Home, side) ? "队伍1" : "队伍2";

        foreach (var action in new[]
                 {
                     MatchStepAction.BanSur, MatchStepAction.BanHun,
                     MatchStepAction.PickSur, MatchStepAction.PickHun,
                 })
        {
            var list = action.IsCharacterBan() ? side.Bans : side.Picks;
            var group = list.Where(choice => choice.Action == action).ToList();
            int limit = usage.Bo.SumCount(action, record.Half);
            if (group.Count <= limit) continue;

            int extra = group.Count - limit;
            for (int i = limit; i < group.Count; i++) list.Remove(group[i]);
            skipped += extra;
            notes.Add($"{record.Title} {team}：保存「{action.Label()}」{group.Count} 个、" +
                      $"当前规则 {limit} 个，跳过 {extra} 个");
        }

        return skipped;
    }

    /// <summary>
    /// 统计赛程里引用了、但当前赛前名单里找不到的选手 ID 数量（**只统计、不删除** ——
    /// 队伍名单变化时保留原始记录，避免把历史数据吃掉）。
    /// </summary>
    private int CountUnknownPlayerIds(MatchSchedule schedule)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var team in PreMatch.Teams)
        {
            foreach (var player in team.Survivors)
                if (!string.IsNullOrWhiteSpace(player.Name)) known.Add(player.Name.Trim());
            foreach (var player in team.Hunters)
                if (!string.IsNullOrWhiteSpace(player.Name)) known.Add(player.Name.Trim());
        }

        if (known.Count == 0) return 0;   // 没有名单可对：保持沉默，不把 ID 全报成"找不到"

        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in schedule.Halves)
        {
            foreach (string id in record.OnFieldSurvivorIds)
                if (id.Length > 0 && !known.Contains(id)) unknown.Add(id.Trim());
            if (record.OnFieldHunterId.Length > 0 && !known.Contains(record.OnFieldHunterId))
                unknown.Add(record.OnFieldHunterId.Trim());
            foreach (var assignment in record.Assignments)
                if (assignment.PlayerId.Length > 0 && !known.Contains(assignment.PlayerId))
                    unknown.Add(assignment.PlayerId.Trim());
            foreach (var talent in record.Talents)
                if (talent.PlayerId.Length > 0 && !known.Contains(talent.PlayerId))
                    unknown.Add(talent.PlayerId.Trim());
        }

        return unknown.Count;
    }

    /// <summary>
    /// 工程 JSON 整份解析失败时的兜底：依次尝试剥离 schedule / overlay（或两段一起剥），
    /// 只要有一版能解析就采用。这样一段语法坏掉不会拖垮另一段。
    /// </summary>
    private static bool TryRecoverProject(string text, JsonSerializerOptions options, out ProjectDto dto,
        out bool strippedSchedule, out bool strippedOverlay)
    {
        strippedSchedule = false;
        strippedOverlay = false;

        // ① 只剥 schedule
        if (TryStripProperty(text, "schedule", out string noSchedule)
            && TryDeserializeProject(noSchedule, options, out dto))
        {
            strippedSchedule = true;
            return true;
        }

        // ② 只剥 overlay
        if (TryStripProperty(text, "overlay", out string noOverlay)
            && TryDeserializeProject(noOverlay, options, out dto))
        {
            strippedOverlay = true;
            return true;
        }

        // ③ 两段都坏：一起剥掉
        string both = text;
        bool strippedFirst = TryStripProperty(both, "schedule", out both);
        bool strippedSecond = TryStripProperty(both, "overlay", out both);
        if ((strippedFirst || strippedSecond) && TryDeserializeProject(both, options, out dto))
        {
            strippedSchedule = strippedFirst;
            strippedOverlay = strippedSecond;
            return true;
        }

        dto = null!;
        return false;
    }

    private static bool TryDeserializeProject(string text, JsonSerializerOptions options, out ProjectDto dto)
    {
        try
        {
            dto = JsonSerializer.Deserialize<ProjectDto>(text, options)
                  ?? throw new InvalidDataException("工程文件内容为空");
            return true;
        }
        catch (JsonException)
        {
            dto = null!;
            return false;
        }
        catch (InvalidDataException)
        {
            dto = null!;
            return false;
        }
    }

    /// <summary>
    /// 从工程 JSON 文本里把**顶层**指定段的值换成 <c>null</c>，其余字符原样保留。
    /// 只在整份 JSON 因该段语法坏掉而解析失败时兜底用：这样其它段还能照常读。
    /// 扫描只跳过字符串与成对括号；段本身仍然不是合法 JSON 也没关系（它会被整段换掉）。
    /// 找不到 / 值不闭合 / 顶层结构异常时返回 false（调用方保留原始异常）。
    /// </summary>
    private static bool TryStripProperty(string json, string propertyName, out string repaired)
    {
        repaired = json;

        int i = SkipJsonWhitespace(json, 0);
        if (i >= json.Length || json[i] != '{') return false;
        i++;

        while (i < json.Length)
        {
            i = SkipJsonWhitespace(json, i);
            if (i >= json.Length) return false;
            if (json[i] == '}') return false;
            if (json[i] != '"' || !TrySkipJsonString(json, ref i, out string name)) return false;

            i = SkipJsonWhitespace(json, i);
            if (i >= json.Length || json[i] != ':') return false;
            i = SkipJsonWhitespace(json, i + 1);

            int valueStart = i;
            if (!TrySkipJsonValue(json, ref i)) return false;

            if (string.Equals(name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                repaired = json[..valueStart] + "null" + json[i..];
                return true;
            }

            i = SkipJsonWhitespace(json, i);
            if (i < json.Length && json[i] == ',')
            {
                i++;
                continue;
            }

            return false;
        }

        return false;
    }

    private static int SkipJsonWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        return index;
    }

    /// <summary>跳过一个 JSON 字符串；<paramref name="value"/> 保留转义原文（只用于比较顶层键名）。</summary>
    private static bool TrySkipJsonString(string text, ref int index, out string value)
    {
        value = string.Empty;
        int start = index;
        if (start >= text.Length || text[start] != '"') return false;

        int i = start + 1;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                value = text[(start + 1)..i];
                index = i + 1;
                return true;
            }

            i++;
        }

        return false;
    }

    /// <summary>跳过一个 JSON 值（字符串 / 对象 / 数组 / 数字 / true / false / null）。</summary>
    private static bool TrySkipJsonValue(string text, ref int index)
    {
        if (index >= text.Length) return false;
        if (text[index] == '"') return TrySkipJsonString(text, ref index, out _);

        if (text[index] is not ('{' or '['))
        {
            int start = index;
            while (index < text.Length && text[index] is not (',' or '}' or ']')) index++;
            return index > start;
        }

        var closers = new Stack<char>();
        while (index < text.Length)
        {
            char c = text[index];
            if (c == '"')
            {
                if (!TrySkipJsonString(text, ref index, out _)) return false;
                continue;
            }

            if (c == '{') closers.Push('}');
            else if (c == '[') closers.Push(']');
            else if (c == '}' || c == ']')
            {
                if (closers.Count == 0 || closers.Peek() != c) return false;
                closers.Pop();
                index++;
                if (closers.Count == 0) return true;
                continue;
            }

            index++;
        }

        return false;
    }

    /// <summary>
    /// 空赛程 = 没有半场、没有全局禁用、两队也都没有监管辅助特质（2.2.0：只有特质时也必须写 schedule 键）。
    /// 只有队名 / BO 数快照时同样不写 schedule 键。
    /// <para>2026-11-01 摸金模式：**有「当前上场选手」名字时也不算空** —— 摸金数据只存在
    /// <see cref="MatchSchedule.LootPlayerName"/> / <see cref="MatchSchedule.LootPlayerPlatform"/> 上，
    /// 判成空赛程的话这份数据一保存就会丢。</para>
    /// </summary>
    private static bool IsScheduleEmpty(MatchSchedule schedule)
        => schedule.Halves.Count == 0
           && schedule.GlobalBans.TotalCount == 0
           && schedule.TraitForTeam(0) == null
           && schedule.TraitForTeam(1) == null
           && string.IsNullOrWhiteSpace(schedule.LootPlayerName)
           && schedule.LootScore == null;

    /// <summary>工程加载 / 保存的日志（<c>artifacts\project.log</c>；写不了也不影响功能）。</summary>
    private static void LogProjectNote(string message)
    {
        try
        {
            string path = Path.Combine(AppPaths.ArtifactsDirectory, "project.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志不是功能路径，失败不阻断工程保存 / 加载
        }
    }

    private static DirectorSource? ResolveWindow(DirectorProject project, SourceDto dto, IReadOnlyList<WindowInfo> windows)
    {
        string className = Get(dto, "windowClass");
        string processName = Get(dto, "processName");
        string title = Get(dto, "windowTitle");
        uint.TryParse(Get(dto, "processId"), out uint pid);

        var match = windows.FirstOrDefault(w => w.ClassName == className && w.ProcessName == processName && w.Title == title)
                    ?? windows.FirstOrDefault(w => w.ClassName == className && w.ProcessName == processName)
                    ?? windows.FirstOrDefault(w => w.Title == title)
                    ?? windows.FirstOrDefault(w => pid != 0 && w.ProcessId == pid);

        if (match == null)
        {
            project.LoadWarnings.Add($"找不到窗口「{title}」（{processName}），该窗口捕捉源已跳过");
            return null;
        }

        var method = Get(dto, "method") == "bitblt" ? WindowCaptureMethod.BitBlt : WindowCaptureMethod.Auto;
        return WindowCaptureFactory.Create(dto.Name, match, method, project.TargetFps);
    }

    /// <summary>读回显示器捕捉：按设备名 → 序号 → 边界找那块显示器；找不到就跳过并给可读原因。</summary>
    private static DirectorSource? ResolveDisplay(DirectorProject project, SourceDto dto)
    {
        int.TryParse(Get(dto, "displayIndex"), out int index);

        RECT bounds = default;
        string[] parts = Get(dto, "displayBounds").Split(',');
        if (parts.Length == 4
            && int.TryParse(parts[0], out int left) && int.TryParse(parts[1], out int top)
            && int.TryParse(parts[2], out int width) && int.TryParse(parts[3], out int height)
            && width > 0 && height > 0)
        {
            bounds = new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
        }

        var display = DisplayEnumerator.Resolve(Get(dto, "displayDevice"), index, bounds);
        if (display == null)
        {
            project.LoadWarnings.Add($"找不到显示器「{Get(dto, "displayDevice")}」（序号 {index}），该显示器捕捉源已跳过");
            return null;
        }

        return new DisplayCaptureSource(dto.Name, display, project.TargetFps);
    }

    private static DirectorSource? ResolveApplicationAudio(DirectorProject project, SourceDto dto)
    {
        string processName = Get(dto, "processName");
        string title = Get(dto, "windowTitle");
        uint.TryParse(Get(dto, "processId"), out uint pid);

        var match = WindowEnumerator.Enumerate()
            .FirstOrDefault(w => w.ProcessName == processName && w.Title == title)
            ?? WindowEnumerator.Enumerate().FirstOrDefault(w => w.ProcessId == pid);

        if (match == null)
        {
            project.LoadWarnings.Add($"找不到进程「{processName}」（pid {pid}），该应用音频源已跳过");
            return null;
        }

        var mode = Enum.TryParse<WasapiInterop.ProcessLoopbackMode>(Get(dto, "mode"), out var parsed)
            ? parsed
            : WasapiInterop.ProcessLoopbackMode.IncludeTargetProcessTree;

        var source = new ApplicationAudioSource(dto.Name, match.ProcessId, match.ProcessName, match.Title, match.ClassName, mode)
        {
            WindowScoped = Get(dto, "windowScoped") == "true",
        };

        // 先按文件里的旧 Guid 记下关联，Load 最后再用 byId 映射到本次新建的视频源实例。
        if (Guid.TryParse(Get(dto, "linkedVideoSourceId"), out Guid linkedVideoId))
            source.LinkedVideoSourceId = linkedVideoId;

        return source;
    }

    /// <summary>
    /// 读回视频文件源（1.0.95）：文件丢了**不跳过**（否则用户重开工程会莫名少一路源），
    /// 而是保留源、把状态写成「文件不存在」，用户换文件后即可恢复。
    /// </summary>
    private static DirectorSource? ResolveMediaVideo(DirectorProject project, SourceDto dto)
    {
        string file = Get(dto, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            project.LoadWarnings.Add($"视频文件源「{dto.Name}」没有记录文件路径，已跳过");
            return null;
        }

        bool loop = !string.Equals(Get(dto, "loop"), "false", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(file))
            project.LoadWarnings.Add($"视频文件源「{dto.Name}」的文件不存在：{file}（已保留该源，可在设置里重新选择文件）");

        return new MediaVideoSource(dto.Name, file, loop);
    }

    /// <summary>读回图片文件源（1.0.95）：与视频源同样的"文件丢了也保留源"策略。</summary>
    private static DirectorSource? ResolveMediaImage(DirectorProject project, SourceDto dto)
    {
        string file = Get(dto, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            project.LoadWarnings.Add($"图片文件源「{dto.Name}」没有记录文件路径，已跳过");
            return null;
        }

        if (!File.Exists(file))
            project.LoadWarnings.Add($"图片文件源「{dto.Name}」的文件不存在：{file}（已保留该源，可在设置里重新选择文件）");

        return new ImageFileSource(dto.Name, file);
    }

    /// <summary>读回媒体音频源（2.1.0）：与视频源同样的"文件丢了也保留源"策略。</summary>
    /// <summary>读回独立音频文件源：文件丢了也保留，等用户重新选文件 / 点播放时再报错。</summary>
    private static DirectorSource? ResolveAudioFile(DirectorProject project, SourceDto dto)
    {
        string file = Get(dto, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            project.LoadWarnings.Add($"音频文件「{dto.Name}」没有记录文件路径，已跳过");
            return null;
        }

        bool loop = string.Equals(Get(dto, "loop"), "true", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(file))
            project.LoadWarnings.Add($"音频文件「{dto.Name}」的文件不存在：{file}（已保留该源）");
        return new AudioFileSource(dto.Name, file, loop);
    }

    private static DirectorSource? ResolveMediaAudio(DirectorProject project, SourceDto dto)
    {
        string file = Get(dto, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            project.LoadWarnings.Add($"媒体音频「{dto.Name}」没有记录文件路径，已跳过");
            return null;
        }

        bool loop = !string.Equals(Get(dto, "loop"), "false", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(file))
            project.LoadWarnings.Add($"媒体音频「{dto.Name}」的文件不存在：{file}（已保留该源，可在设置里重新选择文件）");

        var source = new MediaAudioSource(dto.Name, file, loop);
        if (Guid.TryParse(Get(dto, "linkedVideoSourceId"), out Guid linkedOldId)) source.LinkedVideoSourceId = linkedOldId;
        return source;
    }

    private static string Get(SourceDto dto, string key)
        => dto.Settings.TryGetValue(key, out var value) ? value : string.Empty;

    /// <summary>工程默认保存位置。</summary>
    public static string DefaultProjectPath => AppPaths.DefaultProjectPath;

    // ---------------------------------------------------------------- DTO

    private sealed class ProjectDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("scenes")] public List<SceneDto> Scenes { get; set; } = new();
        [JsonPropertyName("sources")] public List<SourceDto> Sources { get; set; } = new();
        [JsonPropertyName("currentScene")] public string? CurrentScene { get; set; }
        [JsonPropertyName("monitorDeviceId")] public string? MonitorDeviceId { get; set; }
        [JsonPropertyName("masterVolumeDb")] public double MasterVolumeDb { get; set; }
        [JsonPropertyName("masterMuted")] public bool MasterMuted { get; set; }

        /// <summary>
        /// 录制帧率 / 推流帧率（30 / 60）。**刻意用 <c>int?</c>**：老工程文件里没有这两个键时是 null，
        /// <see cref="DirectorProject.Load"/> 就不去动模型、模型保持默认的 30 / 60 —— 老工程不崩。
        /// 用 <c>int</c> 的话缺失会读成 0，虽然也会被夹成 30，但分不清"缺字段"与"用户显式选了 0"
        /// （与 <see cref="PreMatchDto.BestOf"/> 同一个理由）。
        /// </summary>
        [JsonPropertyName("recordFps")] public int? RecordFps { get; set; }

        [JsonPropertyName("streamFps")] public int? StreamFps { get; set; }

        /// <summary>录制 / 推流分辨率高度（720 / 1080）。同样用 <c>int?</c>，缺字段 = 默认 1080。</summary>
        [JsonPropertyName("recordHeight")] public int? RecordHeight { get; set; }

        [JsonPropertyName("streamHeight")] public int? StreamHeight { get; set; }

        /// <summary>
        /// **推流延迟**（1.0.93 新增，单位秒）。同样用 <c>int?</c>：老工程里没有这个键 =
        /// 保持模型默认的 0（不延迟），不会把"缺字段"读成某个具体值。
        /// </summary>
        [JsonPropertyName("streamDelaySeconds")] public int? StreamDelaySeconds { get; set; }

        /// <summary>推流码率手动覆盖（kbps）；null / 缺键 = 自动按帧率推导。</summary>
        [JsonPropertyName("streamBitrateKbps")] public int? StreamBitrateKbps { get; set; }

        /// <summary>
        /// **派生值**（= max(录制, 推流)）。新文件仍然写出去，方便旧版本 / 外部脚本读到一个"合成帧率"；
        /// 读入时**忽略**它 —— 设置的真身是上面四个键，用派生值反推会丢掉"录制 30 + 推流 60"这种组合。
        /// </summary>
        [JsonPropertyName("targetFps")] public int? TargetFps { get; set; }

        /// <summary>赛前信息（本次新增）。老工程文件里没有这个键 → null → 用默认的 2 支空队伍。</summary>
        [JsonPropertyName("preMatch")] public PreMatchDto? PreMatch { get; set; }

        /// <summary>
        /// **赛程段**（本次新增）。形状 = <see cref="MatchScheduleJson"/> 的 ScheduleDto，与「导出赛程」
        /// 是同一套格式。空赛程时 <see cref="Save"/> 不写这个键（老工程 / 空工程保持原文件形状）；
        /// 老工程没有这个键 → null → 空赛程；键在但内容坏了 → 只影响赛程。
        /// </summary>
        [JsonPropertyName("schedule")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonElement? Schedule { get; set; }

        /// <summary>
        /// overlay 段：8 个图层布局 + previewHidden。老工程没有这个键 → null → 用默认布局；
        /// 键在但内容坏了 → 默认布局 + 可读警告（只影响 overlay，不影响 schedule）。
        /// </summary>
        [JsonPropertyName("overlay")] public JsonElement? Overlay { get; set; }

        /// <summary>
        /// **流与控件控制段**（1.0.96）：当前段 / 段内控件序号 / 自动开关 / 四路流绑定。
        /// 老工程没有这个键 → null → 默认（开场 + 自动 + 未绑定）。
        /// </summary>
        [JsonPropertyName("liveControl")] public JsonElement? LiveControl { get; set; }

        /// <summary>五路音频提示位绑定（3.2.6）；老工程没有 → null → 全不绑定。</summary>
        [JsonPropertyName("audioFlow")] public JsonElement? AudioFlow { get; set; }

        /// <summary>开场倒计时秒数（1.0.96；老工程没有这个键 → null → 默认 300 秒）。</summary>
        [JsonPropertyName("openingCountdownSeconds")] public int? OpeningCountdownSeconds { get; set; }

        /// <summary>
        /// **上次进入过摸金模式**（2026-11-01）。缺键（老工程 / 从没进过摸金模式）= false；
        /// 显式写 <c>true</c> 时界面在下次启动提示"普通数据已被清空"。
        /// </summary>
        [JsonPropertyName("lootModeUsed")] public bool LootModeUsed { get; set; }
    }

    // ---------------------------------------------------------------- 赛前信息 DTO
    // 与 Core/PreMatchInfo.cs 的模型一一对应。工程文件里写出去的形状：
    //   "preMatch": { "bestOf": 3, "mapPickTeamIndex": 0,
    //                 "teams": [ { "name", "themeColor", "imageUri",
    //                             "survivors": [ { "Name", "OnFieldOrder", "IsOnField" } ],
    //                             "hunters":   [ … ] } ] }
    // （队伍级是小驼峰以避免与 neo-bpsys 的 TeamName 撞名；成员级直接用 neo-bpsys 的字段名。）
    //
    // **读进来时还兼容 neo-bpsys-wpf 的队伍 JSON 字段名**（TeamName / SurMemberList / HunMemberList /
    // ImageUri / Camp / IsOnField），所以同一个工程文件里既能放本程序的写法，也能直接粘一份
    // neo-bpsys 的队伍对象进来。字段对应表见 Core/PreMatchInfo.cs 的 PreMatchTeamJson。
    //
    // ⚠️ 踩过的坑：**不要给成员 DTO 的属性加 [JsonPropertyName("name")] 这类小写别名**。
    // 一旦加了，System.Text.Json 就只认那个名字（大小写不敏感匹配被替换掉），
    // neo-bpsys 的 "Name" / "IsOnField" 会静默读不进来 —— 表现是"导入后所有人都不上场"。

    private sealed class PreMatchDto
    {
        /// <summary>
        /// BO 数（BO1 / BO3 / BO5）。**这里刻意用 <c>int?</c>**：老工程文件里没有 <c>bestOf</c> 这个键时它是 null，
        /// <see cref="ApplyTo"/> 就不去动模型、模型保持默认的 3。
        /// （用 <c>int</c> 的话缺失会读成 0，被模型夹成 BO1 —— 那就把老工程文件的赛制悄悄改错了。）
        /// </summary>
        [JsonPropertyName("bestOf")] public int? BestOf { get; set; }

        /// <summary>
        /// **地图选图方**（1.0.65）：<c>0</c> = 队伍1、<c>1</c> = 队伍2。同样用 <c>int?</c>：
        /// 老工程文件里没有这个键时是 null —— 模型保持默认的 0（队伍1），而且**不去同步 rules.json**
        /// （老工程里逐 BO 的手改归属原样保留）。
        /// </summary>
        [JsonPropertyName("mapPickTeamIndex")] public int? MapPickTeamIndex { get; set; }

        /// <summary>每个 BO 的地图选图方（-1 = 跟随 mapPickTeamIndex）；老工程缺省为空。</summary>
        [JsonPropertyName("mapPickTeamByBo")] public int[]? MapPickTeamByBo { get; set; }

        /// <summary>每个 BO 的上半场求生方（-1 = 按 BO 奇偶默认）；老工程缺省为空。</summary>
        [JsonPropertyName("survivorTeamByBo")] public int[]? SurvivorTeamByBo { get; set; }

        // 老工程文件里的 homeIndex 键**不再映射到任何属性**：System.Text.Json 默认忽略未知键，
        // 所以读入不崩、不迁移、不报错；写回时也不会再写 homeIndex（用户 2026-10-20 确认移除主场）。

        [JsonPropertyName("teams")] public List<PreMatchTeamDto> Teams { get; set; } = new();

        public static PreMatchDto From(PreMatchInfo info)
        {
            var dto = new PreMatchDto
            {
                BestOf = info.BestOf,
                MapPickTeamIndex = info.MapPickTeamIndex,
                MapPickTeamByBo = Enumerable.Range(1, 6).Select(info.MapPickTeamForBo).ToArray(),
                SurvivorTeamByBo = Enumerable.Range(1, 6).Select(info.SurvivorTeamForBo).ToArray(),
            };
            foreach (var team in info.Teams) dto.Teams.Add(PreMatchTeamDto.From(team));
            return dto;
        }

        /// <summary>把 DTO 写回模型。任何一项缺失都退回默认值，不抛异常。</summary>
        public void ApplyTo(PreMatchInfo info)
        {
            // BO 数：文件里有就用文件里的（模型自己会把 0 / 2 / 7 这类非法值夹到最近的合法值），
            // 没有就保持模型默认的 3 —— 老工程文件因此完全不受影响。
            if (BestOf.HasValue) info.BestOf = BestOf.Value;

            // 地图选图方（1.0.65）：文件里有就用（模型自己夹到 0 / 1），没有就保持默认的队伍1。
            if (MapPickTeamIndex.HasValue) info.MapPickTeamIndex = MapPickTeamIndex.Value;

            if (MapPickTeamByBo != null)
            {
                for (int bo = 1; bo <= 6 && bo <= MapPickTeamByBo.Length; bo++)
                    info.SetMapPickTeamForBo(bo, MapPickTeamByBo[bo - 1]);
            }
            if (SurvivorTeamByBo != null)
            {
                for (int bo = 1; bo <= 6 && bo <= SurvivorTeamByBo.Length; bo++)
                    info.SetSurvivorTeamForBo(bo, SurvivorTeamByBo[bo - 1]);
            }


            for (int i = 0; i < info.Teams.Count; i++)
            {
                var target = info.Teams[i];
                target.ResetRoster();
                if (i >= Teams.Count) continue;   // 缺的就保持默认空队伍

                var source = Teams[i];
                target.Name = source.ResolvedName;
                target.ImageUri = source.ImageUri;
                if (!string.IsNullOrWhiteSpace(source.ThemeColor)) target.ThemeColor = source.ThemeColor;

                bool surHasOrder = ApplyMembers(target.Survivors, source.ResolvedSurvivors, PlayerCamp.Sur);
                bool hunHasOrder = ApplyMembers(target.Hunters, source.ResolvedHunters, PlayerCamp.Hun);

                // 有明确序号就按它压紧成 1..N（防手改文件留下空洞）；
                // 只有 isOnField 没有序号时（neo-bpsys 风格）退化成"按出现顺序补 1..N"，
                // 这与 neo-bpsys 自己在 MemberOnField 里按空位顺序填的语义一致。
                if (surHasOrder) RenumberByStoredOrder(target, PlayerCamp.Sur);
                else target.RenumberOnField(PlayerCamp.Sur);

                if (hunHasOrder) RenumberByStoredOrder(target, PlayerCamp.Hun);
                else target.RenumberOnField(PlayerCamp.Hun);
            }
        }

        /// <summary>按文件里存的序号排序后重新编号，得到连续的上场序号 1..N。</summary>
        private static void RenumberByStoredOrder(PreMatchTeam team, PlayerCamp camp)
        {
            var list = camp == PlayerCamp.Sur ? team.Survivors : team.Hunters;
            var onField = list.Where(p => p.OnFieldOrder > 0).OrderBy(p => p.OnFieldOrder).ToList();
            int order = 0;
            foreach (var player in onField) player.OnFieldOrder = ++order;
        }

        /// <summary>把成员写进模型；返回"文件里是否带了明确的序号"。</summary>
        private static bool ApplyMembers(
            System.Collections.ObjectModel.ObservableCollection<PreMatchPlayer> target,
            List<PreMatchMemberDto>? source,
            PlayerCamp camp)
        {
            if (source == null || source.Count == 0) return false;

            target.Clear();
            bool hasExplicitOrder = false;
            foreach (var member in source)
            {
                if (member.OnFieldOrder.HasValue) hasExplicitOrder = true;
                target.Add(new PreMatchPlayer
                {
                    Name = member.Name ?? string.Empty,
                    Camp = camp,
                    ImageUri = member.ImageUri,
                    OnFieldOrder = member.OnFieldOrder ?? (member.IsOnField ? 1 : 0),
                });
            }

            return hasExplicitOrder;
        }
    }

    private sealed class PreMatchTeamDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("themeColor")] public string? ThemeColor { get; set; }
        [JsonPropertyName("imageUri")] public string? ImageUri { get; set; }
        [JsonPropertyName("survivors")] public List<PreMatchMemberDto> Survivors { get; set; } = new();
        [JsonPropertyName("hunters")] public List<PreMatchMemberDto> Hunters { get; set; } = new();

        // -------- neo-bpsys-wpf 队伍 JSON 的备选字段名（**只接收，不写出**） --------
        // 注意：这里不能用 [JsonIgnore] —— 它会连**反序列化**一起关掉（实测：加了之后 neo 风格的文件读不进来）。
        // 用 JsonIgnoreCondition.WhenWritingNull 才能做到"读得进来、但本项目自己的文件里不写这些别名"。

        /// <summary>neo-bpsys <c>TeamJsonMaker.Team.TeamName</c>。</summary>
        [JsonPropertyName("TeamName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? NeoTeamName { get; set; }

        /// <summary>neo-bpsys <c>Team.SurMemberList</c>。</summary>
        [JsonPropertyName("SurMemberList")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<PreMatchMemberDto>? NeoSurvivors { get; set; }

        /// <summary>neo-bpsys <c>Team.HunMemberList</c>。</summary>
        [JsonPropertyName("HunMemberList")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<PreMatchMemberDto>? NeoHunters { get; set; }

        [JsonIgnore] public string ResolvedName => string.IsNullOrWhiteSpace(Name) ? NeoTeamName ?? string.Empty : Name;

        [JsonIgnore] public List<PreMatchMemberDto> ResolvedSurvivors
            => Survivors.Count > 0 ? Survivors : NeoSurvivors ?? new List<PreMatchMemberDto>();

        [JsonIgnore] public List<PreMatchMemberDto> ResolvedHunters
            => Hunters.Count > 0 ? Hunters : NeoHunters ?? new List<PreMatchMemberDto>();

        public static PreMatchTeamDto From(PreMatchTeam team) => new()
        {
            Name = team.Name,
            ThemeColor = team.ThemeColor,
            ImageUri = team.ImageUri,
            Survivors = team.Survivors.Select(PreMatchMemberDto.From).ToList(),
            Hunters = team.Hunters.Select(PreMatchMemberDto.From).ToList(),
        };
    }

    /// <summary>
    /// 选手 DTO。这里**故意不加 <c>[JsonPropertyName]</c>**：
    /// 加了之后 System.Text.Json 只认那一个名字（大小写不敏感匹配会被替换掉），
    /// 于是 neo-bpsys 的 <c>"Name"</c> / <c>"IsOnField"</c> 反序列化不进来（实测踩到：
    /// 队员姓名读成空串、上场标记读成 false，表现是"导入后所有人都不上场"）。
    /// 不加属性时默认名就是属性名，配合 <c>PropertyNameCaseInsensitive</c> 能同时吃下
    /// 本程序的 camelCase 与 neo-bpsys 的 PascalCase —— 这几个字段名本来就只差大小写。
    /// 代价：写出去的是 PascalCase（<c>Name</c> / <c>OnFieldOrder</c> / <c>IsOnField</c>），
    /// 与 neo-bpsys 的成员字段名完全一致，读回来也靠大小写不敏感匹配，所以往返是稳的。
    /// null 字段（例如定妆照）不写出去。
    /// </summary>
    private sealed class PreMatchMemberDto
    {
        public string? Name { get; set; }

        /// <summary>上场序号：0 或缺失 = 未上场。求生者 1..4，监管者只会有 1。</summary>
        public int? OnFieldOrder { get; set; }

        public bool IsOnField { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ImageUri { get; set; }

        /// <summary>neo-bpsys <c>Member.Camp</c>（本程序按它所在的列表决定阵营，这里只接收、不使用）。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Camp { get; set; }

        public static PreMatchMemberDto From(PreMatchPlayer player) => new()
        {
            Name = player.Name,
            OnFieldOrder = player.OnFieldOrder,
            IsOnField = player.IsOnField,
            ImageUri = player.ImageUri,
        };
    }

    private sealed class SceneDto
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "场景";
        [JsonPropertyName("items")] public List<ItemDto> Items { get; set; } = new();
    }

    private sealed class ItemDto
    {
        [JsonPropertyName("sourceId")] public Guid SourceId { get; set; }
        [JsonPropertyName("visible")] public bool Visible { get; set; } = true;

        // 1.0.21：变换矩形（画布坐标）。用可空类型才能分辨"没写"和"写了 0" ——
        // 缺字段 = 旧工程 / 新工程被手工删了键 → 走原始尺寸 + 左上角 (0,0)（SourceTransform.FromPersisted）。
        [JsonPropertyName("x")] public double? X { get; set; }
        [JsonPropertyName("y")] public double? Y { get; set; }
        [JsonPropertyName("w")] public double? W { get; set; }
        [JsonPropertyName("h")] public double? H { get; set; }
        [JsonPropertyName("lockAspect")] public bool LockAspect { get; set; }
    }

    private sealed class SourceDto
    {
        [JsonPropertyName("id")] public Guid Id { get; set; }
        [JsonPropertyName("kind")] public string Kind { get; set; } = string.Empty;
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("settings")] public Dictionary<string, string> Settings { get; set; } = new();
        [JsonPropertyName("volumeDb")] public double VolumeDb { get; set; }
        [JsonPropertyName("muted")] public bool Muted { get; set; }
        [JsonPropertyName("monitoring")] public int Monitoring { get; set; } = (int)MonitoringType.MonitorAndOutput;
    }
}

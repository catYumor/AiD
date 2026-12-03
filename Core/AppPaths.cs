using System.IO;

namespace EsportsDirector.Core;

/// <summary>
/// 数据目录的来源。决定数据落在哪里，也决定**是否允许读写 %APPDATA%**：
/// 便携模式（<see cref="Portable"/>）与 <c>--data</c>（<see cref="Explicit"/>）都只认程序目录 /
/// 显式目录，绝不碰 <c>%APPDATA%</c>（包括不执行旧目录迁移）。
/// </summary>
public enum DataDirectorySource
{
    /// <summary><c>%APPDATA%\AiD</c>（老用户 / 非便携，默认行为）。</summary>
    AppData,

    /// <summary>程序所在目录下的 <c>data\</c>（便携模式）。</summary>
    Portable,

    /// <summary>命令行 <c>--data &lt;目录&gt;</c> 显式指定（自检 / 测试用）。</summary>
    Explicit,
}

/// <summary><see cref="AppPaths.EnsureDefaultDataFiles"/> 的结果（失败不抛异常，只记账）。</summary>
public sealed record DataDefaultsResult(
    string Directory,
    bool CreatedDirectory,
    IReadOnlyList<string> CreatedFiles,
    IReadOnlyList<string> Errors)
{
    /// <summary>目录在、两个默认文件也都在（或本来就有）。</summary>
    public bool Ok => Errors.Count == 0;

    /// <summary>一行可读描述（写日志 / 状态栏用）。</summary>
    public string Describe()
    {
        var parts = new List<string> { Directory };
        if (CreatedDirectory) parts.Add("已创建目录");
        if (CreatedFiles.Count > 0) parts.Add("已生成 " + string.Join(" / ", CreatedFiles));
        if (Errors.Count > 0) parts.Add("失败：" + string.Join("；", Errors));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// 程序用到的路径，集中一处，方便"换机器/换目录/单文件发布"三种形态都能正确解析。
///
/// 关键点：单文件发布（PublishSingleFile）时 AppContext.BaseDirectory 可能指向解包用的临时目录，
/// 而 Environment.ProcessPath 永远是真正的 exe 路径，所以基准目录以它为准。
///
/// **数据目录解析顺序（1.0.20 起）**：
///   1) <c>--data &lt;目录&gt;</c>：显式指定（自检 / 测试用）；
///   2) <c>--portable</c>：强制用 <see cref="BaseDirectory"/> 下的 <c>data\</c>（不存在也用它并创建）；
///   3) <c>&lt;exe 目录&gt;\data\</c> 存在，且里面有 <c>pools.json</c> / <c>rules.json</c> / <c>portable.txt</c>
///      之一 → 便携模式，用它；
///   4) 否则回落到 <c>%APPDATA%\AiD</c>（与旧版本完全一致）。
///
/// 便携模式不读写 <c>%APPDATA%</c>（见 <see cref="ShouldMigrateLegacyData"/>），
/// <c>record\</c> / <c>artifacts\</c> / <c>schedule\</c> **仍然固定在 exe 同目录**，不放进 data\。
/// </summary>
public static class AppPaths
{
    static AppPaths()
    {
        try
        {
            BaseDirectory = ResolveBaseDirectory();
            ReadCommandLineSwitches(out bool forcePortable, out string? explicitDataDirectory);
            (DataDirectory, DataSource, DataDirectoryReason) =
                ResolveDataDirectory(BaseDirectory, explicitDataDirectory, forcePortable);
        }
        catch
        {
            // 极端情况下（路径非法 / 命令行读不出来）也要能启动：回落老行为。
            BaseDirectory = AppContext.BaseDirectory;
            DataDirectory = AppDataDirectory;
            DataSource = DataDirectorySource.AppData;
            DataDirectoryReason = "路径解析失败，回落 AppData";
        }
    }

    /// <summary>程序所在目录（exe 所在处）。</summary>
    public static string BaseDirectory { get; }

    /// <summary>
    /// 程序数据的落点。默认 <c>%APPDATA%\AiD</c>；exe 同目录有合格的 <c>data\</c> 时是它（便携）；
    /// 也可以用 <c>--data</c> / <c>--portable</c> 强制。见类注释里的解析顺序。
    /// </summary>
    public static string DataDirectory { get; }

    /// <summary>当前数据目录的来源（决定是否碰 %APPDATA%）。</summary>
    public static DataDirectorySource DataSource { get; }

    /// <summary>为什么落到这个目录（可读，写日志用）。</summary>
    public static string DataDirectoryReason { get; }

    /// <summary>是否便携模式（数据在 exe 同目录 data\）。</summary>
    public static bool IsPortable => DataSource == DataDirectorySource.Portable;

    /// <summary>是否使用 %APPDATA%\AiD（老行为；只有这一种模式会做旧目录迁移）。</summary>
    public static bool UsesAppData => DataSource == DataDirectorySource.AppData;

    /// <summary>状态栏 / 日志里的来源文字：便携 / AppData / 指定。</summary>
    public static string DataSourceText => DataSource switch
    {
        DataDirectorySource.Portable => "便携",
        DataDirectorySource.Explicit => "指定",
        _ => "AppData",
    };

    /// <summary>启动时写进状态栏 / 日志的一句话：<c>数据目录：&lt;路径&gt;（便携）</c>。</summary>
    public static string DataDirectorySummary => $"数据目录：{DataDirectory}（{DataSourceText}）";

    /// <summary>
    /// 是否执行 <c>%APPDATA%\EsportsDirector → %APPDATA%\AiD</c> 的旧目录迁移。
    /// **只有 AppData 模式才做**：便携 / <c>--data</c> 一律跳过，避免污染用户漫游目录。
    /// </summary>
    public static bool ShouldMigrateLegacyData => ShouldMigrateLegacyDataFor(DataSource);

    /// <summary>同上，按来源判断（自检用纯函数，不依赖当前进程）。</summary>
    public static bool ShouldMigrateLegacyDataFor(DataDirectorySource source)
        => source == DataDirectorySource.AppData;

    /// <summary>
    /// 纯解析函数（不读当前进程状态，自检直接调用）：
    /// 显式 <paramref name="explicitDataDirectory"/> 优先；否则 <paramref name="forcePortable"/> 强制 data\；
    /// 否则看 <c>&lt;baseDirectory&gt;\data\</c> 是否是便携目录；最后回落 %APPDATA%\AiD。
    /// </summary>
    public static (string Directory, DataDirectorySource Source, string Reason) ResolveDataDirectory(
        string baseDirectory,
        string? explicitDataDirectory,
        bool forcePortable)
    {
        if (!string.IsNullOrWhiteSpace(explicitDataDirectory))
        {
            string? normalized = NormalizeDirectory(baseDirectory, explicitDataDirectory);
            if (normalized != null)
                return (normalized, DataDirectorySource.Explicit, "--data 指定");
        }

        string portableDirectory = Path.Combine(baseDirectory, "data");
        if (forcePortable)
            return (portableDirectory, DataDirectorySource.Portable, "--portable 强制使用 data 目录（不存在也会创建）");

        if (TryDescribePortableData(portableDirectory, out string? reason))
            return (portableDirectory, DataDirectorySource.Portable, reason!);

        return (AppDataDirectory, DataDirectorySource.AppData,
            Directory.Exists(portableDirectory)
                ? "data 目录里没有 pools.json / rules.json / portable.txt"
                : "没有 data 目录");
    }

    /// <summary>某个目录是否算"便携数据目录"（有 portable.txt，或有 pools.json / rules.json）。</summary>
    public static bool IsPortableDataDirectory(string directory)
        => TryDescribePortableData(directory, out _);

    /// <summary>
    /// 便携 / <c>--data</c> 模式首次运行时补齐默认数据文件：
    /// 缺 <c>pools.json</c> 就按 <see cref="GamePools.CreateDefault"/> 生成，
    /// 缺 <c>rules.json</c> 就按 <see cref="MatchRuleSet.CreateDefault"/> 生成。
    /// **只写 <paramref name="directory"/>，绝不写 %APPDATA%**；任何失败都记进返回值，不抛异常。
    /// 注意：这是"目录解析"的配套初始化，AppData 模式**不会**调用它（保持老行为：首次运行不落盘）。
    /// </summary>
    public static DataDefaultsResult EnsureDefaultDataFiles(string directory)
    {
        var created = new List<string>();
        var errors = new List<string>();
        bool createdDirectory = false;

        try
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                createdDirectory = true;
            }
        }
        catch (Exception ex)
        {
            errors.Add($"创建数据目录失败：{ex.Message}");
            return new DataDefaultsResult(directory, false, created, errors);
        }

        string poolsPath = Path.Combine(directory, MatchPoolsFile.DefaultFileName);
        if (!File.Exists(poolsPath))
        {
            if (MatchPoolsFile.Save(GamePools.CreateDefault(), poolsPath, out string? poolsError))
                created.Add(MatchPoolsFile.DefaultFileName);
            else
                errors.Add(poolsError ?? $"写 {MatchPoolsFile.DefaultFileName} 失败");
        }

        string rulesPath = Path.Combine(directory, MatchRulesFile.DefaultFileName);
        if (!File.Exists(rulesPath))
        {
            if (MatchRulesFile.Save(MatchRuleSet.CreateDefault(), rulesPath, out string? rulesError))
                created.Add(MatchRulesFile.DefaultFileName);
            else
                errors.Add(rulesError ?? $"写 {MatchRulesFile.DefaultFileName} 失败");
        }

        return new DataDefaultsResult(directory, createdDirectory, created, errors);
    }

    /// <summary>自检日志、截图、诊断包等散件的默认落点（**始终在 exe 同目录**，不随便携数据目录走）。</summary>
    public static string ArtifactsDirectory => Path.Combine(BaseDirectory, "artifacts");

    /// <summary>
    /// 录制文件的落点：程序所在目录下的 <c>record</c> 子目录（<see cref="EnsureRecordingDirectory"/> 会按需创建）。
    /// 与 <see cref="ArtifactsDirectory"/> 分开是有意的：artifacts 是排查用的散件，record 是用户的成品文件。
    /// 放在程序目录（而不是"视频"库）是为了保持这个程序的绿色可迁移特性 —— 整个文件夹拷走即可。
    /// **便携模式下也不放进 data\**：录制成品是用户文件，不是程序数据。
    /// </summary>
    public static string RecordingDirectory => Path.Combine(BaseDirectory, "record");

    /// <summary>确保录制目录存在并返回它。目录创建失败时抛出（调用方负责提示用户）。</summary>
    public static string EnsureRecordingDirectory()
    {
        string directory = RecordingDirectory;
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>工程文件默认位置（数据目录下的 <c>project.json</c>）。</summary>
    public static string DefaultProjectPath => Path.Combine(DataDirectory, "project.json");

    /// <summary>
    /// **赛制规则**的默认位置（<see cref="MatchRulesFile"/> 用它）：
    /// 数据目录下的 <c>rules.json</c>（AppData 模式即 <c>%APPDATA%\AiD\rules.json</c>）——
    /// 独立于 <c>project.json</c>，改规则不会动到工程文件。
    /// 1.0.17 起这里**只放规则**；角色 / 地图池拆到 <see cref="GamePoolsPath"/>。
    /// </summary>
    public static string GameRulesPath => Path.Combine(DataDirectory, MatchRulesFile.DefaultFileName);

    /// <summary>
    /// **角色 / 地图池**的默认位置（<see cref="MatchPoolsFile"/> 用它）：
    /// 数据目录下的 <c>pools.json</c>。与 <see cref="GameRulesPath"/> 完全独立读写：
    /// 一个文件坏了不会影响另一个。
    /// </summary>
    public static string GamePoolsPath => Path.Combine(DataDirectory, MatchPoolsFile.DefaultFileName);

    /// <summary>图片落点的文件夹名（池子里的相对路径以它为第一段）。</summary>
    public const string ImageFolderName = "images";

    /// <summary>
    /// 角色 / 地图图片的落点：数据目录下的 <c>images\</c>（与 rules.json / pools.json 同一个数据目录）。
    ///
    /// 「游戏信息编辑」里的「选择图片」会把用户选的文件**复制**到这里，文件名 = 条目的稳定 id + 原扩展名，
    /// 池子里存的是**这个副本相对数据目录的路径**（<c>images\...</c>）。为什么不直接存用户的原路径：
    /// 原文件随时可能被移走 / 删掉 / 换机器后不存在（用户明确要求"不要把用户的原始路径直接存进去"）。
    /// 副本与 rules.json / pools.json 同处一个目录，所以"拷贝数据目录就带走了全部规则、池子与图片"。
    /// </summary>
    public static string ImageDirectory => Path.Combine(DataDirectory, ImageFolderName);

    /// <summary>确保图片目录存在并返回它（创建失败会抛给调用方，界面把原因写进状态栏）。</summary>
    public static string EnsureImageDirectory()
    {
        string directory = ImageDirectory;
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// overlay 自定义图片（非核心层背景图 / 自定义装饰层图片）的**产品落点**：
    /// 数据目录下的 <c>overlay\images\</c>。文件名 = <c>&lt;kind&gt;-&lt;8位hash&gt;.&lt;ext&gt;</c>，
    /// 工程里存的是**相对数据目录**的路径（<c>overlay\images\…</c>），见 <see cref="OverlayImages"/>。
    /// 便携模式下它跟着 <c>data\</c> 走（与 rules.json / pools.json 同一个数据目录）。
    /// </summary>
    public static string ProductOverlayImageDirectory => Path.Combine(DataDirectory, "overlay", "images");

    /// <summary>
    /// overlay 自定义图片的**实际落点**：正常运行时 = <see cref="ProductOverlayImageDirectory"/>。
    /// <c>--selftest</c> 期间由 <see cref="RedirectOverlayImageDirectoryForTests"/> 临时改到自检自己的
    /// 临时目录：自检进程可能以 Low 完整性运行（构建产物目录带 Low 标签），写不了 Medium 的
    /// <c>%APPDATA%</c>；也不该把测试图片写进用户真实的 <c>%APPDATA%\AiD\overlay\images</c>。
    /// </summary>
    public static string OverlayImageDirectory => _overlayImageDirectoryOverride ?? ProductOverlayImageDirectory;

    /// <summary>自检专用的临时重定向；产品进程里永远是 null（见 <see cref="RedirectOverlayImageDirectoryForTests"/>）。</summary>
    private static string? _overlayImageDirectoryOverride;

    /// <summary>确保 overlay 图片目录存在并返回它（创建失败会抛给调用方，界面把原因写进状态栏）。</summary>
    public static string EnsureOverlayImageDirectory()
    {
        string directory = OverlayImageDirectory;
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// 把 overlay 图片的**实际落点**临时改到 <paramref name="directory"/>（**只给 --selftest 用**）。
    /// 释放返回的对象后恢复产品路径（<see cref="ProductOverlayImageDirectory"/>）。
    /// 产品代码不该调用它；它只解决"自检不能写用户真实数据目录 / Low 完整性进程写不了 %APPDATA%"。
    /// </summary>
    internal static IDisposable RedirectOverlayImageDirectoryForTests(string directory)
    {
        string full = Path.GetFullPath(directory);
        string? previous = _overlayImageDirectoryOverride;
        _overlayImageDirectoryOverride = full;
        return new RestoreAction(() => _overlayImageDirectoryOverride = previous);
    }

    private sealed class RestoreAction(Action restore) : IDisposable
    {
        private Action? _restore = restore;
        public void Dispose() => Interlocked.Exchange(ref _restore, null)?.Invoke();
    }

    /// <summary>
    /// 把工程里存的**相对数据目录**的路径解析成绝对路径（overlay 图片等随数据目录走的素材）。
    /// 空值、根路径、越出数据目录（<c>..</c>）一律返回 <c>null</c> —— 读工程时不会被指到任意文件。
    /// </summary>
    public static string? ResolveDataRelative(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        try
        {
            string normalized = relativePath.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized)) return null;
            string root = Path.GetFullPath(DataDirectory);
            string full = Path.GetFullPath(Path.Combine(root, normalized));
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 把工程里存的 <c>overlay\images\…</c> 相对路径解析成**实际**绝对路径
    /// （跟随 <see cref="OverlayImageDirectory"/>，所以自检把落点改到临时目录后也能找到图片）。
    /// 不是 <c>overlay\images\</c> 开头 / 越出图片目录 / 非法路径一律返回 <c>null</c>。
    /// </summary>
    public static string? ResolveOverlayImage(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        try
        {
            string normalized = relativePath.Trim().Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized)) return null;

            string prefix = "overlay" + Path.DirectorySeparatorChar + "images" + Path.DirectorySeparatorChar;
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string rest = normalized[prefix.Length..];
            if (rest.Length == 0) return null;

            string root = Path.GetFullPath(OverlayImageDirectory);
            string full = Path.GetFullPath(Path.Combine(root, rest));
            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 赛程导出（JSON / Excel）的落点：程序所在目录下的 <c>schedule</c> 子目录。
    /// 与 <see cref="RecordingDirectory"/> 同理，放在程序目录是为了保持绿色可迁移（整个文件夹拷走即可）；
    /// 与 artifacts 分开是因为那是排查用的散件，这里放的是用户要发出去的成品。
    /// </summary>
    public static string ScheduleDirectory => Path.Combine(BaseDirectory, "schedule");

    /// <summary>确保赛程导出目录存在并返回它。</summary>
    public static string EnsureScheduleDirectory()
    {
        string directory = ScheduleDirectory;
        Directory.CreateDirectory(directory);
        return directory;
    }


    /// <summary>程序版本号（诊断包里要带，方便对比不同机器上的版本）。</summary>
    public static string Version
    {
        get
        {
            var assembly = typeof(AppPaths).Assembly;
            string? informational = assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            if (!string.IsNullOrEmpty(informational))
            {
                int plus = informational.IndexOf('+');   // 去掉源码版本后缀
                return plus > 0 ? informational[..plus] : informational;
            }

            return assembly.GetName().Version?.ToString() ?? "unknown";
        }
    }

    /// <summary>单个文件是否来自单文件发布（诊断包里写出来，便于判断"是不是忘了带依赖"）。</summary>
    public static bool IsSingleFilePublish
    {
        get
        {
            try
            {
                // 单文件发布会把依赖打包进 exe；此时基准目录下不会有自身的 dll
                return !File.Exists(Path.Combine(BaseDirectory, "AiD.dll"));
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>老行为的数据目录：<c>%APPDATA%\AiD</c>。</summary>
    private static string AppDataDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AiD");

    /// <summary>
    /// 便携目录判定：<c>data\</c> 存在且含 <c>portable.txt</c>，或含 <c>pools.json</c> / <c>rules.json</c>。
    /// 只有"目录存在但一个标记都没有"才判否（空 data\ 不算，避免误把空目录当便携）。
    /// </summary>
    private static bool TryDescribePortableData(string directory, out string? reason)
    {
        reason = null;
        try
        {
            if (!Directory.Exists(directory)) return false;

            if (File.Exists(Path.Combine(directory, "portable.txt")))
            {
                reason = "data 目录里有 portable.txt";
                return true;
            }

            if (File.Exists(Path.Combine(directory, MatchPoolsFile.DefaultFileName)))
            {
                reason = "data 目录里有 pools.json";
                return true;
            }

            if (File.Exists(Path.Combine(directory, MatchRulesFile.DefaultFileName)))
            {
                reason = "data 目录里有 rules.json";
                return true;
            }
        }
        catch
        {
            // 读不了目录权限 / IO 错误：按"不是便携"处理，回落 AppData，不阻断启动。
        }

        return false;
    }

    /// <summary>
    /// 从命令行读两个开关：<c>--portable</c>（无值）与 <c>--data &lt;目录&gt;</c>（也接受 <c>--data=目录</c>）。
    /// 只认这两个，别的开关原样留给 <see cref="Diagnostics.SelfTest"/> / 截图模式。
    /// </summary>
    private static void ReadCommandLineSwitches(out bool forcePortable, out string? explicitDataDirectory)
    {
        forcePortable = false;
        explicitDataDirectory = null;

        try
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--portable", StringComparison.OrdinalIgnoreCase))
                {
                    forcePortable = true;
                    continue;
                }

                if (arg.Equals("--data", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        explicitDataDirectory = args[i + 1];
                        i++;
                    }
                    continue;
                }

                if (arg.StartsWith("--data=", StringComparison.OrdinalIgnoreCase))
                    explicitDataDirectory = arg["--data=".Length..];
            }
        }
        catch
        {
            // 读不到命令行就按没有开关处理（回落默认行为）。
        }
    }

    /// <summary>把 <c>--data</c> 的值规整成绝对路径；相对路径以 exe 所在目录为基准（不是当前工作目录）。</summary>
    private static string? NormalizeDirectory(string baseDirectory, string value)
    {
        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(expanded)) return null;
            return Path.IsPathRooted(expanded)
                ? Path.GetFullPath(expanded)
                : Path.GetFullPath(Path.Combine(baseDirectory, expanded));
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveBaseDirectory()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                string? directory = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(directory)) return directory;
            }
        }
        catch
        {
            // 落到下面的兜底
        }

        return AppContext.BaseDirectory;
    }
}
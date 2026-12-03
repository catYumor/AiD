using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsportsDirector.Core;

/// <summary>
/// <c>pools.json</c> 的读写：**只装角色与地图池这份内容数据**
/// （名称 / 稳定 id / 图标相对路径 / 全身立绘相对路径 / 全局禁用名额覆盖值），不装任何赛制规则。
///
/// <para>1.0.17 从老 <c>rules.json</c> 里拆出来的第二个文件，落点
/// <see cref="AppPaths.GamePoolsPath"/>（<c>%APPDATA%\AiD\pools.json</c>）。
/// 与 <see cref="MatchRulesFile"/> **各自独立读写**：任一文件损坏只影响它自己，
/// 另一个仍然照常加载（由 <see cref="DirectorProject.LoadGameRules"/> 汇总提示）。</para>
///
/// <para>**读写都不抛异常**：文件不存在 / 内容坏了 / 是空文件 → 用内置默认池并把可读原因写进
/// <paramref name="notes"/>（与规则文件同一套约定）。</para>
///
/// <para>**缺字段 ≠ 空池**：文件里没有某个数组时保留内置默认池；空数组 = 用户真的把该池清空了。</para>
///
/// <para>**老文件升级**：1.0.18 起多一个 <c>defaultsVersion</c>；缺这个字段 = 1.0.18 之前的老文件（记 0）。
/// 载入时它小于 <see cref="GamePools.CurrentDefaultsVersion"/> 就**按 id 合并一次**缺失的默认项
/// （本轮是求生 神童 / 默剧艺人、监管 心兽 / 牙医）并把新版本号立刻写回文件 —— 之后用户主动删掉的默认项
/// 不会被每次启动又加回来。合并**只补不改**，用户改过的名字 / 图片 / 自定义项原样保留。</para>
/// </summary>
public static class MatchPoolsFile
{
    /// <summary>默认文件名（与 <see cref="AppPaths.GamePoolsPath"/> 拼在一起构成默认落点）。</summary>
    public const string DefaultFileName = "pools.json";

    /// <summary>默认落点：<c>%APPDATA%\AiD\pools.json</c>。</summary>
    public static string DefaultPath => AppPaths.GamePoolsPath;

    /// <summary>
    /// 把池子写到 <paramref name="path"/>（默认 <see cref="DefaultPath"/>）。
    /// 目录不存在会自动创建；**任何失败都返回 false + 可读原因，不抛异常**。
    /// </summary>
    public static bool Save(GamePools pools, string? path, out string? error)
    {
        error = null;
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        try
        {
            var dto = new PoolsFileDto
            {
                DefaultsVersion = pools.DefaultsVersion,
                GlobalBanSurvivors = pools.GlobalBanSurvivorsOverride,
                GlobalBanHunters = pools.GlobalBanHuntersOverride,
                Survivors = pools.Survivors.Items.Select(ItemDto.From).ToList(),
                Hunters = pools.Hunters.Items.Select(ItemDto.From).ToList(),
                Maps = pools.Maps.Items.Select(ItemDto.From).ToList(),
            };

            string json = JsonSerializer.Serialize(dto, MatchJsonOptions.Write);
            string? directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(target, json);   // UTF-8 无 BOM
            return true;
        }
        catch (Exception ex)
        {
            error = $"写池子文件失败：{ex.Message}（{target}）";
            return false;
        }
    }

    /// <summary>写到默认落点。</summary>
    public static bool Save(GamePools pools, out string? error) => Save(pools, null, out error);

    /// <summary>
    /// 读池子。**永远返回一个可用的 <see cref="GamePools"/>**：
    /// 文件不存在 / 读坏了 → 返回内置默认池，原因写进 <paramref name="notes"/>。
    /// </summary>
    public static GamePools Load(string? path, out List<string> notes)
    {
        notes = new List<string>();
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path!;

        if (!File.Exists(target))
        {
            notes.Add($"池子文件不存在，用内置默认池：{target}");
            return GamePools.CreateDefault();
        }

        try
        {
            string json = File.ReadAllText(target);
            var dto = JsonSerializer.Deserialize<PoolsFileDto>(json, MatchJsonOptions.Read);
            if (dto == null)
            {
                notes.Add($"池子文件内容为空，用内置默认池：{target}");
                return GamePools.CreateDefault();
            }

            var pools = GamePools.CreateDefault();   // 先铺默认值：文件里没写的数组就保持默认
            ApplyTo(dto, pools, notes);
            MergeDefaultsIfNeeded(dto, pools, target, notes);
            return pools;
        }
        catch (Exception ex)
        {
            notes.Add($"读池子文件失败（已用内置默认池）：{ex.Message}");
            return GamePools.CreateDefault();
        }
    }

    /// <summary>读默认落点。</summary>
    public static GamePools Load(out List<string> notes) => Load(null, out notes);

    private static void ApplyTo(PoolsFileDto dto, GamePools pools, List<string> notes)
    {
        var poolDto = new PoolsDto
        {
            Survivors = dto.Survivors,
            Hunters = dto.Hunters,
            Maps = dto.Maps,
        };
        poolDto.ApplyTo(pools);

        // 缺字段 / null = 不覆盖（按规则步骤算式推导，默认 16 / 4）。
        if (dto.GlobalBanSurvivors is int survivorCapacity) pools.GlobalBanSurvivorsOverride = survivorCapacity;
        if (dto.GlobalBanHunters is int hunterCapacity) pools.GlobalBanHuntersOverride = hunterCapacity;

        notes.AddRange(pools.Validate().Select(e => "池子文件：" + e));
    }

    /// <summary>
    /// 老 <c>pools.json</c>（没有 <c>defaultsVersion</c> 字段 → 0）升级时**按 id 合并一次**默认项：
    /// 把后来并入默认池的角色（本轮是求生 神童 / 默剧艺人、监管 心兽 / 牙医）连图片一起补进去，
    /// 再把新的 <c>defaultsVersion</c> 立刻写回文件 —— 这样用户之后主动删掉的项不会被每次启动又加回来。
    /// **只补不改**（用户改过的名字 / 图片 / 自定义项原样保留），**不抛异常**。
    /// </summary>
    private static void MergeDefaultsIfNeeded(PoolsFileDto dto, GamePools pools, string target, List<string> notes)
    {
        int fileVersion = dto.DefaultsVersion ?? 0;
        if (fileVersion >= GamePools.CurrentDefaultsVersion) return;

        pools.DefaultsVersion = fileVersion;
        int merged = pools.MergeMissingDefaults();   // 同时把 DefaultsVersion 记成当前版本

        notes.Add(merged > 0
            ? $"池子文件是旧版默认池（defaultsVersion {fileVersion} → {GamePools.CurrentDefaultsVersion}），" +
              $"已按 id 补入 {merged} 个新增默认项（现在 {pools.Describe()}）"
            : $"池子文件是旧版默认池（defaultsVersion {fileVersion} → {GamePools.CurrentDefaultsVersion}），" +
              $"没有缺失的默认项（现在 {pools.Describe()}）");

        notes.Add(Save(pools, target, out var writeError)
            ? $"已把 defaultsVersion 写回 pools.json（{GamePools.CurrentDefaultsVersion}），今后不会再自动补默认项"
            : "defaultsVersion 写回失败（下次启动会再试一次）：" + writeError);
    }

    /// <summary>pools.json 的顶层：三个数组 + 两个全局禁用名额（覆盖值）。</summary>
    private sealed class PoolsFileDto
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;

        /// <summary>默认池版本（缺字段 / 0 = 1.0.18 之前的老文件；1 = 53 求生 / 36 监管）。</summary>
        [JsonPropertyName("defaultsVersion")] public int? DefaultsVersion { get; set; }

        /// <summary>求生角色全局禁用名额；null = 按规则步骤推导（默认 16）。</summary>
        [JsonPropertyName("globalBanSurvivors")] public int? GlobalBanSurvivors { get; set; }

        /// <summary>监管角色全局禁用名额；null = 按规则步骤推导（默认 4）。</summary>
        [JsonPropertyName("globalBanHunters")] public int? GlobalBanHunters { get; set; }

        [JsonPropertyName("survivors")] public List<ItemDto>? Survivors { get; set; }
        [JsonPropertyName("hunters")] public List<ItemDto>? Hunters { get; set; }
        [JsonPropertyName("maps")] public List<ItemDto>? Maps { get; set; }
    }
}

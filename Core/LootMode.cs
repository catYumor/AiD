namespace EsportsDirector.Core;

/// <summary>
/// **摸金模式**的「当前上场选手」用的是什么设备平台（用户 2026-11-01 需求）。
///
/// <para>摸金模式（Loot Mode）是叠加在普通导播流程之上的一套**极简**直播形态：只出
/// 「即将开始」（<see cref="OverlayLayerKind.OpeningPanel"/>）与「当前上场选手（摸金）」
/// （<see cref="OverlayLayerKind.CurrentPlayerPanel"/>）两层，流程只有 赛前 → 等待 → 游戏中 三段。
/// 当前上场的是谁、用手机还是 PC，都存在**赛程记录**上（<see cref="MatchSchedule.LootPlayerName"/> /
/// <see cref="MatchSchedule.LootPlayerPlatform"/>），不是工程顶层字段。</para>
///
/// <para><b>纯新增</b>：普通模式的任何既有字段语义都没改；这两个字段只在
/// <see cref="MatchSchedule.LootPlayerName"/> 非空时才写进赛程 JSON（空时不写键，老赛程文件字节不变）。</para>
/// </summary>
public enum LootPlayerPlatform
{
    /// <summary>手机（默认）。</summary>
    Phone,

    /// <summary>PC。</summary>
    Pc,
}

/// <summary>
/// <see cref="LootPlayerPlatform"/> 的中文名 / 持久化名 / 图标素材名（**显示与 JSON 只在这里定义一份**）。
/// </summary>
public static class LootPlayerPlatformLabels
{
    /// <summary>界面 / 日志 / 自检里显示的中文名：「手机」/「PC」。</summary>
    public static string Label(this LootPlayerPlatform platform) => platform switch
    {
        LootPlayerPlatform.Phone => "手机",
        LootPlayerPlatform.Pc => "PC",
        _ => platform.ToString(),
    };

    /// <summary>赛程 JSON 里写出去的名字（小写 <c>phone</c> / <c>pc</c>；读入大小写不敏感）。</summary>
    public static string JsonName(this LootPlayerPlatform platform) => platform switch
    {
        LootPlayerPlatform.Phone => "phone",
        LootPlayerPlatform.Pc => "pc",
        _ => platform.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// 解析 JSON / 界面文字里的平台名：认 <c>phone</c> / <c>pc</c>（大小写不敏感）、
    /// 枚举名 <c>Phone</c> / <c>Pc</c>，以及中文「手机」/「PC」。
    /// 认不出来 / 空值返回 false（调用方保持默认），**不抛异常**。
    /// </summary>
    public static bool TryParse(string? text, out LootPlayerPlatform platform)
    {
        platform = LootPlayerPlatform.Phone;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string raw = text.Trim();

        if (string.Equals(raw, "phone", StringComparison.OrdinalIgnoreCase) || raw == "手机")
        {
            platform = LootPlayerPlatform.Phone;
            return true;
        }

        if (string.Equals(raw, "pc", StringComparison.OrdinalIgnoreCase) || raw == "PC" || raw == "电脑")
        {
            platform = LootPlayerPlatform.Pc;
            return true;
        }

        if (Enum.TryParse(raw, ignoreCase: true, out platform) && Enum.IsDefined(platform)) return true;

        platform = LootPlayerPlatform.Phone;
        return false;
    }

    /// <summary>
    /// 「当前上场选手（摸金）」图层右侧那个平台图标的**内置素材文件名**
    /// （<see cref="OverlayAssets.FileNames"/> 里的 <c>devicePhone.png</c> / <c>devicePc.png</c>）。
    /// </summary>
    public static string IconAssetName(this LootPlayerPlatform platform) => platform switch
    {
        LootPlayerPlatform.Pc => "devicePc.png",
        _ => "devicePhone.png",
    };

    /// <summary>
    /// 摸金主面板上的图标素材（2.3.0 用户参考图）：黑色线稿 —— 队伍二得分的底图默认是浅色木板，
    /// 白图标几乎看不见；黑色与"文字改成黑色"的要求一致。
    /// </summary>
    public static string PanelIconAssetName(this LootPlayerPlatform platform) => platform switch
    {
        LootPlayerPlatform.Pc => "devicePc_black.png",
        _ => "devicePhone_black.png",
    };

    /// <summary>两个平台的固定顺序（界面下拉 / 自检用）。</summary>
    public static IReadOnlyList<LootPlayerPlatform> All { get; } = new[]
    {
        LootPlayerPlatform.Phone,
        LootPlayerPlatform.Pc,
    };
}

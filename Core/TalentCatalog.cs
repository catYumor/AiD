namespace EsportsDirector.Core;

/// <summary>
/// **最终天赋目录**（1.0.76，用户要求：把「天赋 1/2/3/4」四个数字换成最终天赋图标，
/// 并按 Figma 的 12/3/6/9 点方向摆在角色图四周）。
///
/// <para>数据来源 = 第五人格 BWIKI（<c>wiki.biligame.com/dwrg</c>）的「求生者人格 / 监管者人格」
/// 人格树数据（<c>web.homeworkkun.top/天赋树/config.json</c> 的 <c>ULTIMATE_TALENT_IDS</c>）：
/// 每个阵营有且只有 4 个「最终天赋」，正好对应人格树的**上 / 右 / 下 / 左**四个方向
/// （游戏里就是 12 / 3 / 6 / 9 点）。</para>
///
/// <para><b>槽位编号规则</b>（对外导出 / 自检/ RULE 用的还是 1..4，模型一个字都没改）：
/// 1 = 上（12 点）、2 = 右（3 点）、3 = 下（6 点）、4 = 左（9 点）。
/// 图标文件在 <c>Resources\talents\</c>：<c>survivor-1..4.png</c> / <c>hunter-1..4.png</c>，
/// 80×80 白色线描 + 透明底（wiki 的「人格图标-名称.png」原图）。</para>
/// </summary>
public static class TalentCatalog
{
    /// <summary>每个阵营的最终天赋数量（= 槽位数，恒为 4）。</summary>
    public const int SlotCount = 4;

    /// <summary>求生者 4 个最终天赋的名称，下标 = 槽位 - 1（上 / 右 / 下 / 左）。</summary>
    private static readonly string[] SurvivorNames = { "飞轮效应", "回光返照", "化险为夷", "膝跳反射" };

    /// <summary>监管者 4 个最终天赋的名称，下标 = 槽位 - 1（上 / 右 / 下 / 左）。</summary>
    private static readonly string[] HunterNames = { "禁闭空间", "底牌", "挽留", "张狂" };

    /// <summary>槽位的方向说明（12 / 3 / 6 / 9 点，只用于提示文案与文档）。</summary>
    public static string DirectionLabel(int slot) => slot switch
    {
        1 => "12 点",
        2 => "3 点",
        3 => "6 点",
        4 => "9 点",
        _ => string.Empty,
    };

    /// <summary>槽位是否合法（1..4）。</summary>
    public static bool IsValidSlot(int slot) => slot is >= 1 and <= SlotCount;

    /// <summary>这个阵营这个槽位的最终天赋名称（非法槽位返回空串）。</summary>
    public static string Name(PlayerCamp camp, int slot)
    {
        if (!IsValidSlot(slot)) return string.Empty;
        return camp == PlayerCamp.Hun ? HunterNames[slot - 1] : SurvivorNames[slot - 1];
    }

    /// <summary>这个阵营这个槽位的图标资源名（不含扩展名；缺省按求生者算）。</summary>
    public static string AssetName(PlayerCamp camp, int slot)
    {
        if (!IsValidSlot(slot)) return string.Empty;
        return camp == PlayerCamp.Hun ? $"hunter-{slot}" : $"survivor-{slot}";
    }

    /// <summary>「天赋名（12 点）」这种可读标签，给状态栏 / 提示文案用。</summary>
    public static string Display(PlayerCamp camp, int slot)
    {
        string name = Name(camp, slot);
        return name.Length == 0 ? $"天赋{slot}" : $"{name}（{DirectionLabel(slot)}）";
    }
}

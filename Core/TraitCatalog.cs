using System;
using System.Windows.Media.Imaging;

namespace EsportsDirector.Core;

/// <summary>
/// 一个「监管辅助特质」的静态信息（2.2.0）：<see cref="Key"/> 是写进模型 / 工程文件的英文名，
/// <see cref="DisplayName"/> 是界面上给用户看的中文名，<see cref="WhiteFile"/> / <see cref="BlackFile"/>
/// 是**白 / 黑两种底色的图标**（EmbeddedResource 编进 exe，见 <see cref="TraitCatalog"/>）。
/// </summary>
/// <param name="Key">英文键（例如 <c>Blink</c>）。<see cref="MatchSchedule"/> 里存的就是它。</param>
/// <param name="DisplayName">中文显示名（例如 闪现）。</param>
/// <param name="WhiteFile">白底图标的嵌入资源查找键（交给 <see cref="OverlayAssets.Get"/> / <see cref="OverlayAssets.Bitmap"/>）。</param>
/// <param name="BlackFile">黑底图标的嵌入资源查找键。</param>
public sealed record TraitInfo(string Key, string DisplayName, string WhiteFile, string BlackFile)
{
    /// <summary>下拉框里的显示文字 = 中文名（<c>ComboBox</c> 直接放 <see cref="TraitInfo"/> 就显示这个）。</summary>
    public override string ToString() => DisplayName;
}

/// <summary>
/// 监管辅助特质（2.2.0）的**唯一真相**：8 个特质的 Key / 中文名 / 图标路径。
///
/// <para>素材是 80×80 PNG，和 bpui 一样**作为 EmbeddedResource 编进 exe**
/// （<c>Resources\overlay\trait\white\*.png</c> 与 <c>...\black\*.png</c>，见 AiD.csproj），
/// 运行时不依赖数据目录里还有 Resources 文件夹。</para>
///
/// <para>图片加载**直接复用 <see cref="OverlayAssets"/>**（同一套"从嵌入资源流解码 + Freeze + 按字节预算缓存"
/// 的 <c>Get</c> / <c>Bitmap</c> 实现），这里只是把「特质 + 白/黑」翻译成它认的嵌入资源查找键，
/// 不另造缓存 / 解码。缺失图返回 <c>null</c>，绝不抛异常。</para>
/// </summary>
public static class TraitCatalog
{
    /// <summary>没选任何特质时界面上的占位文字（下拉框显示它）。</summary>
    public const string NoneDisplayName = "（未选）";

    /// <summary>
    /// 8 个特质，**顺序固定**（界面下拉框按这个顺序排）：闪现 / 移形 / 传送 / 兴奋 / 失常 / 聆听 / 窥视者 / 巡视者。
    /// </summary>
    public static IReadOnlyList<TraitInfo> All { get; } = new[]
    {
        new TraitInfo("Blink", "闪现", "trait.white.Blink.png", "trait.black.Blink.png"),
        new TraitInfo("Warp", "移形", "trait.white.Warp.png", "trait.black.Warp.png"),
        new TraitInfo("Teleport", "传送", "trait.white.Teleport.png", "trait.black.Teleport.png"),
        new TraitInfo("Excitement", "兴奋", "trait.white.Excitement.png", "trait.black.Excitement.png"),
        new TraitInfo("Abnormal", "失常", "trait.white.Abnormal.png", "trait.black.Abnormal.png"),
        new TraitInfo("Listen", "聆听", "trait.white.Listen.png", "trait.black.Listen.png"),
        new TraitInfo("Peeper", "窥视者", "trait.white.Peeper.png", "trait.black.Peeper.png"),
        new TraitInfo("Patroller", "巡视者", "trait.white.Patroller.png", "trait.black.Patroller.png"),
    };

    /// <summary>按 <see cref="TraitInfo.Key"/> 取（英文名，忽略大小写 / 首尾空白）；认不出来返回 <c>null</c>。</summary>
    public static TraitInfo? ByKey(string? traitKey)
    {
        if (string.IsNullOrWhiteSpace(traitKey)) return null;

        string value = traitKey.Trim();
        foreach (var info in All)
        {
            if (string.Equals(info.Key, value, StringComparison.OrdinalIgnoreCase)) return info;
        }

        return null;
    }

    /// <summary>
    /// 把用户 / 文件里给的值认成规范 <see cref="TraitInfo.Key"/>：**英文 Key 或中文名都认**
    /// （忽略大小写 / 首尾空白）。null / 空 / 认不出来 → 返回 false，<paramref name="key"/> = 空串。
    /// </summary>
    public static bool TryGetKey(string? text, out string key)
    {
        key = string.Empty;
        TraitInfo? info = Find(text);
        if (info == null) return false;

        key = info.Key;
        return true;
    }

    /// <summary>取中文显示名（Key / 中文名都认）；null / 没选 / 认不出来 → <see cref="NoneDisplayName"/>。</summary>
    public static string DisplayNameOf(string? traitKeyOrName)
        => Find(traitKeyOrName)?.DisplayName ?? NoneDisplayName;

    /// <summary>
    /// 图标在嵌入资源里的**查找键**（白 / 黑两版）。值形如 <c>trait.white.Blink.png</c>，
    /// 可以直接交给 <see cref="OverlayAssets.Get"/> / <see cref="OverlayAssets.Bitmap"/>。
    /// </summary>
    public static string ResourcePath(TraitInfo info, bool white)
    {
        ArgumentNullException.ThrowIfNull(info);
        return white ? info.WhiteFile : info.BlackFile;
    }

    /// <summary>
    /// 取白 / 黑底图标（<see cref="BitmapImage"/> 形态，已 Freeze、可跨线程共享）。
    /// 缺失 / 解码失败返回 <c>null</c>。
    /// </summary>
    public static BitmapImage? Get(TraitInfo info, bool white)
        => OverlayAssets.Get(ResourcePath(info, white));

    /// <summary>按特质 Key 取白 / 黑底图标（<see cref="BitmapImage"/> 形态）。Key 认不出来返回 <c>null</c>。</summary>
    public static BitmapImage? Get(string? traitKey, bool white)
        => ByKey(traitKey) is { } info ? Get(info, white) : null;

    /// <summary>
    /// 取白 / 黑底图标（预乘 BGRA 字节形态，给合成器直接 blit）。缺失 / 转换失败返回 <c>null</c>。
    /// </summary>
    public static OverlayBitmap? Bitmap(TraitInfo info, bool white)
        => OverlayAssets.Bitmap(ResourcePath(info, white));

    /// <summary>按特质 Key 取白 / 黑底图标（预乘 BGRA 字节形态）。Key 认不出来返回 <c>null</c>。</summary>
    public static OverlayBitmap? Bitmap(string? traitKey, bool white)
        => ByKey(traitKey) is { } info ? Bitmap(info, white) : null;

    /// <summary>英文 Key 或中文名 → <see cref="TraitInfo"/>（认不出来 null）。</summary>
    private static TraitInfo? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        string value = text.Trim();
        foreach (var info in All)
        {
            if (string.Equals(info.Key, value, StringComparison.OrdinalIgnoreCase)) return info;
        }

        foreach (var info in All)
        {
            if (string.Equals(info.DisplayName, value, StringComparison.Ordinal)) return info;
        }

        return null;
    }
}

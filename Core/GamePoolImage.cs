using System.IO;

namespace EsportsDirector.Core;

/// <summary>
/// 角色 / 地图图片的路径解析（1.0.17）。**池子里存相对数据目录的路径**
/// （<c>images\characters\survivors\tiaoxiangshi.png</c>），这样：
/// <list type="bullet">
///   <item>整个 <c>%APPDATA%\AiD</c> 拷走就能带走全部规则、池子与图片；</item>
///   <item>不会把用户机器上的绝对路径写进 pools.json；</item>
///   <item>老工程 / 手改文件里的绝对路径仍然能读（<see cref="Resolve"/> 原样返回）。</item>
/// </list>
///
/// <para>**所有方法都不抛异常**：空路径 / 非法路径 / 文件不在都按"缺图"处理
/// （与 <see cref="GamePoolItem.IsImageMissing"/> 的语义一致）。</para>
/// </summary>
public static class GamePoolImage
{
    /// <summary>把池子里存的路径还原成可读文件的绝对路径；空 / 非法路径返回 null。</summary>
    public static string? Resolve(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;

        try
        {
            return Path.IsPathRooted(stored)
                ? stored
                : Path.GetFullPath(Path.Combine(AppPaths.DataDirectory, stored));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>图片文件是不是缺失（空路径 / 文件不存在 / 非法路径都算缺失）。</summary>
    public static bool IsMissing(string? stored)
    {
        string? resolved = Resolve(stored);
        try
        {
            return resolved == null || !File.Exists(resolved);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// **全身立绘**的实际文件路径（1.0.45，角色选择界面用）：与 <see cref="Resolve"/> 同一套解析规则
    /// （相对数据目录 → 绝对路径；绝对路径原样返回）。没有立绘（<see cref="GamePoolItem.FullImage"/>
    /// 为空）或路径非法时返回 <c>null</c>，渲染层应回退到 <see cref="GamePoolItem.ResolvedImagePath"/> 的图标。
    /// </summary>
    public static string? ResolveFull(GamePoolItem? item) => Resolve(item?.FullImage);

    /// <summary>全身立绘文件是不是缺失（没有填 / 文件不存在 / 非法路径都算缺失）。</summary>
    public static bool IsFullMissing(GamePoolItem? item) => IsMissing(item?.FullImage);

    /// <summary>
    /// 把「用户选中的图片」存成**相对数据目录的路径**（<c>images\&lt;id&gt;.png</c>）。
    /// id 里的非法文件名字符（内置 id 形如 <c>sur:调香师</c>，冒号在 Windows 上不能用）替换成 <c>_</c>。
    /// 只算路径，不复制文件（复制由调用方做）。
    /// </summary>
    public static string StoredPathForId(string id, string? extension)
    {
        string ext = string.IsNullOrWhiteSpace(extension) ? ".png" : extension!.ToLowerInvariant();
        if (!ext.StartsWith('.')) ext = "." + ext;

        string safe = string.Concat((id ?? string.Empty)
            .Select(ch => Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 ? '_' : ch));

        return Path.Combine(AppPaths.ImageFolderName, safe + ext);
    }
}

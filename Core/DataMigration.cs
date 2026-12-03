using System.IO;

namespace EsportsDirector.Core;

/// <summary>
/// 产品改名后的数据目录迁移：<c>%APPDATA%\EsportsDirector</c> → <c>%APPDATA%\AiD</c>。
///
/// 规则（用户明确要求）：
///   1) 只在 **新目录不存在或为空** 且 **旧目录存在且非空** 时复制；
///   2) 只复制、绝不移动 / 删除旧目录（旧目录里可能还有 record 等别的文件）；
///   3) 幂等：第二次启动时新目录已有内容 → 直接跳过，不覆盖用户已经改过的文件；
///   4) 失败只记录，不阻断启动（返回值里带可读原因，调用方写日志 / 状态栏）。
///
/// 迁移函数允许注入源 / 目标目录，这样自检可以用临时目录构造两种场景，
/// **绝不碰真实的 %APPDATA%**。
/// </summary>
public static class DataMigration
{
    /// <summary>旧产品名（只作为"旧数据目录"的名字出现；C# 命名空间仍然是 EsportsDirector.*）。</summary>
    public const string LegacyDirectoryName = "EsportsDirector";

    /// <summary>新产品名，也是新数据目录的名字。</summary>
    public const string CurrentDirectoryName = "AiD";

    /// <summary>一次迁移尝试的结果（成功、跳过、失败都返回它，不抛异常）。</summary>
    public sealed record Result(
        bool Migrated,
        int FilesCopied,
        bool Failed,
        string SourceDirectory,
        string TargetDirectory,
        string Message);

    /// <summary>旧版数据目录：<c>%APPDATA%\EsportsDirector</c>（只读来源，绝不删除）。</summary>
    public static string LegacyDataDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyDirectoryName);

    /// <summary>
    /// 按需把旧数据目录复制到新数据目录。默认源 / 目标就是真实的
    /// <c>%APPDATA%\EsportsDirector</c> 与 <c>%APPDATA%\AiD</c>；自检传临时目录。
    /// </summary>
    public static Result MigrateIfNeeded(string? sourceDirectory = null, string? targetDirectory = null)
    {
        string source = sourceDirectory ?? LegacyDataDirectory;
        string target = targetDirectory ?? AppPaths.DataDirectory;

        try
        {
            if (!Directory.Exists(source))
                return new Result(false, 0, false, source, target, $"未发现旧数据目录（{source}），无需迁移。");

            if (IsEmptyDirectory(source))
                return new Result(false, 0, false, source, target, $"旧数据目录是空的（{source}），无需迁移。");

            // 关键幂等条件：**只在**新目录不存在或为空时复制。已有内容一律不动。
            if (Directory.Exists(target) && !IsEmptyDirectory(target))
            {
                return new Result(false, 0, false, source, target,
                    $"新数据目录已有内容（{target}），跳过迁移（不覆盖用户已有文件）。");
            }

            int copied = CopyDirectory(source, target, out int failed);
            bool ok = failed == 0;
            string message = ok
                ? $"已将旧数据目录迁移到 {target}（复制 {copied} 个文件；旧目录 {source} 保留未删除）。"
                : $"数据迁移只完成了一部分：复制 {copied} 个文件、{failed} 个失败；旧目录 {source} 保留，启动继续。";
            return new Result(copied > 0, copied, !ok, source, target, message);
        }
        catch (Exception ex)
        {
            // 迁移失败只记录，绝不让启动挂掉
            return new Result(false, 0, true, source, target, $"数据迁移失败（不影响启动）：{ex.Message}");
        }
    }

    private static bool IsEmptyDirectory(string path)
        => !Directory.EnumerateFileSystemEntries(path).Any();

    /// <summary>
    /// 递归复制目录内容；目标里已存在的文件**不覆盖**（幂等），返回成功复制的文件数。
    /// 单个文件失败只记账，不中断其余文件（例如某个文件正被占用）。
    /// </summary>
    private static int CopyDirectory(string source, string target, out int failed)
    {
        failed = 0;
        int copied = 0;
        Directory.CreateDirectory(target);

        // 先建全部子目录（空目录也要带过去）
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(target, relative));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string destination = Path.Combine(target, relative);
            try
            {
                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (File.Exists(destination)) continue;   // 幂等：新目录里的同名文件优先
                File.Copy(file, destination);
                copied++;
            }
            catch
            {
                failed++;
            }
        }

        return copied;
    }
}
using System.Diagnostics;
using System.IO;
using System.Text;
using EsportsDirector.Core;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// "换目录就能跑"的引导逻辑。
///
/// 背景：Windows 执行带强制完整性标签的文件时会把进程完整性压到不高于该文件的标签。
/// 程序如果是从带 Low 标签的目录（例如被沙箱标记的工作区）启动的，进程就是 Low 完整性，
/// Windows 会拒绝它使用 Windows.Graphics.Capture，窗口捕捉只能退到 BitBlt。
///
/// 为什么程序不能自己搬走：Low 完整性进程写不进普通目录（no-write-up 规则），
/// 也无法把自己的标签提上去。**但脚本文件不受这个限制** —— 命令行解释器（cmd.exe）
/// 本身在 System32 下没有标签，所以由资源管理器双击一个 .cmd 时，那个 cmd 进程是 Medium 完整性，
/// 它可以正常复制文件、改标签、再启动程序。所以这里生成一个 .cmd 交给用户双击。
/// </summary>
public static class MigrationHelper
{
    public const string ScriptFileName = "迁移到干净目录并启动.cmd";

    /// <summary>迁移目标：用户主目录下的 AiD（不带任何完整性标签）。</summary>
    public static string DefaultTargetDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AiD");

    /// <summary>把迁移脚本写到程序目录（Low 目录也可写），返回脚本路径。</summary>
    public static string WriteScript(string? sourceDirectory = null, string? targetDirectory = null)
    {
        string source = sourceDirectory ?? AppPaths.BaseDirectory;
        string target = targetDirectory ?? DefaultTargetDirectory;
        string path = Path.Combine(source, ScriptFileName);

        // 脚本内容刻意只用 ASCII：cmd.exe 读 .cmd 用系统代码页，中文注释在非中文代码页下会变乱码
        var builder = new StringBuilder();
        builder.AppendLine("@echo off");
        builder.AppendLine("setlocal");
        builder.AppendLine("title AiD - move to a clean folder");
        builder.AppendLine("set \"SRC=%~dp0\"");
        builder.AppendLine("if \"%SRC:~-1%\"==\"\\\" set \"SRC=%SRC:~0,-1%\"");
        builder.AppendLine($"set \"DST={target}\"");
        builder.AppendLine("echo.");
        builder.AppendLine("echo   AiD: moving to a folder without the Low integrity label.");
        builder.AppendLine("echo   Reason: Windows caps a process to the integrity label of the exe file,");
        builder.AppendLine("echo           and Low integrity processes are denied Windows.Graphics.Capture.");
        builder.AppendLine("echo.");
        builder.AppendLine("echo   from: %SRC%");
        builder.AppendLine("echo   to:   %DST%");
        builder.AppendLine("echo.");
        builder.AppendLine("if not exist \"%DST%\" mkdir \"%DST%\"");
        builder.AppendLine("robocopy \"%SRC%\" \"%DST%\" /E /NFL /NDL /NJH /NJS /NP >nul");
        builder.AppendLine("rem Clear inherited integrity labels (harmless if there are none)");
        builder.AppendLine("icacls \"%DST%\" /setintegritylevel (OI)(CI)Medium /T /C >nul 2>&1");
        builder.AppendLine("echo   Starting the clean copy...");
        builder.AppendLine("start \"\" \"%DST%\\AiD.exe\"");
        builder.AppendLine("timeout /t 3 >nul");
        builder.AppendLine("endlocal");
        builder.AppendLine("exit /b 0");

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>在资源管理器里定位到某个文件（用户可以直接双击）。</summary>
    public static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // 打不开就算了，调用方会把路径显示在界面上
        }
    }

    /// <summary>手动修复用的命令（清掉目录的完整性标签），可复制到剪贴板。</summary>
    public static string FixCommandFor(string directory)
        => $"icacls \"{directory}\" /setintegritylevel (OI)(CI)Medium /T /C";

    /// <summary>给用户看的完整说明文本。</summary>
    public static string Explain(string exeDirectory)
    {
        return
            "本程序当前运行在低于 Medium 的完整性级别上。\n\n" +
            "原因：Windows 会把进程的完整性压到不高于“所执行文件”的强制性完整性标签。\n" +
            $"程序目录：{exeDirectory}\n" +
            "这个目录（或它所在的上级目录）带 Low 强制性完整性标签，于是程序也以 Low 运行。\n" +
            "而 Windows 拒绝 Low 完整性进程使用 Windows.Graphics.Capture —— 窗口捕捉只能退回 BitBlt\n" +
            "（能出画面，但抓不到独占全屏/硬件覆盖层，被完全遮挡时也不行）。\n\n" +
            "程序无法自己搬走：Low 完整性进程写不进普通目录，也不能把自己的完整性提上去。\n" +
            "下面两种办法都能解决：\n" +
            "  1) 生成一个迁移脚本，双击它即可把程序复制到 " + DefaultTargetDirectory + " 并启动（推荐）；\n" +
            "  2) 手动清掉目录标签，命令：\n     " + FixCommandFor(exeDirectory);
    }
}

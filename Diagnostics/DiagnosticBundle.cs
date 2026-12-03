using System.IO;
using System.IO.Compression;
using System.Text;
using EsportsDirector.Audio;
using EsportsDirector.Core;
using EsportsDirector.Platform;
using EsportsDirector.Video;
using NAudio.CoreAudioApi;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// 一键诊断包：把"换一台机器排查问题需要的全部上下文"打成一个 zip。
///
/// 里面刻意只放**事实**，不放结论：系统版本与能力、进程完整性/令牌、捕捉后端与回退原因、
/// 音频端点清单、可捕捉窗口清单、当前源清单、最近的自检日志与崩溃日志。
/// 目的是让"在 A 机器上好好的，在 B 机器上不行"这类问题可以靠两份 zip 直接对比。
/// </summary>
public static class DiagnosticBundle
{
    public static string DefaultFileName => $"AiD-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    /// <summary>默认落点：桌面 → 退到程序目录（Low 完整性进程写不进桌面时用这个）。</summary>
    public static string DefaultPath()
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        foreach (string directory in new[] { desktop, AppPaths.BaseDirectory })
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) continue;
            try
            {
                string probe = Path.Combine(directory, ".ed-write-probe");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return Path.Combine(directory, DefaultFileName);
            }
            catch
            {
                // 这个目录写不进去，试下一个
            }
        }

        return Path.Combine(AppPaths.BaseDirectory, DefaultFileName);
    }

    public static string Create(DirectorProject? project, string? targetPath = null)
    {
        string path = targetPath ?? DefaultPath();
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        AddText(zip, "说明.txt", BuildReadme());
        AddText(zip, "manifest.txt", BuildManifest());
        AddText(zip, "environment.txt", BuildEnvironment());
        AddText(zip, "audio-devices.txt", BuildAudioDevices());
        AddText(zip, "windows.txt", BuildWindows());
        AddText(zip, "sources.txt", BuildSources(project));
        AddText(zip, "project.json", BuildProjectJson());
        AddFileIfExists(zip, "selftest.log", Path.Combine(AppPaths.ArtifactsDirectory, "selftest.log"));
        AddFileIfExists(zip, "crash.log", Path.Combine(AppPaths.ArtifactsDirectory, "crash.log"));

        return path;
    }

    // ---------------------------------------------------------------- 各分节

    private static string BuildReadme()
        => """
           这个压缩包是 AiD 的诊断快照，用来对比"在另一台机器上为什么不一样"。

           包含：
             说明.txt          本文件
             manifest.txt      生成时间、程序版本、运行形态（单文件/框架依赖）
             environment.txt   系统版本与能力、进程完整性/令牌、捕捉后端与回退原因、显示器
             audio-devices.txt 音频端点清单与默认混音格式
             windows.txt       当前可捕捉的顶层窗口
             sources.txt       当前工程里的源（名称/种类/状态/音量/静音/监听）
             project.json      工程文件快照（若存在）
             selftest.log      最近一次自检日志（若存在）
             crash.log         崩溃记录（若存在）

           排查顺序建议：
             1. 先比 environment.txt 里的"进程完整性" —— 低于 Medium 时 Windows 会拒绝 WGC 屏幕捕捉；
             2. 再比"捕捉后端"与"回退原因"；
             3. 音频问题比 audio-devices.txt 的端点 id 与默认设备；
             4. 源丢失/不工作比 sources.txt 与 project.json。
           """;

    private static string BuildManifest()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"程序：AiD {AppPaths.Version}");
        sb.AppendLine($"生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"机器名：{Environment.MachineName}");
        sb.AppendLine($"用户：{Environment.UserName}");
        sb.AppendLine($"运行形态：{(AppPaths.IsSingleFilePublish ? "单文件自包含发布" : "多文件（框架依赖或调试构建）")}");
        sb.AppendLine($"程序目录：{AppPaths.BaseDirectory}");
        sb.AppendLine($"命令行：{Environment.CommandLine}");
        sb.AppendLine($"运行时：{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"进程架构：{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} / 系统 {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
        return sb.ToString();
    }

    private static string BuildEnvironment()
    {
        var sb = new StringBuilder();
        sb.AppendLine("== 系统 ==");
        sb.AppendLine($"OS 版本：{Environment.OSVersion.Version}（build {Environment.OSVersion.Version.Build}）");
        sb.AppendLine($"64 位进程：{Environment.Is64BitProcess}");
        sb.AppendLine($"区域/语言：{System.Globalization.CultureInfo.CurrentCulture.Name}");
        sb.AppendLine();
        sb.AppendLine("== 能力 ==");
        sb.AppendLine(WindowsCapabilities.Describe());
        bool wgcSupported;
        try { wgcSupported = WindowCaptureSource.IsSupported; }
        catch { wgcSupported = false; }
        sb.AppendLine($"GraphicsCaptureSession.IsSupported()：{wgcSupported}");
        sb.AppendLine();
        sb.AppendLine("== 进程身份（决定屏幕捕捉能不能用）==");
        sb.AppendLine(EnvironmentProbe.Describe());
        sb.AppendLine($"完整性级别：{EnvironmentProbe.IntegrityName(EnvironmentProbe.CurrentIntegrity)}");
        if (EnvironmentProbe.IsBelowMedium)
        {
            sb.AppendLine("⚠ 低于 Medium：Windows 会拒绝 Windows.Graphics.Capture，窗口捕捉只能回退 BitBlt。");
            sb.AppendLine("  " + MigrationHelper.Explain(AppPaths.BaseDirectory).Replace("\n", "\n  "));
        }
        sb.AppendLine();
        sb.AppendLine("== 捕捉后端 ==");
        sb.AppendLine("选择策略：" + WindowCaptureMethod.Auto.DisplayName());
        try
        {
            var (ok, error) = WindowCaptureSource.Probe(WindowEnumerator.Enumerate().FirstOrDefault()?.Handle ?? IntPtr.Zero);
            sb.AppendLine($"WGC 探测：{(ok ? "成功（可建捕捉项）" : "失败：" + error)}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"WGC 探测：异常 {ex.Message}");
        }
        sb.AppendLine();
        sb.AppendLine("== 显示器 ==");
        foreach (var monitor in EnumerateMonitors())
        {
            sb.AppendLine($"  {monitor.Device} 主显示器={monitor.Primary} 区域={monitor.Bounds}");
        }
        sb.AppendLine();
        sb.AppendLine("== 系统环境变量（仅列与运行相关的）==");
        foreach (string name in new[] { "DOTNET_ROOT", "COMPAT_LAYER", "PROCESSOR_ARCHITECTURE", "TEMP" })
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value)) sb.AppendLine($"  {name}={value}");
        }

        return sb.ToString();
    }

    private static string BuildAudioDevices()
    {
        var sb = new StringBuilder();
        try
        {
            sb.AppendLine("== 输入端点（麦克风等）==");
            var inputs = AudioDevices.Inputs();
            if (inputs.Count == 0) sb.AppendLine("  （无）");
            foreach (var device in inputs) sb.AppendLine($"  {(device.IsDefault ? "[默认] " : "       ")}{device.FriendlyName} · {device.DeviceName}\n    id={device.Id}");

            sb.AppendLine();
            sb.AppendLine("== 输出端点（可用于回环）==");
            var outputs = AudioDevices.Outputs();
            if (outputs.Count == 0) sb.AppendLine("  （无）");
            foreach (var device in outputs) sb.AppendLine($"  {(device.IsDefault ? "[默认] " : "       ")}{device.FriendlyName} · {device.DeviceName}\n    id={device.Id}");

            sb.AppendLine();
            sb.AppendLine("== 默认输出混音格式 ==");
            using var enumerator = new MMDeviceEnumerator();
            using var render = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            sb.AppendLine("  " + render.AudioClient.MixFormat);
            try
            {
                using var capture = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                sb.AppendLine("  默认输入：" + capture.FriendlyName + " · " + capture.AudioClient.MixFormat);
            }
            catch
            {
                sb.AppendLine("  默认输入：（无）");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("枚举音频设备失败：" + ex.Message);
        }

        return sb.ToString();
    }

    private static string BuildWindows()
    {
        var sb = new StringBuilder();
        try
        {
            var windows = WindowEnumerator.Enumerate();
            sb.AppendLine($"可捕捉窗口 {windows.Count} 个（只列可见、有标题、未被 DWM 隐身、尺寸非零的）：");
            foreach (var window in windows)
            {
                sb.AppendLine($"  {window.Title}");
                sb.AppendLine($"    进程={window.ProcessName}({window.ProcessId}) 类名={window.ClassName} 区域={window.Bounds} 最小化={window.IsMinimized}");
                sb.AppendLine($"    捕捉标记={NativeMethods.DescribeDisplayAffinity(window.Handle)}");
                sb.AppendLine($"    OBS 风格标识={window.ObsWindowId}");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("枚举窗口失败：" + ex.Message);
        }

        return sb.ToString();
    }

    private static string BuildSources(DirectorProject? project)
    {
        var sb = new StringBuilder();
        if (project == null)
        {
            sb.AppendLine("（本次导出没有附带运行中的工程对象）");
            return sb.ToString();
        }

        sb.AppendLine($"场景 {project.Scenes.Count} 个，当前场景：{project.CurrentScene?.Name ?? "(无)"}");
        sb.AppendLine($"源 {project.Sources.Count} 个：");
        foreach (var source in project.Sources)
        {
            sb.AppendLine($"  [{source.Kind.DisplayName()}] {source.Name}  启用={source.Enabled}");
            sb.AppendLine($"    状态：{source.Status}");

            switch (source)
            {
                case AudioSourceBase audio:
                    sb.AppendLine($"    音量={VolumeMath.FormatDb(audio.VolumeDb)} 推子={audio.FaderPosition:0.000} 静音={audio.Muted} 监听={audio.Monitoring} 采集格式={audio.CaptureFormatText}");
                    break;
                case GdiWindowCaptureSource gdi:
                    sb.AppendLine($"    窗口={gdi.WindowTitle} 进程={gdi.ProcessName} 取帧路径={gdi.LastCapturePath} 帧数={gdi.FrameCount} 实测帧率={gdi.MeasuredFps:0.0}");
                    break;
                case WindowCaptureSource wgc:
                    sb.AppendLine($"    窗口={wgc.WindowTitle} 进程={wgc.ProcessName} 帧数={wgc.FrameCount} 实测帧率={wgc.MeasuredFps:0.0} 尺寸={wgc.FrameWidth}x{wgc.FrameHeight}");
                    break;
            }
        }

        sb.AppendLine();
        sb.AppendLine($"监听输出：{project.Audio.Monitor.Status}（设备 id={project.MonitorDeviceId ?? "默认"}）");
        sb.AppendLine($"主推子：{VolumeMath.FormatDb(project.Audio.Mixer.MasterVolumeDb)} 主静音={project.Audio.Mixer.MasterMuted}");
        return sb.ToString();
    }

    private static string BuildProjectJson()
    {
        try
        {
            return File.Exists(AppPaths.DefaultProjectPath)
                ? File.ReadAllText(AppPaths.DefaultProjectPath)
                : "（没有保存过的工程文件：" + AppPaths.DefaultProjectPath + "）";
        }
        catch (Exception ex)
        {
            return "读取工程文件失败：" + ex.Message;
        }
    }

    // ---------------------------------------------------------------- 工具

    private static void AddText(ZipArchive zip, string entryName, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void AddFileIfExists(ZipArchive zip, string entryName, string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
        }
        catch
        {
            // 日志文件被占用等情况直接跳过，不能因为一个附件让整包失败
        }
    }

    private sealed record MonitorInfo(string Device, bool Primary, string Bounds);

    private static List<MonitorInfo> EnumerateMonitors()
    {
        var result = new List<MonitorInfo>();
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new NativeMethods.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    bool primary = (info.dwFlags & 1) != 0;
                    result.Add(new MonitorInfo(info.szDevice, primary, $"{info.rcMonitor.Width}x{info.rcMonitor.Height} @ ({info.rcMonitor.Left},{info.rcMonitor.Top})"));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 忽略
        }

        return result;
    }
}

using EsportsDirector.Core;
using EsportsDirector.Platform;

namespace EsportsDirector.Video;

/// <summary>
/// 按 OBS 的思路选捕捉后端：先试 Windows.Graphics.Capture，被系统拒绝就退回 GDI。
///
/// 本机实测（Windows 11 26H2 / build 26300）：未打包应用调
/// IGraphicsCaptureItemInterop::CreateForWindow / CreateForMonitor 一律返回
/// E_ACCESSDENIED，连裸 vtable 调用也一样，说明不是互操作写法问题；
/// RequestAccessAsync 也回 NotDeclaredByApp（未打包应用无法声明该能力）。
/// 也就是说这条 OS 版本上 WGC 对未打包程序是关着的，必须保留 BitBlt 退路。
/// </summary>
public static class WindowCaptureFactory
{
    public static VideoSource Create(string name, WindowInfo window, WindowCaptureMethod method = WindowCaptureMethod.Auto, int fps = 30)
    {
        if (method is WindowCaptureMethod.Wgc or WindowCaptureMethod.Auto && WindowCaptureSource.IsSupported)
        {
            var (ok, error) = WindowCaptureSource.Probe(window.Handle);
            if (ok)
            {
                return new WindowCaptureSource(name, window.Handle, window.Title, window.ClassName, window.ProcessName);
            }

            if (method == WindowCaptureMethod.Wgc)
            {
                // 用户明确指定 WGC：照做，失败原因留给源的状态显示
                var source = new WindowCaptureSource(name, window.Handle, window.Title, window.ClassName, window.ProcessName);
                source.NoteProbeFailure(error);
                return source;
            }
        }

        return new GdiWindowCaptureSource(name, window.Handle, window.Title, window.ClassName, window.ProcessName, fps,
            DescribeFallbackNote());
    }

    /// <summary>
    /// 为什么没用 WGC。Low 完整性是最容易被误判成"系统禁用 WGC"的一种，所以单独点名。
    /// </summary>
    private static string DescribeFallbackNote()
    {
        if (!Diagnostics.WindowsCapabilities.SupportsWindowCapture)
            return $"本系统 build {Diagnostics.WindowsCapabilities.OsVersion.Build} 不支持 Windows.Graphics.Capture（需要 build {Diagnostics.WindowsCapabilities.MinimumSupportedBuild}+）";

        if (Diagnostics.EnvironmentProbe.IsBelowMedium)
            return $"本进程完整性为 {Diagnostics.EnvironmentProbe.IntegrityName(Diagnostics.EnvironmentProbe.CurrentIntegrity)}，WGC 被系统拒绝（把程序拷到不带 Low 标签的目录即可恢复）";

        if (!WindowCaptureSource.IsSupported) return "本系统不支持 Windows.Graphics.Capture";
        return "WGC 不可用";
    }

    /// <summary>把"为什么没用 WGC"的理由写进状态里，避免排查时只能靠猜。</summary>
    public static string DescribeFallbackReason()
    {
        if (!WindowCaptureSource.IsSupported) return "本系统不支持 Windows.Graphics.Capture";
        var (ok, error) = ProbeAnyWindow();
        return ok ? "WGC 可用" : $"WGC 被系统拒绝（{error}）：{DescribeFallbackNote()}";
    }

    private static (bool Ok, string Error) ProbeAnyWindow()
    {
        var windows = Platform.WindowEnumerator.Enumerate();
        if (windows.Count == 0) return (false, "没有可测试的窗口");
        return WindowCaptureSource.Probe(windows[0].Handle);
    }
}

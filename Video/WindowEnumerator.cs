using System.Diagnostics;
using System.Text;

namespace EsportsDirector.Platform;

/// <summary>
/// 一个可被捕捉的顶层窗口。字段刻意和 OBS 的 window_capture 设置对齐：
/// OBS 存的是 <c>"窗口标题:窗口类名:进程名"</c>，这里也提供同样的字符串（ObsWindowId），
/// 这样以后想从 OBS 的场景备份里迁移设置，可以直接复用。
/// </summary>
public sealed record WindowInfo(
    IntPtr Handle,
    string Title,
    string ClassName,
    uint ProcessId,
    string ProcessName,
    string ExecutablePath,
    bool IsMinimized,
    bool HasOwner,
    RECT Bounds)
{
    /// <summary>OBS 风格的窗口标识：标题:类名:进程名。</summary>
    public string ObsWindowId => $"{Title}:{ClassName}:{ProcessName}";

    public string Display
        => $"{Title}   —   {ProcessName}  [{Bounds.Width}x{Bounds.Height}{(IsMinimized ? ", 已最小化" : string.Empty)}]";

    public override string ToString() => Display;
}

/// <summary>
/// 顶层窗口枚举（对应 OBS 窗口捕捉下拉框里那一串窗口）。
/// 过滤器与 OBS 一致：只保留可见、有标题、未被 DWM 隐身、且尺寸非零的窗口。
/// </summary>
public static class WindowEnumerator
{
    public static IReadOnlyList<WindowInfo> Enumerate(bool includeMinimized = true, bool includeOwnProcess = false)
    {
        var result = new List<WindowInfo>();
        uint ownPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                if (NativeMethods.IsCloaked(hwnd)) return true;

                string title = NativeMethods.GetWindowText(hwnd);
                if (string.IsNullOrWhiteSpace(title)) return true;

                string className = NativeMethods.GetClassName(hwnd);
                if (className is "Progman" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return true;

                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) return true;
                if (!includeOwnProcess && pid == ownPid) return true;

                long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
                bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
                IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
                if (isToolWindow && owner == IntPtr.Zero) return true;

                bool minimized = NativeMethods.IsIconic(hwnd);
                if (minimized && !includeMinimized) return true;

                if (!NativeMethods.GetWindowRect(hwnd, out RECT rect)) return true;
                if (rect.Width <= 0 || rect.Height <= 0) return true;

                var (processName, exePath) = DescribeProcess(pid);
                result.Add(new WindowInfo(hwnd, title, className, pid, processName, exePath, minimized, owner != IntPtr.Zero, rect));
            }
            catch
            {
                // 枚举过程中窗口可能刚好消失，忽略单个失败
            }

            return true;
        }, IntPtr.Zero);

        result.Sort((a, b) =>
        {
            if (a.IsMinimized != b.IsMinimized) return a.IsMinimized ? 1 : -1;
            int byProcess = string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            return byProcess != 0 ? byProcess : string.Compare(a.Title, b.Title, StringComparison.CurrentCulture);
        });

        return result;
    }

    private static readonly Dictionary<uint, (string Name, string Path)> ProcessCache = new();
    private static readonly object ProcessCacheLock = new();

    /// <summary>进程名/路径。加速器之类的进程可能拒绝访问，失败时给出占位串而不是抛异常。</summary>
    public static (string Name, string Path) DescribeProcess(uint pid)
    {
        lock (ProcessCacheLock)
        {
            if (ProcessCache.TryGetValue(pid, out var cached)) return cached;
        }

        string name = "pid:" + pid;
        string path = string.Empty;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            name = process.ProcessName + ".exe";
            try { path = process.MainModule?.FileName ?? string.Empty; } catch { }
        }
        catch
        {
            // 进程已退出或无权限
        }

        var value = (name, path);
        lock (ProcessCacheLock)
        {
            ProcessCache[pid] = value;
        }

        return value;
    }

    public static string DescribeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return "(窗口已关闭)";
        string title = NativeMethods.GetWindowText(hwnd);
        string className = NativeMethods.GetClassName(hwnd);
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        var (name, _) = DescribeProcess(pid);
        var sb = new StringBuilder();
        sb.Append(string.IsNullOrEmpty(title) ? "(无标题)" : title);
        sb.Append(" · ").Append(name);
        if (!string.IsNullOrEmpty(className)) sb.Append(" · ").Append(className);
        return sb.ToString();
    }
}

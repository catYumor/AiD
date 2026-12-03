using System.Runtime.InteropServices;
using EsportsDirector.Platform;

namespace EsportsDirector.Video;

/// <summary>
/// 一块可被整屏采集的显示器（OBS 的 <c>monitor_capture</c> 选项）。
///
/// <para>坐标是**物理像素**（app.manifest 里是 PerMonitorV2，进程不会被 DPI 虚拟化），
/// 与窗口捕捉的 <see cref="WindowInfo.Bounds"/> 同一套坐标系，所以
/// <see cref="DisplayCaptureSource"/> 直接用屏幕 DC 的 BitBlt 就能抄到整块显示器。</para>
/// </summary>
public sealed record DisplayInfo(
    int Index,
    IntPtr Handle,
    string DeviceName,
    RECT Bounds,
    bool IsPrimary)
{
    /// <summary>显示器宽度（物理像素）。</summary>
    public int Width => Bounds.Width;

    /// <summary>显示器高度（物理像素）。</summary>
    public int Height => Bounds.Height;

    /// <summary>界面 / 选择框里显示的名字：<c>显示器 1 (1920×1080)</c>（用户要求的说法）。</summary>
    public string Display => $"显示器 {Index} ({Width}×{Height})";

    public override string ToString() => Display;
}

/// <summary>
/// 显示器枚举（对应 OBS「显示器采集」下拉框里那一串显示器）。
///
/// <para>排序：**主显示器优先**，然后按屏幕坐标 (左、上) 排 —— 这样「显示器 1」在多屏机器上
/// 与 Windows 显示设置里看到的先后基本一致，工程文件里再存 <see cref="DisplayInfo.DeviceName"/>
/// 与边界，读回时不靠序号猜。</para>
/// </summary>
public static class DisplayEnumerator
{
    public static IReadOnlyList<DisplayInfo> Enumerate()
    {
        var raw = new List<(IntPtr Handle, string DeviceName, RECT Bounds, bool IsPrimary)>();

        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                try
                {
                    var info = new NativeMethods.MONITORINFOEX
                    {
                        cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
                    };

                    if (NativeMethods.GetMonitorInfo(monitor, ref info))
                    {
                        // MONITORINFOF_PRIMARY = 1
                        raw.Add((monitor, info.szDevice ?? string.Empty, info.rcMonitor, (info.dwFlags & 1) != 0));
                    }
                }
                catch
                {
                    // 枚举过程中显示器可能刚好被拔掉，忽略单个失败
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 枚举失败 = 0 个显示器；调用方按"没有可采集的显示器"处理，不抛异常
        }

        return raw
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .ThenBy(m => m.Bounds.Width)
            .ThenBy(m => m.Bounds.Height)
            .Select((m, i) => new DisplayInfo(i + 1, m.Handle, m.DeviceName, m.Bounds, m.IsPrimary))
            .ToList();
    }

    /// <summary>按设备名 / 序号 / 边界找一块显示器（工程读回用；找不到返回 null）。</summary>
    public static DisplayInfo? Resolve(string? deviceName, int index, RECT bounds)
    {
        var displays = Enumerate();
        if (displays.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var byName = displays.FirstOrDefault(d => string.Equals(d.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
        }

        if (index >= 1 && index <= displays.Count && bounds.Width <= 0)
            return displays[index - 1];

        if (bounds.Width > 0 && bounds.Height > 0)
        {
            var byBounds = displays.FirstOrDefault(d => d.Bounds.Left == bounds.Left && d.Bounds.Top == bounds.Top
                                                        && d.Width == bounds.Width && d.Height == bounds.Height);
            if (byBounds != null) return byBounds;
        }

        return index >= 1 && index <= displays.Count ? displays[index - 1] : displays[0];
    }
}

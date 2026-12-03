using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using EsportsDirector.Platform;

namespace EsportsDirector.UI;

/// <summary>
/// 窗口落位：把窗口收敛到**它所在那块屏幕**的工作区（已排除任务栏）以内。
///
/// 为什么需要它：CenterScreen / CenterOwner 只保证"居中"，不保证"看得见"。
/// 工作区比窗口还小时（例如 1366x768 的笔记本，或者系统缩放调大了的机器），
/// 居中的结果就是标题栏被顶到屏幕上边缘之外 —— 用户连拖窗口的抓手都没有。
///
/// 做法分两步：
///   1) 构造期（窗口还没显示）：把 Width / Height 收敛到工作区内（只改**初始尺寸**）；
///   2) Loaded（窗口已经定位）：CenterScreen / CenterOwner 是在显示阶段才算 Left / Top 的，
///      所以必须等加载完再把位置夹回工作区（CenterOwner 很容易把子窗口顶到屏幕外）。
///
/// **不要再把 MaxWidth / MaxHeight 设成工作区尺寸**：WPF 的 Max 约束同样作用于最大化，
/// 那会让"最大化"只铺到"工作区 - 48px"，用户看到的就是"最大化不是整个屏幕"（本轮 修）。
/// 最大化交给 Windows 自己按**当前显示器**的工作区铺满；这里只负责普通状态的初始尺寸与位置。
///
/// 位置夹取走 Win32 的物理像素（<c>GetWindowRect</c> + <c>MonitorFromWindow</c> + <c>SetWindowPos</c>），
/// 不经过 WPF 的 DIP 换算 —— 多显示器 / 每屏不同 DPI 时不会因为坐标换算出错而把窗口推到别的屏幕。
/// </summary>
internal static class WindowPlacement
{
    /// <summary>初始尺寸在工作区四周留的边距：不贴边，同时保证标题栏一定落在屏幕内。</summary>
    private const double WorkAreaMargin = 24;

    /// <summary>收敛后的尺寸兜底值（工作区小到离谱时不至于算出 0 或负数）。</summary>
    private const double MinimumSize = 200;

    /// <summary>
    /// 把窗口的**初始**尺寸收敛到工作区内，并挂上 Loaded 做位置夹取。在 <c>InitializeComponent()</c> 之后调用。
    ///
    /// 刻意不再设置 MaxWidth / MaxHeight：见类型注释。窗口被用户手动拉出工作区不再拦，
    /// 但那是用户主动行为；而"最大化铺不满"是产品缺陷。
    /// </summary>
    public static void ClampToWorkArea(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        // 恢复成 WPF 的默认无上限（之前版本在这里写死成"工作区 - 48"，最大化因此铺不满）
        window.MaxWidth = double.PositiveInfinity;
        window.MaxHeight = double.PositiveInfinity;

        Rect work = WorkAreaDips(window);
        double maxWidth = Math.Max(MinimumSize, work.Width - WorkAreaMargin * 2);
        double maxHeight = Math.Max(MinimumSize, work.Height - WorkAreaMargin * 2);

        // WPF 里 Min 优先于 Max：MinWidth / MinHeight 比收敛值还大的话，收敛会整个失效，
        // 所以工作区装不下时连 Min 一起压低 —— 否则小屏机器上这个修复等于没做。
        if (window.MinWidth > maxWidth) window.MinWidth = maxWidth;
        if (window.MinHeight > maxHeight) window.MinHeight = maxHeight;

        if (window.Width > maxWidth) window.Width = maxWidth;
        if (window.Height > maxHeight) window.Height = maxHeight;

        window.Loaded += (_, _) => ClampPosition(window);
    }

    /// <summary>把窗口的 Top / Left 夹进它所在显示器的工作区（物理像素，避开 DPI 换算）。</summary>
    private static void ClampPosition(Window window)
    {
        // 最大化 / 最小化时不要插手位置，让 WPF / Windows 自己管
        if (window.WindowState != WindowState.Normal) return;

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out RECT current)
            || !TryGetWorkAreaPixels(hwnd, out RECT work))
        {
            ClampPositionInDips(window);
            return;
        }

        int width = current.Width;
        int height = current.Height;
        int minLeft = work.Left;
        int minTop = work.Top;
        int maxLeft = Math.Max(minLeft, work.Right - width);
        int maxTop = Math.Max(minTop, work.Bottom - height);

        int left = Math.Clamp(current.Left, minLeft, maxLeft);
        int top = Math.Clamp(current.Top, minTop, maxTop);
        if (left == current.Left && top == current.Top) return;

        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>拿不到 HWND 时的兜底（理论上 Loaded 之后都有；保留给设计器 / 单元测试）。</summary>
    private static void ClampPositionInDips(Window window)
    {
        Rect work = WorkAreaDips(window);
        double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

        double minLeft = work.Left;
        double minTop = work.Top;
        double maxLeft = Math.Max(minLeft, work.Right - width);
        double maxTop = Math.Max(minTop, work.Bottom - height);

        double left = double.IsFinite(window.Left)
            ? window.Left
            : minLeft + Math.Max(0, (work.Width - width) / 2);
        double top = double.IsFinite(window.Top)
            ? window.Top
            : minTop + Math.Max(0, (work.Height - height) / 2);

        double clampedLeft = Math.Clamp(left, minLeft, maxLeft);
        double clampedTop = Math.Clamp(top, minTop, maxTop);
        if (clampedLeft != left) window.Left = clampedLeft;
        if (clampedTop != top) window.Top = clampedTop;
    }

    /// <summary>
    /// 窗口所在显示器的**工作区**（DIP，已排除任务栏）。取的是 <c>MonitorFromWindow</c>，
    /// 不是主显示器 —— 多显示器下窗口在哪块屏幕上就夹到哪块屏幕。
    /// 未显示（HWND 为空）时按窗口 Left / Top 找最近的显示器；两个都还没有就退到主显示器。
    /// </summary>
    internal static Rect WorkAreaDips(Window window)
    {
        if (TryGetWorkAreaPixels(new WindowInteropHelper(window).Handle, out RECT work))
        {
            double scale = DpiScale(window);
            return new Rect(work.Left / scale, work.Top / scale, work.Width / scale, work.Height / scale);
        }

        return SystemParameters.WorkArea;
    }

    /// <summary>
    /// 窗口**可见**边框（DWM 扩展边框）换算成 DIP。最大化时用它和 <see cref="WorkAreaDips"/> 比对：
    /// WPF 的 <c>ActualWidth</c> 含 Win10 之后那圈 8px 透明 resize 边框，会比工作区宽 16px，不能直接比。
    /// </summary>
    internal static Rect VisibleBoundsDips(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return Rect.Empty;

        RECT rect;
        if (NativeMethods.DwmGetWindowAttributeRect(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect, Marshal.SizeOf<RECT>()) != 0
            || rect.Width <= 0 || rect.Height <= 0)
        {
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return Rect.Empty;
        }

        double scale = DpiScale(window);
        return new Rect(rect.Left / scale, rect.Top / scale, rect.Width / scale, rect.Height / scale);
    }

    /// <summary>窗口所在显示器的**工作区**（物理像素；截图取景 / 多显示器判断用）。</summary>
    internal static RECT WorkAreaPixels(Window window)
    {
        if (TryGetWorkAreaPixels(new WindowInteropHelper(window).Handle, out RECT work)) return work;

        // 兜底：主显示器工作区（DIP）换算回物理像素
        Rect dips = SystemParameters.WorkArea;
        double scale = DpiScale(window);
        return new RECT
        {
            Left = (int)Math.Round(dips.Left * scale),
            Top = (int)Math.Round(dips.Top * scale),
            Right = (int)Math.Round(dips.Right * scale),
            Bottom = (int)Math.Round(dips.Bottom * scale),
        };
    }

    private static bool TryGetWorkAreaPixels(IntPtr hwnd, out RECT work)
    {
        IntPtr monitor = hwnd != IntPtr.Zero
            ? NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST)
            : IntPtr.Zero;

        if (monitor == IntPtr.Zero)
        {
            // 还没显示：按主显示器兜底（CenterScreen 也是主显示器）
            var origin = new NativeMethods.POINT { X = 0, Y = 0 };
            monitor = NativeMethods.MonitorFromPoint(origin, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        }

        if (monitor == IntPtr.Zero)
        {
            work = default;
            return false;
        }

        var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            work = default;
            return false;
        }

        work = info.rcWork;
        return work.Width > 0 && work.Height > 0;
    }

    private static double DpiScale(Window window)
    {
        uint dpi = 0;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) dpi = NativeMethods.GetDpiForWindow(hwnd);
        if (dpi == 0)
        {
            try { dpi = (uint)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX); }
            catch { dpi = 96; }
        }

        return dpi is > 0 and <= 768 ? dpi / 96.0 : 1.0;
    }
}
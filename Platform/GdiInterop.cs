using System.Runtime.InteropServices;

namespace EsportsDirector.Platform;

[StructLayout(LayoutKind.Sequential)]
public struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
public struct BITMAPINFO
{
    public BITMAPINFOHEADER bmiHeader;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
    public uint[] bmiColors;
}

/// <summary>
/// GDI 抓窗口所需的接口（OBS 的窗口捕捉 "BitBlt (Windows 7+)" 方法就是走这条路）。
///
/// 为什么保留这条路：Windows.Graphics.Capture 在较新的 Windows 上对未打包应用
/// 会直接返回 E_ACCESSDENIED（本机 26H2/26300 实测如此），而 GDI 路线不需要任何授权，
/// 代价是抓不到独占全屏/硬件覆盖层的内容。OBS 同时具备两种方法并按需回退，这里照做。
/// </summary>
internal static class GdiInterop
{
    public const uint SRCCOPY = 0x00CC0020;

    /// <summary>BitBlt 时把分层窗口（悬停提示窗口 / 部分 GPU 覆盖层）也一起抄进来，OBS 也带这个标志。</summary>
    public const uint CAPTUREBLT = 0x40000000;

    public const uint PW_CLIENTONLY = 0x00000001;
    public const uint PW_RENDERFULLCONTENT = 0x00000002;
    public const uint BI_RGB = 0;
    public const uint DIB_RGB_COLORS = 0;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    /// <summary>GetAncestor 的 GA_ROOT：取窗口的最顶层祖先（判断命中的是不是目标窗口）。</summary>
    internal const uint GA_ROOT = 2;

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetWindowDC(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint flags);

    [DllImport("user32.dll")]
    internal static extern IntPtr WindowFromPoint(NativeMethods.POINT point);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>
    /// 把系统定时器精度提到 1 ms（OBS 采集也这么做）。默认 15.6 ms 的 Sleep 粒度会让
    /// "抓一帧 ~21ms + 睡到 33ms 节拍"变成 45ms 一帧（实测只有 21 fps），
    /// 这是采集节拍问题，不是窗口捕捉本身慢。
    /// </summary>
    [DllImport("winmm.dll")] internal static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")] internal static extern uint timeEndPeriod(uint period);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint startScan, uint scanLines, [Out] byte[] bits, ref BITMAPINFO bmi, uint usage);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    /// <summary>优先用 DWM 的扩展边框（不含窗口投影），拿不到再退回 GetWindowRect。</summary>
    internal static RECT GetCaptureBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT bounds, Marshal.SizeOf<RECT>()) == 0
            && bounds.Width > 0 && bounds.Height > 0)
        {
            return bounds;
        }

        NativeMethods.GetWindowRect(hwnd, out RECT fallback);
        return fallback;
    }

    /// <summary>
    /// 目标窗口在它自己的矩形里是不是**真的露在最上面**（不是被别的窗口盖住）。
    ///
    /// 为什么必须判：GDI 后备路径里的"屏幕 BitBlt"是从桌面上抄那一块矩形 ——
    /// 窗口被盖住时抄到的是**盖住它的那个窗口**（实测：抓 AiD 窗口却抄到了前台浏览器），
    /// 用户看到的就是"抓到了错误的窗口"。判成被遮挡时改走 PrintWindow（能拿到被遮挡窗口自己的内容），
    /// PrintWindow 不可用/太慢时才保留上一帧，绝不把别的窗口当成目标。
    ///
    /// 采样中心 + 四角内缩 5 个点，要求**全部**命中目标窗口（ChildWindowFromPoint 的命中
    /// 用 GetAncestor(GA_ROOT) 归到顶层窗口）；点被任务栏/别的窗口盖住就算遮挡（保守策略）。
    /// </summary>
    internal static bool IsWindowUnoccluded(IntPtr hwnd, RECT bounds)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsCloaked(hwnd)) return false;

        int width = bounds.Width;
        int height = bounds.Height;
        if (width <= 0 || height <= 0) return false;

        int inset = Math.Clamp(Math.Min(width, height) / 10, 2, 8);
        int left = bounds.Left, top = bounds.Top;
        Span<(int X, int Y)> points = stackalloc (int, int)[5]
        {
            (left + width / 2, top + height / 2),
            (left + inset, top + inset),
            (left + width - 1 - inset, top + inset),
            (left + inset, top + height - 1 - inset),
            (left + width - 1 - inset, top + height - 1 - inset),
        };

        foreach (var point in points)
        {
            IntPtr hit = WindowFromPoint(new NativeMethods.POINT { X = point.X, Y = point.Y });
            if (hit == IntPtr.Zero) return false;
            if (GetAncestor(hit, GA_ROOT) != hwnd) return false;
        }

        return true;
    }

    internal static BITMAPINFO CreateBitmapInfo(int width, int height)
    {
        return new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,      // 负高度 = 自上而下，和 WGC 的帧布局一致
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
                biSizeImage = (uint)(width * height * 4),
                biClrUsed = 0,
                biClrImportant = 0,
            },
            bmiColors = new uint[256],
        };
    }
}

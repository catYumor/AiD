using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Platform;

namespace EsportsDirector.Diagnostics;

/// <summary>
/// 自检自带的**静止捕捉目标窗口**：自检不再需要外部记事本 / cmd 窗口来充当"可捕捉的窗口"。
///
/// <para>要点（缺一不可）：</para>
/// <list type="bullet">
///   <item>标题固定 <see cref="TargetTitle"/>，选择逻辑按标题匹配它；</item>
///   <item><c>ShowActivated=false</c> + 没有 TextBox / 光标 / 动画 / 定时器 → 绝不抢键盘焦点，
///         内容渲染一次后不再变化，WGC 的"静态窗口帧龄 ≥ 1s"断言自然成立；</item>
///   <item>640×360、主屏工作区左下角（左边 / 底边各留 40 DIP）→ 完整可见、不占据桌面中央；</item>
///   <item>测试图案用 <see cref="DrawingVisual"/> 一次性画进 <see cref="RenderTargetBitmap"/>，
///         再交给 <see cref="Image"/> 显示 —— 之后没有任何重绘来源。</item>
/// </list>
/// </summary>
internal sealed class SelfTestCaptureTarget : Window
{
    /// <summary>窗口标题。选择逻辑按它匹配（见 <see cref="FindWindowInfoByTitle"/>）。</summary>
    public const string TargetTitle = "AiD 自检捕捉目标";

    public const int TargetWidth = 640;
    public const int TargetHeight = 360;

    /// <summary>离主屏工作区左边 / 底边的距离（DIP）。</summary>
    private const int EdgeMargin = 40;

    /// <summary>关闭前记下 HWND：关闭后 <see cref="WindowInteropHelper.Handle"/> 会归零，断言无残留时还要用它。</summary>
    private IntPtr _closedHandle = IntPtr.Zero;

    private SelfTestCaptureTarget()
    {
        Title = TargetTitle;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        // 关键：绝不激活（不抢键盘焦点）。配合无光标、无动画的静态内容，
        // WGC 不会因激活 / 光标闪烁 / 重绘持续出新帧。
        ShowActivated = false;
        Topmost = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = TargetWidth;
        Height = TargetHeight;
        Background = new SolidColorBrush(Color.FromRgb(0x08, 0x12, 0x1C));
        Content = BuildStaticPattern();
        PlaceAtPrimaryWorkAreaBottomLeft();
    }

    /// <summary>窗口句柄：显示前是 0；关闭后返回关闭前记下的值（便于断言"已销毁"）。</summary>
    public IntPtr CaptureHandle
        => _closedHandle != IntPtr.Zero ? _closedHandle : new WindowInteropHelper(this).Handle;

    public static SelfTestCaptureTarget Create() => new();

    /// <summary>显示窗口但不激活。ShowActivated=false 由 WPF 用 SW_SHOWNOACTIVATE 实现。</summary>
    public void ShowWithoutActivation()
    {
        Show();
        UpdateLayout();
    }

    /// <summary>转成窗口枚举同款结构，供捕捉源 / 选择逻辑使用（字段全部取自 Win32 实际值）。</summary>
    public WindowInfo ToWindowInfo()
    {
        IntPtr hwnd = CaptureHandle;
        NativeMethods.GetWindowRect(hwnd, out RECT bounds);
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        var (processName, executablePath) = WindowEnumerator.DescribeProcess(pid);
        return new WindowInfo(
            hwnd,
            NativeMethods.GetWindowText(hwnd),
            NativeMethods.GetClassName(hwnd),
            pid,
            processName,
            executablePath,
            NativeMethods.IsIconic(hwnd),
            false,
            bounds);
    }

    /// <summary>按标题在本进程的 WPF 窗口里找内置捕捉目标（找不到 = 已关闭 / 没显示）。</summary>
    public static SelfTestCaptureTarget? FindByTitle()
        => Application.Current?.Windows
            .OfType<SelfTestCaptureTarget>()
            .FirstOrDefault(window => string.Equals(window.Title, TargetTitle, StringComparison.Ordinal));

    /// <summary>按标题找内置捕捉目标并转成 <see cref="WindowInfo"/>；给选择逻辑用。</summary>
    public static WindowInfo? FindWindowInfoByTitle() => FindByTitle()?.ToWindowInfo();

    /// <summary>是否还有显示中的内置捕捉目标（用例结束后的"无残留"断言）。</summary>
    public static bool IsAnyOpen()
        => Application.Current?.Windows
            .OfType<SelfTestCaptureTarget>()
            .Any(window => window.IsVisible) == true;

    /// <summary>关闭窗口；先记住 HWND，供"用例结束后已关闭 / 无残留"断言使用。</summary>
    public void CloseTarget()
    {
        _closedHandle = new WindowInteropHelper(this).Handle;
        Close();
    }

    /// <summary>主屏工作区左下角：Left=40、Top=工作区底 - 360 - 40，确保完整可见。</summary>
    private void PlaceAtPrimaryWorkAreaBottomLeft()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + EdgeMargin;
        double preferredTop = workArea.Bottom - TargetHeight - EdgeMargin;
        Top = Math.Max(workArea.Top + EdgeMargin, preferredTop);
    }

    /// <summary>
    /// 一次性画好静态测试图案（渐变 + 网格 + 标题），冻结成位图交给 Image。
    /// 这里**没有** TextBox / 光标 / 动画 / 定时器：创建之后内容不会再变。
    /// </summary>
    private static Image BuildStaticPattern()
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, TargetWidth, TargetHeight);
            var background = new LinearGradientBrush(
                Color.FromRgb(0x06, 0x16, 0x24),
                Color.FromRgb(0x16, 0x5A, 0x78),
                new Point(0, 0),
                new Point(1, 1));
            background.Freeze();
            dc.DrawRectangle(background, null, area);

            // 40 DIP 一格的细网格 + 每 120 DIP 一条亮线：既有细节又完全静止。
            var minorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x3C, 0x6C, 0xC8, 0xE0)), 1);
            minorPen.Freeze();
            var majorPen = new Pen(new SolidColorBrush(Color.FromArgb(0x78, 0x8C, 0xE0, 0xF0)), 1.5);
            majorPen.Freeze();

            for (int x = 40; x < TargetWidth; x += 40)
                dc.DrawLine(x % 120 == 0 ? majorPen : minorPen, new Point(x, 0), new Point(x, TargetHeight));
            for (int y = 40; y < TargetHeight; y += 40)
                dc.DrawLine(y % 120 == 0 ? majorPen : minorPen, new Point(0, y), new Point(TargetWidth, y));

            var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(0x7F, 0xD8, 0xEF)), 2);
            borderPen.Freeze();
            dc.DrawRectangle(null, borderPen, new Rect(1, 1, TargetWidth - 2, TargetHeight - 2));

            var crosshairPen = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xCF, 0xF3, 0xFF)), 1);
            crosshairPen.Freeze();
            var center = new Point(TargetWidth / 2.0, TargetHeight / 2.0);
            dc.DrawLine(crosshairPen, new Point(center.X - 18, center.Y), new Point(center.X + 18, center.Y));
            dc.DrawLine(crosshairPen, new Point(center.X, center.Y - 18), new Point(center.X, center.Y + 18));

            var title = MakeText("AiD SELFTEST TARGET", 38, FontWeights.Bold, Colors.White);
            dc.DrawText(title, new Point((TargetWidth - title.Width) / 2, 112));

            var subtitle = MakeText("STATIC PATTERN  ·  640 x 360", 18, FontWeights.Normal,
                Color.FromRgb(0xA8, 0xE4, 0xF4));
            dc.DrawText(subtitle, new Point((TargetWidth - subtitle.Width) / 2, 172));
        }

        var bitmap = new RenderTargetBitmap(TargetWidth, TargetHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return image;
    }

    private static FormattedText MakeText(string text, double size, FontWeight weight, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            1.0);
    }
}
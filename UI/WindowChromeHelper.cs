using System.Windows;
using System.Windows.Shell;

namespace EsportsDirector.UI;

/// <summary>
/// 无标题栏窗口（<c>WindowStyle=None</c> + <c>ResizeMode=CanResize</c>）共用的 <see cref="WindowChrome"/> 修法。
///
/// <para>**缺陷**：这两个属性会保留 <c>WS_THICKFRAME</c>，Windows 把顶部 resize frame 画成 7px 浅色
/// （本机实测 <c>#F3F3F3</c>）。WPF 的 <c>Background</c> 只覆盖 client 区，盖不到这块**非客户区**；
/// 它在可视树里也不存在，只有"内容是否铺满窗口 / 屏幕像素"能抓到。</para>
///
/// <para>**修法**：<c>CaptionHeight=0</c>（不要系统标题栏，顶部拖动仍由
/// <see cref="EditorChrome.AttachWindowDrag"/> 负责）、<c>GlassFrameThickness=0</c>（不要 Aero 玻璃边）、
/// <c>CornerRadius=0</c>、<c>UseAeroCaptionButtons=false</c>。
/// 客户区从此铺满整个窗口，深色背景一直画到边。**不要改回 AllowsTransparency**：那会丢掉硬件合成与 DWM 阴影。</para>
///
/// <para><c>ResizeBorderThickness</c> 按窗口原本的 <see cref="Window.ResizeMode"/> 决定：
/// <c>CanResize</c> / <c>CanResizeWithGrip</c> 给 6px（四边 / 四角仍可缩放）；
/// <c>NoResize</c> 给 0（推流 / 色板这类固定尺寸弹窗保持原行为，不因为挂 WindowChrome 反而能拖边缩放）。</para>
///
/// <para>控制台 / 规则编辑 / 游戏信息编辑 / 各类对话框全部走这一份实现（1.0.13 起），
/// 不要再在某个窗口里私有一份 <c>AttachWindowChrome</c>。</para>
/// </summary>
internal static class WindowChromeHelper
{
    /// <summary>
    /// 给 <paramref name="window"/> 挂上窗口 chrome：客户区铺满窗口、四边缩放保留。
    /// 必须在窗口 <c>Show()</c> 之前调用（构造函数里最合适）。
    /// </summary>
    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        // 固定尺寸的弹窗（NoResize）不能因为挂了 WindowChrome 就多出可拖拽的 resize 热区；
        // 可缩放窗口仍保留 6px 的四边 / 四角热区。
        double resizeBorder = window.ResizeMode == ResizeMode.NoResize ? 0 : 6;

        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(resizeBorder),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
    }
}
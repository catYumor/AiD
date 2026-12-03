using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EsportsDirector.UI;

/// <summary>
/// 2.3.2（用户要求）：独立推流预览窗口。
///
/// <para>它和主窗口预览共用同一个 <see cref="WriteableBitmap"/>（不是第二个 sink）：
/// 主窗口的合成帧照常写进位图，这个窗口只是另一个显示端，所以不会多一次 1920×1080 拷贝，
/// 失焦 / 被遮住 / 主窗口录入信息时也继续更新。</para>
///
/// <para>约束：1280×720 固定、无边框、不置顶、有任务栏图标、无关闭按钮、不可点击穿透；
/// 按住画面任意位置拖动。没有 Owner（有 Owner 的 WPF 窗口不会显示任务栏按钮），
/// 自动关闭由 <see cref="MainWindow"/> 的 Closing 负责。</para>
/// </summary>
public sealed class StandalonePreviewWindow : Window
{
    private readonly Image _image;

    public StandalonePreviewWindow(ImageSource? initialSource)
    {
        Title = "AiD 推流预览";
        Width = 1280;
        Height = 720;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Topmost = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Black;
        WindowChromeHelper.Attach(this);

        if (Application.Current?.MainWindow?.Icon is ImageSource icon) Icon = icon;

        _image = new Image
        {
            Source = initialSource,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        Content = new Grid
        {
            Background = Brushes.Black,
            Children = { _image },
        };

        // 只靠任务栏关闭；按住画面任意位置拖动窗口。
        Cursor = Cursors.SizeAll;
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            try { DragMove(); }
            catch (InvalidOperationException) { /* 鼠标已松开 / 窗口正在关闭 */ }
        };
    }

    public ImageSource? PreviewSource
    {
        get => _image.Source;
        set => _image.Source = value;
    }
}

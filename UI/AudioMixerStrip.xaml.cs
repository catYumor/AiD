using System.Windows;
using System.Windows.Controls;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 混音器里的一条通道（OBS 的混音器条目）：名字、推子、dB 数值、静音、电平表。
/// DataContext 就是那个音频源，所以推子/静音直接双向绑到源上，
/// 每条通道各自改各自的音量，互不干扰。
///
/// 尺寸刻意做得窄（88 px）并且推子高度可配：主窗口的「音频源」面板是窄栏，
/// 多条通道要能自动换行排进去；控制台里则可以用高一点的推子。
/// </summary>
public partial class AudioMixerStrip : UserControl
{
    /// <summary>推子与电平表的高度（默认 96，主窗口音频源面板用 72）。</summary>
    public static readonly DependencyProperty FaderHeightProperty = DependencyProperty.Register(
        nameof(FaderHeight),
        typeof(double),
        typeof(AudioMixerStrip),
        new PropertyMetadata(96.0));

    /// <summary>
    /// 主输出模式：隐藏右上角的「✕」（主输出不能删除），其余一切（宽度 / 标签行高 / 推子 /
    /// 电平表 / 静音按钮 / 字号）都走同一个模板，所以和每一路源的推子**尺寸完全一致**。
    /// </summary>
    public static readonly DependencyProperty IsMasterProperty = DependencyProperty.Register(
        nameof(IsMaster),
        typeof(bool),
        typeof(AudioMixerStrip),
        new PropertyMetadata(false, (d, _) => ((AudioMixerStrip)d).ApplyMasterMode()));

    public AudioMixerStrip()
    {
        InitializeComponent();
        ApplyMasterMode();
    }

    public double FaderHeight
    {
        get => (double)GetValue(FaderHeightProperty);
        set => SetValue(FaderHeightProperty, value);
    }

    public bool IsMaster
    {
        get => (bool)GetValue(IsMasterProperty);
        set => SetValue(IsMasterProperty, value);
    }

    private void ApplyMasterMode()
    {
        // 自检/截图会读这些尺寸来断言"主输出与其它推子完全相同"
        if (RemoveButton == null) return;
        RemoveButton.Visibility = IsMaster ? Visibility.Collapsed : Visibility.Visible;
        RemoveButton.IsHitTestVisible = !IsMaster;
    }

    /// <summary>探针：标签行（固定 30px）的实际高度 —— 断言主输出与普通推子一致。</summary>
    internal double NameRowHeightForProbe => NameRow.ActualHeight;

    /// <summary>探针：推子相对整条推子的顶端偏移（标签行高度不同会在这里露馅）。</summary>
    internal double FaderTopForProbe
        => FaderSlider.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0)).Y;

    /// <summary>探针：dB 文字相对整条推子的顶端偏移。</summary>
    internal double VolumeTopForProbe
        => VolumeTextBlock.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0)).Y;

    /// <summary>探针：推子控件的实际高 / 宽。</summary>
    internal double FaderHeightForProbe => FaderSlider.ActualHeight;

    internal double FaderWidthForProbe => FaderSlider.ActualWidth;

    /// <summary>探针：静音按钮的实际宽 / 高。</summary>
    internal double MuteWidthForProbe => MuteToggleButton.ActualWidth;

    internal double MuteHeightForProbe => MuteToggleButton.ActualHeight;

    /// <summary>探针：移除按钮是否显示（主输出应为 false）。</summary>
    internal bool RemoveButtonVisibleForProbe => RemoveButton.Visibility == Visibility.Visible;

    /// <summary>探针：这条通道绑到的源（自检断言"联动音频真的出现在混音器里"）。</summary>
    internal AudioSourceBase? SourceForProbe => DataContext as AudioSourceBase;

    /// <summary>探针：推子控件本身（断言音量改动会反映到推子上）。</summary>
    internal Slider FaderForProbe => FaderSlider;

    /// <summary>探针：静音开关（断言静音绑到源上）。</summary>
    internal System.Windows.Controls.Primitives.ToggleButton MuteForProbe => MuteToggleButton;

    /// <summary>点 ✕ 时请求移除该源（由主窗口统一处理，因为混音器只有引用）。</summary>
    public event Action<AudioSourceBase>? RemoveRequested;

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AudioSourceBase source) return;

        // 混音器只持有源的引用，真正移除的动作交给主窗口统一做（还要从场景/列表里摘掉）
        if (RemoveRequested != null)
        {
            RemoveRequested.Invoke(source);
            return;
        }

        if (Window.GetWindow(this) is MainWindow main) main.RemoveSource(source);
    }
}

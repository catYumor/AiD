using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace EsportsDirector.UI;

/// <summary>
/// 2.3.2（用户要求）：左轮弹轮式只读流程轨道。
///
/// <para>当前状态**始终固定在控件正中间**；前后状态像弹轮一样排在两侧的弧线上，
/// 切状态时所有格子用带加速度的缓动旋转 / 平移到新位置，黄色遮罩始终在中心。
/// 不像普通横向滚条那样“当前项会跑到边上”。</para>
///
/// <para>只读：不响应点击，手动跳转不在这里。</para>
/// </summary>
public sealed class FlowStateRail : UserControl
{
    private const double RailHeight = 52;
    // 黄遮罩固定宽度：不随文字长度变化；文字统一在固定宽度里省略。
    private const double ChipWidth = 82;
    private const double PillWidth = 96;
    private const double AnimationMs = 300;

    private readonly Canvas _canvas;
    private readonly Border _pill;
    private readonly Path _arc;
    private readonly Dictionary<string, Chip> _chips = new(StringComparer.Ordinal);
    private readonly List<string> _steps = new();
    private string? _current;
    private int _currentIndex = -1;
    private bool _built;

    private sealed class Chip
    {
        public required Border Root { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Translate { get; init; }
    }

    public FlowStateRail()
    {
        Height = RailHeight;
        ClipToBounds = true;
        _canvas = new Canvas { Height = RailHeight, ClipToBounds = true };
        _arc = new Path
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C)),
            StrokeThickness = 1,
            IsHitTestVisible = false,
            Opacity = .65,
        };
        _pill = new Border
        {
            Width = PillWidth,
            Height = 26,
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(0),
            IsHitTestVisible = false,
            Opacity = 0,
        };
        _canvas.Children.Add(_arc);
        _canvas.Children.Add(_pill);
        Content = _canvas;
        SizeChanged += (_, _) => Layout(animate: false);
        Loaded += (_, _) => Layout(animate: false);
    }

    public void SetState(IReadOnlyList<string> steps, string? current, bool animate = true)
    {
        bool structureChanged = _steps.Count != steps.Count || !_steps.SequenceEqual(steps);
        if (structureChanged)
        {
            _steps.Clear();
            _steps.AddRange(steps);
            Rebuild();
        }

        string? oldCurrent = _current;
        _current = current;
        _currentIndex = current == null ? -1 : _steps.IndexOf(current);
        if (_currentIndex < 0) _currentIndex = 0;
        Layout(animate && !structureChanged && oldCurrent != null);
    }

    private void Rebuild()
    {
        _canvas.Children.Clear();
        _canvas.Children.Add(_arc);
        _canvas.Children.Add(_pill);
        _chips.Clear();

        for (int i = 0; i < _steps.Count; i++)
        {
            var text = new TextBlock
            {
                Text = _steps[i],
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var scale = new ScaleTransform(1, 1);
            var translate = new TranslateTransform();
            var border = new Border
            {
                Child = text,
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(7, 4, 7, 4),
                Width = ChipWidth,
                Background = Brushes.Transparent,
                RenderTransform = new TransformGroup
                {
                    Children = { scale, translate },
                },
                RenderTransformOrigin = new Point(.5, .5),
                Opacity = .45,
                IsHitTestVisible = false,
            };
            _chips[_steps[i]] = new Chip { Root = border, Scale = scale, Translate = translate };
            _canvas.Children.Add(border);
        }
        _built = true;
    }

    private void Layout(bool animate)
    {
        if (!_built || _steps.Count == 0) return;
        double width = Math.Max(1, ActualWidth > 1 ? ActualWidth : 520);
        double center = width / 2;
        double spacing = Math.Min(112, Math.Max(76, width / 5.4));

        // 背景直线：当前状态在中心，所以这里就是弧线在中心点的切线（水平线）。
        double arcWidth = Math.Min(width - 24, spacing * 5.4);
        double lineY = 24;
        _arc.Data = new PathGeometry(new[]
        {
            new PathFigure(new Point(center - arcWidth / 2, lineY),
                new PathSegment[]
                {
                    new LineSegment(new Point(center + arcWidth / 2, lineY), true),
                }, false),
        });
        _arc.Width = width;
        _arc.Height = RailHeight;
        Canvas.SetLeft(_arc, 0);
        Canvas.SetTop(_arc, 0);

        int active = Math.Clamp(_currentIndex, 0, _steps.Count - 1);
        bool hasActive = _current != null && _chips.ContainsKey(_current);

        for (int i = 0; i < _steps.Count; i++)
        {
            Chip chip = _chips[_steps[i]];
            int relative = i - active;
            int abs = Math.Abs(relative);

            // 焦点 ±2 个完整可见；更远的退到边缘淡出。
            bool visible = abs <= 2;
            double targetOpacity = !hasActive ? .4 : abs == 0 ? 1 : Math.Max(0, .55 - abs * .13);
            double targetScale = !hasActive ? .9 : abs == 0 ? 1.0 : Math.Max(.72, .9 - abs * .06);
            double targetY = !hasActive ? 16 : abs == 0 ? 13.5 : 11.5 + abs * 0.5;

            if (animate)
            {
                chip.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(chip.Root.Opacity, targetOpacity,
                    TimeSpan.FromMilliseconds(AnimationMs))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                });
                chip.Scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(chip.Scale.ScaleX, targetScale, TimeSpan.FromMilliseconds(AnimationMs))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
                chip.Scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(chip.Scale.ScaleY, targetScale, TimeSpan.FromMilliseconds(AnimationMs))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
                chip.Translate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(chip.Translate.Y, targetY, TimeSpan.FromMilliseconds(AnimationMs))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            }
            else
            {
                chip.Root.BeginAnimation(OpacityProperty, null);
                chip.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                chip.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                chip.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                chip.Root.Opacity = targetOpacity;
                chip.Scale.ScaleX = targetScale;
                chip.Scale.ScaleY = targetScale;
                chip.Translate.Y = targetY;
            }

            chip.Root.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            // 固定宽度：状态位 / 黄遮罩都不随文字数量变宽变窄。
            Canvas.SetLeft(chip.Root, center - ChipWidth / 2);
            Canvas.SetTop(chip.Root, 0);
            double targetX = relative * spacing;
            if (animate)
            {
                // 关键：X 也要做动画，否则状态位会“跳”到新位置（之前只动了 Y / 缩放 / 透明度）。
                double fromX = chip.Translate.X;
                chip.Translate.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(fromX, targetX, TimeSpan.FromMilliseconds(AnimationMs))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                        FillBehavior = FillBehavior.Stop,
                    });
            }
            else
            {
                chip.Translate.BeginAnimation(TranslateTransform.XProperty, null);
            }
            chip.Translate.X = targetX;

            bool activeChip = hasActive && abs == 0;
            if (chip.Root.Child is TextBlock text)
            {
                text.Foreground = activeChip
                    ? new SolidColorBrush(Color.FromRgb(0x00, 0x00, 0x00))
                    : new SolidColorBrush(Color.FromRgb(0x7E, 0x7E, 0x7E));
                text.FontWeight = activeChip ? FontWeights.SemiBold : FontWeights.Normal;
            }

            if (activeChip)
            {
                // 黄遮罩宽度固定，只移动位置，不随文字数量改变。
                _pill.BeginAnimation(WidthProperty, null);
                _pill.Width = PillWidth;
                Canvas.SetLeft(_pill, center - PillWidth / 2);
                Canvas.SetTop(_pill, 11);
                _pill.Opacity = 1;
            }
        }
    }

    internal IReadOnlyList<string> StepTextsForProbe => _steps;
    internal string? CurrentStepForProbe => _current;
    internal int CurrentIndexForProbe => _currentIndex;
}


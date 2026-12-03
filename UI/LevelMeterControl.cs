using System.Windows;
using System.Windows.Media;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 电平表。参考 OBS 的 obs_volmeter：双声道、dB 刻度、按位置配色
/// （绿 &lt; -18 dB，黄 -18…-6 dB，红 &gt; -6 dB），另有峰值保持标记。
///
/// 实现上刻意用 FrameworkElement.OnRender 自己画：每帧只有一个矩形填充，
/// 比用一堆 Border 做动画轻得多，30 Hz 刷新对 CPU 几乎无感。
/// </summary>
public sealed class LevelMeterControl : FrameworkElement
{
    private static readonly List<WeakReference<LevelMeterControl>> Live = new();
    private static readonly object LiveLock = new();

    private static readonly Brush GreenBrush = new SolidColorBrush(Color.FromRgb(0x5C, 0xB8, 0x5C));
    private static readonly Brush YellowBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0xA0, 0x32));
    private static readonly Brush RedBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0x50, 0x4D));
    private static readonly Brush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    private static readonly Pen HoldPen = new(new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)), 2);
    private static readonly Pen BackgroundPen = new(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), 1);

    static LevelMeterControl()
    {
        GreenBrush.Freeze();
        YellowBrush.Freeze();
        RedBrush.Freeze();
        BackgroundBrush.Freeze();
        HoldPen.Freeze();
        BackgroundPen.Freeze();
    }

    public LevelMeterControl()
    {
        lock (LiveLock)
        {
            Live.RemoveAll(reference => !reference.TryGetTarget(out _));
            Live.Add(new WeakReference<LevelMeterControl>(this));
        }

        Unloaded += (_, _) =>
        {
            lock (LiveLock) Live.RemoveAll(reference => !reference.TryGetTarget(out var target) || target == this);
        };
    }

    public static readonly DependencyProperty MeterProperty = DependencyProperty.Register(
        nameof(Meter),
        typeof(PeakMeter),
        typeof(LevelMeterControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public PeakMeter? Meter
    {
        get => (PeakMeter?)GetValue(MeterProperty);
        set => SetValue(MeterProperty, value);
    }

    public static readonly DependencyProperty MinimumDbProperty = DependencyProperty.Register(
        nameof(MinimumDb),
        typeof(double),
        typeof(LevelMeterControl),
        new FrameworkPropertyMetadata(-60.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>表头下限（dB）。低于它的电平都压在底部。</summary>
    public double MinimumDb
    {
        get => (double)GetValue(MinimumDbProperty);
        set => SetValue(MinimumDbProperty, value);
    }

    /// <summary>由界面定时器统一调用，避免每个控件各自开 Timer。</summary>
    public static void InvalidateAll()
    {
        lock (LiveLock)
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                if (!Live[i].TryGetTarget(out var control))
                {
                    Live.RemoveAt(i);
                    continue;
                }

                if (control.IsVisible) control.InvalidateVisual();
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 18 : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height) ? 90 : availableSize.Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 1 || height <= 1) return;

        dc.DrawRectangle(BackgroundBrush, BackgroundPen, new Rect(0, 0, width, height));

        var meter = Meter;
        if (meter == null) return;

        double gap = 2;
        double barWidth = Math.Max(1, (width - gap - 2) / 2);
        DrawBar(dc, meter.PeakLeft, meter.HoldLeft, 1, barWidth, height);
        DrawBar(dc, meter.PeakRight, meter.HoldRight, 1 + barWidth + gap, barWidth, height);
    }

    private void DrawBar(DrawingContext dc, double peak, double hold, double x, double width, double height)
    {
        double lit = Fraction(VolumeMath.MulToDb(peak));
        double litTop = height - lit * height;

        Band(dc, x, width, height, litTop, -100, -18, GreenBrush);
        Band(dc, x, width, height, litTop, -18, -6, YellowBrush);
        Band(dc, x, width, height, litTop, -6, 0, RedBrush);

        if (hold > 0)
        {
            double holdY = height - Fraction(VolumeMath.MulToDb(hold)) * height;
            holdY = Math.Clamp(holdY, 1, height - 2);
            dc.DrawLine(HoldPen, new Point(x, holdY), new Point(x + width, holdY));
        }
    }

    private void Band(DrawingContext dc, double x, double width, double height, double litTop, double fromDb, double toDb, Brush brush)
    {
        double topOfBand = height - Fraction(toDb) * height;
        double bottomOfBand = height - Fraction(fromDb) * height;
        double top = Math.Max(topOfBand, litTop);
        if (top >= bottomOfBand) return;
        dc.DrawRectangle(brush, null, new Rect(x, top, width, bottomOfBand - top));
    }

    /// <summary>dB → 0..1 的表头位置。</summary>
    private double Fraction(double db)
    {
        double minimum = MinimumDb;
        if (db <= minimum) return 0;
        if (db >= 0) return 1;
        return (db - minimum) / (0 - minimum);
    }
}

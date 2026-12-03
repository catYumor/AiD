using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EsportsDirector.Core;

namespace EsportsDirector.UI;

/// <summary>
/// 把一个视频源接到 WPF 上显示。对应 OBS 里 "source → 渲染" 的那一步。
///
/// 线程模型（0.2.2 起）：帧数据由源持有（<c>VideoSource.WithLatestFrame</c>），
/// 这里只做"最多排一次 UI 更新"的节流：
///   采集线程 → FramePublished（若已排队则直接丢帧，因为槽里永远是最新的）→ UI 线程 Flush
///   UI 线程 → WithLatestFrame(把源缓冲写进 WriteableBitmap)
/// 好处是**不需要在采集线程和目标缓冲之间做交接与归还**，也不会出现"排队等旧帧"。
/// </summary>
public sealed class VideoSourcePresenter : IDisposable
{
    private readonly VideoSource _source;
    private readonly Dispatcher _dispatcher;
    private readonly Image _image;
    private int _updateQueued;
    private WriteableBitmap? _bitmap;
    private bool _disposed;

    public VideoSourcePresenter(VideoSource source, Dispatcher dispatcher)
    {
        _source = source;
        _dispatcher = dispatcher;
        _image = new Image
        {
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
            StretchDirection = StretchDirection.Both,
        };
        source.FramePublished += OnFramePublished;
    }

    public VideoSource Source => _source;

    public Image Element => _image;

    /// <summary>画面尺寸变化时触发（场景项需要据此重算缩放）。</summary>
    public event Action<VideoSourcePresenter>? BitmapResized;

    public int PixelWidth => _bitmap?.PixelWidth ?? 0;

    public int PixelHeight => _bitmap?.PixelHeight ?? 0;

    private void OnFramePublished(VideoSource source)
    {
        if (_disposed) return;

        // 已经排了一次更新就丢帧：源槽里永远是最新帧，等这次 Flush 取到的就是最新的
        if (Interlocked.Exchange(ref _updateQueued, 1) != 0) return;

        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Flush));
        }
        catch
        {
            Interlocked.Exchange(ref _updateQueued, 0);
        }
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _updateQueued, 0);
        if (_disposed) return;

        try
        {
            _source.WithLatestFrame(snapshot =>
            {
                if (_bitmap == null || _bitmap.PixelWidth != snapshot.Width || _bitmap.PixelHeight != snapshot.Height)
                {
                    _bitmap = new WriteableBitmap(snapshot.Width, snapshot.Height, 96, 96, PixelFormats.Bgra32, null);
                    _image.Source = _bitmap;
                    BitmapResized?.Invoke(this);
                }

                _bitmap.WritePixels(
                    new System.Windows.Int32Rect(0, 0, snapshot.Width, snapshot.Height),
                    snapshot.Buffer,
                    snapshot.Stride,
                    0);

                return true;
            }, false);
        }
        catch
        {
            // 采集线程上的异常绝不能冒泡；UI 线程这里同样不能因为一次绘制失败就崩掉
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.FramePublished -= OnFramePublished;
    }
}

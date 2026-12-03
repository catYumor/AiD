using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EsportsDirector.Core;

namespace EsportsDirector.Video;

/// <summary>
/// **本地图片文件源**（OBS 的 <c>image_source</c>）：把一张静态图片作为画面源。
///
/// <para>实现方式与其它视频源一致：解出一帧 BGRA 后 <see cref="VideoSource.PublishFrame"/> 一次，
/// 之后「最新帧」槽一直保留它 —— 合成器 / 预览 / 录制每次都读同一帧，所以静态画面不需要重复解码。
/// 换图（<see cref="SetFile"/>）会重新解码并再发布一帧。</para>
///
/// <para>支持 WPF 解码器认识的所有格式（png / jpg / bmp / gif / tif / ico…），透明通道会被保留
/// （alpha 不强制刷 255 —— 图片源的透明区域在合成画布上应保持透明）。</para>
/// </summary>
public sealed class ImageFileSource : VideoSource
{
    /// <summary>打不开图片时的状态前缀（自检用它断言错误路径不崩）。</summary>
    public const string OpenFailedPrefix = "打开失败：";

    private readonly object _gate = new();
    private volatile string _filePath;
    private volatile string _loadError = string.Empty;

    public ImageFileSource(string name, string filePath) : base(name)
    {
        _filePath = filePath;
        Status = "未加载图片";
    }

    public override SourceKind Kind => SourceKind.MediaImage;

    /// <summary>列表行里显示 ⚙（1.0.95：换图）。</summary>
    public override bool HasSettings => true;

    /// <summary>图片文件的绝对路径（工程文件里存它）。</summary>
    public string FilePath => _filePath;

    /// <summary>最近一次加载失败的原因（空 = 没失败过）。</summary>
    public string LoadError => _loadError;

    public override void Start()
    {
        if (IsDisposed) return;
        Load();
    }

    public override void Stop()
    {
        // 静态源没有线程：停止 = 只是状态回到「已停止」，但保留最后一帧供合成器继续读
        //（与"停止窗口捕捉后保留上一帧"的产品行为一致，也让 Stop/Start 可逆）。
        Status = "已停止";
    }

    /// <summary>换一张图：重新解码并发布新的一帧。</summary>
    public void SetFile(string filePath)
    {
        if (string.Equals(_filePath, filePath, StringComparison.OrdinalIgnoreCase)) return;
        lock (_gate)
        {
            _filePath = filePath;
        }

        Load();
    }

    private void Load()
    {
        lock (_gate)
        {
            string path = _filePath;
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    _loadError = "未选择图片文件";
                    Status = _loadError;
                    return;
                }

                if (!File.Exists(path))
                {
                    _loadError = "文件不存在：" + path;
                    Status = OpenFailedPrefix + "文件不存在";
                    return;
                }

                BitmapFrame frame = BitmapDecoder.Create(
                    new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad).Frames[0];

                // 统一成 Bgra32：合成器的帧缓冲就是 BGRA（预乘 alpha 由渲染阶段处理）。
                BitmapSource source = frame.Format == PixelFormats.Bgra32
                    ? frame
                    : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

                int width = source.PixelWidth;
                int height = source.PixelHeight;
                if (width <= 0 || height <= 0)
                {
                    _loadError = "图片尺寸无效";
                    Status = OpenFailedPrefix + _loadError;
                    return;
                }

                int stride = width * 4;
                byte[] data = ArrayPool<byte>.Shared.Rent(stride * height);
                source.CopyPixels(data, stride, 0);

                _loadError = string.Empty;
                Status = DescribeImage(width, height, path);
                PublishFrame(new VideoFrame(data, width, height, stride, 1));
            }
            catch (Exception ex)
            {
                _loadError = ex.Message;
                Status = OpenFailedPrefix + ex.Message;
                Trace.WriteLine("[ImageFile] " + path + ": " + ex);
            }
        }
    }

    private static string DescribeImage(int width, int height, string path)
        => $"图片 {width}×{height} · {Path.GetFileName(path)}";

    protected override void DisposeCore()
    {
        base.DisposeCore();
    }
}

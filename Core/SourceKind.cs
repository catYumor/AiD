namespace EsportsDirector.Core;

/// <summary>源的种类，对齐 OBS 的 source id（window_capture / wasapi_input_capture / wasapi_output_capture / wasapi_process_output_capture）。</summary>
public enum SourceKind
{
    /// <summary>窗口捕捉（Windows.Graphics.Capture）。</summary>
    WindowCapture,

    /// <summary>显示器捕捉（整屏 BitBlt；OBS 的 monitor_capture）。</summary>
    DisplayCapture,

    /// <summary>音频输入捕捉（麦克风等采集端）。对应 OBS wasapi_input_capture。</summary>
    AudioInput,

    /// <summary>音频输出捕捉（整个输出设备的回环）。对应 OBS wasapi_output_capture。</summary>
    AudioOutputLoopback,

    /// <summary>应用程序音频捕捉（按窗口所属进程回环）。对应 OBS wasapi_process_output_capture。</summary>
    AudioApplication,

    /// <summary>
    /// 视频文件（本地媒体文件逐帧解码）。对应 OBS 的 ffmpeg_source：播放本地视频，
    /// 可选循环播放 / 播完即停（1.0.95 新增）。
    /// </summary>
    MediaVideo,

    /// <summary>
    /// 图片文件（静态图片作为画面源）。对应 OBS 的 image_source（1.0.95 新增）。
    /// </summary>
    MediaImage,

    /// <summary>
    /// 媒体文件的声音（2.1.0 新增）：和一条视频文件源配对，文件的声音进主混音。
    /// OBS 里 ffmpeg_source 的画面与声音是同一个源，这里是两个源 + 关联 id（与窗口联动音频同模型）。
    /// </summary>
    MediaAudio,

    /// <summary>
    /// 独立音频文件源（2.3.2，方案 B）：按调用播放 / 可循环 / 停止后从头；
    /// 不跟视频配对，也不随场景显隐自动播放。
    /// </summary>
    AudioFile,

    /// <summary>
    /// 测试图案（本项目自有，OBS 无对应源）：不依赖设备的确定性画面，用于离线验证合成器与输出层。
    /// 界面不会创建它，因此工程存读时会出现"无法还原源"的提示 —— 这是预期行为。
    /// </summary>
    TestPattern,
}

/// <summary>OBS 的 monitoring_type：监听关 / 只监听 / 监听并输出。</summary>
public enum MonitoringType
{
    None = 0,
    MonitorOnly = 1,
    MonitorAndOutput = 2,
}

public static class SourceKindExtensions
{
    /// <summary>OBS 内部 id，写进工程文件时用它，便于以后和 OBS 场景备份对照。</summary>
    public static string ObsId(this SourceKind kind) => kind switch
    {
        SourceKind.WindowCapture => "window_capture",
        SourceKind.DisplayCapture => "monitor_capture",
        SourceKind.AudioInput => "wasapi_input_capture",
        SourceKind.AudioOutputLoopback => "wasapi_output_capture",
        SourceKind.AudioApplication => "wasapi_process_output_capture",
        SourceKind.MediaVideo => "ffmpeg_source",
        SourceKind.MediaImage => "image_source",
        SourceKind.MediaAudio => "media_audio",
        SourceKind.AudioFile => "audio_file",
        SourceKind.TestPattern => "test_pattern",
        _ => "unknown",
    };

    public static string DisplayName(this SourceKind kind) => kind switch
    {
        SourceKind.WindowCapture => "窗口捕捉",
        SourceKind.DisplayCapture => "显示器捕捉",
        SourceKind.AudioInput => "音频输入捕捉",
        SourceKind.AudioOutputLoopback => "音频输出捕捉",
        SourceKind.AudioApplication => "应用程序音频捕捉",
        SourceKind.MediaVideo => "视频文件",
        SourceKind.MediaImage => "图片文件",
        SourceKind.MediaAudio => "媒体音频",
        SourceKind.AudioFile => "音频文件",
        SourceKind.TestPattern => "测试图案",
        _ => "未知",
    };

    public static string Glyph(this SourceKind kind) => kind switch
    {
        SourceKind.WindowCapture => "🖥",
        SourceKind.DisplayCapture => "🖥",
        SourceKind.AudioInput => "🎙",
        SourceKind.AudioOutputLoopback => "🔊",
        SourceKind.AudioApplication => "🎵",
        SourceKind.MediaVideo => "🎞",
        SourceKind.MediaImage => "🖼",
        SourceKind.MediaAudio => "🎵",
        SourceKind.AudioFile => "🎵",
        SourceKind.TestPattern => "▦",
        _ => "?",
    };
}

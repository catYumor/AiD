namespace EsportsDirector.Core;

/// <summary>
/// **输出帧率 / 分辨率与由它们推导出来的码率的单一来源**（合成 / 录制 / 推流 / 预览 共用）。
///
/// 1.0.16 起「录制」与「推流」是**两套独立设置**（用户要求：录制默认 30fps、推流默认 60fps，
/// 分辨率都默认 1080p）：
///   * 合成层只有一个：<see cref="ComposeFps"/> = <c>max(录制, 推流)</c>（且 ≥30），
///     由 `OutputHub` 按这个速率产出一帧；
///   * **录制器按自己的帧率抽帧**（例如合成 60 / 录制 30 → 每 2 帧取 1），并按录制分辨率缩放；
///   * **推流器按自己的帧率与分辨率工作**（ffmpeg 的 `-r` / `scale` 滤镜）；
///   * 码率**按各自帧率**推导（<see cref="VideoBitrateKbps"/>：6000 kbps @30 → 12000 kbps @60），
///     录制与推流各用各的，不要在别处再写死数字。
///
/// 为什么要有这个类：
///   * 在它之前，"30" 这个词散落在五处（`OutputHub.TargetFps` 的默认值、`Mp4RecorderSink._fps`、
///     两个 `Start(...)` 的调用点、ffmpeg 的 `-framerate`）—— 改一处漏一处就会出现
///     "合成按 60 跑、编码器却按 30 打时间戳"这类**静默**错误（片子放出来是二倍速）。
///   * 码率同理：6000 kbps 这个数字原本硬写在 `MainWindow` 里，录制与推流各写一遍。
///     帧率翻倍必须跟着涨码率，否则 60 帧会明显糊 —— 所以两者必须从**同一个**地方推导。
///
/// 界面（控制台「输出」区块）只往 <see cref="DirectorProject.RecordFps"/> /
/// <see cref="DirectorProject.StreamFps"/> / 两个分辨率属性写值；
/// 其它组件（`OutputHub` / `Mp4RecorderSink` / `FfmpegStreamSink`）都读同一份工程设置，
/// 码率则一律用 <see cref="VideoBitrateKbps"/> 推导，不要在各处再写死数字。
/// </summary>
public static class OutputRate
{
    /// <summary>缺省帧率（老工程文件里没有 <c>targetFps</c> 键、也没人显式设置时用它）。</summary>
    public const int DefaultFps = 30;

    /// <summary>**录制**缺省帧率（用户要求：录制默认 30fps）。</summary>
    public const int DefaultRecordFps = 30;

    /// <summary>**推流**缺省帧率（用户要求：推流默认 60fps）。</summary>
    public const int DefaultStreamFps = 60;

    /// <summary>缺省分辨率高度：1080p（用户要求两项都默认 1920×1080）。</summary>
    public const int DefaultHeight = 1080;

    /// <summary>合法帧率。**只有这两个值**，别的都收敛到最近的合法值（见 <see cref="Normalize"/>）。</summary>
    public static readonly int[] LegalFpsValues = { 30, 60 };

    /// <summary>合法分辨率高度：720p / 1080p。**只有这两个值**（见 <see cref="NormalizeHeight"/>）。</summary>
    public static readonly int[] LegalHeights = { 720, 1080 };

    /// <summary>
    /// 码率基准点：**30 fps 对应 6000 kbps** —— 这是加上本功能之前的既有默认值，
    /// 也是 DEVELOPMENT.md §7.10 记录的界面默认档位。60 fps 的码率由它按帧率线性放大
    /// （见 <see cref="VideoBitrateKbps"/>）。
    /// </summary>
    public const int BaseBitrateKbps = 6000;

    /// <summary>基准帧率，与 <see cref="BaseBitrateKbps"/> 配对（6000 kbps @ 30 fps）。</summary>
    public const int BaseBitrateFps = 30;

    /// <summary>推流码率手动设置的下限（kbps）。</summary>
    public const int MinStreamBitrateKbps = 1000;

    /// <summary>推流码率手动设置的上限（kbps）。</summary>
    public const int MaxStreamBitrateKbps = 30000;

    /// <summary>把手动推流码率夹到合法区间（1000–30000 kbps）。</summary>
    public static int NormalizeStreamBitrate(int value)
        => Math.Clamp(value, MinStreamBitrateKbps, MaxStreamBitrateKbps);

    /// <summary>
    /// 把任意整数收敛到最近的合法帧率（<c>30</c> 或 <c>60</c>）。
    /// 规则：先夹到 [30, 60]，再取更近的那一个；**正中间（45）向上取 60**
    /// （"更流畅"是用户的诉求方向，宁可多给一点）。
    /// 非法输入（0、负数、120、int.MaxValue）都会落到 30 或 60，永远不会把非法值传下去。
    /// </summary>
    public static int Normalize(int fps)
    {
        int clamped = Math.Clamp(fps, LegalFpsValues[0], LegalFpsValues[^1]);
        double distanceTo30 = Math.Abs(clamped - 30.0);
        double distanceTo60 = Math.Abs(clamped - 60.0);
        return distanceTo60 <= distanceTo30 ? 60 : 30;
    }

    /// <summary>这个值是不是**正好**是合法帧率（用于断言与"要不要提示用户"的判断）。</summary>
    public static bool IsLegal(int fps) => fps is 30 or 60;

    /// <summary>
    /// 把任意高度收敛到合法分辨率（<c>720</c> 或 <c>1080</c>）。正中间（900）向上取 1080
    /// （画质优先，与 <see cref="Normalize"/> 的取向一致）；非法值同样收敛，永远不返回 0 / 负数。
    /// </summary>
    public static int NormalizeHeight(int height)
    {
        int clamped = Math.Clamp(height, LegalHeights[0], LegalHeights[^1]);
        double distanceTo720 = Math.Abs(clamped - 720.0);
        double distanceTo1080 = Math.Abs(clamped - 1080.0);
        return distanceTo1080 <= distanceTo720 ? 1080 : 720;
    }

    /// <summary>这个高度是不是**正好**是合法分辨率（720 / 1080）。</summary>
    public static bool IsLegalHeight(int height) => height is 720 or 1080;

    /// <summary>分辨率高度对应的 16:9 宽度（1080 → 1920、720 → 1280）。</summary>
    public static int WidthForHeight(int height) => NormalizeHeight(height) == 720 ? 1280 : 1920;

    /// <summary>
    /// **合成帧率 = max(录制, 推流)**（且 ≥30）—— 单一派生点，`OutputHub` 按它出帧。
    /// 两个输入先各自收敛到 30 / 60，所以结果永远是合法帧率；录制 30 + 推流 60 → 60。
    /// </summary>
    public static int ComposeFps(int recordFps, int streamFps)
        => Normalize(Math.Max(Normalize(recordFps), Normalize(streamFps)));

    /// <summary>
    /// 由帧率推导视频码率（kbps）。**录制与推流各用各的帧率调用它**，不要在别处再写数字。
    ///
    /// 依据（保住每秒搬运/编码的像素信息量，也就是 bpp = bit per pixel per frame）：
    ///   1080p = 1920 × 1080 = 2 073 600 像素/帧。
    ///   30 fps：6 000 000 bit/s ÷ (2 073 600 × 30) ≈ **0.0965 bpp**；
    ///   60 fps：按同一个 bpp → 2 073 600 × 60 × 0.0965 ≈ 12 000 000 bit/s = **12 000 kbps**。
    /// 也就是说帧率翻倍时码率**线性**翻倍，画质档位（每像素每帧分到的比特）与之前完全一致 ——
    /// 没有偷偷降质，也没有为了 60 帧把码率抬到平台吃不下的程度
    /// （B 站在线推流推荐上限就是 30 Mbps 上下，这里用的 12 Mbps 留了余量）。
    ///
    /// 注意返回的是 <c>kbps</c>：`FfmpegStreamSink` 的 <c>-b:v</c> 直接用它，
    /// `Mp4RecorderSink` 的 MF 属性是 bit/s，调用方要 ×1000。
    /// </summary>
    public static int VideoBitrateKbps(int fps)
    {
        int normalized = Normalize(fps);
        return normalized == BaseBitrateFps
            ? BaseBitrateKbps
            : (int)Math.Round(BaseBitrateKbps * (double)normalized / BaseBitrateFps);
    }

    /// <summary>视频码率的 bit/s 形式（Media Foundation 的 <c>AvgBitrate</c> 要的单位）。</summary>
    public static int VideoBitrateBitsPerSecond(int fps) => VideoBitrateKbps(fps) * 1000;

    /// <summary>
    /// 帧率在界面上的写法：<c>30 帧</c> / <c>60 帧</c>。
    /// 刻意只留数字与"帧"字 —— 本项目界面规矩是**不加装饰符号、不加括号说明**。
    /// </summary>
    public static string Describe(int fps) => Normalize(fps) + " 帧";

    /// <summary>分辨率在界面上的写法：<c>1080p</c> / <c>720p</c>。</summary>
    public static string ResolutionText(int height) => NormalizeHeight(height) + "p";

    /// <summary>
    /// 一项输出设置（帧率 + 分辨率）的一句话写法：<c>30fps·1080p</c>。
    /// 状态栏 / 推流信息条用它，例如「录制 30fps·1080p ｜ 推流 60fps·1080p」。
    /// </summary>
    public static string DescribeOutput(int fps, int height)
        => $"{Normalize(fps)}fps·{ResolutionText(height)}";
}
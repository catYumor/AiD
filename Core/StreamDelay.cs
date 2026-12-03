namespace EsportsDirector.Core;

/// <summary>
/// **推流延迟**（1.0.93 用户需求：「自定义直播推流延迟，在开始推流页面里，多一个 X 分钟 X 秒的输入框，
/// 做输入合法性检验」）。
///
/// 这一层只管**数字**：把「分钟 / 秒」两个输入框的文本解析成一个秒数、给它定合法区间、格式化回文字、
/// 按码率估算延迟缓冲要占多少内存。真正的延迟在
/// <see cref="Output.FfmpegStreamSink"/> 里做（编码 → 缓冲 → 稍后转发），对话框与自检都只调这里，
/// 免得"对话框允许 70 秒、sink 却按 60 截断"这种两份规则。
///
/// 为什么要有上限：延迟是靠**把编好的码流在内存里压住 X 秒**实现的，
/// 占用 ≈ 延迟 × 码率 / 8（1080p60 的 12 Mbps 下，1 分钟 ≈ 90 MB）。
/// 所以这里给一个秒数上限（59:59）与一个内存上限（<see cref="MaxBufferBytes"/>，3 GB），
/// 超了就明确报错，绝不让用户点下去之后进程被撑爆。
/// </summary>
public static class StreamDelay
{
    /// <summary>分钟输入框允许的最大值（59 → 配合 59 秒得到 59:59 = 3599 秒）。</summary>
    public const int MaxMinutes = 59;

    /// <summary>秒输入框允许的最大值。</summary>
    public const int MaxSecondsField = 59;

    /// <summary>延迟总秒数上限（59 分 59 秒）。</summary>
    public const int MaxTotalSeconds = MaxMinutes * 60 + MaxSecondsField;

    /// <summary>延迟缓冲允许占用的内存上限（3 GB）；超过就拒绝开始推流。</summary>
    public const long MaxBufferBytes = 3L * 1024 * 1024 * 1024;

    /// <summary>
    /// 解析「分钟 + 秒」两个输入框。
    /// 空文本按 0 处理（用户只想输秒数时分钟框可以留空，反之亦然）。
    /// 返回 false 时 <paramref name="error"/> 是给用户看的一句话（对话框直接显示在输入框下面）。
    /// </summary>
    public static bool TryParse(string? minutesText, string? secondsText, out int totalSeconds, out string error)
    {
        totalSeconds = 0;
        error = string.Empty;

        if (!TryParseField(minutesText, MaxMinutes, "分钟", out int minutes, out error)) return false;
        if (!TryParseField(secondsText, MaxSecondsField, "秒", out int seconds, out error)) return false;

        totalSeconds = minutes * 60 + seconds;
        if (totalSeconds > MaxTotalSeconds)
        {
            error = $"延迟最多 {MaxMinutes} 分 {MaxSecondsField} 秒。";
            return false;
        }

        return true;
    }

    /// <summary>解析单个字段：允许留空（= 0）、必须是纯数字、必须落在 0..<paramref name="max"/>。</summary>
    private static bool TryParseField(string? text, int max, string label, out int value, out string error)
    {
        value = 0;
        error = string.Empty;

        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return true;

        foreach (char c in trimmed)
        {
            if (c < '0' || c > '9')
            {
                error = $"{label}只能填数字（0–{max} 的整数）。";
                return false;
            }
        }

        // 位数先卡住，避免 "999999999999999" 这种文本在 int.TryParse 里溢出后给出莫名其妙的话。
        if (trimmed.Length > 3 || !int.TryParse(trimmed, out value))
        {
            error = $"{label}只能填 0–{max} 的整数。";
            return false;
        }

        if (value > max)
        {
            error = $"{label}只能填 0–{max} 的整数。";
            return false;
        }

        return true;
    }

    /// <summary>把任意秒数收敛到合法区间（读工程文件 / 命令行参数时用，不抛异常）。</summary>
    public static int Clamp(int totalSeconds)
    {
        if (totalSeconds < 0) return 0;
        if (totalSeconds > MaxTotalSeconds) return MaxTotalSeconds;
        return totalSeconds;
    }

    /// <summary>秒数 → 「X 分 Y 秒」（0 秒时返回「无延迟」）。</summary>
    public static string Describe(int totalSeconds)
    {
        int seconds = Clamp(totalSeconds);
        if (seconds <= 0) return "无延迟";
        return $"{seconds / 60} 分 {seconds % 60:D2} 秒";
    }

    /// <summary>秒数 → 「M:SS」（状态栏里更短，例如 3:05）。</summary>
    public static string FormatClock(int totalSeconds)
    {
        int seconds = Clamp(totalSeconds);
        return $"{seconds / 60}:{seconds % 60:D2}";
    }

    /// <summary>
    /// 估算延迟缓冲要压住多少字节：延迟（秒）× 码率（kbps）× 1000 / 8。
    /// 用于对话框的内存提示与 <see cref="MaxBufferBytes"/> 检查。
    /// </summary>
    public static long EstimateBufferBytes(int totalSeconds, int videoBitrateKbps)
    {
        if (totalSeconds <= 0 || videoBitrateKbps <= 0) return 0;
        // 码流里除了视频还有音频（160 kbps）与封装开销，按 1.05 倍留一点余量。
        double bytes = totalSeconds * (videoBitrateKbps + 160) * 1000.0 / 8.0 * 1.05;
        return (long)Math.Ceiling(bytes);
    }

    /// <summary>字节数 → 「90 MB」这种给人看的文字。</summary>
    public static string DescribeBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        double mb = bytes / (1024.0 * 1024.0);
        return mb >= 1024 ? $"{mb / 1024.0:0.#} GB" : $"{mb:0.#} MB";
    }
}

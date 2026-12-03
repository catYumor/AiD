using System;
using System.IO;
using System.Text;

namespace EsportsDirector.Diagnostics;

/// <summary>MP4 视频轨的实测参数（分辨率 / 帧率 / 帧数 / 时长）。</summary>
public readonly record struct Mp4VideoInfo(int Width, int Height, double Fps, int SampleCount, double DurationSeconds, int Timescale)
{
    public string Describe()
        => $"{Width}x{Height} @ {Fps:0.00} fps · {SampleCount} 帧 / {DurationSeconds:0.000} 秒 · timescale {Timescale}";
}

/// <summary>
/// **只读 MP4 的视频轨参数**（自检用，不依赖 ffprobe / ffmpeg）。
///
/// 解析路径：<c>moov/trak/mdia</c>（<c>hdlr = vide</c>）→ <c>mdhd</c> 的 timescale、
/// <c>stbl/stts</c> 的 sample_count / sample_delta、<c>stbl/stsd</c> 的 avc1 宽高（取不到再退 <c>tkhd</c>）。
///
/// 为什么自检需要它：本项目"零外部依赖"（录制走系统 Media Foundation），
/// 但**帧率断言必须看文件本身**，不能只看录制器自己记的帧数 —— 只有读容器里的 stts，
/// 才能证明"合成 60 / 录制 30 → 文件真的按 30 帧落盘"（而不是按 60 帧写进去再被播放器抽掉）。
/// </summary>
public static class Mp4Probe
{
    public static bool TryReadVideo(string path, out Mp4VideoInfo info, out string error)
    {
        info = default;
        error = string.Empty;

        try
        {
            if (!File.Exists(path))
            {
                error = "文件不存在：" + path;
                return false;
            }

            byte[] data = File.ReadAllBytes(path);
            if (!TryFindChild(data, 0, data.Length, "moov", out int moovStart, out int moovEnd, out _))
            {
                error = "不是 MP4：顶层找不到 moov box";
                return false;
            }

            int position = moovStart;
            while (position + 8 <= moovEnd)
            {
                if (!TryReadBox(data, position, moovEnd, out string type, out int headerSize, out int boxSize)) break;
                if (type == "trak"
                    && TryReadVideoTrack(data, position + headerSize, position + boxSize, out info))
                {
                    return true;
                }

                if (boxSize <= 0) break;
                position += boxSize;
            }

            error = "MP4 里没有视频轨（hdlr != vide）";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryReadVideoTrack(byte[] data, int trakStart, int trakEnd, out Mp4VideoInfo info)
    {
        info = default;

        if (!TryFindChild(data, trakStart, trakEnd, "mdia", out int mdiaStart, out int mdiaEnd, out _)) return false;

        // hdlr: version/flags(4) + pre_defined(4) + handler_type(4)
        if (!TryFindChild(data, mdiaStart, mdiaEnd, "hdlr", out int hdlrStart, out _, out _)) return false;
        if (FourCc(data, hdlrStart + 8) != "vide") return false;

        if (!TryFindChild(data, mdiaStart, mdiaEnd, "mdhd", out int mdhdStart, out _, out _)) return false;
        byte version = data[mdhdStart];
        int timescale = version == 1
            ? (int)ReadU32(data, mdhdStart + 20)
            : (int)ReadU32(data, mdhdStart + 12);
        if (timescale <= 0) return false;

        if (!TryFindChild(data, mdiaStart, mdiaEnd, "minf", out int minfStart, out int minfEnd, out _)) return false;
        if (!TryFindChild(data, minfStart, minfEnd, "stbl", out int stblStart, out int stblEnd, out _)) return false;
        if (!TryFindChild(data, stblStart, stblEnd, "stts", out int sttsStart, out int sttsEnd, out _)) return false;

        int entryCount = (int)ReadU32(data, sttsStart + 4);
        long samples = 0;
        long ticks = 0;
        int position = sttsStart + 8;
        for (int i = 0; i < entryCount && position + 8 <= sttsEnd; i++)
        {
            int count = (int)ReadU32(data, position);
            int delta = (int)ReadU32(data, position + 4);
            samples += count;
            ticks += (long)count * delta;
            position += 8;
        }

        if (samples <= 0 || ticks <= 0) return false;

        double duration = ticks / (double)timescale;
        double fps = samples / duration;

        int width = 0, height = 0;
        if (TryFindChild(data, stblStart, stblEnd, "stsd", out int stsdStart, out int stsdEnd, out _))
        {
            int entry = stsdStart + 8;   // version/flags(4) + entry_count(4) → 第一个 sample entry 的 box 头
            if (entry + 36 <= stsdEnd)
            {
                width = ReadU16(data, entry + 32);    // VisualSampleEntry 的 width
                height = ReadU16(data, entry + 34);   // VisualSampleEntry 的 height
            }
        }

        if ((width <= 0 || height <= 0)
            && TryFindChild(data, trakStart, trakEnd, "tkhd", out _, out int tkhdEnd, out _))
        {
            // tkhd 的 width/height 是 box 末尾 8 字节、16.16 定点
            width = (int)(ReadU32(data, tkhdEnd - 8) >> 16);
            height = (int)(ReadU32(data, tkhdEnd - 4) >> 16);
        }

        info = new Mp4VideoInfo(width, height, fps, (int)samples, duration, timescale);
        return true;
    }

    /// <summary>在 [start, end) 这段里按顺序找第一个 type 匹配的 box；返回它的<b>负载</b>区间。</summary>
    private static bool TryFindChild(byte[] data, int start, int end, string wanted,
        out int payloadStart, out int payloadEnd, out int boxStart)
    {
        payloadStart = -1;
        payloadEnd = -1;
        boxStart = -1;

        int position = start;
        while (position + 8 <= end)
        {
            if (!TryReadBox(data, position, end, out string type, out int headerSize, out int boxSize)) return false;
            if (type == wanted)
            {
                boxStart = position;
                payloadStart = position + headerSize;
                payloadEnd = position + boxSize;
                return true;
            }

            if (boxSize <= 0) return false;
            position += boxSize;
        }

        return false;
    }

    private static bool TryReadBox(byte[] data, int position, int parentEnd,
        out string type, out int headerSize, out int boxSize)
    {
        type = string.Empty;
        headerSize = 0;
        boxSize = 0;
        if (position + 8 > parentEnd) return false;

        long size = ReadU32(data, position);
        type = FourCc(data, position + 4);
        int header = 8;
        if (size == 1)
        {
            if (position + 16 > parentEnd) return false;
            size = ReadU64(data, position + 8);
            header = 16;
        }
        else if (size == 0)
        {
            size = parentEnd - position;   // size = 0 表示延伸到父容器末尾
        }

        if (size < header || size > int.MaxValue) return false;
        if (position + size > parentEnd) return false;

        headerSize = header;
        boxSize = (int)size;
        return true;
    }

    private static ushort ReadU16(byte[] data, int offset)
        => (ushort)((data[offset] << 8) | data[offset + 1]);

    private static uint ReadU32(byte[] data, int offset)
        => ((uint)data[offset] << 24)
           | ((uint)data[offset + 1] << 16)
           | ((uint)data[offset + 2] << 8)
           | data[offset + 3];

    private static long ReadU64(byte[] data, int offset)
        => ((long)ReadU32(data, offset) << 32) | ReadU32(data, offset + 4);

    private static string FourCc(byte[] data, int offset)
        => Encoding.ASCII.GetString(data, offset, 4);
}
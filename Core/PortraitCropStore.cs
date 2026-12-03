using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EsportsDirector.Core;

/// <summary>
/// 2.3.1（用户）：每个角色的**手动立绘裁切覆盖**。网页编辑器写到数据目录下的
/// <c>portrait-crops.json</c>，这里按数据文件 mtime 自动重读；没有覆盖时仍走 alpha 包围盒 + 比例规则。
///
/// <para>坐标是**相对源图的归一化值**（0..1），这样换一张同尺寸素材仍然有效；应用时换算成像素矩形。</para>
/// </summary>
public static class PortraitCropStore
{
    public const string FileName = "portrait-crops.json";
    public const int CurrentVersion = 1;

    private static readonly object Gate = new();
    private static Dictionary<string, PortraitCrop> _crops = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _stamp = DateTime.MinValue;
    private static bool _loaded;

    public static string FilePath => Path.Combine(AppPaths.DataDirectory, FileName);

    /// <summary>源图归一化裁切矩形；W/H 至少 0.001。CutExpandPx 只对转场页生效（源图像素，左右各扩多少）。</summary>
    public readonly record struct PortraitCrop(double X, double Y, double W, double H, double CutExpandPx = 0)
    {
        public PortraitCrop Normalized()
        {
            double x = Math.Clamp(X, 0, 1);
            double y = Math.Clamp(Y, 0, 1);
            double w = Math.Clamp(W, 0.001, 1 - x);
            double h = Math.Clamp(H, 0.001, 1 - y);
            return new PortraitCrop(x, y, w, h, Math.Max(0, CutExpandPx));
        }
    }

    public static bool TryGet(PlayerCamp camp, string? name, out PortraitCrop crop)
    {
        crop = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        lock (Gate)
        {
            EnsureLoaded();
            return _crops.TryGetValue(Key(camp, name), out crop);
        }
    }

    /// <summary>外部文件改动后强制下一次 TryGet 重读。</summary>
    public static void Reload()
    {
        lock (Gate) _loaded = false;
    }

    /// <summary>
    /// 自检专用：忽略当前数据目录的手动裁切，回到纯 alpha 包围盒规则。
    /// 测试图片是自检自己写的，不能受用户工程里的 portrait-crops.json 影响。
    /// </summary>
    internal static void ClearForSelfTest()
    {
        lock (Gate)
        {
            DateTime stamp;
            try { stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue; }
            catch { stamp = DateTime.MinValue; }
            _crops = new Dictionary<string, PortraitCrop>(StringComparer.OrdinalIgnoreCase);
            _stamp = stamp;
            _loaded = true;
        }
    }

    private static string Key(PlayerCamp camp, string name)
        => (camp == PlayerCamp.Sur ? "sur" : "hun") + ":" + name.Trim();

    private static void EnsureLoaded()
    {
        DateTime stamp;
        try { stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue; }
        catch { stamp = DateTime.MinValue; }

        if (_loaded && stamp == _stamp) return;
        _loaded = true;
        _stamp = stamp;
        _crops = new Dictionary<string, PortraitCrop>(StringComparer.OrdinalIgnoreCase);
        if (stamp == DateTime.MinValue) return;

        try
        {
            using FileStream stream = File.OpenRead(FilePath);
            RootDto? dto = JsonSerializer.Deserialize<RootDto>(stream, JsonOptions);
            if (dto?.Crops == null) return;
            foreach ((string key, CropDto? value) in dto.Crops)
            {
                if (value == null) continue;
                var crop = new PortraitCrop(value.X, value.Y, value.W, value.H, value.CutExpandPx).Normalized();
                _crops[key.Trim()] = crop;
            }
        }
        catch
        {
            // 坏文件不影响立绘：下次改 mtime 会再尝试；当前继续用规则默认。
            _crops = new Dictionary<string, PortraitCrop>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class RootDto
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("crops")] public Dictionary<string, CropDto>? Crops { get; set; }
    }

    private sealed class CropDto
    {
        [JsonPropertyName("x")] public double X { get; set; }
        [JsonPropertyName("y")] public double Y { get; set; }
        [JsonPropertyName("w")] public double W { get; set; }
        [JsonPropertyName("h")] public double H { get; set; }

        /// <summary>转场页相对 BP 主面板裁切左右各扩的源图像素；旧文件缺省 0。</summary>
        [JsonPropertyName("cutExpandPx")] public double CutExpandPx { get; set; }
    }
}

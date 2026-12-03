using System.IO;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsportsDirector.Core;

/// <summary>导出结果：<see cref="Path"/> 是实际写出的文件（失败时为 null）。</summary>
public sealed record OverlayBundleResult(bool Ok, string Message, int Images, int Missing, string? Path);

/// <summary>导入结果：<see cref="Overlay"/> 是包里的 overlay 段（调用方负责灌进当前配置）。</summary>
public sealed record OverlayBundleImportResult(
    bool Ok,
    string Message,
    JsonElement? Overlay,
    int Images,
    IReadOnlyList<string> Warnings);

/// <summary>
/// **overlay 包（1.0.74，用户要求）**：把整套 overlay 配置 + 它用到的所有图片背景打包成一个 zip，
/// 换一台机器 / 换一份工程也能原样还原。布局与 <c>project.json</c> 里的 <c>overlay</c> 段一致，
/// 只是把图片文件一起带上：
/// <code>
/// overlay.json                  { format, version, exportedAt, overlay }  ← overlay 段原样
/// overlay/images/&lt;文件&gt;        配置里引用到的图片（元素背景 / 图层背景 / 自定义层图片）
/// </code>
///
/// <para><b>导出</b>：遍历 overlay JSON 里所有 <c>image</c> / <c>backgroundImage</c> 字符串，
/// 解析成实际文件（相对 <c>overlay\images\…</c>、相对数据目录、绝对路径都认），
/// 复制进包并把配置里的路径**改写成包内相对路径**（<c>overlay\images\文件</c>）；
/// 文件缺失只计数、不失败（配置照常导出，导入那台会看到"缺图"警告）。</para>
///
/// <para><b>导入</b>：只做两件不碰界面的事——把图片落到当前数据目录的 <c>overlay\images</c>
/// （同名已存在视为同一内容寻址文件，不覆盖），然后返回配置段；调用方把它灌进
/// <see cref="OverlayConfig"/>（编辑器里也据此记一步撤回）。坏包 / 缺 <c>overlay.json</c>
/// 一律返回 <c>Ok=false</c>，**不改当前配置**。</para>
/// </summary>
public static class OverlayBundle
{
    /// <summary>包内配置文件名（放在 zip 根）。</summary>
    public const string ConfigEntryName = "overlay.json";

    /// <summary>包内图片目录前缀（zip 里用正斜杠）。</summary>
    public const string ImageEntryPrefix = "overlay/images/";

    /// <summary>格式标记（写进回读校验，未来改结构靠它分流）。</summary>
    public const string FormatName = "aid-overlay";

    /// <summary>当前包结构版本。</summary>
    public const int FormatVersion = 1;

    /// <summary>保存对话框里的默认文件名。</summary>
    public static string SuggestFileName() => $"overlay-{DateTime.Now:yyyyMMdd-HHmmss}.zip";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ================================================================ 导出

    /// <summary>
    /// 把 <paramref name="config"/> 导出到 <paramref name="path"/>（zip，覆盖同名文件）。
    /// 不抛异常：失败返回 <c>Ok=false</c> 与可读原因。
    /// </summary>
    public static OverlayBundleResult Export(OverlayConfig? config, string path)
    {
        if (config == null) return new(false, "没有可导出的 overlay 配置。", 0, 0, null);
        if (string.IsNullOrWhiteSpace(path)) return new(false, "导出路径为空。", 0, 0, null);

        try
        {
            JsonElement element = config.ToJsonElement();
            if (JsonNode.Parse(element.GetRawText()) is not JsonObject root)
                return new(false, "overlay 配置不是 JSON 对象，无法导出。", 0, 0, null);

            var references = new List<JsonValue>();
            CollectImageReferences(root, references);

            var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            int missing = 0;

            foreach (JsonValue reference in references)
            {
                if (!reference.TryGetValue<string>(out var stored) || string.IsNullOrWhiteSpace(stored)) continue;

                string? source = ResolveStoredPath(stored);
                if (source == null)
                {
                    missing++;
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(source);
                }
                catch
                {
                    missing++;
                    continue;
                }

                string entryName = UniqueEntryName(source, bytes, images);
                string target = OverlayImages.RelativeFolder + "\\" + entryName;
                images[target] = bytes;
                if (!string.Equals(stored, target, StringComparison.OrdinalIgnoreCase)) reference.ReplaceWith(target);
            }

            string fullPath = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var payload = new JsonObject
            {
                ["format"] = FormatName,
                ["version"] = FormatVersion,
                ["exportedAt"] = DateTimeOffset.Now.ToString("o"),
                ["overlay"] = root,
            };
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);

            string tempPath = fullPath + ".tmp";
            if (File.Exists(tempPath)) File.Delete(tempPath);
            using (FileStream stream = File.Create(tempPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(archive, ConfigEntryName, json);
                foreach (var pair in images)
                    WriteEntry(archive, ImageEntryPrefix + pair.Key.Replace('\\', '/'), pair.Value);
            }

            if (File.Exists(fullPath)) File.Delete(fullPath);
            File.Move(tempPath, fullPath);

            string message = images.Count == 0
                ? "已导出 overlay 配置（没有图片背景）。"
                : $"已导出 overlay 配置 + {images.Count} 张图片。";
            if (missing > 0) message += $"有 {missing} 张引用图片文件缺失，已跳过。";
            return new(true, message, images.Count, missing, fullPath);
        }
        catch (Exception ex)
        {
            return new(false, "导出失败：" + ex.Message, 0, 0, null);
        }
    }

    // ================================================================ 导入

    /// <summary>
    /// 读一个 overlay 包：图片落进当前数据目录的 <c>overlay\images</c>，返回配置段。
    /// 不抛异常、不改当前 <see cref="OverlayConfig"/>。
    /// </summary>
    public static OverlayBundleImportResult Import(string path)
    {
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new(false, "文件不存在：" + path, null, 0, warnings);

        try
        {
            using var archive = ZipFile.OpenRead(path);
            ZipArchiveEntry? configEntry = archive.Entries.FirstOrDefault(entry =>
                entry.FullName.Equals(ConfigEntryName, StringComparison.OrdinalIgnoreCase) ||
                entry.FullName.EndsWith("/" + ConfigEntryName, StringComparison.OrdinalIgnoreCase));
            if (configEntry == null)
                return new(false, "不是 AiD overlay 包（缺少 " + ConfigEntryName + "）。", null, 0, warnings);

            JsonDocument document;
            using (Stream stream = configEntry.Open())
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                try
                {
                    document = JsonDocument.Parse(memory.ToArray());
                }
                catch (JsonException ex)
                {
                    return new(false, "包里的 " + ConfigEntryName + " 不是合法 JSON：" + ex.Message, null, 0, warnings);
                }
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("overlay", out JsonElement overlay) ||
                    overlay.ValueKind != JsonValueKind.Object)
                    return new(false, "包里的 " + ConfigEntryName + " 缺少 overlay 段。", null, 0, warnings);

                if (root.TryGetProperty("format", out JsonElement format) &&
                    format.ValueKind == JsonValueKind.String &&
                    !string.Equals(format.GetString(), FormatName, StringComparison.OrdinalIgnoreCase))
                    warnings.Add("包格式标记不是 " + FormatName + "（仍按结构尝试导入）");

                string imageDirectory = AppPaths.EnsureOverlayImageDirectory();
                int imageCount = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    string normalized = entry.FullName.Replace('/', '\\');
                    if (!normalized.StartsWith(ImageEntryPrefix.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))
                        continue;

                    string name = Path.GetFileName(normalized);
                    if (string.IsNullOrWhiteSpace(name) || !OverlayImages.IsSupportedExtension(name)) continue;

                    string destination = Path.Combine(imageDirectory, name);
                    if (!File.Exists(destination))
                    {
                        using Stream input = entry.Open();
                        using FileStream output = File.Create(destination);
                        input.CopyTo(output);
                    }

                    imageCount++;
                }

                if (JsonNode.Parse(overlay.GetRawText()) is { } overlayNode)
                {
                    var references = new List<JsonValue>();
                    CollectImageReferences(overlayNode, references);
                    foreach (JsonValue reference in references)
                    {
                        if (!reference.TryGetValue<string>(out var stored)) continue;
                        if (ResolveStoredPath(stored) == null) warnings.Add("引用图片不存在：" + stored);
                    }
                }

                JsonElement clone = overlay.Clone();
                string message = $"已导入 overlay 配置 + {imageCount} 张图片。";
                if (warnings.Count > 0) message += $"（{warnings.Count} 条警告）";
                return new(true, message, clone, imageCount, warnings);
            }
        }
        catch (InvalidDataException)
        {
            return new(false, "不是有效的 zip 文件。", null, 0, warnings);
        }
        catch (Exception ex)
        {
            return new(false, "导入失败：" + ex.Message, null, 0, warnings);
        }
    }

    // ================================================================ 内部

    /// <summary>遍历配置 JSON，收集所有图片路径字符串节点（<c>image</c> / <c>backgroundImage</c>）。</summary>
    private static void CollectImageReferences(JsonNode? node, List<JsonValue> values)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj.ToList())
                {
                    if (IsImageKey(pair.Key))
                    {
                        if (pair.Value is JsonValue value &&
                            value.TryGetValue<string>(out var text) &&
                            !string.IsNullOrWhiteSpace(text))
                            values.Add(value);
                        continue;
                    }

                    CollectImageReferences(pair.Value, values);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array) CollectImageReferences(item, values);
                break;
        }
    }

    private static bool IsImageKey(string key) =>
        key.Equals("image", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("backgroundImage", StringComparison.OrdinalIgnoreCase);

    /// <summary>把配置里存的图片路径解析成实际文件（绝对 / overlay\images\ 相对 / 数据目录相对）。</summary>
    private static string? ResolveStoredPath(string stored)
    {
        string trimmed = stored.Trim();
        if (trimmed.Length == 0) return null;

        if (Path.IsPathRooted(trimmed))
        {
            try
            {
                return File.Exists(trimmed) ? Path.GetFullPath(trimmed) : null;
            }
            catch
            {
                return null;
            }
        }

        string normalized = trimmed.Replace('/', '\\');
        if (normalized.StartsWith(OverlayImages.RelativeFolder + "\\", StringComparison.OrdinalIgnoreCase))
        {
            string? resolved = AppPaths.ResolveOverlayImage(normalized);
            return resolved != null && File.Exists(resolved) ? resolved : null;
        }

        string? dataPath = AppPaths.ResolveDataRelative(normalized);
        return dataPath != null && File.Exists(dataPath) ? dataPath : null;
    }

    /// <summary>图片进包时的文件名：overlay\images 里的原名优先，其它位置用「原名-内容哈希」去重。</summary>
    private static string UniqueEntryName(string sourcePath, byte[] bytes, Dictionary<string, byte[]> images)
    {
        string fileName = Path.GetFileName(sourcePath);
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        if (extension.Length == 0) extension = ".png";

        string candidate = IsUnderOverlayImages(sourcePath)
            ? fileName
            : stem + "-" + OverlayImages.Hash8(bytes) + extension;

        string Key(string name) => OverlayImages.RelativeFolder + "\\" + name;

        if (images.TryGetValue(Key(candidate), out byte[]? existing) && !existing.AsSpan().SequenceEqual(bytes))
        {
            candidate = stem + "-" + OverlayImages.Hash8(bytes) + extension;
            int index = 2;
            while (images.TryGetValue(Key(candidate), out existing) && !existing.AsSpan().SequenceEqual(bytes))
                candidate = $"{stem}-{OverlayImages.Hash8(bytes)}-{index++}{extension}";
        }

        return candidate;
    }

    private static bool IsUnderOverlayImages(string path)
    {
        try
        {
            string root = Path.GetFullPath(AppPaths.OverlayImageDirectory).TrimEnd('\\') + "\\";
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }
}

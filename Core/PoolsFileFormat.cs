using System.Text.Json.Serialization;

namespace EsportsDirector.Core;

/// <summary>
/// 池子的 JSON 形状（rules.json 老格式里的 <c>pools</c>，以及 pools.json 的三个数组共用）。
/// **只放内容数据**：id / 名称 / 图片相对路径，不放任何规则。
/// </summary>
internal sealed class PoolsDto
{
    [JsonPropertyName("survivors")] public List<ItemDto>? Survivors { get; set; }
    [JsonPropertyName("hunters")] public List<ItemDto>? Hunters { get; set; }
    [JsonPropertyName("maps")] public List<ItemDto>? Maps { get; set; }

    public static PoolsDto From(GamePools pools) => new()
    {
        Survivors = pools.Survivors.Items.Select(ItemDto.From).ToList(),
        Hunters = pools.Hunters.Items.Select(ItemDto.From).ToList(),
        Maps = pools.Maps.Items.Select(ItemDto.From).ToList(),
    };

    /// <summary>把三个数组填进池子。**数组缺失 = 保持调用方已铺好的默认值**（缺字段 ≠ 空池）。</summary>
    public void ApplyTo(GamePools pools)
    {
        ApplyPool(pools.Survivors, Survivors);
        ApplyPool(pools.Hunters, Hunters);
        ApplyPool(pools.Maps, Maps);
    }

    public static void ApplyPool(GamePool pool, List<ItemDto>? items)
    {
        if (items == null) return;   // 文件里没有这个数组 → 保持默认池（"缺字段 ≠ 空池"）

        pool.Clear();
        foreach (var item in items)
        {
            pool.Items.Add(new GamePoolItem
            {
                Id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N") : item.Id!,
                Name = item.Name ?? string.Empty,
                ImagePath = string.IsNullOrWhiteSpace(item.Image) ? null : item.Image,
                FullImage = string.IsNullOrWhiteSpace(item.FullImage) ? null : item.FullImage,
                Kind = pool.Kind,
            });
        }
    }
}

/// <summary>池子里的一项（pools.json / 老 rules.json 的 <c>pools</c> 数组元素）。</summary>
internal sealed class ItemDto
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }

    /// <summary>图片路径（null = 缺图，界面用占位）。1.0.17 起默认写相对数据目录的路径。</summary>
    [JsonPropertyName("image")] public string? Image { get; set; }

    /// <summary>
    /// **全身立绘**路径（null / 缺字段 = 没有立绘，角色选择界面回退到 <see cref="Image"/> 的图标）。
    /// 1.0.45 起；老 <c>pools.json</c> 没有这个字段时读成 null，不报错。
    /// </summary>
    [JsonPropertyName("fullImage")] public string? FullImage { get; set; }

    public static ItemDto From(GamePoolItem item) => new()
    {
        Id = item.Id,
        Name = item.Name,
        Image = item.ImagePath,
        FullImage = item.FullImage,
    };
}

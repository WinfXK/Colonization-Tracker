using System.IO;
using System.Reflection;
using System.Text.Json;
using ColonizationTracker.Journal;

namespace ColonizationTracker.Services;

/// <summary>Inara 商品目录中的一条记录。</summary>
public sealed record CommodityEntry(string Id, string Name, string Url);

/// <summary>
/// Inara 商品目录（commoditys.json 嵌入资源，256 种商品）。
/// 按归一化商品 key（小写去空白，与 JournalParser.NormalizeKey 一致）索引，
/// 供右键菜单跳转 Inara 查询购买点 / 商品主页。
/// </summary>
public static class CommodityCatalog
{
    private static readonly Lazy<Dictionary<string, CommodityEntry>> _byKey = new(Load);

    /// <summary>按商品名/key 查找（内部归一化，大小写与空白不敏感）；未收录返回 false。</summary>
    public static bool TryGet(string key, out CommodityEntry entry) =>
        _byKey.Value.TryGetValue(JournalParser.NormalizeKey(key), out entry!);

    public static int Count => _byKey.Value.Count;

    private static Dictionary<string, CommodityEntry> Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("ColonizationTracker.commoditys.json")
            ?? throw new InvalidOperationException("缺少嵌入资源 commoditys.json");
        using var reader = new StreamReader(stream);
        // JSON 键为小写 id/name/url，属性为 PascalCase，需大小写不敏感
        var items = JsonSerializer.Deserialize<List<RawItem>>(reader.ReadToEnd(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

        var map = new Dictionary<string, CommodityEntry>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name)) continue;
            map.TryAdd(JournalParser.NormalizeKey(item.Name),
                new CommodityEntry(item.Id, item.Name, item.Url ?? ""));
        }
        return map;
    }

    private sealed class RawItem
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Url { get; set; }
    }
}

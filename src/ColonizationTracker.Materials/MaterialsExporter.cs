using System.Text.Json;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Materials;

/// <summary>导入数据库时需求量的取值来源（默认取剩余，见 <see cref="MaterialsExporter.ToCsvRows"/>）。</summary>
public enum DemandQuantitySource
{
    /// <summary>剩余需求量：导入后交付到 0 即完工（与「导入只写 Required 不写已提交」的语义闭环）。</summary>
    Remaining,

    /// <summary>需求总量。</summary>
    TotalRequired,
}

/// <summary>中性 CSV 需求行（站名/星系名非空；主应用集成处映射为其 CsvDemandRow）。</summary>
public sealed record InaraCsvRow(
    string StationName, string SystemName, string CommodityKey, string DisplayName, long Required);

/// <summary>
/// 结构化导出（设计文档 4.2 JSON 模板 + 转 CSV 需求行）。
/// JSON 输出：外层字典 key=星系名 → 站点对象（stationId/overallProgressPercent/distance/
/// padSize/isCompleted/commodities，物资 key 为显示名）。
/// </summary>
public static class MaterialsExporter
{
    // ---------- 私有 DTO（仓库约定：record + 版本号，序列化选项独立于交付模板） ----------

    private sealed record JsonCommodity(double ProgressPercent, long Required, long Delivered,
        long Remaining, long PriceCr);

    private sealed record JsonStation(string StationId, double? OverallProgressPercent, string? Distance,
        string? PadSize, bool IsCompleted, Dictionary<string, JsonCommodity> Commodities);

    // CamelCase 输出以匹配设计文档 4.2 模板字段名（progressPercent/priceCr/stationId…）
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>导出设计文档 4.2 三层模板 JSON（星系 → 站点 → 物资字典）。</summary>
    public static string ExportJson(IReadOnlyList<InaraSystem> systems)
    {
        var root = new Dictionary<string, Dictionary<string, JsonStation>>();
        foreach (var sys in systems)
        {
            var stations = new Dictionary<string, JsonStation>();
            foreach (var st in sys.Stations)
            {
                var commodities = st.Value.Commodities.ToDictionary(
                    kv => kv.Key, // 显示名（解析器已用页面原文为 key）
                    kv => new JsonCommodity(kv.Value.ProgressPercent, kv.Value.Required,
                        kv.Value.Delivered, kv.Value.Remaining, kv.Value.PriceCr));
                stations[st.Key] = new JsonStation(st.Value.StationId, st.Value.OverallProgressPercent,
                    st.Value.Distance, st.Value.PadSize, st.Value.IsCompleted, commodities);
            }
            root[sys.Name] = stations;
        }
        return JsonSerializer.Serialize(root, JsonOptions);
    }

    /// <summary>
    /// 转 CSV 需求行。默认 Required 取「剩余」（剩余为 0 或已完工站点跳过；
    /// 主应用 ImportDemands 只写 Required 不写已提交，若导总量玩家后续提交会超额）。
    /// CommodityKey 已归一化（"CMM Composite" → "cmmcomposite"），与数据库 StationDemand.Commodity 对齐。
    /// </summary>
    public static List<InaraCsvRow> ToCsvRows(IReadOnlyList<InaraSystem> systems,
        DemandQuantitySource source = DemandQuantitySource.Remaining)
    {
        var rows = new List<InaraCsvRow>();
        foreach (var sys in systems)
        {
            foreach (var st in sys.Stations)
            {
                if (st.Value.IsCompleted) continue;
                foreach (var commodity in st.Value.Commodities.Values)
                {
                    var required = source == DemandQuantitySource.TotalRequired
                        ? commodity.Required
                        : commodity.Remaining;
                    if (required <= 0) continue;
                    rows.Add(new InaraCsvRow(st.Value.Name, sys.Name,
                        NormalizeKey(commodity.DisplayName), commodity.DisplayName, required));
                }
            }
        }
        return rows;
    }

    /// <summary>
    /// 商品 key 归一化（与主应用 JournalParser.NormalizeKey 语义一致）：
    /// 去空白 + 小写，"CMM Composite" → "cmmcomposite"。一致性由等价单测钉死。
    /// </summary>
    public static string NormalizeKey(string commodity) => KeyNormalizer.NormalizeKey(commodity);
}

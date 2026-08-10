using System.Text.Json;

namespace ColonizationTracker.Journal;

/// <summary>ED Journal JSONL 行解析器。逐行解析，字段按 ED 规范读取。</summary>
public static class JournalParser
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    /// <summary>
    /// 商品 key 归一化：小写 + 只保留字母数字（去除空白、连字符、下划线等）。
    /// ED 日志中 Type 为内部名（如 "cmmcomposite"、"NonLethalWeapons"），而 CSV/显示名为
    /// "CMM Composite"、"Non-Lethal Weapons"——所有比较必须走归一化后的 key，
    /// 连字符等符号在归一化时一并剔除，保证显示名与内部名收敛到同一 key。
    /// </summary>
    public static string NormalizeKey(string commodity)
    {
        var sb = new System.Text.StringBuilder(commodity.Length);
        foreach (var c in commodity)
        {
            if (!char.IsLetterOrDigit(c)) continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>解析一行 JSON；坏行返回 null（调用方记录警告并继续）。</summary>
    public static ParsedJournalEvent? TryParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var eventName = GetString(root, "event");
            if (string.IsNullOrEmpty(eventName)) return null;

            var kind = eventName switch
            {
                "Docked" => JournalEventKind.Docked,
                "Location" => JournalEventKind.Location,
                "FSDJump" => JournalEventKind.FSDJump,
                "MarketBuy" => JournalEventKind.MarketBuy,
                "MarketSell" => JournalEventKind.MarketSell,
                "ColonisationContribution" => JournalEventKind.ColonisationContribution,
                // 精确匹配 Market（停靠后市场数据就绪）；裸 MarketID 事件（殖民仓库投递）不误判
                "Market" => JournalEventKind.Market,
                _ => JournalEventKind.Other,
            };

            var timestamp = DateTimeOffset.MinValue;
            if (GetString(root, "timestamp") is { } ts)
            {
                DateTimeOffset.TryParse(ts, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out timestamp);
            }

            // 交易字段（Type / ItemType 双字段回退，兼容不同版本）
            string? type = null, localised = null;
            if (kind is JournalEventKind.MarketBuy or JournalEventKind.MarketSell)
            {
                type = GetString(root, "Type") ?? GetString(root, "ItemType");
                localised = GetString(root, "Type_Localised");
                if (string.IsNullOrEmpty(localised) && !string.IsNullOrEmpty(type))
                    localised = ToDisplayName(type);
            }

            // 殖民地贡献：Contributions 数组，一次可贡献多种材料
            List<Contribution>? contributions = null;
            if (kind == JournalEventKind.ColonisationContribution &&
                root.TryGetProperty("Contributions", out var contribArr) &&
                contribArr.ValueKind == JsonValueKind.Array)
            {
                contributions = new List<Contribution>();
                foreach (var item in contribArr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var name = GetString(item, "Name"); // "$Steel_name;" 本地化 key
                    if (string.IsNullOrEmpty(name)) continue;
                    var internalName = ExtractInternalName(name) ?? name;
                    var itemLocalised = GetString(item, "Name_Localised");
                    contributions.Add(new Contribution(
                        CommodityKey: NormalizeKey(internalName),
                        DisplayName: string.IsNullOrEmpty(itemLocalised)
                            ? ToDisplayName(internalName)
                            : itemLocalised,
                        Amount: ReadNumber(item, "Amount")));
                }
            }

            return new ParsedJournalEvent
            {
                Kind = kind,
                EventName = eventName,
                Timestamp = timestamp,
                // 殖民船等特殊站的名称带 "$EXT_PANEL_ColonisationShip; " 前缀，剥离后与站点名匹配
                StationName = GetString(root, "StationName") is { } st ? CleanStationName(st) : null,
                StarSystem = GetString(root, "StarSystem"),
                CommodityKey = string.IsNullOrEmpty(type) ? null : NormalizeKey(type),
                DisplayName = localised,
                Count = kind is JournalEventKind.MarketBuy or JournalEventKind.MarketSell
                    ? ReadCount(root)
                    : 0,
                Contributions = contributions,
            };
        }
    }

    /// <summary>Count 兼容 int/long/float 各种表示；非数字类型（如字符串）按 0 处理不抛异常。</summary>
    private static long ReadCount(JsonElement root) => ReadNumber(root, "Count");

    /// <summary>按字段名读取数值（Count / Amount），非数字类型按 0 处理不抛异常。</summary>
    private static long ReadNumber(JsonElement root, string field)
    {
        if (root.TryGetProperty(field, out var c) && c.ValueKind == JsonValueKind.Number)
        {
            if (c.TryGetInt64(out var i)) return i;
            if (c.TryGetDouble(out var d)) return (long)Math.Round(d);
        }
        return 0;
    }

    /// <summary>
    /// 剥离殖民船等特殊站的名称前缀。ED 日志中殖民船的站名为
    /// "$EXT_PANEL_ColonisationShip; Conti Depot"，直接匹配会失败。
    /// </summary>
    private static string CleanStationName(string name)
    {
        const string prefix = "$EXT_PANEL_ColonisationShip;";
        return name.StartsWith(prefix, StringComparison.Ordinal)
            ? name[prefix.Length..].TrimStart()
            : name;
    }

    /// <summary>本地化 key 名 "$Steel_name;" → "Steel"；非该格式返回 null。</summary>
    private static string? ExtractInternalName(string name)
    {
        if (name.Length < 3 || name[0] != '$' || !name.EndsWith("_name;", StringComparison.Ordinal))
            return null;
        var inner = name[1..^"_name;".Length];
        return inner.Length > 0 ? inner : null;
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    /// <summary>Localised 缺失时回退显示名：首字母大写。</summary>
    private static string ToDisplayName(string key)
    {
        var normalized = NormalizeKey(key);
        return normalized.Length == 0 ? key : char.ToUpperInvariant(normalized[0]) + normalized[1..];
    }
}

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
    /// 商品 key 归一化：trim + 全部小写 + 去除所有空白。
    /// ED 日志中 Type 为小写去空格（如 "cmmcomposite"），而 CSV/显示名为
    /// "CMM Composite"——所有比较必须走归一化后的 key。
    /// </summary>
    public static string NormalizeKey(string commodity)
    {
        var sb = new System.Text.StringBuilder(commodity.Length);
        foreach (var c in commodity)
        {
            if (char.IsWhiteSpace(c)) continue;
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

            return new ParsedJournalEvent
            {
                Kind = kind,
                EventName = eventName,
                Timestamp = timestamp,
                StationName = GetString(root, "StationName"),
                StarSystem = GetString(root, "StarSystem"),
                CommodityKey = string.IsNullOrEmpty(type) ? null : NormalizeKey(type),
                DisplayName = localised,
                Count = kind is JournalEventKind.MarketBuy or JournalEventKind.MarketSell
                    ? ReadCount(root)
                    : 0,
            };
        }
    }

    /// <summary>Count 兼容 int/long/float 各种表示；非数字类型（如字符串）按 0 处理不抛异常。</summary>
    private static long ReadCount(JsonElement root)
    {
        if (root.TryGetProperty("Count", out var c) && c.ValueKind == JsonValueKind.Number)
        {
            if (c.TryGetInt64(out var i)) return i;
            if (c.TryGetDouble(out var d)) return (long)Math.Round(d);
        }
        return 0;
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

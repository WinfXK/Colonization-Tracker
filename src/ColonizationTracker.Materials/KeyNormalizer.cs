namespace ColonizationTracker.Materials;

/// <summary>
/// 商品 key 归一化——与主应用 <c>JournalParser.NormalizeKey</c> 逐字符同语义：
/// trim + 全部小写 + 去除所有空白（"CMM Composite" → "cmmcomposite"）。
/// 库不引用主应用，此镜像实现保证抓取到的材料名能与数据库
/// <c>StationDemand.Commodity</c> 的 key 对齐；一致性由等价单测钉死。
/// </summary>
internal static class KeyNormalizer
{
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
}

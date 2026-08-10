namespace ColonizationTracker.Materials;

/// <summary>
/// 商品 key 归一化——与主应用 <c>JournalParser.NormalizeKey</c> 逐字符同语义：
/// 小写 + 只保留字母数字（去除空白、连字符、下划线等，"CMM Composite" → "cmmcomposite"，
/// "Non-Lethal Weapons" → "nonlethalweapons"）。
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
            if (!char.IsLetterOrDigit(c)) continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}

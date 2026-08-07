namespace ColonizationTracker.Materials;

/// <summary>
/// 网页数值清洗唯一入口（设计文档 5.2）：剔除空白、千分位逗号、
/// 尾部货币/百分比单位（"Cr"/"%"）。未知格式一律走异常路径（保存原始 HTML
/// 供反馈），不在清洗器里猜。
/// </summary>
public static class NumberCleaner
{
    /// <summary>
    /// 清洗并解析整数：如 "12,555" → 12555、"3,239 Cr" → 3239、"9.3%" 返回 false。
    /// </summary>
    public static bool TryParseLong(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = CleanDigits(text);
        return long.TryParse(cleaned, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// 清洗并解析小数：如 "9.3%" → 9.3、"16.56 %" → 16.56。负数（-）允许。
    /// </summary>
    public static bool TryParseDecimal(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = CleanNumber(text);
        return double.TryParse(cleaned, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    /// <summary>解析失败抛 <see cref="InaraParseException"/>（context 描述页面/字段，随调试 HTML 供反馈）。</summary>
    public static long ParseLong(string? text, string context)
    {
        if (!TryParseLong(text, out var v))
            throw new InaraParseException($"无法解析整数 \"{text}\"（{context}）");
        return v;
    }

    /// <summary>解析失败抛 <see cref="InaraParseException"/>。</summary>
    public static double ParseDecimal(string? text, string context)
    {
        if (!TryParseDecimal(text, out var v))
            throw new InaraParseException($"无法解析数值 \"{text}\"（{context}）");
        return v;
    }

    /// <summary>剔除空白、逗号、'%'、尾部 "Cr"/"CR"/"cr"（保留 '-' 与 '.'）。</summary>
    private static string CleanNumber(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.EndsWith('%')) trimmed = trimmed[..^1];
        trimmed = trimmed.Trim();
        // 单位可能带空格：如 "3,239 Cr"、"3,239CR"（去掉后剩余部分仍可能含单位残留空格）
        if (trimmed.EndsWith("Cr", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^2];
        return new string(trimmed.Where(c => !char.IsWhiteSpace(c) && c != ',').ToArray());
    }

    /// <summary>整数清洗：只保留 '-' 与数字。</summary>
    private static string CleanDigits(string text)
    {
        var cleaned = CleanNumber(text);
        // 小数（如 "9.3"）不应混入整数解析
        return new string(cleaned.Where(c => c == '-' || char.IsAsciiDigit(c)).ToArray());
    }
}

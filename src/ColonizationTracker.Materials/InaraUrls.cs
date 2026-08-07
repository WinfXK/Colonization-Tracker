using System.Text.RegularExpressions;

namespace ColonizationTracker.Materials;

/// <summary>
/// Inara URL 构造与 ID/链接提取集中地。
/// 站点 URL → Depot URL 的字符串替换是这里唯一入口（设计文档 5.1）。
/// </summary>
public static partial class InaraUrls
{
    public const string BaseUrl = "https://inara.cz";

    /// <summary>CMDR 搜索页（名 → Inara ID）。</summary>
    public static string CmdrSearch(string query) =>
        $"{BaseUrl}/elite/commander/?search={Uri.EscapeDataString(query)}";

    /// <summary>CMDR 架构/建设项目页（设计文档 3.1-2）。</summary>
    public static string CmdrArchitect(string inaraId) =>
        $"{BaseUrl}/elite/cmdr-architect/{inaraId}/";

    /// <summary>星系搜索页（名 → System ID）。</summary>
    public static string SystemSearch(string query) =>
        $"{BaseUrl}/elite/starsystem/?search={Uri.EscapeDataString(query)}";

    /// <summary>星系完整站点列表页（设计文档 5.1：折叠站点的强制路径）。</summary>
    public static string SystemStations(string systemId) =>
        $"{BaseUrl}/elite/starsystem-stations/{systemId}/";

    /// <summary>站点普通页（页面链接的标准形态）。</summary>
    public static string StationUrl(string stationId) =>
        $"{BaseUrl}/elite/station/{stationId}/";

    /// <summary>站点 Depot（建材仓库）页。</summary>
    public static string StationDepot(string stationId) =>
        $"{BaseUrl}/elite/station-depot/{stationId}/";

    /// <summary>站点普通页 URL → Depot 页 URL（字符串替换，设计文档 3.1-4）。</summary>
    public static string ToStationDepot(string stationUrl) =>
        stationUrl.Replace("/elite/station/", "/elite/station-depot/", StringComparison.OrdinalIgnoreCase);

    /// <summary>从站点链接提取 Station ID（station 或 station-depot 均可）；非站点链接返回 null。</summary>
    public static string? TryExtractStationId(string url)
    {
        var m = StationIdPattern().Match(url);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>从星系链接提取 System ID（starsystem 或 starsystem-stations 均可）。</summary>
    public static string? TryExtractSystemId(string url)
    {
        var m = SystemIdPattern().Match(url);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>从 CMDR 链接/主页 URL 提取 Inara ID（cmdr 或 cmdr-architect 均可）。</summary>
    public static string? TryExtractCmdrId(string url)
    {
        var m = CmdrIdPattern().Match(url);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"/elite/station(?:-depot)?/(\d+)/", RegexOptions.IgnoreCase)]
    private static partial Regex StationIdPattern();

    [GeneratedRegex(@"/elite/starsystem(?:-stations)?/(\d+)/", RegexOptions.IgnoreCase)]
    private static partial Regex SystemIdPattern();

    [GeneratedRegex(@"/elite/cmdr(?:-architect)?/(\d+)/", RegexOptions.IgnoreCase)]
    private static partial Regex CmdrIdPattern();
}

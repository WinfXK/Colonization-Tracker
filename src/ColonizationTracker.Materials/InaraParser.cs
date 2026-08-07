using System.Globalization;
using System.Text.RegularExpressions;
using ColonizationTracker.Materials.Models;
using HtmlAgilityPack;

namespace ColonizationTracker.Materials;

/// <summary>
/// Inara 页面解析器（设计文档 6.1：HTML 提取与业务模型解耦）。
/// Inara DOM 未在开发期验证（Cloudflare 拦截无头请求），因此：
/// 1) 所有选择器集中在常量区，真实页面校准只需改这里；
/// 2) 每处给候选选择器列表，按序尝试；
/// 3) 表格列定位用「表头文本 → 列索引」映射，列重排/增减免疫；
/// 4) 解析失败抛 <see cref="InaraParseException"/>（调用方保存原始 HTML 供反馈）。
/// </summary>
public static partial class InaraParser
{
    // ---------- 选择器常量区（Inara 改版只改这里） ----------

    /// <summary>cmdr 搜索结果行：含 /elite/cmdr/{id}/ 链接的表格行。</summary>
    private static readonly string[] XCmdrSearchRows =
    [
        "//table//tr[.//a[contains(@href, '/elite/cmdr/')]]",
        "//tr[.//a[contains(@href, '/elite/cmdr/')]]",
    ];

    /// <summary>cmdr-architect 星系行：含 /elite/starsystem 链接的行（含建设进度列）。</summary>
    private static readonly string[] XArchitectSystemRows =
    [
        "//table//tr[.//a[contains(@href, '/elite/starsystem')]]",
        "//tr[.//a[contains(@href, '/elite/starsystem')]]",
        "//tr[contains(., 'starsystem')]",
    ];

    /// <summary>星系搜索结果行（同 architect 的星系链接结构）。</summary>
    private static readonly string[] XSystemSearchRows = XArchitectSystemRows;

    /// <summary>starsystem-stations 站点行：含 /elite/station/{id}/ 链接的行。</summary>
    private static readonly string[] XStationRows =
    [
        "//table//tr[.//a[contains(@href, '/elite/station/')]]",
        "//tr[.//a[contains(@href, '/elite/station/')]]",
    ];

    /// <summary>
    /// depot 物资表：2026-08 实测真实 DOM 为
    /// &lt;table class="tablesorter cancollapse"&gt;，表头
    /// Resource | Progress | Required | Delivered | Remaining | Value。
    /// 按表头关键词匹配（resource/progress/required 均可标识）。
    /// </summary>
    private static readonly string[] XDepotTable =
    [
        "//table[.//th[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'resource') or contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'progress') or contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'required')]]",
        "//table[.//th[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'commodity')]]",
        "//table[.//th]",
        "//table",
    ];

    /// <summary>
    /// 建设总进度。2026-08 实测：总进度位于
    /// itempairvalue 区（"Construction" 标签右侧，"16.56%"），
    /// 商品行 Progress 列的 "9.3%" 会污染兜底选择器——
    /// itempairvalue 候选必须先于任意 % 文本兜底。
    /// </summary>
    private static readonly string[] XOverallProgress =
    [
        "//div[contains(@class, 'itempairvalue') and contains(., '%')]//text()",
        "//td[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'overall')]//text()",
        "//div[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'overall')]//text()",
        "//span[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'overall')]//text()",
        "//text()[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'overall')]",
        "//td[contains(., '%')]//text()",
        "//div[contains(., '%')]//text()",
        "//span[contains(., '%')]//text()",
        "//text()[contains(., '%')]",
    ];

    /// <summary>已完工提示文本关键词（设计文档 5.2：100% 站点可能隐藏表格）。</summary>
    private static readonly string[] CompletedMarkers =
    [
        "construction completed", "has been completed", "is complete",
        "building finished", "build completed", "construction finished",
    ];

    /// <summary>
    /// 站点距离文本特征（可选项，取不到为 null）。
    /// 2026-08 实测校准：Inara 站信息区为 itempaircontainer(label+value) 结构，
    /// label 为 "Distance"；勿用裸 <c>div[contains(., 'Ls')]</c> 兜底在前——
    /// 祖先 div 也满足 contains（后代含 "Ls"），会取到页面首个无关文本（实测误取导航 "Elite"）。
    /// </summary>
    private static readonly string[] XDistance =
    [
        "//div[contains(@class, 'itempaircontainer') and .//div[contains(@class, 'itempairlabel') and contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'distance')]]//div[contains(@class, 'itempairvalue')]//text()",
        "//text()[contains(., 'Ls')]",
        "//td[contains(., 'Ls')]//text()",
        "//div[contains(., 'Ls')]//text()",
        "//span[contains(., 'Ls')]//text()",
    ];

    /// <summary>停机坪尺寸文本特征（可选项，结构同上）。实测 label 为 "Landing pad"（非 "Pad size"），按 'pad' 匹配。</summary>
    private static readonly string[] XPadSize =
    [
        "//div[contains(@class, 'itempaircontainer') and .//div[contains(@class, 'itempairlabel') and contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'pad')]]//div[contains(@class, 'itempairvalue')]//text()",
        "//text()[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'pad')]",
        "//td[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'pad')]//text()",
        "//div[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'pad')]//text()",
        "//span[contains(translate(., 'ABCDEFGHIJKLMNOPQRSTUVWXYZ', 'abcdefghijklmnopqrstuvwxyz'), 'pad')]//text()",
    ];

    /// <summary>
    /// 从页面 &lt;title&gt; 提取星系名（2026-08 实测两种形态）：
    /// 星系列表页 "Col 285 Sector KP-C b27-1 - star system stations | ..."、
    /// depot 页 "System Colonisation Ship in Col 359 Sector MR-V d2-97 - station construction | ..."；
    /// 无法识别返回 null（调用方用 SystemId 兜底）。
    /// </summary>
    public static string? ExtractSystemName(string html)
    {
        var title = Load(html).DocumentNode.SelectSingleNode("//title")?.InnerText;
        if (string.IsNullOrWhiteSpace(title)) return null;
        var depot = DepotSystemNamePattern().Match(title);
        if (depot.Success) return depot.Groups[1].Value.Trim();
        var stations = StationsSystemNamePattern().Match(title);
        return stations.Success ? stations.Groups[1].Value.Trim() : null;
    }

    /// <summary>从 depot 页 &lt;title&gt; 提取站名（"站名 in 星系 - station construction | ..."）。</summary>
    public static string? ExtractStationName(string html)
    {
        var title = Load(html).DocumentNode.SelectSingleNode("//title")?.InnerText;
        if (string.IsNullOrWhiteSpace(title)) return null;
        var m = DepotStationNamePattern().Match(title);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>
    /// 从页面提取星系链接 ID（"/elite/starsystem/{id}/"，排除 -stations 列表页链接）。
    /// 供链路 C（站点 URL 形态）还原星系 SystemId 以参与多来源合并。
    /// </summary>
    public static string? ExtractSystemId(string html)
    {
        var doc = Load(html);
        var a = doc.DocumentNode.SelectSingleNode(
            "//a[contains(@href, '/elite/starsystem/') and not(contains(@href, '-stations'))]");
        return a is null ? null : InaraUrls.TryExtractSystemId(a.GetAttributeValue("href", ""));
    }

    [GeneratedRegex(@" in (.+?) - station construction", RegexOptions.IgnoreCase)]
    private static partial Regex DepotSystemNamePattern();

    [GeneratedRegex(@"^(.*?) - star system stations", RegexOptions.IgnoreCase)]
    private static partial Regex StationsSystemNamePattern();

    [GeneratedRegex(@"^(.*?) in .+? - station construction", RegexOptions.IgnoreCase)]
    private static partial Regex DepotStationNamePattern();

    // ---------- 对外解析入口 ----------

    /// <summary>cmdr 搜索结果：名 → Inara ID 列表（按页面顺序）。</summary>
    public static List<CmdrLink> ParseCmdrSearch(string html)
    {
        var doc = Load(html);
        var result = new List<CmdrLink>();
        foreach (var row in FirstMatchRows(doc, XCmdrSearchRows))
        {
            var a = row.Descendants("a")
                .FirstOrDefault(x => x.GetAttributeValue("href", "").Contains("/elite/cmdr/", StringComparison.OrdinalIgnoreCase));
            if (a is null) continue;
            var id = InaraUrls.TryExtractCmdrId(a.GetAttributeValue("href", ""));
            if (id is null) continue;
            var name = Text(a).Trim();
            if (name.Length == 0) continue;
            result.Add(new CmdrLink(id, name));
        }
        return result;
    }

    /// <summary>
    /// cmdr-architect 页：参与/主导的殖民星系列表（含 SystemId 尽力提取）。
    /// 2026-08 实测：同一星系会出现在「星系主行」与「殖民船行」两次
    /// （如 Col 359 两行均含 /elite/starsystem/647750/）——按 ID 去重，仅保留首个。
    /// </summary>
    public static List<SystemLink> ParseCmdrArchitect(string html)
    {
        var doc = Load(html);
        var result = new List<SystemLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in FirstMatchRows(doc, XArchitectSystemRows))
        {
            var a = row.Descendants("a")
                .FirstOrDefault(x => x.GetAttributeValue("href", "").Contains("/elite/starsystem", StringComparison.OrdinalIgnoreCase));
            if (a is null) continue;
            var href = a.GetAttributeValue("href", "");
            var name = Text(a).Trim();
            if (name.Length == 0) continue;
            var id = InaraUrls.TryExtractSystemId(href) ?? "";
            var key = id.Length > 0 ? id : name;
            if (!seen.Add(key)) continue; // 同星系重复行（殖民船行）跳过
            result.Add(new SystemLink(id, name));
        }
        return result;
    }

    /// <summary>星系搜索结果：取全部候选（调用方取第一条作为目标）。</summary>
    public static List<SystemLink> ParseSystemSearch(string html) => ParseCmdrArchitect(html);

    /// <summary>starsystem-stations 页：完整站点列表（含 StationId；折叠问题的强制路径）。</summary>
    public static List<StationLink> ParseSystemStations(string html)
    {
        var doc = Load(html);
        var result = new List<StationLink>();
        foreach (var row in FirstMatchRows(doc, XStationRows))
        {
            var a = row.Descendants("a")
                .FirstOrDefault(x => x.GetAttributeValue("href", "").Contains("/elite/station/", StringComparison.OrdinalIgnoreCase));
            if (a is null) continue;
            var id = InaraUrls.TryExtractStationId(a.GetAttributeValue("href", ""));
            if (id is null) continue;
            var name = Text(a).Trim();
            if (name.Length == 0) continue;
            result.Add(new StationLink(id, name));
        }
        return result;
    }

    /// <summary>
    /// station-depot 页：物资表 + 建设总进度 + 站点信息。
    /// 已完工判定（2026-08 实测校准）：真实完工站**没有**完成提示文本，
    /// 而是物资表全部 100%（Remaining 全 0）——有表时数据驱动；
    /// 无表时回退文本提示关键词（设计文档 5.2 场景）。
    /// 筹备中（无表 ∧ 无提示）→ 空 Commodities。
    /// stationId/stationName 由调用方（页面来源）传入，页面本身不保证包含自身 ID。
    /// </summary>
    public static InaraStation ParseStationDepot(string html, string? stationId = null, string? stationName = null)
    {
        var doc = Load(html);

        var commodities = ParseCommodities(doc);
        var isCompleted = commodities.Count > 0
            ? commodities.Values.All(c => c.Remaining == 0)
            : MatchesCompletedMarker(doc);
        // 2026-08 实测校准：总进度优先数据聚合（Σ已交付/Σ需求 ×100）。
        // 实测验证：殖民船 11680/70533 = 16.56% 与页面 itempairvalue 完全一致；
        // 而页面文本兜底会被商品行 Progress 列的 "100%" 污染
        // （Fallows Reach 4 种材料 100% 行被误判为总进度 100%）。无数据时（施工站）再走文本兜底。
        var overall = ComputeOverallProgress(commodities) ?? FirstPercent(doc);
        var distance = FirstText(doc, XDistance);
        var padSize = FirstText(doc, XPadSize);

        return new InaraStation(stationId ?? "", stationName ?? "", overall, isCompleted,
            CleanOptional(distance), CleanOptional(padSize), commodities);
    }

    // ---------- 内部机制 ----------

    /// <summary>候选选择器按序尝试，返回首个非空匹配集合。</summary>
    private static IEnumerable<HtmlNode> FirstMatchRows(HtmlDocument doc, string[] xpaths)
    {
        foreach (var xpath in xpaths)
        {
            var nodes = doc.DocumentNode.SelectNodes(xpath);
            if (nodes is { Count: > 0 }) return nodes;
        }
        return [];
    }

    /// <summary>定位 depot 物资表：表头文本 → 列索引映射（列重排/增减免疫）。</summary>
    private static Dictionary<string, InaraCommodity> ParseCommodities(HtmlDocument doc)
    {
        var table = FirstMatchRows(doc, XDepotTable).FirstOrDefault();
        if (table is null) return [];

        var (headerRow, isHeaderRow) = FindHeaderRow(table);
        var cols = MapHeaderColumns(headerRow);
        if (cols.Count < 3) return []; // 无表头映射（如空表/筹备中）→ 空字典

        var result = new Dictionary<string, InaraCommodity>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in NodesOf(table, ".//tr"))
        {
            if (row == headerRow) continue;
            var cells = NodesOf(row, "./td").ToList();
            if (cells.Count == 0) continue;

            string? name = null;
            long? required = null, delivered = null, remaining = null, price = null;
            double? progress = null;

            foreach (var (keyword, idx) in cols)
            {
                if (idx >= cells.Count) continue;
                var cell = cells[idx];
                switch (keyword)
                {
                    case "commodity":
                        name = Text(cell).Trim();
                        break;
                    case "progress":
                        // 2026-08 实测：数值列带 data-order 纯数值属性，优先于文本（免清洗/免 locale 问题）
                        if (TryDataOrder(cell, out var order) && double.TryParse(order,
                                NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                            progress = p;
                        else if (NumberCleaner.TryParseDecimal(Text(cell), out p)) progress = p;
                        break;
                    case "required":
                        if (TryDataOrder(cell, out order) && long.TryParse(order, out var r))
                            required = r;
                        else if (NumberCleaner.TryParseLong(Text(cell), out r)) required = r;
                        break;
                    case "delivered":
                        if (TryDataOrder(cell, out order) && long.TryParse(order, out var d))
                            delivered = d;
                        else if (NumberCleaner.TryParseLong(Text(cell), out d)) delivered = d;
                        break;
                    case "remaining":
                        if (TryDataOrder(cell, out order) && long.TryParse(order, out var m))
                            remaining = m;
                        else if (NumberCleaner.TryParseLong(Text(cell), out m)) remaining = m;
                        break;
                    case "price":
                    case "value":
                        if (TryDataOrder(cell, out order) && long.TryParse(order, out var v))
                            price = v;
                        else if (NumberCleaner.TryParseLong(Text(cell), out v)) price = v;
                        break;
                }
            }

            if (string.IsNullOrEmpty(name)) continue;
            // 数值缺失的列填 0（页面可能省略某些列），行本身有效即保留；key 用页面原文显示名
            result[name] = new InaraCommodity(
                name, progress ?? 0, required ?? 0, delivered ?? 0, remaining ?? 0, price ?? 0);
        }
        return result;
    }

    /// <summary>
    /// 定位表头行。2026-08 实测：Inara 的 thead 下 th 无 tr 包裹
    /// （不规范 HTML：&lt;thead&gt;&lt;th&gt;…），标准 tr&gt;th 形态反而缺失——
    /// 先找含 th 的 tr，再退到「含直接 th 的祖先容器」（thead 本身）。
    /// </summary>
    private static (HtmlNode? HeaderRow, bool IsTh) FindHeaderRow(HtmlNode table)
    {
        var thRow = NodesOf(table, ".//tr")
            .FirstOrDefault(r => NodesOf(r, "./th").Any());
        if (thRow is not null) return (thRow, true);

        // Inara 实际形态：th 直接挂在 thead 下（无 tr）
        var thParent = NodesOf(table, ".//th")
            .Select(t => t.ParentNode)
            .FirstOrDefault(p => p is not null && NodesOf(p, "./th").Any());
        if (thParent is not null) return (thParent, true);

        return (NodesOf(table, ".//tr").FirstOrDefault(), false);
    }

    /// <summary>
    /// 表头文本 → 列索引。关键词按包含匹配（大小写不敏感，转小写后 contains）。
    /// 返回字典按"找到的列"组织；<see cref="ParseCommodities"/> 按列名取值。
    /// </summary>
    private static Dictionary<string, int> MapHeaderColumns(HtmlNode? headerRow)
    {
        var map = new Dictionary<string, int>();
        if (headerRow is null) return map;
        var cells = NodesOf(headerRow, "./th | ./td").ToList();
        for (var i = 0; i < cells.Count; i++)
        {
            var text = Text(cells[i]).Trim().ToLowerInvariant();
            if (text.Length == 0) continue;
            if (text.Contains("commodity") || text.Contains("material") || text.Contains("resource"))
            {
                map.TryAdd("commodity", i);
            }
            else if (text.Contains("progress"))
            {
                map.TryAdd("progress", i);
            }
            else if (text.Contains("required") || text.Contains("needed"))
            {
                map.TryAdd("required", i);
            }
            else if (text.Contains("delivered") || text.Contains("deliver"))
            {
                map.TryAdd("delivered", i);
            }
            else if (text.Contains("remaining") || text.Contains("left"))
            {
                map.TryAdd("remaining", i);
            }
            else if (text.Contains("price") || text.Contains("value"))
            {
                map.TryAdd("price", i);
            }
        }
        return map;
    }

    /// <summary>总进度数据聚合：Σ已交付 / Σ需求 ×100（四舍五入两位；需求为 0 返回 null）。</summary>
    private static double? ComputeOverallProgress(Dictionary<string, InaraCommodity> commodities)
    {
        long totalRequired = 0, totalDelivered = 0;
        foreach (var c in commodities.Values)
        {
            totalRequired += c.Required;
            totalDelivered += c.Delivered;
        }
        if (totalRequired <= 0) return null;
        return Math.Round(100.0 * totalDelivered / totalRequired, 2);
    }

    /// <summary>建设总进度（兜底路径）：取页面首个 ≤100 的百分数文本（如 "16.56%" → 16.56）。</summary>
    private static double? FirstPercent(HtmlDocument doc)
    {
        foreach (var xpath in XOverallProgress)
        {
            foreach (var node in NodesOf(doc.DocumentNode, xpath))
            {
                var text = node.InnerText;
                var m = PercentPattern().Match(text);
                if (m.Success && double.TryParse(m.Groups[1].Value,
                        NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v <= 100)
                    return v;
            }
        }
        return null;
    }

    /// <summary>已完工判定：页面文本命中完成提示关键词。</summary>
    private static bool MatchesCompletedMarker(HtmlDocument doc)
    {
        var text = doc.DocumentNode.InnerText.ToLowerInvariant();
        return CompletedMarkers.Any(text.Contains);
    }

    /// <summary>候选选择器第一个非空文本（取自然文本，去掉标签内残留）。</summary>
    private static string? FirstText(HtmlDocument doc, string[] xpaths)
    {
        foreach (var xpath in xpaths)
        {
            var node = doc.DocumentNode.SelectSingleNode(xpath);
            if (node is not null)
            {
                var t = node.InnerText.Trim();
                if (t.Length > 0) return t;
            }
        }
        return null;
    }

    /// <summary>可选字段清洗：截到合理长度并去换行。</summary>
    private static string? CleanOptional(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var cleaned = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    /// <summary>节点文本（递归自然文本）。</summary>
    private static string Text(HtmlNode node) => HtmlEntity.DeEntitize(node.InnerText);

    /// <summary>SelectNodes 的 null 安全包装。</summary>
    private static IEnumerable<HtmlNode> NodesOf(HtmlNode node, string xpath) =>
        node.SelectNodes(xpath) ?? Enumerable.Empty<HtmlNode>();

    /// <summary>读单元格 data-order 纯数值属性（2026-08 实测 Inara 数值列均带）。</summary>
    private static bool TryDataOrder(HtmlNode cell, out string order)
    {
        order = cell.GetAttributeValue("data-order", "").Trim();
        return order.Length > 0;
    }

    private static HtmlDocument Load(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            throw new InaraParseException("页面内容为空");
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc;
    }

    [GeneratedRegex(@"(-?\d+(?:\.\d+)?)\s*%")]
    private static partial Regex PercentPattern();
}

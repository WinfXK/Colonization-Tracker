using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Tests;

/// <summary>
/// 解析器测试：构造 HTML 样本（按设计文档 4.1 字段与社区已知 Inara 表格结构）。
/// Inara 有 Cloudflare 防护（开发期无头请求 503），真实页面校准依赖用户运行后
/// 反馈 %TEMP%\inara_debug\ 的原始 HTML——选择器改动只发生在 InaraParser 常量区。
/// </summary>
public class InaraParserTests
{
    // ---------- cmdr 搜索 ----------

    [Fact]
    public void ParseCmdrSearch_ExtractsIdAndName()
    {
        var html = """
            <html><body><table>
              <tr><td><a href="/elite/cmdr/117995/">Winf</a></td><td>Ally</td></tr>
              <tr><td><a href="/elite/cmdr/465046/">Cpt. Delta</a></td></tr>
            </table></body></html>
            """;
        var hits = InaraParser.ParseCmdrSearch(html);
        Assert.Equal(2, hits.Count);
        Assert.Equal("117995", hits[0].InaraId);
        Assert.Equal("Winf", hits[0].Name);
        Assert.Equal("465046", hits[1].InaraId);
    }

    [Fact]
    public void ParseCmdrSearch_NoMatch_ReturnsEmpty()
    {
        Assert.Empty(InaraParser.ParseCmdrSearch("<html><body>no results</body></html>"));
    }

    // ---------- cmdr-architect 星系列表 ----------

    [Fact]
    public void ParseCmdrArchitect_ExtractsSystems()
    {
        var html = """
            <html><body><table>
              <tr><td><a href="/elite/starsystem/?search=Col%20359%20Sector%20MR-V%20d2-97">Col 359 Sector MR-V d2-97</a></td>
                  <td>Construction: 16.56%</td></tr>
              <tr><td><a href="/elite/starsystem/647750/">Alpha System</a></td></tr>
            </table></body></html>
            """;
        var systems = InaraParser.ParseCmdrArchitect(html);
        Assert.Equal(2, systems.Count);
        // 搜索式链接无 ID（为空），ID 式链接可提取
        Assert.Equal("", systems[0].SystemId);
        Assert.Equal("Col 359 Sector MR-V d2-97", systems[0].Name);
        Assert.Equal("647750", systems[1].SystemId);
        Assert.Equal("Alpha System", systems[1].Name);
    }

    [Fact]
    public void ParseCmdrArchitect_DuplicateSystemRow_Deduplicated()
    {
        // 2026-08 实测：同一星系在「星系主行」与「殖民船行」各出现一次（同链接）——去重保首个
        var html = """
            <html><body><table>
              <tr><td><a href="/elite/starsystem/647750/">Col 359 Sector MR-V d2-97</a></td></tr>
              <tr><td><a href="/elite/starsystem/647750/">Col 359 Sector MR-V d2-97</a></td></tr>
              <tr><td><a href="/elite/starsystem/414095/">Col 285 Sector KP-C b27-1</a></td></tr>
            </table></body></html>
            """;
        var systems = InaraParser.ParseCmdrArchitect(html);
        Assert.Equal(2, systems.Count);
        Assert.Equal("647750", systems[0].SystemId);
        Assert.Equal("414095", systems[1].SystemId);
    }

    // ---------- 星系站点列表 ----------

    [Fact]
    public void ParseSystemStations_ExtractsStationLinks()
    {
        var html = """
            <html><body><table>
              <tr><td><a href="/elite/station/686470/">System Colonisation Ship - Col 359 Sector MR-V d2-97</a></td><td>100%</td></tr>
              <tr><td><a href="/elite/station/686471/">Orbital Construction Site</a></td></tr>
            </table></body></html>
            """;
        var stations = InaraParser.ParseSystemStations(html);
        Assert.Equal(2, stations.Count);
        Assert.Equal("686470", stations[0].StationId);
        Assert.Equal("System Colonisation Ship - Col 359 Sector MR-V d2-97", stations[0].Name);
    }

    [Fact]
    public void ParseSystemStations_NoStations_ReturnsEmpty()
    {
        Assert.Empty(InaraParser.ParseSystemStations("<html><body>system not found</body></html>"));
    }

    // ---------- depot 物资表 ----------

    [Fact]
    public void ParseStationDepot_ParsesCommoditiesAndCleansNumbers()
    {
        var html = """
            <html><body>
              <table class="stationdepot">
                <tr><th>Commodity</th><th>Progress</th><th>Required</th><th>Delivered</th><th>Remaining</th><th>Price</th></tr>
                <tr><td>Aluminium</td><td>9.3%</td><td>12,555</td><td>1,168</td><td>11,387</td><td>3,239 Cr</td></tr>
                <tr><td>CMM Composite</td><td>0.0%</td><td>14,241</td><td>0</td><td>14,241</td><td>6,788</td></tr>
              </table>
              <td>Overall construction progress: 16.56 %</td>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html, "686470", "Depot A");

        Assert.False(station.IsCompleted);
        Assert.Equal(2, station.Commodities.Count);

        var alu = station.Commodities["Aluminium"];
        Assert.Equal(9.3, alu.ProgressPercent, 2);
        Assert.Equal(12555, alu.Required);
        Assert.Equal(1168, alu.Delivered);
        Assert.Equal(11387, alu.Remaining);
        Assert.Equal(3239, alu.PriceCr);

        // key 为显示名原文（大小写不敏感匹配），归一化由导出层负责
        Assert.True(station.Commodities.ContainsKey("cmm composite"));
        Assert.Equal(14241, station.Commodities["CMM Composite"].Required);

        // 总进度数据聚合优先（1168/26796 = 4.36%），页面 "16.56 %" 文本仅无数据时兜底
        Assert.Equal(4.36, station.OverallProgressPercent!.Value, 2);
    }

    [Fact]
    public void ParseStationDepot_RealInaraDom_ParsesCorrectly()
    {
        // 2026-08-07 真实抓取校准的 DOM 形态：thead 下 th 无 tr 包裹（不规范 HTML）、
        // 数值列带 data-order 纯数值属性、总进度在 itempairvalue（无 "overall" 文本）
        var html = """
            <html><body>
              <div class="itempaircontainer"><div class="itempairlabel">Construction</div><div class="itempairvalue"><span class="positive">16.56%</span></div></div>
              <table class="tablesorter cancollapse" data-cancollapse="true">
                <thead><th scope="col">Resource</th><th scope="col">Progress</th><th scope="col">Required</th><th scope="col">Delivered</th><th scope="col">Remaining</th><th scope="col">Value</th></thead>
                <tr class=""><td>Aluminium</td><td data-order="9.3">9.3%</td><td data-order="12555" class="alignright">12,555</td><td data-order="1168" class="alignright">1,168</td><td data-order="11387" class="alignright">11,387</td><td data-order="3239" class="alignright">3,239 Cr</td></tr>
                <tr class=""><td>Steel</td><td data-order="54.1">54.1%</td><td data-order="19436">19,436</td><td data-order="10512">10,512</td><td data-order="8924">8,924</td><td data-order="5057">5,057 Cr</td></tr>
              </table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html, "686470", "System Colonisation Ship");

        Assert.False(station.IsCompleted);
        Assert.Equal(2, station.Commodities.Count);
        // 总进度数据聚合优先（11680/31991 = 36.51%），不被页面 itempairvalue 与商品行 Progress 干扰
        Assert.Equal(36.51, station.OverallProgressPercent!.Value, 2);

        var alu = station.Commodities["Aluminium"];
        Assert.Equal(9.3, alu.ProgressPercent, 2);
        Assert.Equal(12555, alu.Required);
        Assert.Equal(1168, alu.Delivered);
        Assert.Equal(11387, alu.Remaining);
        Assert.Equal(3239, alu.PriceCr);

        var steel = station.Commodities["Steel"];
        Assert.Equal(10512, steel.Delivered);
        Assert.Equal(8924, steel.Remaining);
    }

    [Fact]
    public void ParseStationDepot_PartialCompletedRows_DoNotPolluteOverallProgress()
    {
        // 2026-08-07 真实抓取 Fallows Reach：4 种材料 100%（已交付完）、其余 0%、
        // 页面 itempairvalue 无进度值——文本兜底会被行 Progress "100%" 污染（误判总进度 100%）。
        // 数据聚合正确：45380/53723 = 84.47%。
        var html = """
            <html><body>
              <div class="itempaircontainer"><div class="itempairlabel">Updated</div><div class="itempairvalue">13 hours ago</div></div>
              <table class="tablesorter cancollapse">
                <thead><th scope="col">Resource</th><th scope="col">Progress</th><th scope="col">Required</th><th scope="col">Delivered</th><th scope="col">Remaining</th><th scope="col">Value</th></thead>
                <tr><td>Aluminium</td><td data-order="100">100%</td><td data-order="10055">10,055</td><td data-order="10055">10,055</td><td data-order="0">0</td><td data-order="3239">3,239 Cr</td></tr>
                <tr><td>Steel</td><td data-order="100">100%</td><td data-order="14076">14,076</td><td data-order="14076">14,076</td><td data-order="0">0</td><td data-order="5057">5,057 Cr</td></tr>
                <tr><td>Liquid oxygen</td><td data-order="47.2">47.2%</td><td data-order="3781">3,781</td><td data-order="1783">1,783</td><td data-order="1998">1,998</td><td data-order="2260">2,260 Cr</td></tr>
                <tr><td>Polymers</td><td data-order="0">0%</td><td data-order="1046">1,046</td><td data-order="0">0</td><td data-order="1046">1,046</td><td data-order="682">682 Cr</td></tr>
              </table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html, "1227081", "Fallows Reach");

        Assert.False(station.IsCompleted);
        Assert.Equal(4, station.Commodities.Count);
        // ΣDelivered=10055+14076+1783+0=25914，ΣRequired=10055+14076+3781+1046=28958 → 89.49%
        Assert.Equal(89.49, station.OverallProgressPercent!.Value, 2);
        Assert.Equal(0, station.Commodities["Aluminium"].Remaining);
        Assert.Equal(1998, station.Commodities["Liquid oxygen"].Remaining);
    }

    [Fact]
    public void ParseStationDepot_RealInaraDom_UnknownRequirements_EmptyCommodities()
    {
        // 2026-08-07 实测：数据未导入的施工站显示
        // "Construction resource requirements are currently unknown." 且无物资表
        var html = """
            <html><body>
              <div class="itempaircontainer"><div class="itempairlabel">Construction</div><div class="itempairvalue"><span class="positive">0.00%</span></div></div>
              <div class="mainblock">Construction resource requirements are currently unknown.</div>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html, "1237559", "Dietrich Horticultural Biome");

        Assert.False(station.IsCompleted);
        Assert.Empty(station.Commodities);
        Assert.Equal(0.0, station.OverallProgressPercent!.Value, 2);
    }

    [Fact]
    public void ParseStationDepot_ColumnReorder_StillParsesCorrectly()
    {
        // 列重排（Delivered 移前、Price 带 Value 表头）：表头文本→列索引映射免疫
        var html = """
            <html><body>
              <table>
                <tr><th>Delivered</th><th>Material</th><th>Needed</th><th>Value</th><th>Progress</th><th>Left</th></tr>
                <tr><td>1,168</td><td>Aluminium</td><td>12,555</td><td>3,239 Cr</td><td>9.3%</td><td>11,387</td></tr>
              </table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html);
        var alu = station.Commodities["Aluminium"];
        Assert.Equal(1168, alu.Delivered);
        Assert.Equal(12555, alu.Required);
        Assert.Equal(3239, alu.PriceCr);
        Assert.Equal(9.3, alu.ProgressPercent, 2);
        Assert.Equal(11387, alu.Remaining);
    }

    [Fact]
    public void ParseStationDepot_MissingColumns_FillsZero()
    {
        var html = """
            <html><body>
              <table>
                <tr><th>Commodity</th><th>Required</th><th>Remaining</th></tr>
                <tr><td>Ceramic Composites</td><td>1,327</td><td>1,327</td></tr>
              </table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html);
        var c = station.Commodities["Ceramic Composites"];
        Assert.Equal(1327, c.Required);
        Assert.Equal(0, c.Delivered); // 列缺失 → 0
        Assert.Equal(0, c.PriceCr);
    }

    // ---------- 边界三态（设计文档 5.2） ----------

    [Fact]
    public void ParseStationDepot_FullyDeliveredStation_IsCompletedTrue()
    {
        // 2026-08 实测：真实完工站无完成提示文本，物资表全部 100%（Remaining 全 0）
        var html = """
            <html><body>
              <table class="tablesorter">
                <thead><th>Resource</th><th>Progress</th><th>Required</th><th>Delivered</th><th>Remaining</th><th>Value</th></thead>
                <tr><td>Aluminium</td><td data-order="100">100%</td><td data-order="1186">1,186</td><td data-order="1186">1,186</td><td data-order="0">0</td><td data-order="3239">3,239 Cr</td></tr>
                <tr><td>Steel</td><td data-order="100">100%</td><td data-order="19436">19,436</td><td data-order="19436">19,436</td><td data-order="0">0</td><td data-order="5057">5,057 Cr</td></tr>
              </table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html, "1234110", "Anotidaishe Bastion");
        Assert.True(station.IsCompleted);
        Assert.Equal(2, station.Commodities.Count);
    }

    [Fact]
    public void ParseStationDepot_CompletedStation_ReturnsIsCompletedNoThrow()
    {
        var html = """
            <html><body>
              <h2>Construction has been completed</h2>
              <table><tr><td>No depot data</td></tr></table>
            </body></html>
            """;
        var station = InaraParser.ParseStationDepot(html);
        Assert.True(station.IsCompleted);
        Assert.Empty(station.Commodities);
    }

    [Fact]
    public void ParseStationDepot_PreparingStation_ReturnsEmptyCommodities()
    {
        var html = "<html><body><table><tr><td>station is preparing for construction</td></tr></table></body></html>";
        var station = InaraParser.ParseStationDepot(html);
        Assert.False(station.IsCompleted);
        Assert.Empty(station.Commodities);
        Assert.Null(station.OverallProgressPercent);
    }

    [Fact]
    public void ParseStationDepot_GarbageHtml_ThrowsParseException()
    {
        // 空内容明确抛异常；非空但无结构 → 空表（视为筹备中），不抛
        Assert.Throws<InaraParseException>(() => InaraParser.ParseStationDepot(""));
    }

    // ---------- 数值清洗 ----------

    [Theory]
    [InlineData("12,555", 12555L)]
    [InlineData("3,239 Cr", 3239L)]
    [InlineData("14241", 14241L)]
    [InlineData(" 1,168 ", 1168L)]
    [InlineData("", 0L, true)]
    [InlineData("n/a", 0L, true)]
    public void NumberCleaner_TryParseLong(string text, long expected, bool expectFail = false)
    {
        var ok = NumberCleaner.TryParseLong(text, out var v);
        Assert.Equal(!expectFail, ok);
        if (!expectFail) Assert.Equal(expected, v);
    }

    [Theory]
    [InlineData("9.3%", 9.3)]
    [InlineData("16.56 %", 16.56)]
    [InlineData("0.0%", 0.0)]
    public void NumberCleaner_TryParseDecimal(string text, double expected)
    {
        Assert.True(NumberCleaner.TryParseDecimal(text, out var v));
        Assert.Equal(expected, v, 2);
    }

    // ---------- URL 模式 ----------

    [Fact]
    public void InaraUrls_ToStationDepot_ReplacesPath()
    {
        Assert.Equal("https://inara.cz/elite/station-depot/686470/",
            InaraUrls.ToStationDepot("https://inara.cz/elite/station/686470/"));
    }

    [Theory]
    [InlineData("/elite/station/686470/", "686470")]
    [InlineData("https://inara.cz/elite/station-depot/686470/", "686470")]
    [InlineData("/elite/starsystem-stations/647750/", null)]
    public void InaraUrls_TryExtractStationId(string url, string? expected)
    {
        Assert.Equal(expected, InaraUrls.TryExtractStationId(url));
    }

    [Theory]
    [InlineData("/elite/starsystem/647750/", "647750")]
    [InlineData("/elite/starsystem-stations/647750/", "647750")]
    [InlineData("/elite/starsystem/?search=X", null)]
    public void InaraUrls_TryExtractSystemId(string url, string? expected)
    {
        Assert.Equal(expected, InaraUrls.TryExtractSystemId(url));
    }

    [Theory]
    [InlineData("https://inara.cz/elite/cmdr/117995/", "117995")]
    [InlineData("/elite/cmdr-architect/117995/", "117995")]
    [InlineData("117995", null)]
    public void InaraUrls_TryExtractCmdrId(string url, string? expected)
    {
        Assert.Equal(expected, InaraUrls.TryExtractCmdrId(url));
    }
}

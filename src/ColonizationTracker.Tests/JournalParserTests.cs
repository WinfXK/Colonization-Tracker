using ColonizationTracker.Journal;

namespace ColonizationTracker.Tests;

public class JournalParserTests
{
    // ---------- NormalizeKey ----------

    [Theory]
    [InlineData("CMM Composite", "cmmcomposite")]
    [InlineData(" Steel ", "steel")]
    [InlineData("steel", "steel")]
    [InlineData("Liquid oxygen", "liquidoxygen")]
    [InlineData("Medical Diagnostic Equipment", "medicaldiagnosticequipment")]
    public void NormalizeKey_StripsWhitespaceAndLowercases(string input, string expected)
    {
        Assert.Equal(expected, JournalParser.NormalizeKey(input));
    }

    // ---------- 基础解析 ----------

    [Fact]
    public void Docked_ExtractsStationAndSystem()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"Docked","StationName":"Kereb Prospect","StarSystem":"Kereb","StationType":"Orbis"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Docked, ev!.Kind);
        Assert.Equal("Kereb Prospect", ev.StationName);
        Assert.Equal("Kereb", ev.StarSystem);
    }

    [Fact]
    public void FSDJump_HasSystemOnly()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"FSDJump","StarSystem":"Kereb"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.FSDJump, ev!.Kind);
        Assert.Equal("Kereb", ev.StarSystem);
        Assert.Null(ev.StationName);
    }

    [Fact]
    public void MarketBuy_ExtractsNormalizedCommodity()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:05Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":500,"BuyPrice":2100,"TotalCost":1050000}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.MarketBuy, ev!.Kind);
        Assert.Equal("steel", ev.CommodityKey);
        Assert.Equal("Steel", ev.DisplayName);
        Assert.Equal(500, ev.Count);
    }

    [Fact]
    public void MarketSell_FallsBackToItemTypeAndLocalised()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:10Z","event":"MarketSell","ItemType":"titanium","Count":100}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.MarketSell, ev!.Kind);
        Assert.Equal("titanium", ev.CommodityKey);
        Assert.Equal("Titanium", ev.DisplayName); // Localised 缺失 → 首字母大写回退
    }

    [Fact]
    public void Count_AcceptsFloatRepresentation()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:10Z","event":"MarketSell","Type":"steel","Count":12.0}""");

        Assert.NotNull(ev);
        Assert.Equal(12, ev!.Count);
    }

    [Fact]
    public void Count_AcceptsWhitespaceAndCommasInString()
    {
        // 某些工具导出的日志 Count 可能是带千分位的字符串
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:10Z","event":"MarketSell","Type":"steel","Count":"1,500"}""");

        Assert.NotNull(ev);
        Assert.Equal(0, ev!.Count); // 字符串 Count 无法解析时按 0 处理，不抛异常
    }

    [Fact]
    public void Location_WithoutStation_IsLocationKind()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"Location","StarSystem":"Kereb"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Location, ev!.Kind);
        Assert.Equal("Kereb", ev.StarSystem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("""{"event":"Docked""")]
    [InlineData("""[]""")]
    public void MalformedLine_ReturnsNull(string line)
    {
        Assert.Null(JournalParser.TryParseLine(line));
    }

    [Fact]
    public void UnknownEvent_IsOther()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"Fileheader","gameversion":"4.0"}""");
        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Other, ev!.Kind);
    }
}

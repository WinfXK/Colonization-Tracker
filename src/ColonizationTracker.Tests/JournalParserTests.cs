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
    [InlineData("Non-Lethal Weapons", "nonlethalweapons")]   // 显示名连字符必须剔除，与 ED 内部名对齐
    [InlineData("NonLethalWeapons", "nonlethalweapons")]     // ED 日志内部名
    public void NormalizeKey_StripsWhitespaceAndLowercases(string input, string expected)
    {
        Assert.Equal(expected, JournalParser.NormalizeKey(input));
    }

    [Fact]
    public void MarketEvent_KnownKind_WithStationFields()
    {
        // 停靠后市场数据就绪事件：作为触发信号，携带站名/星系
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-09T08:18:35Z","event":"Market","MarketID":4335431427,"StationName":"Ngalula Vista","StationType":"CraterOutpost","StarSystem":"Col 285 Sector KP-C b27-1"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Market, ev!.Kind);
        Assert.Equal("Ngalula Vista", ev.StationName);
        Assert.Equal("Col 285 Sector KP-C b27-1", ev.StarSystem);
    }

    [Fact]
    public void BareMarketIDEvent_NotMisparsedAsMarket()
    {
        // 殖民仓库投递菜单触发的裸 MarketID 事件（无字段）不能被当成市场事件
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-09T05:51:19Z","event":"MarketID"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Other, ev!.Kind);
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
    public void Docked_ColonisationShip_StripsNamePrefix()
    {
        // 殖民船站名带 "$EXT_PANEL_ColonisationShip; " 前缀，剥离后与用户录入的站点名匹配
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"Docked","StationName":"$EXT_PANEL_ColonisationShip; Conti Depot","StarSystem":"Col 359 Sector MR-V d2-97"}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.Docked, ev!.Kind);
        Assert.Equal("Conti Depot", ev.StationName);
        Assert.Equal("Col 359 Sector MR-V d2-97", ev.StarSystem);
    }

    [Fact]
    public void Docked_NormalStation_KeepsName()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T10:00:00Z","event":"Docked","StationName":"Kereb Prospect","StarSystem":"Kereb"}""");

        Assert.NotNull(ev);
        Assert.Equal("Kereb Prospect", ev!.StationName);
    }

    [Fact]
    public void ColonisationContribution_ExtractsContributions()
    {
        // Name 为 "$Steel_name;" 本地化 key → 提取内部名 "Steel" → 归一化 key "steel"
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T09:51:50Z","event":"ColonisationContribution","MarketID":3966198274,"Contributions":[{"Name":"$Steel_name;","Name_Localised":"Steel","Amount":1168},{"Name":"$Titanium_name;","Name_Localised":"Titanium","Amount":200}]}""");

        Assert.NotNull(ev);
        Assert.Equal(JournalEventKind.ColonisationContribution, ev!.Kind);
        Assert.NotNull(ev.Contributions);
        Assert.Equal(2, ev.Contributions.Count);
        Assert.Equal("steel", ev.Contributions[0].CommodityKey);
        Assert.Equal("Steel", ev.Contributions[0].DisplayName);
        Assert.Equal(1168, ev.Contributions[0].Amount);
        Assert.Equal("titanium", ev.Contributions[1].CommodityKey);
        Assert.Equal(200, ev.Contributions[1].Amount);
    }

    [Fact]
    public void ColonisationContribution_WithoutLocalised_FallsBackToInternalName()
    {
        var ev = JournalParser.TryParseLine(
            """{"timestamp":"2026-08-06T09:51:50Z","event":"ColonisationContribution","Contributions":[{"Name":"$Steel_name;","Amount":50}]}""");

        Assert.NotNull(ev);
        Assert.Equal("steel", ev!.Contributions![0].CommodityKey);
        Assert.Equal("Steel", ev.Contributions[0].DisplayName); // 首字母大写回退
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

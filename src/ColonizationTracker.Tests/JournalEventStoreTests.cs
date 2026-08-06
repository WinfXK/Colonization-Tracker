using ColonizationTracker.Data;
using ColonizationTracker.Journal;

namespace ColonizationTracker.Tests;

public class JournalEventStoreTests
{
    private static ParsedJournalEvent Dock(string station, string system) =>
        new() { Kind = JournalEventKind.Docked, StationName = station, StarSystem = system,
                EventName = "Docked" };

    private static ParsedJournalEvent FsdJump(string system) =>
        new() { Kind = JournalEventKind.FSDJump, StarSystem = system, EventName = "FSDJump" };

    private static ParsedJournalEvent Buy(string commodity, string display, long count) =>
        new() { Kind = JournalEventKind.MarketBuy, CommodityKey = commodity, DisplayName = display,
                Count = count, EventName = "MarketBuy" };

    private static ParsedJournalEvent Sell(string commodity, string display, long count) =>
        new() { Kind = JournalEventKind.MarketSell, CommodityKey = commodity, DisplayName = display,
                Count = count, EventName = "MarketSell" };

    private static JournalEventStore CreateStore(TestDb t, out List<string> warns)
    {
        var store = new JournalEventStore(t.Db);
        warns = [];
        store.Warning += warns.Add;
        return store;
    }

    // ---------- 购买入库 ----------

    [Fact]
    public void Buy_AddsToStockPool()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Buy("steel", "Steel", 500));
        store.Handle(Buy("steel", "Steel", 200));

        Assert.Equal(700, t.GetStock("steel"));
    }

    [Fact]
    public void Buy_WithFilter_IgnoresCommodityNotInProject()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);

        store.Handle(Buy("titanium", "Titanium", 100));

        Assert.Equal(-1, t.GetStock("titanium"));
        Assert.Single(warns);
        Assert.Contains("已忽略", warns[0]);
    }

    [Fact]
    public void Buy_WithoutActiveProject_WarnsAndIgnores()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var store = CreateStore(t, out var warns);

        store.Handle(Buy("steel", "Steel", 100));

        Assert.Equal(-1, t.GetStock("steel"));
        Assert.Contains("未激活工程", warns[0]);
    }

    [Fact]
    public void Buy_FilterDisabled_RecordsAnything()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var s = t.Db.ReadSettings();
        s.FilterMarketBuyToProject = false;
        t.Db.WriteSettings(s);
        var store = CreateStore(t, out var warns);

        store.Handle(Buy("titanium", "Titanium", 100));

        Assert.Equal(100, t.GetStock("titanium"));
        Assert.Empty(warns);
    }

    // ---------- 卖出提交（严格匹配） ----------

    [Fact]
    public void Sell_AtTargetStation_IncrementsSubmittedAndDecrementsStock()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 300));

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(100, t.GetSubmitted(1, "steel"));
        Assert.Equal(200, t.GetStock("steel"));
    }

    [Fact]
    public void Sell_AtNonTargetStation_IgnoredWithWarning()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);
        store.Handle(Buy("steel", "Steel", 300));

        store.Handle(Dock("Some Other Station", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Equal(300, t.GetStock("steel")); // 库存不受影响
        Assert.Contains("不在当前工程", warns[0]);
    }

    [Fact]
    public void Sell_WithoutDockedPosition_Ignored()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);

        store.Handle(FsdJump("Kereb")); // 跳跃后不认为在站内
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Contains("未确认停靠位置", warns[0]);
    }

    [Fact]
    public void Sell_NoActiveProject_Ignored()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        var store = CreateStore(t, out var warns);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Contains("未激活工程", warns[0]);
    }

    [Fact]
    public void Sell_CommodityNotInDemand_Ignored()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);
        var s = t.Db.ReadSettings();
        s.FilterMarketBuyToProject = false; // 先关过滤才能买到清单外的钛
        t.Db.WriteSettings(s);
        store.Handle(Buy("titanium", "Titanium", 100));

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("titanium", "Titanium", 100));

        // 站点无 titanium 需求行：提交不记录、库存不扣
        Assert.Equal(100, t.GetStock("titanium"));
        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Contains("不需求", warns[^1]);
    }

    [Fact]
    public void Sell_BeyondStock_GoesNegative_AsOverdraft()
    {
        // 超卖（库存不足或日志缺失买入）：库存扣成负数（透支），提交照记
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 50));

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(100, t.GetSubmitted(1, "steel"));
        Assert.Equal(-50, t.GetStock("steel")); // 50-100 = -50 透支
    }

    [Fact]
    public void Sell_WithoutPriorBuy_CreatesNegativeStock()
    {
        // 日志缺失买入：玩家用自己的库存直接提交 → 库存池创建负值（透支量）
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 80));

        Assert.Equal(80, t.GetSubmitted(1, "steel"));
        Assert.Equal(-80, t.GetStock("steel")); // 透支 80
    }

    [Fact]
    public void Sell_AfterOverdraft_ThenBuy_RecoversPositive()
    {
        // 用户场景：需求 20000 缺买入日志直接交 12000（透支），再买 20000 回来 → 持仓 +8000
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 20000));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 12000)); // 日志缺买入，直接交
        store.Handle(Buy("steel", "Steel", 20000));  // 玩家又买 20000

        Assert.Equal(12000, t.GetSubmitted(1, "steel"));
        Assert.Equal(8000, t.GetStock("steel")); // -12000 + 20000 = +8000
    }

    [Fact]
    public void Dock_ThenMoveAway_ClearsDockPosition()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(FsdJump("OtherSys")); // 离开
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Contains("未确认停靠位置", warns[0]);
    }

    [Fact]
    public void Buy_SameCommodity_UpsertsDisplayName()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Buy("steel", "Steel", 100));
        store.Handle(Buy("steel", "Structural Steel", 50));

        Assert.Equal(150, t.GetStock("steel"));
    }

    [Fact]
    public void MultiSell_AccumulatesOnSameStation()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 500));

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));
        store.Handle(Sell("steel", "Steel", 50));

        Assert.Equal(150, t.GetSubmitted(1, "steel"));
        Assert.Equal(350, t.GetStock("steel"));
    }
}

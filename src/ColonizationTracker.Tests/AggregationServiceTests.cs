using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Models;
using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

public class AggregationServiceTests
{
    [Fact]
    public void MultiStation_SameCommodity_MergesIntoOneRow()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 100));
        t.CreateStation(pid, "站B", "Sys", ("steel", "Steel", 50));
        t.CreateStation(pid, "站C", "Sys", ("titanium", "Titanium", 30));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStationSelected(2, true);

        var rows = new AggregationService(t.Db).GetMaterialRows(pid);

        Assert.Single(rows); // 站C 未勾选 → 仅 steel 一行
        Assert.Equal(150, rows[0].Required);
        Assert.Equal(1, rows[0].Index);

        // 勾选站C → 出现两行
        new ProjectRepository(t.Db).SetStationSelected(3, true);
        rows = new AggregationService(t.Db).GetMaterialRows(pid);
        Assert.Equal(2, rows.Count);
        var steel = rows.First(r => r.Commodity == "steel");
        Assert.Equal(150, steel.Required);
    }

    [Fact]
    public void UnselectedStations_AreExcluded()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 100));
        t.CreateStation(pid, "站B", "Sys", ("steel", "Steel", 999));
        new ProjectRepository(t.Db).SetStationSelected(1, true); // 只勾 A

        var rows = new AggregationService(t.Db).GetMaterialRows(pid);

        Assert.Single(rows);
        Assert.Equal(100, rows[0].Required);
    }

    [Fact]
    public void Submitted_And_Purchased_AreSummedAcrossStations()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 100));
        var sidB = t.CreateStation(pid, "站B", "Sys", ("steel", "Steel", 50));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStationSelected(sidB, true);

        // 手动造进度：站A 已提交 30，站B 已提交 20；库存池 40
        var repo = new ProjectRepository(t.Db);
        repo.SetDemandSubmitted(repo.GetDemands(1)[0].Id, 30);
        repo.SetDemandSubmitted(repo.GetDemands(sidB)[0].Id, 20);
        repo.SetStockQuantity("steel", 40);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        // 需求合计 150（100+50）；提交 50；库存 40
        Assert.Equal(50, row.Submitted);
        Assert.Equal(40, row.Purchased);
        Assert.Equal(100, row.Remaining);   // 150-50
        Assert.Equal(60, row.Shortfall);    // 150-50-40（欠购 = 需求-已提交-可用持仓）
        Assert.False(row.PurchasedIsNegative);
        Assert.Equal(1.0 / 3.0, row.Progress, 3);
        Assert.Equal("33%", row.ProgressText);
    }

    [Fact]
    public void Shortfall_ClampsAtZero()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 100));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 500);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(0, row.Shortfall);
    }

    [Fact]
    public void Overdraft_Shortfall_ReflectsTrueGap()
    {
        // 用户场景：需求 20000，日志缺失买入直接交 12000（库存透支 -12000）
        // 欠购应为 8000（而非 20000），否则玩家会重复购买
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(new ProjectRepository(t.Db).GetDemands(1)[0].Id, 12000);
        new ProjectRepository(t.Db).SetStockQuantity("steel", -12000); // 透支（日志缺失买入）

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(-12000, row.Purchased);
        Assert.Equal(12000, row.PurchasedDisplay); // 透支时并入提交量（库存也是买来的）
        Assert.True(row.PurchasedIsNegative);
        Assert.Equal(8000, row.Shortfall); // 20000-12000-0（透支不计可用）
    }

    [Fact]
    public void PurchasedDisplay_AfterBuyAndSubmit_ShowsPurchasedAmount()
    {
        // 用户场景：购买 1168 并全部提交 → 净持仓 0，但"已购买"应显示 1168（确实买过）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 0);      // +1168-1168
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 1168);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(0, row.Purchased);
        Assert.Equal(1168, row.PurchasedDisplay); // max(净 0, 提交 1168)
        Assert.False(row.PurchasedIsNegative);
    }

    [Fact]
    public void PurchasedDisplay_NormalPositiveStock_ShowsTotalPurchased()
    {
        // 买 2000 交 1168 → 已购买 = 净 832 + 提交 1168 = 2000（精确购买量）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 832);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 1168);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(832, row.Purchased);
        Assert.Equal(2000, row.PurchasedDisplay); // 832 + 1168
    }

    [Fact]
    public void PurchasedProgress_ReflectsPurchasedShare_AndClampsAtOne()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 832);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 1168);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(0.1, row.PurchasedProgress, 3); // (832+1168)/20000 = 0.1
        Assert.Equal(1168.0 / 20000, row.Progress, 3); // 蓝段 = 已提交/需求

        // 多买超需求 → 黄段钳制到 1
        new ProjectRepository(t.Db).SetStockQuantity("steel", 50000);
        Assert.Equal(1.0, new AggregationService(t.Db).GetMaterialRows(pid).Single().PurchasedProgress);
    }

    [Fact]
    public void Dashboard_TotalProgress_IsPercentageOfSubmitted()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys",
            ("steel", "Steel", 600), ("titanium", "Titanium", 400));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        var repo = new ProjectRepository(t.Db);
        repo.SetDemandSubmitted(repo.GetDemands(1)[0].Id, 600); // steel 全交
        repo.SetDemandSubmitted(repo.GetDemands(1)[1].Id, 206); // titanium 部分

        var d = new AggregationService(t.Db).GetDashboard(pid, 1000);

        Assert.Equal(80.6, d.TotalProgress, 1); // 806/1000 = 80.6%
    }

    [Fact]
    public void Dashboard_TotalProgress_NoRequired_IsZero()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys");
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        var d = new AggregationService(t.Db).GetDashboard(pid, 1000);

        Assert.Equal(0, d.TotalProgress);
    }

    [Fact]
    public void Overdraft_ThenBuy_ShortfallDropsToZero()
    {
        // 透支 -12000 后再买入 20000 → 持仓 +8000，欠购归零
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(new ProjectRepository(t.Db).GetDemands(1)[0].Id, 12000);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 8000); // -12000 + 20000

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(8000, row.Purchased);
        Assert.False(row.PurchasedIsNegative);
        Assert.Equal(0, row.Shortfall); // 20000-12000-8000
    }

    [Fact]
    public void NoActiveProject_ReturnsEmptyRows()
    {
        using var t = TestDb.Create();
        Assert.Empty(new AggregationService(t.Db).GetMaterialRows(0));
    }

    // ---------- 单站购买辅助（GetStationShortfalls） ----------

    [Fact]
    public void StationShortfalls_CombinesDemandWithGlobalStock()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys",
            ("steel", "Steel", 200), ("titanium", "Titanium", 100));
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 50); // steel 已交 50
        new ProjectRepository(t.Db).SetStockQuantity("steel", 80); // 全局库存 80

        var rows = new AggregationService(t.Db).GetStationShortfalls(1);

        Assert.Equal(2, rows.Count);
        var steel = rows.Single(r => r.Commodity == "steel");
        Assert.Equal(200, steel.Required);
        Assert.Equal(50, steel.Submitted);
        Assert.Equal(130, steel.Purchased); // max(0,80)+50
        Assert.Equal(70, steel.Shortfall);  // 200-50-80
        var titanium = rows.Single(r => r.Commodity == "titanium");
        Assert.Equal(100, titanium.Shortfall); // 100-0-0（无库存无提交）
    }

    [Fact]
    public void StationShortfalls_IsolatedPerStation()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 200));
        t.CreateStation(pid, "站B", "Sys", ("steel", "Steel", 500));

        var rowsA = new AggregationService(t.Db).GetStationShortfalls(1);
        var rowsB = new AggregationService(t.Db).GetStationShortfalls(2);

        Assert.Single(rowsA);
        Assert.Equal(200, rowsA[0].Required);
        Assert.Single(rowsB);
        Assert.Equal(500, rowsB[0].Required);
    }

    [Fact]
    public void StationShortfalls_NegativeStock_CountsZeroAvailable()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 100));
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 40);
        new ProjectRepository(t.Db).SetStockQuantity("steel", -30); // 历史透支

        var row = new AggregationService(t.Db).GetStationShortfalls(1).Single();

        Assert.Equal(60, row.Shortfall);  // 100-40-max(0,-30)
        Assert.Equal(40, row.Purchased);  // max(0,-30)+40
    }

    [Fact]
    public void StationShortfalls_FiltersZeroRequirement()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 0));

        Assert.Empty(new AggregationService(t.Db).GetStationShortfalls(1));
    }

    [Fact]
    public void StationShortfalls_RecentlyPurchased_First_ThenByShortfall()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys",
            ("steel", "Steel", 1000), ("titanium", "Titanium", 500), ("water", "Water", 800));
        t.SetActiveProject(pid);
        var store = new JournalEventStore(t.Db);
        // 购买 steel（最近交互=仅购买），titanium/water 从未购买
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.Docked, EventName = "Docked",
            StationName = "St", StarSystem = "Sys",
        });
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.MarketBuy, EventName = "MarketBuy",
            CommodityKey = "steel", DisplayName = "Steel", Count = 100,
        });

        var rows = new AggregationService(t.Db).GetStationShortfalls(1);

        Assert.Equal("steel", rows[0].Commodity);  // 购买过的排最前
        Assert.Equal("water", rows[1].Commodity);  // 未购买按欠购量降序：water 800
        Assert.Equal("titanium", rows[2].Commodity); // titanium 500
    }

    // ---------- 悬浮窗分组清单（GetShortfallGroups：标题站名下的商品必须本站确认有售） ----------

    [Fact]
    public void Groups_StationSold_FirstGroup_OthersInSeparatedGroup()
    {
        // 玩家在非工程站（Ngalula Vista）购买 cmmcomposite（= 该站确认有售）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("cmmcomposite", "CMM Composite", 500), ("steel", "Steel", 1000),
            ("titanium", "Titanium", 200));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        var store = new JournalEventStore(t.Db);
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.Docked, EventName = "Docked",
            StationName = "Ngalula Vista", StarSystem = "OtherSys",
        });
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.MarketBuy, EventName = "MarketBuy",
            CommodityKey = "cmmcomposite", DisplayName = "CMM Composite", Count = 100,
        });

        var groups = new AggregationService(t.Db)
            .GetShortfallGroups(pid, "OtherSys", "Ngalula Vista", 5);

        Assert.Equal(2, groups.Count);
        Assert.Null(groups[0].Label); // 组 1：本站确认有售，直接列于标题下
        Assert.Equal("cmmcomposite", groups[0].Rows[0].Commodity);
        Assert.Equal("其它站需求", groups[1].Label); // 组 2：分割线分隔，其余欠购按量
        Assert.Equal("steel", groups[1].Rows[0].Commodity); // steel 1000 > titanium 200
        Assert.Equal("titanium", groups[1].Rows[1].Commodity);
    }

    [Fact]
    public void Groups_NoStationSaleProof_SingleGroup()
    {
        // 当前站从未购买过任何商品 → 无组 1，仅一组（其它站需求），标题不带站名
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("steel", "Steel", 1000), ("titanium", "Titanium", 200));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        var groups = new AggregationService(t.Db)
            .GetShortfallGroups(pid, "OtherSys", "Ngalula Vista", 5);

        Assert.Single(groups);
        Assert.Equal("其它站需求", groups[0].Label);
        Assert.Equal("steel", groups[0].Rows[0].Commodity); // 按欠购量
    }

    [Fact]
    public void Groups_DockedAtProjectStation_ItsOwnDemandsInFirstGroup()
    {
        // 着陆 Conti Depot（工程站，有需求清单）→ 其自身需求欠购进入组 1（标题带站名），
        // 其它勾选站（Depot2）需求归组 2「其它站需求」
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("cmmcomposite", "CMM Composite", 500), ("steel", "Steel", 1000));
        t.CreateStation(pid, "Depot2", "Sys", ("titanium", "Titanium", 200));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStationSelected(2, true);

        var groups = new AggregationService(t.Db).GetShortfallGroups(pid, "Sys", "Conti Depot", 5);

        Assert.Equal(2, groups.Count);
        Assert.Null(groups[0].Label); // 组 1：本站（Conti Depot）自身需求
        Assert.Equal(["steel", "cmmcomposite"],
            groups[0].Rows.Select(r => r.Commodity).ToArray()); // 无购买记录 → 按欠购量
        Assert.Equal("其它站需求", groups[1].Label); // Depot2 的需求
        Assert.Equal("titanium", groups[1].Rows.Single().Commodity);
    }

    [Fact]
    public void Groups_BoughtAndFilled_NotShownAtAll()
    {
        // 本站买过但已买够（欠购=0）→ 从清单消失（不占位）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("cmmcomposite", "CMM Composite", 100), ("steel", "Steel", 500));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        var store = new JournalEventStore(t.Db);
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.Docked, EventName = "Docked",
            StationName = "Ngalula Vista", StarSystem = "OtherSys",
        });
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.MarketBuy, EventName = "MarketBuy",
            CommodityKey = "cmmcomposite", DisplayName = "CMM Composite", Count = 150, // 买够
        });

        var groups = new AggregationService(t.Db)
            .GetShortfallGroups(pid, "OtherSys", "Ngalula Vista", 5);

        Assert.Single(groups); // 组 1 消失（买够），只剩其它站需求
        Assert.Equal("其它站需求", groups[0].Label);
        Assert.Equal("steel", groups[0].Rows.Single().Commodity);
    }

    [Fact]
    public void StationShortfalls_MaxRows_Truncates()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys",
            ("steel", "Steel", 100), ("titanium", "Titanium", 200),
            ("water", "Water", 300), ("polymers", "Polymers", 400));

        var rows = new AggregationService(t.Db).GetStationShortfalls(1, maxRows: 3);

        Assert.Equal(3, rows.Count);
        Assert.Equal("polymers", rows[0].Commodity); // 无购买记录 → 按欠购量降序
    }

    // ---------- 库存归属购买时的勾选工程 ----------

    [Fact]
    public void StockIsolated_OtherProjectStock_NotCounted_UntilMerge()
    {
        // 工程 1 买 Steel → 切工程 2：归属模式不计入工程 1 库存；合并模式计入
        using var t = TestDb.Create();
        var pid1 = t.CreateProjectWithStation("P1", "St1", "Sys", ("steel", "Steel", 1000));
        t.SetActiveProject(pid1);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 400); // 归属工程 1

        var pid2 = t.CreateProjectWithStation("P2", "St2", "Sys2", ("steel", "Steel", 1000));
        t.SetActiveProject(pid2);
        new ProjectRepository(t.Db).SetStationSelected(2, true);

        var agg = new AggregationService(t.Db);
        var isolated = agg.GetMaterialRows(pid2).Single();
        Assert.Equal(0, isolated.Purchased);  // 工程 1 的库存不计入
        Assert.Equal(1000, isolated.Shortfall);

        t.Db.SetSetting("stockIsolated", "False"); // 合并模式
        var merged = agg.GetMaterialRows(pid2).Single();
        Assert.Equal(400, merged.Purchased);  // 跨工程合并
        Assert.Equal(600, merged.Shortfall);
    }

    // ---------- 看板 ----------

    [Fact]
    public void Dashboard_CeilTrips()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 150));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        t.Db.SetSetting("cargoCapacity", "100");

        var d = new AggregationService(t.Db).GetDashboard(pid, 100);

        Assert.Equal(1, d.MaterialCount);
        Assert.Equal(150, d.TotalRequired);
        Assert.Equal(150, d.TotalRemaining);
        Assert.Equal(2, d.TripsRemaining); // ceil(150/100)
        Assert.Equal(0, d.TotalSubmitted);
    }

    [Fact]
    public void Dashboard_DaysLeft_And_PerDay()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 300));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).UpdateProject(new Models.Project { Id = pid, Name = "P", Deadline = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd") });
        t.Db.SetSetting("cargoCapacity", "100");

        var d = new AggregationService(t.Db).GetDashboard(pid, 100);

        Assert.Equal(3, d.DaysLeft);
        Assert.Equal(1, d.TripsPerDay);   // ceil(3/3)
        Assert.Equal(100, d.TonsPerDay);  // ceil(300/3)
    }

    [Fact]
    public void Dashboard_NoDeadline_NullDays()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 300));
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        var d = new AggregationService(t.Db).GetDashboard(pid, 100);

        Assert.Null(d.DaysLeft);
        Assert.Equal(-1, d.TripsPerDay);
    }

    [Fact]
    public void Dashboard_ZeroCapacity_NotComputable()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 300));
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        var d = new AggregationService(t.Db).GetDashboard(pid, 0);

        Assert.Equal(-1, d.TripsRemaining);
    }

    [Fact]
    public void Dashboard_ExpiredDeadline_IsUrgent()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 300));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).UpdateProject(new Models.Project { Id = pid, Name = "P", Deadline = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd") });

        var d = new AggregationService(t.Db).GetDashboard(pid, 100);

        Assert.Equal(-1, d.DaysLeft);
        Assert.True(d.IsUrgent);
        Assert.Equal(-1, d.TripsPerDay);
    }

    [Fact]
    public void Dashboard_Urgent_WhenDaysTight_Or_HighTonnage()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 300));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        // 8 天完成 300 吨 → 38吨/天，不超阈值 500 → 不告警
        new ProjectRepository(t.Db).UpdateProject(new Models.Project { Id = pid, Name = "P", Deadline = DateTime.Today.AddDays(8).ToString("yyyy-MM-dd") });
        Assert.False(new AggregationService(t.Db).GetDashboard(pid, 100).IsUrgent);

        // 1 天 → 紧迫
        new ProjectRepository(t.Db).UpdateProject(new Models.Project { Id = pid, Name = "P", Deadline = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd") });
        Assert.True(new AggregationService(t.Db).GetDashboard(pid, 100).IsUrgent);
    }

    [Fact]
    public void Dashboard_TotalPurchased_SumsAcrossRows()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys",
            ("steel", "Steel", 1000), ("titanium", "Titanium", 500));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        var repo = new ProjectRepository(t.Db);
        var demands = repo.GetDemands(1);
        repo.SetStockQuantity("steel", 300);   // 买 300 交 0 → 已购买 300
        repo.SetDemandSubmitted(demands[0].Id, 100); // steel 已购买 = 300 + 100 = 400
        repo.SetDemandSubmitted(demands[1].Id, 200); // titanium 无库存 → 已购买 = 200

        var d = new AggregationService(t.Db).GetDashboard(pid, 1000);

        Assert.Equal(600, d.TotalPurchased); // 400 + 200
        Assert.Equal(300, d.TotalSubmitted);
        Assert.Equal(900, d.TotalPurchasedRemaining); // 1500 需求 - 600 已购买
    }

    [Fact]
    public void Dashboard_ZeroRemaining_AllZero()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 100));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(new ProjectRepository(t.Db).GetDemands(1)[0].Id, 100);

        var d = new AggregationService(t.Db).GetDashboard(pid, 100);

        Assert.Equal(0, d.TotalRemaining);
        Assert.Equal(0, d.TripsRemaining);
        Assert.Equal(0, d.TripsPerDay);
        Assert.Equal(0, d.TonsPerDay);
    }
}

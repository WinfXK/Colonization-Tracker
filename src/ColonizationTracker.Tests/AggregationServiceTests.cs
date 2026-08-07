using ColonizationTracker.Data;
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
    public void PurchasedDisplay_NormalPositiveStock_ShowsStock()
    {
        // 买 2000 交 1168 → 净 832 < 提交 1168 → 显示 1168（按用户规则并入提交量）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 20000));
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 832);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 1168);

        var row = new AggregationService(t.Db).GetMaterialRows(pid).Single();

        Assert.Equal(832, row.Purchased);
        Assert.Equal(1168, row.PurchasedDisplay);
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

using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Services;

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
        var infos = new List<string>();
        store.Info += infos.Add;

        store.Handle(Buy("titanium", "Titanium", 100));

        Assert.Equal(-1, t.GetStock("titanium"));
        Assert.Single(warns);
        Assert.Contains("已忽略", warns[0]);
        // 忽略时不得输出「→ 库存池」成功消息（曾无条件输出造成"已入池"假象）
        Assert.Empty(infos);
    }

    [Fact]
    public void Buy_NonLethalWeapons_WithHyphenatedDisplayName_AddsToStockPool()
    {
        using var t = TestDb.Create();
        // 需求清单 key 与 ED 日志内部名一致（无连字符）；显示名保留连字符
        t.CreateProjectWithStation("P", "St", "Sys",
            ("nonlethalweapons", "Non-Lethal Weapons", 25));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);

        store.Handle(Buy("nonlethalweapons", "Non-Lethal Weapons", 25));

        Assert.Equal(25, t.GetStock("nonlethalweapons"));
        Assert.Empty(warns);
    }

    [Fact]
    public void MigrationV5_NormalizesLegacyKeys_AndSurvivesReload()
    {
        using var t = TestDb.Create();
        // 迁移前旧库：清单 key 带连字符（"Non-Lethal Weapons" 显示名归一化残留）
        var sid = t.CreateProjectWithStation("P", "St", "Sys",
            ("non-lethalweapons", "Non-Lethal Weapons", 25));
        // 库存池也存在旧 key 记录
        t.Db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO StockItems(Commodity, DisplayName, Quantity) VALUES(@c, @d, @n);";
            cmd.Parameters.AddWithValue("@c", "non-lethalweapons");
            cmd.Parameters.AddWithValue("@d", "Non-Lethal Weapons");
            cmd.Parameters.AddWithValue("@n", 25);
            cmd.ExecuteNonQuery();
            return 0;
        });

        // 模拟旧库（user_version 回退到 v4）后重建连接，触发真实 v5 迁移路径
        t.Db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 4;";
            cmd.ExecuteNonQuery();
            return 0;
        });
        using (var upgraded = new DatabaseService(t.DbPath)) { }

        // 需求与库存 key 均已规范化，且合并后数量正确
        Assert.Equal(25, new ProjectRepository(t.Db)
            .GetDemands(sid).First(d => d.Commodity == "nonlethalweapons").Required);
        Assert.Equal(25, t.GetStock("nonlethalweapons"));
        Assert.Equal(-1, t.GetStock("non-lethalweapons"));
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
    public void Sell_BeyondStock_AutoBackfillsPurchase()
    {
        // 超卖（库存不足或日志缺失买入）：自动补记购买缺口，库存扣至 0 不再透支
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 50));

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 100));

        Assert.Equal(100, t.GetSubmitted(1, "steel"));
        Assert.Equal(0, t.GetStock("steel")); // 补购缺口 50 → 50+50-100 = 0
    }

    [Fact]
    public void Sell_WithoutPriorBuy_AutoBackfillsPurchase()
    {
        // 日志缺失买入：玩家用自己的库存直接提交 → 自动补记全额购买，库存归 0
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 80));

        Assert.Equal(80, t.GetSubmitted(1, "steel"));
        Assert.Equal(0, t.GetStock("steel")); // 自动补购 80 → 80-80 = 0
    }

    // ---------- 完成音效判定（本次事件跨过需求 100% 才算完成） ----------

    [Fact]
    public void Submission_OverboughtStock_NotCompleted_UntilSubmittedHitsRequirement()
    {
        // 用户场景回归：需求 12555，已超买但只交了 9051 → 提交 1168 后进度 10219/12555，
        // 「已提交」未跨过 100% → 完成判定必须为 false（购买量已满与提交事件无关）
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("aluminium", "Aluminium", 12555));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("aluminium", 13000); // 超买
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 9051);

        var store = CreateStore(t, out _);
        (string, bool) last = default;
        store.SubmissionRecorded += (c, done) => last = (c, done);
        store.Handle(Dock("Conti Depot", "Sys"));
        store.Handle(Sell("aluminium", "Aluminium", 1168));

        Assert.Equal("aluminium", last.Item1);
        Assert.False(last.Item2); // 10219/12555 未完成，播放提交音
    }

    [Fact]
    public void Submission_CrossingRequirement_CompletedOnce()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("steel", "Steel", 500));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 480);

        var store = CreateStore(t, out var warns);
        var events = new List<(string, bool)>();
        store.SubmissionRecorded += (c, done) => events.Add((c, done));
        store.Handle(Dock("Conti Depot", "Sys"));

        store.Handle(Sell("steel", "Steel", 50));  // 480→530 跨过 500 → true
        store.Handle(Sell("steel", "Steel", 20));  // 已双达成 → 事件被忽略，不再触发音效

        Assert.Equal([("steel", true)], events);   // 完成只响一次
        Assert.Contains(warns, m => m.Contains("已达成目标"));
        Assert.Equal(530, t.GetSubmitted(1, "steel")); // 达成后的提交不记账
    }

    [Fact]
    public void Buy_CrossingRequirement_CompletedOnce_AndSubmissionIgnoresBuy()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("steel", "Steel", 100));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 60); // 已购买 60

        var store = CreateStore(t, out _);
        var buys = new List<(string, bool)>();
        var submits = new List<(string, bool)>();
        store.BuyRecorded += (c, done) => buys.Add((c, done));
        store.SubmissionRecorded += (c, done) => submits.Add((c, done));

        store.Handle(Buy("steel", "Steel", 50)); // 60→110 跨过 100 → true（买满响一次）
        store.Handle(Buy("steel", "Steel", 10)); // 已买满再买 → false（不重复）
        store.Handle(Dock("Conti Depot", "Sys"));
        store.Handle(Sell("steel", "Steel", 30)); // 提交进度 30/100 未跨过 → false（购买满无关）

        Assert.Equal([("steel", true), ("steel", false)], buys);
        Assert.Equal([("steel", false)], submits);
    }

    // ---------- 目标达成后忽略（勾选站点：提交与购买均达 100% → 后续事件与目标无关） ----------

    [Fact]
    public void Buy_AfterTargetFullyReached_IgnoredAndStockUnchanged()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 100); // 提交已满
        new ProjectRepository(t.Db).SetStockQuantity("steel", 100); // 已购买 200 ≥ 100

        var store = CreateStore(t, out var warns);
        var buys = new List<(string, bool)>();
        store.BuyRecorded += (c, done) => buys.Add((c, done));

        store.Handle(Buy("steel", "Steel", 50));

        Assert.Equal(100, t.GetStock("steel")); // 不累加
        Assert.Contains(warns, m => m.Contains("已达成目标"));
        Assert.Empty(buys); // 被忽略 → 不触发音效事件
    }

    [Fact]
    public void Submission_AfterTargetFullyReached_IgnoredAndCountersUnchanged()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 100);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 100);

        var store = CreateStore(t, out var warns);
        var submits = new List<(string, bool)>();
        store.SubmissionRecorded += (c, done) => submits.Add((c, done));

        store.Handle(Dock("Conti Depot", "Sys"));
        store.Handle(Sell("steel", "Steel", 50));

        Assert.Equal(100, t.GetSubmitted(1, "steel")); // 不记账
        Assert.Equal(100, t.GetStock("steel"));        // 不扣减
        Assert.Contains(warns, m => m.Contains("已达成目标"));
        Assert.Empty(submits);
    }

    [Fact]
    public void Buy_WhenPurchasedFullButSubmissionPending_StillRecorded()
    {
        // 购买已满但提交未满（正在交付中）→ 未双达成，购买继续入池
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 80);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 100);

        var store = CreateStore(t, out var warns);
        store.Handle(Buy("steel", "Steel", 50));

        Assert.Equal(150, t.GetStock("steel")); // 正常累加
        Assert.DoesNotContain(warns, m => m.Contains("已达成目标"));
    }

    [Fact]
    public void Sell_Backfill_InfoMentionsAutoBackfill()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        var infos = new List<string>();
        store.Info += infos.Add;

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 80));

        Assert.Contains(infos, m => m.Contains("自动补记购买 80"));
    }

    [Fact]
    public void Sell_AfterBackfill_ThenBuy_KeepsPositive()
    {
        // 用户场景：需求 20000 缺买入日志直接交 12000（自动补购 12000，库存归 0），
        // 再买 20000 回来 → 持仓 +20000（不再有透支抵消）
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 20000));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Dock("Kereb Prospect", "Kereb"));
        store.Handle(Sell("steel", "Steel", 12000)); // 日志缺买入，直接交（自动补购）
        store.Handle(Buy("steel", "Steel", 20000));  // 玩家又买 20000

        Assert.Equal(12000, t.GetSubmitted(1, "steel"));
        Assert.Equal(20000, t.GetStock("steel")); // 0 + 20000 = +20000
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

    // ---------- 殖民地贡献（ColonisationContribution） ----------

    private static ParsedJournalEvent Contribute(params Contribution[] contributions) =>
        new()
        {
            Kind = JournalEventKind.ColonisationContribution,
            EventName = "ColonisationContribution",
            Contributions = [.. contributions],
        };

    [Fact]
    public void Contribution_AtTargetStation_RecordsSubmittedAndDeductsStock()
    {
        // 用户场景：停靠殖民船贡献 1168 Steel
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Col 359 Sector MR-V d2-97",
            ("steel", "Steel", 19436));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 1168));

        store.Handle(Dock("Conti Depot", "Col 359 Sector MR-V d2-97"));
        store.Handle(Contribute(new Contribution("steel", "Steel", 1168)));

        Assert.Equal(1168, t.GetSubmitted(1, "steel"));
        Assert.Equal(0, t.GetStock("steel")); // 1168 - 1168
    }

    [Fact]
    public void Contribution_MultipleCommodities_InOneEvent()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys",
            ("steel", "Steel", 500), ("titanium", "Titanium", 200));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Buy("steel", "Steel", 100));
        store.Handle(Buy("titanium", "Titanium", 200));

        store.Handle(Dock("Conti Depot", "Sys"));
        store.Handle(Contribute(
            new Contribution("steel", "Steel", 100),
            new Contribution("titanium", "Titanium", 200)));

        Assert.Equal(100, t.GetSubmitted(1, "steel"));
        Assert.Equal(200, t.GetSubmitted(1, "titanium"));
        Assert.Equal(0, t.GetStock("steel"));
        Assert.Equal(0, t.GetStock("titanium"));
    }

    [Fact]
    public void Contribution_AtNonTargetStation_IgnoredWithWarning()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out var warns);
        store.Handle(Buy("steel", "Steel", 300));

        store.Handle(Dock("Some Other Station", "Sys"));
        store.Handle(Contribute(new Contribution("steel", "Steel", 100)));

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Equal(300, t.GetStock("steel")); // 库存不受影响
        Assert.Contains("不在当前工程", warns[0]);
    }

    [Fact]
    public void Contribution_WithoutPriorBuy_AutoBackfillsPurchase()
    {
        // 日志缺失买入：贡献自动补记购买，库存归 0 不再透支
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 19436));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);

        store.Handle(Dock("Conti Depot", "Sys"));
        store.Handle(Contribute(new Contribution("steel", "Steel", 1168)));

        Assert.Equal(1168, t.GetSubmitted(1, "steel"));
        Assert.Equal(0, t.GetStock("steel")); // 自动补购 1168 → 1168-1168 = 0
    }

    [Fact]
    public void Contribution_RecordsTodaySubmitted_ByEventTimestamp()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(pid);
        var store = CreateStore(t, out _);
        var today = DateTime.Today;
        store.Handle(Buy("steel", "Steel", 300));
        store.Handle(Dock("Conti Depot", "Sys"));

        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.ColonisationContribution,
            EventName = "ColonisationContribution",
            Timestamp = new DateTimeOffset(today.AddHours(10)), // 今天 10:00 本地
            Contributions = [new Contribution("steel", "Steel", 100)],
        });
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.ColonisationContribution,
            EventName = "ColonisationContribution",
            Timestamp = new DateTimeOffset(today.AddHours(12)),
            Contributions = [new Contribution("steel", "Steel", 50)],
        });
        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.ColonisationContribution,
            EventName = "ColonisationContribution",
            Timestamp = new DateTimeOffset(today.AddDays(-1).AddHours(9)), // 昨天不计入
            Contributions = [new Contribution("steel", "Steel", 999)],
        });

        var agg = new AggregationService(t.Db, () => today);
        Assert.Equal(150, agg.GetDashboard(pid, 1000).TodaySubmitted);
    }

    [Fact]
    public void MigrationV8_AddsProjectId_AndBackfillsActiveProject()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 100));
        t.SetActiveProject(1);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 500); // 归属工程 1
        t.Db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 7;"; // 回退触发 v8 重跑（幂等）
            cmd.ExecuteNonQuery();
            return 0;
        });
        using (var upgraded = new DatabaseService(t.DbPath)) { }

        Assert.Equal(500, t.GetStock("steel")); // 数据保留（合并 SUM）
        // UNIQUE(ProjectId, Commodity) 生效：同工程同商品覆写不重复
        new ProjectRepository(t.Db).SetStockQuantity("steel", 300);
        Assert.Equal(300, t.GetStock("steel"));
    }

    [Fact]
    public void MigrationV7_EnablesOverlayAndLockByDefault()
    {
        using var t = TestDb.Create();
        // 模拟旧库：悬浮窗被关过，回退 user_version 后重建触发 v7 强制开启（默认全开）
        t.Db.WriteSettings(new Models.AppSettings { FloatOverlayEnabled = false, FloatOverlayLocked = false });
        t.Db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 6;";
            cmd.ExecuteNonQuery();
            return 0;
        });
        using (var upgraded = new DatabaseService(t.DbPath)) { }

        var s = t.Db.ReadSettings();
        Assert.True(s.FloatOverlayEnabled);
        Assert.True(s.FloatOverlayLocked);
    }

    // ---------- 交易历史（重启恢复悬浮窗/连续购买序列） ----------

    [Fact]
    public void BuyAndSubmit_WriteTradeHistory_WithStation()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var store = CreateStore(t, out _);
        store.Handle(Dock("Conti Depot", "Sys")); // 真实时序：先停靠再购买（历史带站名）
        store.Handle(Buy("steel", "Steel", 300));
        store.Handle(Sell("steel", "Steel", 100));

        var trades = new ProjectRepository(t.Db).GetRecentTrades(10);

        Assert.Equal(2, trades.Count); // 最新在前：先 submit 后 buy
        Assert.Equal("submit", trades[0].Kind);
        Assert.Equal("steel", trades[0].Commodity);
        Assert.Equal(100, trades[0].Count);
        Assert.Equal("Conti Depot", trades[0].StationName);
        Assert.Equal("Sys", trades[0].SystemName);

        Assert.Equal("buy", trades[1].Kind);
        Assert.Equal("steel", trades[1].Commodity);
        Assert.Equal(300, trades[1].Count);
        Assert.Equal("Conti Depot", trades[1].StationName);
    }

    [Fact]
    public void IgnoredBuy_DoesNotWriteTradeHistory()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        t.SetActiveProject(1);
        new ProjectRepository(t.Db).SetStationSelected(1, true); // 勾选站点（完成判断按勾选总和）
        new ProjectRepository(t.Db).SetDemandSubmitted(
            new ProjectRepository(t.Db).GetDemands(1)[0].Id, 100);
        new ProjectRepository(t.Db).SetStockQuantity("steel", 100); // 已双达成
        var store = CreateStore(t, out var warns);

        store.Handle(Buy("steel", "Steel", 50)); // 被忽略

        Assert.Contains(warns, m => m.Contains("已达成目标")); // 确认忽略真的发生
        Assert.Empty(new ProjectRepository(t.Db).GetRecentTrades(10));
    }

    // ---------- 停靠 / 市场事件出口（购买辅助触发信号） ----------

    [Fact]
    public void Docked_TriggersDockedAt_WithSystemAndStation()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        var store = CreateStore(t, out _);
        (string, string) received = default;
        store.DockedAt += (sys, st) => received = (sys, st);

        store.Handle(Dock("Conti Depot", "Sys"));

        Assert.Equal(("Sys", "Conti Depot"), received);
    }

    [Fact]
    public void Market_TriggersMarketOpened_WithSystemAndStation()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Conti Depot", "Sys", ("steel", "Steel", 100));
        var store = CreateStore(t, out _);
        (string, string) received = default;
        store.MarketOpened += (sys, st) => received = (sys, st);

        store.Handle(new ParsedJournalEvent
        {
            Kind = JournalEventKind.Market,
            EventName = "Market",
            StationName = "Conti Depot",
            StarSystem = "Sys",
        });

        Assert.Equal(("Sys", "Conti Depot"), received);
    }
}

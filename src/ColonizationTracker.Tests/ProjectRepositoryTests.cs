using ColonizationTracker.Data;
using ColonizationTracker.Models;
using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

/// <summary>ProjectRepository CRUD 行为测试（重点：手动修正与激活工程落库）。</summary>
public class ProjectRepositoryTests
{
    [Fact]
    public void SetDemandSubmitted_PersistsAcrossConnections()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var demand = repo.GetDemands(1).Single(d => d.Commodity == "steel");

        repo.SetDemandSubmitted(demand.Id, 1168);

        // 新读连接验证已落库（模拟重启后不丢）
        Assert.Equal(1168, repo.GetDemands(1).Single(d => d.Commodity == "steel").Submitted);
    }

    [Fact]
    public void SetDemandSubmitted_NegativeValue_ClampedToZero()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var demand = repo.GetDemands(1).Single(d => d.Commodity == "steel");

        repo.SetDemandSubmitted(demand.Id, -5);

        Assert.Equal(0, repo.GetDemands(1).Single(d => d.Commodity == "steel").Submitted);
    }

    [Fact]
    public void RecordSubmission_AppendsInsteadOfOverwrites()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var demand = repo.GetDemands(1).Single(d => d.Commodity == "steel");

        repo.RecordSubmission(1, "steel", "Steel", 100); // 已有提交 0 → 100
        repo.RecordSubmission(1, "steel", "Steel", 50);  // 再追加 → 150（覆写会变 50）

        Assert.Equal(150, repo.GetDemands(1).Single(d => d.Commodity == "steel").Submitted);
    }

    [Fact]
    public void RecordSubmission_AutoBackfillsPurchase_WhenStockInsufficient()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);

        repo.RecordSubmission(1, "steel", "Steel", 1168); // 无库存 → 自动补购 1168，库存归 0
        Assert.Equal(0, t.GetStock("steel"));
        Assert.Equal(1168, t.GetSubmitted(1, "steel"));

        repo.RecordSubmission(1, "steel", "Steel", 200); // 仍无库存 → 再自动补购 200
        Assert.Equal(0, t.GetStock("steel"));
        Assert.Equal(1368, t.GetSubmitted(1, "steel"));
    }

    [Fact]
    public void RecordSubmission_NonPositiveAmount_Ignored()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);

        repo.RecordSubmission(1, "steel", "Steel", 0);
        repo.RecordSubmission(1, "steel", "Steel", -5);

        Assert.Equal(0, t.GetSubmitted(1, "steel"));
        Assert.Equal(-1, t.GetStock("steel")); // 无记录
    }

    [Fact]
    public void AddStation_WithAliasAndDescription_Persists()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys");
        var repo = new ProjectRepository(t.Db);

        var sid = repo.AddStation(pid, "QZT-05Q", "Kereb", "主站", "5 A");
        var station = repo.GetStations(pid).Single(s => s.Id == sid);

        Assert.Equal("QZT-05Q", station.Name);        // 真实站名（日志匹配键）
        Assert.Equal("主站", station.Alias);           // 显示别名
        Assert.Equal("5 A", station.Description);     // 位置描述
        Assert.Equal("主站", station.DisplayName);     // 显示名 = 别名优先
    }

    [Fact]
    public void UpdateStation_UpdatesAliasAndDescription()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys");
        var repo = new ProjectRepository(t.Db);
        var station = repo.GetStations(pid)[0];

        station.Alias = "新别名";
        station.Description = "3 B";
        repo.UpdateStation(station);

        var reloaded = repo.GetStations(pid)[0];
        Assert.Equal("新别名", reloaded.Alias);
        Assert.Equal("3 B", reloaded.Description);
        Assert.Equal("新别名", reloaded.DisplayName);
    }

    [Fact]
    public void Station_DisplayName_FallsBackToName_WhenNoAlias()
    {
        var station = new Station { Name = "Conti Depot" };
        Assert.Equal("Conti Depot", station.DisplayName);

        station.Alias = "";
        Assert.Equal("Conti Depot", station.DisplayName);

        station.Alias = "主站";
        Assert.Equal("主站", station.DisplayName);
    }

    [Fact]
    public void RecordSubmission_RecordsDailySubmission()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "St", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var today = DateTime.Today;

        repo.RecordSubmission(1, "steel", "Steel", 100, today);
        repo.RecordSubmission(1, "steel", "Steel", 50, today);
        repo.RecordSubmission(1, "steel", "Steel", 30, today.AddDays(-1)); // 昨天不计入今日

        var agg = new AggregationService(t.Db, () => today);
        Assert.Equal(150, agg.GetDashboard(pid, 1000).TodaySubmitted);
    }

    [Fact]
    public void SetActiveProjectId_Zero_StoresNull_AndReadsBackAsZero()
    {
        // 事件层读库判「未激活」依赖此语义：NULL → GetActiveProjectId 返回 0
        using var t = TestDb.Create();

        t.Db.SetActiveProjectId(7);
        Assert.Equal(7, t.Db.GetActiveProjectId());

        t.Db.SetActiveProjectId(0);
        Assert.Equal(0, t.Db.GetActiveProjectId());
    }
}

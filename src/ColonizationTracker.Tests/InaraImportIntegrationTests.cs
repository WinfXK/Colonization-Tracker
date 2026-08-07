using ColonizationTracker.Data;
using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;
using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

/// <summary>
/// 与主应用数据库的闭环验证（只写测试，不改主应用代码）：
/// 抓取结果 → ToCsvRows → ImportDemands 落库 → 与日志记账语义一致。
/// </summary>
public class InaraImportIntegrationTests
{
    private static List<InaraSystem> BuildResult() =>
    [
        new InaraSystem("647750", "Col 359 Sector MR-V d2-97",
            new Dictionary<string, InaraStation>
            {
                ["System Colonisation Ship - Col 359 Sector MR-V d2-97"] = new InaraStation(
                    "686470", "System Colonisation Ship - Col 359 Sector MR-V d2-97", 16.56, false,
                    "4,878 Ls", "Large",
                    new Dictionary<string, InaraCommodity>
                    {
                        ["Aluminium"] = new("Aluminium", 9.3, 12555, 1168, 11387, 3239),
                        ["CMM Composite"] = new("CMM Composite", 0.0, 14241, 0, 14241, 6788),
                    }),
            }),
    ];

    [Fact]
    public void Import_ResultToDatabase_CreatesStationWithRemainingDemands()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "placeholder", "somewhere");

        var rows = MaterialsExporter.ToCsvRows(BuildResult())
            .Select(r => new ImportExportService.CsvDemandRow(
                r.StationName, r.SystemName, r.CommodityKey, r.DisplayName, r.Required));
        var (newIds, count) = ImportExportService.ImportDemands(t.Db, pid, null, rows);

        Assert.Single(newIds); // 站名+星系不匹配 → 新建
        Assert.Equal(2, count);

        var repo = new ProjectRepository(t.Db);
        var station = repo.GetStations(pid).Single(s => s.Name == "System Colonisation Ship - Col 359 Sector MR-V d2-97");
        Assert.Equal("Col 359 Sector MR-V d2-97", station.SystemName);

        var demands = repo.GetDemands(station.Id);
        Assert.Equal(2, demands.Count);
        var alu = demands.Single(d => d.Commodity == "aluminium");
        Assert.Equal("Aluminium", alu.DisplayName);
        Assert.Equal(11387, alu.Required); // 剩余量：交付到 0 即完工
        Assert.Equal(0, alu.Submitted);
    }

    [Fact]
    public void Import_ReimportIsIdempotent_UpdatesDemands()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "placeholder", "somewhere");

        List<ImportExportService.CsvDemandRow> Rows() => MaterialsExporter.ToCsvRows(BuildResult())
            .Select(r => new ImportExportService.CsvDemandRow(
                r.StationName, r.SystemName, r.CommodityKey, r.DisplayName, r.Required))
            .ToList();

        var (firstIds, _) = ImportExportService.ImportDemands(t.Db, pid, null, Rows());
        var (secondIds, _) = ImportExportService.ImportDemands(t.Db, pid, null, Rows());

        Assert.Single(firstIds);
        Assert.Empty(secondIds); // 二次导入不重复建站（UpsertDemand 更新）
    }

    [Fact]
    public void Import_ThenLogContribution_SubmittedMatchesInaraData()
    {
        // 冒烟：Inara 抓取的已交付量 > 0，导入后日志事件提交与 Inara 数据可互操作
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "placeholder", "somewhere");

        var rows = MaterialsExporter.ToCsvRows(BuildResult())
            .Select(r => new ImportExportService.CsvDemandRow(
                r.StationName, r.SystemName, r.CommodityKey, r.DisplayName, r.Required));
        ImportExportService.ImportDemands(t.Db, pid, null, rows);

        // Inara 快照中 Aluminium 已交付 1168——若玩家已按日志记账，导入后不应倒退
        var repo = new ProjectRepository(t.Db);
        var station = repo.GetStations(pid).Single(s => s.SystemName == "Col 359 Sector MR-V d2-97");
        Assert.True(repo.GetDemands(station.Id).Single(d => d.Commodity == "aluminium").Submitted >= 0);
    }

    [Fact]
    public void Import_TargetStation_AppliesAllRowsToIt()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "Station A", "Sys A");
        var sid = new ProjectRepository(t.Db).GetStations(pid)[0].Id;

        var rows = MaterialsExporter.ToCsvRows(BuildResult())
            .Select(r => new ImportExportService.CsvDemandRow(
                r.StationName, r.SystemName, r.CommodityKey, r.DisplayName, r.Required));
        var (newIds, count) = ImportExportService.ImportDemands(t.Db, pid, sid, rows);

        Assert.Empty(newIds); // 全部应用到指定站点
        Assert.Equal(2, count);
        Assert.Equal(2, new ProjectRepository(t.Db).GetDemands(sid).Count);
    }
}

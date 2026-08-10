using System.IO;
using System.Text;
using ColonizationTracker.Data;
using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

public class ImportExportTests
{
    private static string TempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ct_csv_{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, content);
        return path;
    }

    // ---------- CSV 解析 ----------

    [Fact]
    public void ParseCsv_TabDelimited_WithHeader_AndThousands()
    {
        // 模拟用户提供的《模拟材料清单.txt》格式：Tab 分隔 + 千分位逗号
        var path = TempFile("商品\t需要\nSteel\t19,436\nCMM Composite\t14,241\nLiquid oxygen\t4,976\n");

        var rows = ImportExportService.ParseDemandCsv(path);

        Assert.Equal(3, rows.Count);
        Assert.Equal("steel", rows[0].Commodity);
        Assert.Equal("Steel", rows[0].DisplayName);
        Assert.Equal(19436, rows[0].Required);
        Assert.Equal("cmmcomposite", rows[1].Commodity); // 含空格商品归一化
        Assert.Equal("liquidoxygen", rows[2].Commodity);
        Assert.Null(rows[0].StationName); // 无站名列
    }

    [Fact]
    public void ParseCsvText_PastedText_SameAsFile()
    {
        // 粘贴导入：与文件导入同一套解析（Tab 分隔 + 中文表头）
        const string text = "站点\t星系\t商品\t需要\n" +
                            "Conti Depot\tCol 359 Sector MR-V d2-97\tSteel\t19,436\n" +
                            "Conti Depot\tCol 359 Sector MR-V d2-97\tCMM Composite\t14,241\n";

        var rows = ImportExportService.ParseDemandCsvText(text);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Conti Depot", rows[0].StationName);
        Assert.Equal("Col 359 Sector MR-V d2-97", rows[0].SystemName);
        Assert.Equal("steel", rows[0].Commodity);
        Assert.Equal(19436, rows[0].Required);
        Assert.Equal("cmmcomposite", rows[1].Commodity);
    }

    [Fact]
    public void ParseCsvText_EmptyText_ReturnsEmpty()
    {
        Assert.Empty(ImportExportService.ParseDemandCsvText("   \n\n"));
    }

    [Fact]
    public void ParseCsv_CommaDelimited_WithStationColumns()
    {
        var path = TempFile(
            "StationName,SystemName,Commodity,Required\n" +
            "Kereb Prospect,Kereb,Steel,500\n" +
            "Kereb Prospect,Kereb,Titanium,200\n" +
            "Oberon Port,Kereb,Water,100\n");

        var rows = ImportExportService.ParseDemandCsv(path);

        Assert.Equal(3, rows.Count);
        Assert.Equal("Kereb Prospect", rows[0].StationName);
        Assert.Equal("Kereb", rows[0].SystemName);
        Assert.Equal(500, rows[0].Required);
    }

    [Fact]
    public void ParseCsv_NoHeader_ThreeColumns_StationCommodityRequired()
    {
        var path = TempFile("Kereb Prospect,Steel,500\nKereb Prospect,Titanium,200\n");

        var rows = ImportExportService.ParseDemandCsv(path);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Kereb Prospect", rows[0].StationName);
        Assert.Equal("steel", rows[0].Commodity);
    }

    [Fact]
    public void ParseCsv_GB18030_Fallback()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ct_csv_{Guid.NewGuid():N}.csv");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 中文表头 + 中文站名，GB18030 编码（无 BOM）
        File.WriteAllBytes(path, Encoding.GetEncoding("GB18030").GetBytes(
            "站点\t星系\t商品\t需要\n殖民前哨\tKereb\tSteel\t500\n"));

        var rows = ImportExportService.ParseDemandCsv(path);

        var row = Assert.Single(rows);
        Assert.Equal("殖民前哨", row.StationName);
        Assert.Equal("steel", row.Commodity);
        Assert.Equal(500, row.Required);
    }

    [Fact]
    public void ParseCsv_InvalidQuantity_Skipped()
    {
        var path = TempFile("Steel,500\nTitanium,abc\n");
        var rows = ImportExportService.ParseDemandCsv(path);
        var row = Assert.Single(rows);
        Assert.Equal("steel", row.Commodity);
    }

    // ---------- 导入落库 ----------

    [Fact]
    public void ImportDemands_TargetStation_AppliesAllToIt()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 1));
        var sid = new ProjectRepository(t.Db).GetStations(pid)[0].Id;

        var (newIds, demands) = ImportExportService.ImportDemands(t.Db, pid, sid,
            [new ImportExportService.CsvDemandRow(null, null, "steel", "Steel", 100),
             new ImportExportService.CsvDemandRow(null, null, "titanium", "Titanium", 50)]);

        Assert.Empty(newIds); // 不新建站点
        Assert.Equal(2, demands);
        Assert.Equal(100, new ProjectRepository(t.Db).GetDemands(sid).First(d => d.Commodity == "steel").Required);
    }

    [Fact]
    public void ImportDemands_StationColumns_MatchesExistingAndCreatesNew()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 10));
        var sid = new ProjectRepository(t.Db).GetStations(pid)[0].Id;

        var (newIds, _) = ImportExportService.ImportDemands(t.Db, pid, null,
            [new ImportExportService.CsvDemandRow("Kereb Prospect", "Kereb", "steel", "Steel", 500), // 匹配已有
             new ImportExportService.CsvDemandRow("Oberon Port", "Kereb", "water", "Water", 100)]);   // 新建

        Assert.Single(newIds);
        Assert.Equal(500, new ProjectRepository(t.Db).GetDemands(sid).First(d => d.Commodity == "steel").Required);
    }

    [Fact]
    public void Reimport_PreservesSubmitted()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var sid = repo.GetStations(pid)[0].Id;
        repo.SetDemandSubmitted(repo.GetDemands(sid)[0].Id, 120); // 已有进度

        ImportExportService.ImportDemands(t.Db, pid, null,
            [new ImportExportService.CsvDemandRow("Kereb Prospect", "Kereb", "steel", "Steel", 500)]);

        var d = repo.GetDemands(sid).Single();
        Assert.Equal(120, d.Submitted); // 进度保留
        Assert.Equal(500, d.Required);
    }

    // ---------- JSON 往返 ----------

    [Fact]
    public void Json_RoundTrip_PreservesEverything()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "站A", "Sys1", ("steel", "Steel", 500));
        var sid = new ProjectRepository(t.Db).GetStations(pid)[0].Id;
        var repo = new ProjectRepository(t.Db);
        repo.SetDemandSubmitted(repo.GetDemands(sid)[0].Id, 120);
        t.CreateStation(pid, "站B", "Sys2", ("titanium", "Titanium", 200));
        var p2 = t.CreateProjectWithStation("P2", "站X", "SysX", ("water", "Water", 100));
        repo.UpdateProject(new Models.Project { Id = p2, Name = "P2", Deadline = "2026-09-01" });

        var json = ImportExportService.ExportJson(t.Db);

        // 导入到全新库
        using var t2 = TestDb.Create();
        var (projects, stations, demands) = ImportExportService.ImportJson(t2.Db, json);

        Assert.Equal(2, projects);
        Assert.Equal(3, stations);
        Assert.Equal(3, demands);

        var repo2 = new ProjectRepository(t2.Db);
        var allProjects = repo2.GetProjects();
        var p1 = allProjects.First(x => x.Name == "P1");
        var stationA = repo2.GetStations(p1.Id).First(x => x.Name == "站A");
        var demand = repo2.GetDemands(stationA.Id).Single();
        Assert.Equal(500, demand.Required);
        Assert.Equal(120, demand.Submitted); // 进度保留
        Assert.Equal("2026-09-01", repo2.GetProjects().First(x => x.Name == "P2").Deadline);
    }

    [Fact]
    public void Json_RoundTrip_PreservesAliasAndDescription()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P1", "QZT-05Q", "Sys1");
        var repo = new ProjectRepository(t.Db);
        var sid = repo.GetStations(pid)[0].Id;
        var station = repo.GetStations(pid)[0];
        station.Alias = "主站";
        station.Description = "5 A";
        repo.UpdateStation(station);
        _ = sid;

        var json = ImportExportService.ExportJson(t.Db);

        using var t2 = TestDb.Create();
        ImportExportService.ImportJson(t2.Db, json);
        var imported = new ProjectRepository(t2.Db).GetStations(
            new ProjectRepository(t2.Db).GetProjects()[0].Id)[0];

        Assert.Equal("主站", imported.Alias);
        Assert.Equal("5 A", imported.Description);
    }

    [Fact]
    public void Json_Import_OverwritesRequired_KeepsMaxSubmitted()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("P", "站A", "Sys", ("steel", "Steel", 500));
        var repo = new ProjectRepository(t.Db);
        var sid = repo.GetStations(pid)[0].Id;
        repo.SetDemandSubmitted(repo.GetDemands(sid)[0].Id, 150);

        // 导出后本地进度更高 → 重导入不能倒退回 120
        var json = ImportExportService.ExportJson(t.Db);
        repo.SetDemandSubmitted(repo.GetDemands(sid)[0].Id, 150); // 保持
        ImportExportService.ImportJson(t.Db, json);

        Assert.Equal(150, repo.GetDemands(sid).Single().Submitted);
    }

    [Fact]
    public void ImportJson_InvalidVersion_Throws()
    {
        using var t = TestDb.Create();
        Assert.Throws<FormatException>(() =>
            ImportExportService.ImportJson(t.Db, """{"version":99,"projects":[]}"""));
    }
}

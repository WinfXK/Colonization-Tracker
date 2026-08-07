using System.Text.Json;
using ColonizationTracker.Journal;
using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Tests;

/// <summary>导出：JSON 模板逐字段、CSV 语义、NormalizeKey 与主应用一致性。</summary>
public class MaterialsExporterTests
{
    private static InaraSystem BuildSampleSystem() => new(
        "647750", "Col 359 Sector MR-V d2-97",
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
            ["Finished Station"] = new InaraStation(
                "686471", "Finished Station", 100, true, null, "Large",
                new Dictionary<string, InaraCommodity>()),
        });

    // ---------- JSON 模板（设计文档 4.2） ----------

    [Fact]
    public void ExportJson_MatchesDesignTemplate()
    {
        var json = MaterialsExporter.ExportJson([BuildSampleSystem()]);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // 外层：星系名 → 站点字典
        var sys = root.GetProperty("Col 359 Sector MR-V d2-97");
        var station = sys.GetProperty("System Colonisation Ship - Col 359 Sector MR-V d2-97");

        Assert.Equal("686470", station.GetProperty("stationId").GetString());
        Assert.Equal(16.56, station.GetProperty("overallProgressPercent").GetDouble(), 2);
        Assert.Equal("4,878 Ls", station.GetProperty("distance").GetString());
        Assert.Equal("Large", station.GetProperty("padSize").GetString());
        Assert.False(station.GetProperty("isCompleted").GetBoolean());

        var alu = station.GetProperty("commodities").GetProperty("Aluminium");
        Assert.Equal(9.3, alu.GetProperty("progressPercent").GetDouble(), 2);
        Assert.Equal(12555, alu.GetProperty("required").GetInt64());
        Assert.Equal(1168, alu.GetProperty("delivered").GetInt64());
        Assert.Equal(11387, alu.GetProperty("remaining").GetInt64());
        Assert.Equal(3239, alu.GetProperty("priceCr").GetInt64());

        // 已完工站点：isCompleted=true + 空 commodities
        var done = sys.GetProperty("Finished Station");
        Assert.True(done.GetProperty("isCompleted").GetBoolean());
        Assert.False(done.GetProperty("commodities").TryGetProperty("Aluminium", out _));
        Assert.Equal(JsonValueKind.Object, done.GetProperty("commodities").ValueKind);
        Assert.Empty(done.GetProperty("commodities").EnumerateObject());
    }

    [Fact]
    public void ExportJson_CommodityKey_IsDisplayNameNotNormalized()
    {
        var json = MaterialsExporter.ExportJson([BuildSampleSystem()]);
        using var doc = JsonDocument.Parse(json);
        var commodities = doc.RootElement.GetProperty("Col 359 Sector MR-V d2-97")
            .GetProperty("System Colonisation Ship - Col 359 Sector MR-V d2-97")
            .GetProperty("commodities");
        Assert.True(commodities.TryGetProperty("CMM Composite", out _));
        Assert.False(commodities.TryGetProperty("cmmcomposite", out _));
    }

    // ---------- CSV 需求行 ----------

    [Fact]
    public void ToCsvRows_DefaultUsesRemaining_SkipsCompletedAndZero()
    {
        var rows = MaterialsExporter.ToCsvRows([BuildSampleSystem()]);

        Assert.Equal(2, rows.Count); // 完成站跳过；剩余>0 的两条物资
        var alu = rows.Single(r => r.DisplayName == "Aluminium");
        Assert.Equal(11387, alu.Required); // 剩余而非总量
        Assert.Equal("aluminium", alu.CommodityKey);
        Assert.Equal("cmmcomposite", rows.Single(r => r.DisplayName == "CMM Composite").CommodityKey);
        Assert.Equal("System Colonisation Ship - Col 359 Sector MR-V d2-97", alu.StationName);
        Assert.Equal("Col 359 Sector MR-V d2-97", alu.SystemName);
    }

    [Fact]
    public void ToCsvRows_TotalRequiredMode_UsesTotal()
    {
        var rows = MaterialsExporter.ToCsvRows([BuildSampleSystem()], DemandQuantitySource.TotalRequired);
        Assert.Equal(12555, rows.Single(r => r.DisplayName == "Aluminium").Required);
    }

    [Fact]
    public void ToCsvRows_ZeroRemainingCommodity_Skipped()
    {
        var sys = new InaraSystem("1", "Sys", new Dictionary<string, InaraStation>
        {
            ["St"] = new InaraStation("2", "St", null, false, null, null,
                new Dictionary<string, InaraCommodity>
                {
                    ["Aluminium"] = new("Aluminium", 100, 100, 100, 0, 1),
                }),
        });
        Assert.Empty(MaterialsExporter.ToCsvRows([sys]));
    }

    // ---------- 与主应用归一化一致性 ----------

    [Fact]
    public void NormalizeKey_MatchesJournalParser_ForAllSimulatorCommodities()
    {
        // Simulator 内置 19 种建站材料清单（Program.cs 同源数据）
        string[] commodities =
        [
            "Steel", "Titanium", "Aluminium", "CMM Composite", "Ceramic Composites",
            "Insulating Membrane", "Polymers", "Semiconductors", "Superconductors",
            "Building Fabricators", "Computer Components", "Medical Diagnostic Equipment",
            "Micro Controllers", "Power Generators", "Structural Regulators",
            "Water Purifiers", "Advanced Medicines", "Emergency Power Cells",
            "H.E. Suit Repairs",
        ];
        foreach (var c in commodities)
        {
            Assert.Equal(JournalParser.NormalizeKey(c), MaterialsExporter.NormalizeKey(c));
        }
        Assert.Equal("cmmcomposite", MaterialsExporter.NormalizeKey("CMM Composite"));
        Assert.Equal("steel", MaterialsExporter.NormalizeKey("  Steel  "));
    }

    [Fact]
    public void InaraCsvRow_IntegratesWithImportDemands_Semantics()
    {
        // 与 ImportDemands 对接的语义验证见 InaraImportIntegrationTests（真实数据库闭环）
        var rows = MaterialsExporter.ToCsvRows([BuildSampleSystem()]);
        Assert.All(rows, r =>
        {
            Assert.False(string.IsNullOrEmpty(r.StationName));
            Assert.False(string.IsNullOrEmpty(r.SystemName));
            Assert.False(string.IsNullOrEmpty(r.CommodityKey));
            Assert.True(r.Required > 0);
        });
    }
}

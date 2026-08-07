using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Tests;

/// <summary>殖民站甄别判定（2026-08 真实抓取校准：普通站 depot 为杂项建设材料）。</summary>
public class ColonisationMaterialsTests
{
    private static Dictionary<string, InaraCommodity> C(params string[] names) =>
        names.ToDictionary(n => n, n => new InaraCommodity(n, 0, 0, 0, 0, 0));

    [Fact]
    public void NineteenStandardMaterials_AllRecognized()
    {
        // 与殖民船真实 depot 数据一致（Aluminium/Steel/CMM Composite…19 种）
        Assert.Equal(19, ColonisationMaterials.Names.Count);
        Assert.True(ColonisationMaterials.IsColonisationMaterial("steel"));
        Assert.True(ColonisationMaterials.IsColonisationMaterial("cmmcomposite"));
        Assert.True(ColonisationMaterials.IsColonisationMaterial("liquidoxygen")); // 去空格小写
    }

    [Fact]
    public void StationNameMarker_ColonisationShip_AlwaysTrue()
    {
        // 殖民船/施工站名称特征优先（数据未导入也不误杀）
        Assert.True(ColonisationMaterials.IsColonisationStation("System Colonisation Ship", C("Aluminium")));
        Assert.True(ColonisationMaterials.IsColonisationStation("Dietrich Horticultural Biome (Planetary Construction Site)", C()));
        Assert.True(ColonisationMaterials.IsColonisationStation("Orbital Construction Site", C()));
    }

    [Fact]
    public void OrdinaryStation_MixedMaterials_Skipped()
    {
        // 2026-08 实测 Anotidaishe Bastion：22 种杂项材料（Basic Medicines/Battle Weapons…），
        // 仅 1 种（Aluminium）落在殖民集内 → 非殖民站
        var c = C("Aluminium", "Basic Medicines", "Battle Weapons", "Building Fabricators");
        Assert.False(ColonisationMaterials.IsColonisationStation("Anotidaishe Bastion", c));
    }

    [Fact]
    public void OrdinaryStation_NoData_Skipped()
    {
        Assert.False(ColonisationMaterials.IsColonisationStation("Miller Landing", C()));
    }

    [Fact]
    public void ColonisationShip_Materials_SameStandardSet()
    {
        // 殖民船真实 19 种材料全匹配
        Assert.True(ColonisationMaterials.IsColonisationStation("System Colonisation Ship", C(
            "Aluminium", "Ceramic Composites", "CMM Composite", "Computer Components", "Copper",
            "Food Cartridges", "Fruit and Vegetables", "Insulating Membrane", "Liquid oxygen",
            "Medical Diagnostic Equipment", "Non-Lethal Weapons", "Polymers", "Power Generators",
            "Semiconductors", "Steel", "Superconductors", "Titanium", "Water", "Water Purifiers")));
    }
}

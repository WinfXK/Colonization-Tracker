using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

/// <summary>Inara 商品目录：嵌入资源加载与归一化 key 匹配。</summary>
public class CommodityCatalogTests
{
    [Fact]
    public void Catalog_LoadsEmbeddedJson()
    {
        Assert.True(CommodityCatalog.Count >= 100, $"商品目录过少: {CommodityCatalog.Count}");
    }

    [Theory]
    [InlineData("steel", "10487")]
    [InlineData("cmmcomposite", "140")]
    [InlineData("liquidoxygen", "137")]
    [InlineData("aluminium", "37")]
    public void Catalog_MatchesNormalizedKey(string key, string expectedId)
    {
        Assert.True(CommodityCatalog.TryGet(key, out var entry), $"未收录: {key}");
        Assert.Equal(expectedId, entry.Id);
        Assert.StartsWith("/elite/commodity/", entry.Url);
    }

    [Fact]
    public void Catalog_IgnoresCaseAndWhitespace()
    {
        // 程序内 DisplayName 大小写/空格不定，归一化 key 必须能匹配
        Assert.True(CommodityCatalog.TryGet("liquidoxygen", out _));
        Assert.True(CommodityCatalog.TryGet("CMM Composite", out var c)); // 未归一化也能查（内部再归一化）
        Assert.Equal("140", c.Id);
    }

    [Fact]
    public void Catalog_UnknownKey_ReturnsFalse()
    {
        Assert.False(CommodityCatalog.TryGet("notacommodity", out _));
    }

    [Fact]
    public void Catalog_MatchesNonLethalWeapons_WithOrWithoutHyphen()
    {
        // ED 日志内部名（无连字符）与显示名（带连字符）必须命中同一商品条目
        Assert.True(CommodityCatalog.TryGet("nonlethalweapons", out var a));
        Assert.True(CommodityCatalog.TryGet("Non-Lethal Weapons", out var b));
        Assert.Equal(a.Id, b.Id);
        Assert.Equal("Non-Lethal Weapons", a.Name);
    }
}

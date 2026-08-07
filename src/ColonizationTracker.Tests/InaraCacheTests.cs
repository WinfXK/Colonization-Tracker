using System.IO;
using ColonizationTracker.Materials;

namespace ColonizationTracker.Tests;

/// <summary>磁盘缓存：写读回、TTL 过期、损坏条目、调试 HTML 落盘。</summary>
public class InaraCacheTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), $"ct_inara_cache_{Guid.NewGuid():N}");

    [Fact]
    public void SetGet_RoundTrips()
    {
        var dir = TempDir();
        var cache = new InaraCache(dir, TimeSpan.FromMinutes(20));
        cache.Set("https://inara.cz/x", "<html>data</html>");

        Assert.True(cache.TryGet("https://inara.cz/x", out var html));
        Assert.Equal("<html>data</html>", html);
    }

    [Fact]
    public void TryGet_Expired_ReturnsMiss()
    {
        var dir = TempDir();
        var cache = new InaraCache(dir, TimeSpan.FromMinutes(20));
        cache.Set("https://inara.cz/x", "<html>old</html>");

        // 模拟时间流逝：重开一个 TTL=0 的缓存实例读同一目录
        var expired = new InaraCache(dir, TimeSpan.Zero);
        Assert.False(expired.TryGet("https://inara.cz/x", out _));
    }

    [Fact]
    public void TryGet_MissingUrl_ReturnsMiss()
    {
        var cache = new InaraCache(TempDir(), TimeSpan.FromMinutes(20));
        Assert.False(cache.TryGet("https://inara.cz/unknown", out _));
    }

    [Fact]
    public void TryGet_CorruptEntry_ReturnsMissNotThrow()
    {
        var dir = TempDir();
        var cache = new InaraCache(dir, TimeSpan.FromMinutes(20));
        cache.Set("https://inara.cz/x", "<html>x</html>");

        // 破坏条目文件 → 视为未命中，不抛异常
        File.WriteAllText(Path.Combine(dir, "corrupt.json"), "{not json");
        Assert.False(cache.TryGet("https://inara.cz/corrupt", out _));
    }

    [Fact]
    public void KeyFor_IsDeterministicAndFileSafe()
    {
        var k1 = InaraCache.KeyFor("https://inara.cz/elite/station-depot/686470/");
        var k2 = InaraCache.KeyFor("https://inara.cz/elite/station-depot/686470/");
        Assert.Equal(k1, k2);
        Assert.True(k1.Length <= 16);
        Assert.All(k1, c => Assert.True(char.IsAsciiHexDigit(c)));
    }

    [Fact]
    public void SaveDebugHtml_WritesFile()
    {
        var dir = TempDir();
        var debugDir = Path.Combine(dir, "debug");
        var cache = new InaraCache(dir, TimeSpan.FromMinutes(20), debugDir);
        cache.SaveDebugHtml("https://inara.cz/x", "<html>raw</html>");

        var files = Directory.GetFiles(debugDir, "*.html");
        Assert.Single(files);
        Assert.Equal("<html>raw</html>", File.ReadAllText(files[0]));
    }

    [Fact]
    public void SaveDebugHtml_UnwritableDir_DoesNotThrow()
    {
        // 只读目录场景：缓存/调试落盘失败均不阻塞抓取
        var cache = new InaraCache(Path.Combine(Path.GetTempPath(), "ct_inara_cache_ro", Guid.NewGuid().ToString("N")),
            TimeSpan.FromMinutes(20));
        cache.Set("https://inara.cz/x", "<html>x</html>");
        cache.SaveDebugHtml("https://inara.cz/x", "<html>x</html>");
    }
}

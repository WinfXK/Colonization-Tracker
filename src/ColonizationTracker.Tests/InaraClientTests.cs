using System.IO;
using System.Net;
using ColonizationTracker.Materials;

namespace ColonizationTracker.Tests;

/// <summary>客户端行为：缓存命中、TTL 过期、重试退避、限速间隔、UA 头。</summary>
public class InaraClientTests
{
    private static InaraOptions TestOptions(string? cacheDir = null) => new()
    {
        EnableRateLimitDelay = false, // 测试默认关闭随机延时（限速专项测试单独开启）
        MaxRetries = 3,
        CacheTtlMinutes = 20,
        CacheDirectory = cacheDir ?? Path.Combine(Path.GetTempPath(), $"ct_inara_{Guid.NewGuid():N}"),
    };

    [Fact]
    public async Task FetchHtml_CacheHit_SendsOnlyOneRequest()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/elite/station-depot/1/", "<html>ok</html>");
        using var client = new InaraClient(TestOptions(), fake);

        var first = await client.FetchHtmlAsync("https://inara.cz/elite/station-depot/1/");
        var second = await client.FetchHtmlAsync("https://inara.cz/elite/station-depot/1/");

        Assert.Equal("<html>ok</html>", first);
        Assert.Equal("<html>ok</html>", second);
        Assert.Equal(1, client.RequestCount);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task FetchHtml_TtlExpired_Refetches()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/elite/station-depot/1/", "<html>v1</html>");
        fake.AddRoute("https://inara.cz/elite/station-depot/1/", "<html>v2</html>");
        var options = TestOptions();
        options.CacheTtlMinutes = 0; // 立即过期
        using var client = new InaraClient(options, fake);

        await client.FetchHtmlAsync("https://inara.cz/elite/station-depot/1/");
        var second = await client.FetchHtmlAsync("https://inara.cz/elite/station-depot/1/");

        Assert.Equal("<html>v2</html>", second);
        Assert.Equal(2, client.RequestCount);
    }

    [Fact]
    public async Task FetchHtml_RetryAfter503_SucceedsOnSecondAttempt()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRouteSequence("https://inara.cz/x", "<html>recovered</html>", HttpStatusCode.ServiceUnavailable);
        using var client = new InaraClient(TestOptions(), fake);

        var html = await client.FetchHtmlAsync("https://inara.cz/x");
        Assert.Equal("<html>recovered</html>", html);
        Assert.Equal(2, fake.Requests.Count); // 503 → 重试 → 200
    }

    [Fact]
    public async Task FetchHtml_Consistent503_ThrowsFetchException()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRouteSequence("https://inara.cz/x", new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable });
        using var client = new InaraClient(TestOptions(), fake);

        await Assert.ThrowsAsync<InaraFetchException>(
            () => client.FetchHtmlAsync("https://inara.cz/x"));
        Assert.Equal(4, fake.Requests.Count); // 1 次初始 + 3 次重试（MaxRetries=3）
    }

    [Fact]
    public async Task FetchHtml_NotFound404_ThrowsImmediatelyNoRetry()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/x", HttpStatusCode.NotFound, "nope");
        using var client = new InaraClient(TestOptions(), fake);

        await Assert.ThrowsAsync<InaraFetchException>(
            () => client.FetchHtmlAsync("https://inara.cz/x"));
        Assert.Single(fake.Requests); // 4xx 不重试
    }

    [Fact]
    public async Task FetchHtml_RateLimitEnabled_EnforcesMinDelay()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/a", "<html>a</html>");
        fake.AddRoute("https://inara.cz/b", "<html>b</html>");
        var options = TestOptions();
        options.EnableRateLimitDelay = true;
        options.MinDelayMs = 40;
        options.MaxDelayMs = 40;
        using var client = new InaraClient(options, fake);

        await client.FetchHtmlAsync("https://inara.cz/a");
        await client.FetchHtmlAsync("https://inara.cz/b");

        Assert.Equal(2, fake.Requests.Count);
        var gap = fake.Requests[1].TimestampUtc - fake.Requests[0].TimestampUtc;
        Assert.True(gap >= TimeSpan.FromMilliseconds(40), $"实际间隔 {gap.TotalMilliseconds}ms < 40ms");
    }

    [Fact]
    public async Task FetchHtml_OmitsUserAgentByDefault()
    {
        // 2026-08 实测：Inara 对浏览器 UA 返回 503 挑战，不带 UA 头反而 200——默认必须无 UA
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/x", "<html>x</html>");
        using var client = new InaraClient(TestOptions(), fake);

        await client.FetchHtmlAsync("https://inara.cz/x");
        Assert.Equal("", fake.Requests[0].UserAgent); // 未发送 User-Agent 头
    }

    [Fact]
    public async Task FetchHtml_ExplicitUserAgent_IsSent()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute("https://inara.cz/x", "<html>x</html>");
        var options = TestOptions();
        options.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126";
        using var client = new InaraClient(options, fake);

        await client.FetchHtmlAsync("https://inara.cz/x");
        Assert.Contains("Chrome", fake.Requests[0].UserAgent);
    }

    [Fact]
    public async Task FetchHtml_CachePersistsAcrossClientInstances()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"ct_inara_{Guid.NewGuid():N}");
        using var fake1 = new FakeHttpMessageHandler();
        fake1.AddRoute("https://inara.cz/x", "<html>cached</html>");
        using (var c1 = new InaraClient(TestOptions(cacheDir), fake1))
        {
            await c1.FetchHtmlAsync("https://inara.cz/x");
        }

        using var fake2 = new FakeHttpMessageHandler(); // 无路由：命中磁盘缓存则不发请求
        using var c2 = new InaraClient(TestOptions(cacheDir), fake2);
        var html = await c2.FetchHtmlAsync("https://inara.cz/x");

        Assert.Equal("<html>cached</html>", html);
        Assert.Equal(0, c2.RequestCount);
    }
}

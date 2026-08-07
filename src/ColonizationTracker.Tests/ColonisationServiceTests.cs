using System.IO;
using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Tests;

/// <summary>三链路编排：CMDR/星系/站点、单站失败降级、频繁请求守卫、取消。</summary>
public class ColonisationServiceTests
{
    // ---------- 页面 HTML 样本 ----------

    private const string CmdrSearchHtml = """
        <html><body><table>
          <tr><td><a href="/elite/cmdr/117995/">Winf</a></td></tr>
        </table></body></html>
        """;

    private const string ArchitectHtml = """
        <html><body><table>
          <tr><td><a href="/elite/starsystem/647750/">Col 359 Sector MR-V d2-97</a></td></tr>
          <tr><td><a href="/elite/starsystem/?search=Alpha%20System">Alpha System</a></td></tr>
        </table></body></html>
        """;

    private const string SystemSearchHtml = """
        <html><body><table>
          <tr><td><a href="/elite/starsystem/647751/">Alpha System</a></td></tr>
        </table></body></html>
        """;

    private const string StationsHtml = """
        <html><body><table>
          <tr><td><a href="/elite/station/686470/">System Colonisation Ship</a></td></tr>
          <tr><td><a href="/elite/station/686471/">Orbital Construction Site</a></td></tr>
        </table></body></html>
        """;

    private const string DepotHtml = """
        <html><body>
          <table>
            <tr><th>Commodity</th><th>Progress</th><th>Required</th><th>Delivered</th><th>Remaining</th><th>Price</th></tr>
            <tr><td>Aluminium</td><td>9.3%</td><td>12,555</td><td>1,168</td><td>11,387</td><td>3,239 Cr</td></tr>
          </table>
          <td>Overall construction progress: 16.56%</td>
        </body></html>
        """;

    private const string EmptyDepotHtml = "<html><body><table><tr><td>preparing</td></tr></table></body></html>";

    /// <summary>链路 A 完整路由表（名 → 搜索 → architect → 2 星系 → 各站列表 → 4 个 depot）。</summary>
    private static FakeHttpMessageHandler BuildFullChainHandler()
    {
        var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.CmdrSearch("Winf"), CmdrSearchHtml);
        fake.AddRoute(InaraUrls.CmdrArchitect("117995"), ArchitectHtml);
        fake.AddRoute(InaraUrls.SystemStations("647750"), StationsHtml);
        fake.AddRoute(InaraUrls.SystemSearch("Alpha System"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686472")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686473")), DepotHtml);
        return fake;
    }

    private static ColonisationService Service(FakeHttpMessageHandler fake) =>
        new(new InaraClient(TestOptions(), fake), TestOptions());

    private static InaraOptions TestOptions() => new()
    {
        EnableRateLimitDelay = false,
        MinChainIntervalSeconds = 0, // 守卫测试单独开启
        CacheDirectory = Path.Combine(Path.GetTempPath(), $"ct_inara_{Guid.NewGuid():N}"),
    };

    // ---------- 链路 A ----------

    [Fact]
    public async Task FetchByCmdr_Name_FullChain()
    {
        using var fake = BuildFullChainHandler();
        var service = Service(fake);

        var result = await service.FetchByCmdrAsync("Winf");

        Assert.Equal(2, result.Systems.Count);
        Assert.Equal(4, result.Report.Stations);
        Assert.Equal(4, result.Report.Commodities);
        Assert.Empty(result.Report.Warnings);

        // 第二个星系无 ID：走了搜索补齐
        Assert.Contains(fake.Requests, r => r.Url.Contains("/starsystem/?search=Alpha%20System"));
        // 所有 depot 请求均为 station → station-depot 转换后的 URL
        Assert.All(fake.Requests.Where(r => r.Url.Contains("station-depot")), r =>
            Assert.DoesNotContain("/elite/station/", r.Url));
    }

    [Fact]
    public async Task FetchByCmdr_BareId_ShortCircuitsSearch()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.CmdrArchitect("117995"), ArchitectHtml);
        fake.AddRoute(InaraUrls.SystemStations("647750"), StationsHtml);
        fake.AddRoute(InaraUrls.SystemSearch("Alpha System"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686472")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686473")), DepotHtml);
        var service = Service(fake);

        var result = await service.FetchByCmdrAsync("117995");

        Assert.Equal(2, result.Systems.Count);
        Assert.DoesNotContain(fake.Requests, r => r.Url.Contains("commander/?search"));
    }

    [Fact]
    public async Task FetchByCmdr_UnknownName_ThrowsParseException()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.CmdrSearch("Nobody"), "<html><body>no results</body></html>");
        var service = Service(fake);

        await Assert.ThrowsAsync<InaraParseException>(() => service.FetchByCmdrAsync("Nobody"));
    }

    // ---------- 链路 B ----------

    [Fact]
    public async Task FetchBySystem_FullChain()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        var service = Service(fake);

        var result = await service.FetchBySystemAsync("Beta");

        Assert.Single(result.Systems);
        Assert.Equal("Alpha System", result.Systems[0].Name);
        Assert.Equal(2, result.Report.Stations);
        Assert.Equal("686470", result.Systems[0].Stations.Values.First().StationId);
    }

    // ---------- 链路 C ----------

    [Fact]
    public async Task FetchByStation_MatchesByName()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        var service = Service(fake);

        var result = await service.FetchByStationAsync("Beta", "Orbital Construction Site");

        Assert.Single(result.Systems);
        Assert.Single(result.Systems[0].Stations);
        Assert.Equal("686471", result.Systems[0].Stations.Values.First().StationId);
        // 未匹配站不请求
        Assert.DoesNotContain(fake.Requests, r => r.Url.Contains("station/686470"));
    }

    [Fact]
    public async Task FetchByStation_NotFound_ThrowsParseException()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        var service = Service(fake);

        await Assert.ThrowsAsync<InaraParseException>(
            () => service.FetchByStationAsync("Beta", "No Such Station"));
    }

    // ---------- 降级与失败 ----------

    [Fact]
    public async Task SingleDepotParseFailure_ContinuesOtherStations()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), EmptyDepotHtml);
        var service = Service(fake);

        var result = await service.FetchBySystemAsync("Beta");

        Assert.Single(result.Systems);
        Assert.Equal(2, result.Report.Stations);   // 全部站点已尝试
        Assert.Equal(1, result.Report.Commodities); // 只有成功的站有物资（DepotHtml 样本 1 行）
        Assert.Empty(result.Report.Warnings);       // 空表是合法状态（筹备中），不算失败
    }

    [Fact]
    public async Task DepotNetworkFailure_WarnsAndSkips()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRouteSequence(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")),
            new[] { System.Net.HttpStatusCode.ServiceUnavailable, System.Net.HttpStatusCode.ServiceUnavailable, System.Net.HttpStatusCode.ServiceUnavailable, System.Net.HttpStatusCode.ServiceUnavailable });
        var service = Service(fake);

        var result = await service.FetchBySystemAsync("Beta");

        Assert.Single(result.Systems);
        Assert.Single(result.Systems[0].Stations); // 失败站被跳过
        Assert.Single(result.Report.Warnings);
        Assert.Contains("Orbital Construction Site", result.Report.Warnings[0].Station);
    }

    // ---------- 守卫与取消 ----------

    [Fact]
    public async Task RapidRepeat_ThrowsRateLimit()
    {
        using var fake = new FakeHttpMessageHandler();
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        var options = TestOptions();
        options.MinChainIntervalSeconds = 30;
        var service = new ColonisationService(new InaraClient(options, fake), options);

        await service.FetchBySystemAsync("Beta");
        await Assert.ThrowsAsync<InaraRateLimitException>(() => service.FetchBySystemAsync("Beta"));
    }

    [Fact]
    public async Task Cancellation_ThrowsOperationCanceled()
    {
        using var fake = new FakeHttpMessageHandler();
        // 每请求 25ms：链路 4 次请求 ≈100ms > 50ms 取消窗口，取消必定落在链路中途
        fake.PerRequestDelay = TimeSpan.FromMilliseconds(25);
        fake.AddRoute(InaraUrls.SystemSearch("Beta"), SystemSearchHtml);
        fake.AddRoute(InaraUrls.SystemStations("647751"), StationsHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686470")), DepotHtml);
        fake.AddRoute(InaraUrls.ToStationDepot(InaraUrls.StationUrl("686471")), DepotHtml);
        var service = Service(fake);

        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.FetchBySystemAsync("Beta", null, cts.Token));
    }

    [Fact]
    public async Task Progress_ReportsStages()
    {
        using var fake = BuildFullChainHandler();
        var service = Service(fake);
        var messages = new List<FetchProgressMessage>();
        var progress = new Progress<FetchProgressMessage>(messages.Add);

        await service.FetchByCmdrAsync("Winf", progress);

        Assert.NotEmpty(messages);
        Assert.Contains(messages, m => m.Stage == "链路 A");
        Assert.Contains(messages, m => m.Text.Contains("站点"));
    }
}

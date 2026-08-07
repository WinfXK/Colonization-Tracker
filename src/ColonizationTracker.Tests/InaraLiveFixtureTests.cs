using System.IO;
using System.Text.Json;
using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Tests;

/// <summary>
/// 2026-08-07 真实抓取回放（零网络）：fixture 为当日全链路缓存页面
/// （cmdr 主页 / architect / 3 星系列表 / 19 站 depot，来源 CMDR 117995），
/// 验证多模态 URL 识别（CMDR 主页 / 星系主页 / 站点主页）与统一入口在真实 Inara DOM 上的行为。
/// 新增 fixture：把探针缓存目录（inara_cache/*.json）整体拷入 Fixtures/inara_cache 即可回放新页面。
/// </summary>
public class InaraLiveFixtureTests
{
    private static readonly Lazy<Dictionary<string, string>> HtmlByUrl = new(LoadFixture);

    private static Dictionary<string, string> LoadFixture()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "inara_cache");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(dir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            var url = doc.RootElement.GetProperty("Url").GetString();
            var html = doc.RootElement.GetProperty("Html").GetString();
            if (url is not null && html is not null) map[url] = html;
        }
        return map;
    }

    private static FakeHttpMessageHandler Handler()
    {
        var fake = new FakeHttpMessageHandler();
        foreach (var (url, html) in HtmlByUrl.Value) fake.AddRoute(url, html);
        return fake;
    }

    private static InaraOptions TestOptions() => new()
    {
        EnableRateLimitDelay = false,
        MinChainIntervalSeconds = 0,
        CacheDirectory = Path.Combine(Path.GetTempPath(), $"ct_inara_fixture_{Guid.NewGuid():N}"),
    };

    private static ColonisationService Service(out FakeHttpMessageHandler fake)
    {
        fake = Handler();
        return new ColonisationService(new InaraClient(TestOptions(), fake), TestOptions());
    }

    // ---------- 多模态：CMDR 主页 URL ----------

    [Fact]
    public async Task FetchAsync_CmdrHomeUrl_AllSystemsAndStations()
    {
        var svc = Service(out var fake);

        var result = await svc.FetchAsync("https://inara.cz/elite/cmdr/117995/");

        // 3 星系中 Alrai 全部为普通站（0 殖民站）→ 仅剩 2 星系 / 6 殖民站
        Assert.Equal(2, result.Systems.Count);
        Assert.Equal(6, result.Report.Stations);
        Assert.Equal(38, result.Report.Commodities); // Fallows 19 + 殖民船 19 + 4 施工站 0

        var col285 = result.Systems.Single(s => s.SystemId == "414095");
        Assert.Equal("Col 285 Sector KP-C b27-1", col285.Name);
        Assert.Equal(5, col285.Stations.Count); // Fallows + 4 施工站

        var fallows = col285.Stations["fallowsreach"];
        Assert.Equal(84.47, fallows.OverallProgressPercent!.Value, 2);
        Assert.Equal(19, fallows.Commodities.Count);
        Assert.Equal("6,356 Ls", fallows.Distance);
        Assert.Equal("Large", fallows.PadSize);

        var ship = result.Systems.Single(s => s.SystemId == "647750").Stations["systemcolonisationship"];
        Assert.Equal(16.56, ship.OverallProgressPercent!.Value, 2);
        Assert.Equal(19, ship.Commodities.Count);

        // 普通站（Anotidaishe 10/19、Kirtley 15/19、Bauer 9/19）全部被过滤
        Assert.DoesNotContain(result.Systems, s => s.Stations.Keys.Any(k => k.Contains("anotidaishe")));
        Assert.DoesNotContain(result.Systems, s => s.Stations.Keys.Any(k => k.Contains("kirtley")));
        Assert.DoesNotContain(result.Systems, s => s.Stations.Keys.Any(k => k.Contains("bauer")));
        // 链路真实走全：architect + 3 星系列表 + 19 个缓存 depot + 15 个无缓存站（回退空响应）
        Assert.Equal(38, fake.Requests.Count);
        // Anotidaishe depot 被请求过（走到了过滤步骤而非被跳过）
        Assert.Contains(fake.Requests, r => r.Url == InaraUrls.StationDepot("1234107"));
    }

    // ---------- 多模态：星系主页 URL ----------

    [Fact]
    public async Task FetchAsync_SystemHomeUrl_SingleSystem()
    {
        var svc = Service(out _);

        var result = await svc.FetchAsync("https://inara.cz/elite/starsystem/414095/");

        var sys = Assert.Single(result.Systems);
        Assert.Equal("Col 285 Sector KP-C b27-1", sys.Name);
        Assert.Equal(5, sys.Stations.Count); // Fallows + 4 施工站
        Assert.True(sys.Stations.ContainsKey("fallowsreach"));
        Assert.Equal(19, sys.Stations["fallowsreach"].Commodities.Count);
    }

    [Fact]
    public async Task FetchAsync_SystemStationsUrl_SameAsSystemHome()
    {
        // starsystem-stations/{id}/ 链接（architect 页里的实际链接形态）也应识别为星系模式
        var svc = Service(out _);

        var result = await svc.FetchAsync("https://inara.cz/elite/starsystem-stations/647750/");

        var sys = Assert.Single(result.Systems);
        Assert.Equal("Col 359 Sector MR-V d2-97", sys.Name);
        var ship = Assert.Single(sys.Stations.Values);
        Assert.Equal("System Colonisation Ship", ship.Name);
        Assert.Equal(16.56, ship.OverallProgressPercent!.Value, 2);
    }

    // ---------- 多模态：站点主页 URL ----------

    [Fact]
    public async Task FetchAsync_StationHomeUrl_SingleStation()
    {
        var svc = Service(out _);

        var result = await svc.FetchAsync("https://inara.cz/elite/station/686470/");

        var sys = Assert.Single(result.Systems);
        // 星系名/ID 从 depot 页 title 与星系链接还原
        Assert.Equal("647750", sys.SystemId);
        Assert.Equal("Col 359 Sector MR-V d2-97", sys.Name);
        var ship = Assert.Single(sys.Stations.Values);
        Assert.Equal("System Colonisation Ship", ship.Name);
        Assert.Equal(19, ship.Commodities.Count);
        Assert.Equal(16.56, ship.OverallProgressPercent!.Value, 2);
    }

    [Fact]
    public async Task FetchAsync_StationDepotUrl_Works()
    {
        // depot 链接（用户可能直接粘贴）同样识别为站点模式
        var svc = Service(out _);

        var result = await svc.FetchAsync("https://inara.cz/elite/station-depot/1227081/");

        var sys = Assert.Single(result.Systems);
        var fallows = Assert.Single(sys.Stations.Values);
        Assert.Equal("Fallows Reach", fallows.Name);
        Assert.Equal(84.47, fallows.OverallProgressPercent!.Value, 2);
        Assert.Equal(19, fallows.Commodities.Count);
    }

    // ---------- 多来源批量 ----------

    [Fact]
    public async Task FetchManyAsync_CmdrPlusSystemUrl_MergesSystems()
    {
        var svc = Service(out var fake);

        var result = await svc.FetchManyAsync(
        [
            "https://inara.cz/elite/cmdr/117995/",      // 2 星系（Alrai 无殖民站）
            "https://inara.cz/elite/starsystem/414095/", // Col 285（与上文合并）
        ]);

        Assert.Equal(2, result.Systems.Count); // Col 285 + Col 359，无重复
        Assert.Equal(6, result.Report.Stations);
        Assert.Contains(result.Systems, s => s.SystemId == "414095");
        Assert.Contains(result.Systems, s => s.SystemId == "647750");
        Assert.True(fake.Requests.Count >= 24); // 每条链路都真实走过（无重复请求计数断言上限）
    }

    [Fact]
    public async Task FetchManyAsync_StationUrlMergesIntoSameSystem()
    {
        var svc = Service(out _);

        var result = await svc.FetchManyAsync(
        [
            "https://inara.cz/elite/station/686470/",   // 殖民船 @ Col 359
            "https://inara.cz/elite/station/1227081/",  // Fallows @ Col 285
        ]);

        Assert.Equal(2, result.Systems.Count); // 两个不同星系，各自单站
        Assert.Single(result.Systems.Single(s => s.SystemId == "647750").Stations);
        Assert.Single(result.Systems.Single(s => s.SystemId == "414095").Stations);
    }

    // ---------- 输入识别 ----------

    [Theory]
    [InlineData("https://example.com/foo/")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://inara.cz/elite/commander/?search=Winf")]
    public async Task FetchAsync_UnrecognizedInput_Throws(string input)
    {
        var svc = Service(out _);
        await Assert.ThrowsAsync<InaraParseException>(() => svc.FetchAsync(input));
    }
}

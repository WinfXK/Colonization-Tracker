using ColonizationTracker.Materials.Models;

namespace ColonizationTracker.Materials;

/// <summary>
/// 三条检索链路编排（设计文档 3）：
/// A: CMDR（名 / Inara ID / 主页 URL）→ architect 页 → 星系 → 完整站点列表 → 各站 depot；
/// B: 星系名 → 搜索 → 完整站点列表 → 各站 depot；
/// C: 星系名 + 站名 → 完整站点列表 → 按名匹配 → depot。
/// 设计约束：禁止直接读星系主页站点列表（折叠），必须走 starsystem-stations/{SystemID}/
/// （设计文档 5.1）；单站抓取/解析失败降级为警告继续，全部失败才中断。
/// </summary>
public sealed class ColonisationService
{
    private readonly IInaraClient _client;
    private readonly InaraOptions _options;
    private DateTime _lastChainStartUtc = DateTime.MinValue;

    public ColonisationService(IInaraClient client, InaraOptions? options = null)
    {
        _client = client;
        _options = options ?? new InaraOptions();
    }

    /// <summary>链路 A（推荐）：cmdrInput 支持 CMDR 名 / Inara ID / 主页 URL 三种形态。</summary>
    public Task<FetchResult> FetchByCmdrAsync(string cmdrInput,
        IProgress<FetchProgressMessage>? progress = null, CancellationToken ct = default)
    {
        GuardChainInterval();
        return FetchByCmdrCoreAsync(cmdrInput, progress, ct);
    }

    /// <summary>链路 B：星系名 → 星系下全部殖民站点清单。</summary>
    public Task<FetchResult> FetchBySystemAsync(string systemName,
        IProgress<FetchProgressMessage>? progress = null, CancellationToken ct = default)
    {
        GuardChainInterval();
        return FetchBySystemCoreAsync(systemName, progress, ct);
    }

    /// <summary>链路 C：星系名 + 站名精准定位单个站点。</summary>
    public Task<FetchResult> FetchByStationAsync(string systemName, string stationName,
        IProgress<FetchProgressMessage>? progress = null, CancellationToken ct = default)
    {
        GuardChainInterval();
        return FetchByStationCoreAsync(systemName, stationName, progress, ct);
    }

    /// <summary>
    /// 统一入口（多模态识别，设计文档 3）：自动判断输入形态分发——
    /// CMDR 主页/链接 → 链路 A（该人全部殖民项目清单）；
    /// 星系主页/站点列表链接 → 链路 B（单星系）；
    /// 站点主页/Depot 链接 → 链路 C（单站）。
    /// 裸 ID/名称请走 FetchByCmdrAsync 等专用方法（本入口要求 URL 形态）。
    /// </summary>
    public Task<FetchResult> FetchAsync(string input,
        IProgress<FetchProgressMessage>? progress = null, CancellationToken ct = default)
    {
        GuardChainInterval();
        return FetchOneCoreAsync(input, progress, ct);
    }

    /// <summary>
    /// 多来源批量抓取（一次间隔守卫，供主程序多行输入）：逐条识别分发，
    /// 同星系结果合并（同名站后写覆盖）。
    /// </summary>
    public async Task<FetchResult> FetchManyAsync(IEnumerable<string> inputs,
        IProgress<FetchProgressMessage>? progress = null, CancellationToken ct = default)
    {
        GuardChainInterval();
        var all = new List<InaraSystem>();
        var warnings = new List<FetchWarning>();
        foreach (var input in inputs)
        {
            var r = await FetchOneCoreAsync(input, progress, ct);
            all.AddRange(r.Systems);
            warnings.AddRange(r.Report.Warnings);
        }
        return BuildResult(MergeSystems(all), warnings);
    }

    /// <summary>输入分发（无间隔守卫——供 FetchAsync/FetchManyAsync 内部复用）。</summary>
    private Task<FetchResult> FetchOneCoreAsync(string input,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var trimmed = input.Trim();
        if (trimmed.Length == 0)
            throw new InaraParseException("输入为空——请粘贴 Inara 链接");
        if (InaraUrls.TryExtractCmdrId(trimmed) is { } cmdrId)
            return FetchByCmdrCoreAsync(cmdrId, progress, ct);
        if (InaraUrls.TryExtractSystemId(trimmed) is { } sysId)
            return FetchBySystemUrlCoreAsync(sysId, progress, ct);
        if (InaraUrls.TryExtractStationId(trimmed) is { } stId)
            return FetchByStationUrlCoreAsync(stId, progress, ct);
        throw new InaraParseException($"无法识别「{trimmed}」的链接类型——请粘贴 Inara 的 CMDR 主页 / 星系主页 / 站点主页 URL");
    }

    /// <summary>多批结果按 SystemId 合并星系（站字典按归一化站名 key 合并，同名站后写覆盖）。</summary>
    public static List<InaraSystem> MergeSystems(IReadOnlyList<InaraSystem> systems)
    {
        var byId = new Dictionary<string, InaraSystem>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in systems)
        {
            if (byId.TryGetValue(sys.SystemId, out var existing))
            {
                var stations = new Dictionary<string, InaraStation>(existing.Stations, StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in sys.Stations) stations[k] = v;
                byId[sys.SystemId] = existing with { Stations = stations };
            }
            else
            {
                byId[sys.SystemId] = sys;
            }
        }
        return byId.Values.ToList();
    }

    // ---------- 链路实现 ----------

    private async Task<FetchResult> FetchByCmdrCoreAsync(string cmdrInput,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        progress?.Report(new FetchProgressMessage("链路 A", $"解析 CMDR: {cmdrInput}"));
        var cmdrId = await ResolveCmdrIdAsync(cmdrInput, ct);

        progress?.Report(new FetchProgressMessage("链路 A", $"读取建设页 (CMDR {cmdrId})"));
        var architectHtml = await _client.FetchHtmlAsync(InaraUrls.CmdrArchitect(cmdrId), ct);
        var systems = InaraParser.ParseCmdrArchitect(architectHtml);
        if (systems.Count == 0)
            throw new InaraParseException($"CMDR {cmdrId} 的建设项目页未解析到殖民星系");

        return await CollectSystemsAsync(systems, "链路 A", progress, ct);
    }

    private async Task<FetchResult> FetchBySystemCoreAsync(string systemName,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var system = await ResolveSystemAsync(systemName, ct);
        progress?.Report(new FetchProgressMessage("链路 B", $"定位星系: {system.Name} (ID {system.SystemId})"));
        return await CollectSystemsAsync([system], "链路 B", progress, ct);
    }

    private async Task<FetchResult> FetchByStationCoreAsync(string systemName, string stationName,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var system = await ResolveSystemAsync(systemName, ct);
        progress?.Report(new FetchProgressMessage("链路 C", $"定位星系: {system.Name} (ID {system.SystemId})"));
        var stations = await CollectStationsAsync(system, progress, ct);

        var target = stations.FirstOrDefault(s =>
            string.Equals(s.Name, stationName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            throw new InaraParseException($"星系 {system.Name} 中未找到站点 \"{stationName}\"（共解析到 {stations.Count} 个站点）");

        var (station, warnings) = await FetchDepotAsync(system, target, progress, ct);
        if (station is null)
            throw new InaraParseException($"站点 \"{stationName}\" 的 Depot 页解析失败");
        var systems = new List<InaraSystem>
        {
            new(system.SystemId, system.Name,
                new Dictionary<string, InaraStation> { [KeyNormalizer.NormalizeKey(station.Name)] = station }),
        };
        return BuildResult(systems, warnings);
    }

    /// <summary>公共尾部：逐星系 → 逐站 depot，组装 FetchResult。</summary>
    private async Task<FetchResult> CollectSystemsAsync(List<SystemLink> systems,
        string stage, IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var warnings = new List<FetchWarning>();
        var resultSystems = new List<InaraSystem>();

        for (var i = 0; i < systems.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sys = systems[i];
            var sysId = sys.SystemId;
            if (string.IsNullOrEmpty(sysId))
            {
                // architect 页链接无 ID：按名字搜索补齐（设计文档 3.2 搜索路径）
                progress?.Report(new FetchProgressMessage(stage, $"搜索星系: {sys.Name}"));
                var resolved = await ResolveSystemAsync(sys.Name, ct);
                sysId = resolved.SystemId;
            }

            progress?.Report(new FetchProgressMessage(stage, $"星系 {i + 1}/{systems.Count} · {sys.Name}（读取站点列表）"));
            var stations = await CollectStationsAsync(new SystemLink(sysId, sys.Name), progress, ct);
            var (stationMap, w) = await CollectStationMapAsync(
                new SystemLink(sysId, sys.Name), stations, stage, progress, ct);
            warnings.AddRange(w);
            // 实测：architect 页的星系可能全部是普通站（无殖民站）——空站图星系不进入结果
            if (stationMap.Count > 0)
                resultSystems.Add(new InaraSystem(sysId, sys.Name, stationMap));
        }

        return BuildResult(resultSystems, warnings);
    }

    /// <summary>链路 B（星系 URL 形态）：直接按 SystemID 走完整站点列表（设计文档 5.1 强制路径），星系名从列表页 title 提取。</summary>
    private async Task<FetchResult> FetchBySystemUrlCoreAsync(string systemId,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        progress?.Report(new FetchProgressMessage("链路 B", $"读取星系站点列表 (SystemID {systemId})"));
        var html = await _client.FetchHtmlAsync(InaraUrls.SystemStations(systemId), ct);
        var stations = InaraParser.ParseSystemStations(html);
        if (stations.Count == 0)
            throw new InaraParseException($"星系站点列表页未解析到站点（SystemID {systemId}）");
        var name = InaraParser.ExtractSystemName(html) ?? systemId;
        progress?.Report(new FetchProgressMessage("链路 B", $"定位星系: {name} (ID {systemId})"));

        var (stationMap, warnings) = await CollectStationMapAsync(
            new SystemLink(systemId, name), stations, "链路 B", progress, ct);
        if (stationMap.Count == 0)
            throw new InaraParseException($"星系 {name} 未解析到殖民站（可能是普通星系或数据尚未导入）");
        return BuildResult([new InaraSystem(systemId, name, stationMap)], warnings);
    }

    /// <summary>链路 C（站点 URL 形态）：直接按 StationID 抓 Depot，星系名/站名从页面 title 与星系链接提取。</summary>
    private async Task<FetchResult> FetchByStationUrlCoreAsync(string stationId,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var depotUrl = InaraUrls.ToStationDepot(InaraUrls.StationUrl(stationId));
        progress?.Report(new FetchProgressMessage("链路 C", $"读取站点 Depot (StationID {stationId})"));
        string? html = null;
        try
        {
            html = await _client.FetchHtmlAsync(depotUrl, ct);
            var station = InaraParser.ParseStationDepot(html, stationId, InaraParser.ExtractStationName(html));
            var sysName = InaraParser.ExtractSystemName(html) ?? stationId;
            // 星系 SystemId 从 depot 页的星系链接提取（供多来源合并；异常时用空串，仅影响合并分组）
            var sysId = InaraParser.ExtractSystemId(html) ?? "";
            progress?.Report(new FetchProgressMessage("链路 C", $"站点: {station.Name} @ {sysName}"));
            var map = new Dictionary<string, InaraStation>
            {
                [KeyNormalizer.NormalizeKey(station.Name)] = station,
            };
            return BuildResult([new InaraSystem(sysId, sysName, map)], []);
        }
        catch (InaraParseException)
        {
            if (html is not null) _client.SaveDebugHtml(depotUrl, html);
            throw;
        }
    }

    /// <summary>单星系：逐站 depot → 殖民站过滤 → stationMap（公共尾部，A/B 链路与 URL 星系模式共用）。</summary>
    private async Task<(Dictionary<string, InaraStation> Map, List<FetchWarning> Warnings)> CollectStationMapAsync(
        SystemLink system, List<StationLink> stations, string stage,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var warnings = new List<FetchWarning>();
        var stationMap = new Dictionary<string, InaraStation>(StringComparer.OrdinalIgnoreCase);
        for (var j = 0; j < stations.Count; j++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new FetchProgressMessage(stage,
                $"星系 {system.Name} · 站点 {j + 1}/{stations.Count} · {stations[j].Name}"));
            var (station, w) = await FetchDepotAsync(system, stations[j], progress, ct);
            warnings.AddRange(w);
            if (station is null) continue;

            // 2026-08 实测：星系统一站点列表含大量普通站（其 depot 页是杂项建设需求），
            // 仅保留殖民站：材料匹配标准集，或（无数据时）名称特征兜底
            if (!ColonisationMaterials.IsColonisationStation(station.Name, station.Commodities))
            {
                progress?.Report(new FetchProgressMessage(stage, $"  跳过非殖民站: {station.Name}"));
                continue;
            }
            stationMap[KeyNormalizer.NormalizeKey(station.Name)] = station;
        }
        return (stationMap, warnings);
    }

    private static FetchResult BuildResult(List<InaraSystem> systems, List<FetchWarning> warnings)
    {
        var stations = systems.Sum(s => s.Stations.Count);
        var commodities = systems.Sum(s => s.Stations.Values.Sum(st => st.Commodities.Count));
        return new FetchResult(systems, new FetchReport(systems.Count, stations, commodities, warnings));
    }

    // ---------- 子步骤 ----------

    /// <summary>CMDR 输入归一化：URL/裸 ID 直接提取（绕过搜索），否则走搜索页。</summary>
    private async Task<string> ResolveCmdrIdAsync(string input, CancellationToken ct)
    {
        var trimmed = input.Trim();
        if (trimmed.All(char.IsAsciiDigit))
            return trimmed;
        if (InaraUrls.TryExtractCmdrId(trimmed) is { } id)
            return id;

        var html = await _client.FetchHtmlAsync(InaraUrls.CmdrSearch(trimmed), ct);
        var hits = InaraParser.ParseCmdrSearch(html);
        if (hits.Count == 0)
            throw new InaraParseException($"CMDR \"{trimmed}\" 搜索无结果");
        return hits[0].InaraId;
    }

    /// <summary>星系名 → SystemLink（搜索页取第一条结果）。</summary>
    private async Task<SystemLink> ResolveSystemAsync(string name, CancellationToken ct)
    {
        var html = await _client.FetchHtmlAsync(InaraUrls.SystemSearch(name.Trim()), ct);
        var hits = InaraParser.ParseSystemSearch(html);
        var hit = hits.FirstOrDefault(h => !string.IsNullOrEmpty(h.SystemId));
        if (hit is null)
            throw new InaraParseException($"星系 \"{name}\" 搜索无结果");
        return hit;
    }

    /// <summary>完整站点列表：必须走 starsystem-stations/{SystemID}/（折叠站点的强制路径）。</summary>
    private async Task<List<StationLink>> CollectStationsAsync(SystemLink system,
        IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        var html = await _client.FetchHtmlAsync(InaraUrls.SystemStations(system.SystemId), ct);
        var stations = InaraParser.ParseSystemStations(html);
        if (stations.Count == 0)
            throw new InaraParseException($"星系 {system.Name} 的站点列表页未解析到站点（SystemID {system.SystemId}）");
        return stations;
    }

    /// <summary>
    /// 抓取单站 depot：站名匹配解析；失败降级为警告并保存调试 HTML（单站失败不中断整链）。
    /// 返回 (null, warnings) 表示该站被跳过。
    /// </summary>
    private async Task<(InaraStation? Station, List<FetchWarning> Warnings)> FetchDepotAsync(
        SystemLink system, StationLink station, IProgress<FetchProgressMessage>? progress, CancellationToken ct)
    {
        // 与站点列表页的链接形态一致：station URL → depot URL 转换（设计文档 3.1-4）
        var depotUrl = InaraUrls.ToStationDepot(InaraUrls.StationUrl(station.StationId));
        string? html = null;
        try
        {
            html = await _client.FetchHtmlAsync(depotUrl, ct);
            var parsed = InaraParser.ParseStationDepot(html, station.StationId, station.Name);
            return (parsed, []);
        }
        catch (InaraParseException ex)
        {
            // 结构不符：保存原始 HTML 供用户反馈校准选择器（设计文档 6.1 既定流程）
            if (html is not null) _client.SaveDebugHtml(depotUrl, html);
            return (null, [new FetchWarning(system.Name, station.Name, ex.Message)]);
        }
        catch (InaraFetchException ex)
        {
            return (null, [new FetchWarning(system.Name, station.Name, ex.Message)]);
        }
    }

    /// <summary>用户频繁请求主动拒绝（设计文档 7）：同任务最小间隔内再次发起直接抛。</summary>
    private void GuardChainInterval()
    {
        var elapsed = DateTime.UtcNow - _lastChainStartUtc;
        if (_lastChainStartUtc != DateTime.MinValue &&
            elapsed < TimeSpan.FromSeconds(_options.MinChainIntervalSeconds))
        {
            var wait = (int)(TimeSpan.FromSeconds(_options.MinChainIntervalSeconds) - elapsed).TotalSeconds + 1;
            throw new InaraRateLimitException($"请求过于频繁，请在 {wait} 秒后再试");
        }
        _lastChainStartUtc = DateTime.UtcNow;
    }
}

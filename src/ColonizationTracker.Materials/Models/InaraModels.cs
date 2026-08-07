namespace ColonizationTracker.Materials.Models;

/// <summary>
/// 物资明细（设计文档 4.1）。全部数值已清洗为纯数字。
/// DisplayName 为页面原文（如 "CMM Composite"）——导出 JSON 的字典 key 用显示名，
/// 落库/匹配时用 <c>MaterialsExporter.NormalizeKey</c> 归一化。
/// </summary>
public sealed record InaraCommodity(
    string DisplayName, double ProgressPercent, long Required, long Delivered, long Remaining, long PriceCr);

/// <summary>
/// 殖民建设站点。IsCompleted=true（已完工，无物资表）或 Commodities 为空（筹备中）
/// 均为合法状态，解析不抛异常。
/// </summary>
public sealed record InaraStation(
    string StationId, string Name, double? OverallProgressPercent,
    bool IsCompleted, string? Distance, string? PadSize,
    Dictionary<string, InaraCommodity> Commodities);

/// <summary>星系（导出 JSON 的最外层 key 为 Name）。</summary>
public sealed record InaraSystem(
    string SystemId, string Name, Dictionary<string, InaraStation> Stations);

// ---------- 抓取中间 DTO（解析器输出，不参与导出） ----------

/// <summary>CMDR 搜索结果行。</summary>
public sealed record CmdrLink(string InaraId, string Name);

/// <summary>星系链接（architect 页 / 星系搜索结果）。</summary>
public sealed record SystemLink(string SystemId, string Name);

/// <summary>站点链接（starsystem-stations 页行）。</summary>
public sealed record StationLink(string StationId, string Name);

/// <summary>单站抓取/解析失败警告（整链继续，不中断）。</summary>
public sealed record FetchWarning(string System, string Station, string Message);

/// <summary>抓取结果统计。</summary>
public sealed record FetchReport(int Systems, int Stations, int Commodities, List<FetchWarning> Warnings);

/// <summary>UI 实时进度消息（如 "链路 A · 站点 3/7 · 名称"）。</summary>
public sealed record FetchProgressMessage(string Stage, string Text);

/// <summary>一次抓取任务的最终结果。</summary>
public sealed record FetchResult(List<InaraSystem> Systems, FetchReport Report);

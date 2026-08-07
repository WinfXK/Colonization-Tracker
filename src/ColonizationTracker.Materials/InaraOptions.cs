using System.Net;

namespace ColonizationTracker.Materials;

/// <summary>抓取行为参数（反爬合规集中配置，设计文档 5.3 / 7 节）。</summary>
public sealed class InaraOptions
{
    /// <summary>
    /// User-Agent；空/null 表示不发该头。2026-08 实测：Inara 对浏览器类 UA（Chrome/Firefox）
    /// 返回 503 + Retry-After: 3600 的 cookie/JS 挑战（带 cookie 重试仍 503），
    /// 而**不带 UA 头直接放行 200**——默认置空是实测校准结果，勿改回浏览器 UA。
    /// </summary>
    public string UserAgent { get; set; } = "";

    /// <summary>
    /// 请求间随机延时下限（毫秒）。2026-08 实测校准：1.5~3s 间隔在 ~20 个请求后
    /// 触发 Inara IP 级限流（后续全 503）——抬高到 3~5s 降低长链路触发概率。
    /// </summary>
    public int MinDelayMs { get; set; } = 3000;

    /// <summary>请求间随机延时上限（毫秒）。</summary>
    public int MaxDelayMs { get; set; } = 5000;

    /// <summary>503/429/5xx 重试次数上限。</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>缓存过期时间（分钟，设计文档建议 15~30）。</summary>
    public int CacheTtlMinutes { get; set; } = 20;

    /// <summary>磁盘缓存目录（默认 exe 目录旁；创建失败自动回退 %TEMP%，不阻塞抓取）。</summary>
    public string CacheDirectory { get; set; } =
        Path.Combine(AppContext.BaseDirectory, "inara_cache");

    /// <summary>解析失败时原始 HTML 调试落盘目录（供用户反馈校准选择器）。</summary>
    public string DebugHtmlDirectory { get; set; } =
        Path.Combine(Path.GetTempPath(), "inara_debug");

    /// <summary>同一次抓取任务最小间隔（秒）：用户在短时间内重复请求时主动拒绝（设计文档 7）。</summary>
    public int MinChainIntervalSeconds { get; set; } = 30;

    /// <summary>是否启用请求间随机延时（测试可关闭加速）。</summary>
    public bool EnableRateLimitDelay { get; set; } = true;

    /// <summary>显式代理；null 时自动检测（环境变量 → Windows 系统代理）。</summary>
    public IWebProxy? Proxy { get; set; }

    public TimeSpan CacheTtl => TimeSpan.FromMinutes(CacheTtlMinutes);
}

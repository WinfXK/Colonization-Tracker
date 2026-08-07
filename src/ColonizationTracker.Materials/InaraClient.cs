using System.Net;
using System.Net.Http.Headers;

namespace ColonizationTracker.Materials;

/// <summary>数据源抽象（设计文档 6.2）：未来官方/第三方 API 可无缝替换实现。</summary>
public interface IInaraClient : IDisposable
{
    /// <summary>获取页面 HTML：缓存优先 → 限速 → 请求+重试退避 → 写缓存。</summary>
    Task<string> FetchHtmlAsync(string url, CancellationToken ct = default);

    /// <summary>解析失败时保存原始 HTML 到调试目录（供用户反馈）。</summary>
    void SaveDebugHtml(string url, string html);
}

/// <summary>
/// Inara HTTP 客户端：串行请求 + 随机间隔（设计文档 5.3/7）、
/// 503/429/5xx 指数退避重试（尊重 Retry-After）、本地缓存、仿浏览器请求头。
/// </summary>
public sealed class InaraClient : IInaraClient
{
    private readonly InaraOptions _options;
    private readonly InaraCache _cache;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Random _random = new();
    private DateTime _lastRequestUtc = DateTime.MinValue;

    /// <param name="handler">测试注入 FakeHttpMessageHandler；生产传 null。</param>
    public InaraClient(InaraOptions? options = null, HttpMessageHandler? handler = null)
    {
        _options = options ?? new InaraOptions();
        _cache = new InaraCache(_options.CacheDirectory, _options.CacheTtl, _options.DebugHtmlDirectory);

        var proxy = _options.Proxy ?? ProxyDetector.Detect();
        var h = handler ?? new HttpClientHandler
        {
            UseProxy = proxy is not null,
            Proxy = proxy,
            AllowAutoRedirect = true,
        };
        _http = new HttpClient(h);
        if (!string.IsNullOrWhiteSpace(_options.UserAgent))
            _http.DefaultRequestHeaders.UserAgent.TryParseAdd(_options.UserAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xhtml+xml"));
        _http.DefaultRequestHeaders.AcceptLanguage.TryParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>实际发出的网络请求次数（缓存穿透数），供测试断言。</summary>
    public int RequestCount { get; private set; }

    public async Task<string> FetchHtmlAsync(string url, CancellationToken ct = default)
    {
        // 整段串行化：并发调用等待前一个完成后可命中其写入的缓存（且天然满足"串行请求"约束）
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache.TryGet(url, out var cached)) return cached;

            await ThrottleAsync(ct);
            RequestCount++;
            var html = await FetchWithRetryAsync(url, ct);

            _lastRequestUtc = DateTime.UtcNow;
            _cache.Set(url, html);
            return html;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void SaveDebugHtml(string url, string html) => _cache.SaveDebugHtml(url, html);

    public void Dispose()
    {
        _gate.Dispose();
        _http.Dispose();
    }

    /// <summary>请求间随机间隔（MinDelayMs..MaxDelayMs）；首次请求不等待。</summary>
    private async Task ThrottleAsync(CancellationToken ct)
    {
        if (!_options.EnableRateLimitDelay) return;
        if (_lastRequestUtc == DateTime.MinValue) return;
        var elapsed = DateTime.UtcNow - _lastRequestUtc;
        var delayMs = _random.Next(_options.MinDelayMs, _options.MaxDelayMs + 1);
        if (elapsed.TotalMilliseconds < delayMs)
            await Task.Delay((int)(delayMs - elapsed.TotalMilliseconds), ct);
    }

    private async Task<string> FetchWithRetryAsync(string url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync(url, ct);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsStringAsync(ct);

                var retryable = (int)response.StatusCode is 429 or 503 or >= 500;
                if (!retryable)
                    throw new InaraFetchException(
                        $"Inara 请求失败: HTTP {(int)response.StatusCode} {response.ReasonPhrase}（{url}）");

                if (attempt >= _options.MaxRetries)
                    throw new InaraFetchException(
                        $"Inara 请求失败: HTTP {(int)response.StatusCode}，已重试 {_options.MaxRetries} 次（{url}）");

                var delay = RetryAfterDelay(response) ?? BackoffDelay(attempt);
                await Task.Delay(delay, ct);
            }
            catch (HttpRequestException ex)
            {
                if (attempt >= _options.MaxRetries)
                    throw new InaraFetchException($"Inara 网络请求失败: {ex.Message}（{url}）", ex);
                await Task.Delay(BackoffDelay(attempt), ct);
            }
        }
    }

    /// <summary>
    /// 尊重 Retry-After 响应头；但超大值（&gt;30s，如 Inara 反爬的 Retry-After: 3600）
    /// 视为挑战信号而非真实节流——返回 null 走指数退避，避免单请求卡死一小时。
    /// </summary>
    private static TimeSpan? RetryAfterDelay(HttpResponseMessage response)
    {
        var delta = response.Headers.RetryAfter?.Delta;
        return delta is null || delta > TimeSpan.FromSeconds(30) ? null : delta;
    }

    private static TimeSpan BackoffDelay(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(1500 * (1 << attempt), 30000) + Random.Shared.Next(0, 500));
}

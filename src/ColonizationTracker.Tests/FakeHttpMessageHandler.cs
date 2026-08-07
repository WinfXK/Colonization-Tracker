using System.Net;
using System.Net.Http;

namespace ColonizationTracker.Tests;

/// <summary>
/// 无 mock 框架的假 HTTP 处理器：按 URL 路由返回预设状态与正文，
/// 记录每次请求（URL/时间戳/UA）供断言缓存命中、限速间隔、请求头。
/// </summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Queue<HttpStatusCode>> _statuses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<string>> _bodies = new(StringComparer.Ordinal);

    /// <summary>全部实际发出的请求（供断言请求次数、时间间隔、UA 头）。</summary>
    public List<(string Url, DateTime TimestampUtc, string UserAgent)> Requests { get; } = [];

    /// <summary>每次请求的人为延迟（默认 0）：让取消测试在链路中途触发取消。</summary>
    public TimeSpan PerRequestDelay { get; set; }

    /// <summary>固定 200 路由。</summary>
    public void AddRoute(string url, string body) => AddRoute(url, HttpStatusCode.OK, body);

    /// <summary>固定状态路由（每次命中消耗一个状态，用尽后回退 OK）。</summary>
    public void AddRoute(string url, HttpStatusCode status, string body)
    {
        Enqueue(_statuses, url, status);
        Enqueue(_bodies, url, body);
    }

    /// <summary>状态序列路由：如 (503, 200) 测「首次失败重试成功」。</summary>
    public void AddRouteSequence(string url, params HttpStatusCode[] statuses)
    {
        foreach (var s in statuses) Enqueue(_statuses, url, s);
    }

    /// <summary>状态序列 + 固定正文（正文入队 N+1 份：前 N 次失败各有响应体，第 N+1 次重试成功也有）。</summary>
    public void AddRouteSequence(string url, string body, params HttpStatusCode[] statuses)
    {
        AddRouteSequence(url, statuses);
        for (var i = 0; i <= statuses.Length; i++) Enqueue(_bodies, url, body);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (PerRequestDelay > TimeSpan.Zero) await Task.Delay(PerRequestDelay, ct);
        // OriginalString：保留路由注册时的原文（含 %20），Uri.ToString() 会解码 query 导致 key 失配
        var url = request.RequestUri!.OriginalString;
        Requests.Add((url, DateTime.UtcNow, request.Headers.UserAgent.ToString()));

        var status = Dequeue(_statuses, url, HttpStatusCode.OK);
        var body = Dequeue(_bodies, url, "");
        return new HttpResponseMessage(status)
        {
            RequestMessage = request,
            Content = new StringContent(body),
        };
    }

    private static void Enqueue<T>(Dictionary<string, Queue<T>> map, string key, T value)
    {
        if (!map.TryGetValue(key, out var q)) map[key] = q = new Queue<T>();
        q.Enqueue(value);
    }

    private static T Dequeue<T>(Dictionary<string, Queue<T>> map, string key, T fallback) =>
        map.TryGetValue(key, out var q) && q.Count > 0 ? q.Dequeue() : fallback;
}

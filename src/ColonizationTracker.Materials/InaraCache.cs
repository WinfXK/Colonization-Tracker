using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ColonizationTracker.Materials;

/// <summary>
/// 磁盘缓存：目录下一个 JSON 条目文件/URL，条目含 URL 与抓取时间，
/// 超 TTL 视为失效（设计文档 5.3：避免重复抓取触发 429/封禁）。
/// 另提供解析失败时的原始 HTML 调试落盘（供用户反馈校准选择器）。
/// </summary>
public sealed class InaraCache
{
    private sealed record JsonEntry(int Version, string Url, DateTime FetchedAtUtc, string Html);

    private readonly string _directory;
    private readonly TimeSpan _ttl;
    private readonly string _debugDirectory;

    public InaraCache(string directory, TimeSpan ttl, string? debugDirectory = null)
    {
        _directory = EnsureWritable(directory);
        _ttl = ttl;
        _debugDirectory = debugDirectory ?? Path.Combine(Path.GetTempPath(), "inara_debug");
    }

    /// <summary>命中且未过期返回 HTML；否则 null。</summary>
    public bool TryGet(string url, out string html)
    {
        html = "";
        var path = EntryPath(url);
        if (!File.Exists(path)) return false;
        try
        {
            var entry = JsonSerializer.Deserialize<JsonEntry>(File.ReadAllText(path));
            if (entry is null || entry.Version != 1 ||
                !string.Equals(entry.Url, url, StringComparison.Ordinal) ||
                DateTime.UtcNow - entry.FetchedAtUtc > _ttl)
                return false;
            html = entry.Html;
            return true;
        }
        catch (JsonException)
        {
            return false; // 条目损坏视为未命中
        }
    }

    public void Set(string url, string html)
    {
        try
        {
            var entry = new JsonEntry(1, url, DateTime.UtcNow, html);
            File.WriteAllText(EntryPath(url),
                JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException) { /* 缓存失败不阻塞抓取 */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>解析失败时保存原始 HTML 到调试目录（供用户反馈页面结构）。</summary>
    public void SaveDebugHtml(string url, string html)
    {
        try
        {
            Directory.CreateDirectory(_debugDirectory);
            File.WriteAllText(Path.Combine(_debugDirectory, KeyFor(url) + ".html"), html);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>URL → 确定性的短文件名（SHA256 前 16 位 hex）。</summary>
    internal static string KeyFor(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();

    private string EntryPath(string url) =>
        Path.Combine(_directory, KeyFor(url) + ".json");

    /// <summary>目录不可写时回退 %TEMP%\inara_cache_{随机后缀}，保证缓存不阻塞抓取。</summary>
    private static string EnsureWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            return directory;
        }
        catch (IOException)
        {
            return Path.Combine(Path.GetTempPath(),
                $"inara_cache_{DateTime.UtcNow.Ticks:x}");
        }
        catch (UnauthorizedAccessException)
        {
            return Path.Combine(Path.GetTempPath(),
                $"inara_cache_{DateTime.UtcNow.Ticks:x}");
        }
    }
}

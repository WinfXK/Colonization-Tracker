using System.Net;
using System.Runtime.Versioning;

namespace ColonizationTracker.Materials;

/// <summary>
/// 检测设备是否使用代理（设计文档 7）：环境变量优先，
/// 其次 Windows 系统代理（WinINET 注册表）；均无返回 null，
/// 调用方回退 <see cref="HttpClient.DefaultProxy"/>（Windows 上本就读 WPAD）。
/// </summary>
public static class ProxyDetector
{
    public static IWebProxy? Detect() =>
        FromEnvironment() ?? (OperatingSystem.IsWindows() ? FromWindowsRegistry() : null);

    /// <summary>环境变量 HTTPS_PROXY/HTTP_PROXY/ALL_PROXY（含小写变体），NO_PROXY 作为旁路列表。</summary>
    internal static IWebProxy? FromEnvironment()
    {
        var uri = TryEnv("HTTPS_PROXY") ?? TryEnv("HTTP_PROXY") ?? TryEnv("ALL_PROXY");
        if (uri is null) return null;
        try
        {
            var bypass = (TryEnv("NO_PROXY") ?? TryEnv("no_proxy") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new WebProxy(uri, true, bypass.Length > 0 ? bypass : null);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>WinINET 注册表：ProxyEnable==1 → ProxyServer（如 "127.0.0.1:7890"）。</summary>
    [SupportedOSPlatform("windows")]
    internal static IWebProxy? FromWindowsRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key is null) return null;
            if (Convert.ToInt32(key.GetValue("ProxyEnable", 0)) != 1) return null;
            var server = key.GetValue("ProxyServer") as string;
            if (string.IsNullOrWhiteSpace(server)) return null;
            if (server.Contains('=')) // 协议分离格式 "http=host:port;https=host:port"
                server = server.Split(';')
                    .Select(part => part.Split('='))
                    .FirstOrDefault(kv => kv.Length == 2 && kv[0].Trim().Equals("https", StringComparison.OrdinalIgnoreCase))
                    ?.ElementAtOrDefault(1) ?? server;
            return new WebProxy("http://" + server.Trim());
        }
        catch (System.Security.SecurityException)
        {
            return null; // 无权限读取时静默回退系统默认
        }
    }

    private static string? TryEnv(string name) =>
        Environment.GetEnvironmentVariable(name) ?? Environment.GetEnvironmentVariable(name.ToLowerInvariant());
}

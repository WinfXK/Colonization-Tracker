using System.Net;
using ColonizationTracker.Materials;

namespace ColonizationTracker.Tests;

/// <summary>
/// 环境变量是进程全局状态：该集合的测试与其他测试串行执行
/// （DisableParallelization 必须显式开启，仅 [Collection] 只保证同集合内串行）。
/// </summary>
[CollectionDefinition("ProxyEnvVars", DisableParallelization = true)]
public sealed class ProxyEnvVarsCollection;

/// <summary>
/// 代理检测（设计文档 7：检测设备是否使用代理）。环境变量是进程全局状态，
/// 放入独立集合串行执行，避免与并行测试互相干扰。
/// </summary>
[Collection("ProxyEnvVars")]
public class ProxyDetectorTests
{
    /// <summary>
    /// Windows 按变量名匹配（大小写不敏感），但 http_proxy 与 https_proxy 是不同名字的槽位。
    /// 开发机常预置 HTTPS_PROXY（代理软件）——测试必须自包含：开头清空全部相关变量，
    /// 结束恢复，不依赖机器环境初始状态。
    /// </summary>
    private static readonly string[] ProxyVarNames =
        ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY", "https_proxy", "http_proxy", "all_proxy"];

    private static void ClearAllProxyVars()
    {
        foreach (var name in ProxyVarNames) Environment.SetEnvironmentVariable(name, null);
    }

    [Fact]
    public void FromEnvironment_HttpsProxy_ReturnsWebProxy()
    {
        ClearAllProxyVars();
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:7890");
        try
        {
            var proxy = ProxyDetector.Detect();
            Assert.NotNull(proxy);
            var address = (proxy as WebProxy)!.Address!;
            Assert.Equal("127.0.0.1", address.Host);
            Assert.Equal(7890, address.Port);
        }
        finally
        {
            ClearAllProxyVars();
        }
    }

    [Fact]
    public void FromEnvironment_LowercaseVar_AlsoDetected()
    {
        ClearAllProxyVars();
        Environment.SetEnvironmentVariable("http_proxy", "http://proxy.local:8080");
        try
        {
            var proxy = ProxyDetector.Detect();
            Assert.NotNull(proxy);
            Assert.Equal("proxy.local", ((WebProxy)proxy!).Address!.Host);
        }
        finally
        {
            ClearAllProxyVars();
        }
    }

    [Fact]
    public void FromEnvironment_NoProxy_ReturnsNull()
    {
        ClearAllProxyVars();
        Assert.Null(ProxyDetector.FromEnvironment());
    }

    [Fact]
    public void FromEnvironment_InvalidUrl_ReturnsNull()
    {
        ClearAllProxyVars();
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "not a uri");
        try
        {
            Assert.Null(ProxyDetector.FromEnvironment());
        }
        finally
        {
            ClearAllProxyVars();
        }
    }
}

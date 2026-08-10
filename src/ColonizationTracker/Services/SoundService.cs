using System.IO;
using System.Reflection;
using System.Windows.Media;

namespace ColonizationTracker.Services;

/// <summary>事件音效类型。</summary>
public enum SoundKind
{
    /// <summary>购买清单内材料。</summary>
    Buy,
    /// <summary>提交材料。</summary>
    Submit,
    /// <summary>购买或提交达需求 100%（优先于 Buy/Submit）。</summary>
    Complete,
}

/// <summary>
/// 事件音效：sound/*.mp3 嵌入资源，首次播放解压到 %TEMP%\ct_sounds 后由单例 MediaPlayer
/// 播放（MediaPlayer.Open 需要文件路径，无法直接用流）。须在 UI 线程调用（MediaPlayer
/// 依赖 STA）；播放失败静默，不打断主流程。
/// </summary>
public static class SoundService
{
    private static readonly MediaPlayer Player = new();
    private static readonly Dictionary<SoundKind, string> Files = new()
    {
        [SoundKind.Buy] = "buy.mp3",
        [SoundKind.Submit] = "submit.mp3",
        [SoundKind.Complete] = "complete.mp3",
    };
    private static readonly string CacheDir = Path.Combine(Path.GetTempPath(), "ct_sounds");

    /// <summary>播放指定音效；资源缺失/播放失败静默。</summary>
    public static void Play(SoundKind kind)
    {
        try
        {
            var path = EnsureExtracted(Files[kind]);
            Player.Open(new Uri(path));
            Player.Play();
        }
        catch
        {
            // 音效失败不影响主流程
        }
    }

    /// <summary>嵌入资源解压到临时目录（幂等，已存在直接复用）。</summary>
    private static string EnsureExtracted(string name)
    {
        var target = Path.Combine(CacheDir, name);
        if (File.Exists(target)) return target;
        Directory.CreateDirectory(CacheDir);
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream($"ColonizationTracker.sound.{name}")
            ?? throw new InvalidOperationException($"缺少嵌入音效资源 sound/{name}");
        using var fs = File.Create(target);
        stream.CopyTo(fs);
        return target;
    }
}

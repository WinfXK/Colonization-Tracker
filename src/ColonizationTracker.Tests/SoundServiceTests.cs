using System.Reflection;

namespace ColonizationTracker.Tests;

/// <summary>事件音效：三个 mp3 必须嵌入主程序资源（单文件发布随包）。</summary>
public class SoundServiceTests
{
    [Fact]
    public void SoundFiles_EmbeddedInAssembly()
    {
        var asm = Assembly.GetAssembly(typeof(ColonizationTracker.Services.SoundService))!;
        var names = asm.GetManifestResourceNames();

        Assert.Contains("ColonizationTracker.sound.buy.mp3", names);
        Assert.Contains("ColonizationTracker.sound.submit.mp3", names);
        Assert.Contains("ColonizationTracker.sound.complete.mp3", names);
    }
}

using System.IO;
using System.Text;
using ColonizationTracker.Data;
using ColonizationTracker.Journal;

namespace ColonizationTracker.Tests;

public class JournalWatcherIntegrationTests : IDisposable
{
    private readonly string _dir;

    public JournalWatcherIntegrationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"ct_watch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private void AppendFile(string name, string content)
    {
        using var fs = new FileStream(Path.Combine(_dir, name), FileMode.Append, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        var bytes = Encoding.UTF8.GetBytes(content);
        fs.Write(bytes, 0, bytes.Length);
    }

    private static (JournalWatcher Watcher, List<ParsedJournalEvent> Events, List<string> Warnings)
        StartWatcher(string dir, TestDb t)
    {
        var store = new JournalEventStore(t.Db);
        var watcher = new JournalWatcher(dir, t.Db);
        var events = new List<ParsedJournalEvent>();
        var warnings = new List<string>();
        watcher.JournalEvent += e => { lock (events) { events.Add(e); store.Handle(e); } };
        watcher.ParseWarning += m => { lock (warnings) { warnings.Add(m); } };
        watcher.Start();
        return (watcher, events, warnings);
    }

    private static bool WaitUntil(Func<bool> cond, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (cond()) return true;
            Thread.Sleep(50);
        }
        return cond();
    }

    private static string Line(string json) => json + "\n";

    [Fact]
    public void Watcher_PicksUpNewFileAndEvents()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var (watcher, events, _) = StartWatcher(_dir, t);

        var file = WriteFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:00Z","event":"Docked","StationName":"Kereb Prospect","StarSystem":"Kereb"}"""));
        _ = file;

        Assert.True(WaitUntil(() => events.Any(e => e.Kind == JournalEventKind.Docked)),
            "未收到 Docked 事件");

        AppendFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:05Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":500}"""));

        Assert.True(WaitUntil(() => t.GetStock("steel") == 500), "买入未入库");

        watcher.Dispose();
    }

    [Fact]
    public void Watcher_Rotation_ContinuesOnNewFile()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var (watcher, _, _) = StartWatcher(_dir, t);

        // 写 .01（模拟轮转前）→ 写 .02（新文件）
        WriteFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:00Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":300}"""));
        Assert.True(WaitUntil(() => t.GetStock("steel") == 300), "第一文件未处理");

        WriteFile("Journal.260806120000.02.log",
            Line("""{"timestamp":"2026-08-06T12:00:00Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":200}"""));
        Assert.True(WaitUntil(() => t.GetStock("steel") == 500), "轮转后新文件未处理");

        watcher.Dispose();
    }

    [Fact]
    public void Watcher_Restart_DoesNotDoubleProcess()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);

        // 第一次运行：处理已有文件
        WriteFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:00Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":300}"""));
        var (watcher, _, _) = StartWatcher(_dir, t);
        Assert.True(WaitUntil(() => t.GetStock("steel") == 300));
        watcher.Stop();
        watcher.Dispose();

        // 重启（模拟应用重启）：已有内容不得重复入库
        var (watcher2, _, _) = StartWatcher(_dir, t);
        Thread.Sleep(600);
        Assert.Equal(300, t.GetStock("steel"));
        watcher2.Dispose();
    }

    [Fact]
    public void Watcher_FirstRun_OnlyProcessesLatestFile()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);

        // 模拟器已生成多个文件：.01 和 .02 都含买入，首运行只应处理 .02
        WriteFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:00Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":300}"""));
        WriteFile("Journal.260806120000.02.log",
            Line("""{"timestamp":"2026-08-06T12:00:00Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":200}"""));

        var (watcher, _, _) = StartWatcher(_dir, t);

        Assert.True(WaitUntil(() => t.GetStock("steel") == 200),
            $"首运行应只处理最新文件，实际库存={t.GetStock("steel")}");

        watcher.Dispose();
    }

    [Fact]
    public void Watcher_PartialLineAtEnd_IsBuffered()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var (watcher, _, _) = StartWatcher(_dir, t);

        // 无换行的不完整 JSON（模拟游戏正在写入的最后一行）
        WriteFile("Journal.260806100000.01.log",
            """{"timestamp":"2026-08-06T10:00:05Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":100}""");
        Thread.Sleep(400);
        Assert.Equal(-1, t.GetStock("steel")); // 尚未解析

        // 补全换行 → 应被处理
        AppendFile("Journal.260806100000.01.log", "\n");
        Assert.True(WaitUntil(() => t.GetStock("steel") == 100), "断行未续接");

        watcher.Dispose();
    }

    [Fact]
    public void Watcher_MissingDirectory_ReportsState()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"ct_nonexist_{Guid.NewGuid():N}");
        using var t = TestDb.Create();
        var watcher = new JournalWatcher(missing, t.Db);
        WatcherState? state = null;
        watcher.StateChanged += s => state = s;

        watcher.Start();

        Assert.Equal(WatcherState.DirectoryMissing, state);
        watcher.Dispose();
    }

    [Fact]
    public void Watcher_BadLines_ProduceWarnings_ButContinue()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var (watcher, events, warnings) = StartWatcher(_dir, t);

        WriteFile("Journal.260806100000.01.log",
            "garbage line\n" +
            Line("""{"timestamp":"2026-08-06T10:00:05Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":100}""") +
            "also bad\n");

        Assert.True(WaitUntil(() => t.GetStock("steel") == 100), "坏行后的事件未处理");
        Assert.Equal(2, warnings.Count);
        watcher.Dispose();
    }

    [Fact]
    public void Watcher_EndToEnd_DockedThenSell_UpdatesDatabase()
    {
        using var t = TestDb.Create();
        t.CreateProjectWithStation("P", "Kereb Prospect", "Kereb", ("steel", "Steel", 500));
        t.SetActiveProject(1);
        var (watcher, _, _) = StartWatcher(_dir, t);

        WriteFile("Journal.260806100000.01.log",
            Line("""{"timestamp":"2026-08-06T10:00:00Z","event":"Docked","StationName":"Kereb Prospect","StarSystem":"Kereb"}""") +
            Line("""{"timestamp":"2026-08-06T10:00:05Z","event":"MarketBuy","Type":"steel","Type_Localised":"Steel","Count":300}""") +
            Line("""{"timestamp":"2026-08-06T10:00:10Z","event":"MarketSell","Type":"steel","Type_Localised":"Steel","Count":100}"""));

        Assert.True(WaitUntil(() => t.GetStock("steel") == 200), "卖出扣减未生效");
        Assert.Equal(100, t.GetSubmitted(1, "steel"));

        watcher.Dispose();
    }
}

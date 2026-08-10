using System.IO;
using System.Text;
using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Simulator;

namespace ColonizationTracker.Tests;

/// <summary>用模拟器场景数据驱动完整链路（文件 → 监听 → 解析 → 落库），
/// 验证场景数值与文档预期一致。</summary>
public class SimulatorScenarioTests : IDisposable
{
    private readonly string _dir;

    public SimulatorScenarioTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"ct_sim_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private FileStream OpenNextFile(ref int seq)
    {
        var stamp = DateTime.UtcNow.ToString("yyMMddHHmmss");
        return new FileStream(Path.Combine(_dir, $"Journal.{stamp}.{seq++:00}.log"),
            FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }

    private static bool WaitFor(Func<bool> cond, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (cond()) return true;
            Thread.Sleep(50);
        }
        return cond();
    }

    [Fact]
    public void FullScenario_ProducesExpectedNumbers()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("Kereb", "Kereb Prospect", "Kereb",
            ("steel", "Steel", 500),
            ("titanium", "Titanium", 200),
            ("aluminium", "Aluminium", 300),
            ("water", "Water", 100),
            ("cmmcomposite", "CMM Composite", 500));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        var store = new JournalEventStore(t.Db);
        var watcher = new JournalWatcher(_dir, t.Db);
        watcher.JournalEvent += store.Handle;
        watcher.Start();

        // 与模拟器一致：写入 full 场景
        var seq = 1;
        var stream = OpenNextFile(ref seq);
        try
        {
            foreach (var step in Scenarios.Full("Kereb", "Kereb Prospect"))
            {
                var bytes = Encoding.UTF8.GetBytes(step.Json + "\n");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
                if (step.Rotate)
                {
                    stream.Dispose();
                    stream = OpenNextFile(ref seq);
                }
            }
        }
        finally
        {
            stream.Dispose();
        }

        // 等待处理完成（最后一个事件是 aluminium 卖出）
        Assert.True(WaitFor(() => t.GetSubmitted(1, "aluminium") == 80), "场景事件未全部处理");

        // ===== 文档预期数值 =====
        // 库存池: Steel 450（500+200-100-100-50）, Titanium 200, Aluminium 220（300-80）, Water 100
        Assert.Equal(450, t.GetStock("steel"));
        Assert.Equal(200, t.GetStock("titanium"));
        Assert.Equal(220, t.GetStock("aluminium"));
        Assert.Equal(100, t.GetStock("water"));
        Assert.Equal(-1, t.GetStock("gold"));          // 清单外买入被过滤
        Assert.Equal(0, t.GetStock("cmmcomposite"));   // 未购买过直接提交 → 自动补购 50，库存归 0

        // 提交: Steel 250（100+100+50）, CMM Composite 50, Aluminium 80
        Assert.Equal(250, t.GetSubmitted(1, "steel"));
        Assert.Equal(50, t.GetSubmitted(1, "cmmcomposite"));
        Assert.Equal(80, t.GetSubmitted(1, "aluminium"));

        watcher.Dispose();
    }

    [Fact]
    public void FullScenario_SecondRun_DoesNotDoubleCount()
    {
        using var t = TestDb.Create();
        var pid = t.CreateProjectWithStation("Kereb", "Kereb Prospect", "Kereb",
            ("steel", "Steel", 500),
            ("titanium", "Titanium", 200),
            ("aluminium", "Aluminium", 300),
            ("water", "Water", 100),
            ("cmmcomposite", "CMM Composite", 500));
        t.SetActiveProject(pid);
        new ProjectRepository(t.Db).SetStationSelected(1, true);

        // 第一次运行完整处理
        {
            var store = new JournalEventStore(t.Db);
            var watcher = new JournalWatcher(_dir, t.Db);
            watcher.JournalEvent += store.Handle;
            watcher.Start();
            var seq = 1;
            var stream = OpenNextFile(ref seq);
            foreach (var step in Scenarios.Full("Kereb", "Kereb Prospect"))
            {
                var bytes = Encoding.UTF8.GetBytes(step.Json + "\n");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
                if (step.Rotate) { stream.Dispose(); stream = OpenNextFile(ref seq); }
            }
            stream.Dispose();
            Assert.True(WaitFor(() => t.GetSubmitted(1, "aluminium") == 80));
            watcher.Dispose();
        }

        // 第二次运行（模拟应用重启）：不得重复处理
        {
            var watcher2 = new JournalWatcher(_dir, t.Db);
            watcher2.Start();
            Thread.Sleep(600);
            Assert.Equal(450, t.GetStock("steel"));
            Assert.Equal(250, t.GetSubmitted(1, "steel"));
            watcher2.Dispose();
        }
    }
}

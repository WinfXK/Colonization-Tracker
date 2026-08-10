using System.IO;
using ColonizationTracker.Data;
using ColonizationTracker.Models;

namespace ColonizationTracker.Tests;

/// <summary>测试辅助：临时 SQLite 库 + 工程/站点/需求构建器。</summary>
public sealed class TestDb : IDisposable
{
    public DatabaseService Db { get; }

    /// <summary>数据库文件路径（迁移测试需要重建 DatabaseService 模拟旧库升级）。</summary>
    public string DbPath { get; }
    private readonly string _path;

    private TestDb(string path)
    {
        _path = path;
        DbPath = path;
        Db = new DatabaseService(path);
    }

    public static TestDb Create()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ct_tests");
        Directory.CreateDirectory(dir);
        return new TestDb(Path.Combine(dir, $"test_{Guid.NewGuid():N}.db"));
    }

    public long CreateProjectWithStation(string projectName, string stationName,
        string systemName, params (string Commodity, string DisplayName, long Required)[] demands)
    {
        var repo = new ProjectRepository(Db);
        var pid = repo.CreateProject(projectName, null);
        var sid = repo.AddStation(pid, stationName, systemName);
        foreach (var (c, d, r) in demands)
            repo.UpsertDemand(sid, c, d, r);
        return pid;
    }

    public long CreateStation(long projectId, string stationName, string systemName,
        params (string Commodity, string DisplayName, long Required)[] demands)
    {
        var repo = new ProjectRepository(Db);
        var sid = repo.AddStation(projectId, stationName, systemName);
        foreach (var (c, d, r) in demands)
            repo.UpsertDemand(sid, c, d, r);
        return sid;
    }

    public void SetActiveProject(long? id) => Db.SetActiveProjectId(id ?? 0);

    public long GetSubmitted(long demandQueryStationId, string commodity)
    {
        var repo = new ProjectRepository(Db);
        return repo.GetDemands(demandQueryStationId).First(d => d.Commodity == commodity).Submitted;
    }

    public long GetStock(string commodity) =>
        new ProjectRepository(Db).GetStock(commodity)?.Quantity ?? -1;

    public void Dispose()
    {
        Db.Dispose();
        try { File.Delete(_path); } catch { }
        try { File.Delete(_path + "-wal"); } catch { }
        try { File.Delete(_path + "-shm"); } catch { }
    }
}

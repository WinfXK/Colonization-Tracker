using ColonizationTracker.Models;
using Microsoft.Data.Sqlite;

namespace ColonizationTracker.Data;

/// <summary>工程/站点/需求清单/库存池的 CRUD。</summary>
public sealed class ProjectRepository
{
    private readonly DatabaseService _db;

    public ProjectRepository(DatabaseService db) => _db = db;

    // ---------- 工程 ----------

    public List<Project> GetProjects()
    {
        using var conn = _db.OpenReader();
        return QueryProjects(conn, "SELECT Id, Name, Deadline FROM Projects ORDER BY Name;");
    }

    public Project? GetProject(long id)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Deadline FROM Projects WHERE Id=@id;";
        cmd.Parameters.AddWithValue("@id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadProject(r) : null;
    }

    private static List<Project> QueryProjects(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<Project>();
        while (r.Read()) list.Add(ReadProject(r));
        return list;
    }

    private static Project ReadProject(SqliteDataReader r) =>
        new() { Id = r.GetInt64(0), Name = r.GetString(1), Deadline = r.IsDBNull(2) ? null : r.GetString(2) };

    public long CreateProject(string name, string? deadline)
    {
        return _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO Projects(Name, Deadline) VALUES(@n, @d); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@n", name);
            cmd.Parameters.AddWithValue("@d", (object?)deadline ?? DBNull.Value);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        });
    }

    public void UpdateProject(Project p)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Projects SET Name=@n, Deadline=@d WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@n", p.Name);
            cmd.Parameters.AddWithValue("@d", (object?)p.Deadline ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", p.Id);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>删除工程（站点与需求级联删除）。</summary>
    public void DeleteProject(long id)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Projects WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- 站点 ----------

    public List<Station> GetStations(long projectId)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT Id, ProjectId, Name, SystemName, IsSelected FROM Stations " +
            "WHERE ProjectId=@p ORDER BY Name;";
        cmd.Parameters.AddWithValue("@p", projectId);
        using var r = cmd.ExecuteReader();
        var list = new List<Station>();
        while (r.Read())
            list.Add(new Station
            {
                Id = r.GetInt64(0),
                ProjectId = r.GetInt64(1),
                Name = r.GetString(2),
                SystemName = r.GetString(3),
                IsSelected = r.GetInt64(4) != 0,
            });
        return list;
    }

    public long AddStation(long projectId, string name, string systemName)
    {
        return _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO Stations(ProjectId, Name, SystemName, IsSelected) VALUES(@p, @n, @s, 0); " +
                "SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@p", projectId);
            cmd.Parameters.AddWithValue("@n", name);
            cmd.Parameters.AddWithValue("@s", systemName);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        });
    }

    public void DeleteStations(IEnumerable<long> ids)
    {
        var idList = ids.ToList();
        if (idList.Count == 0) return;
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DELETE FROM Stations WHERE Id IN ({string.Join(",", idList.Select((_, i) => $"@id{i}"))});";
            for (int i = 0; i < idList.Count; i++)
                cmd.Parameters.AddWithValue($"@id{i}", idList[i]);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>重命名站点（站名 + 星系）。</summary>
    public void UpdateStation(Station s)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Stations SET Name=@n, SystemName=@s WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@n", s.Name);
            cmd.Parameters.AddWithValue("@s", s.SystemName);
            cmd.Parameters.AddWithValue("@id", s.Id);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    public void SetStationSelected(long stationId, bool selected)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Stations SET IsSelected=@s WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@s", selected ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", stationId);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- 需求清单 ----------

    public List<StationDemand> GetDemands(long stationId)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT Id, StationId, Commodity, DisplayName, Required, Submitted FROM StationDemands " +
            "WHERE StationId=@sid ORDER BY Required DESC;";
        cmd.Parameters.AddWithValue("@sid", stationId);
        using var r = cmd.ExecuteReader();
        var list = new List<StationDemand>();
        while (r.Read())
            list.Add(new StationDemand
            {
                Id = r.GetInt64(0),
                StationId = r.GetInt64(1),
                Commodity = r.GetString(2),
                DisplayName = r.GetString(3),
                Required = r.GetInt64(4),
                Submitted = r.GetInt64(5),
            });
        return list;
    }

    /// <summary>UPSERT 需求；已存在的商品保留 Submitted 进度（重导入不清进度）。</summary>
    public void UpsertDemand(long stationId, string commodity, string displayName, long required)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO StationDemands(StationId, Commodity, DisplayName, Required, Submitted) " +
                "VALUES(@sid, @c, @d, @r, 0) " +
                "ON CONFLICT(StationId, Commodity) DO UPDATE SET " +
                "DisplayName=excluded.DisplayName, Required=excluded.Required;";
            cmd.Parameters.AddWithValue("@sid", stationId);
            cmd.Parameters.AddWithValue("@c", commodity);
            cmd.Parameters.AddWithValue("@d", displayName);
            cmd.Parameters.AddWithValue("@r", required);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>手动覆写某站点某商品的需求行（保留其他字段）。</summary>
    public void SetDemandSubmitted(long demandId, long submitted)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE StationDemands SET Submitted=@s WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@s", Math.Max(0, submitted));
            cmd.Parameters.AddWithValue("@id", demandId);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- 库存池 ----------

    public StockItem? GetStock(string commodity)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Commodity, DisplayName, Quantity FROM StockItems WHERE Commodity=@c;";
        cmd.Parameters.AddWithValue("@c", commodity);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new StockItem { Id = r.GetInt64(0), Commodity = r.GetString(1), DisplayName = r.GetString(2), Quantity = r.GetInt64(3) }
            : null;
    }

    public List<StockItem> GetAllStock()
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Commodity, DisplayName, Quantity FROM StockItems ORDER BY DisplayName;";
        using var r = cmd.ExecuteReader();
        var list = new List<StockItem>();
        while (r.Read())
            list.Add(new StockItem { Id = r.GetInt64(0), Commodity = r.GetString(1), DisplayName = r.GetString(2), Quantity = r.GetInt64(3) });
        return list;
    }

    /// <summary>手动覆写全局库存数量（双击"已购买"）。允许负值：负 = 透支（日志缺失买入的直接提交量）。</summary>
    public void SetStockQuantity(string commodity, long quantity)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO StockItems(Commodity, DisplayName, Quantity) VALUES(@c, @c, @q) " +
                "ON CONFLICT(Commodity) DO UPDATE SET Quantity=@q;";
            cmd.Parameters.AddWithValue("@c", commodity);
            cmd.Parameters.AddWithValue("@q", quantity);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }
}

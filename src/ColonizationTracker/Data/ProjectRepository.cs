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
            "SELECT Id, ProjectId, Name, SystemName, IsSelected, Alias, Description FROM Stations " +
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
                Alias = r.IsDBNull(5) ? null : r.GetString(5),
                Description = r.IsDBNull(6) ? null : r.GetString(6),
            });
        return list;
    }

    public long AddStation(long projectId, string name, string systemName,
        string? alias = null, string? description = null)
    {
        return _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO Stations(ProjectId, Name, SystemName, IsSelected, Alias, Description) " +
                "VALUES(@p, @n, @s, 0, @a, @d); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@p", projectId);
            cmd.Parameters.AddWithValue("@n", name);
            cmd.Parameters.AddWithValue("@s", systemName);
            cmd.Parameters.AddWithValue("@a", (object?)alias ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@d", (object?)description ?? DBNull.Value);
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

    /// <summary>更新站点（真实站名 + 星系 + 别名 + 描述）。</summary>
    public void UpdateStation(Station s)
    {
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "UPDATE Stations SET Name=@n, SystemName=@s, Alias=@a, Description=@d WHERE Id=@id;";
            cmd.Parameters.AddWithValue("@n", s.Name);
            cmd.Parameters.AddWithValue("@s", s.SystemName);
            cmd.Parameters.AddWithValue("@a", (object?)s.Alias ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@d", (object?)s.Description ?? DBNull.Value);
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

    /// <summary>
    /// 补记一次提交（添加记录）：站点已提交 +amount、库存池 -amount（不足自动补记购买缺口，
    /// 永不为负）、每日提交量 +amount。与日志事件记账同语义（JournalEventStore.SubmitCommodity），
    /// 事务内原子执行。
    /// </summary>
    public void RecordSubmission(long stationId, string commodity, string displayName, long amount,
        DateTime? date = null)
    {
        if (amount <= 0) return;
        var day = (date ?? DateTime.Today).ToString("yyyy-MM-dd");
        _db.InTransaction(txn =>
        {
            using var updDemand = txn.Connection!.CreateCommand();
            updDemand.CommandText =
                "UPDATE StationDemands SET Submitted = Submitted + @n WHERE StationId=@sid AND Commodity=@c;";
            updDemand.Parameters.AddWithValue("@n", amount);
            updDemand.Parameters.AddWithValue("@sid", stationId);
            updDemand.Parameters.AddWithValue("@c", commodity);
            updDemand.ExecuteNonQuery();

            // 库存池扣减（归属提交站所在工程）：提交默认已购买——库存不足时先自动补记
            // 购买缺口，再扣减，永不为负。
            var projectId = GetStationProjectId(stationId);
            long stock = 0;
            using (var readStock = txn.Connection!.CreateCommand())
            {
                readStock.CommandText = "SELECT Quantity FROM StockItems WHERE Commodity=@c AND ProjectId=@p;";
                readStock.Parameters.AddWithValue("@c", commodity);
                readStock.Parameters.AddWithValue("@p", projectId);
                if (readStock.ExecuteScalar() is long q) stock = q;
            }
            var backfill = Math.Max(0, amount - stock); // 缺口（stock 为负时含历史透支，一并补平）
            if (backfill > 0)
            {
                using var addStock = txn.Connection!.CreateCommand();
                addStock.CommandText =
                    "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, @n) " +
                    "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity, " +
                    "DisplayName = excluded.DisplayName;";
                addStock.Parameters.AddWithValue("@p", projectId);
                addStock.Parameters.AddWithValue("@n", backfill);
                addStock.Parameters.AddWithValue("@c", commodity);
                addStock.Parameters.AddWithValue("@d", displayName);
                addStock.ExecuteNonQuery();
            }

            using var updStock = txn.Connection!.CreateCommand();
            updStock.CommandText =
                "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, -@n) " +
                "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity - @n, DisplayName = @d;";
            updStock.Parameters.AddWithValue("@p", projectId);
            updStock.Parameters.AddWithValue("@n", amount);
            updStock.Parameters.AddWithValue("@c", commodity);
            updStock.Parameters.AddWithValue("@d", displayName);
            updStock.ExecuteNonQuery();

            using var updDaily = txn.Connection!.CreateCommand();
            updDaily.CommandText =
                "INSERT INTO DailySubmissions(Date, Amount) VALUES(@d, @n) " +
                "ON CONFLICT(Date) DO UPDATE SET Amount = Amount + @n;";
            updDaily.Parameters.AddWithValue("@d", day);
            updDaily.Parameters.AddWithValue("@n", amount);
            updDaily.ExecuteNonQuery();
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

    /// <summary>查询某商品的全局库存总量（跨工程合并；测试辅助/双击已购买预览用，
    /// 生产聚合按工程归属走 AggregationService）。</summary>
    public StockItem? GetStock(string commodity)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT MAX(Id), Commodity, MAX(DisplayName), SUM(Quantity) FROM StockItems " +
            "WHERE Commodity=@c GROUP BY Commodity;";
        cmd.Parameters.AddWithValue("@c", commodity);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new StockItem { Id = r.GetInt64(0), Commodity = r.GetString(1), DisplayName = r.GetString(2), Quantity = r.GetInt64(3) }
            : null;
    }

    /// <summary>全部库存。isolated=true：仅当前工程（ProjectId=@p 或 0 全局兜底）；
    /// isolated=false：跨工程合并（全量）。</summary>
    public List<StockItem> GetAllStock(long projectId, bool isolated = true)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = isolated
            ? "SELECT Id, Commodity, DisplayName, Quantity FROM StockItems " +
              "WHERE ProjectId=@p OR ProjectId=0 ORDER BY DisplayName;"
            : "SELECT Id, Commodity, DisplayName, Quantity FROM StockItems ORDER BY DisplayName;";
        cmd.Parameters.AddWithValue("@p", projectId);
        using var r = cmd.ExecuteReader();
        var list = new List<StockItem>();
        while (r.Read())
            list.Add(new StockItem { Id = r.GetInt64(0), Commodity = r.GetString(1), DisplayName = r.GetString(2), Quantity = r.GetInt64(3) });
        return list;
    }

    /// <summary>手动覆写库存数量（双击"已购买"，记入当前激活工程）。允许负值：负 = 透支。</summary>
    public void SetStockQuantity(string commodity, long quantity)
    {
        var projectId = GetActiveProjectId();
        _db.WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @c, @q) " +
                "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity=@q;";
            cmd.Parameters.AddWithValue("@p", projectId);
            cmd.Parameters.AddWithValue("@c", commodity);
            cmd.Parameters.AddWithValue("@q", quantity);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>站点所属工程 Id（Stations.ProjectId）。</summary>
    public long GetStationProjectId(long stationId)
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ProjectId FROM Stations WHERE Id=@sid;";
        cmd.Parameters.AddWithValue("@sid", stationId);
        return cmd.ExecuteScalar() is long pid ? pid : 0;
    }

    /// <summary>当前激活工程 Id（Settings.activeProjectId；未设置返回 0）。</summary>
    private long GetActiveProjectId()
    {
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key='activeProjectId';";
        var v = cmd.ExecuteScalar() as string;
        return long.TryParse(v, out var id) ? id : 0;
    }

    /// <summary>补记购买：库存池累加（记入当前激活工程；「添加记录」购买类型用）。</summary>
    public void AddStock(string commodity, string displayName, long amount)
    {
        if (amount <= 0) return;
        var projectId = GetActiveProjectId();
        _db.InTransaction(txn =>
        {
            using var cmd = txn.Connection!.CreateCommand();
            cmd.CommandText =
                "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, @n) " +
                "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity, " +
                "DisplayName = excluded.DisplayName;";
            cmd.Parameters.AddWithValue("@p", projectId);
            cmd.Parameters.AddWithValue("@c", commodity);
            cmd.Parameters.AddWithValue("@d", displayName);
            cmd.Parameters.AddWithValue("@n", amount);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    /// <summary>最近 N 条交易历史（最新在前；供启动恢复悬浮窗站点与连续购买序列）。</summary>
    public List<TradeRecord> GetRecentTrades(int limit = 30)
    {
        var list = new List<TradeRecord>();
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT Id, Timestamp, Kind, Commodity, DisplayName, Count, SystemName, StationName " +
            "FROM TradeHistory ORDER BY Id DESC LIMIT @n;";
        cmd.Parameters.AddWithValue("@n", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new TradeRecord
            {
                Id = reader.GetInt64(0),
                Timestamp = DateTimeOffset.TryParse(reader.GetString(1),
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var ts) ? ts : default,
                Kind = reader.GetString(2),
                Commodity = reader.GetString(3),
                DisplayName = reader.GetString(4),
                Count = reader.GetInt64(5),
                SystemName = reader.GetString(6),
                StationName = reader.GetString(7),
            });
        }
        return list;
    }
}

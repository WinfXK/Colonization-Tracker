using System.IO;
using Microsoft.Data.Sqlite;
using ColonizationTracker.Models;

namespace ColonizationTracker.Data;

/// <summary>数据库文件损坏时抛出，由上层提示用户备份重建。</summary>
public sealed class DatabaseCorruptException : Exception
{
    public DatabaseCorruptException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// SQLite 访问服务：单写者连接（监听线程独占，锁保护）+ 读连接按需创建。
/// WAL 模式允许读写并发；每个连接必须设置 foreign_keys。
/// </summary>
public sealed class DatabaseService : IDisposable
{
    private readonly string _dbPath;
    private readonly SqliteConnection _writer;
    private readonly object _writerLock = new();

    public string DbPath => _dbPath;

    public DatabaseService(string dbPath)
    {
        _dbPath = dbPath;
        try
        {
            _writer = new SqliteConnection($"Data Source={dbPath}");
            _writer.Open();
            Configure(_writer);
            Migrate(_writer);
        }
        catch (SqliteException ex)
        {
            _writer?.Dispose();
            if (IsCorruption(ex))
                throw new DatabaseCorruptException($"数据库文件已损坏: {dbPath}", ex);
            throw;
        }
    }

    private static bool IsCorruption(SqliteException ex) =>
        ex.SqliteErrorCode is 11 /* SQLITE_CORRUPT */ or 26 /* SQLITE_NOTADB */;

    private static void Configure(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        cmd.ExecuteNonQuery();
    }

    /// <summary>按 user_version 顺序执行迁移脚本。</summary>
    private static void Migrate(SqliteConnection conn)
    {
        long version = 0;
        using (var get = conn.CreateCommand())
        {
            get.CommandText = "PRAGMA user_version;";
            version = (long)(get.ExecuteScalar() ?? 0L);
        }

        for (long v = version; v < Migrations.Length; v++)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = Migrations[v];
            cmd.ExecuteNonQuery();
            using var set = conn.CreateCommand();
            set.CommandText = $"PRAGMA user_version = {v + 1};";
            set.ExecuteNonQuery();
        }
    }

    private static readonly string[] Migrations =
    {
        // v1: 初始结构
        """
        CREATE TABLE Projects(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Name TEXT NOT NULL,
            Deadline TEXT NULL);

        CREATE TABLE Stations(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            ProjectId INTEGER NOT NULL REFERENCES Projects(Id) ON DELETE CASCADE,
            Name TEXT NOT NULL,
            SystemName TEXT NOT NULL,
            IsSelected INTEGER NOT NULL DEFAULT 0);

        CREATE TABLE StationDemands(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            StationId INTEGER NOT NULL REFERENCES Stations(Id) ON DELETE CASCADE,
            Commodity TEXT NOT NULL,
            DisplayName TEXT NOT NULL,
            Required INTEGER NOT NULL DEFAULT 0,
            Submitted INTEGER NOT NULL DEFAULT 0,
            UNIQUE(StationId, Commodity));

        CREATE TABLE StockItems(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Commodity TEXT NOT NULL UNIQUE,
            DisplayName TEXT NOT NULL,
            Quantity INTEGER NOT NULL DEFAULT 0);

        CREATE TABLE Settings(Key TEXT PRIMARY KEY, Value TEXT);
        """,
        // v2: 日志文件已读游标持久化（应用重启后从断点续读，防止数据翻倍）
        """
        CREATE TABLE FileCursors(
            Name TEXT PRIMARY KEY,
            Offset INTEGER NOT NULL);
        """,
        // v3: 站点别名（显示用，日志匹配仍用 Name）与位置描述
        """
        ALTER TABLE Stations ADD COLUMN Alias TEXT;
        ALTER TABLE Stations ADD COLUMN Description TEXT;
        """,
        // v4: 每日提交量（今日任务：按本地日期累加提交吨数）
        """
        CREATE TABLE DailySubmissions(
            Date TEXT PRIMARY KEY,
            Amount INTEGER NOT NULL DEFAULT 0);
        """,
        // v5: 商品 key 规范化（剔除连字符/下划线/空白）——旧导入数据按显示名归一化时
        // 保留连字符（"Non-Lethal Weapons" → "non-lethalweapons"），而 ED 日志内部名为
        // 无连字符（"NonLethalWeapons" → "nonlethalweapons"），导致购买过滤失配。
        // 冲突行 UPSERT 累加合并后删除旧 key 行；幂等，可重复执行。
        // 注意：StockItems 冲突目标用无列名的 ON CONFLICT DO UPDATE——v8 把唯一键改为
        // (ProjectId, Commodity) 后，ON CONFLICT(Commodity) 在重跑时会失效，无列名写法
        // 对旧表（UNIQUE(Commodity)）与新表均适用。
        """
        INSERT INTO StationDemands(StationId, Commodity, DisplayName, Required, Submitted)
        SELECT StationId, REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ',''),
               DisplayName, Required, Submitted
        FROM StationDemands
        WHERE Commodity != REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ','')
        ON CONFLICT(StationId, Commodity) DO UPDATE SET
            Required = Required + excluded.Required,
            Submitted = Submitted + excluded.Submitted;
        DELETE FROM StationDemands
        WHERE Commodity != REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ','');

        INSERT INTO StockItems(Commodity, DisplayName, Quantity)
        SELECT REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ',''),
               DisplayName, Quantity
        FROM StockItems
        WHERE Commodity != REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ','')
        ON CONFLICT DO UPDATE SET
            Quantity = Quantity + excluded.Quantity;
        DELETE FROM StockItems
        WHERE Commodity != REPLACE(REPLACE(REPLACE(Commodity,'-',''),'_',''),' ','');
        """,
        // v6: 交易历史（每次成功购买/提交一条，重启后恢复悬浮窗站点与连续购买序列）
        // IF NOT EXISTS：迁移脚本可能因测试回退 user_version 而重跑，须幂等
        """
        CREATE TABLE IF NOT EXISTS TradeHistory(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            Timestamp TEXT NOT NULL,
            Kind TEXT NOT NULL,
            Commodity TEXT NOT NULL,
            DisplayName TEXT NOT NULL,
            Count INTEGER NOT NULL,
            SystemName TEXT NOT NULL,
            StationName TEXT NOT NULL);
        """,
        // v7: 悬浮窗默认全开（显示 + 锁定）。旧库可能从未设置过，强制开启一次；
        // 位置（floatOverlayX/Y）保持 NaN 走默认右缘顶部。
        """
        INSERT OR REPLACE INTO Settings(Key, Value) VALUES('floatOverlay', 'True');
        INSERT OR REPLACE INTO Settings(Key, Value) VALUES('floatOverlayLocked', 'True');
        """,
        // v8: 库存归属购买时的勾选工程——StockItems 加 ProjectId 列，
        // 唯一键改为 (ProjectId, Commodity)。SQLite 不能 ALTER 加 UNIQUE，
        // 整表重建（CREATE IF NOT EXISTS 天然幂等，测试回退 user_version 重跑安全）。
        // 旧数据回填为当前激活工程（未设置时为 0 = 全局兜底，任何工程查询都计入）。
        """
        CREATE TABLE IF NOT EXISTS StockItemsNew(
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            ProjectId INTEGER NOT NULL DEFAULT 0,
            Commodity TEXT NOT NULL,
            DisplayName TEXT NOT NULL,
            Quantity INTEGER NOT NULL DEFAULT 0,
            UNIQUE(ProjectId, Commodity));
        INSERT INTO StockItemsNew(ProjectId, Commodity, DisplayName, Quantity)
        SELECT COALESCE((SELECT Value FROM Settings WHERE Key='activeProjectId'), 0),
               Commodity, DisplayName, Quantity FROM StockItems;
        DROP TABLE IF EXISTS StockItems;
        ALTER TABLE StockItemsNew RENAME TO StockItems;
        """,
    };

    /// <summary>创建仅供本次读取使用的连接，调用方必须 Dispose。</summary>
    public SqliteConnection OpenReader()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        Configure(conn);
        return conn;
    }

    /// <summary>在写者连接上执行动作（线程安全）。</summary>
    public T WithWriter<T>(Func<SqliteConnection, T> action)
    {
        lock (_writerLock)
        {
            return action(_writer);
        }
    }

    /// <summary>在写者连接上以事务执行动作并提交；委托抛异常则回滚。</summary>
    public T InTransaction<T>(Func<SqliteTransaction, T> action)
    {
        lock (_writerLock)
        {
            using var txn = _writer.BeginTransaction();
            try
            {
                var result = action(txn);
                txn.Commit();
                return result;
            }
            catch
            {
                txn.Rollback();
                throw;
            }
        }
    }

    // ---------- Settings 存取 ----------

    public string? GetSetting(string key)
    {
        using var conn = OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key=@k;";
        cmd.Parameters.AddWithValue("@k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string? value)
    {
        WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO Settings(Key, Value) VALUES(@k, @v) " +
                "ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", (object?)value ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- 设置模型整体读写 ----------

    public AppSettings ReadSettings()
    {
        var s = new AppSettings();
        if (GetSetting("journalDirectory") is { Length: > 0 } d) s.JournalDirectory = d;
        if (long.TryParse(GetSetting("cargoCapacity"), out var c) && c > 0) s.CargoCapacity = c;
        if (bool.TryParse(GetSetting("filterBuy"), out var f)) s.FilterMarketBuyToProject = f;
        if (bool.TryParse(GetSetting("stockIsolated"), out var si)) s.StockIsolated = si;
        if (bool.TryParse(GetSetting("floatOverlay"), out var fo)) s.FloatOverlayEnabled = fo;
        if (bool.TryParse(GetSetting("floatOverlayLocked"), out var fl)) s.FloatOverlayLocked = fl;
        if (double.TryParse(GetSetting("floatOverlayX"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var fx))
            s.FloatOverlayX = fx;
        if (double.TryParse(GetSetting("floatOverlayY"),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var fy))
            s.FloatOverlayY = fy;
        if (int.TryParse(GetSetting("uiRefreshMs"), out var r) && r > 0) s.UIRefreshIntervalMs = r;
        return s;
    }

    public void WriteSettings(AppSettings s)
    {
        SetSetting("journalDirectory", s.JournalDirectory);
        SetSetting("cargoCapacity", s.CargoCapacity.ToString());
        SetSetting("filterBuy", s.FilterMarketBuyToProject.ToString());
        SetSetting("stockIsolated", s.StockIsolated.ToString());
        SetSetting("floatOverlay", s.FloatOverlayEnabled.ToString());
        SetSetting("floatOverlayLocked", s.FloatOverlayLocked.ToString());
        SetSetting("floatOverlayX", s.FloatOverlayX.ToString("R",
            System.Globalization.CultureInfo.InvariantCulture));
        SetSetting("floatOverlayY", s.FloatOverlayY.ToString("R",
            System.Globalization.CultureInfo.InvariantCulture));
        SetSetting("uiRefreshMs", s.UIRefreshIntervalMs.ToString());
    }

    // ---------- 日志文件游标（持久化，防重启重复处理） ----------

    public List<string> GetAllCursorNames()
    {
        using var conn = OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Name FROM FileCursors;";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public long? GetCursor(string name)
    {
        using var conn = OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Offset FROM FileCursors WHERE Name=@n;";
        cmd.Parameters.AddWithValue("@n", name);
        return cmd.ExecuteScalar() as long?;
    }

    public void SetCursor(string name, long offset)
    {
        WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "INSERT INTO FileCursors(Name, Offset) VALUES(@n, @o) " +
                "ON CONFLICT(Name) DO UPDATE SET Offset=excluded.Offset;";
            cmd.Parameters.AddWithValue("@n", name);
            cmd.Parameters.AddWithValue("@o", offset);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    public void DeleteCursor(string name)
    {
        WithWriter(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM FileCursors WHERE Name=@n;";
            cmd.Parameters.AddWithValue("@n", name);
            cmd.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- 激活工程（持久化，供日志监听线程读取） ----------

    public long GetActiveProjectId()
    {
        var v = GetSetting("activeProjectId");
        return long.TryParse(v, out var id) ? id : 0;
    }

    public void SetActiveProjectId(long id)
    {
        SetSetting("activeProjectId", id == 0 ? null : id.ToString());
    }

    public void Dispose() => _writer.Dispose();
}

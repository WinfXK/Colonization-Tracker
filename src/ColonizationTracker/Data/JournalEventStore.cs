using ColonizationTracker.Journal;

namespace ColonizationTracker.Data;

/// <summary>
/// 日志事件 → 数据库的业务规则层。
/// - MarketBuy: 累加全局库存池（可选仅记录当前激活工程清单内的商品）
/// - MarketSell: 严格校验当前停靠位置匹配激活工程下站点、且该站需求清单含该商品，
///   事务内原子执行「站点已提交 +n」与「全局库存 -n」，防止错记与数据不一致。
/// 仅被日志监听线程调用，自身不参与并发。
/// </summary>
public sealed class JournalEventStore
{
    private const char KeySep = '';
    private readonly DatabaseService _db;
    private volatile string? _dockedKey; // "StarSystemStationName"，null=不在站内

    public JournalEventStore(DatabaseService db) => _db = db;

    /// <summary>常规日志信息（显示于事件日志条）。</summary>
    public event Action<string>? Info;
    /// <summary>警告信息（匹配失败、位置缺失等，不静默吞掉）。</summary>
    public event Action<string>? Warning;
    /// <summary>库存池或站点进度发生变化，UI 应刷新。</summary>
    public event Action? DataChanged;

    /// <summary>停靠事件（参数：星系, 站名），供 UI 重置连续购买序列/刷新悬浮窗。</summary>
    public event Action<string, string>? DockedAt;
    /// <summary>市场数据就绪（Market 事件，参数：星系, 站名），供 UI 弹最后一趟提示/刷新悬浮窗。</summary>
    public event Action<string, string>? MarketOpened;

    /// <summary>购买成功入池。参数：(商品 key, 本次购买使「已购买」跨过勾选站点需求 100%)。</summary>
    public event Action<string, bool>? BuyRecorded;
    /// <summary>提交成功记账。参数：(商品 key, 本次提交使「已提交」跨过勾选站点需求 100%)。
    /// 完成只看本事件类型对应进度——提交不看购买量，购买不看提交量，跨过门槛仅触发一次。</summary>
    public event Action<string, bool>? SubmissionRecorded;

    public void Handle(ParsedJournalEvent ev)
    {
        switch (ev.Kind)
        {
            case JournalEventKind.Docked:
                _dockedKey = $"{ev.StarSystem}{KeySep}{ev.StationName}";
                Info?.Invoke($"停靠 {ev.StarSystem}/{ev.StationName}");
                DockedAt?.Invoke(ev.StarSystem ?? "", ev.StationName ?? "");
                break;

            case JournalEventKind.Market:
                // 市场数据就绪信号（无商品清单），仅通知 UI，不写库
                MarketOpened?.Invoke(ev.StarSystem ?? "", ev.StationName ?? "");
                break;

            case JournalEventKind.Location:
                // 登录位置事件：带 StationName 表示已停靠，否则在太空
                _dockedKey = ev.StationName is { Length: > 0 }
                    ? $"{ev.StarSystem}{KeySep}{ev.StationName}"
                    : null;
                break;

            case JournalEventKind.FSDJump:
                _dockedKey = null; // 跳跃后不在站内
                break;

            case JournalEventKind.MarketBuy:
                HandleBuy(ev);
                break;

            case JournalEventKind.MarketSell:
                SubmitCommodity(ev.CommodityKey, ev.DisplayName, ev.Count, "卖出",
                    ev.Timestamp.ToLocalTime().Date);
                break;

            case JournalEventKind.ColonisationContribution:
                // 一次贡献可含多种材料，逐项记账
                if (ev.Contributions is null) break;
                foreach (var c in ev.Contributions)
                    SubmitCommodity(c.CommodityKey, c.DisplayName, c.Amount, "提交",
                        ev.Timestamp.ToLocalTime().Date);
                break;
        }
    }

    private void HandleBuy(ParsedJournalEvent ev)
    {
        var commodity = ev.CommodityKey;
        if (commodity is null) return; // 解析层保证非空，防御处理
        var display = ev.DisplayName ?? commodity;
        var count = ev.Count;
        bool buyCompleted = false; // 本次购买使「已购买」跨过需求 100%（事务内计算）

        var settings = _db.ReadSettings();
        var filter = settings.FilterMarketBuyToProject;
        var stockIsolated = settings.StockIsolated;

        var written = _db.InTransaction(txn =>
        {
            var activeProject = GetActiveProjectId(txn);

            if (filter)
            {
                if (activeProject == 0)
                {
                    Warning?.Invoke($"购买 {display} ×{count} 已忽略（未激活工程）");
                    return false;
                }
                if (!CommodityInProject(txn, activeProject, commodity))
                {
                    Warning?.Invoke($"购买 {display} ×{count} 已忽略（不在当前工程清单中）");
                    return false;
                }
            }

            // 完成判断（按勾选站点总需求，与进度条/表格一致）：本次购买使「已购买」跨过 100%
            // 库存按归属读取：归属模式只看当前工程（ProjectId=@p），合并模式看全部
            var stockCond = stockIsolated ? " AND ProjectId=@p" : "";
            long stockBefore = 0, projRequired = 0, projSubmitted = 0;
            using (var q = txn.Connection!.CreateCommand())
            {
                q.CommandText =
                    $"SELECT COALESCE((SELECT Quantity FROM StockItems WHERE Commodity=@c{stockCond}), 0), " +
                    "COALESCE((SELECT SUM(d.Required) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0), " +
                    "COALESCE((SELECT SUM(d.Submitted) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0);";
                q.Parameters.AddWithValue("@c", commodity);
                q.Parameters.AddWithValue("@p", activeProject);
                using var r = q.ExecuteReader();
                if (r.Read())
                {
                    stockBefore = r.GetInt64(0);
                    projRequired = r.GetInt64(1);
                    projSubmitted = r.GetInt64(2);
                }
            }
            // 已达成目标（勾选站点：提交与购买均达 100%）→ 本次购买与目标无关，忽略不入池
            if (projRequired > 0 && projSubmitted >= projRequired &&
                Math.Max(0, stockBefore) + projSubmitted >= projRequired)
            {
                Warning?.Invoke($"购买 {display} ×{count} 已忽略（该材料已达成目标）");
                return false;
            }
            // 已购买 = 可用持仓 + 已提交；跨过门槛才完成（此后不再重复触发）
            var purchasedBefore = Math.Max(0, stockBefore) + projSubmitted;
            buyCompleted = projRequired > 0 && purchasedBefore < projRequired &&
                           purchasedBefore + count >= projRequired;

            // 库存归属购买时的勾选工程（activeProjectId；0 = 未激活工程的全局兜底）
            using var upsert = txn.Connection!.CreateCommand();
            upsert.CommandText =
                "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, @n) " +
                "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity, " +
                "DisplayName = excluded.DisplayName;";
            upsert.Parameters.AddWithValue("@p", activeProject);
            upsert.Parameters.AddWithValue("@c", commodity);
            upsert.Parameters.AddWithValue("@d", display);
            upsert.Parameters.AddWithValue("@n", count);
            upsert.ExecuteNonQuery();

            // 交易历史（重启恢复悬浮窗站点/连续购买序列）
            var sep = _dockedKey?.IndexOf(KeySep) ?? -1;
            var dockSystem = sep >= 0 ? _dockedKey![..sep] : "";
            var dockStation = sep >= 0 ? _dockedKey![(sep + 1)..] : "";
            using var hist = txn.Connection!.CreateCommand();
            hist.CommandText =
                "INSERT INTO TradeHistory(Timestamp, Kind, Commodity, DisplayName, Count, SystemName, StationName) " +
                "VALUES(@ts, 'buy', @c, @d, @n, @sys, @st);";
            hist.Parameters.AddWithValue("@ts", ev.Timestamp.ToString("o"));
            hist.Parameters.AddWithValue("@c", commodity);
            hist.Parameters.AddWithValue("@d", display);
            hist.Parameters.AddWithValue("@n", count);
            hist.Parameters.AddWithValue("@sys", dockSystem);
            hist.Parameters.AddWithValue("@st", dockStation);
            hist.ExecuteNonQuery();
            return true;
        });

        if (!written) return; // 被忽略：不入池，不发「→ 库存池」成功消息、不刷 UI
        Info?.Invoke($"购买 {display} ×{count} → 库存池");
        DataChanged?.Invoke();
        BuyRecorded?.Invoke(commodity, buyCompleted);
    }

    /// <summary>提交/卖出记账：严格校验停靠位置匹配激活工程站点、且该站需求清单含该商品，
    /// 事务内原子执行「站点已提交 +n」「全局库存 -n（不足自动补记购买缺口，永不为负）」
    /// 「每日提交量 +n」。MarketSell 与 ColonisationContribution 共用（verb 仅用于提示文案）。</summary>
    private void SubmitCommodity(string? commodity, string? display, long count, string verb, DateTime date)
    {
        if (commodity is null) return; // 解析层保证非空，防御处理
        var displayName = display ?? commodity;
        if (count <= 0) return; // 数量异常（0/负）忽略
        var stockIsolated = _db.ReadSettings().StockIsolated;

        var docked = _dockedKey;
        if (docked is null)
        {
            Warning?.Invoke($"{verb} {displayName} ×{count} 已忽略（未确认停靠位置）");
            return;
        }

        var sep = docked.IndexOf(KeySep);
        var system = docked[..sep];
        var stationName = docked[(sep + 1)..];

        long demandId = 0, required = 0, submitted = 0, backfilled = 0;
        bool submitCompleted = false; // 本次提交使「已提交」跨过勾选站点需求 100%（事务内计算）
        var matched = _db.InTransaction(txn =>
        {
            var activeProject = GetActiveProjectId(txn);
            if (activeProject == 0)
            {
                Warning?.Invoke($"{verb} {displayName} ×{count} 已忽略（未激活工程）");
                return false;
            }

            using var findStation = txn.Connection!.CreateCommand();
            findStation.CommandText =
                "SELECT Id FROM Stations WHERE ProjectId=@p AND SystemName=@s AND Name=@n LIMIT 1;";
            findStation.Parameters.AddWithValue("@p", activeProject);
            findStation.Parameters.AddWithValue("@s", system);
            findStation.Parameters.AddWithValue("@n", stationName);
            var sid = findStation.ExecuteScalar();
            if (sid is null)
            {
                Warning?.Invoke($"停靠的 {system}/{stationName} 不在当前工程中，" +
                                $"{verb} {displayName} ×{count} 已忽略");
                return false;
            }

            using var findDemand = txn.Connection!.CreateCommand();
            findDemand.CommandText =
                "SELECT Id, Required, Submitted FROM StationDemands " +
                "WHERE StationId=@sid AND Commodity=@c LIMIT 1;";
            findDemand.Parameters.AddWithValue("@sid", sid);
            findDemand.Parameters.AddWithValue("@c", commodity);
            using (var reader = findDemand.ExecuteReader())
            {
                if (!reader.Read())
                {
                    Warning?.Invoke($"{stationName} 不需求 {displayName}，" +
                                    $"{verb} ×{count} 已忽略");
                    return false;
                }
                demandId = reader.GetInt64(0);
                required = reader.GetInt64(1);
                submitted = reader.GetInt64(2);
            }

            // 已达成目标（勾选站点：提交与购买均达 100%，事件前状态）→ 本次提交与目标无关，忽略
            var stockCond = stockIsolated ? " AND ProjectId=@p" : "";
            long doneRequired = 0, doneSubmitted = 0, doneStock = 0;
            using (var doneQuery = txn.Connection!.CreateCommand())
            {
                doneQuery.CommandText =
                    "SELECT COALESCE((SELECT SUM(d.Required) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0), " +
                    "COALESCE((SELECT SUM(d.Submitted) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0), " +
                    $"COALESCE((SELECT Quantity FROM StockItems WHERE Commodity=@c{stockCond}), 0);";
                doneQuery.Parameters.AddWithValue("@c", commodity);
                doneQuery.Parameters.AddWithValue("@p", activeProject);
                using var r = doneQuery.ExecuteReader();
                if (r.Read())
                {
                    doneRequired = r.GetInt64(0);
                    doneSubmitted = r.GetInt64(1);
                    doneStock = r.GetInt64(2);
                }
            }
            if (doneRequired > 0 && doneSubmitted >= doneRequired &&
                Math.Max(0, doneStock) + doneSubmitted >= doneRequired)
            {
                Warning?.Invoke($"{verb} {displayName} ×{count} 已忽略（该材料已达成目标）");
                return false;
            }

            // 原子更新：站点进度增加 + 全局库存扣减
            using var updDemand = txn.Connection!.CreateCommand();
            updDemand.CommandText =
                "UPDATE StationDemands SET Submitted = Submitted + @n WHERE Id=@id;";
            updDemand.Parameters.AddWithValue("@n", count);
            updDemand.Parameters.AddWithValue("@id", demandId);
            updDemand.ExecuteNonQuery();

            // 库存池扣减（归属当前工程）：提交默认已购买——库存不足时（日志缺失买入、
            // 或历史透支为负）先自动补记购买缺口，再扣减，库存永不为负。
            long stock = 0;
            using (var readStock = txn.Connection!.CreateCommand())
            {
                readStock.CommandText = $"SELECT Quantity FROM StockItems WHERE Commodity=@c{stockCond};";
                readStock.Parameters.AddWithValue("@c", commodity);
                readStock.Parameters.AddWithValue("@p", activeProject);
                if (readStock.ExecuteScalar() is long q) stock = q;
            }
            backfilled = Math.Max(0, count - stock); // 缺口（stock 为负时含历史透支，一并补平）
            if (backfilled > 0)
            {
                using var addStock = txn.Connection!.CreateCommand();
                addStock.CommandText =
                    "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, @n) " +
                    "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity, " +
                    "DisplayName = excluded.DisplayName;";
                addStock.Parameters.AddWithValue("@p", activeProject);
                addStock.Parameters.AddWithValue("@n", backfilled);
                addStock.Parameters.AddWithValue("@c", commodity);
                addStock.Parameters.AddWithValue("@d", displayName);
                addStock.ExecuteNonQuery();
            }

            using var updStock = txn.Connection!.CreateCommand();
            updStock.CommandText =
                "INSERT INTO StockItems(ProjectId, Commodity, DisplayName, Quantity) VALUES(@p, @c, @d, -@n) " +
                "ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity - @n, DisplayName = @d;";
            updStock.Parameters.AddWithValue("@p", activeProject);
            updStock.Parameters.AddWithValue("@n", count);
            updStock.Parameters.AddWithValue("@c", commodity);
            updStock.Parameters.AddWithValue("@d", displayName);
            updStock.ExecuteNonQuery();

            // 每日提交量（今日任务）：按本地日期累加
            using var updDaily = txn.Connection!.CreateCommand();
            updDaily.CommandText =
                "INSERT INTO DailySubmissions(Date, Amount) VALUES(@d, @n) " +
                "ON CONFLICT(Date) DO UPDATE SET Amount = Amount + @n;";
            updDaily.Parameters.AddWithValue("@d", date.ToString("yyyy-MM-dd"));
            updDaily.Parameters.AddWithValue("@n", count);
            updDaily.ExecuteNonQuery();

            // 完成判断（按勾选站点总需求，与进度条/表格一致）：本次提交使「已提交」跨过 100%。
            // 只看提交进度——购买已满不影响；跨过门槛仅触发一次（此后不再跨过）。
            long projRequired = 0, projSubmitted = 0;
            using (var q = txn.Connection!.CreateCommand())
            {
                q.CommandText =
                    "SELECT COALESCE((SELECT SUM(d.Required) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0), " +
                    "COALESCE((SELECT SUM(d.Submitted) FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
                    "WHERE s.ProjectId=@p AND s.IsSelected=1 AND d.Commodity=@c), 0);";
                q.Parameters.AddWithValue("@c", commodity);
                q.Parameters.AddWithValue("@p", activeProject);
                using var r = q.ExecuteReader();
                if (r.Read())
                {
                    projRequired = r.GetInt64(0);
                    projSubmitted = r.GetInt64(1); // 已含本次（事务内先于本站点 UPDATE）
                }
            }
            submitCompleted = projRequired > 0 && projSubmitted - count < projRequired &&
                              projSubmitted >= projRequired;

            // 交易历史（重启恢复悬浮窗站点/连续购买序列）
            using var hist = txn.Connection!.CreateCommand();
            hist.CommandText =
                "INSERT INTO TradeHistory(Timestamp, Kind, Commodity, DisplayName, Count, SystemName, StationName) " +
                "VALUES(@ts, 'submit', @c, @d, @n, @sys, @st);";
            hist.Parameters.AddWithValue("@ts", DateTimeOffset.UtcNow.ToString("o"));
            hist.Parameters.AddWithValue("@c", commodity);
            hist.Parameters.AddWithValue("@d", displayName);
            hist.Parameters.AddWithValue("@n", count);
            hist.Parameters.AddWithValue("@sys", system);
            hist.Parameters.AddWithValue("@st", stationName);
            hist.ExecuteNonQuery();
            return true;
        });

        if (matched)
        {
            var note = backfilled > 0 ? $"，自动补记购买 {backfilled}" : "";
            Info?.Invoke($"{verb} {displayName} ×{count} → {stationName} " +
                         $"（进度 {submitted + count}/{required}{note}）");
            DataChanged?.Invoke();
            SubmissionRecorded?.Invoke(commodity, submitCompleted);
        }
    }

    private static long GetActiveProjectId(Microsoft.Data.Sqlite.SqliteTransaction txn)
    {
        using var cmd = txn.Connection!.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key='activeProjectId';";
        var v = cmd.ExecuteScalar() as string;
        return long.TryParse(v, out var id) ? id : 0;
    }

    private static bool CommodityInProject(Microsoft.Data.Sqlite.SqliteTransaction txn,
        long projectId, string commodity)
    {
        using var cmd = txn.Connection!.CreateCommand();
        cmd.CommandText =
            "SELECT EXISTS(SELECT 1 FROM StationDemands d JOIN Stations s ON s.Id=d.StationId " +
            "WHERE s.ProjectId=@p AND d.Commodity=@c);";
        cmd.Parameters.AddWithValue("@p", projectId);
        cmd.Parameters.AddWithValue("@c", commodity);
        return (long)(cmd.ExecuteScalar() ?? 0L) == 1L;
    }
}

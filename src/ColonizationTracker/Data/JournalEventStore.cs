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

    public void Handle(ParsedJournalEvent ev)
    {
        switch (ev.Kind)
        {
            case JournalEventKind.Docked:
                _dockedKey = $"{ev.StarSystem}{KeySep}{ev.StationName}";
                Info?.Invoke($"停靠 {ev.StarSystem}/{ev.StationName}");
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

        var filter = _db.ReadSettings().FilterMarketBuyToProject;

        _db.InTransaction(txn =>
        {
            var activeProject = GetActiveProjectId(txn);

            if (filter)
            {
                if (activeProject == 0)
                {
                    Warning?.Invoke($"购买 {display} ×{count} 已忽略（未激活工程）");
                    return 0;
                }
                if (!CommodityInProject(txn, activeProject, commodity))
                {
                    Warning?.Invoke($"购买 {display} ×{count} 已忽略（不在当前工程清单中）");
                    return 0;
                }
            }

            using var upsert = txn.Connection!.CreateCommand();
            upsert.CommandText =
                "INSERT INTO StockItems(Commodity, DisplayName, Quantity) VALUES(@c, @d, @n) " +
                "ON CONFLICT(Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity, " +
                "DisplayName = excluded.DisplayName;";
            upsert.Parameters.AddWithValue("@c", commodity);
            upsert.Parameters.AddWithValue("@d", display);
            upsert.Parameters.AddWithValue("@n", count);
            upsert.ExecuteNonQuery();
            return 0;
        });

        Info?.Invoke($"购买 {display} ×{count} → 库存池");
        DataChanged?.Invoke();
    }

    /// <summary>提交/卖出记账：严格校验停靠位置匹配激活工程站点、且该站需求清单含该商品，
    /// 事务内原子执行「站点已提交 +n」「全局库存 -n」「每日提交量 +n」。
    /// MarketSell 与 ColonisationContribution 共用（verb 仅用于提示文案）。</summary>
    private void SubmitCommodity(string? commodity, string? display, long count, string verb, DateTime date)
    {
        if (commodity is null) return; // 解析层保证非空，防御处理
        var displayName = display ?? commodity;
        if (count <= 0) return; // 数量异常（0/负）忽略

        var docked = _dockedKey;
        if (docked is null)
        {
            Warning?.Invoke($"{verb} {displayName} ×{count} 已忽略（未确认停靠位置）");
            return;
        }

        var sep = docked.IndexOf(KeySep);
        var system = docked[..sep];
        var stationName = docked[(sep + 1)..];

        long demandId = 0, required = 0, submitted = 0;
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

            // 原子更新：站点进度增加 + 全局库存扣减
            using var updDemand = txn.Connection!.CreateCommand();
            updDemand.CommandText =
                "UPDATE StationDemands SET Submitted = Submitted + @n WHERE Id=@id;";
            updDemand.Parameters.AddWithValue("@n", count);
            updDemand.Parameters.AddWithValue("@id", demandId);
            updDemand.ExecuteNonQuery();

            // 库存池正常扣减（允许为负：负值 = 日志缺失买入、玩家直接用自己的库存提交的透支量）。
            // 无记录时插入负值，保证「欠购 = 需求 - 已提交 - 可用持仓」计算正确。
            using var updStock = txn.Connection!.CreateCommand();
            updStock.CommandText =
                "INSERT INTO StockItems(Commodity, DisplayName, Quantity) VALUES(@c, @d, -@n) " +
                "ON CONFLICT(Commodity) DO UPDATE SET Quantity = Quantity - @n, DisplayName = @d;";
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
            return true;
        });

        if (matched)
        {
            Info?.Invoke($"{verb} {displayName} ×{count} → {stationName} " +
                         $"（进度 {submitted + count}/{required}）");
            DataChanged?.Invoke();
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

using ColonizationTracker.Data;
using Microsoft.Data.Sqlite;

namespace ColonizationTracker.Services;

/// <summary>聚合查询：勾选站点的合并材料清单 + 看板统计。</summary>
public sealed class AggregationService
{
    private readonly DatabaseService _db;
    private readonly Func<DateTime> _now;

    public AggregationService(DatabaseService db, Func<DateTime>? now = null)
    {
        _db = db;
        _now = now ?? (() => DateTime.Today);
    }

    /// <summary>勾选站点的合并材料行；Required&gt;0 的行才参与（需求为 0 视为无效行）。
    /// 库存按归属读取：归属模式（默认）只看当前工程（ProjectId=@p 或 0 全局兜底），
    /// 合并模式看全部。标量子查询求和避免合并模式下一对多翻行。</summary>
    public List<MaterialRow> GetMaterialRows(long projectId)
    {
        if (projectId == 0) return [];

        var stockCond = _db.ReadSettings().StockIsolated
            ? " AND (ProjectId=@p OR ProjectId=0)"
            : "";
        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"""
            SELECT a.Commodity, a.DisplayName, a.Required, a.Submitted,
                   COALESCE((SELECT SUM(Quantity) FROM StockItems
                             WHERE Commodity = a.Commodity{stockCond}), 0)
            FROM (
                SELECT d.Commodity, MAX(d.DisplayName) AS DisplayName,
                       SUM(d.Required) AS Required, SUM(d.Submitted) AS Submitted
                FROM StationDemands d
                JOIN Stations s ON s.Id = d.StationId
                WHERE s.ProjectId = @p AND s.IsSelected = 1 AND d.Required > 0
                GROUP BY d.Commodity
            ) a
            ORDER BY a.Required DESC, a.DisplayName;
            """;
        cmd.Parameters.AddWithValue("@p", projectId);

        var rows = new List<MaterialRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var required = reader.GetInt64(2);
            var submitted = reader.GetInt64(3);
            var purchased = reader.GetInt64(4); // 全局净持仓（可为负：日志缺失买入的透支量）
            var remaining = required - submitted;
            // 欠购 = 需求 - 已提交 - 可用持仓（正持仓部分）；透支（负持仓）不计入可用
            var shortfall = Math.Max(0, required - submitted - Math.Max(0, purchased));
            var progress = required > 0 ? (double)submitted / required : 0.0;
            var display = reader.GetString(1);
            // 精确购买量 = 可用持仓 + 已提交（提交自动补购买后净持仓恒非负；历史透支归零兜底）
            var purchasedTotal = Math.Max(0, purchased) + submitted;
            var purchasedProgress = required > 0 ? Math.Min(1.0, (double)purchasedTotal / required) : 0.0;

            rows.Add(new MaterialRow(
                Index: 0,
                Commodity: reader.GetString(0),
                DisplayName: display,
                Required: required,
                Purchased: purchased,
                PurchasedDisplay: purchasedTotal,
                Submitted: submitted,
                Remaining: remaining,
                Shortfall: shortfall,
                Progress: progress,
                PurchasedProgress: purchasedProgress,
                ProgressText: $"{progress * 100:0}%",
                PurchasedIsNegative: purchased < 0));
        }

        for (int i = 0; i < rows.Count; i++)
            rows[i] = rows[i] with { Index = i + 1 };
        return rows;
    }

    /// <summary>
    /// 单个站点的购买辅助行（通知/悬浮窗数据源，勿与 GetMaterialRows 混淆）：
    /// 该站需求 × 全局库存池，欠购 = max(0, Required - Submitted - max(0, 库存))，
    /// 已购买 = max(0, 库存) + 该站已提交。排序：最近购买过的材料在前（按最近购买
    /// 时间，TradeHistory.Id 单调递增），从未购买过的按欠购数量降序；maxRows &gt; 0 时
    /// 截断（悬浮窗最多 5 条，买够即欠购=0 自然消失）。方法名独立避免与
    /// GetMaterialRows(long) 的重载歧义。
    /// </summary>
    public List<StationBuyRow> GetStationShortfalls(long stationId, int maxRows = 0)
    {
        var repo = new ProjectRepository(_db);
        // 库存按归属读取（站 → 工程；隔离开关决定范围）
        var isolated = _db.ReadSettings().StockIsolated;
        var stock = repo.GetAllStock(repo.GetStationProjectId(stationId), isolated)
            .ToDictionary(s => s.Commodity, s => s.Quantity);

        // 每个商品最近一次购买记录（TradeHistory.Id 单调递增，MAX(Id) 即最近）
        var lastBuyId = new Dictionary<string, long>();
        using (var conn = _db.OpenReader())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT Commodity, MAX(Id) FROM TradeHistory WHERE Kind='buy' GROUP BY Commodity;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) lastBuyId[r.GetString(0)] = r.GetInt64(1);
        }

        var rows = new List<StationBuyRow>();
        foreach (var d in repo.GetDemands(stationId))
        {
            if (d.Required <= 0) continue; // 需求为 0 视为无效行
            var qty = stock.GetValueOrDefault(d.Commodity);
            var purchased = Math.Max(0, qty) + d.Submitted;
            var shortfall = Math.Max(0, d.Required - d.Submitted - Math.Max(0, qty));
            rows.Add(new StationBuyRow(d.Commodity, d.DisplayName, d.Required, d.Submitted,
                purchased, shortfall));
        }

        var ordered = rows
            .OrderByDescending(r => lastBuyId.GetValueOrDefault(r.Commodity, 0)) // 购买过的在前
            .ThenByDescending(r => r.Shortfall) // 无购买记录的按欠购量降序
            .ToList();
        return maxRows > 0 ? ordered.Take(maxRows).ToList() : ordered;
    }

    /// <summary>
    /// 悬浮窗优先级清单（勾选站点合并欠购，不依赖停靠状态）。优先级：
    /// 1 在当前站（停靠/最近交易站）交易过的物品 &gt; 2 当前站可交易的物品（该站需求清单）
    /// &gt; 3 最近交易过且仍欠购的物品 &gt; 4 未购买的物品；同级按欠购量降序；
    /// <summary>
    /// 悬浮窗分组欠购清单（勾选站点合并，不依赖停靠状态）。避免站名误导：
    /// - 组 1（Label=null，直接列于标题「欠购清单 · 本站」下）：本站相关的商品——
    ///   本站需求清单（着陆工程站时的自身需求）∪ 本站购买记录证明「确认有售」的商品，
    ///   购买过的按最近购买时间在前，其余按欠购量——标题写了哪个站，下面就是与该站
    ///   确实相关的（该站要的 / 该站有卖的）；
    /// - 组 2（Label=「其它站需求」，分割线分隔）：其余欠购商品（其它勾选站点需求），
    ///   按欠购量降序。
    /// 无组 1 时只返回单组，悬浮窗标题不带站名。每组最多 maxRows 条。
    /// </summary>
    public List<ShortfallGroup> GetShortfallGroups(long projectId,
        string system, string station, int maxRows)
    {
        var candidates = GetMaterialRows(projectId).Where(r => r.Shortfall > 0).ToList();
        if (candidates.Count == 0) return [];

        // 本站购买过的商品 = 出售证明（玩家买过 → 该站确实有卖），按最近购买时间降序
        var stationBuyOrder = new List<string>();
        var stationBuySet = new HashSet<string>();
        using (var conn = _db.OpenReader())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT Commodity FROM TradeHistory WHERE Kind='buy' " +
                "AND SystemName=@s AND StationName=@st ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("@s", system);
            cmd.Parameters.AddWithValue("@st", station);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var c = r.GetString(0);
                if (stationBuySet.Add(c)) stationBuyOrder.Add(c); // 去重保序（最近在前）
            }
        }

        // 本站需求清单（着陆站属于工程时才有——工程站自身的需求也是「本站相关」）
        var stationDemandSet = new HashSet<string>();
        var repo = new ProjectRepository(_db);
        var dockedStationId = repo.GetStations(projectId)
            .FirstOrDefault(s => s.Name == station && s.SystemName == system)?.Id ?? 0;
        if (dockedStationId != 0)
            stationDemandSet = repo.GetDemands(dockedStationId)
                .Select(d => d.Commodity).ToHashSet();

        StationBuyRow ToRow(MaterialRow x) => new(x.Commodity, x.DisplayName, x.Required,
            x.Submitted, x.PurchasedDisplay, x.Shortfall);

        // 组 1：本站需求 ∪ 本站购买过的候选；购买过的按最近购买在前，其余按欠购量
        int BuyRank(MaterialRow r)
        {
            var i = stationBuyOrder.IndexOf(r.Commodity);
            return i < 0 ? int.MaxValue : i;
        }
        var stationRows = candidates
            .Where(r => stationDemandSet.Contains(r.Commodity) || stationBuySet.Contains(r.Commodity))
            .OrderBy(BuyRank)
            .ThenByDescending(r => r.Shortfall)
            .Take(maxRows)
            .Select(ToRow)
            .ToList();
        var stationSet = stationRows.Select(r => r.Commodity).ToHashSet();

        var otherRows = candidates
            .Where(r => !stationSet.Contains(r.Commodity))
            .OrderByDescending(r => r.Shortfall)
            .Take(maxRows)
            .Select(ToRow)
            .ToList();

        var groups = new List<ShortfallGroup>();
        if (stationRows.Count > 0) groups.Add(new ShortfallGroup(null, stationRows));
        if (otherRows.Count > 0) groups.Add(new ShortfallGroup("其它站需求", otherRows));
        return groups;
    }

    /// <summary>看板统计：基于勾选站点数据 + 全局设置。</summary>
    public DashboardData GetDashboard(long projectId, long cargoCapacity)
    {
        var rows = GetMaterialRows(projectId);
        var totalRequired = rows.Sum(r => r.Required);
        var totalSubmitted = rows.Sum(r => r.Submitted);
        var totalPurchased = rows.Sum(r => r.PurchasedDisplay);
        var totalPurchasedRemaining = Math.Max(0, totalRequired - totalPurchased);
        var totalRemaining = totalRequired - totalSubmitted;

        int? daysLeft = null;
        using (var conn = _db.OpenReader())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Deadline FROM Projects WHERE Id=@p;";
            cmd.Parameters.AddWithValue("@p", projectId);
            var deadline = cmd.ExecuteScalar() as string;
            if (DateTime.TryParseExact(deadline, "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var d))
            {
                daysLeft = (int)(d.Date - _now().Date).TotalDays;
            }
        }

        var trips = cargoCapacity > 0 ? CeilDiv(totalRemaining, cargoCapacity) : -1;
        long tripsPerDay = -1, tonsPerDay = -1;
        if (totalRemaining <= 0)
        {
            tripsPerDay = 0; // 已全部完成
            tonsPerDay = 0;
        }
        else if (daysLeft is > 0)
        {
            tripsPerDay = CeilDiv(trips, daysLeft.Value);
            tonsPerDay = CeilDiv(totalRemaining, daysLeft.Value);
        }

        var urgent = (daysLeft is not null && daysLeft <= 7) || tonsPerDay > 500;

        // 今日已提交（按本地日期）
        long todaySubmitted = 0;
        using (var conn2 = _db.OpenReader())
        using (var cmd2 = conn2.CreateCommand())
        {
            cmd2.CommandText = "SELECT Amount FROM DailySubmissions WHERE Date=@d;";
            cmd2.Parameters.AddWithValue("@d", _now().ToString("yyyy-MM-dd"));
            todaySubmitted = (cmd2.ExecuteScalar() as long?) ?? 0;
        }

        var totalProgress = totalRequired > 0
            ? Math.Clamp((double)totalSubmitted / totalRequired * 100.0, 0, 100)
            : 0.0;

        return new DashboardData(
            MaterialCount: rows.Count,
            TotalRequired: totalRequired,
            TotalSubmitted: totalSubmitted,
            TotalPurchased: totalPurchased,
            TotalPurchasedRemaining: totalPurchasedRemaining,
            TotalRemaining: totalRemaining,
            TripsRemaining: trips,
            DaysLeft: daysLeft,
            TripsPerDay: tripsPerDay,
            TonsPerDay: tonsPerDay,
            TodaySubmitted: todaySubmitted,
            TotalProgress: totalProgress,
            IsUrgent: urgent);
    }

    private static long CeilDiv(long a, long b) =>
        b <= 0 || a < 0 ? -1 : a <= 0 ? 0 : (a + b - 1) / b;
}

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

    /// <summary>勾选站点的合并材料行；Required&gt;0 的行才参与（需求为 0 视为无效行）。</summary>
    public List<MaterialRow> GetMaterialRows(long projectId)
    {
        if (projectId == 0) return [];

        using var conn = _db.OpenReader();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT a.Commodity, a.DisplayName, a.Required, a.Submitted,
                   COALESCE(si.Quantity, 0)
            FROM (
                SELECT d.Commodity, MAX(d.DisplayName) AS DisplayName,
                       SUM(d.Required) AS Required, SUM(d.Submitted) AS Submitted
                FROM StationDemands d
                JOIN Stations s ON s.Id = d.StationId
                WHERE s.ProjectId = @p AND s.IsSelected = 1 AND d.Required > 0
                GROUP BY d.Commodity
            ) a
            LEFT JOIN StockItems si ON si.Commodity = a.Commodity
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

            rows.Add(new MaterialRow(
                Index: 0,
                Commodity: reader.GetString(0),
                DisplayName: display,
                Required: required,
                Purchased: purchased,
                PurchasedDisplay: Math.Max(purchased, submitted), // 净归零/透支时并入提交量
                Submitted: submitted,
                Remaining: remaining,
                Shortfall: shortfall,
                Progress: progress,
                ProgressText: $"{progress * 100:0}%",
                PurchasedIsNegative: purchased < 0));
        }

        for (int i = 0; i < rows.Count; i++)
            rows[i] = rows[i] with { Index = i + 1 };
        return rows;
    }

    /// <summary>看板统计：基于勾选站点数据 + 全局设置。</summary>
    public DashboardData GetDashboard(long projectId, long cargoCapacity)
    {
        var rows = GetMaterialRows(projectId);
        var totalRequired = rows.Sum(r => r.Required);
        var totalSubmitted = rows.Sum(r => r.Submitted);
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

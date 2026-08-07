namespace ColonizationTracker.Services;

/// <summary>中部表格的一行：勾选站点的合并材料数据（不可变，刷新时整体替换）。</summary>
public sealed record MaterialRow(
    int Index,
    string Commodity,        // 归一化 key
    string DisplayName,
    long Required,           // 选中站点需求总和
    long Purchased,          // 全局库存池净持仓（可为负：日志缺失买入的透支量，内部计算用）
    long PurchasedDisplay,   // 展示值 = max(净持仓, 已提交)：购买后提交使净持仓归零时仍显示购买量；
                             // 透支时显示提交量（库存也是买来的，并入购买数）
    long Submitted,          // 选中站点已提交总和
    long Remaining,          // Required - Submitted（剩余提交）
    long Shortfall,          // max(0, Required - Submitted - 可用持仓)（欠购）
    double Progress,         // 0..1
    string ProgressText,     // 如 "35%"
    bool PurchasedIsNegative); // 持仓为负（透支）时 UI 红色提示

/// <summary>右侧看板统计数据。</summary>
public sealed record DashboardData(
    int MaterialCount,
    long TotalRequired,
    long TotalSubmitted,
    long TotalRemaining,
    long TripsRemaining,     // ceil(剩余/运力)；运力<=0 或无需搬运时为 -1
    int? DaysLeft,           // 截止日期-今天；无截止日期为 null
    long TripsPerDay,        // ceil(趟数/天数)；DaysLeft<=0 为 -1
    long TonsPerDay,         // ceil(吨数/天数)；DaysLeft<=0 为 -1
    long TodaySubmitted,     // 今日已提交吨数（DailySubmissions 当日累计）
    double TotalProgress,    // 总进度 0..100（总提交/总需求）；无需求时为 0
    bool IsUrgent);          // 时间紧张或每日运量超阈值 → 红色告警

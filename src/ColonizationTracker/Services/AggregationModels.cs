namespace ColonizationTracker.Services;

/// <summary>中部表格的一行：勾选站点的合并材料数据（不可变，刷新时整体替换）。</summary>
public sealed record MaterialRow(
    int Index,
    string Commodity,        // 归一化 key
    string DisplayName,
    long Required,           // 选中站点需求总和
    long Purchased,          // 全局库存池净持仓（可为负：历史透支量，内部计算用）
    long PurchasedDisplay,   // 展示值 = max(0, 净持仓) + 已提交（精确购买量；净负时并入提交量兜底）
    long Submitted,          // 选中站点已提交总和
    long Remaining,          // Required - Submitted（剩余提交）
    long Shortfall,          // max(0, Required - Submitted - 可用持仓)（欠购）
    double Progress,         // 0..1 已提交/需求（进度条蓝色段）
    double PurchasedProgress, // 0..1 已购买/需求（进度条黄色段，min(1, 可多买)）
    string ProgressText,     // 如 "35%"
    bool PurchasedIsNegative); // 持仓为负（历史透支）时 UI 红色提示

/// <summary>单个站点的购买辅助行（通知/悬浮窗）：需求 × 全局库存池组合。</summary>
public sealed record StationBuyRow(
    string Commodity,        // 归一化 key
    string DisplayName,
    long Required,           // 该站需求
    long Submitted,          // 该站已提交
    long Purchased,          // 已购买 = max(0, 全局库存) + 该站已提交
    long Shortfall);         // 欠购 = max(0, Required - Submitted - max(0, 全局库存))

/// <summary>悬浮窗分组：Label 为 null 时直接列于标题下（本站确认出售的商品）；
/// 非 null 时以分割线 + 文本分隔（如「其它站需求」），避免站名误导。</summary>
public sealed record ShortfallGroup(string? Label, List<StationBuyRow> Rows);

/// <summary>右侧看板统计数据。</summary>
public sealed record DashboardData(
    int MaterialCount,
    long TotalRequired,
    long TotalSubmitted,
    long TotalPurchased,     // 已购买总数 = Σ(已购买)（与表格「已购买」列同语义）
    long TotalPurchasedRemaining, // 剩余购买 = max(0, 总需求 - 已购买总数)（先买后交）
    long TotalRemaining,
    long TripsRemaining,     // ceil(剩余/运力)；运力<=0 或无需搬运时为 -1
    int? DaysLeft,           // 截止日期-今天；无截止日期为 null
    long TripsPerDay,        // ceil(趟数/天数)；DaysLeft<=0 为 -1
    long TonsPerDay,         // ceil(吨数/天数)；DaysLeft<=0 为 -1
    long TodaySubmitted,     // 今日已提交吨数（DailySubmissions 当日累计）
    double TotalProgress,    // 总进度 0..100（总提交/总需求）；无需求时为 0
    bool IsUrgent);          // 时间紧张或每日运量超阈值 → 红色告警

using System.IO;

namespace ColonizationTracker.Models;

/// <summary>应用全局设置（持久化于 Settings 表）。</summary>
public sealed class AppSettings
{
    /// <summary>ED Journal 日志目录。</summary>
    public string JournalDirectory { get; set; } = DefaultJournalDirectory;

    /// <summary>飞船单趟货运量（吨）。</summary>
    public long CargoCapacity { get; set; } = 720;

    /// <summary>MarketBuy 仅记录存在于当前激活工程清单中的商品（默认开启，减少无关数据）。</summary>
    public bool FilterMarketBuyToProject { get; set; } = true;

    /// <summary>库存归属购买时的勾选工程（默认开启；关闭则跨工程合并）。</summary>
    public bool StockIsolated { get; set; } = true;

    /// <summary>悬浮窗（本站欠购清单；默认开启，可在设置中关闭）。</summary>
    public bool FloatOverlayEnabled { get; set; } = true;

    /// <summary>悬浮窗锁定（锁定后鼠标穿透不可交互，仅可在设置中解锁；默认锁定）。</summary>
    public bool FloatOverlayLocked { get; set; } = true;

    /// <summary>悬浮窗位置（拖动后持久化；NaN = 未设置，使用默认右缘顶部）。</summary>
    public double FloatOverlayX { get; set; } = double.NaN;
    public double FloatOverlayY { get; set; } = double.NaN;

    /// <summary>实时日志刷新合并间隔（毫秒）。</summary>
    public int UIRefreshIntervalMs { get; set; } = 400;

    public static string DefaultJournalDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Saved Games", "Frontier Developments", "Elite Dangerous");

    public static string DefaultDbPath =>
        Path.Combine(AppContext.BaseDirectory, "colonization.db");
}

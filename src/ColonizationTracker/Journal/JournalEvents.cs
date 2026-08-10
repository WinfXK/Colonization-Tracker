namespace ColonizationTracker.Journal;

/// <summary>日志监听器关注的事件类型。</summary>
public enum JournalEventKind
{
    /// <summary>其他事件，忽略。</summary>
    Other,
    Docked,
    Location,
    FSDJump,
    MarketBuy,
    MarketSell,
    /// <summary>殖民地建设贡献（殖民船菜单提交材料）。</summary>
    ColonisationContribution,
    /// <summary>停靠后市场数据就绪（无商品清单，仅作触发信号；裸 MarketID 事件不算）。</summary>
    Market,
}

/// <summary>ColonisationContribution 中的单项贡献（一次可贡献多种材料）。</summary>
public sealed record Contribution(string CommodityKey, string DisplayName, long Amount);

/// <summary>从一条 Journal JSON 行解析出的业务事件。</summary>
public sealed class ParsedJournalEvent
{
    public JournalEventKind Kind { get; init; }
    /// <summary>原始事件名（如 "MarketBuy"）。</summary>
    public string EventName { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>Docked/Location 事件的停靠站名。</summary>
    public string? StationName { get; init; }

    /// <summary>Docked/Location/FSDJump 事件的星系名。</summary>
    public string? StarSystem { get; init; }

    /// <summary>交易商品的归一化 key（小写去空白），非交易事件为 null。</summary>
    public string? CommodityKey { get; init; }

    /// <summary>商品显示名（Type_Localised，缺失时回退），非交易事件为 null。</summary>
    public string? DisplayName { get; init; }

    /// <summary>交易数量（Count），非交易事件为 0。</summary>
    public long Count { get; init; }

    /// <summary>ColonisationContribution 的贡献列表，非贡献事件为 null。</summary>
    public List<Contribution>? Contributions { get; init; }
}

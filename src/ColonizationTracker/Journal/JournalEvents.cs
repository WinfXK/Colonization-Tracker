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
}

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
}

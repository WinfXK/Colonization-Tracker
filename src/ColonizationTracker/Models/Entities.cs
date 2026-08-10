namespace ColonizationTracker.Models;

/// <summary>工程：一个星系拓荒计划或大型社区目标。</summary>
public sealed class Project
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>目标完成日期 "yyyy-MM-dd"，可为 null（未设定）。</summary>
    public string? Deadline { get; set; }

    public override string ToString() => Name; // 兜底显示（如 ToolTip 等直接渲染对象的场景）
}

/// <summary>站点：隶属于某个工程的具体空间站/地面站。</summary>
public sealed class Station
{
    public long Id { get; set; }
    public long ProjectId { get; set; }
    /// <summary>真实站名：日志匹配键（StationName 精确匹配），不可省略。</summary>
    public string Name { get; set; } = "";
    public string SystemName { get; set; } = "";
    /// <summary>显示别名（可选）：长站名记不住时用短名显示，日志匹配仍用 Name。</summary>
    public string? Alias { get; set; }
    /// <summary>位置描述（可选）：如 "5 A" = 第五行星的第一颗卫星。</summary>
    public string? Description { get; set; }
    /// <summary>UI 勾选状态：是否参与当前统计聚合。</summary>
    public bool IsSelected { get; set; }

    /// <summary>显示名：别名优先，无别名用真实站名。</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias!;

    public override string ToString() => DisplayName; // 兜底显示
}

/// <summary>站点需求清单：某站点对某商品的建站材料需求与交付进度。</summary>
public sealed class StationDemand
{
    public long Id { get; set; }
    public long StationId { get; set; }
    /// <summary>归一化商品 key（trim + 小写 + 去空白，如 "CMM Composite" → "cmmcomposite"）。</summary>
    public string Commodity { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long Required { get; set; }
    public long Submitted { get; set; }
}

/// <summary>全局库存池：玩家当前已购买但尚未提交的商品持仓。</summary>
public sealed class StockItem
{
    public long Id { get; set; }
    public string Commodity { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long Quantity { get; set; }
}

/// <summary>交易历史：每次成功购买/提交的记录（重启后恢复悬浮窗与连续购买序列用）。</summary>
public sealed class TradeRecord
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    /// <summary>"buy" / "submit"。</summary>
    public string Kind { get; set; } = "";
    public string Commodity { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long Count { get; set; }
    public string SystemName { get; set; } = "";
    public string StationName { get; set; } = "";
}

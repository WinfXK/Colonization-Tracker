namespace ColonizationTracker.Simulator;

/// <summary>场景中的一步：一条日志行；Rotate=true 表示写完后轮转到新日志文件。</summary>
public sealed record Step(string Json, bool Rotate = false);

/// <summary>伪造 ED Journal 日志的预设场景。</summary>
public static class Scenarios
{
    /// <summary>
    /// 完整物流场景（配合应用中的「Kereb / Kereb Prospect」工程）：
    /// 目标站买入 → 目标站提交（ColonisationContribution）→ 离开 → 非目标站贡献（应被忽略）→
    /// 返回提交 → 轮转文件继续。目标站为殖民船（站名带 $EXT_PANEL_ColonisationShip; 前缀）。
    /// </summary>
    public static IReadOnlyList<Step> Full(string system, string station)
    {
        var t = 0;
        string Ts() => DateTime.UtcNow.AddSeconds(t += 5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

        string dock(string stationName, string systemName, bool colonyShip = false) =>
            $$"""{"timestamp":"{{Ts()}}","event":"Docked","StationName":"{{(colonyShip ? "$EXT_PANEL_ColonisationShip; " : "")}}{{stationName}}","StarSystem":"{{systemName}}","StationType":"Orbis"}""";
        string fsd(string systemName) =>
            $$"""{"timestamp":"{{Ts()}}","event":"FSDJump","StarSystem":"{{systemName}}","JumpDist":12.3}""";
        string buy(string type, string local, long count) =>
            $$"""{"timestamp":"{{Ts()}}","event":"MarketBuy","MarketID":128666762,"Type":"{{type}}","Type_Localised":"{{local}}","Count":{{count}},"BuyPrice":2100,"TotalCost":{{count * 2100}}}""";
        string contribute(string type, string local, long amount) =>
            $$"""{"timestamp":"{{Ts()}}","event":"ColonisationContribution","MarketID":128666762,"Contributions":[{"Name":"${{Pascal(type)}}_name;","Name_Localised":"{{local}}","Amount":{{amount}}}]}""";

        return
        [
            // 1. 停靠目标站（殖民船，站名带前缀）
            new(dock(station, system, colonyShip: true)),
            // 2. 购买材料（清单内商品，应全部入库存池）
            new(buy("steel", "Steel", 500)),
            new(buy("titanium", "Titanium", 200)),
            new(buy("aluminium", "Aluminium", 300)),
            new(buy("water", "Water", 100)),
            // 3. 目标站提交（应记录提交并扣库存）
            new(contribute("steel", "Steel", 100)),
            // 4. 未购买过的商品直接提交（自带材料交付：记录提交，库存无记录不扣）
            new(contribute("cmmcomposite", "CMM Composite", 50)),
            // 5. 离开目标站 → 非目标站贡献（应被忽略并警告）
            new(fsd("Hors"), true),
            new(dock("Beagle Landing", "Hors")),
            new(contribute("steel", "Steel", 100)),
            // 6. 返回目标站继续提交
            new(fsd(system)),
            new(dock(station, system, colonyShip: true)),
            new(contribute("steel", "Steel", 100)),
            // 7. 轮转：写入新日志文件后继续
            new(buy("steel", "Steel", 200), true),
            new(contribute("steel", "Steel", 50)),
            // 8. 清单外商品（gold）买入：过滤开启时忽略
            new(buy("gold", "Gold", 30)),
            new(contribute("aluminium", "Aluminium", 80)),
        ];
    }

    /// <summary>首字母大写（模拟 "$Steel_name;" 的内部名）。</summary>
    private static string Pascal(string s) =>
        s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>
    /// 追读场景：生成两个历史文件（.01 完整、.02 已有内容）后退出。
    /// 用于验证：应用首次启动只处理最新文件，已处理内容重启不翻倍。
    /// </summary>
    public static IReadOnlyList<Step> CatchUp(string system, string station)
    {
        var t = 0;
        string Ts() => DateTime.UtcNow.AddSeconds(t += 5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        string buy(string type, string local, long count) =>
            $$"""{"timestamp":"{{Ts()}}","event":"MarketBuy","Type":"{{type}}","Type_Localised":"{{local}}","Count":{{count}}}""";

        return
        [
            new(buy("steel", "Steel", 300)),  // 历史文件 .01 开头
            new(buy("titanium", "Titanium", 100), true), // 轮转到 .02
            new(buy("steel", "Steel", 200)),  // .02 已有内容（应用离线期间写入）
        ];
    }

    /// <summary>位置噪声：仅 Docked/FSDJump 交替，不产生任何数据变化（观察 UI 刷新用）。</summary>
    public static IReadOnlyList<Step> LoopNoise(string system, string station)
    {
        var t = 0;
        string Ts() => DateTime.UtcNow.AddSeconds(t += 5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        return
        [
            new($$"""{"timestamp":"{{Ts()}}","event":"Docked","StationName":"{{station}}","StarSystem":"{{system}}"}"""),
            new($$"""{"timestamp":"{{Ts()}}","event":"FSDJump","StarSystem":"{{system}}"}"""),
            new($$"""{"timestamp":"{{Ts()}}","event":"FSDJump","StarSystem":"Other"}"""),
            new($$"""{"timestamp":"{{Ts()}}","event":"Docked","StationName":"Waypoint","StarSystem":"Other"}"""),
            new($$"""{"timestamp":"{{Ts()}}","event":"FSDJump","StarSystem":"{{system}}"}"""),
            new($$"""{"timestamp":"{{Ts()}}","event":"Docked","StationName":"{{station}}","StarSystem":"{{system}}"}"""),
        ];
    }
}

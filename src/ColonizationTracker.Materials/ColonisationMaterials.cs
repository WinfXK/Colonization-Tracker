namespace ColonizationTracker.Materials;

/// <summary>
/// 殖民建站标准材料集（19 种，与游戏建站清单/Simulator 模板一致）。
/// 用于从星系全量站点列表中甄别「殖民站」：普通站（Outpost/Starport 等）
/// 的 station-construction 页展示的是站升级/杂项建设需求（混合材料），
/// 非殖民建材——2026-08 真实抓取确认：殖民站 depot 表恰好是这 19 种。
/// </summary>
public static class ColonisationMaterials
{
    /// <summary>19 种殖民建材显示名（与 Simulator《模拟材料清单》一一对应）。</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "Steel",
        "CMM Composite",
        "Aluminium",
        "Titanium",
        "Liquid oxygen",
        "Water",
        "Ceramic Composites",
        "Polymers",
        "Insulating Membrane",
        "Copper",
        "Superconductors",
        "Food Cartridges",
        "Semiconductors",
        "Computer Components",
        "Fruit and Vegetables",
        "Water Purifiers",
        "Power Generators",
        "Medical Diagnostic Equipment",
        "Non-Lethal Weapons",
    ];

    /// <summary>归一化 key 集合（大小写不敏感，含内部名变体）。</summary>
    private static readonly HashSet<string> Keys = new(
        Names.Select(KeyNormalizer.NormalizeKey), StringComparer.OrdinalIgnoreCase);

    /// <summary>判断材料 key 是否属于殖民建材集。</summary>
    public static bool IsColonisationMaterial(string normalizedKey) =>
        Keys.Contains(normalizedKey);

    /// <summary>
    /// 判断一个 depot 解析结果是否为殖民站：
    /// 名称特征（Construction Site / Colonisation Ship）优先，防误杀数据未导入的殖民站；
    /// 名称无特征时按材料匹配数 ≥ <see cref="ColonisationMatchThreshold"/> 判定。
    /// 2026-08 实测校准：普通站 depot 表与殖民建材大量重叠
    /// （Anotidaishe 22 种含 10 种殖民建材、Kirtley 18 种含 15 种），
    /// 而殖民站固定显示全部 19 种（Fallows Reach 19/19、殖民船 19/19）——阈值须 ≥16。
    /// </summary>
    public static bool IsColonisationStation(string stationName, IReadOnlyDictionary<string, Models.InaraCommodity> commodities)
    {
        var name = stationName.ToLowerInvariant();
        if (name.Contains("construction site") || name.Contains("colonisation ship"))
            return true;

        if (commodities.Count == 0) return false;

        // 解析器字典 key 为页面显示名原文（如 "Liquid oxygen"），先归一化再匹配
        var hits = commodities.Keys.Count(k => IsColonisationMaterial(KeyNormalizer.NormalizeKey(k)));
        return hits >= ColonisationMatchThreshold;
    }

    /// <summary>判定为殖民站所需的最低材料匹配数（19 种中至少 16——真实殖民站固定显示全 19 种）。</summary>
    private const int ColonisationMatchThreshold = 16;
}

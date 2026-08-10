using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>
/// 添加记录（补记）：选记录类型（提交/购买）→ 站点 → 该站清单材料 → 输入数量
/// （趟数 × 运力 或 材料总数）。提交 =「已提交 +N / 库存 -N（不足自动补记购买）」；
/// 购买 =「库存 +N」（记入当前工程）。材料后缀随类型智能显示：提交模式「已交」、
/// 购买模式「已购」（当前工程库存 + 该站已交）。
/// </summary>
public partial class AddRecordDialog : Window
{
    /// <summary>材料行：需求/已交/已购（后缀随记录类型变化）。</summary>
    public sealed class MaterialLine
    {
        public MaterialLine(StationDemand demand, long purchased, bool isBuy)
        {
            Demand = demand;
            Suffix = isBuy ? $" · 已购 {purchased:N0}）" : $" · 已交 {demand.Submitted:N0}）";
        }

        public StationDemand Demand { get; }
        public string DisplayName => Demand.DisplayName;
        public long Required => Demand.Required;
        /// <summary>「已交 X）」或「已购 X）」。</summary>
        public string Suffix { get; }
    }

    private readonly long _cargoCapacity;
    private readonly List<Station> _stations;
    private readonly Func<long, List<StationDemand>> _getDemands;
    private readonly Func<string, long> _getStock;

    public AddRecordDialog(IEnumerable<Station> stations, long cargoCapacity,
        Func<long, List<StationDemand>> getDemands, Func<string, long> getStock)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        _cargoCapacity = cargoCapacity;
        _stations = stations.ToList();
        _getDemands = getDemands;
        _getStock = getStock;
        StationCombo.ItemsSource = _stations;
        if (_stations.Count > 0) StationCombo.SelectedIndex = 0;
        TypeCombo.SelectedIndex = 0; // InitializeComponent 之后设置，避免事件回调访问未创建控件
        ModeCombo.SelectedIndex = 0;
    }

    /// <summary>记录类型：0 = 提交（默认），1 = 购买。</summary>
    public int RecordType => TypeCombo.SelectedIndex == 1 ? 1 : 0;

    /// <summary>确定后的结果：目标站点、商品 key/显示名、追加吨数。</summary>
    public long StationId { get; private set; }
    public string StationName { get; private set; } = "";
    public string CommodityKey { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public long Amount { get; private set; }

    private void OnTypeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // 购买模式：材料不限于「需求 > 0」（可补记任意清单材料），标签同步提示
        if (MaterialLabel is null || MaterialCombo is null) return;
        ReloadMaterials();
    }

    private void OnStationChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        ReloadMaterials();
        RecalcPreview();
    }

    /// <summary>按当前记录类型与站点刷新材料列表：
    /// 提交模式只列需求 &gt; 0 且后缀「已交」；购买模式列全部且后缀「已购」（当前工程库存 + 该站已交）。</summary>
    private void ReloadMaterials()
    {
        var isBuy = RecordType == 1;
        MaterialLabel.Text = isBuy ? "材料（当前工程清单）" : "材料（该站需求清单）";
        if (StationCombo.SelectedItem is not Station st) return;
        var demands = _getDemands(st.Id);
        var filtered = isBuy ? demands : demands.Where(d => d.Required > 0);
        MaterialCombo.ItemsSource = filtered
            .Select(d => new MaterialLine(d,
                Math.Max(0, _getStock(d.Commodity)) + d.Submitted, isBuy))
            .ToList();
        if (MaterialCombo.Items.Count > 0) MaterialCombo.SelectedIndex = 0;
    }

    private void OnInputChanged(object sender, RoutedEventArgs e) => RecalcPreview();

    /// <summary>按当前输入与模式换算实际吨数并更新预览。</summary>
    private void RecalcPreview()
    {
        if (PreviewText is null) return; // InitializeComponent 期间事件回调防御
        if (!long.TryParse(AmountBox.Text.Trim().Replace(",", ""), out var input) || input <= 0)
        {
            Amount = 0;
            PreviewText.Text = "请输入有效数量";
            return;
        }

        Amount = ModeCombo.SelectedIndex == 0 ? input * _cargoCapacity : input;
        PreviewText.Text = ModeCombo.SelectedIndex == 0
            ? $"{input:N0} 趟 × {_cargoCapacity:N0} 吨 = {Amount:N0} 吨"
            : $"{Amount:N0} 吨 ≈ {Math.Ceiling((double)Amount / _cargoCapacity):N0} 趟";
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (StationCombo.SelectedItem is not Station st)
        {
            MessageBox.Show("请先选择站点。", "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MaterialCombo.SelectedItem is not MaterialLine line)
        {
            MessageBox.Show("请选择材料（该站点清单为空）。", "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        RecalcPreview();
        if (Amount <= 0)
        {
            MessageBox.Show("数量无效，请输入大于 0 的整数。", "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StationId = st.Id;
        StationName = st.Name;
        CommodityKey = line.Demand.Commodity;
        DisplayName = line.Demand.DisplayName;
        DialogResult = true;
    }
}

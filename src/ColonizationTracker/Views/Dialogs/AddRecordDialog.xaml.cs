using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>
/// 添加记录（补记提交）：选站点 → 选该站清单材料 → 输入数量
/// （趟数 × 运力 或 材料总数），确定后追加「已提交 +N / 库存 -N」。
/// </summary>
public partial class AddRecordDialog : Window
{
    private readonly long _cargoCapacity;
    private readonly List<Station> _stations;
    private readonly Func<long, List<StationDemand>> _getDemands;

    public AddRecordDialog(IEnumerable<Station> stations, long cargoCapacity,
        Func<long, List<StationDemand>> getDemands)
    {
        InitializeComponent();
        _cargoCapacity = cargoCapacity;
        _stations = stations.ToList();
        _getDemands = getDemands;
        StationCombo.ItemsSource = _stations;
        if (_stations.Count > 0) StationCombo.SelectedIndex = 0;
        ModeCombo.SelectedIndex = 0; // InitializeComponent 之后设置，避免事件回调访问未创建控件
    }

    /// <summary>确定后的结果：目标站点、商品 key/显示名、追加吨数。</summary>
    public long StationId { get; private set; }
    public string StationName { get; private set; } = "";
    public string CommodityKey { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public long Amount { get; private set; }

    private void OnStationChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (StationCombo.SelectedItem is not Station st) return;
        // 仅列出该站需求清单中需求量 > 0 的材料
        MaterialCombo.ItemsSource = _getDemands(st.Id)
            .Where(d => d.Required > 0)
            .ToList();
        if (MaterialCombo.Items.Count > 0) MaterialCombo.SelectedIndex = 0;
        RecalcPreview();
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
        if (MaterialCombo.SelectedItem is not StationDemand demand)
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
        CommodityKey = demand.Commodity;
        DisplayName = demand.DisplayName;
        DialogResult = true;
    }
}

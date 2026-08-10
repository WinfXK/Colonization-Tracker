using System.Windows;
using System.Windows.Controls;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>双击"需要"单元格：显示该商品在各勾选站点的需求分布，输入新需求总数
/// （由调用方按原占比分配到各站，分到 0 的站退出参与）。</summary>
public partial class EditRequiredDialog : Window
{
    public long NewTotal { get; private set; }

    public EditRequiredDialog(string commodityDisplay,
        IEnumerable<(Station Station, StationDemand Demand)> rows)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        var lines = rows.ToList();
        HintText.Text = $"「{commodityDisplay}」需求分布（殖民站升级 / 清单变化后可修改总需求）";
        StationList.ItemsSource = lines.Select(r => $"{r.Station.Name}  {r.Demand.Required:N0}").ToList();
        TotalBox.Text = lines.Sum(r => r.Demand.Required).ToString();

        // 打开即聚焦并全选输入框（与其它修正弹窗一致）
        Loaded += (_, _) =>
        {
            TotalBox.Focus();
            TotalBox.SelectAll();
        };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(TotalBox.Text.Trim().Replace(",", ""), out var v) || v < 0)
        {
            MessageBox.Show("新需求总数必须为非负整数。", "输入无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewTotal = v;
        DialogResult = true;
    }
}

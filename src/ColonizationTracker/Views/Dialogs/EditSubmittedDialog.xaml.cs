using System.Windows;
using System.Windows.Controls;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>双击"已提交"单元格：按站点列出该商品各行，分别修正提交量。</summary>
public partial class EditSubmittedDialog : Window
{
    /// <summary>必须为可变类：TextBox 编辑通过 TwoWay 绑定写回 ValueText，OnOk 读取新值。</summary>
    public sealed class StationLine
    {
        public StationLine(StationDemand demand, string stationLabel, string demandLabel, string valueText)
        {
            Demand = demand;
            StationLabel = stationLabel;
            DemandLabel = demandLabel;
            ValueText = valueText;
        }

        public StationDemand Demand { get; }
        public string StationLabel { get; }
        public string DemandLabel { get; }
        public string ValueText { get; set; }
    }

    private readonly List<StationLine> _lines;

    public EditSubmittedDialog(string commodityDisplay, IEnumerable<(Station Station, StationDemand Demand)> rows)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        _lines = rows.Select(r => new StationLine(
            r.Demand,
            r.Station.Name,
            $"需求 {r.Demand.Required:N0}",
            r.Demand.Submitted.ToString())).ToList();
        HintText.Text = $"「{commodityDisplay}」在各勾选站点的已提交数量（爆船丢货等意外可手动修正）";
        StationList.ItemsSource = _lines;

        // 打开即聚焦并全选第一个输入框（与已购买弹窗一致，免去手动点击与选择）
        Loaded += (_, _) =>
        {
            if (FindVisualChild<TextBox>(StationList) is { } box)
            {
                box.Focus();
                box.SelectAll();
            }
        };
    }

    private static T? FindVisualChild<T>(DependencyObject obj) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(obj, i);
            if (child is T t) return t;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>确定后调用，将各行新值写库。</summary>
    public Action<long, long>? Apply { get; set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var parsed = new List<(StationLine Line, long Value)>();
        foreach (var line in _lines)
        {
            if (!long.TryParse(line.ValueText.Trim().Replace(",", ""), out var v) || v < 0)
            {
                MessageBox.Show($"「{line.StationLabel}」的数量无效，请输入非负整数。",
                    "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            parsed.Add((line, v));
        }

        foreach (var (line, value) in parsed)
            Apply?.Invoke(line.Demand.Id, value);
        DialogResult = true;
    }
}

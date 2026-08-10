using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ColonizationTracker.Models;
using ColonizationTracker.Services;
using ColonizationTracker.ViewModels;

namespace ColonizationTracker.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DwmwaUseImmersiveDarkMode = 20;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        // 标题栏沉浸式暗色（配合 WindowChrome 使系统按钮与深色主题一致）
        SourceInitialized += (_, _) =>
        {
            var dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,
                DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        };

        // 总进度 RGB 水流动效（窗口加载后开始）：Time 0→1 循环驱动着色器
        Loaded += (_, _) =>
        {
            var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromSeconds(4))
            {
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            };
            _vm.TotalProgressEffect.BeginAnimation(Services.FlowEffect.TimeProperty, anim);
        };

        ((INotifyCollectionChanged)EventLogList.Items).CollectionChanged += (_, _) =>
        {
            if (_atBottom && EventLogList.Items.Count > 0)
                EventLogList.ScrollIntoView(EventLogList.Items[^1]);
        };
    }

    /// <summary>用户是否位于日志底部附近（决定新日志是否自动跟随，向上滚动查看历史时不打断）。</summary>
    private bool _atBottom = true;

    private void EventLogList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _atBottom = e.VerticalOffset >= e.ExtentHeight - e.ViewportHeight - 1;
    }

    // ---------- 双击单元格手动修正 ----------

    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // OriginalSource 是最深的文本元素，单元格是其祖先——必须向上查找
        var cell = FindAncestor<DataGridCell>((DependencyObject)e.OriginalSource);
        if (cell?.Column is null || cell.DataContext is not MaterialRow row)
            return;

        switch (cell.Column.Header?.ToString())
        {
            case "已购买":
                _vm.EditPurchasedCommand.Execute(row);
                break;
            case "已提交":
                _vm.EditSubmittedCommand.Execute(row);
                break;
            case "需要":
                _vm.EditRequiredCommand.Execute(row);
                break;
        }
    }

    // ---------- 右键菜单 ----------

    /// <summary>
    /// 右键所在行的 MaterialRow。注意：ContextMenu 的 PlacementTarget 是 DataGrid 本身
    /// （ContextMenu 宿主），不能从中取单元格——必须在右键按下时从 OriginalSource
    /// 向上找 DataGridCell 并记录。
    /// </summary>
    private MaterialRow? _contextRow;

    private void DataGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _contextRow = FindAncestor<DataGridCell>((DependencyObject)e.OriginalSource)
            ?.DataContext as MaterialRow;
    }

    private void GridMenu_CopyCommodity(object sender, RoutedEventArgs e) =>
        _vm.CopyCommodityCommand.Execute(_contextRow);

    private void GridMenu_EditPurchased(object sender, RoutedEventArgs e) =>
        _vm.EditPurchasedCommand.Execute(_contextRow);

    private void GridMenu_EditSubmitted(object sender, RoutedEventArgs e) =>
        _vm.EditSubmittedCommand.Execute(_contextRow);

    private void GridMenu_EditRequired(object sender, RoutedEventArgs e) =>
        _vm.EditRequiredCommand.Execute(_contextRow);

    // ---------- Inara 商品跳转（commoditys.json 目录） ----------

    /// <summary>在 Inara 查询购买点：https://inara.cz/elite/commodities/?formbrief=1&pi1=1&pa1[]={商品ID}&ps1={星系名}</summary>
    private void GridMenu_InaraBuy(object sender, RoutedEventArgs e)
    {
        var row = _contextRow;
        if (row is null) return;
        if (!CommodityCatalog.TryGet(row.Commodity, out var entry))
        {
            MessageBox.Show($"「{row.DisplayName}」未收录在 Inara 商品目录中。",
                "无法查询", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var system = _vm.ActiveProject?.Name ?? "";
        OpenBrowser($"https://inara.cz/elite/commodities/?formbrief=1&pi1=1&pa1[]={entry.Id}&ps1={Uri.EscapeDataString(system)}");
    }

    /// <summary>打开商品主页：https://inara.cz + 目录中的 url。</summary>
    private void GridMenu_InaraPage(object sender, RoutedEventArgs e)
    {
        var row = _contextRow;
        if (row is null) return;
        if (!CommodityCatalog.TryGet(row.Commodity, out var entry))
        {
            MessageBox.Show($"「{row.DisplayName}」未收录在 Inara 商品目录中。",
                "无法查询", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenBrowser("https://inara.cz" + entry.Url);
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开浏览器:\n{ex.Message}", "打开失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void EditProjectMenu_Click(object sender, RoutedEventArgs e) =>
        _vm.EditProjectCommand.Execute(ProjectCombo.SelectedItem as Project);

    private void DeleteProjectMenu_Click(object sender, RoutedEventArgs e) =>
        _vm.DeleteProjectCommand.Execute(null);

    /// <summary>站点右键所在行（与表格同理：右键按下时从 OriginalSource 记录）。</summary>
    private StationVm? _contextStation;

    private void StationList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _contextStation = (e.OriginalSource as DependencyObject) is { } src
            ? FindAncestor<ListBoxItem>(src)?.DataContext as StationVm
            : null;
    }

    private void StationMenu_Rename(object sender, RoutedEventArgs e) =>
        _vm.RenameStationCommand.Execute(_contextStation);

    private void StationMenu_Delete(object sender, RoutedEventArgs e) =>
        _vm.DeleteStationCommand.Execute(_contextStation);

    // ---------- 日志右键复制（方便反馈调试） ----------

    private void LogMenu_CopySelected(object sender, RoutedEventArgs e)
    {
        var selected = EventLogList.SelectedItems.Cast<string>().ToList();
        if (selected.Count > 0)
            System.Windows.Clipboard.SetText(string.Join("\n", selected));
    }

    private void LogMenu_CopyAll(object sender, RoutedEventArgs e)
    {
        var all = EventLogList.Items.Cast<string>().ToList();
        if (all.Count > 0)
            System.Windows.Clipboard.SetText(string.Join("\n", all));
    }

    // ---------- 运力快捷修改 ----------

    private void OnChangeCapacity(object sender, RoutedEventArgs e)
    {
        var dialog = new Dialogs.EditStockDialog("飞船单趟运力", _vm.CargoCapacity) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _vm.SetCapacityCommand.Execute((double)dialog.NewValue);
    }

    // ---------- 工具 ----------

    private static T? FindVisualChild<T>(DependencyObject obj) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            var child = VisualTreeHelper.GetChild(obj, i);
            if (child is T t) return t;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static T? FindAncestor<T>(DependencyObject? obj) where T : DependencyObject
    {
        while (obj is not null)
        {
            if (obj is T t) return t;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }
}

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ColonizationTracker.Models;
using ColonizationTracker.Services;
using ColonizationTracker.ViewModels;

namespace ColonizationTracker.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        ((INotifyCollectionChanged)EventLogList.Items).CollectionChanged += (_, _) =>
        {
            if (EventLogList.Items.Count > 0)
                EventLogList.ScrollIntoView(EventLogList.Items[^1]);
        };
    }

    // ---------- 双击单元格手动修正 ----------

    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var cell = FindVisualChild<DataGridCell>((DependencyObject)e.OriginalSource);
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
        }
    }

    // ---------- 右键菜单 ----------

    /// <summary>菜单的 PlacementTarget（右键目标元素）。</summary>
    private static FrameworkElement? MenuTarget(object sender) =>
        sender is MenuItem { Parent: ContextMenu menu } && menu.PlacementTarget is FrameworkElement t
            ? t
            : null;

    /// <summary>右键所在行的 MaterialRow（右键在空白处则为 null）。</summary>
    private static MaterialRow? MenuRow(object sender)
    {
        var target = MenuTarget(sender);
        if (target is null) return null;
        var cell = FindAncestor<DataGridCell>(target);
        return cell?.DataContext as MaterialRow;
    }

    private void GridMenu_CopyCommodity(object sender, RoutedEventArgs e) =>
        _vm.CopyCommodityCommand.Execute(MenuRow(sender));

    private void GridMenu_EditPurchased(object sender, RoutedEventArgs e) =>
        _vm.EditPurchasedCommand.Execute(MenuRow(sender));

    private void GridMenu_EditSubmitted(object sender, RoutedEventArgs e) =>
        _vm.EditSubmittedCommand.Execute(MenuRow(sender));

    private void EditProjectMenu_Click(object sender, RoutedEventArgs e) =>
        _vm.EditProjectCommand.Execute(ProjectCombo.SelectedItem as Project);

    private void DeleteProjectMenu_Click(object sender, RoutedEventArgs e) =>
        _vm.DeleteProjectCommand.Execute(null);

    private static StationVm? MenuStation(object sender) =>
        MenuTarget(sender) is { } target ? target.DataContext as StationVm : null;

    private void StationMenu_Rename(object sender, RoutedEventArgs e) =>
        _vm.RenameStationCommand.Execute(MenuStation(sender));

    private void StationMenu_Delete(object sender, RoutedEventArgs e) =>
        _vm.DeleteStationCommand.Execute(MenuStation(sender));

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

using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

public partial class SettingsDialog : Window
{
    /// <summary>构造前快照，OnOk 重建时保留位置等设置对话框不展示的字段。</summary>
    private readonly AppSettings Original;

    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        Original = settings;
        DirectoryBox.Text = settings.JournalDirectory;
        CapacityBox.Text = settings.CargoCapacity.ToString();
        FilterBuyCheck.IsChecked = settings.FilterMarketBuyToProject;
        StockIsolatedCheck.IsChecked = settings.StockIsolated;
        OverlayCheck.IsChecked = settings.FloatOverlayEnabled;
        OverlayLockedCheck.IsChecked = settings.FloatOverlayLocked;
    }

    public AppSettings Settings { get; private set; } = null!;

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Journal 日志目录",
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) == true)
            DirectoryBox.Text = dlg.FolderName;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(CapacityBox.Text.Trim(), out var capacity) || capacity <= 0)
        {
            MessageBox.Show("单趟运力必须为正整数。", "输入无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Settings = new AppSettings
        {
            JournalDirectory = DirectoryBox.Text.Trim(),
            CargoCapacity = capacity,
            FilterMarketBuyToProject = FilterBuyCheck.IsChecked == true,
            StockIsolated = StockIsolatedCheck.IsChecked == true,
            FloatOverlayEnabled = OverlayCheck.IsChecked == true,
            FloatOverlayLocked = OverlayLockedCheck.IsChecked == true,
            // 悬浮窗位置由拖动持久化，保存设置时原样保留（设置对话框不展示位置）
            FloatOverlayX = Original.FloatOverlayX,
            FloatOverlayY = Original.FloatOverlayY,
            UIRefreshIntervalMs = 400,
        };
        DialogResult = true;
    }
}

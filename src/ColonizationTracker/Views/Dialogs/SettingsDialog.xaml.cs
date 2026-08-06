using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

public partial class SettingsDialog : Window
{
    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();
        DirectoryBox.Text = settings.JournalDirectory;
        CapacityBox.Text = settings.CargoCapacity.ToString();
        FilterBuyCheck.IsChecked = settings.FilterMarketBuyToProject;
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
            UIRefreshIntervalMs = 400,
        };
        DialogResult = true;
    }
}

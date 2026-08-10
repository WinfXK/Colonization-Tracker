using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

public partial class StationPickerDialog : Window
{
    public StationPickerDialog(IReadOnlyList<Station> stations, string hint)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        HintText.Text = hint;
        StationCombo.ItemsSource = stations;
        if (stations.Count > 0) StationCombo.SelectedIndex = 0;
    }

    public Station? SelectedStation => StationCombo.SelectedItem as Station;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (SelectedStation is null)
        {
            MessageBox.Show("请选择一个站点。", "未选择", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}

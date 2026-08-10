using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>新建/编辑站点（编辑模式预填名称与星系）。</summary>
public partial class NewStationDialog : Window
{
    public NewStationDialog(Station? existing = null)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        if (existing is not null)
        {
            Title = "编辑站点";
            OkButton.Content = "保存";
            StationNameBox.Text = existing.Name;
            SystemNameBox.Text = existing.SystemName;
            AliasBox.Text = existing.Alias;
            DescriptionBox.Text = existing.Description;
        }
        Loaded += (_, _) => StationNameBox.Focus();
    }

    public string StationName => StationNameBox.Text.Trim();
    public string SystemName => SystemNameBox.Text.Trim();
    public string? Alias => string.IsNullOrWhiteSpace(AliasBox.Text) ? null : AliasBox.Text.Trim();
    public string? Description => string.IsNullOrWhiteSpace(DescriptionBox.Text) ? null : DescriptionBox.Text.Trim();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (StationName.Length == 0 || SystemName.Length == 0)
        {
            MessageBox.Show("站点名称与所在星系均不能为空。", "输入不完整",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}

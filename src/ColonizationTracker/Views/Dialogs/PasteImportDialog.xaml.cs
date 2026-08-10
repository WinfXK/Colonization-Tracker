using System.Windows;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>粘贴导入需求清单：多行 TextBox 输入（格式与 CSV 文件一致），确定后由
/// 调用方解析落库（ImportExportService.ParseDemandCsvText）。</summary>
public partial class PasteImportDialog : Window
{
    public PasteImportDialog()
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        Loaded += (_, _) => InputBox.Focus();
    }

    public string InputText => InputBox.Text;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InputBox.Text))
        {
            MessageBox.Show("请先粘贴需求清单文本。", "输入无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}

using System.Windows;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>双击"已购买"单元格：修改全局库存池持仓量。</summary>
public partial class EditStockDialog : Window
{
    public EditStockDialog(string commodityDisplay, long current)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        HintText.Text = $"「{commodityDisplay}」当前已购买: {current:N0}";
        ValueBox.Text = current.ToString();
        Loaded += (_, _) => { ValueBox.Focus(); ValueBox.SelectAll(); };
    }

    public long NewValue { get; private set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(ValueBox.Text.Trim().Replace(",", ""), out var v))
        {
            MessageBox.Show("请输入整数（负数表示透支，如日志缺失买入时直接提交的量）。",
                "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        NewValue = v;
        DialogResult = true;
    }
}

using System.Text.RegularExpressions;
using System.Windows;
using ColonizationTracker.Models;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>新建/编辑工程（编辑模式预填名称与截止日期）。</summary>
public partial class NewProjectDialog : Window
{
    public NewProjectDialog(Project? existing = null)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        if (existing is not null)
        {
            Title = "编辑工程";
            OkButton.Content = "保存";
            NameBox.Text = existing.Name;
            DeadlineBox.Text = existing.Deadline ?? "";
        }
        Loaded += (_, _) => NameBox.Focus();
    }

    public string ProjectName => NameBox.Text.Trim();
    public string Deadline => DeadlineBox.Text.Trim();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (ProjectName.Length == 0)
        {
            MessageBox.Show("工程名称不能为空。", "输入不完整",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var deadline = DeadlineBox.Text.Trim();
        if (deadline.Length > 0 && !Regex.IsMatch(deadline, @"^\d{4}-\d{2}-\d{2}$"))
        {
            MessageBox.Show("截止日期格式应为 yyyy-MM-dd，如 2026-12-31。",
                "格式错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}

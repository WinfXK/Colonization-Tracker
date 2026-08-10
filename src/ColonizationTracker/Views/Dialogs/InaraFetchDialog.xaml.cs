using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using ColonizationTracker.Data;
using ColonizationTracker.Materials;
using ColonizationTracker.Materials.Models;
using ColonizationTracker.Services;

namespace ColonizationTracker.Views.Dialogs;

/// <summary>
/// Inara 抓取对话框：多行粘贴来源链接（CMDR 主页 / 星系主页 / 站点主页，可混合），
/// 逐条走多模态识别抓取（同星系合并），预览后导出 JSON 或导入数据库。
/// 导入语义：按星系名自动创建工程，同名工程合并（ImportDemands 已按站名+星系名合并）。
/// </summary>
public partial class InaraFetchDialog : Window
{
    private sealed record PreviewRow(string System, string Station, string Progress,
        string Materials, string Distance, string Pad, string Status);

    private readonly DatabaseService _db;
    private readonly ProjectRepository _repo;
    private readonly ObservableCollection<string> _log = [];
    private readonly ObservableCollection<PreviewRow> _preview = [];
    private ColonisationService? _service;
    private IInaraClient? _client;
    private CancellationTokenSource? _cts;
    private FetchResult? _result;

    /// <summary>导入完成摘要（供主 VM 记日志；未导入为 null）。</summary>
    public string? ImportSummary { get; private set; }

    /// <summary>本次导入新建的站点 ID（供主 VM 自动勾选）。</summary>
    public List<long> NewStationIds { get; private set; } = [];

    public InaraFetchDialog(DatabaseService db)
    {
        InitializeComponent();
        ColonizationTracker.Services.TitleBarHelper.ApplyDark(this);
        _db = db;
        _repo = new ProjectRepository(db);
        LogList.ItemsSource = _log;
        PreviewGrid.ItemsSource = _preview;
    }

    private void AddLog(string msg)
    {
        _log.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        // 下一布局周期滚到底（追加时容器尚未生成新项）
        LogList.Dispatcher.BeginInvoke(() => LogList.ScrollIntoView(_log[^1]));
    }

    // ---------- 抓取 ----------

    private async void OnStartFetch(object sender, RoutedEventArgs e)
    {
        var lines = InputBox.Text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0)
            .ToList();
        if (lines.Count == 0)
        {
            MessageBox.Show("请先粘贴至少一个 Inara 链接（每行一个）。", "输入无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _service ??= CreateService();
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        FetchButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ImportButton.IsEnabled = ExportButton.IsEnabled = false;
        _preview.Clear();
        AddLog($"开始抓取 {lines.Count} 个来源（间隔 1.5~3s，缓存 20 分钟）…");

        // Progress 创建于 UI 线程，回调安全直写 ObservableCollection
        var progress = new Progress<FetchProgressMessage>(m => AddLog($"{m.Stage}: {m.Text}"));
        try
        {
            var result = await _service.FetchManyAsync(lines, progress, ct);
            _result = result;
            FillPreview(result);
            AddLog($"✅ 抓取完成：{result.Systems.Count} 个星系 / {result.Report.Stations} 个殖民站 / {result.Report.Commodities} 条材料需求");
            if (result.Report.Warnings.Count > 0)
            {
                AddLog($"⚠️ 跳过 {result.Report.Warnings.Count} 个站点（原始页已存 %TEMP%\\inara_debug\\，可反馈校准选择器）");
                foreach (var w in result.Report.Warnings.Take(5))
                    AddLog($"  · {w.System}/{w.Station}: {w.Message}");
                if (result.Report.Warnings.Count > 5) AddLog($"  · …其余 {result.Report.Warnings.Count - 5} 条省略");
            }
            ImportButton.IsEnabled = ExportButton.IsEnabled = result.Systems.Count > 0;
        }
        catch (OperationCanceledException)
        {
            AddLog("已取消抓取");
        }
        catch (Exception ex)
        {
            AddLog($"❌ 抓取失败: {ex.Message}");
            MessageBox.Show($"抓取失败: {ex.Message}", "抓取错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            FetchButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void OnCancelFetch(object sender, RoutedEventArgs e) => _cts?.Cancel();

    /// <summary>生产环境服务（默认限流延迟 + 30s 最小链路间隔）；client 归对话框持有以便关闭时释放。</summary>
    private ColonisationService CreateService()
    {
        _client = new InaraClient(new InaraOptions());
        return new ColonisationService(_client, new InaraOptions());
    }

    private void FillPreview(FetchResult result)
    {
        foreach (var sys in result.Systems)
        {
            foreach (var st in sys.Stations.Values)
            {
                _preview.Add(new PreviewRow(sys.Name, st.Name,
                    st.OverallProgressPercent is { } p ? $"{p:F2}%" : "—",
                    $"{st.Commodities.Count}/19",
                    st.Distance ?? "—", st.PadSize ?? "—",
                    st.IsCompleted ? "完工" : "建设中"));
            }
        }
    }

    // ---------- 导出 / 导入 ----------

    private void OnExportJson(object sender, RoutedEventArgs e)
    {
        if (_result is null || _result.Systems.Count == 0) return;
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出 Inara 建材清单 (JSON)",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"inara_export_{DateTime.Now:yyyyMMdd}.json",
        };
        if (sfd.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(sfd.FileName, MaterialsExporter.ExportJson(_result.Systems));
            AddLog($"✅ 已导出: {sfd.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出失败: {ex.Message}", "导出错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (_result is null || _result.Systems.Count == 0) return;
        var confirm = MessageBox.Show(
            "将按抓取到的星系自动创建工程（星系名作工程名；同名工程已存在则直接合并站点需求）。\n" +
            "新建站点会自动勾选，便于立即统计。确定导入数据库？",
            "导入确认", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK) return;

        try
        {
            var newStationIds = new List<long>();
            var totalDemands = 0;
            var summary = new List<string>();
            foreach (var sys in _result.Systems)
            {
                // 同名工程存在 → 合并；否则新建（自动创建工程）
                var existing = _repo.GetProjects()
                    .FirstOrDefault(p => string.Equals(p.Name, sys.Name, StringComparison.OrdinalIgnoreCase));
                var projectId = existing?.Id ?? _repo.CreateProject(sys.Name, null);

                var rows = MaterialsExporter.ToCsvRows([sys])
                    .Select(r => new ImportExportService.CsvDemandRow(r.StationName, r.SystemName,
                        r.CommodityKey, r.DisplayName, r.Required));
                var (ids, demands) = ImportExportService.ImportDemands(_db, projectId, null, rows);
                newStationIds.AddRange(ids);
                totalDemands += demands;
                summary.Add($"{sys.Name}（{(existing is null ? "新建" : "合并")}）");
            }

            NewStationIds = newStationIds;
            ImportSummary = $"✅ Inara 导入 {_result.Systems.Count} 个工程：{string.Join("、", summary)}，" +
                $"{totalDemands} 条需求（新建站点 {newStationIds.Count} 个，已自动勾选）";
            AddLog(ImportSummary);
            MessageBox.Show(ImportSummary, "导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true; // 关闭对话框，主 VM 统一刷新
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败: {ex.Message}", "导入错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _cts?.Cancel();
        _client?.Dispose();
    }
}

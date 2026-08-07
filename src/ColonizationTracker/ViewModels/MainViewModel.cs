using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Models;
using ColonizationTracker.Services;
using ColonizationTracker.Views.Dialogs;

namespace ColonizationTracker.ViewModels;

/// <summary>站点行：复选框 + 勾选状态即时落库。</summary>
public sealed class StationVm : ObservableObject
{
    private readonly ProjectRepository _repo;
    private readonly Action _onSelectionChanged;

    public StationVm(Station station, ProjectRepository repo, Action onSelectionChanged)
    {
        Station = station;
        _repo = repo;
        _onSelectionChanged = onSelectionChanged;
    }

    public Station Station { get; }
    /// <summary>显示名：别名优先，无别名用真实站名（日志匹配始终用真实站名）。</summary>
    public string Name => Station.DisplayName;
    /// <summary>副文本：星系 · 位置描述（如 "Kereb · 5 A"）。</summary>
    public string SubText => Station.Description is { Length: > 0 } d
        ? $"{Station.SystemName} · {d}"
        : Station.SystemName;

    public bool IsSelected
    {
        get => Station.IsSelected;
        set
        {
            if (Station.IsSelected == value) return;
            Station.IsSelected = value;
            _repo.SetStationSelected(Station.Id, value);
            OnPropertyChanged();
            _onSelectionChanged();
        }
    }
}

/// <summary>主界面 ViewModel：工程/站点管理、聚合表格、看板、日志监听接线。</summary>
public sealed class MainViewModel : ObservableObject
{
    private const int MaxLogLines = 200;

    public DatabaseService Db { get; }
    public long CargoCapacity => _settings.CargoCapacity;
    private readonly DatabaseService _db;
    private readonly ProjectRepository _repo;
    private readonly AggregationService _agg;
    private readonly JournalEventStore _store;
    private readonly DispatcherTimer _uiTimer;
    private JournalWatcher? _watcher;
    private AppSettings _settings;

    // ---------- 集合 ----------

    public ObservableCollection<Project> Projects { get; } = [];
    public ObservableCollection<StationVm> Stations { get; } = [];
    public ObservableCollection<MaterialRow> MaterialRows { get; } = [];
    public ObservableCollection<string> EventLog { get; } = [];

    // ---------- 状态 ----------

    private Project? _activeProject;
    public Project? ActiveProject
    {
        get => _activeProject;
        set
        {
            if (_activeProject?.Id == value?.Id) return;
            _activeProject = value;
            _db.SetActiveProjectId(value?.Id ?? 0);
            OnPropertyChanged();
            LoadStations();
            RefreshData();
        }
    }

    private string _statusText = "初始化…";
    public string StatusText { get => _statusText; set => SetField(ref _statusText, value); }

    private Brush _statusColor = Brushes.Gray;
    public Brush StatusColor { get => _statusColor; set => SetField(ref _statusColor, value); }

    private string _capacityText = "";
    public string CapacityText { get => _capacityText; set => SetField(ref _capacityText, value); }

    // ---------- 看板属性 ----------

    private string _materialCountText = "--";
    public string MaterialCountText { get => _materialCountText; set => SetField(ref _materialCountText, value); }

    private string _totalRequiredText = "--";
    public string TotalRequiredText { get => _totalRequiredText; set => SetField(ref _totalRequiredText, value); }

    private string _totalSubmittedText = "--";
    public string TotalSubmittedText { get => _totalSubmittedText; set => SetField(ref _totalSubmittedText, value); }

    private string _totalRemainingText = "--";
    public string TotalRemainingText { get => _totalRemainingText; set => SetField(ref _totalRemainingText, value); }

    private string _tripsRemainingText = "--";
    public string TripsRemainingText { get => _tripsRemainingText; set => SetField(ref _tripsRemainingText, value); }

    private string _tripsPerDayText = "--";
    public string TripsPerDayText { get => _tripsPerDayText; set => SetField(ref _tripsPerDayText, value); }

    private string _tonsPerDayText = "--";
    public string TonsPerDayText { get => _tonsPerDayText; set => SetField(ref _tonsPerDayText, value); }

    private string _daysLeftText = "--";
    public string DaysLeftText { get => _daysLeftText; set => SetField(ref _daysLeftText, value); }

    private string _todayTaskText = "--";
    public string TodayTaskText { get => _todayTaskText; set => SetField(ref _todayTaskText, value); }

    private Brush _todayTaskColor = Brushes.Gray;
    public Brush TodayTaskColor { get => _todayTaskColor; set => SetField(ref _todayTaskColor, value); }

    private string _todayGoalText = "";
    public string TodayGoalText { get => _todayGoalText; set => SetField(ref _todayGoalText, value); }

    private string _totalProgressText = "0.00";
    public string TotalProgressText { get => _totalProgressText; set => SetField(ref _totalProgressText, value); }

    private Brush _totalProgressColor = Brushes.Gray;
    public Brush TotalProgressColor { get => _totalProgressColor; set => SetField(ref _totalProgressColor, value); }

    private Brush _daysLeftColor = Brushes.Gray;
    public Brush DaysLeftColor { get => _daysLeftColor; set => SetField(ref _daysLeftColor, value); }

    private string _deadlineText = "--";
    public string DeadlineText { get => _deadlineText; set => SetField(ref _deadlineText, value); }

    // ---------- 命令 ----------

    public RelayCommand NewProjectCommand { get; }
    public RelayCommand DeleteProjectCommand { get; }
    public RelayCommand EditProjectCommand { get; }
    public RelayCommand AddStationCommand { get; }
    public RelayCommand RenameStationCommand { get; }
    public RelayCommand DeleteStationCommand { get; }
    public RelayCommand DeleteSelectedStationsCommand { get; }
    public RelayCommand SelectAllStationsCommand { get; }
    public RelayCommand ClearStationSelectionCommand { get; }
    public RelayCommand ImportCsvCommand { get; }
    public RelayCommand ExportJsonCommand { get; }
    public RelayCommand ImportJsonCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand SetCapacityCommand { get; }
    public RelayCommand EditPurchasedCommand { get; }
    public RelayCommand EditSubmittedCommand { get; }
    public RelayCommand CopyCommodityCommand { get; }
    public RelayCommand AddRecordCommand { get; }
    public RelayCommand InaraFetchCommand { get; }
    public RelayCommand ClearLogCommand { get; }

    public MainViewModel(DatabaseService db, JournalEventStore store)
    {
        Db = db;
        _db = db;
        _repo = new ProjectRepository(db);
        _agg = new AggregationService(db);
        _store = store;
        _settings = db.ReadSettings();
        CapacityText = $"单趟 {_settings.CargoCapacity} 吨";

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settings.UIRefreshIntervalMs) };
        _uiTimer.Tick += (_, _) => { _uiTimer.Stop(); RefreshData(); };

        NewProjectCommand = new RelayCommand(_ => NewProject());
        DeleteProjectCommand = new RelayCommand(_ => DeleteProject(), _ => ActiveProject != null);
        EditProjectCommand = new RelayCommand(p => EditProject(p as Project), _ => ActiveProject != null);
        AddStationCommand = new RelayCommand(_ => AddStation());
        RenameStationCommand = new RelayCommand(p => RenameStation(p as StationVm));
        DeleteStationCommand = new RelayCommand(p => DeleteStation(p as StationVm));
        DeleteSelectedStationsCommand = new RelayCommand(_ => DeleteSelectedStations(),
            _ => Stations.Any(s => s.IsSelected));
        SelectAllStationsCommand = new RelayCommand(_ => SetAllStations(true), _ => Stations.Count > 0);
        ClearStationSelectionCommand = new RelayCommand(_ => SetAllStations(false),
            _ => Stations.Any(s => s.IsSelected));
        ImportCsvCommand = new RelayCommand(_ => ImportCsv());
        ExportJsonCommand = new RelayCommand(_ => ExportJson());
        ImportJsonCommand = new RelayCommand(_ => ImportJson());
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());
        EditPurchasedCommand = new RelayCommand(p => EditPurchased(p as MaterialRow));
        EditSubmittedCommand = new RelayCommand(p => EditSubmitted(p as MaterialRow));
        CopyCommodityCommand = new RelayCommand(p =>
        {
            if (p is MaterialRow row)
                System.Windows.Clipboard.SetText(row.DisplayName);
        });
        AddRecordCommand = new RelayCommand(_ => AddRecord(), _ => ActiveProject != null);
        InaraFetchCommand = new RelayCommand(_ => OpenInaraFetch());
        ClearLogCommand = new RelayCommand(_ => EventLog.Clear());
        SetCapacityCommand = new RelayCommand(p =>
        {
            if (p is double d && d > 0)
            {
                _settings.CargoCapacity = (long)d;
                _db.WriteSettings(_settings);
                CapacityText = $"单趟 {_settings.CargoCapacity} 吨";
                RefreshData();
            }
        });

        _store.Info += msg => AppendLog("ℹ️ " + msg);
        _store.Warning += msg => AppendLog("⚠️ " + msg);
        _store.DataChanged += ScheduleRefresh;

        LoadProjects();
    }

    // ---------- 日志监听 ----------

    /// <summary>按当前设置启动/重启日志监听。</summary>
    public void RestartWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;

        var dir = _settings.JournalDirectory;
        if (!Directory.Exists(dir))
        {
            StatusText = "🔴 日志目录不存在";
            StatusColor = Brushes.Firebrick;
            AppendLog("⚠️ 日志目录不存在: " + dir);
            return;
        }

        _watcher = new JournalWatcher(dir, _db);
        _watcher.JournalEvent += ev => _store.Handle(ev);
        _watcher.ParseWarning += msg => AppendLog("⚠️ " + msg);
        _watcher.StateChanged += state => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            StatusText = state switch
            {
                WatcherState.Ok => "🟢 监听中",
                WatcherState.DirectoryMissing => "🔴 日志目录不存在",
                _ => "🔴 监听异常",
            };
            StatusColor = state == WatcherState.Ok ? Brushes.MediumSeaGreen : Brushes.Firebrick;
        });
        _watcher.Start();

        if (_watcher.State == WatcherState.Ok)
        {
            StatusText = "🟢 监听中";
            StatusColor = Brushes.MediumSeaGreen;
            AppendLog($"✅ 开始监听: {dir}");
        }
    }

    private void ScheduleRefresh()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _uiTimer.Stop();
            _uiTimer.Start();
        });
    }

    private void AppendLog(string msg)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {msg}";
            EventLog.Add(line);
            if (EventLog.Count > MaxLogLines) EventLog.RemoveAt(0);
        });
    }

    /// <summary>应用退出时停止监听并处理完已落盘内容。</summary>
    public void StopWatcher() => _watcher?.Stop();

    // ---------- 数据加载 ----------

    public void LoadProjects()
    {
        var list = _repo.GetProjects();
        var activeId = _db.GetActiveProjectId();
        Projects.Clear();
        foreach (var p in list) Projects.Add(p);

        var active = Projects.FirstOrDefault(p => p.Id == activeId);
        if (active is null && Projects.Count > 0) active = Projects[0];
        _activeProject = active;
        OnPropertyChanged(nameof(ActiveProject));
        // 自动选中（首次启动未显式切换）也落库，否则 Settings.activeProjectId 为 NULL，
        // 事件层（JournalEventStore）读库判为 0 → 所有买入/提交被当作「未激活工程」忽略
        if (active is not null) _db.SetActiveProjectId(active.Id);
        else _db.SetActiveProjectId(0);
        LoadStations();
        RefreshData();
    }

    public void LoadStations()
    {
        Stations.Clear();
        if (ActiveProject is null) return;
        foreach (var s in _repo.GetStations(ActiveProject.Id))
            Stations.Add(new StationVm(s, _repo, ScheduleRefresh));
    }

    public void RefreshData()
    {
        var pid = ActiveProject?.Id ?? 0;
        var rows = _agg.GetMaterialRows(pid);
        MaterialRows.Clear();
        foreach (var r in rows) MaterialRows.Add(r);

        var d = _agg.GetDashboard(pid, _settings.CargoCapacity);

        MaterialCountText = d.MaterialCount.ToString();
        TotalRequiredText = d.TotalRequired.ToString("N0");
        TotalSubmittedText = d.TotalSubmitted.ToString("N0");
        TotalRemainingText = d.TotalRemaining.ToString("N0");
        TripsRemainingText = d.TripsRemaining < 0 ? "--" : d.TripsRemaining.ToString("N0");
        TripsPerDayText = d.TripsPerDay < 0 ? "--" : d.TripsPerDay.ToString("N0");
        TonsPerDayText = d.TonsPerDay < 0 ? "--" : d.TonsPerDay.ToString("N0");
        DeadlineText = ActiveProject?.Deadline ?? "未设定";

        if (ActiveProject?.Deadline is null)
        {
            DaysLeftText = "未设定";
            DaysLeftColor = Brushes.Gray;
        }
        else if (d.DaysLeft is < 0)
        {
            DaysLeftText = $"已过期 {-d.DaysLeft.Value} 天";
            DaysLeftColor = Brushes.Firebrick;
        }
        else if (d.DaysLeft == 0)
        {
            DaysLeftText = "今天截止";
            DaysLeftColor = Brushes.Firebrick;
        }
        else
        {
            DaysLeftText = $"{d.DaysLeft} 天";
            DaysLeftColor = d.IsUrgent ? Brushes.OrangeRed : Brushes.Gainsboro;
        }

        // 今日任务：今日已运 vs 每日目标——欠运黄色、达标/超额绿色
        TodayTaskText = $"{d.TodaySubmitted:N0} 吨";
        if (d.TonsPerDay > 0)
        {
            TodayGoalText = $"每日目标 {d.TonsPerDay:N0} 吨";
            TodayTaskColor = d.TodaySubmitted >= d.TonsPerDay
                ? Brushes.MediumSeaGreen
                : Brushes.Gold;
        }
        else if (d.TotalRemaining > 0)
        {
            TodayGoalText = "未设定每日目标（无截止日期）";
            TodayTaskColor = d.TodaySubmitted > 0 ? Brushes.MediumSeaGreen : Brushes.Gray;
        }
        else
        {
            TodayGoalText = "已全部完成";
            TodayTaskColor = d.TodaySubmitted > 0 ? Brushes.MediumSeaGreen : Brushes.Gray;
        }

        // 总进度：固定两位小数，颜色 0→100 红→黄→绿渐变
        TotalProgressText = d.TotalProgress.ToString("F2");
        TotalProgressColor = ProgressBrush(d.TotalProgress);
    }

    /// <summary>进度 0..100 颜色渐变：红 #E5484D → 黄 #FFB020 → 绿 #4CAF50（与主题色一致）。</summary>
    private static Brush ProgressBrush(double progress)
    {
        var t = Math.Clamp(progress, 0, 100) / 100;
        double r, g, b;
        if (t < 0.5)
        {
            var k = t * 2;
            r = 229 + (255 - 229) * k;
            g = 72 + (176 - 72) * k;
            b = 77 + (32 - 77) * k;
        }
        else
        {
            var k = (t - 0.5) * 2;
            r = 255 + (76 - 255) * k;
            g = 176 + (175 - 176) * k;
            b = 32 + (80 - 32) * k;
        }
        return new SolidColorBrush(Color.FromRgb((byte)r, (byte)g, (byte)b));
    }

    // ---------- 工程操作 ----------

    private void NewProject()
    {
        var dialog = new NewProjectDialog();
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ProjectName))
        {
            var id = _repo.CreateProject(dialog.ProjectName.Trim(),
                string.IsNullOrWhiteSpace(dialog.Deadline) ? null : dialog.Deadline.Trim());
            _db.SetActiveProjectId(id);
            LoadProjects();
            AppendLog($"✅ 新建工程: {dialog.ProjectName}");
        }
    }

    private void DeleteProject()
    {
        if (ActiveProject is null) return;
        if (System.Windows.MessageBox.Show(
                $"确定删除工程「{ActiveProject.Name}」？其下所有站点与需求将一并删除。",
                "删除工程", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
            return;

        _repo.DeleteProject(ActiveProject.Id);
        if (_db.GetActiveProjectId() == ActiveProject.Id) _db.SetActiveProjectId(0);
        AppendLog($"🗑️ 删除工程: {ActiveProject.Name}");
        LoadProjects();
    }

    /// <summary>编辑工程（名称 + 截止日期）。</summary>
    private void EditProject(Project? project)
    {
        if (project is null) return;
        var dialog = new NewProjectDialog(project) { Owner = System.Windows.Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;

        project.Name = dialog.ProjectName;
        project.Deadline = dialog.Deadline.Length == 0 ? null : dialog.Deadline;
        _repo.UpdateProject(project);
        AppendLog($"✏️ 工程已更新: {project.Name}（截止 {project.Deadline ?? "未设定"}）");
        LoadProjects();
        RefreshData();
    }

    // ---------- 站点操作 ----------

    private void AddStation()
    {
        if (ActiveProject is null) return;
        var dialog = new NewStationDialog();
        if (dialog.ShowDialog() == true &&
            !string.IsNullOrWhiteSpace(dialog.StationName) &&
            !string.IsNullOrWhiteSpace(dialog.SystemName))
        {
            _repo.AddStation(ActiveProject.Id, dialog.StationName.Trim(), dialog.SystemName.Trim(),
                dialog.Alias, dialog.Description);
            AppendLog($"✅ 新增站点: {dialog.SystemName}/{dialog.StationName}" +
                      (dialog.Alias is null ? "" : $"（别名 {dialog.Alias}）"));
            LoadStations();
            RefreshData();
        }
    }

    private void DeleteSelectedStations()
    {
        var selected = Stations.Where(s => s.IsSelected).Select(s => s.Station.Id).ToList();
        if (selected.Count == 0) return;
        if (System.Windows.MessageBox.Show($"删除选中的 {selected.Count} 个站点及其需求清单？",
                "删除站点", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
            return;

        _repo.DeleteStations(selected);
        AppendLog($"🗑️ 删除站点 ×{selected.Count}");
        LoadStations();
        RefreshData();
    }

    /// <summary>重命名站点（右键）。</summary>
    private void RenameStation(StationVm? vm)
    {
        if (vm is null || ActiveProject is null) return;
        var dialog = new NewStationDialog(vm.Station)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        vm.Station.Name = dialog.StationName;
        vm.Station.SystemName = dialog.SystemName;
        vm.Station.Alias = dialog.Alias;
        vm.Station.Description = dialog.Description;
        _repo.UpdateStation(vm.Station);
        AppendLog($"✏️ 站点已更新: {dialog.SystemName}/{dialog.StationName}" +
                  (dialog.Alias is null ? "" : $"（别名 {dialog.Alias}）"));
        LoadStations();
        RefreshData();
    }

    /// <summary>删除单个站点（右键）。</summary>
    private void DeleteStation(StationVm? vm)
    {
        if (vm is null) return;
        if (System.Windows.MessageBox.Show($"确定删除站点「{vm.Name}」及其需求清单？",
                "删除站点", System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
            return;

        _repo.DeleteStations([vm.Station.Id]);
        AppendLog($"🗑️ 删除站点: {vm.Name}");
        LoadStations();
        RefreshData();
    }

    private void SetAllStations(bool selected)
    {
        foreach (var s in Stations)
            s.IsSelected = selected;
        ScheduleRefresh();
    }

    // ---------- 手动修正（双击单元格 / 右键菜单） ----------

    /// <summary>手动覆写全局库存（已购买）。</summary>
    public void EditPurchased(MaterialRow? row)
    {
        if (row is null) return;
        var dialog = new EditStockDialog(row.DisplayName, row.Purchased)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        _repo.SetStockQuantity(row.Commodity, dialog.NewValue);
        RefreshData();
        AppendLog($"✏️ 手动修正「{row.DisplayName}」已购买: {row.Purchased:N0} → {dialog.NewValue:N0}");
    }

    /// <summary>手动覆写勾选站点的已提交（按站点分行）。</summary>
    public void EditSubmitted(MaterialRow? row)
    {
        if (row is null || ActiveProject is null) return;
        var lines = new List<(Station Station, StationDemand Demand)>();
        foreach (var svm in Stations.Where(s => s.IsSelected))
        {
            var demand = _repo.GetDemands(svm.Station.Id)
                .FirstOrDefault(d => d.Commodity == row.Commodity && d.Required > 0);
            if (demand is not null)
                lines.Add((svm.Station, demand));
        }
        if (lines.Count == 0) return;

        var dialog = new EditSubmittedDialog(row.DisplayName, lines)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        dialog.Apply = (demandId, value) => _repo.SetDemandSubmitted(demandId, value);
        if (dialog.ShowDialog() != true) return;

        RefreshData();
        AppendLog($"✏️ 手动修正「{row.DisplayName}」各站已提交数量");
    }

    /// <summary>添加记录（补记提交）：选站点/材料/数量（趟数 × 运力 或 总数），追加而非覆写。</summary>
    private void AddRecord()
    {
        if (ActiveProject is null) return;
        var stations = _repo.GetStations(ActiveProject.Id);
        if (stations.Count == 0)
        {
            AppendLog("⚠️ 当前工程没有站点，无法添加记录");
            return;
        }

        var dialog = new AddRecordDialog(stations, _settings.CargoCapacity, _repo.GetDemands)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        _repo.RecordSubmission(dialog.StationId, dialog.CommodityKey, dialog.DisplayName, dialog.Amount);
        RefreshData();
        AppendLog($"➕ 添加记录: {dialog.DisplayName} ×{dialog.Amount:N0} → {dialog.StationName}（已提交追加、库存扣减）");
    }

    /// <summary>
    /// Inara 抓取对话框：多行来源（CMDR 主页 / 星系主页 / 站点主页），
    /// 按星系自动创建工程（同名合并）。对话框完成导入后统一刷新并勾选新建站点。
    /// </summary>
    private void OpenInaraFetch()
    {
        var dialog = new InaraFetchDialog(_db)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        LoadStations();
        foreach (var id in dialog.NewStationIds)
        {
            var svm = Stations.FirstOrDefault(s => s.Station.Id == id);
            if (svm is not null && !svm.IsSelected) svm.IsSelected = true;
        }
        RefreshData();
        if (!string.IsNullOrEmpty(dialog.ImportSummary)) AppendLog(dialog.ImportSummary);
    }

    // ---------- 导入导出 ----------

    private void ImportCsv()
    {
        if (ActiveProject is null) return;
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入站点需求清单 (CSV)",
            Filter = "CSV/文本文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
        };
        if (ofd.ShowDialog() != true) return;

        try
        {
            var rows = ImportExportService.ParseDemandCsv(ofd.FileName);
            if (rows.Count == 0)
            {
                System.Windows.MessageBox.Show("未解析到有效数据行。", "导入失败",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            long? targetStation = null;
            if (rows.All(r => r.StationName is null))
            {
                // 无站名列：应用到选中的单个站点
                var checkedStations = Stations.Where(s => s.IsSelected).ToList();
                if (checkedStations.Count == 1)
                {
                    targetStation = checkedStations[0].Station.Id;
                }
                else
                {
                    var picker = new StationPickerDialog(Stations.Select(s => s.Station).ToList(),
                        checkedStations.Count > 1 ? "已勾选多个站点，请选择目标站点" : "请选择要导入的站点");
                    if (picker.ShowDialog() != true) return;
                    targetStation = picker.SelectedStation?.Id;
                    if (targetStation is null) return;
                }
            }

            var (newStationIds, demandCount) =
                ImportExportService.ImportDemands(_db, ActiveProject.Id, targetStation, rows);
            LoadStations();
            // 自动勾选本次新建的站点，方便立即统计
            foreach (var id in newStationIds)
            {
                var svm = Stations.FirstOrDefault(s => s.Station.Id == id);
                if (svm is not null && !svm.IsSelected) svm.IsSelected = true;
            }
            RefreshData();
            AppendLog($"✅ 导入 {demandCount} 条需求（新建站点 {newStationIds.Count} 个，已自动勾选）");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导入失败: {ex.Message}", "导入错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void ExportJson()
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出工程数据",
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"colonization_export_{DateTime.Now:yyyyMMdd}.json",
        };
        if (sfd.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(sfd.FileName, ImportExportService.ExportJson(_db));
            AppendLog($"✅ 已导出: {sfd.FileName}");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导出失败: {ex.Message}", "导出错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    private void ImportJson()
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入工程数据",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
        };
        if (ofd.ShowDialog() != true) return;

        try
        {
            var json = File.ReadAllText(ofd.FileName);
            var (p, s, d) = ImportExportService.ImportJson(_db, json);
            AppendLog($"✅ 导入 {p} 工程 / {s} 站点 / {d} 需求");
            LoadProjects();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导入失败: {ex.Message}", "导入错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    // ---------- 设置 ----------

    private void OpenSettings()
    {
        var dialog = new SettingsDialog(_settings);
        if (dialog.ShowDialog() == true)
        {
            _settings = dialog.Settings;
            _db.WriteSettings(_settings);
            CapacityText = $"单趟 {_settings.CargoCapacity} 吨";
            _uiTimer.Interval = TimeSpan.FromMilliseconds(_settings.UIRefreshIntervalMs);
            RestartWatcher();
            RefreshData();
            AppendLog("⚙️ 设置已更新");
        }
    }
}

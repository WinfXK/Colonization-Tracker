using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ColonizationTracker.Data;
using ColonizationTracker.Journal;
using ColonizationTracker.Models;
using ColonizationTracker.Services;
using ColonizationTracker.Views;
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
    private FloatingOverlayWindow? _overlay;
    private volatile string _dockedSystem = "", _dockedStation = "";
    private bool _purchasedDone; // 采购完毕提示态：显示「采购完毕」后隐藏，直到再次有欠购
    private readonly DispatcherTimer _doneHideTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    private bool _floatOverlayEnabled;
    /// <summary>悬浮窗开关（顶栏勾选，持久化）。</summary>
    public bool FloatOverlayEnabled
    {
        get => _floatOverlayEnabled;
        set
        {
            if (!SetField(ref _floatOverlayEnabled, value)) return;
            _settings.FloatOverlayEnabled = value;
            _db.WriteSettings(_settings);
            if (value) ShowOverlay();
            else _overlay?.Close();
        }
    }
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

    private string _totalPurchasedText = "--";
    public string TotalPurchasedText { get => _totalPurchasedText; set => SetField(ref _totalPurchasedText, value); }

    private string _totalPurchasedRemainingText = "--";
    public string TotalPurchasedRemainingText { get => _totalPurchasedRemainingText; set => SetField(ref _totalPurchasedRemainingText, value); }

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

    private string _totalProgressText = "0.00";
    public string TotalProgressText { get => _totalProgressText; set => SetField(ref _totalProgressText, value); }

    /// <summary>总进度主体色前景（RGB 水流动效由 TotalProgressEffect 叠加）。</summary>
    private Brush _totalProgressColor = Brushes.Gray;
    public Brush TotalProgressColor { get => _totalProgressColor; set => SetField(ref _totalProgressColor, value); }

    /// <summary>总进度 RGB 水流动效（MainColor 随进度更新，Time 由窗口动画驱动）。</summary>
    public FlowEffect TotalProgressEffect { get; } = new();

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
    public RelayCommand PasteImportCommand { get; }
    public RelayCommand ExportJsonCommand { get; }
    public RelayCommand ImportJsonCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand SetCapacityCommand { get; }
    public RelayCommand EditPurchasedCommand { get; }
    public RelayCommand EditSubmittedCommand { get; }
    public RelayCommand EditRequiredCommand { get; }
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
        _floatOverlayEnabled = _settings.FloatOverlayEnabled; // 直接赋值，不触发 setter 重复写库
        CapacityText = $"单趟 {_settings.CargoCapacity} 吨";

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_settings.UIRefreshIntervalMs) };
        _uiTimer.Tick += (_, _) => { _uiTimer.Stop(); RefreshData(); };
        _doneHideTimer.Tick += (_, _) => { _doneHideTimer.Stop(); _overlay?.Hide(); };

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
        PasteImportCommand = new RelayCommand(_ => PasteImport(), _ => ActiveProject != null);
        ExportJsonCommand = new RelayCommand(_ => ExportJson());
        ImportJsonCommand = new RelayCommand(_ => ImportJson());
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());
        EditPurchasedCommand = new RelayCommand(p => EditPurchased(p as MaterialRow));
        EditSubmittedCommand = new RelayCommand(p => EditSubmitted(p as MaterialRow));
        EditRequiredCommand = new RelayCommand(p => EditRequired(p as MaterialRow));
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
        _store.BuyRecorded += OnBuyRecorded;
        _store.SubmissionRecorded += (_, done) => PlayCommoditySound(done, isBuy: false);
        _store.DockedAt += OnDockedAt;
        _store.MarketOpened += OnMarketOpened;

        LoadProjects();
        RestoreFromTradeHistory(); // 重启后悬浮窗直接显示最近交易站的欠购清单
        if (_settings.FloatOverlayEnabled) ShowOverlay();
    }

    /// <summary>
    /// 从交易历史恢复上下文（重启后悬浮窗与连续购买序列不依赖本次会话）：
    /// 最近一条交易的站点作为停靠上下文；最近连续 buy 同一商品恢复连续计数。
    /// </summary>
    private void RestoreFromTradeHistory()
    {
        try
        {
            var trades = _repo.GetRecentTrades(30);
            if (trades.Count == 0) return;

            var latest = trades[0];
            _dockedSystem = latest.SystemName;
            _dockedStation = latest.StationName;
        }
        catch
        {
            // 恢复失败不影响启动
        }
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
            StatusText = "日志目录不存在";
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
                WatcherState.Ok => "监听中",
                WatcherState.DirectoryMissing => "日志目录不存在",
                _ => "监听异常",
            };
            StatusColor = state == WatcherState.Ok ? Brushes.MediumSeaGreen : Brushes.Firebrick;
        });
        _watcher.Start();

        if (_watcher.State == WatcherState.Ok)
        {
            StatusText = "监听中";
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
        // 增量更新：商品顺序一致时按位替换（DataGrid 保留行容器，数值滚动/进度条动画生效）；
        // 顺序变化（重导入改需求导致重排）时整体重建
        var sameOrder = MaterialRows.Count == rows.Count &&
                        MaterialRows.Zip(rows).All(p => p.First.Commodity == p.Second.Commodity);
        if (sameOrder)
        {
            for (int i = 0; i < rows.Count; i++) MaterialRows[i] = rows[i];
        }
        else
        {
            MaterialRows.Clear();
            foreach (var r in rows) MaterialRows.Add(r);
        }

        var d = _agg.GetDashboard(pid, _settings.CargoCapacity);

        MaterialCountText = d.MaterialCount.ToString();
        TotalRequiredText = d.TotalRequired.ToString("N0");
        TotalSubmittedText = d.TotalSubmitted.ToString("N0");
        TotalPurchasedText = d.TotalPurchased.ToString("N0");
        TotalPurchasedRemainingText = d.TotalPurchasedRemaining.ToString("N0");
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

        // 今日任务：今日已运 vs 每日目标（预计每天搬运）——欠运黄色、达标/超额绿色
        TodayTaskText = $"{d.TodaySubmitted:N0} 吨";
        TodayTaskColor = d.TonsPerDay > 0
            ? (d.TodaySubmitted >= d.TonsPerDay ? Brushes.MediumSeaGreen : Brushes.Gold)
            : (d.TodaySubmitted > 0 ? Brushes.MediumSeaGreen : Brushes.Gray);

        // 总进度：固定两位小数，颜色 0→100 红→黄→绿渐变；RGB 水流由 TotalProgressEffect 叠加
        TotalProgressText = d.TotalProgress.ToString("F2");
        var main = ComputeProgressColor(d.TotalProgress);
        TotalProgressColor = new SolidColorBrush(main);
        TotalProgressEffect.MainColor = main;

        RefreshOverlay(); // 数据变化时同步悬浮窗欠购清单
    }

    /// <summary>进度 0..100 颜色渐变：红 #E5484D → 黄 #FFB020 → 绿 #4CAF50（与主题色一致）。</summary>
    private static Color ComputeProgressColor(double progress)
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
        return Color.FromRgb((byte)r, (byte)g, (byte)b);
    }

    /// <summary>按比例混合两色（用于生成柔和的流光色）。</summary>
    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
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

    /// <summary>手动修改勾选站点需求：输入新需求总数，按当前各站占比分配
    /// （殖民站升级 / 清单变化时用；某站分到 0 则退出参与）。</summary>
    public void EditRequired(MaterialRow? row)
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

        var dialog = new EditRequiredDialog(row.DisplayName, lines)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        var newTotal = dialog.NewTotal;
        var oldTotal = lines.Sum(l => l.Demand.Required);
        if (newTotal == oldTotal) return;

        // 按原占比分配（向下取整，尾差补到最后一个站保证总和精确）
        long allocated = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            long share = i < lines.Count - 1
                ? (long)((double)lines[i].Demand.Required / oldTotal * newTotal)
                : newTotal - allocated;
            if (i < lines.Count - 1) allocated += share;
            _repo.UpsertDemand(lines[i].Station.Id, row.Commodity, row.DisplayName, share);
        }
        RefreshData();
        AppendLog($"✏️ 手动修改「{row.DisplayName}」需求: {oldTotal:N0} → {newTotal:N0}");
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

        var dialog = new AddRecordDialog(stations, _settings.CargoCapacity, _repo.GetDemands,
            // 材料后缀「已购」数据源：当前工程库存（归属模式）
            c => _repo.GetAllStock(ActiveProject.Id, _settings.StockIsolated)
                .FirstOrDefault(s => s.Commodity == c)?.Quantity ?? 0)
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };
        if (dialog.ShowDialog() != true) return;

        if (dialog.RecordType == 1)
        {
            // 购买：库存池累加（记入当前工程），不写站点进度/每日提交量
            _repo.AddStock(dialog.CommodityKey, dialog.DisplayName, dialog.Amount);
            RefreshData();
            AppendLog($"➕ 添加记录: 购买 {dialog.DisplayName} ×{dialog.Amount:N0}（记入当前工程库存）");
            var buyDone = false;
            if (ActiveProject is { } buyProj)
            {
                var row = _agg.GetMaterialRows(buyProj.Id)
                    .FirstOrDefault(r => r.Commodity == dialog.CommodityKey);
                // 购买完成 = 本次购买使「已购买」跨过需求 100%
                buyDone = row != null && row.Required > 0 &&
                       row.PurchasedDisplay - dialog.Amount < row.Required &&
                       row.PurchasedDisplay >= row.Required;
            }
            PlayCommoditySound(buyDone, isBuy: true);
            return;
        }

        _repo.RecordSubmission(dialog.StationId, dialog.CommodityKey, dialog.DisplayName, dialog.Amount);
        RefreshData();
        AppendLog($"➕ 添加记录: 提交 {dialog.DisplayName} ×{dialog.Amount:N0} → {dialog.StationName}（已提交追加、库存扣减）");
        // 手动补记 = 提交事件：本次提交使「已提交」跨过勾选站点需求 100% 才算完成
        var done = false;
        if (ActiveProject is { } proj)
        {
            var row = _agg.GetMaterialRows(proj.Id).FirstOrDefault(r => r.Commodity == dialog.CommodityKey);
            done = row != null && row.Required > 0 &&
                   row.Submitted - dialog.Amount < row.Required && row.Submitted >= row.Required;
        }
        PlayCommoditySound(done, isBuy: false);
    }

    /// <summary>事件音效：completedNow = 本次事件（购买/提交）正好使其目标跨过需求 100%。
    /// 完成只看本事件类型对应进度（提交不看购买量），跨过门槛仅触发一次；切 UI 线程播放。</summary>
    private void PlayCommoditySound(bool completedNow, bool isBuy)
    {
        var kind = completedNow ? SoundKind.Complete : (isBuy ? SoundKind.Buy : SoundKind.Submit);
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => SoundService.Play(kind));
    }

    // ---------- 购买辅助：悬浮窗 + 音效 ----------

    /// <summary>购买成功：播放音效（完成判定由事件层计算）。</summary>
    private void OnBuyRecorded(string commodity, bool completed)
    {
        PlayCommoditySound(completed, isBuy: true);
    }

    /// <summary>停靠：刷新悬浮窗。</summary>
    private void OnDockedAt(string system, string station)
    {
        _dockedSystem = system;
        _dockedStation = station;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshOverlay);
    }

    /// <summary>市场数据就绪（停靠后自动输出）：刷新悬浮窗。</summary>
    private void OnMarketOpened(string system, string station)
    {
        _dockedSystem = system;
        _dockedStation = station;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshOverlay);
    }

    private Window? _attachedMain; // 已挂接激活/失活事件的主窗口（防重复订阅）

    /// <summary>挂接主窗口激活/失活事件（幂等；主窗口晚于 VM 构造创建，须在窗口 Show 后调用一次）。</summary>
    public void AttachOverlayToMainWindow()
    {
        AttachOverlayEvents();
        // 挂接时立即应用当前状态（如主窗口已激活且悬浮窗锁定 → 隐藏）
        if (System.Windows.Application.Current?.MainWindow is { IsActive: true } && _overlay is { Locked: true })
            _overlay.Hide();
    }

    private void ShowOverlay()
    {
        if (_overlay is null)
        {
            _overlay = new FloatingOverlayWindow();
            _overlay.Closed += (_, _) => _overlay = null;
            _overlay.Moved += SaveOverlayPosition; // 拖动结束 → 持久化位置
            _overlay.LockStateChanged += () => // 悬浮窗按钮锁定 → 写设置
            {
                _settings.FloatOverlayLocked = true;
                _db.WriteSettings(_settings);
            };
        }
        AttachOverlayEvents(); // 主窗口可能晚于 VM 构造创建，须幂等挂接
        _overlay.Locked = _settings.FloatOverlayLocked;
        _overlay.RestorePosition(_settings.FloatOverlayX, _settings.FloatOverlayY);
        RefreshOverlay();
        // 锁定 + 主窗口激活 → 隐藏（不遮挡操作）；未锁定（拖动/操作态）→ 始终显示
        if (System.Windows.Application.Current?.MainWindow is { IsActive: true } && _overlay.Locked)
            _overlay.Hide();
        else if (!_overlay.IsVisible)
            _overlay.Show();
    }

    /// <summary>挂接主窗口激活/失活事件（幂等）：锁定态在主窗口激活时隐藏、
    /// 失活（游戏/后台）恢复显示；未锁定态始终显示以便拖动。</summary>
    private void AttachOverlayEvents()
    {
        if (System.Windows.Application.Current?.MainWindow is not { } main || _attachedMain == main) return;
        _attachedMain = main;
        main.Activated += (_, _) =>
        {
            if (_overlay is { Locked: true }) _overlay.Hide();
        };
        main.Deactivated += (_, _) =>
        {
            if (!_floatOverlayEnabled || _overlay is null || _purchasedDone) return;
            RefreshOverlay(); // 恢复显示前刷新（隐藏期间内容可能已过期）
            if (!_overlay.IsVisible) _overlay.Show();
        };
    }

    /// <summary>设置保存后应用悬浮窗状态（显示开关/锁定/位置）。</summary>
    private void ApplyOverlaySettings()
    {
        if (_settings.FloatOverlayEnabled) ShowOverlay();
        else _overlay?.Close();
    }

    /// <summary>悬浮窗拖动结束：持久化位置。</summary>
    private void SaveOverlayPosition()
    {
        if (_overlay is null) return;
        _settings.FloatOverlayX = _overlay.Left;
        _settings.FloatOverlayY = _overlay.Top;
        _db.WriteSettings(_settings);
    }

    /// <summary>刷新悬浮窗内容（勾选站点分组欠购清单，始终有数据；须在 UI 线程调用）。
    /// 窗口隐藏（主窗口激活）期间同样刷新，恢复显示时内容即最新。</summary>
    private void RefreshOverlay()
    {
        if (_overlay is null) return;
        var pid = ActiveProject?.Id ?? 0;
        if (pid == 0)
        {
            _overlay.UpdateGroups("本站欠购", []);
            return;
        }
        try
        {
            var groups = _agg.GetShortfallGroups(pid, _dockedSystem, _dockedStation, maxRows: 5);
            if (groups.Count == 0)
            {
                // 采购完毕：显示「采购完毕」提示后隐藏，直到再次出现欠购清单
                if (!_purchasedDone)
                {
                    _purchasedDone = true;
                    _overlay.UpdateGroups("采购完毕", []);
                    if (!_overlay.IsVisible) _overlay.Show();
                    _doneHideTimer.Stop();
                    _doneHideTimer.Start();
                }
                return;
            }
            _purchasedDone = false;
            _doneHideTimer.Stop();

            string title;
            if (groups.Any(g => g.Label is null))
            {
                // 本站相关（本站需求/本站确认有售）的商品存在 → 标题带站名
                title = _dockedStation.Length > 0 ? $"欠购清单 · {_dockedStation}" : "欠购清单";
            }
            else if (groups.Count == 1 && groups[0].Label is { } label)
            {
                // 无本站相关商品 → 来源标签直接作标题（诚实标注），取消分割线
                title = label;
                groups = [new ShortfallGroup(null, groups[0].Rows)];
            }
            else
            {
                title = "欠购清单";
            }
            _overlay.UpdateGroups(title, groups);
        }
        catch
        {
            // 刷新失败不影响主流程
        }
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
            ImportRows(rows);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导入失败: {ex.Message}", "导入错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    /// <summary>粘贴导入：多行文本（格式与 CSV 文件一致），复用同一落库路径。</summary>
    private void PasteImport()
    {
        if (ActiveProject is null) return;
        var dialog = new PasteImportDialog { Owner = System.Windows.Application.Current.MainWindow };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var rows = ImportExportService.ParseDemandCsvText(dialog.InputText);
            if (rows.Count == 0)
            {
                System.Windows.MessageBox.Show("未解析到有效数据行。", "导入失败",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }
            ImportRows(rows);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导入失败: {ex.Message}", "导入错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    /// <summary>导入落库共用：无站名列时选目标站，按站名/星系匹配或新建站点，自动勾选新站。</summary>
    private void ImportRows(List<ImportExportService.CsvDemandRow> rows)
    {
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
            ApplyOverlaySettings(); // 悬浮窗显示/锁定/位置即时生效
            RestartWatcher();
            RefreshData();
            AppendLog("⚙️ 设置已更新");
        }
    }
}

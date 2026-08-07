# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

Colonization Tracker 是《Elite: Dangerous》殖民地建设工程的物流统计助手（C# / .NET 9 / WPF 桌面应用）。它实时解析游戏 Journal 日志（`%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous\*.log`），自动追踪「买入 → 库存池 → 目标站卖出 → 建站进度」，无需游戏 API 或网联。界面为深色三栏布局（左：工程/站点导航；中：合并材料表格；右：看板统计）。

## 常用命令

```powershell
# 在 src 目录下执行
dotnet build -c Release                    # 构建全部
dotnet test                                # 运行全部测试
dotnet test --filter "FullyQualifiedName~JournalEventStore"   # 运行单个测试类/方法

# 运行主应用（WPF 窗口）
dotnet run --project ColonizationTracker -c Release

# 运行日志模拟器（无游戏时的调试工具）
dotnet run --project ColonizationTracker.Simulator -c Release -- --scenario full
# --scenario 可选 full（默认，完整物流场景）/ catchup（多历史文件追读）/ loop（仅位置噪声）
```

发布：自包含单文件（`-r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true`，约 61MB）或框架依赖单文件（`-p:SelfContained=false`，约 2.5MB，目标机需 .NET 9 Desktop Runtime）。注意 WPF 不支持 Trimmed（SDK 报 NETSDK1168，属预期）。

## 解决方案结构（src/）

四个项目，根目录有 `ColonizationTracker.sln`，根目录构建即可：

- **ColonizationTracker/** — WPF 主应用（`net9.0-windows`，外部依赖 `Microsoft.Data.Sqlite` + HtmlAgilityPack）。分层：
  - `Data/` — `DatabaseService`（SQLite 连接管理 + user_version 迁移，`Migrations` 数组追加即加版本）、`JournalEventStore`（日志事件 → 数据库的业务规则层）、`ProjectRepository`（工程/站点/需求 CRUD）
  - `Journal/` — `JournalParser`（JSONL 行解析）、`JournalWatcher`（`FileSystemWatcher` 监听 + 150ms 去抖 + 断行缓冲 + 文件游标持久化）
  - `Services/` — `AggregationService`（勾选站点合并查询 + 看板计算）、`ImportExportService`（CSV 清单导入 / JSON 工程导入导出）
  - `ViewModels/` — `MainViewModel` 手写 MVVM（无框架，`ObservableObject` 基类，`SetField` 通知）
  - `Views/` — 主窗口 + 弹窗对话框；`Themes/Dark.xaml` 深色主题
- **ColonizationTracker.Materials/** — Inara 抓取纯类库（`net9.0`，唯一依赖 HtmlAgilityPack，不引用主应用避免拖入 WPF 依赖链）。`ColonisationService` 三条检索链路编排（A: CMDR → 该人全部殖民工程；B: 星系 → 全部殖民站；C: 单站）+ 多模态 URL 统一入口 `FetchAsync`/`FetchManyAsync`（自动识别 cmdr / starsystem / station / station-depot 链接，同星系合并）；`InaraClient`（串行请求 + 1.5~3s 随机间隔 + 指数退避重试 + 20 分钟磁盘缓存 + 代理检测）；`InaraParser`（选择器集中常量区，表头文本→列索引映射免疫列重排）；`MaterialsExporter`（设计文档 4.2 JSON 模板 + `ToCsvRows` 需求行，默认取剩余量）
- **ColonizationTracker.Simulator/** — 无游戏时伪造 ED Journal 日志（`net9.0`，不依赖主应用），每次运行还生成 `需求清单模板.csv`（19 种建站材料，可直接导入应用）
- **ColonizationTracker.Tests/** — xUnit，引用主应用、Materials 与模拟器项目；`TestDb` 是测试辅助（临时库 + 构建器），所有测试用它而非 mock

## 核心业务规则（改前必读）

数据流：`JournalWatcher` 读新行 → `JournalParser.TryParseLine`（坏行返回 null 记警告）→ `MainViewModel` 转交 `JournalEventStore.Handle` → 事务写库 → `DataChanged` 事件触发 UI 刷新。

**商品归一化是关键**：ED 日志 `Type` 为小写去空格（`cmmcomposite`），而 CSV/显示名为 `CMM Composite`。所有 DB 查询、比较、事务参数必须用 `JournalParser.NormalizeKey()` 的 key；`DisplayName` 仅用于显示。破坏这一点会导致买卖匹配失败或数据错记。`ColonisationContribution` 的 `Name` 是本地化 key（`$Steel_name;`），解析器用 `ExtractInternalName` 提取内部名后再归一化。

- **MarketBuy** → 累加 `StockItems`（全局库存池，`ON CONFLICT(Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity`）。默认启用「仅记录激活工程清单内商品」过滤（设置 `FilterMarketBuyToProject` 可关）。
- **提交记账（MarketSell 与 `ColonisationContribution`）** → 共用 `JournalEventStore.SubmitCommodity`：严格校验，任一不满足则警告并忽略：当前停靠位置（`JournalEventStore` 内存态 `_dockedKey`，由 Docked/Location/FSDJump 维护）∈ 激活工程站点 ∧ 商品 ∈ 该站需求清单。匹配成功后**同一事务内**原子执行「`StationDemands.Submitted + n`」与「库存池 `-n`」。注意：真实游戏的殖民地提交事件是 **`ColonisationContribution`**（`Contributions` 数组，一次可含多种材料，逐项记账），`MarketSell` 仅是兼容保留。
- **殖民船站名**：殖民船 Docked 的 `StationName` 带 `$EXT_PANEL_ColonisationShip; ` 前缀（如 `"$EXT_PANEL_ColonisationShip; Conti Depot"`），解析器在 `CleanStationName` 中剥离前缀后再与站点名匹配——新增站点名请用剥离后的真实名称。
- **站点别名/描述**（迁移 v3）：`Stations.Alias` 仅用于 UI 显示（`Station.DisplayName` 别名优先），`Description` 为位置备注（如 "5 A"），日志匹配**始终用真实站名 `Name`**——不要在匹配逻辑中使用别名。JSON 导入导出已含这两列。
- **透支智能处理**：库存池允许为负（负值 = 日志缺失买入时玩家直接提交的透支量，红色显示）。「欠购」= `max(0, 需求 - 已提交 - max(0, 库存))`，透支部分不计入可用持仓。此逻辑在 `AggregationService.GetMaterialRows` 与 `JournalEventStore.HandleSell` 中保持一致。
- **首次运行只追读最新日志文件**（ED 文件名含 UTC 时间戳+序号，字典序即时间序），历史文件游标直接置为文件长度，防止重启后数据翻倍。已读偏移持久化在 `FileCursors` 表，`JournalWatcher.LoadCursors` 仅加载磁盘上仍存在的文件。
- 手动修正（双击表格「已购买」/「已提交」、右键菜单）直接写库并即时刷新，不走日志事件。**双击处理器必须用 `FindAncestor<DataGridCell>`（`e.OriginalSource` 是最深文本元素，单元格是祖先）——`FindVisualChild` 会永远返回 null 导致弹窗打不开**。DataGrid 为 `IsReadOnly="True"`，所有列的单元格内联编辑已禁用，修改仅走弹窗。顶栏「➕ 添加记录」弹窗（`AddRecordDialog`）补记一次完整运输：选站点/材料/数量（趟数 × 运力或材料总数），`ProjectRepository.RecordSubmission` 事务内原子执行「已提交 +N / 库存 -N（允许透支）/ 每日提交量 +N」——与日志事件记账同语义，**追加而非覆写**。注意：弹窗 XAML 中勿在 `IsSelected` 等属性上触发事件回调（InitializeComponent 期间后续控件尚未创建，`RecalcPreview` 已有 null 防御）。
- **今日任务**（迁移 v4）：`DailySubmissions(Date, Amount)` 按本地日期累加提交吨数——日志提交事件用事件时间戳转本地日期，添加记录默认当天；看板「今日已运」对比每日目标（`DashboardData.TonsPerDay`），欠运黄色（Gold）、达标/超额绿色（MediumSeaGreen）。手动修正（覆写已提交）**不**计入每日量。
- **展示语义**：「已购买」列显示 `max(净持仓, 已提交)`（`PurchasedDisplay`）——购买后提交使净持仓归零时仍显示购买量，透支时并入提交量（库存也是买来的）；内部计算（欠购/透支判断 `Purchased`）始终用真实净持仓。「总进度」= 总提交/总需求（`DashboardData.TotalProgress`），数值两位小数，颜色 0→100 红→黄→绿渐变（`MainViewModel.ProgressBrush`），`%` 固定 TextDim 色。

## Inara 抓取（改前必读）

数据流：主窗口「🌐 Inara 抓取」按钮 → `InaraFetchDialog`（多行 URL 输入，每行一个来源，可混合三种类型）→ `ColonisationService.FetchManyAsync`（逐条识别分发、同星系合并）→ 预览 → 「导入数据库（自动建工程）」按钮。

- **多模态 URL 识别**（`InaraUrls.TryExtractCmdrId|SystemId|StationId` + `FetchOneCoreAsync` 分发）：`/elite/cmdr/` 或 `cmdr-architect/` → 链路 A（拉取该 CMDR 全部殖民工程）；`/elite/starsystem/` 或 `starsystem-stations/` → 链路 B（单星系，星系名从列表页 title 提取）；`/elite/station/` 或 `station-depot/` → 链路 C（单站，星系名/ID 从 depot 页 title 与星系链接提取）。裸 ID/名称请走专用方法，统一入口要求 URL 形态。
- **自动建工程语义**：导入时按抓取到的**星系名**逐个找工程（`GetProjects()` 遍历比对），存在 → 合并（`ImportDemands` 已按 StationName+SystemName 合并，命中站 `UpsertDemand`，缺失站 `AddStation`），不存在 → `CreateProject(星系名)` 新建。新建站点 ID 经 `DialogResult=true` 返回主 VM 统一勾选刷新。**不要**在对话框内刷新 UI——主 VM 在 `ShowDialog()` 返回后统一 `LoadStations` + 勾选 + `RefreshData`。
- **殖民站过滤阈值 16**（`ColonisationMaterials.IsColonisationStation`）：材料匹配标准集（19 种），或无数据时名称特征兜底；阈值防普通站 depot（Anotidaishe 10/19、Kirtley 15/19 等杂项需求表）混入。链路 A/B 用该过滤，链路 C（显式站点）不过滤。
- **总进度取数据聚合**：ΣDelivered/ΣRequired×100（`InaraParser.ComputeOverallProgress`），页面 itempairvalue 文本仅兜底——行 Progress "100%" 会污染文本兜底（Fallows 4 种材料 100% 曾误判）。
- **限流与调试**：请求间隔 1.5~3s（`EnableRateLimitDelay` 测试关），同任务最小 30s 间隔守卫（`GuardChainInterval`）；503/429 指数退避（尊重 `Retry-After` 头）；页面缓存 20 分钟（exe 旁 `inara_cache`，只读回退 %TEMP%）。解析失败自动 `SaveDebugHtml` 到 `%TEMP%\inara_debug\`——Inara 有 Cloudflare 防护（浏览器 UA 会 503 + Retry-After:3600，无 UA 反而 200），选择器校准靠真实 DOM 样本，**改动 `InaraParser` 选择器前先看该目录或 Fixtures**。
- 需求导入只写 `Required`（默认取剩余量，不写已提交）——`ToCsvRows` 跳过已完工站点与剩余 0 行；若导总量玩家后续提交会超额。

## 数据库与并发约定

- `colonization.db` 位于 exe 所在目录（便携），已 gitignore。开发版与发布版是两份独立数据。
- WAL 模式；**单写者连接**（`DatabaseService` 的 `_writer` + 锁，供监听线程独占使用）＋ 读连接按需创建（`OpenReader()`，调用方必须 Dispose）。`JournalEventStore` 仅被日志监听线程调用，自身不参与并发。
- 写操作一律经 `_db.InTransaction(...)`；每个连接必须 `PRAGMA foreign_keys=ON`。
- 迁移：`DatabaseService.Migrations` 数组按序执行，`PRAGMA user_version` 记录版本——新表结构在数组尾部追加，不要修改已有条目。
- 数据库损坏（SQLite 错误码 11/26）抛 `DatabaseCorruptException`，上层提示用户备份 `.corrupt` 后重建，绝不静默删库。
- `AggregationService` 接收 `Func<DateTime>` 时钟注入，测试可传固定日期。

## 测试注意

- `JournalWatcherIntegrationTests` 与 `SimulatorScenarioTests` 是真实文件系统级集成测试：均直接引用主应用与模拟器库（不启动进程），用 `JournalWatcher` 追读临时目录（`%TEMP%\ct_watch_*`）中写入的模拟场景日志验证 E2E。`TestDb` 的临时库位于 `%TEMP%\ct_tests`。
- 修改模拟器场景（`Scenarios.Full` 等）时需同步 `SimulatorScenarioTests` 的断言，两者按步骤序号一一对应。
- **Inara 测试零网络**：`InaraLiveFixtureTests`（11 个）回放 `Tests/Fixtures/inara_cache/` 的真实缓存页面（`FakeHttpMessageHandler` 路由 + `EnableRateLimitDelay=false`），验证多模态 URL 识别与全链路。新增真实页面时：把探针缓存 `%TEMP%\ct_inara_probe` 的 `inara_cache/*.json` 整体拷入 Fixtures 即可，不必联网。

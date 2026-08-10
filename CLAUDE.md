# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概述

Colonization Tracker 是《Elite: Dangerous》殖民地建设工程的物流统计助手（C# / .NET 9 / WPF 桌面应用）。它实时解析游戏 Journal 日志（`%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous\*.log`），自动追踪「买入 → 库存池 → 目标站卖出 → 建站进度」，无需游戏 API 或网联。界面为深色三栏布局（左：工程/站点导航；中：合并材料表格；右：看板统计），另有**屏幕右侧悬浮窗**（欠购清单，鼠标穿透）与**事件音效**（购买/提交/完成）。

## 常用命令

```powershell
# 在 src 目录下执行
dotnet build -c Release                    # 构建全部
dotnet test                                # 运行全部测试（当前 228 个）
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
  - `Data/` — `DatabaseService`（SQLite 连接管理 + user_version 迁移，`Migrations` 数组追加即加版本，当前 v1~v8）、`JournalEventStore`（日志事件 → 数据库的业务规则层）、`ProjectRepository`（工程/站点/需求 CRUD + 库存）
  - `Journal/` — `JournalParser`（JSONL 行解析）、`JournalWatcher`（`FileSystemWatcher` 监听 + 150ms 去抖 + 断行缓冲 + 文件游标持久化）
  - `Services/` — `AggregationService`（勾选站点合并查询 + 看板 + 悬浮窗分组清单）、`ImportExportService`（CSV 清单导入 / 粘贴文本导入 / JSON 工程导入导出）、`SoundService`（嵌入资源 mp3 音效）、`TitleBarHelper`（弹窗深色标题栏）、`BuyStreakTracker`（已删除，见历史）、`FlowEffect`（总进度 RGB 水流动效）
  - `ViewModels/` — `MainViewModel` 手写 MVVM（无框架，`ObservableObject` 基类，`SetField` 通知）
  - `Views/` — 主窗口 + 弹窗对话框 + `FloatingOverlayWindow`（悬浮窗）+ `Themes/Dark.xaml` 深色主题
- **ColonizationTracker.Materials/** — Inara 抓取纯类库（`net9.0`，唯一依赖 HtmlAgilityPack，不引用主应用避免拖入 WPF 依赖链）。`ColonisationService` 三条检索链路编排（A: CMDR → 该人全部殖民工程；B: 星系 → 全部殖民站；C: 单站）+ 多模态 URL 统一入口 `FetchAsync`/`FetchManyAsync`（自动识别 cmdr / starsystem / station / station-depot 链接，同星系合并）；`InaraClient`（串行请求 + 1.5~3s 随机间隔 + 指数退避重试 + 20 分钟磁盘缓存 + 代理检测）；`InaraParser`（选择器集中常量区，表头文本→列索引映射免疫列重排）；`MaterialsExporter`（设计文档 4.2 JSON 模板 + `ToCsvRows` 需求行，默认取剩余量）
- **ColonizationTracker.Simulator/** — 无游戏时伪造 ED Journal 日志（`net9.0`，不依赖主应用），每次运行还生成 `需求清单模板.csv`（19 种建站材料，可直接导入应用）
- **ColonizationTracker.Tests/** — xUnit，引用主应用、Materials 与模拟器项目；`TestDb` 是测试辅助（临时库 + 构建器），所有测试用它而非 mock

## 核心业务规则（改前必读）

数据流：`JournalWatcher` 读新行 → `JournalParser.TryParseLine`（坏行返回 null 记警告）→ `MainViewModel` 转交 `JournalEventStore.Handle` → 事务写库 → `DataChanged` 事件触发 UI 刷新。

**商品归一化是关键**：ED 日志 `Type` 为小写去空格（`cmmcomposite`），而 CSV/显示名为 `CMM Composite`。所有 DB 查询、比较、事务参数必须用 `JournalParser.NormalizeKey()` 的 key；`DisplayName` 仅用于显示。`NormalizeKey` = 小写 + **只保留字母数字**（连字符/下划线一并剔除，如 `"Non-Lethal Weapons"` → `nonlethalweapons`）。破坏这一点会导致买卖匹配失败或数据错记。`ColonisationContribution` 的 `Name` 是本地化 key（`$Steel_name;`），解析器用 `ExtractInternalName` 提取内部名后再归一化。

- **MarketBuy** → 累加 `StockItems`（**归属当前激活工程**，`ON CONFLICT(ProjectId, Commodity) DO UPDATE SET Quantity = Quantity + excluded.Quantity`）。默认启用「仅记录激活工程清单内商品」过滤（设置 `FilterMarketBuyToProject` 可关）。
- **提交记账（MarketSell 与 `ColonisationContribution`）** → 共用 `JournalEventStore.SubmitCommodity`：严格校验，任一不满足则警告并忽略：当前停靠位置（`JournalEventStore` 内存态 `_dockedKey`，由 Docked/Location/FSDJump 维护）∈ 激活工程站点 ∧ 商品 ∈ 该站需求清单。匹配成功后**同一事务内**原子执行「`StationDemands.Submitted + n`」与「库存池 `-n`」。注意：真实游戏的殖民地提交事件是 **`ColonisationContribution`**（`Contributions` 数组，一次可含多种材料，逐项记账），`MarketSell` 仅是兼容保留。
- **提交默认已购买（库存永不为负）**：提交时若库存不足（日志缺失买入、历史透支为负），先自动补记购买缺口 `max(0, count - 库存)`（含负库存一并补平），再扣减——`库存' = max(库存 - count, 0)`。最终「总购买 = 总提交 + 净库存」，「欠购」= `max(0, 需求 - 已提交 - max(0, 库存))`，提交完自然归 0。补购 Info 消息带「自动补记购买 N」。**旧版"透支为负"逻辑已废弃**——历史负库存会在下次提交该商品时自动补平。
- **完成判定（音效 + 忽略）**：`BuyRecorded`/`SubmissionRecorded` 事件参数 (商品 key, completedNow)，completedNow = **本次事件正好使其目标跨过需求 100%**（事件前 < 100% ∧ 事件后 ≥ 100%，按勾选站点总和）。提交只看提交进度、购买只看购买量（超买不触发），跨过门槛仅触发一次。**双达成忽略**：勾选站点「已提交 ≥ 需求」且「已购买 ≥ 需求」后，后续购买/提交事件整体忽略（警告「该材料已达成目标」，不记账不响音），手动「添加记录」不受此规则限制。
- **库存归属购买时的勾选工程**：`StockItems.ProjectId`（购买/提交/补记时的 `activeProjectId`；`ProjectId=0` = 未激活工程的全局兜底，任何工程查询都计入）。设置 `StockIsolated`（默认 true）：归属模式查询只看当前工程（`AND (ProjectId=@p OR ProjectId=0)`），合并模式看全部（标量子查询 `SUM(Quantity)`，避免 JOIN 翻行）。**改库存读写 SQL 时四处理论点必须同步**：`JournalEventStore`（HandleBuy upsert、SubmitCommodity 补购/扣减、完成判定读取）、`ProjectRepository`（GetStock/GetAllStock/SetStockQuantity/RecordSubmission/AddStock）、`AggregationService`（GetMaterialRows 标量子查询、GetStationShortfalls）、悬浮窗/看板均走聚合自动继承。`ProjectRepository.GetStock` 是全局合并 SUM（测试辅助用）。
- **殖民船站名**：殖民船 Docked 的 `StationName` 带 `$EXT_PANEL_ColonisationShip; ` 前缀（如 `"$EXT_PANEL_ColonisationShip; Conti Depot"`），解析器在 `CleanStationName` 中剥离前缀后再与站点名匹配——新增站点名请用剥离后的真实名称。
- **站点别名/描述**（迁移 v3）：`Stations.Alias` 仅用于 UI 显示（`Station.DisplayName` 别名优先），`Description` 为位置备注（如 "5 A"），日志匹配**始终用真实站名 `Name`**——不要在匹配逻辑中使用别名。JSON 导入导出已含这两列。
- **交易历史**（迁移 v6，`TradeHistory` 表）：每次成功购买/提交写一条（时间/类型/商品/数量/星系/站名）。用途：① 悬浮窗启动恢复最近交易站；② 「本站确认有售」= 该站购买记录证明；③ 悬浮窗排序（最近购买在前）。被忽略的事件不写。
- **首次运行只追读最新日志文件**（ED 文件名含 UTC 时间戳+序号，字典序即时间序），历史文件游标直接置为文件长度，防止重启后数据翻倍。已读偏移持久化在 `FileCursors` 表，`JournalWatcher.LoadCursors` 仅加载磁盘上仍存在的文件。
- **手动修正**（双击表格「已购买」/「已提交」/「需要」、右键菜单）直接写库并即时刷新，不走日志事件。**双击处理器必须用 `FindAncestor<DataGridCell>`（`e.OriginalSource` 是最深文本元素，单元格是祖先）——`FindVisualChild` 会永远返回 null 导致弹窗打不开**。DataGrid 为 `IsReadOnly="True"`，所有列的单元格内联编辑已禁用，修改仅走弹窗。**右键菜单的 `ContextMenu.PlacementTarget` 是 DataGrid/ListBox 宿主本身（不是右键的单元格/行）**——必须用 `PreviewMouseRightButtonDown` 从 `e.OriginalSource` 向上找 `DataGridCell`/`ListBoxItem` 并记录到字段（`_contextRow`/`_contextStation`），菜单项点击时读取该字段。顶栏「➕ 添加记录」弹窗（`AddRecordDialog`）补记一次操作，**记录类型可选**：提交 =「已提交 +N / 库存 -N（不足自动补购买）/ 每日提交量 +N」，购买 =「库存 +N（`ProjectRepository.AddStock`）」；材料后缀随类型智能显示（提交「已交」/ 购买「已购」= 当前工程库存 + 该站已交）；模式可选「趟数 × 运力」或「材料总数」。与日志事件记账同语义，**追加而非覆写**。注意：弹窗 XAML 中勿在 `IsSelected` 等属性上触发事件回调（InitializeComponent 期间后续控件尚未创建，`RecalcPreview` 已有 null 防御）。
- **需求修改**（双击表格「需要」列或右键）：`EditRequiredDialog` 输入新需求总数，按当前各站占比分配（向下取整、尾差补最后一站），某站分到 0 则退出参与。
- **今日任务**（迁移 v4）：`DailySubmissions(Date, Amount)` 按本地日期累加提交吨数——日志提交事件用事件时间戳转本地日期，添加记录默认当天；看板「今日已运」对比每日目标（`DashboardData.TonsPerDay`），欠运黄色（Gold）、达标/超额绿色（MediumSeaGreen）。手动修正（覆写已提交）**不**计入每日量。
- **展示语义**：「已购买」列显示 `max(0, 净持仓) + 已提交`（精确购买量；历史负持仓归零兜底）；内部计算（欠购/完成判定）始终用真实净持仓。「总进度」= 总提交/总需求（`DashboardData.TotalProgress`），数值两位小数，颜色 0→100 红→黄→绿渐变（`MainViewModel.ComputeProgressColor`），`%` 固定 TextDim 色。
- **总进度 RGB 水流动效**：`FlowEffect.cs` 是 WPF `ShaderEffect`（`FlowEffect.fx` 为 HLSL 源码，`FlowEffect.ps` 是 fxc 编译产物并嵌入资源——改 HLSL 后需 `fxc /T ps_3_0 /E main /Fo FlowEffect.ps FlowEffect.fx` 重新编译）。`MainColor`（进度主体色）由 VM 刷新时更新，`Time`（0→1 循环 4s）由 MainWindow Loaded 代码动画驱动。着色器在主体色上叠加柔和彩虹波动（强度 0.3），GPU 不支持时 WPF 自动降级为纯色显示。注意：**Freezable 内嵌对象的 `x:Name` 无法被 `Storyboard.TargetName` 命中、绑定也无法用 `RelativeSource`**——effect 实例由 VM 暴露属性、XAML 绑定 `Effect="{Binding TotalProgressEffect}"`。
- **事件音效**（`SoundService`，sound/*.mp3 嵌入资源，首次播放解压 `%TEMP%\ct_sounds`）：购买 → buy.mp3、提交 → submit.mp3、**完成（completedNow=true）→ complete.mp3 且覆盖前两者**。由 VM 的 `PlayCommoditySound(completedNow, isBuy)` 经 `Dispatcher.BeginInvoke` 在 UI 线程播放（MediaPlayer 依赖 STA）；「添加记录」手动补记也按类型判定完成音。
- **悬浮窗**（`FloatingOverlayWindow`）：设置「显示悬浮窗」开启后常驻，**未锁定可拖动 + 点 🔓 锁定**（锁定 = `WS_EX_TRANSPARENT` 鼠标穿透，仅设置可解锁）；位置拖动后持久化（`floatOverlayX/Y`，NaN=默认右缘顶部）；**主窗口激活时锁定态隐藏、失活恢复**（未锁定始终显示）；全部欠购归零时显示「采购完毕」3 秒后隐藏（`_purchasedDone` 标志防失活恢复拉回）。内容 = 勾选站点欠购，**分组防站名误导**：组 1（标题下，无分割线）= 本站需求清单 ∪ 本站购买记录证明的商品（购买过的按最近购买在前）；组 2（分割线「其它站需求」）= 其余欠购；无组 1 时标签直接作标题。每组最多 5 条，买够（欠购≤0）自动消失。数据源 `AggregationService.GetShortfallGroups(projectId, system, station, maxRows)`；**务必注意 `main.Activated/Deactivated` 挂接时机**——`MainViewModel` 构造时 `MainWindow` 尚未创建，须由 `App.OnStartup` 在 `window.Show()` 后调用 `_vm.AttachOverlayToMainWindow()`（幂等），否则悬浮窗永久隐藏。
- **Inara 商品目录**：`commoditys.json`（256 种商品 id/name/url）嵌入资源随单文件发布；`CommodityCatalog` 静态服务按归一化 key 索引（`TryGet` 内部归一化，大小写/空白不敏感）。材料表格右键「🔍 在 Inara 查询购买点」→ `inara.cz/elite/commodities/?formbrief=1&pi1=1&pa1[]={id}&ps1={星系名}`（星系名 = 激活工程名），「🌐 商品主页」→ `inara.cz{url}`；`Process.Start(UseShellExecute=true)` 打开浏览器。注意 JSON 反序列化需 `PropertyNameCaseInsensitive`（键为小写）。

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
- **迁移版本 v1~v8**（`DatabaseService.Migrations` 数组按序执行，`PRAGMA user_version` 记录）：v1 初始结构、v2 FileCursors、v3 Stations 别名/描述、v4 DailySubmissions、v5 商品 key 规范化（去连字符，注意其 `ON CONFLICT` 用无列名写法——v8 改唯一键后 `ON CONFLICT(Commodity)` 在重跑时失效）、v6 TradeHistory、v7 悬浮窗强制开启、v8 **StockItems 加 ProjectId 并重建表**（`UNIQUE(ProjectId, Commodity)`，旧数据回填 activeProjectId；整表重建天然幂等）。**迁移脚本必须幂等**——测试会回退 `user_version` 后重建连接重跑迁移（`MigrationV5/V7/V8` 测试），新表用 `CREATE TABLE IF NOT EXISTS`，改表用整表重建。**迁移时旧表结构假设可能被后续迁移破坏**（v5 依赖旧 StockItems 唯一键），新增迁移前先检查历史脚本在新表结构下是否仍可重放。
- WAL 模式；**单写者连接**（`DatabaseService` 的 `_writer` + 锁，供监听线程独占使用）＋ 读连接按需创建（`OpenReader()`，调用方必须 Dispose）。`JournalEventStore` 仅被日志监听线程调用，自身不参与并发。
- 写操作一律经 `_db.InTransaction(...)`；每个连接必须 `PRAGMA foreign_keys=ON`。
- 数据库损坏（SQLite 错误码 11/26）抛 `DatabaseCorruptException`，上层提示用户备份 `.corrupt` 后重建，绝不静默删库。
- `AggregationService` 接收 `Func<DateTime>` 时钟注入，测试可传固定日期。

## UI 与主题约定（易踩坑）

- **ComboBox 全局模板**（`Themes/Dark.xaml`）：ToggleButton 必须带 `IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"`——WPF 鼠标打开下拉完全依赖此绑定，缺失则所有下拉框点击无响应（曾为此类 bug）。改模板时勿删。
- **弹窗深色标题栏**：所有对话框构造器调用 `ColonizationTracker.Services.TitleBarHelper.ApplyDark(this)`（DWM 沉浸式暗色）。新增弹窗必须加，否则标题栏白色突兀。
- **设置对话框**（`SettingsDialog`）：`OnOk` **全量重建 `AppSettings`**——新增设置字段必须同时加进 XAML CheckBox、构造器读入、OnOk 对象初始化器三处，且悬浮窗位置等对话框不展示的字段要从 `Original` 快照保留，否则保存丢字段。
- 动画已全部移除（AnimatedNumber/AnimatedProgress 已删），仅保留总进度流光（FlowEffect）。

## 测试注意

- `JournalWatcherIntegrationTests` 与 `SimulatorScenarioTests` 是真实文件系统级集成测试：均直接引用主应用与模拟器库（不启动进程），用 `JournalWatcher` 追读临时目录（`%TEMP%\ct_watch_*`）中写入的模拟场景日志验证 E2E。`TestDb` 的临时库位于 `%TEMP%\ct_tests`。
- 修改模拟器场景（`Scenarios.Full` 等）时需同步 `SimulatorScenarioTests` 的断言，两者按步骤序号一一对应。
- **库存断言**：`TestDb.GetStock` 走 `ProjectRepository.GetStock`（全局合并 SUM）；隔离语义下测试需 `SetActiveProject` 使写入工程与查询一致（`ProjectId=0` 全局兜底保证未设工程时仍可读）。新增隔离相关测试参考 `AggregationServiceTests.StockIsolated_OtherProjectStock_NotCounted_UntilMerge`。
- **Inara 测试零网络**：`InaraLiveFixtureTests`（11 个）回放 `Tests/Fixtures/inara_cache/` 的真实缓存页面（`FakeHttpMessageHandler` 路由 + `EnableRateLimitDelay=false`），验证多模态 URL 识别与全链路。新增真实页面时：把探针缓存 `%TEMP%\ct_inara_probe` 的 `inara_cache/*.json` 整体拷入 Fixtures 即可，不必联网。

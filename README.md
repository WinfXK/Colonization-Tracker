# Colonization Tracker — 《Elite: Dangerous》物流统计助手

通过实时解析 E:D 游戏 Journal 日志，自动追踪殖民地建设工程的物流进度：买入自动入库存池、殖民船贡献（`ColonisationContribution`）自动记账，深色三栏界面一目了然；配合**屏幕右侧欠购悬浮窗**（鼠标穿透、可拖动锁定）与**事件音效**，购买材料时无需来回切窗口。

## 快速开始

```powershell
# 在 src 目录下
dotnet build -c Release

# 运行主应用（WPF 窗口）
dotnet run --project ColonizationTracker -c Release

# 运行日志模拟器（无游戏时的调试工具）
dotnet run --project ColonizationTracker.Simulator -c Release -- --scenario full
```

## 界面与功能

| 区域 | 功能 |
|---|---|
| 顶栏 | 应用标题 + 日志监听状态灯（🟢 监听中 / 🔴 目录缺失或异常）；添加记录、设置、导入/导出工程、**删除选中站点** |
| 左栏 | 工程下拉（新建 / **右键编辑** / 删除；**右键可修改名称与截止日期**）+ 站点复选框列表（新增、导入清单、**📋 粘贴导入**、**全选/清空**；**站点右键编辑：名称/星系/别名/描述**——别名用于显示，真实站名仍用于日志匹配；描述可记位置如「5 A」） |
| 中部 | 勾选站点的**合并材料表格**：序号 / 商品 / 需要 / 已购买 / 已提交 / 剩余提交 / 欠购 / 双段进度条（黄=已购买、蓝=已提交） |
| 右栏 | 看板：材料种类/总数量/**已购买总数**/已完成/剩余购买/剩余；运力规划（单趟运量 + 剩余趟数，快捷修改）；时间管理（截止日期 + **✏️ 修改按钮**、剩余天数、每日趟数/吨数，**紧迫时红色告警**）；**总进度**大数字带 RGB 水流动效 |
| 底部 | 事件日志条：实时显示停靠、买入、提交、忽略警告（可清空） |

**手动修正**（应对爆船丢货、日志漏监听等意外）：

- 双击表格「需要」→ 弹窗输入新需求总数，按各站占比自动分配（殖民站升级后调整）
- 双击表格「已购买」→ 直接修改库存池持仓（记入当前工程）
- 双击表格「已提交」→ 弹窗按站点分行修正
- 表格**右键菜单**：复制商品名 / 修改需要 / 修改已购买 / 修改已提交
- 顶栏「➕ 添加记录」：补记**提交**（已提交+N、库存-N，不足自动补记购买）或**购买**（库存+N）；趟数×运力 或 材料总数两种模式
- 所有手动修改即时写库，重启不丢

**购买辅助**：

- **悬浮窗**（设置中开启，默认开启）：屏幕右侧显示当前停靠站/最近交易站的欠购清单，分组防站名误导（标题下 = 本站需求/本站确认有售，分割线「其它站需求」= 其他勾选站）；**未锁定可拖动、点 🔓 锁定**（锁定后鼠标穿透，操作落到游戏）；位置自动记住；全部买齐显示「采购完毕」后自动隐藏
- **事件音效**：购买 / 提交 / 材料达成 100% 时播放提示音（内置 mp3，无需额外文件）

**导入清单后自动勾选新建的站点**，无需手动勾选即可开始统计。**粘贴导入**与文件导入同一套解析（Tab/逗号、中英文表头）。

## 无游戏环境下的演示流程

1. **启动应用** → 顶栏状态灯变绿（默认监听 `%USERPROFILE%\Saved Games\Frontier Developments\Elite Dangerous`，不存在时红灯提示）。
2. **新建工程**（如 `Kereb`，可设截止日期）→ **新增站点** `Kereb Prospect`（星系 `Kereb`）→ **勾选站点**。
3. **导入清单**：选「导入清单」→ 打开日志目录下的 `需求清单模板.csv`（模拟器生成，含 19 种建站材料）→ 应用到选中站点 → 表格出现 19 行材料。
4. **跑模拟器**（保持应用运行）：
   ```powershell
   dotnet run --project ColonizationTracker.Simulator -c Release
   ```
   实时观察：`MarketBuy` → 「已购买」递增；目标站 `ColonisationContribution` → 「已提交」递增且「已购买」同步减少；非目标站贡献/清单外买入 → 事件日志出现 ⚠️ 警告。
5. **验证轮转**：模拟器写入第二个日志文件（模拟游戏午夜轮转），记录不中断。
6. **重启应用**：数值不翻倍（已读游标持久化于数据库）。
7. **其他**：双击/右键单元格手动修正 → 重启保持；看板「修改截止日期」改期 → 剩余天数/告警即时刷新；导出 JSON → 删工程 → 导入恢复；运力改小 → 趟数变化。

## 模拟器用法

```
ColonizationTracker.Simulator [--scenario full|catchup|loop] [--dir <路径>] [--speed <毫秒>] [--quiet]
```

- `full`（默认）：完整物流场景——目标站买入/提交（殖民船 `ColonisationContribution`，站名带 `$EXT_PANEL_ColonisationShip;` 前缀）、离开后非目标站贡献（应被忽略）、轮转文件续接、清单外商品过滤。
- `catchup`：一次性生成多个历史文件，用于验证「首次启动只处理最新文件」。
- `loop`：仅位置噪声（Docked/FSDJump），不产生数据变化，用于观察 UI 实时刷新。

每次运行还会在日志目录生成 `需求清单模板.csv`（19 种典型建站材料，可直接导入应用）。

## 设计要点

- **数据层**：SQLite（`Microsoft.Data.Sqlite`），WAL 模式，单写者连接 + 读连接池；「站点进度 +n」「库存 -n（不足自动补记购买）」「每日提交量 +n」在同一事务内原子执行。
- **日志监听**：`FileSystemWatcher` + 150ms 去抖；每个文件的已读偏移持久化到 `FileCursors` 表，应用重启从断点续读；断行缓冲；`FileShare.ReadWrite|Delete` 兼容游戏文件共享模式。
- **严格匹配**：提交事件（`ColonisationContribution` 为主，`MarketSell` 兼容保留）必须「当前停靠位置 ∈ 激活工程站点 ∧ 商品 ∈ 该站需求清单」才记账，否则警告并忽略；殖民船站名自动剥离 `$EXT_PANEL_ColonisationShip; ` 前缀；「已购买」过滤默认开启（仅记录激活工程清单内商品，设置中可关）。
- **提交默认已购买**：库存不足时（日志缺失买入、历史透支）自动补记购买缺口再扣减，**库存永不为负**；最终「总购买 = 总提交 + 净库存」，欠购 = `需求 - 已提交 - 可用持仓`，提交完自然归零，不会重复购买。
- **库存归属购买时的勾选工程**（默认开启，设置可切「跨工程合并」）：物资归属购买时所在工程，切到其他工程后互不可见；历史数据自动归属当前激活工程。
- **交易历史**：每次成功购买/提交落库（`TradeHistory`），重启后悬浮窗恢复最近交易站、排序按最近购买。
- **商品归一化**：ED 日志的 `Type` 为小写去空格去连字符（`cmmcomposite`、`nonlethalweapons`），导入清单自动归一化匹配，杜绝数据错记。
- **数据文件**：`colonization.db` 位于应用目录（便携），损坏时提示备份 `.corrupt` 后重建，绝不静默删库。

## 发布（两种方式）

### 方式一：自包含单文件（默认，约 61MB，免装 .NET）

运行时整体打包，拷到任何 Windows x64 机器解压即用（无需安装 .NET）：

```powershell
dotnet publish ColonizationTracker -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

产物：`src\ColonizationTracker\bin\Release\net9.0-windows\win-x64\publish\ColonizationTracker.exe`（音效 mp3 与商品目录已嵌入）。

### 方式二：框架依赖单文件（轻量备选，约 2.5MB）

只打包应用自身的依赖（SQLite 等），.NET 运行时使用系统共享安装：

```powershell
dotnet publish ColonizationTracker -c Release -r win-x64 -p:SelfContained=false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

**目标机器需安装 .NET 9 Desktop Runtime**（Windows 上从 [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/9.0) 一键安装）。

> 说明：WPF 不支持代码裁剪（Trimmed）——.NET SDK 会直接报错 `NETSDK1168`，因此体积没有更小的选项。

> 注意：数据文件 `colonization.db` 跟随 exe 所在目录。开发版（bin 目录）与发布版是**两份独立数据**，迁移可用「导出工程 → 导入工程」。

## 项目结构

```
src/
  ColonizationTracker/           WPF 主应用
    Data/       DatabaseService（连接/迁移 v1~v8）、JournalEventStore（业务规则）、ProjectRepository（CRUD + 库存）
    Journal/    JournalParser（JSONL 解析）、JournalWatcher（监听/轮转/游标）
    Services/   AggregationService（聚合+看板+悬浮窗分组）、ImportExportService（CSV/粘贴/JSON）、
                SoundService（音效）、TitleBarHelper（弹窗深色标题栏）、FlowEffect（总进度流光）、CommodityCatalog
    ViewModels/ MainViewModel（MVVM）
    Views/      主窗口 + 弹窗 + FloatingOverlayWindow（悬浮窗）
    Themes/     Dark.xaml 深色主题（含 ComboBox/ProgressBar 自定义模板）
  ColonizationTracker.Simulator/  日志模拟器（full/catchup/loop + 需求清单模板生成）
  ColonizationTracker.Tests/      xunit：解析、业务规则、聚合、导入导出、监听集成、模拟器场景 E2E
```

## 测试

```powershell
dotnet test
```

# Changelog

## 2.0.0 — 平台化(进行中)

应用版本 2.0,对应 `TODO.md` 第三阶段;逐批落地,已完成部分如下。

### 修复:DateTime 自引用无限递归

- 根因:`DateTime.Date` 属性每次返回**新**实例——值类型装箱身份各不同,引用环检测(`ObjectIdentityMap.IsTrackable` 仅跟踪引用类型,FR-063)永远抓不到;DateTime 落到 `DefaultObjectAdapter` 后 `Date → Date → …` 递归至 `MaximumDepth` 才截断
- 新增 `ScalarAdapter`(Priority 79):已知不可变标量框架类型渲染为不可展开叶子——`DateTime` / `DateTimeOffset` / `TimeSpan` / `DateOnly` / `TimeOnly` / `Guid` / `Uri` / `Version` / `Type` / `CancellationToken` / `IPAddress`
- `DefaultValueFormatter` 补齐对应显示:`DateOnly`/`TimeOnly`/`Version`/`Type`(友好类型名)/`IPAddress`/`CancellationToken`(Canceled/Cancelable/NonCancelable)

### 插件发现与隔离

- `Core.Plugins.IObjectViewerPlugin`:插件契约——程序集中导出公共非抽象实现类(无参构造),贡献 `CreateAdapters` / `CreateFormatters` / `CreateEditConverters`
- `Core.Plugins.PluginCatalog`:`Discover(目录)` / `LoadFile(程序集)`;每个插件程序集加载进独立**可收集 `AssemblyLoadContext`**;宿主已加载的程序集(Core、模型等)自动共享以保住类型同一性,插件私有依赖从其所在目录经 `AssemblyDependencyResolver` 解析
- 错误隔离:损坏程序集、缺依赖、构造/贡献工厂抛异常全部进 `Errors` 列表,不中断扫描;贡献在加载期**急切物化**,中途不会炸
- `PluginExtensions.WithPlugins`:把已加载插件的贡献合并进 `InspectionRequest`(仍经默认注册表的确定性优先级排序)
- `Dispose` 卸载可收集上下文(实际回收要等没有会话持有插件实例之后,GC 语义)
- WPF:工具栏"🧩 加载插件"选择 .dll,重新加载对象后生效;状态栏报告已加载插件
- 测试夹具 `tests/ObjectViewer.TestPlugin`:贡献 int/LinkedNode 格式化器,验证 ALC 共享宿主依赖

### 自定义渲染器

- `Core.Viewers.IValueViewProvider`:值查看器扩展点——`ValueViewBuilder.Build(node, providers)` 先按优先级问 provider(返回 null 继续),单个 provider 抛异常被隔离回退内置视图
- **掩码边界**:敏感节点**永不调用 provider**(NFR-023——provider 能拿到节点,放行敏感节点等于把掩码决策交给插件);provider 只能产出 `ValueView` 内容(文本/字段表/枚举行),控件级自定义 UI 不在此范围
- 插件契约扩展:`IObjectViewerPlugin.CreateViewProviders()`;`LoadedPlugin.ViewProviders` 急切物化
- WPF:`ViewValue` 把所有已加载插件的 provider 传入查看器构建

### 数据库 Provider

- `AdoNetDataSourceProvider`:通用 ADO.NET 查询 Provider——`DbProviderFactory` 注入,一个实例对应一种数据库,宿主自带驱动程序集即可扩展任意引擎(PRD §13.10 矩阵 = "任意 ADO.NET 工厂 + 此类",而非固定枚举);内置 `SqliteDataSourceProvider`(Microsoft.Data.Sqlite,别名 sqlite3 / microsoft.data.sqlite)
- `DatabaseQueryRequest`:provider 名 + 连接串 + SQL + 命名参数 + `RequireReadOnlyQuery`(默认开)+ `CommandTimeoutSeconds`(默认 30s)
- **连接串脱敏边界**(FR-146):连接串只存在于 request 载荷;`DataSourceDescriptor.Location` 与 `DataSourceOrigin.Location` 均为安全标签 `dbquery://{provider}`,异常信息不回显连接串
- `ReadOnlyQueryGuard`:逐语句首词白名单(SELECT/WITH/EXPLAIN/VALUES/PRAGMA/SHOW/DESCRIBE/TABLE),跳过 `--`/`/* */` 注释与 `'`/`"`/`` ` ``/`[]` 引号;多语句与非查询语句默认拒绝,`RequireReadOnlyQuery = false` 显式放开。启发式护栏,非安全边界——写保护仍靠只读凭据
- 结果物化为 `DatabaseQueryResult`(Provider/Query/Columns/Rows/RowCount/Truncated/Elapsed),行是 `Dictionary<string,object?>` 走既有字典 adapter——敏感列名照样脱敏、行分页(FR-145);重复列名去重为 `name#2`,NULL → null,读取首个结果集
- `DataSourceImportService.ImportQueryAsync`:按 `CanHandle` 分发;行数预算复用 `DataSourceLoadOptions.MaximumItems`(多读一行判定截断)
- Demo:工具栏"🗄 数据库…"对话框(provider/连接串/SQL),"使用演示库"在 LocalAppData 播种 SQLite(devices 含敏感列、metrics 240 行演示分页);重新加载按保留的 `DatabaseQueryRequest` 重跑(FR-142 显式重导)
- 顺带修复:外部文件首次导入对 null `Viewer` 调 `SetRootAsync` 的 NRE(导入路径此前整段不可达);`SampleDocument.ImportDeclaredType` 保留 provider 声明类型

### INPC 自动刷新(FR-103)

- `InspectionOptions.AutoRefreshOnNotify`(默认关):开启后观察到的节点值若实现 `INotifyPropertyChanged`/`INotifyCollectionChanged` 即被订阅;事件源可能在任意线程、任意频率
- `NotifyRefreshBridge`(会话持有,随 Dispose 统一退订):事件经 ~80ms 窗口合并为 `ExternalChange` 批(成员名集合 / 全成员 / 集合变更),弱引用跟踪节点、同一对象被多节点观察只订阅一次;**Core 不改节点**——只经 `InspectionSession.ExternalChangesDetected` 上报,宿主决定何时刷新
- Explorer 挂钩:`ApplyValueSemantics`/`ApplyDescription` 每次描述后 `Sync` 对齐订阅(成员值换成新实例自动换订);`InvalidateChildren` 递归 `Untrack` 失效子树
- WPF:`ExternalChangesDetected` → Dispatcher → `_refreshGate` 串行化,成员节点逐个走既有 `RefreshAsync`(getter 在后台线程)→ `ApplyRefreshAsync` 统一投影——单一变更路径,变化高亮/热力图/图视图照常生效
- Demo:manifest `autoRefresh: true`;新示例"📈 实时监控"(`LiveTicker` — `System.Threading.Timer` 在线程池线程每秒自走,标量就地更新 + `ObservableCollection` 每 4 秒追加封顶 30 条;订阅即启动、退订即停)
- 测试:`NotifyRefreshTests` 8 项——成员名批/全成员(null PropertyName)/突发合批/INCC 集合标记/选项关闭零事件/实例替换换订/会话释放退订/失效子树取消跟踪

## 1.2.0 — 实时诊断(已完成)

应用版本 1.2,对应 `TODO.md` 第二阶段。

### Watch 自动刷新与历史 (FR-074)

- Watch 面板新增"自动"开关 + 间隔选择(1s / 2s / 5s,默认 2s);`DispatcherTimer` 驱动,重入保护,定时刷新不抢占底部标签页焦点
- 可选"含树"模式:每个 tick 同时刷新已加载节点树,配合"高亮变化"实现树内实时变化高亮
- `WatchEntry` 新增 `ChangeCount` / `LastChangedUtc`;Changed 行浅绿底 + ×N 计数,Invalid 行浅红底
- `WatchService.GetHistory(stablePath)`:每目标最近 200 个带时间戳样本(仅掩码文本),为 Dashboard 趋势图打底
- Watch 配置持久化:`Core.Watch.WatchListJson`(.ovwatch,仅路径,天然脱敏),面板"保存配置 / 加载配置"

### Dashboard 卡片

- 底部新增 Dashboard 标签页:每个 Watch 目标自动对应一张卡片(同一数据源,不另起列表);卡片 ✕ 即移除 Watch 目标
- 卡片内容:名称、大字当前值、类型、状态、累计变化次数与上次变化时间;Invalid 卡片显示失效原因
- 数值目标自动渲染迷你趋势线(`Polyline` + `WatchService.GetHistory`,归一化 0..100 画布);非数值/掩码目标不显示
- 状态联动配色:Changed 绿框绿值、Invalid 红框红值;自动刷新开关/间隔与 Watch 面板共用
- 并发安全:`WatchService` 内部锁;VM 以 `SemaphoreSlim` 串行化手动与定时刷新,定时 tick 遇忙跳过

### 专用值查看器

- `Core.Viewers.ValueViewBuilder` + `ValueView`:查看器内容全部在 Core 内生成,敏感节点只返回掩码提示,原始值不出 Core 边界 (NFR-023)
- 支持视图:JSON 格式化 / XML 格式化 / Hex dump(偏移+十六进制+ASCII,64KB 截断)/ 图片预览(PNG/JPEG/GIF/BMP/ICO/WebP 魔数嗅探)/ 枚举成员(当前值高亮)/ Exception(元数据字段+堆栈)/ Task 状态 / CancellationToken 状态 / 通用元数据回退(含运行时类型、稳定路径、错误)
- WPF:`ValueViewerWindow` 非模态窗口(可并排开多个),值单元格右键"查看值…"进入

### 性能统计与热力图

- `Core.Graph.NodeStatistics`:每节点计数器——getter 重读耗时(次数/累计/最大/最近)、子级批量加载耗时与数量、刷新/变化/错误次数;挂在 `ObjectNode.Stats` 上随刷新存活
- 埋点:`RefreshNode`/`ReReadAfterWrite` 逐节点 getter 计时,`LoadChildrenAsync`/`LoadMoreAsync` 批量加载计时,编辑成功计入变化
- WPF:工具栏"热力图"开关 + 指标选择(耗时/变化/错误/刷新/子节点数);已加载节点按指标相对最大值上绿→黄→红渐变色(低于 15% 不着色),展开/分页/刷新后自动重算
- 数值明细并入"查看值"通用视图的统计字段

### 对象图视图

- 工具栏"树 / 图"切换:图视图将已加载节点布局为卡片图——叶子占槽、父节点居中(tidy tree),Canvas 双层渲染(边层在下、卡片层在上)
- 引用关系:`ObjectValueKind.Reference` 节点生成紫色虚线边,指向同一会话中首个持有该实例的节点(循环引用与共享引用同一机制);普通父子边为灰实线
- 卡片状态配色与标记:错误红、敏感灰(⊘)、引用紫(↩)、已变化绿(●)、集合/字典蓝(▦N / ▤N)
- 交互:单击卡片选中对应树行(不切视图),双击定位并切回树视图;布局预算 240 节点,超限显示截断计数
- `ViewModels/ObjectGraphLayout.cs`:纯布局计算(节点/边记录),随刷新自动重建

### 诊断报告增强

- `Core.Reporting.DiagnosticsReportBuilder`:会话诊断报告(消费活树的统计计数器)——汇总(已加载节点/错误/脱敏/引用数,getter 重读总耗时,刷新/变化/错误累计)+ "最耗时的读取 / 变化最多的节点 / 错误最多的节点" Top 10 表 + 已加载树(含掩码/错误/引用/变化标记);仅含掩码文本与计时计数 (NFR-023)
- 工具栏"📊 诊断报告"导出当前会话

### Dashboard 阈值提醒

- `WatchTarget` 新增 `Threshold` / `AlertBelow`:数值目标超限(默认 `>`)或低于(`<`)阈值时 `WatchEntry.IsAlert` 置位并生成告警文本;阈值随 `.ovwatch` 持久化(旧文件无字段→默认不告警)
- Watch 行内阈值输入:支持 `>100` / `<50` / `100`(等价 `>`)/ 留空取消;无效输入回退并提示
- Dashboard 卡片:告警时橙色边框+底色并显示 `⚠ 当前 X > 阈值 Y`(优先级高于变化绿/失效红);掩码/非数值目标解析不出数值,结构上不会误告警

## 1.1.0 — 编辑体验完善与诊断基础 (2026-12-07)

应用版本 1.1(与 `doc/PRD-SDK.md` 的 SDK 里程碑编号相互独立)。对应 `TODO.md` 第一阶段。

### 编辑体验 (FR-120~126)

- 下拉编辑器:枚举/布尔(含 `Nullable<>`)在编辑弹窗中提供可编辑 ComboBox,超大枚举(>64 项)自动退回文本输入
- 不可编辑原因:只读成员在值单元格显示 ⊘ 标记,悬停展示被拒原因(敏感/无 setter/编辑策略/读取失败),链路 `DefaultMemberPolicy` → `ObjectMemberDescriptor.EditBlockedReason` → `ObjectNode.EditBlockedReason`
- 编辑前后值对比:弹窗内常驻"原值"行
- 撤销/重做:`Core.Editing.EditJournal`(指针模型,容量 100,新编辑截断 redo 分支),回放统一走 `WriteAsync` 管线(重新校验 + 会话文化转换);WPF 快捷键 Ctrl+Z / Ctrl+Y + 工具栏按钮
- 批量编辑移出 1.1(成本高收益低,见 TODO.md)

### Watch 观察列表 (FR-074)

- `Core.Paths.ObjectPathResolver`:稳定路径反解析 + 按路径解析活对象图(成员/索引/字典键,敏感目标仅返回掩码);失效原因分类(成员不存在/索引越界/键被移除/Getter 异常/中间 null)
- `Core.Watch.WatchService`:逐条解析并对比上次值,状态 Stable / Changed / Invalid(附原因)
- WPF:右键"Add to Watch" + 底部 Watch 标签页(手动刷新、变化高亮、失效原因提示、移除);Watch 目标跨根切换保留,失效后自然标记

### 快照时间线 (FR-110~115)

- 快照持久化:`Core.Snapshots.SnapshotJson`(.ovsnap / JSON,往返保真,掩码保持掩码)
- 任意两个快照对比(A vs B,B 缺省 = 当前实时树)
- Diff 结果过滤(全部/Changed/Added/Removed/TypeChanged)
- 点击 Diff 项定位到对象树(复用稳定路径解析与逐级展开导航)
- 快照重命名 / 删除 / 从文件加载

### 搜索过滤语法 (FR-090~095)

- `name: value: type: path:` 文本条件(AND 组合)+ `editable: changed: error: sensitive:` 状态过滤;无前缀文本行为与旧查询完全兼容
- 已加载搜索支持全部状态过滤;深度搜索支持文本与 sensitive(不支持的过滤项在状态栏明示并忽略)
- 搜索框改为可编辑 ComboBox,保留最近 5 条查询

### 导出与报告 (FR-115)

- `Core.Reporting.SnapshotReportBuilder`:Markdown 快照报告(元数据/错误与脱敏计数/缩进树)与 Markdown Diff 报告(汇总 + 表格,单元格转义)
- 只消费 `ObjectSnapshot`,结构上无法绕过脱敏管线 (NFR-023)
- 工具栏"导出报告 / Diff 报告"按钮

### 测试

- 新增 `PathResolverTests`、`WatchServiceTests`、`ReportBuilderTests`;`EditTests` / `SnapshotTests` / `SearchTests` 扩展不可编辑原因、下拉选项、撤销重做、JSON 往返与过滤语法用例

## 1.0.0 — SDK internal landing (2026-11-16)

First internal SDK deliverable aligned with [`PRD-SDK.md`](PRD-SDK.md).

### Packages

- `ObjectViewer.Core` — inspection session, adapters, policies, search, refresh, snapshots/diff, controlled editing
- `ObjectViewer.Wpf` — embeddable `ObjectViewerControl` (net8.0-windows)
- `ObjectViewer.Extensions` — optional JSON/YAML/XML/CSV import (optional package)

### Host integration

- Minimal embed path: `ObjectViewerControl.SetRootAsync(InspectionRequest)`
- Sample host: `samples/MinimalHost` (Core + Wpf only; no Demo reference)
- Host docs: root `readme.md`, `doc/PUBLIC_API.md`

### API additions

- `InspectionRequest.SensitivePolicy` / `InspectionRequest.MemberPolicy` — inject host policies (PRD-SDK §6.6)

### Known limitations

- Sync getters cannot be force-aborted
- Snapshots cover loaded nodes only (masked-safe)
- WPF is the only UI stack in 1.0
- Demo Studio is not an SDK deliverable
- No Watch / remote proxy / DB import in 1.0

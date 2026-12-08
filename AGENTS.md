# ObjectViewer — 项目要点

## 构建 / 测试
- 全解决方案: `dotnet build ObjectViewer.sln` / `dotnet test ObjectViewer.sln`(xUnit;Core.Tests + Extensions.Tests)
- Demo: `src/ObjectViewer.Demo`(net8.0-windows, WPF)

## Demo(Studio 外壳)— 关键设计
- 界面: 无边框窗口(WindowChrome)+ 深色标题栏/侧栏(示例库,分组+搜索)+ 工具栏 + 文档标签(RadioButton 样式,脏状态 ●)+ 状态栏;`Theme/Theme.xaml` 全部样式
- 示例: `src/ObjectViewer.Demo/Samples/*.json`(构建复制到输出);manifest 字段: title/description/category/icon/sort/typeName/declaredTypeName/rootName/editPolicy/referenceMode/preserveReferences/collectionPageSize/data
- 加载: `SampleLibrary.Load` → JsonNode 解析 manifest → `Type.GetType`(含 Assembly.Load 兜底)→ data 反序列化为强类型实例(枚举字符串、camelCase、preserve 时 $id/$ref)
- 编辑: 每个文档独立 `ObjectViewerControl` 实例(标签切换保状态);脏跟踪 = 监听 ViewModel.StatusText 以"已写入"开头
- 保存: `SampleLibrary.SaveAsync` — 保留 manifest 元数据、只替换 data 节点 + 写 updatedAt;`SaveAsAsync` 另存副本
- 外部文件: JSON 含 manifest 字段则按示例加载,否则走 `DataSourceImportService` 只读导入(不可保存)
- 注意: 会抛异常的 setter(如 `EditableMachine.ThrowingSetter`)必须标 `[JsonIgnore]`,否则保存→重载会失败(FR-124 演示成员不参与 JSON 往返)

## 编辑(可写)能力 — 关键链路
- 开关: `InspectionOptions.EditPolicy`(`ReadOnly` 默认 / `PublicSetters` / `ExplicitlyAllowedMembers`([ObjectViewerEditable] 白名单) / `FullTrust`)
- 门控: `DefaultMemberPolicy.IsEditAllowed`(敏感成员任何模式下都不可编辑;PublicSetters 校验 setter 本身可见性,表达式树 setter 可调私有 setter)
- 节点: `ObjectNode.CanEdit` 由 `CreateChildNode` 防御性计算;写前 `ObjectGraphExplorer.WriteAsync` 再次校验
- 转换: `Editing/EditValueParser`(null 关键字 / Nullable / 枚举 / 数值按 Culture / DateTime / Guid / TypeConverter;自定义 `IEditValueConverter` 经 `InspectionRequest.CustomEditConverters` 注册,优先于内置)
- 写入: 校验 → 转换 → Setter(异常只落在该节点, FR-124)→ 重读 + `ApplyDescription` → 有子节点则失效待重载;审计事件不记录原值(FR-126)
- UI: 双击/F2/右键 → Popup 内联编辑(`ObjectViewerControl`);可编辑值带 ✎ 标记;Enter 确认、Esc 取消、失败红字保持弹层
  - 双击路径必须在 `DispatcherPriority.Background` 延迟打开: `MouseDoubleClick` 在第二次 MouseDown 时触发,若立即打开 `StaysOpen=False` 弹层,尾随的 MouseUp 会被判为外部点击导致弹层闪关(FR-122)

## 1.1 诊断能力 — 关键链路(2026-12)

- 路径解析: `Core.Paths.ObjectPathResolver` — `Resolve(session, path)` 沿成员/索引/字典键解析活对象(字典复用 `DictionaryAdapter.MaterializeEntries` 的同一套 key 编码);`TryParseStablePath` 反解析 `ovp1:/root/...`;结果只含格式化文本+掩码,绝不暴露 RawValue(NFR-023)
- Watch: 目标列表(`WatchTarget`)由宿主持有、跨会话保留;`WatchService(session)` 持有上次值基线,刷新输出 Stable/Changed/Invalid(附失效原因)
- 撤销/重做: `Core.Editing.EditJournal`(指针模型,容量 100)挂在 session 上;`WriteAsync` 成功才记录;undo/redo 经 `WriteCoreAsync(recordInJournal:false)` 重放,不走捷径
- 不可编辑原因: `DefaultMemberPolicy` → `ObjectMemberDescriptor.EditBlockedReason` → `ObjectNode.EditBlockedReason`(仅 Property/Field 节点;UI 为 ⊘ 标记 + tooltip)
- 快照持久化: `Core.Snapshots.SnapshotJson`(.ovsnap);快照本就只含掩码显示文本,序列化天然安全
- 搜索语法: `SearchQueryParser.Parse` → `LoadedSearchFilter`(name:/value:/type:/path: 文本 AND;editable:/changed:/error:/sensitive: 状态);已加载搜索全支持,深度搜索不支持 editable/changed/error(未加载节点无此状态,VM 层明示)
- 导出报告: `Core.Reporting.SnapshotReportBuilder` 只消费 `ObjectSnapshot`(Markdown 树报告 + Diff 表格,单元格转义 `|`)
- 新增测试文件: `PathResolverTests` / `WatchServiceTests` / `ReportBuilderTests`

## 2.0 平台化 — 关键链路(2026-12)

- 标量叶子: `Adapters.ScalarAdapter` 把 DateTime/DateTimeOffset/TimeSpan/DateOnly/TimeOnly/Guid/Uri/Version/Type/CancellationToken/IPAddress 渲染为不可展开叶子——`DateTime.Date` 这类值类型自引用成员每次产生新实例,引用环检测(仅引用类型,FR-063)抓不到,不做叶子会递归至 MaximumDepth
- 插件: `Core.Plugins.IObjectViewerPlugin` 契约(贡献 adapters/formatters/editConverters);`PluginCatalog.Discover/LoadFile` 逐程序集进**可收集 AssemblyLoadContext**,宿主已加载程序集共享(类型同一性),插件私有依赖经 `AssemblyDependencyResolver` 从其目录解析;`request.WithPlugins(catalog.Plugins)` 合入 InspectionRequest;错误全收集到 `Errors` 不抛
- 测试夹具: `tests/ObjectViewer.TestPlugin`(需加入 sln;Core.Tests 引用,插件 DLL 随构建复制到测试输出目录)
- INPC 自动刷新(FR-103): `InspectionOptions.AutoRefreshOnNotify` opt-in;`NotifyRefreshBridge`(session 资源)在 `ApplyValueSemantics`/`ApplyDescription` 里 `Sync` 对齐订阅、INPC/INCC 事件 ~80ms 合批经 `session.ExternalChangesDetected` 上报——**Core 不改节点**,WPF VM 经 Dispatcher + `_refreshGate` 重放既有 `RefreshAsync` 管线;`InvalidateChildren` 递归 `Untrack`;Demo manifest `autoRefresh` 字段 + `LiveTicker`(订阅即启动/退订即停的自走时钟)
- 数据库 Provider(Extensions): `AdoNetDataSourceProvider(providerName, DbProviderFactory)` 通用 ADO.NET 查询导入——一实例一引擎,宿主自带驱动即可扩展(PRD §13.10 矩阵答案);内置 `SqliteDataSourceProvider`(Microsoft.Data.Sqlite);`DataSourceImportService.ImportQueryAsync(DatabaseQueryRequest)` 按 CanHandle 分发
- 查询导入安全边界(FR-146): 连接串只在 request 载荷,descriptor/origin Location = `dbquery://{provider}`;`ReadOnlyQueryGuard` 逐语句首词白名单(可 `RequireReadOnlyQuery=false` 放开);结果 `DatabaseQueryResult`(行=`Dictionary<string,object?>`)走字典 adapter,敏感列/分页/快照天然生效(FR-145)
- Demo 外部导入修复: `ImportIntoDocumentAsync` 只在 Viewer 存在时 SetRootAsync,首次导入由 `ActivateNewDocumentAsync`→`BuildRequest` 用 `document.Data` + `ImportDeclaredType`

# ObjectViewer SDK 产品需求文档（嵌入式诊断控件）

- **产品名称**：ObjectViewer SDK
- **文档版本**：1.0
- **文档状态**：Accepted（内部落地实现对照）
- **更新时间**：2026-11-16
- **定位**：嵌入式运行时对象诊断控件（SDK 优先）
- **目标读者**：平台/工具链宿主开发者、组件维护者、安全评审、测试工程师
- **关联文档**：`PRD.md`（通用能力真源）、`Proposal.md`（技术方案）、`RequirementsConfirmation.md`（已确认决策）

---

## 1. 文档目的与关系

### 1.1 目的

本文档定义 ObjectViewer 作为**可嵌入诊断 SDK** 的交付边界：宿主如何引用、如何初始化、可依赖哪些公开契约、默认安全承诺是什么，以及何谓「SDK 1.0 可宣称完成」。

一句话：

> 在任意 .NET 桌面工具中，用可控、可解释、默认可信的方式 `Inspect(anyObject)`——不必为每种类型写专用详情页。

### 1.2 与现有文档的分工

| 文档 | 职责 |
|---|---|
| `PRD.md` | 通用产品能力与 FR/NFR 真源（浏览语义、编辑规则、性能边界等） |
| `Proposal.md` | 技术实现方案真源 |
| `RequirementsConfirmation.md` | 开工前已确认决策基线 |
| **`PRD-SDK.md`（本文）** | 嵌入交付真源：包、API 面、集成契约、版本宣称、宿主义务；能力细节**引用**而非复制 `PRD.md` |

冲突处理：能力语义以 `PRD.md` 为准；包边界、公开 API、集成路径与「可对外宣称范围」以本文为准。

### 1.3 产品原则（SDK 视角）

1. **内部先落地，API 按可对外标准设计**——即使首期只服务内部宿主，公开类型与行为也按 NuGet 组件标准约束。
2. **Studio / Demo 是附赠验证壳，不是 SDK 交付物**——不把示例库、文档标签壳计入 SDK 验收。
3. **能力范围对齐当前可跑通实现**——已实现进 SDK 1.0；未实现标「后续」，不虚构已交付。
4. **安全默认不可被「方便集成」削弱**——默认只读、脱敏、不自动枚举未知序列；宿主显式升级权限。
5. **Core 与 UI 解耦**——首期只承诺 WPF 控件；Core 保持 UI 无关，其他 UI 栈列为后续。

---

## 2. 产品定位与成功标准

### 2.1 定位

| 维度 | 定义 |
|---|---|
| 是什么 | 可嵌入的 .NET 运行时对象观察与受控诊断组件 |
| 不是什么 | 完整调试器、表达式求值器、通用 JSON/XML 编辑器、领域专用运维台 |
| 主要形态 | NuGet 三包：`ObjectViewer.Core` + `ObjectViewer.Wpf` + `ObjectViewer.Extensions`（可选） |
| 首要用户 | 内部平台/工具链宿主开发者；API 同时满足第三方工业软件宿主预期 |
| 附赠形态 | `ObjectViewer.Demo`（Studio 壳）用于验证与演示，不对外承诺 |

### 2.2 要解决的宿主痛点

1. 每种 DTO / 设备状态 / 协议帧都写专用详情页，对象一变 UI 就改。
2. 直接反射或简陋 PropertyGrid：深层嵌套、大集合、循环引用、坏 Getter、敏感字段均失控。
3. 诊断能力散落各工具，无法统一路径、策略、快照与审计语义。

### 2.3 成功标准（SDK 1.0）

| 指标 | 目标 |
|---|---|
| 最小集成 | 宿主 ≤ 10 行代码即可展示任意对象（含安全默认） |
| 包边界清晰 | 三包职责无交叉泄漏；Extensions 解析依赖不进入 Core |
| 默认可信 | Safe 预设下敏感字段脱敏；复制/搜索/快照无原值旁路 |
| 稳定性 | 单节点 Getter/Formatter/Adapter 失败不拖垮宿主进程 |
| 可扩展 | 宿主可注册 Adapter / Formatter / EditConverter / Policy，无需改 Core |
| 可验证 | Core 单元测试覆盖关键能力；Demo 可演示嵌入路径与边界案例 |
| API 纪律 | 公开 API 有清单；破坏性变更需版本策略（见 §5） |

性能与可靠性数值指标沿用 `PRD.md` §4.2 / §11，本文不重复定义。

---

## 3. 用户与嵌入场景

### 3.1 用户角色

| 角色 | 诉求 |
|---|---|
| 宿主应用开发者 | 快速嵌入控件；配置策略；注册领域 Adapter |
| 平台架构师 | 包边界、线程模型、生命周期、安全默认可评审 |
| 现场/支持工程师（间接） | 通过宿主工具查看运行时状态，无需专用页 |
| 安全评审 | 确认脱敏、编辑门控、审计边界 |
| SDK 维护者 | 明确公开面与兼容承诺，避免 Demo 泄漏进契约 |

### 3.2 典型嵌入场景

#### 场景 S1：工具窗 / 诊断面板

宿主在调试或运维窗口中放置 `ObjectViewerControl`，对当前选中业务对象调用 `SetRootAsync`。用户逐层展开、复制路径、搜索已加载节点。

#### 场景 S2：测试前后 Diff

自动化测试或手工验证流程中，宿主在关键步骤捕获快照，与当前状态 Diff，将差异作为证据展示（脱敏后）。

#### 场景 S3：受控现场改参

在显式开启 `EditPolicy`（如 `PublicSetters` 或白名单）的诊断环境中，工程师修改允许的成员；生产默认保持只读。

#### 场景 S4：导入外部配置/报文后统一浏览

宿主引用 Extensions，将 JSON/YAML/XML/CSV 物化为对象后交给同一 Viewer；脱敏与分页规则同等生效。

#### 场景 S5：无 UI 的 Core 检查（可选高级）

仅引用 Core 的宿主可自建会话、加载节点、做快照/搜索；首期**不承诺**第二套 UI，但 Core API 必须可独立使用。

### 3.3 非场景（明确不做）

- 替代 Visual Studio 调试器表达式求值
- 跨进程透明对象代理（后续）
- 自动执行任意方法 / 脚本
- 把 Demo Studio 当作正式产品分发

---

## 4. 包边界与依赖

### 4.1 三包分立（已确认）

```text
宿主应用
  ├─ ObjectViewer.Wpf          （UI 控件，net8.0-windows）
  │     └─ ObjectViewer.Core   （必选，net8.0，零 UI 依赖）
  └─ ObjectViewer.Extensions   （可选：文件导入与格式 Adapter）
        └─ ObjectViewer.Core
```

| 包 | TFM | 职责 | 允许依赖 |
|---|---|---|---|
| `ObjectViewer.Core` | `net8.0` | 会话、图探索、Adapter/Formatter/Policy、路径、搜索、刷新、快照 Diff、编辑写入、数据源抽象契约 | 仅 BCL；**禁止** WPF / 格式解析库 |
| `ObjectViewer.Wpf` | `net8.0-windows` | `ObjectViewerControl`、ViewModel、可见节点投影、内联编辑 UI、工具栏交互 | Core + CommunityToolkit.Mvvm + WPF |
| `ObjectViewer.Extensions` | `net8.0` | JSON/YAML/XML/CSV Provider、格式显示 Adapter、`DataSourceImportService` | Core + YamlDotNet（等解析库） |
| `ObjectViewer.Demo` | 内部 | Studio 壳、示例库、文档标签 | **非 SDK 交付包** |

### 4.2 依赖规则（硬约束）

1. Core **不得**引用 `PresentationFramework`、Dispatcher 或任何 UI 程序集。
2. 格式解析实现（JSON 以外若引入第三方库）**必须**落在 Extensions；Core 只保留 `IObjectDataSourceProvider` 等契约。
3. Wpf **不得**反向依赖 Extensions；需要导入时由宿主组合：先 Import，再 `SetRootAsync`。
4. Demo 中的 `SampleLibrary` / 文档壳逻辑不得提升为公开 SDK API，除非经单独评审。

### 4.3 推荐引用组合

| 宿主需求 | 引用 |
|---|---|
| 仅嵌入浏览/编辑控件 | Core + Wpf |
| 另需文件导入 | Core + Wpf + Extensions |
| 无 UI 自建呈现 | 仅 Core |
| 验证与演示 | Demo（内部） |

---

## 5. 公开 API 面与稳定性承诺

### 5.1 稳定性级别

| 级别 | 含义 | 示例 |
|---|---|---|
| **Stable** | SDK 1.0 对外承诺；破坏性变更需 major bump | `InspectionRequest`、`InspectionOptions`、`ObjectViewerControl.SetRootAsync`、策略接口 |
| **Supported** | 可用且有测试；签名可能随 minor 微调，变更记入发行说明 | 具体默认 Adapter 类、部分 ViewModel 辅助类型 |
| **Internal / Demo** | 不承诺；可随时重构 | Demo `SampleLibrary`、内部可见节点实现细节 |

SDK 1.0 目标：将宿主嵌入所需的最小集合升为 **Stable**；其余在发行说明中标明级别。首期内部落地阶段允许先标 Supported，对外正式发版前完成 Stable 清单冻结。

### 5.2 Core — 宿主应依赖的契约（Stable 候选）

**会话与请求**

- `InspectionRequest` / `InspectionOptions` / `InspectionSession` / `InspectionSessionFactory`
- `ObjectGraphExplorer`（经 Session 使用；直接构造属 Supported）
- `EditPolicyMode` / `ReferenceMode` / `ValueDisplayFormat`

**扩展点**

- `IObjectAdapter` + `ObjectNodeDescriptor` / `ObjectMemberDescriptor` / `ChildPageResult`
- `IObjectValueFormatter` / `FormatterRegistry`
- `IEditValueConverter` / `EditValueParser`
- `IMemberPolicy` / `ISensitiveDataPolicy`
- `ObjectViewerSensitiveAttribute` / `ObjectViewerEditableAttribute` / `ObjectViewerIgnoreAttribute`

**观察结果**

- `ObjectNode`（只读观察模型）、`ObjectPath` 及路径段类型
- 节点枚举：`ObjectNodeKind` / `ObjectValueKind` / `NodeLoadState` 等

**诊断能力**

- `NodeSearch` / `DeepSearchService` 及相关记录类型
- `RefreshScope` / `NodeRefreshResult`
- `SnapshotBuilder` / `SnapshotDiffer` / `ObjectSnapshot*` 类型
- `NodeEditResult` / `NodeEditOutcome`
- `DiagnosticsCollector` / `DiagnosticEvent`

**数据源契约（实现在 Extensions）**

- `IObjectDataSourceProvider`、`DataSourceDescriptor`、`DataSourceLoadOptions`、`DataSourceLoadResult`

**默认组装**

- `ObjectViewerDefaults`（创建带默认 Adapter/Formatter/Policy 的会话入口）

### 5.3 Wpf — 宿主应依赖的契约（Stable 候选）

- `ObjectViewerControl`：嵌入入口；通过 ViewModel 或公开方法设置根对象
- `ObjectViewerViewModel.SetRootAsync(InspectionRequest)`：推荐编程模型
- 用户可见命令能力：展开、搜索、刷新、快照/Diff、复制路径/值、受控编辑（F2/双击）

ViewModel 上具体命令方法名属 Supported；宿主应依赖「能力」而非反射调用私有命令实现。

### 5.4 Extensions — 可选契约（Stable 候选）

- `DataSourceImportService`（`ImportFileAsync` / `ImportTextAsync`）
- `JsonDataSourceProvider` / `YamlDataSourceProvider` / `XmlDataSourceProvider` / `CsvDataSourceProvider`
- `ObjectViewerFormatAdapters`（导入后建议注册的格式 Adapter 集合）

### 5.5 版本与兼容策略

1. **语义化版本**：major = 破坏性公开 API；minor = 新增能力/Supported 调整；patch = 缺陷修复。
2. **默认行为变更**（如脱敏规则变严）视为可接受的 minor，但必须写入发行说明；变松的安全默认需 major 或显式宿主开关。
3. **Internalsealed / 未文档化类型**：不在兼容承诺内。
4. 首个对外 NuGet 发版前，必须附带「公开 API 清单」与最小集成示例。

---

## 6. 宿主集成契约

### 6.1 最小集成路径（WPF）

```csharp
// 1) 引用 ObjectViewer.Core + ObjectViewer.Wpf
// 2) XAML 放置 ObjectViewerControl
// 3) 代码设置根对象

await viewer.ViewModel.SetRootAsync(new InspectionRequest
{
    RootName = "target",
    Value = myObject,
    // Options 省略则 = InspectionOptions.SafeDefault（只读）
});
```

验收：无需自定义 Adapter、无需 Extensions，即可浏览公共属性/字段，敏感名脱敏，大集合分页。

### 6.2 启用受控编辑

```csharp
await viewer.ViewModel.SetRootAsync(new InspectionRequest
{
    RootName = "machine",
    Value = machine,
    Options = InspectionOptions.SafeDefault with
    {
        EditPolicy = EditPolicyMode.PublicSetters // 或 ExplicitlyAllowedMembers / FullTrust
    }
});
```

宿主义务：

- 仅在可信诊断环境打开可写策略
- 理解 Setter 可能有业务副作用
- 需要审计时订阅/采集诊断事件（原值不得入日志，见 `PRD.md` FR-126）

### 6.3 组合文件导入（可选包）

```csharp
var import = new DataSourceImportService();
var loaded = await import.ImportFileAsync(path);

await viewer.ViewModel.SetRootAsync(new InspectionRequest
{
    RootName = loaded.RootName,
    Value = loaded.Value,
    CustomAdapters = ObjectViewerFormatAdapters.All // 或宿主自选
});
```

规则：导入为**一次性快照语义**（`PRD.md` FR-142）；与源文件解耦；重载需显式再次导入。

### 6.4 会话生命周期

| 事件 | 要求 |
|---|---|
| `SetRootAsync` | 取消旧会话未完成加载；清空可见投影；旧结果不得回写新会话 |
| 控件卸载 / 窗口关闭 | 释放会话；不因事件订阅长期持有旧对象图 |
| 快速连续切换根 | 过期加载结果丢弃；UI 不跳回错误选中行 |

### 6.5 线程模型

- 对象读取、枚举、格式化、写入转换在**后台**执行；不得阻塞 UI 线程做全图遍历。
- 可见集合更新必须回到 UI 调度器（Wpf 层职责）。
- 同步 Getter **不能**被安全强杀；超时/警告仅停止等待语义（见 `PRD.md` / Proposal ADR）。
- 宿主不得假设 `SetRootAsync` 返回后已加载整棵树——仅根摘要就绪。

### 6.6 策略与扩展注册

宿主可通过 `InspectionRequest` 注入：

- `CustomAdapters` / `CustomFormatters` / `CustomEditConverters`
- 自定义 `IMemberPolicy` / `ISensitiveDataPolicy`（若工厂支持；否则经 Defaults 组装扩展）

冲突 Adapter 必须按确定性优先级解析（`PRD.md` FR-134）；失败的 `CanHandle` 不得中断解析。

### 6.7 宿主义务清单

1. 选择正确的包组合，不把 Demo 程序集当依赖。
2. 生产环境保持 `EditPolicy = ReadOnly`，除非有明确授权流程。
3. 不绕过 Viewer 直接打印/序列化未脱敏对象到日志（SDK 只能保证经 Viewer 路径的脱敏）。
4. 对可能阻塞的 Getter，优先在业务侧修复或提供专用 Adapter，而非要求 SDK「强杀线程」。
5. 升级 SDK 时阅读发行说明中的默认行为变更。

---

## 7. SDK 1.0 能力矩阵

图例：**✅ SDK 1.0（对齐当前可跑通实现）** · **⏳ 后续** · **📎 引用 `PRD.md`**

### 7.1 Core

| 能力 | 状态 | 说明 / 引用 |
|---|---|---|
| 任意 `object?` 根会话 | ✅ | FR-001~005 |
| 懒加载展开 | ✅ | FR-040~042 |
| 公共实例 Property + Field | ✅ | D-02 |
| 基元 / 字符串 / 枚举 / 常用结构值 | ✅ | |
| 数组 / `IList` 分页 | ✅ | FR-043~044 |
| Dictionary 条目浏览与 Key 路径 | ✅ | |
| `byte[]` 摘要（非按字节展开） | ✅ | |
| 循环引用检测 | ✅ | 引用身份 |
| 共享引用模式（可配置） | ✅ | `ReferenceMode` |
| Getter / Formatter 错误隔离 | ✅ | FR-030~032 |
| 深度 / 字符串 / 节点数限制与 Truncated | ✅ | FR-045~046 |
| 敏感字段默认脱敏 | ✅ | NFR-021~023 |
| 成员 / 敏感 / 编辑策略接口 | ✅ | |
| Adapter / Formatter 注册表 | ✅ | FR-130~134 |
| 已加载节点搜索 | ✅ | FR-090 子集 |
| 受限深度搜索 | ✅ | DeepSearch 边界 |
| 手动刷新（选中 / 子树 / 已加载） | ✅ | |
| 快照捕获（仅已加载、已脱敏） | ✅ | FR-110~114 |
| 快照 Diff | ✅ | FR-115 |
| 受控写入（EditPolicy 门控） | ✅ | FR-120~126 |
| 自定义 `IEditValueConverter` | ✅ | |
| 数据源 Provider **契约** | ✅ | FR-140 |
| `INotifyPropertyChanged` 自动刷新 | ✅ | FR-103；含 INCC；opt-in `AutoRefreshOnNotify` |
| Watch 路径列表 | ⏳ | |
| Task / Exception / Dynamic / 未知 IEnumerable 完整体验 | ⏳ | 部分可能已有基础，完整体验后续 |
| 插件 ALC / 签名 | ⏳ | NFR-025 |
| Source Generator / AOT 专用路径 | ❌ | 2026-12-11 决策放弃:反射 + 表达式树链路与 AOT/trimming 冲突,双路径维护成本大于收益 |
| 远程对象代理 | ⏳ | |
| 数据库查询导入 | ⏳ | FR-146；实现不在 1.0 |

### 7.2 Wpf

| 能力 | 状态 | 说明 |
|---|---|---|
| `ObjectViewerControl` 树表格（扁平投影 + 虚拟化） | ✅ | |
| Name / Value / Type 展示 | ✅ | |
| 展开 / LoadMore | ✅ | |
| 搜索 UI + 结果导航 | ✅ | |
| 刷新命令 | ✅ | |
| 快照 / Diff UI | ✅ | |
| 复制值 / 显示路径 / 稳定路径 | ✅ | |
| 内联编辑 Popup（F2 / 双击 / 菜单） | ✅ | FR-122（双击延迟打开） |
| 可编辑标记（✎） | ✅ | |
| 主题 / 高 DPI | ✅（随 Demo 主题） | 宿主可再皮肤化；完整无障碍 ⏳ |
| WinUI / Avalonia 控件 | ⏳ | Core 预留复用 |

### 7.3 Extensions

| 能力 | 状态 | 说明 |
|---|---|---|
| JSON / YAML / XML / CSV 文件导入 | ✅ | FR-141 V0.2 部分 |
| 导入预算与截断 | ✅ | FR-144 |
| 格式 Adapter（JsonNode / Yaml / XElement 等） | ✅ | |
| `DataSourceImportService` 分发 | ✅ | |
| 数据库 Provider | ✅ | FR-146;`AdoNetDataSourceProvider`(DbProviderFactory 抽象,任意 ADO.NET 引擎)+ 内置 SQLite;只读守卫默认开 |

### 7.4 明确排除出 SDK 交付

| 项 | 归属 |
|---|---|
| SampleLibrary / 示例 JSON 清单 | Demo |
| 多文档标签壳 / StartPage | Demo |
| 「另存示例」工作流 | Demo |

---

## 8. 安全默认与权限模式

### 8.1 Safe 默认（必须）

`InspectionOptions.SafeDefault`：

```text
EditPolicy                 = ReadOnly
ShowNonPublicMembers       = false
ShowStaticMembers          = false
AutoEnumerateUnknownSequences = false
ExecuteQueryable           = false
ReferenceMode              = DetectCyclesOnly
敏感名规则                 = 默认词表 + [ObjectViewerSensitive]
```

经 Viewer 的复制、搜索索引、快照**不得**携带敏感原值（NFR-023）。

### 8.2 宿主升级路径

| 模式 | 何时使用 | 风险 |
|---|---|---|
| Safe（默认） | 生产只读诊断 | 最低 |
| Diagnostic | 内测/实验室；白名单编辑或更多成员 | 中 |
| FullTrust | 明确授权的深度诊断 | 高；仍应审计且避免日志原值 |

预设命名可与 `PRD.md` §13 对齐；SDK 需在文档中给出推荐 `InspectionOptions` 组合，而非强制三个命名工厂（若尚未实现工厂，文档先给 with-表达式示例）。

### 8.3 编辑安全规则（已实现需写入契约）

1. `CanEdit` 由策略计算；写入前再次校验。
2. 转换失败不调用 Setter。
3. Setter 异常只落在该节点（局部失败）。
4. 审计事件不记录原值。
5. 演示用「必抛 Setter」成员不得进入可往返序列化路径（Demo 教训；宿主同类成员需自行规避）。

---

## 9. 非目标与后续路线

### 9.1 SDK 1.0 非目标

1. 第二 UI 栈控件交付
2. NuGet 元包「一把梭」（可另议，非本 PRD 承诺）
3. Watch、远程代理、DB 导入、插件市场
4. 完整无障碍 / 本地化发包（基础键盘与可见状态保留；深度 a11y 后续）
5. 保证所有第三方 Getter 无副作用

### 9.2 建议后续里程碑（非承诺排期）

| 里程碑 | 内容 |
|---|---|
| SDK 1.1 | 公开 API 清单冻结、NuGet 正式包、集成文档与分析器/包验证 |
| SDK 1.2 | INPC 刷新、未知序列显式枚举体验完善、导出 |
| SDK 2.0 | Watch、远程代理、第二 UI 或生成式 Adapter |

具体排期不在本文锁定；以发行说明为准。

---

## 10. 验收标准

### 10.1 内部落地验收（优先）

1. 至少一个真实内部宿主（或 Demo 模拟的嵌入页）仅引用 Core+Wpf 完成 S1。
2. Safe 默认下：Password/Token/ConnectionString 类字段脱敏；复制不到原值。
3. 循环引用对象可打开且不栈溢出；坏 Getter 仅局部 Error。
4. ≥10,000 元素 `IList` 可分页浏览，首屏不一次性创建全部行。
5. 切换根对象后旧加载不污染新会话。
6. 开启 `PublicSetters` 后可编辑合法成员；非法输入不写 Setter。
7. 快照 Diff 对已加载子树给出 Added/Removed/Changed/TypeChanged。
8. 引用 Extensions 时可完成 JSON（及 YAML/XML/CSV）导入并浏览。

### 10.2 可对外门槛（发 NuGet 前）

1. 三包可独立打包；依赖图符合 §4。
2. 公开 API 清单与最小集成示例已发布。
3. Core 测试集（会话、分页、引用、脱敏、搜索、刷新、快照、编辑）全绿。
4. Extensions 导入测试全绿。
5. 发行说明含已知限制：同步 Getter 不可强杀、快照仅已加载节点、Demo 非交付物等。
6. 安全评审确认经 Viewer 路径无敏感原值旁路。

### 10.3 回归锚定

以现有测试工程为锚：

- `ObjectViewer.Core.Tests`（编辑、快照、搜索、刷新、分页、会话、身份/循环、格式化、策略、错误隔离）
- `ObjectViewer.Extensions.Tests`（导入）

新增公开 API 必须有对应测试或集成示例之一。

---

## 11. 文档与示例义务

SDK 1.0（对外前）至少提供：

1. **最小嵌入 README**（本文 §6.1 可摘录）
2. **包选择说明**（§4.3）
3. **安全与编辑警告**（§8）
4. **扩展 Adapter 示例**（自定义类型优先匹配）
5. **与 `PRD.md` 的能力对照**（本文 §7）

Demo Studio 可继续作为可视化验收，但文档须写明：生产嵌入请走 Control + `InspectionRequest`，不要依赖 SampleLibrary。

---

## 12. 风险（SDK 特有）

| 风险 | 影响 | 缓解 |
|---|---|---|
| Demo API 泄漏为「官方用法」 | 宿主耦合示例壳 | 文档切割；包不包含 Demo |
| 公开面过大无法稳定 | 无法语义化版本 | §5 分级；发版前冻结 Stable 清单 |
| 宿主在 UI 线程重活 | 卡顿归咎于控件 | 文档明确线程契约；控件内保持后台加载 |
| 宿主关闭脱敏或 FullTrust 误用于生产 | 泄密 / 误写 | 默认 Safe；发行说明强调 |
| Extensions 解析库版本冲突 | 宿主还原失败 | 控制依赖数量；允许宿主自备 Provider |
| 快照被误认为全图完整 | 错误结论 | UI/文档标明「仅已加载节点」 |

---

## 13. 待决策事项（SDK）

| # | 事项 | 状态 | 备注 |
|---|---|---|---|
| SDK-D01 | 产品定位 = 嵌入式 SDK 优先 | ✅ 已确认 | 2026-11-16 |
| SDK-D02 | 受众 = 内部先落地，API 按对外标准 | ✅ 已确认 | |
| SDK-D03 | UI = 只承诺 WPF；Core UI 无关 | ✅ 已确认 | |
| SDK-D04 | 文档 = 独立 `PRD-SDK.md` | ✅ 已确认 | |
| SDK-D05 | 1.0 范围 = 对齐现有实现 | ✅ 已确认 | |
| SDK-D06 | 打包 = Core / Wpf / Extensions 三包 | ✅ 已确认 | |
| SDK-D07 | 正式 NuGet 包 id 与组织前缀 | ✅ 已确认 | `ObjectViewer.Core` / `ObjectViewer.Wpf` / `ObjectViewer.Extensions`（无公司前缀） |
| SDK-D08 | Stable API 清单冻结时间点 | ⏳ 待决 | 清单初稿见 `doc/PUBLIC_API.md`；对外发版前冻结 |
| SDK-D09 | 是否提供安全/诊断 Options 命名工厂 | ✅ 已确认 | 1.0 不做工厂；`readme.md` 用 `with` 示例 |
| SDK-D10 | 审计事件：SDK 内置 vs 仅回调宿主 | ⏳ 待决 | 1.0 沿用 `DiagnosticsCollector`（无原值）；回调模型后续 |
| SDK-D11 | 快照是否支持持久化文件格式 | ⏳ 后续 | 1.0 仅内存快照 |

---

## 14. Definition of Done（SDK 1.0）

同时满足即可宣称 **ObjectViewer SDK 1.0（内部落地版）**：

- [x] §7 中所有 ✅ 能力有测试或 Demo 可演示路径
- [x] §6 最小集成路径可在干净宿主项目复现（`samples/MinimalHost`）
- [x] §4 包边界无违规依赖（三包 `IsPackable`；Demo/Tests 不可打包）
- [x] §8 Safe 默认行为有自动化覆盖
- [x] §10.1 内部验收项通过（测试 + MinimalHost）
- [x] 已知限制写入 README / 发行说明（`readme.md` / `doc/CHANGELOG.md`）

对外 NuGet 版额外满足 §10.2。

---

## 15. 附录：最小集成检查清单（给宿主开发者）

1. 安装 `ObjectViewer.Core` + `ObjectViewer.Wpf`（需要导入时再加 Extensions）
2. 窗口中放置 `ObjectViewerControl`
3. 使用 `InspectionRequest` + `SetRootAsync` 设置对象
4. 确认未改 Options 时为只读 + 脱敏
5. 需要可写时显式设置 `EditPolicy`，并限制在可信环境
6. 自定义类型优先写 Adapter，而不是要求用户「展开更多反射」
7. 不要引用 Demo 程序集
8. 升级时阅读发行说明中的行为变更

---

*本文是 ObjectViewer 嵌入式 SDK 的需求基线。能力语义细节以 `PRD.md` 为准；实现以 `Proposal.md` 与当前代码为准。修订时请同步更新 §7 能力矩阵与 §13 待决策表。*

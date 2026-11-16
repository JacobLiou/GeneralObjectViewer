---
name: SDK 1.0 delivery
overview: 按 doc/PRD-SDK.md 闭环内部落地版 SDK 1.0：功能已基本齐备，补齐三包 NuGet 元数据、策略注入公开 API、最小宿主样例、README/公开 API 清单与已知限制，并用 pack + 测试验收。
todos:
  - id: pack-metadata
    content: 为 Core/Wpf/Extensions 配置 NuGet 元数据与 IsPackable；Demo/Tests 不可打包
    status: completed
  - id: policy-injection
    content: InspectionRequest/Session 支持自定义 SensitivePolicy/MemberPolicy + 单元测试
    status: completed
  - id: minimal-host
    content: 新增 samples/MinimalHost 干净 WPF 嵌入样例并入 solution
    status: completed
  - id: sdk-docs
    content: 撰写 README、doc/PUBLIC_API.md、CHANGELOG 与已知限制
    status: completed
  - id: verify-dod
    content: dotnet test + pack 验收，并更新 PRD-SDK.md DoD/待决项
    status: completed
isProject: false
---

# ObjectViewer SDK 1.0 内部落地实现计划

## 现状判断

[`doc/PRD-SDK.md`](doc/PRD-SDK.md) §7 中标 ✅ 的能力（浏览、分页、脱敏、搜索、刷新、快照 Diff、受控编辑、文件导入）已在 Core/Wpf/Extensions + 测试中跑通。

未闭环的是 **§14 Definition of Done** 的交付项，而非再堆功能：

| DoD 项 | 现状 |
|---|---|
| §7 能力可演示 | 基本满足（Demo + 测试） |
| §6 干净宿主最小集成 | 缺独立样例工程 |
| §4 包边界可打包 | 工程存在，但无 NuGet 元数据 / `IsPackable` |
| §8 Safe 默认自动化 | 已有脱敏/策略测试 |
| README / 已知限制 | 缺失 |
| 自定义 Policy 注入（§5.2 / §6.6） | **未实现**：[`InspectionSession`](src/ObjectViewer.Core/Graph/InspectionSession.cs) 写死 `DefaultSensitiveDataPolicy` / `DefaultMemberPolicy` |

默认决策（待决项）：
- **SDK-D07** 包 id 使用 `ObjectViewer.Core` / `ObjectViewer.Wpf` / `ObjectViewer.Extensions`（不加公司前缀）
- **SDK-D09** 不做 Options 命名工厂，README 用 `with` 示例
- **SDK-D10/D11** 本轮不改：沿用 `DiagnosticsCollector` 编辑事件（无原值）；快照仅内存

```mermaid
flowchart LR
  host[Host_or_MinimalHost]
  wpf[ObjectViewer.Wpf]
  core[ObjectViewer.Core]
  ext[ObjectViewer.Extensions]
  host --> wpf
  wpf --> core
  host -.->|optional import| ext
  ext --> core
```

## 实现范围

### 1. 三包 NuGet 元数据

更新 [`Directory.Build.props`](Directory.Build.props) 与三份 csproj：

- 版本 `1.0.0`；`Authors` / `Description` / `PackageLicenseExpression`（MIT 或与仓库一致）/ `RepositoryUrl`（若有）
- `ObjectViewer.Core` / `Wpf` / `Extensions`：`IsPackable=true`
- `ObjectViewer.Demo` 与测试工程：`IsPackable=false`
- Wpf 包注明 `net8.0-windows`；Extensions 保留 YamlDotNet 依赖
- 验证：`dotnet pack` 产出三包，依赖图符合 PRD §4（Core 零 UI / 零 YamlDotNet）

### 2. 策略注入 API（唯一实质性 Core 改动）

在 [`InspectionRequest`](src/ObjectViewer.Core/Graph/InspectionOptions.cs) 增加可选：

- `ISensitiveDataPolicy? SensitivePolicy`
- `IMemberPolicy? MemberPolicy`

[`InspectionSession`](src/ObjectViewer.Core/Graph/InspectionSession.cs) / `InspectionSessionFactory.Start` 使用请求注入值，缺省仍为 Default*。

补测试：自定义 `ISensitiveDataPolicy` 可将某字段强制脱敏/放行；确认与 `EditPolicy` 门控仍协作。

### 3. 最小宿主样例 `samples/MinimalHost`

新建净 WPF 工程（只引用 Core + Wpf，**不**引用 Demo）：

- 窗口内放 `ObjectViewerControl`
- `Loaded` 中 `SetRootAsync(new InspectionRequest { RootName = "demo", Value = ... })`
- 可选按钮演示 `EditPolicy = PublicSetters`
- 加入 solution；证明 §6.1 ≤10 行集成路径可复现

### 4. SDK 文档

新增根目录 [`README.md`](README.md)（宿主向）：

- 包选择（Core+Wpf / +Extensions）
- 最小嵌入代码（对齐 PRD §6.1–6.3）
- Safe 默认与编辑警告（§8）
- 自定义 Adapter / Policy 示例
- **明确 Demo / SampleLibrary 非交付物**
- 已知限制：同步 Getter 不可强杀、快照仅已加载节点、脱敏经 Viewer 路径保证

新增 [`doc/PUBLIC_API.md`](doc/PUBLIC_API.md)：按 PRD §5 列出 Stable 候选类型（Control、InspectionRequest/Options/Session、扩展接口、Snapshot/Search/Import 服务等），标明 Demo 除外。

可选短文 [`doc/CHANGELOG.md`](doc/CHANGELOG.md) 记 `1.0.0` 内部落地说明。

### 5. Wpf 宿主友好性小修补（保持最小）

[`ObjectViewerControl`](src/ObjectViewer.Wpf/Controls/ObjectViewerControl.xaml.cs) 已有 `SetRootAsync` / `ViewModel`——保持为官方入口。

若工具栏文案有「快照仅已加载」提示缺口，在现有 StatusText / 快照命令反馈中补一句（已有部分文案则只核文档）。

不把 Demo 的 SampleLibrary 提升为公开 API。

### 6. 验收

```text
dotnet test ObjectViewer.sln
dotnet pack src/ObjectViewer.Core -o artifacts
dotnet pack src/ObjectViewer.Wpf -o artifacts
dotnet pack src/ObjectViewer.Extensions -o artifacts
```

对照 PRD §10.1：脱敏、循环、分页、换根、编辑、Diff、导入——由现有测试 + MinimalHost 手工打开覆盖。

更新 [`doc/PRD-SDK.md`](doc/PRD-SDK.md) §14 DoD 勾选状态与 SDK-D07 结论。

## 明确不做（本轮）

- Watch / 远程代理 / DB 导入 / 第二 UI / INPC 自动刷新 / Options 命名工厂
- 正式推送 NuGet 源、公司包前缀、API 分析器
- 重写通用 `PRD.md` 或大改 Demo Studio

## 关键文件

- [`src/ObjectViewer.Core/Graph/InspectionOptions.cs`](src/ObjectViewer.Core/Graph/InspectionOptions.cs) — Request 策略字段
- [`src/ObjectViewer.Core/Graph/InspectionSession.cs`](src/ObjectViewer.Core/Graph/InspectionSession.cs) — 注入接线
- [`Directory.Build.props`](Directory.Build.props) + 三包 csproj — pack 元数据
- `samples/MinimalHost/*` — 干净嵌入样例
- `README.md` / `doc/PUBLIC_API.md` / `doc/CHANGELOG.md`
- `tests/ObjectViewer.Core.Tests/*` — 策略注入测试

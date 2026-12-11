# ObjectViewer 版本路线

> 版本口径说明:本文的 1.1 / 1.2 / 2.0 是**应用版本号**;`doc/PRD-SDK.md` §9.2 中的 SDK 1.1/1.2/2.0 是**SDK 里程碑**,两者编号独立、内容不同,请勿混淆。
> 实施记录见 `doc/CHANGELOG.md`。

## 推荐实施顺序

### 第一阶段:1.1 稳定性和体验(✅ 已完成,2026-12-07,见 CHANGELOG 1.1.0)

1. ~~修复双击 Popup 生命周期~~(此前已修复,FR-122)
2. ~~完善编辑器~~(下拉编辑器、不可编辑原因、前后值对比、Ctrl+Z/Y)
3. ~~Watch 基础版~~(ObjectPathResolver + WatchService + Watch 面板)
4. ~~Snapshot 持久化~~(.ovsnap 文件、重命名、加载)
5. ~~Diff 过滤和定位~~(任意两快照对比、点击定位)
6. ~~搜索过滤语法~~(name:/value:/type:/path:/状态过滤)
7. ~~导出 Markdown/JSON 报告~~

注:批量编辑多个成员移出 1.1(DataGrid 多选改造大、收益低)。

## 建议版本：ObjectViewer 1.1

### 1. 编辑体验完善

这是当前最值得优先做的部分。

- Value 单元格编辑状态高亮
- 编辑失败原因更详细
- 支持 `Ctrl+Z / Ctrl+Y`
- 编辑前后值对比
- 批量编辑多个成员
- 编辑权限提示
- 支持 `DateTime`、枚举、集合、Nullable 的下拉编辑器
- 支持只读成员显示“不可编辑原因”
- 支持编辑审计记录，但不记录敏感原值

建议验收：

- 双击、F2、右键三种方式行为一致
- Popup 不闪退
- 编辑失败后输入内容保留
- 编辑成功后局部刷新，不重建整棵树

---

### 2. Watch 观察列表

这是从 Object Viewer 走向诊断工具最重要的功能。

用户可以把任意节点加入 Watch：

```text
Device.Status
Device.Temperature
Order.Items.Count
Connection.State
```

功能包括：

- 添加到 Watch
- 删除 Watch
- 自动刷新
- 显示当前值、类型、状态
- 值变化时高亮
- Watch 路径失效时显示原因
- 保存/加载 Watch 配置

建议界面：

```text
Watch
------------------------------------------------
路径                         当前值       状态
device.Temperature           42.5         Changed
device.Status                Running      Stable
order.Items.Count            120          Changed
```

---

### 3. 快照时间线

现在已有 Snapshot/Diff，可以继续做成更好玩的体验。

功能：

- Before / After 快照
- 多个快照时间线
- 快照命名
- 快照持久化到文件
- 快照之间连续比较
- Diff 过滤：只看 Changed、Added、Removed
- 点击 Diff 项自动定位到对象树
- 数值变化显示：

```text
Temperature: 25.0 → 42.5
Status: Idle → Running
```

这是测试和设备诊断场景非常实用的功能。

---

### 4. 更强的搜索和过滤

目前搜索可以增强为“诊断查询”。

建议支持：

- 仅搜索名称
- 仅搜索值
- 按类型搜索
- 按状态搜索
- 只看可编辑成员
- 只看错误节点
- 只看已变化节点
- 搜索结果跳转并自动展开父节点
- 保存搜索条件

可以增加简单表达式：

```text
name:Temperature
type:DateTime
status:error
editable:true
changed:true
```

暂时不建议直接做完整 C# 表达式求值器，安全性和实现成本都太高。

---

## 建议版本：ObjectViewer 1.2

### 5. 对象图视图

这是非常适合 Demo 展示的功能。

除了树形视图，再增加 Graph View：

```text
Order
 ├── Customer
 ├── Items[0]
 └── Parent ↩ Order
```

可视化内容：

- 对象节点
- 引用关系
- 循环引用
- 共享引用
- 集合数量
- 错误节点
- 敏感节点
- 节点颜色表示状态

这会让工具从普通 PropertyGrid 变得非常有辨识度。

---

### 6. 实时监控 Dashboard

允许用户把 Watch 项目转换成卡片：

- 温度卡片
- 状态卡片
- 数值趋势图
- 集合数量图
- 错误计数
- 最近变化列表

例如设备调试：

```text
Temperature     42.5 °C
Voltage         220 V
Status          Running
Error Count     0
Last Update     13:36:12
```

可以支持：

- 定时刷新
- 数值曲线
- 阈值颜色
- 超限提醒
- 暂停/继续监控

---

### 7. 专用值查看器

针对不同类型提供更好的展示：

- JSON 查看器
- XML 查看器
- Markdown 查看器
- Hex 查看器
- Byte[] 查看器
- 图片预览
- Enum 说明
- `Exception` 详情
- `Task` 状态
- `CancellationToken` 状态
- `DataTable` 表格模式

不要让所有类型都只显示成字符串。

---

### 8. 导出和报告

支持导出：

- JSON
- Markdown
- HTML
- CSV
- Snapshot Diff 报告
- 脱敏后的诊断报告

例如生成：

```text
设备诊断报告
生成时间
对象类型
错误节点
变化节点
敏感信息已脱敏
```

注意导出必须复用当前脱敏管线，不能绕过 Viewer 的安全策略。当前安全和 SDK 边界可参考 `readme.md` 和 `PRD.md`。

---

## 可玩的 Demo 功能

这些功能不一定先进入 SDK，但很适合放进 Demo Studio。

### 1. 对象变化录制

点击“录制”后：

- 每秒刷新 Watch
- 记录对象变化
- 显示时间轴
- 支持暂停、回放、快进

类似一个轻量级对象状态录像机。

### 2. 随机对象生成器

内置生成：

- 订单
- 设备
- 网络连接
- 复杂循环对象
- 超大集合
- Getter 异常对象
- 慢 Getter 对象
- 敏感字段对象

用于演示和压力测试。

### 3. 双对象对比

同时加载两个对象：

```text
对象 A                    对象 B
------------------------------------------------
Status = Idle              Status = Running
Count = 10                 Count = 12
Temperature = 25           Temperature = 42
```

比单独的 Snapshot Diff 更直观。

### 4. 节点热力图

根据以下指标给节点上色：

- Getter 耗时
- 刷新次数
- 发生变化次数
- 错误次数
- 子节点数量

这样可以快速发现“最慢”或“最不稳定”的对象成员。

### 5. 一键演示模式

准备几个演示场景：

- 循环引用
- 共享引用
- 10,000 条集合
- 脱敏数据
- Getter 抛异常
- 受控编辑
- Snapshot Diff
- 实时 Watch

Demo 启动后可以像产品展览一样逐个点击体验。

---

## 暂时不建议优先做

以下功能价值高，但风险和成本也高：

1. 任意 C# 表达式执行
2. 任意方法调用
3. 远程对象代理
4. 数据库 SQL 查询编辑
5. 自动修改私有字段
6. 插件市场
7. 完整 WinUI/Blazor 多端 UI
8. 复杂的对象序列化恢复

尤其是“表达式执行”和“远程代理”，需要单独的安全模型、超时隔离和权限体系。

---

## 推荐实施顺序

### 第一阶段：1.1 稳定性和体验

1. 修复双击 Popup 生命周期
2. 完善编辑器
3. Watch 基础版
4. Snapshot 持久化
5. Diff 过滤和定位
6. 搜索过滤语法
7. 导出 Markdown/JSON

### 第二阶段:1.2 诊断能力(✅ 已完成,2026-12-07,见 CHANGELOG 1.2.0)

1. ~~Watch 自动刷新~~
2. ~~实时变化高亮~~
3. ~~Dashboard 卡片~~(含数值趋势、阈值提醒)
4. ~~专用查看器~~(JSON/XML/Hex/图片/枚举/Exception/Task/CancellationToken/元数据;Markdown 渲染与 DataTable 表格模式未做)
5. ~~对象图视图~~(已加载子图布局 + 引用/循环引用虚线边)
6. ~~性能统计~~(节点计数器 + 热力图)
7. ~~诊断报告~~(统计 Top 表 + 已加载树)

### 第三阶段：2.0 平台化(进行中)

1. ~~插件发现与隔离~~(✅ PluginCatalog + 可收集 ALC)
2. ~~自定义渲染器~~(✅ IValueViewProvider 值查看器扩展点;控件级 UI 不做)
3. ~~数据库 Provider~~(✅ AdoNetDataSourceProvider + 内置 SQLite,FR-146)
   - 另完成计划外项:~~INPC 自动刷新~~(✅ FR-103,`AutoRefreshOnNotify` + `ExternalChangesDetected` 批)
4. 远程代理
5. ~~Source Generator / AOT 支持~~(❌ 2026-12-11 决策放弃:核心链路依赖反射 + 表达式树 setter,与 AOT/trimming 天然冲突;插件运行时加载亦与 NativeAOT 互斥。双路径维护成本大于收益,出现硬需求再评估)
6. 多 UI 平台

## 我最推荐的下一个版本组合

如果只选一组功能，我建议：

> **Watch + Snapshot 时间线 + Diff 定位 + 导出报告 + 对象图视图**

这组功能开发风险适中，但能明显提升产品完整度，也最容易在 Demo 中展示出“这个工具不只是 PropertyGrid”的差异化。
# 接缝契约 API 参考

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第四册。
> 阅读顺序：[README](README.md) → [架构与模块手册](architecture.md) → [时间与确定性模型](time-and-determinism.md) → **本文** → [测试、构建与二次开发](build-and-testing.md)。

> **2026-09 抽象清理**：本册原描述的 `AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` / `ITargetStateProvider` / `IPerceptionInterpreter` / `IResolutionFactory` 已随「公共面纯化」**整体迁出引擎**（2026-09），对应章节已删除。具体实现与数值不在 sim 引擎内维护。

---

## 0. 什么是"接缝"

引擎的边界不是"引擎能做什么"，而是**"引擎知道什么"**。凡是引擎结构上不可能知道的（谁死了、数值怎么变、渠道走哪条、什么算伤害、哪条消息该不该送），引擎一律**只定义契约，不提供默认实现**。

这条分工的固定形状：

```
引擎：管道 + 契约 + 数据形状         调用方：判定 + 数据 + 策略
      （什么时候结算）                    （成不成功）
      （结果怎么写进世界史）              （数值怎么变）
      （接口长什么样）                    （实现是什么）
```

**三条不可协商的纪律**：

| # | 纪律 | 后果 |
|---|---|---|
| **S-1** | 接缝**必须注入**，不注入 = **编译不过** | 而不是静默退化到引擎自带的算法 |
| **S-2** | 引擎侧编排代码**不得 `new` 任何具体实现** | 可被 grep 检查：`rg "new ImpactResolver\(" ShadowEmpire.Sim/Core/WorldTick.cs` → 0 命中 |
| **S-3** | 引擎**不提供默认实现**（`ImpactResolver` 是**参考实现**，不是默认值） | 换人 = 换注入对象，不改引擎代码 |

违反 S-1 的合理解释只有一种：**这个信息引擎真的自己知道**（如 `WorldState`、`ResolvedTick`）。除此之外一律走接缝。

---

## 1. 接缝总表

### 1.1 调用方 → 引擎（注入）

| 接口 | 注入点 | 必填 | 调用方负责回答 | 章节 |
|---|---|---|---|---|
| `IGameDataPaths` | `SeedLoader.Load` | 用此重载时必填 | 种子 / 调参 JSON 在哪 | [§2](#igamedatapaths) |
| `IImpactResolver` | **`ImpactPipeline` 构造**（`WorldTick` 构造已 `[Obsolete]`） | **是** | 动作成不成功、数值怎么变 | [§2](#iimpactresolver) |
| `IMessageRouting` | `MessageBus` 构造 | **是** | 这条消息走哪条渠道 | [§2](#imessagerouting) |
| `IEntityRegistry` | `WorldStateReader.EntityRegistry` | 否（可选） | 实体是否曾登记 / 存活 / 解散 | [§2](#ientityregistry) |
| `IFieldBinder` | `WorldStateReader.FieldBinder` | 否（可选） | 「剧本字段名 → 强类型读取」的绑定表 | [§2](#ifieldbinder) |
| `ICondition` / `IConditionDetail` | 放进 `ConditionSet.Conditions` | 否（按需） | 一条自定义条件语义 | [§2](#icondition--iconditiondetail) |

> **2026-09 抽象清理**：原 `ITargetStateProvider` / `IPerceptionInterpreter` / `IResolutionFactory` 三条接缝**已从引擎移除**——目标有效性判定、事件解读、意图转决议已随「公共面纯化」整体迁出引擎（2026-09）。引擎不评估目标是否有效，也不再持有自治主体类。**写新代码不要引用这三个名字。**

### 1.2 引擎 → 调用方（回调）

| 回调 | 挂在 | 触发时机 | 章节 |
|---|---|---|---|
| `OnEventOccurred` | `EventEngine` | 计划落地成事件 | [§3](#31-oneventoccurred) |

> 它同时是**投递链的起点**：`PerceptionDecisionLoop` 构造时把它接到 `MessageBus.Publish`，于是"事件落地"自动产生消息（见 [seams.md §4](#4-最小装配示例)）。

> **2026-09 抽象清理**：原 `OnNotOccurred` / `OnPlayerConfirmationRequested` / `OnVoteReconfirmRequested` 三个回调**已从 `EventEngine` 移除**——玩家交互属游戏逻辑。`EventEngine` 公开回调目前只剩 `OnEventOccurred` 一个（见 [EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs) 头注）。

### 1.3 引擎侧可选接缝（**非必填** · 2026-XX 抽象清理新增）

> 与 §1.1 的"必填接缝"对照：以下三条是**可选注入**——不注入时引擎使用**默认实现**（机制层面），与旧行为 100% 等价。它们用于把"展示 / 分类 / 归并"职责从 EventEngine 抽出，让调用方在不破坏零侵入的前提下覆盖游戏化标签或归并维度。

| 接口 | 挂在 | 默认实现 | 调用方负责回答 | 章节 |
|---|---|---|---|---|
| `IEventFormatter` | `EventEngine.Formatter` | `DefaultEventFormatter` | 决议/事件/证据的字符串与 stateChanges 字典长什么样 | [§2](#ieventformatter可选--2026-xx-抽象清理新增) |
| `IEventClassifier` | `EventEngine.Classifier` | `DefaultEventClassifier` | 5 个语义 key → 落盘字符串 | [§2](#ieventclassifier可选--2026-xx-抽象清理新增) |
| `IInitiatorClassifier` | `EventEngine.InitiatorClassifier` | `DefaultInitiatorClassifier` | `ITarget` → `EventSource` 的归并维度（按 ITarget.Id 字符串） | [§2](#iinitiatorclassifier可选--2026-xx-抽象清理新增) |

**为什么不是必填**：这些职责的产物（世界史的 `description` / `stateChanges` / `eventType`）的**键名**和**基础语义**是引擎**机制**层面的（tOccur / resolvedTick / leadTime / closedBy / retractionTrigger / evidence.*），游戏层若不接入默认实现，存档与断言零差异。**默认实现留在引擎内不破"零反向依赖"硬约束**——它们不含任何游戏术语。

---

## 2. 调用方实现的接缝

### `IGameDataPaths`

[IGameDataPaths.cs](../../verify/ShadowEmpire.Sim/Core/IGameDataPaths.cs)

```csharp
public interface IGameDataPaths
{
    string SeedPath { get; }      // 世界种子 JSON
}
```

- **为什么存在**：解耦前引擎常量硬编码了 `"sim/seed/world_v0.6.json"` 这类路径，使引擎**知道游戏仓库长什么样**。现在引擎不持有路径常量、不做文件系统探测——**只负责"拿到一个路径 → 读 → 解析 → 返回对象"**。
- **便利实现**：`ExplicitGameDataPaths(seedPath)`，参数为空即抛 `ArgumentNullException`。
- **2026-09 · `TuningPath` 已删除**：调参 JSON 从不由引擎读取。`TuningParams` 有 119 个 public 字段而引擎消费 0 个，调参属游戏内容——调用方在自己的 `IImpactResolver` 实现里自行加载。引擎侧只提供 `JsonLoader` 的通用原语（`GetDouble` / `GetInt` / `GetString` / `GetBool` / `Require` / `ParseEnum`）供其解析。
- **配套入口**：`SeedLoader.Load(seed, IGameDataPaths)` → 转发到 `Load(seed, paths.SeedPath)`。缺文件抛 `FileNotFoundException`，**无兜底**（[SeedLoader.cs](../../verify/ShadowEmpire.Sim/Core/SeedLoader.cs)）。
- **CI 判据**：引擎的 `.cs` / `.csproj` 中不得出现 `using` 任何调用方命名空间、不得 `ProjectReference` 游戏项目、不得硬编码 `data/` 路径或具体势力名。注释中提及迁移来源不违反本判据（仅作沿革留存）。

### `IImpactResolver`

[IImpactResolver.cs](../../verify/ShadowEmpire.Sim/Core/IImpactResolver.cs)

```csharp
public interface IImpactResolver
{
    ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact);
}
```

- **调用方负责**：数值怎么算、`ImpactResult.Verdict` / `Outcome` / `Prototype` 怎么定、以及**是否就地修改 `nation`**。
- **`nation` 是 `ITarget` 不是 `NationState`**：引擎已不再持有势力承载类型（已随「公共面纯化」迁出引擎，2026-09）；调用方若需具体字段自行向下转型。
- ⚠ **`ITarget` 不是 `IAgent`，两者不要合并**：`ITarget` 只有 `string Id`（**身份**切面，引擎只读它，可退化成纯壳——地点也是 `ITarget`）；`IAgent` 是引擎**主动回调**的**行为**切面。"目标收到影响后要反馈"这条推理不成立——引擎从不回调 `ITarget`，反馈的接收端是 `IAgent.OnPerception`。完整论证见 [03-decision-system.md §2.1.5](03-decision-system.md#215-iagent--itarget--两个切面不是同一个东西不要合并)。
- **引擎负责**：什么时候结算、结算结果怎么入世界史、因果链怎么连。`ImpactPipeline.ResolveBatch` 依次调 `IActionTranslator` → `IImpactResolver` → `ITargetLookup`，再把 `ImpactResult.Changes` 摊成 `StateChangedFact`（[ImpactPipeline.cs](../../verify/ShadowEmpire.Sim/Core/ImpactPipeline.cs)）。
  > **2026-09-30 · 注入点已迁移**：`WorldTick`（原注入点）是全仓孤儿，且属**栈一**——而栈一没有影响阶段接线。已标记 `[Obsolete]`。本接缝本身**没死**，它经由栈二的 `ImpactPipeline` 继续服役。见 [ADR-0015](adr-0015-two-parallel-stacks.md)。
- **diff 不靠快照算**：历史节点里的新旧值取自 `ImpactResult.Changes`（调用方给的 `FieldChange.Before/After`）；未提供 `Text` 时引擎按 `"前 -> 后"` 格式化。**键由调用方定义**，引擎不产生任何预设词汇。
  > 栈二的具体形状：路径为 `entities.<TargetId>.<Field>`，算子恒为 `MutationOp.Set`（**净结果的绝对值**，不是增量），载荷是 **f32 的位模式**装在 `PayloadRef.ContentId`（`Schema="f32.v1"`, `SizeBytes=4`）。`Before == After` 的项**不写行**。
- **实现侧的返回契约**：`ImpactResult.NationName` 仅用于展示，并作为事实路径的 `势力名.` 前缀；真正的定位靠 `impact.TargetNationId`（显式字段优先），`Description` 里的 `@xxx` 解析只是 **R-01 修复前的兼容回退**——新代码一律填 `TargetNationId`。

数据形状：

```csharp
public class ImpactEvent
{
    public int    Type { get; set; }                       // 枚举已迁出引擎，改 int（见下）
    public int    TargetFaction { get; set; }              // 0 = Hawk | 1 = Dove
    public string TargetNationId { get; set; }             // 显式定位，优先
    public float  Intensity { get; set; } = 100f;
    public EventSource Source { get; set; } = EventSource.Player;
    public int    TickNumber { get; set; }                 // 由 WorldTick 回填
    public string Description { get; set; }                // 仅供人读日志
}
```

`Type` 与 `TargetFaction` 都是 **`int`**，不是枚举：原本的 `ImpactType` / `FactionType` 枚举属游戏内容，已随「公共面纯化」迁出引擎（2026-09），引擎侧只保留接缝协议字段本身（[ImpactTypes.cs](../../verify/ShadowEmpire.Sim/Core/ImpactTypes.cs#L9-L35)）。**引擎只搬运这个整数，不解释它的含义**——具体数值语义由 resolver 实现的接缝方负责。

`ImpactResult` 字段（[ImpactTypes.cs](../../verify/ShadowEmpire.Sim/Core/ImpactTypes.cs)）：`NationName` / `Changes` / `Verdict` / `Type` / `Prototype` / `Outcome`。全部为**数据形状**，引擎只读不解释。

> **2026-09 · 通用化**：原类持有 14 个具名字段（`PrevHawk` / `NewDove` / `VacHawkGain` / `FengSheng` / `PhysicalLoss` / `DeltaHawk` / `PrevTendency` …），编码的是某一款游戏的"鹰/鸽二元党派 + 封圣 + 继位空位"模型；`WorldTick` 与 `ImpactPipeline` 更把这些名字**硬编码成世界史事实键**。现改为 `IReadOnlyList<FieldChange>`：

```csharp
public struct FieldChange
{
    public string Field { get; set; }   // 调用方自定义的字段名，引擎不解释
    public float  Before { get; set; }
    public float  After  { get; set; }   // 写进世界史的就是这个
    public string Text   { get; set; }   // 可选；null 时引擎按 "前 -> 后" 格式化
    public bool   Changed => Before != After;   // 未变化则不写事实
}
```

`Changes` 的键**完全由调用方定义**：引擎只负责"按键写 `StateChangedFact` + 按键写历史行"。`Verdict` 是引擎唯一真正需要知道的概念（动作成败的理由，进 `ActionResolvedFact.Reason`）；`Prototype` / `Outcome` 是纯字符串标签，为空则不写行。

**`ImpactType` 枚举已不在引擎内**：[Enums.cs](../../verify/ShadowEmpire.Sim/Core/Enums.cs) 共 56 行，只含两个枚举——`EventSource`（4 档）与 `PriorityLevel`（5 档）——**不含 `ImpactType`**。因此新增一种影响类型 = 由接缝方约定一个新的 `int` 取值 + 在 resolver 实现里加分支，**引擎侧不改代码**。

> **参考实现与领域求解文件已整体迁出引擎（✅ 已收口 · 2026-09）**：`ImpactResolver` 的参考实现与其余领域求解文件（`FactionPowerModel` / `PropagationEngine` / `ReactionMatrix` / `PersonGenerator` 等）已随「公共面纯化」**整体迁出引擎**。引擎侧**只保留本接缝与 `ImpactEvent` / `ImpactResult` 数据形状**（[ImpactTypes.cs](../../verify/ShadowEmpire.Sim/Core/ImpactTypes.cs)）；`WorldTick` 构造不注入仍抛错。
>
> 该裁定的口径是「**引擎 = 纯机制**」：凡含专有名、含领域公式、含需按剧本校准的数值的模块都不进引擎。**这是一条本仓库自身的边界决定**，不因调用方的项目结构而变——不要因为"反正那边已有现成实现"就把领域求解重新加回引擎。

### `IMessageRouting`

[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs#L265-L272)

```csharp
public interface IMessageRouting
{
    DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
}
```

- **调用方负责**：渠道选择需要"城市间位置关系 / 电报局分布 / 通商口岸"这类**游戏层**数据，而引擎不认识具体地名。
- **返回 `null` = 该渠道对这条 listener 不可达**（本消息不投递）。注意这与机密判定不同：机密判定由 `MessageBus` 按 `tier >= secrecy` 做，本接口只管"走哪条路"。
- `DeliveryChannel` 五档：`Direct` / `Telegraph` / `Newspaper` / `Courier` / `WordOfMouth`（[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs#L23-L39)）。**这是渠道的身份，不是它的参数**——延迟区间与保真度基准全部来自 `DeliveryTable`（tuning JSON），不进代码。

`DeliveryTable` 由调用方自行构造并注入 `MessageBus`，其行为契约：

| 成员 | 语义 | 缺项行为 |
|---|---|---|
| `Add(DeliveryChannelRule)` | 登记渠道 | 参数越界（延迟负 / 上界小于下界 / 保真度不在 0–1）抛 `ArgumentOutOfRangeException` |
| `Get(channel)` | 取渠道参数 | **缺表 = 抛 `InvalidOperationException`**，不静默兜底 |
| `SecrecyDelayMultiplier(int)` | 机密对延迟的乘子 | 缺键 = 1.0（不减速） |
| `TierFidelityMultiplier(ListenerTier)` | 听众档对保真度的乘子 | 缺键 = 1.0（不衰减） |

投递公式（由 `MessageBus.BuildMessage` 实现，调用方只需提供表）：

```
delay    = round( rng.NextInt(delayMin, delayMax + 1) × (1 + secrecySlowdown[secrecy]) )
tArrive  = tOccur + delay
fidelity = clamp( fidelityBase[channel] × listenerDecay[tier], 0, 1 )
```

**三条约束**：`delay` / `fidelity` 一律查表（禁解析式）；`fidelity` 是"三档置信度"（≥0.7 / 0.4–0.7 / <0.4）的来源；地理只影响 `delay`，不影响可见性。

**入队判定**：`listenerTier >= event.secrecy`，**自涉豁免**——发起者无条件入队（"我做的事我不用等报纸"）。

`ListenerTier` 与事件 `Secrecy` **共用同一 0–4 标尺**（[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs#L41-L65)）：

| 值 | Tier（渗透度） | Secrecy（机密程度） |
|---|---|---|
| 0 | 平民聚合层 | 公开 |
| 1 | 普通成员 | 低 |
| 2 | VIP 人物 | 中 |
| 3 | 势力核心 / 家族主事 / 党派领袖 | 高 |
| 4 | 间谍网 / 守夜司 | 绝密 |

> **这不是"重要性排序"，是"渗透度排序"**——同一把尺子的另一端。

### 历法：已不属于接缝

`IGameCalendar` / `SimpleGameCalendar`（原含月长、`ToDate`、`ToAbsolute` 等历法方法）已随 **ADR-0001 从引擎整块删除**——**引擎不持有历法，也不再注入历法**。引擎里也没有任何"按间隔复检"的时间锚点：`CheckAnchor` / `CheckProgress` / `CheckRecord` 已随「公共面纯化」删除（[EventSkeleton.cs](../../verify/ShadowEmpire.Sim/Events/EventSkeleton.cs#L13-L19) 头注）。因此本册不再有历法接缝；`EventEngine` / `WorldStateReader` 的构造签名里也不再有历法参数（[EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L62-L71) 为三参构造）。

### `IEventFormatter`（**可选** · 2026-XX 抽象清理新增）

[IEventFormatter.cs](../../verify/ShadowEmpire.Sim/Core/IEventFormatter.cs)

```csharp
public interface IEventFormatter
{
    string DescribeResolution(Resolution r);                       // 决议 → description 串
    string DescribeOccurred(OccurredEvent e);                      // 事件 → description 串
    Dictionary<string, string> BuildOccurredChanges(OccurredEvent e);
    Dictionary<string, string> BuildEvidenceChanges(PendingOccurrence p);
}
```

- **必填性**：**可选**。`EventEngine.Formatter` 默认 `new DefaultEventFormatter()`。
- **`RetractionChanges` 已删除** —— 引擎不持有目标撤回判定（已迁出引擎），该方法没有数据可格式化。`BuildEvidenceChanges` 相应移除了 retraction / progress 字段（见 [IEventFormatter.cs](../../verify/ShadowEmpire.Sim/Core/IEventFormatter.cs) 头注）。
- **抽出动机**：原本 EventEngine 内联了字符串拼接方法，把字典键名直接落到世界史节点。这**展示职责**与"事件管道"机制耦合，违反零反向依赖的"判定权外置"精神。
- **抽象边界**：本接缝只负责**字符串与字典的产出形状**（键名约定、字段顺序、数值精度）。游戏层可注入实现来适配自家日志 / 纪要风格，但**不应**借此往世界史写游戏专有术语（那是数据形状的扩展，不在本接缝范围）。
- **默认实现保留在引擎内**——它与游戏内容无关（仍是 tOccur / resolvedTick / leadTime / closedBy 等机制键名），不破"零反向依赖"硬约束。
- **回归保证**：引擎测试断言仅匹配 `NodesOfType(history, "PendingCancelled")` / `"TargetChoiceRequested"` / `"ResolutionRecorded"` 等字面量，`DefaultEventFormatter` 与旧方法对这些字面量输出**完全一致**。

### `IEventClassifier`（**可选** · 2026-XX 抽象清理新增）

[IEventClassifier.cs](../../verify/ShadowEmpire.Sim/Core/IEventClassifier.cs)

```csharp
public interface IEventClassifier
{
    string ResolutionRecorded();        // "ResolutionRecorded"
    string PendingCancelled();          // "PendingCancelled"
    string OccurredPrefix();            // "Occurred:" (引擎会把 ev.EventType 拼到后)
    string TargetChoiceRequested();     // "TargetChoiceRequested"
    string ResolutionSuperseded();      // "ResolutionSuperseded"
    string PendingExpired();            // "PendingExpired"
}
```

- **必填性**：**可选**。`EventEngine.Classifier` 默认 `new DefaultEventClassifier()`，6 个方法 1:1 返回旧字面量。
- **抽出动机**：EventEngine 原本在 6 处直接写死 `"ResolutionRecorded"` / `"PendingCancelled"` / `"Occurred:"` / `"TargetChoiceRequested"` / `"ResolutionSuperseded"` / `"PendingExpired"` 字面量。这些字符串进 `WorldHistory` 的 `eventType` 字段，游戏层若想加自己的分类（如「决议作废:预算未到位」这类扩展）只能绕开引擎。
- **抽象边界**：引擎机制层 6 个**固定**语义 key（"决议被记录 / 待定被撤销 / 事件落地 / 目标选择挂起 / 决议被取代 / 待定超期"），翻译成层让上层覆盖落盘字符串。
- **为何不暴露为开放 string → string 字典**：6 个语义 key 是引擎**机制**固定的状态变迁点——强制覆盖 6 个方法而不是塞字典，避免"忘配某 key → 默认 null → 历史出错"的失误（承本项目一贯做法：**让错误写法做不到**）。
- **扩展方式**：调用方需要新分类时，在 `IEventClassifier` 实现里把分类信息塞进对应方法的返回值（如 `PendingCancelled()` 可返回 `"PendingCancelled:BudgetShortage"`），引擎侧无需改动。

### `IInitiatorClassifier`（**可选** · 2026-XX 抽象清理新增）

[IInitiatorClassifier.cs](../../verify/ShadowEmpire.Sim/Core/IInitiatorClassifier.cs)

```csharp
public interface IInitiatorClassifier
{
    EventSource Classify(ITarget initiator);
    // null 发起主体 → 由实现决定（默认 = SimEngineTrigger）
}
```

- **必填性**：**可选**。`EventEngine.InitiatorClassifier` 默认 `new DefaultInitiatorClassifier()`，与原私有 `SourceFromInitiator` 字节级等价。
- **抽出动机**：原 `EventEngine.SourceFromInitiator` 把 6 档 `RefKind`（Faction / Group / Npc / City / SimEngine / Player）归并到 4 档 `EventSource`（Player / ThirdParty / WorldAutonomy / SimEngineTrigger）。**这是政治角色归并**，严格说属游戏层职责——不同游戏对"Npc 是 Player 还是 WorldAutonomy"会有不同归并。
- **抽象边界**：归并维度完全交给调用方。引擎只要求返回 `EventSource` 不为 null。
- **未来扩展**：若需要把 Npc 单列为第 5 档 `EventSource`，需要先扩 `EventSource` 枚举（这是引擎变更），再让调用方实现 `IInitiatorClassifier`。
- **2026-XX 抽象清理**：参数从 `SubjectRef` 改为 `ITarget` —— 引擎不再持有 RefKind 6 档枚举（已迁出引擎），归并维度完全由调用方决定（按 ITarget.Id 字符串）。

### `IEntityRegistry`

[WorldStateReader.cs](../../verify/ShadowEmpire.Sim/World/WorldStateReader.cs#L255-L262)

```csharp
public interface IEntityRegistry
{
    bool Contains(string entityId);      // 是否"曾登记过"（死亡后仍 true）
    bool IsAlive(string entityId);       // 未死亡、未解散
    bool IsDissolved(string entityId);
    void MarkDead(string entityId);
    void MarkDissolved(string entityId);
}
```

- **必填性**：可选。`EventEngine` 构造的 `entities` 参数默认 `null`；传入时会同时挂到 `WorldStateReader.EntityRegistry` 上。
- **用途**：供给 `WorldContext` 的 `entities.X.alive` / `entities.X.exists` 路径条件（[Conditions.cs `EntityField`](../../verify/ShadowEmpire.Sim/Core/Conditions.cs#L236-L240)）。
- **与 `ITargetStateProvider` 的分工**（易混）：前者供**条件求值**读实体状态；后者供**目标撤回判定**给出成因分类。**不要用一个替代另一个**。
- **语义坑**：`Contains` 是"曾登记过"（死亡后仍 true）；生死判定**必须**用 `IsAlive`。这条在注释里被反复强调（[WorldStateReader.cs](../../verify/ShadowEmpire.Sim/World/WorldStateReader.cs#L22-L25)）。
- **便利实现**：`EntityRegistry`（内存版，`Register` 为额外方法）。

### `IFieldBinder`

[FieldKey.cs](../../verify/ShadowEmpire.Sim/Core/FieldKey.cs) · [IFieldBinder.cs](../../verify/ShadowEmpire.Sim/Core/IFieldBinder.cs)

```csharp
public interface IFieldBinder
{
    bool TryRead(object entity, string field, out double value);
    bool KnowsField(string field);        // 仅供装配期校验使用
}
```

- **必填性**：**可选**。挂在 `WorldStateReader.FieldBinder`；为 `null` 时 `TryGetEntityValue` 走原反射路径，行为与本接缝引入前**逐位一致**。
- **用途**：把「剧本 JSON 里的字段名字符串」翻译成「对实体的强类型读取」。`PathCondition` 从数据读 `entities.<id>.<field>`，运行时才知道字段名；泛型键无法从运行时字符串构造，所以需要这张表。
- **装配**：调用方用自己的 `FieldKey<T>` 声明全部字段键，再用 `FieldCatalog.Erase` 转成 `FieldBinding` 交给 `DelegateFieldBinder`：

```csharp
// 调用方侧：全部字段名由本游戏定义，引擎不提供任何一张
public static class NationField
{
    public static readonly FieldKey<NationState> Order = new FieldKey<NationState>("Order", x => x.Order);
    public static readonly FieldKey<NationState> EffectiveTroops =
        new FieldKey<NationState>("EffectiveTroops", x => x.Troops / Math.Max(1, x.Cities));
}

reader.FieldBinder = new DelegateFieldBinder(new[]
{
    FieldCatalog.Erase(NationField.Order),
    FieldCatalog.Erase(NationField.EffectiveTroops),
});
```

- **与 `PathResolver` 的分工**：`PathResolver` 认识 `entities.<id>.<field>` 这套**路径语法**；`IFieldBinder` 只认纯粹的**字段名**，不知道路径长什么样。两层都不知道对方词汇。
- **纪律**：`DelegateFieldBinder` **不是"引擎默认实现"**（接缝纪律 S-3）——它对具体游戏零知识，绑定表完全来自调用方。引擎提供的是**容器**，不是**词汇**。重复字段名一律抛 `SimConfigurationException`（硬约束 5）。
- **装配期校验**：`FieldBinderValidator.ValidateConditions(binder, conditions, sourceName)` 把「剧本字段名拼错 → 求值期静默 `Unknown` → 计划被判 `Cancelled`」这条静默降级（违反硬约束 5）提前到**启动时**抛错。**只校验字段名，不校验实体 id**——实体是动态的（势力会解散、NPC 会死），按 id 校验会产生假阳性。`EntityField.Exists` / `Alive` 是引擎自带伪字段，由 `ctx.Exists()` / `ctx.IsAlive()` 供给，豁免校验。
- **实测收益**（net8.0 Release，200 万次，走**真实引擎路径** `WorldStateReader.TryGetEntityValue` vs `ctx.TryGet(FieldKey,…)`）：

  | 路径 | 耗时 | 分配 |
  |---|---|---|
  | 反射退路 | ~165 ns/op | **24 B/op** |
  | `FieldKey<T>` | ~35 ns/op | **0 B/op** |

  即 **~4.7× 提速 + 消除全部 GC 压力**。那 24 B/op 是 `PropertyInfo.GetValue` 对 `double` 的装箱，缓存 `PropertyInfo` 省不掉，只有强类型签名能根治。（上表是端到端、含 `GetEntity` 字典查找的真实数字；只隔离「读字段本身」时差距更大。）
- **它修掉的两个静默缺陷**：反射路径 (a) 字段名拼错、(b) 类型不是 `float`/`double`/`int`（如 `long`）——**都静默返回 false**，最终表现为 `ConditionStatus.Unknown` → 计划被判 `Cancelled`，全程零报错。`FieldKey<T>` 下两者都是编译错误。

### `ICondition` / `IConditionDetail`

[Conditions.cs](../../verify/ShadowEmpire.Sim/Core/Conditions.cs)

```csharp
public interface ICondition
{
    string Id { get; }
    string Describe();
    bool IsMatch(WorldContext ctx);
}

public interface IConditionDetail          // 可选实现：能给出完整证据链
{
    ConditionVerdict EvaluateDetail(WorldContext ctx);
}
```

**求值纪律（硬约束，所有实现必须遵守）**：

1. **纯函数**：`IsMatch` 无副作用，不得修改 `ctx` / 世界状态；
2. **不消耗 PRNG**（确定性）；
3. 同一世界状态下重复调用结果一致；
4. 引用的状态必须可被至少一个情报渠道探知。

**扩写方式**：新增条件 = **新增一个 `ICondition` 实现类**，而不是往枚举 / 解析器里加分支。这条被写成"反设计警告"（[Conditions.cs](../../verify/ShadowEmpire.Sim/Core/Conditions.cs#L20-L25)）。

**`WorldContext` 是条件与游戏世界之间的唯一通道**（[Conditions.cs](../../verify/ShadowEmpire.Sim/Core/Conditions.cs#L152-L214)）：

```csharp
public abstract class WorldContext
{
    public abstract int  Tick { get; }

    public abstract bool Exists(string entityId);
    public abstract bool IsAlive(string entityId);
    public abstract bool IsDissolved(string entityId);

    public abstract bool NationExists(string nationId);
    public abstract bool TryGetNationValue(string nationId, string field, out double value);
}
```

> 另有两个非抽象便利方法 `NationValueAtLeast` / `NationValueAtMost`。原 `HasPassedVote` / `HasPlayerConfirmation` 已随玩家交互机制移出引擎（`VoteRequirement` / `PlayerConfirmation` 类型已删）。

**纪律**：只暴露**强类型查询方法**，**不暴露路径字符串解析**。需要新查询时**新增方法**，而不是扩展一个字符串解析器（往 `WorldContext` 加 `TryRead(string)` 会把扩展性锁死在"路径字符串 + double"的天花板下）。

> **2026-09 · `NationField` 常量表已删除**：字段名完全由调用方定义。`WorldStateReader` 按调用方传入的字符串反射查同名 public 属性（大小写敏感），引擎不提供任何字段名表，也因此不知道"势力有哪些字段"。
> 机制中立、引擎确实自己知道的字段名仍保留为 `EntityField`：`Exists` / `Alive`。
> 这条纪律的收益：换一个政治模型完全不同的游戏，**不需要碰引擎任何一行**。

`ConditionStatus` 三态（[Conditions.cs](../../verify/ShadowEmpire.Sim/Core/Conditions.cs)）：`Match` / `Mismatch` / **`Unknown`**。`Unknown` 的语义是**结构性破坏信号**（引用的目标不存在 / 情报未探知 / 数据缺失），引擎据此判 `Cancelled` 而非 `Waiting`。旧实现把"读不到"与"读到 0 但不达标"都返回 false，这正是三态要修的问题。

#### 强类型查询面（2026-XX 新增）

`WorldContext` 在抽象成员之外另有**一整段非抽象泛型查询面**（[Conditions.cs](../../verify/ShadowEmpire.Sim/Core/Conditions.cs)）：

```csharp
public virtual object GetEntityObject(string entityId);                 // 默认 null；WorldStateReader 覆写
public T            Get<T>(string entityId) where T : class;
public bool         TryGet<T>(FieldKey<T> field, string entityId, out double value) where T : class;
public bool         ValueAtLeast<T>(FieldKey<T> field, string entityId, double threshold) where T : class;
public bool         ValueAtMost<T>(FieldKey<T> field, string entityId, double threshold) where T : class;
```

**为什么泛型只落在方法上，不落在类上**：把 `WorldContext` 写成 `WorldContext<T>` 会沿 `ICondition` → `IConditionDetail` → `ConditionCombinators` → `ConditionEvaluator` → `PathResolver` → `EventEngine` 全链泛型化，且调用方每条条件都得写死自己的世界类型（条件类从此不能跨世界复用）。而 C# 泛型参数**运行时擦除**，引擎拿到 `T` 也只能当 `object` 用——泛型化**类**给引擎内部零收益。泛型**方法**由调用点提供类型参数，编译期安全一样拿得到，传染成本为零。

**零破坏**：该段全部非抽象，既有 `WorldContext` 子类（含 `WorldStateReader` 与任何外部实现）不需改动即可编译。不覆写 `GetEntityObject` 的既有实现跑 `TryGet` 只得到 `false`，不抛异常。

---

## 3. 引擎对调用方的回调

### 3.1 `OnEventOccurred`

```csharp
public Action<OccurredEvent> OnEventOccurred { get; set; }
```

计划落地成事件时触发。**它是投递链的起点**——`PerceptionDecisionLoop` 构造时把它接到 `MessageBus.Publish`，于是"事件落地"自动产生消息（[PerceptionDecisionLoop.cs](../../verify/ShadowEmpire.Sim/Events/PerceptionDecisionLoop.cs#L78-L79)）。

**唯一约束**：每个 `EventEngine` 只应装配一个 `PerceptionDecisionLoop`（重复装配会重复入队，被重复键检查抛错拦下）。调用方可在此回调用 `+=` 追加自己的观察逻辑。

> **2026-09 抽象清理**：原 §3.2 `OnNotOccurred` / §3.3 `OnPlayerConfirmationRequested` / §3.4 `OnVoteReconfirmRequested` 三节**已整节删除**——三个回调均已从 `EventEngine` 移除。"什么没有发生"与"玩家是否作答"属**游戏交互与叙事反馈**，已随「公共面纯化」整体迁出引擎（2026-09）。
> 连带移除的机制：`ResolvePlayerConfirmation` / `SupersedeAndRetrigger` / `ResumeFromConfirmation` / `CheckAnchor` / `ConditionSet.Validate` 的 `RevalMode`×`PlayerReq` 互斥校验，以及 `RetractionTrigger` / `RetractionTargetId` / `PlayerReq` / `VoteReq` / `RevalMode` 等字段（见 [EventSkeleton.cs](../../verify/ShadowEmpire.Sim/Events/EventSkeleton.cs) 与 [EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs) 头注）。
> 引擎侧仍保留的两条等价能力：`EventEngine.CancelPending` / `ExpirePending`（引擎主动撤销），以及 `ResolutionStatus.Cancelled`。

---

## 4. 最小装配示例

> # ⚠ 先读这一条：引擎有**两条**管线，装错不报错
>
> 本节示范的是**栈一（`WorldState` 系）**。
> 它**能跑、事件会落地、世界史会有记录**——
> **但没有任何东西会调用 `IImpactResolver`。世界不会因为决议而改变。**
>
> 失败是**静默**的，且世界史计数**仍在增长**——只看条数会以为它在工作。
> 详见 [ADR-0015](adr-0015-two-parallel-stacks.md)。
>
> | | 栈一（`WorldState` 系，本节） | 栈二（`SimWorld` 系，§4.1） |
> |---|---|---|
> | **影响阶段 `ImpactPipeline`** | ❌ **没有** | ✅ |
> | LLM 战略层 `SimLoop` | ❌ | ✅ |
> | 延后调度 `ScheduledTick` | ✅ | ❌（需调用方自建待办队列） |
> | 条件系统 / `IFieldBinder` | ✅ | ❌ |
>
> **怎么选**：
> - **要世界因决议而改变**（绝大多数游戏）→ **栈二**，见 §4.1
> - **只要事件/消息台账、状态由调用方自己驱动**（如 demo、工具）→ 栈一够用

以下是最小的可运行装配（不含调用方的具体实现细节）。**注意每个接缝都必须有实现**：

```csharp
using ShadowEmpire.Sim;

// ---- 1. 数据入口（调用方提供路径）----
IGameDataPaths paths = new ExplicitGameDataPaths("data/seed/world.json");

int worldSeed = 20260927;
WorldState world   = SeedLoader.Load(worldSeed, paths);
// 调参不加载：引擎不持有调参对象。DeliveryTable 等由调用方自行 new + Add 后注入。

// ---- 2. 时间：引擎只认 tick；day / 历法由调用方自行派生（ADR-0001）----
// （无历法可注入：IGameCalendar / SimpleGameCalendar 已从引擎删除）

// ---- 3. 世界史（append-only）----
var history = new WorldHistory();

// ---- 4. 接缝实现（调用方提供）----
IImpactResolver      resolver   = /* 调用方的实现（参考实现已迁出引擎，引擎侧不再提供）*/;
IMessageRouting      routing    = /* 调用方：渠道由地理与技术条件决定 */;
IEntityRegistry      entities   = new EntityRegistry();      // 可选

// ---- 5. 组装管道 ----
// ⚠ 这行建出来的 WorldTick 在本装配里**从未被使用**——栈一没有影响阶段，
//   没有调用方需要它。它是全仓孤儿（`new WorldTick(...)` 无人调用），
//   保留仅为向后兼容。新代码**不要照抄这一行**。
var reader = new WorldStateReader(world) { EntityRegistry = entities };
var engine = new EventEngine(world, history, reader);        // 三参
engine.MaxPendingPerFaction = 30;                            // 调用方可按 tick 密度覆盖

// ---- 6. 投递层 ----
DeliveryTable table = /* 调用方自行 new 并 Add 各渠道规则 */;
var bus = new MessageBus(history, table, routing, worldSeed);

// ---- 7. 闭环（每个 engine 只装配一个）----
var loop = new PerceptionDecisionLoop(engine, bus);

// ---- 8. 观察口 ----
// 引擎侧回调目前只剩 OnEventOccurred，且已被 PerceptionDecisionLoop 接到 MessageBus.Publish。
// "什么没有发生" / "玩家是否作答"的反馈归调用方，引擎不再提供回调。

// ---- 9. 登记 listener ----
// 第一个参数是 ITarget（引擎只认 ITarget.Id），不是 string；agent 可为 null（纯观察者）。
// 自治主体实现（AutonomousFactionAgent 等）已整体迁出引擎，由调用方自备 IAgent。
foreach (var hostTarget in /* 调用方主体清单 */)
{
    bus.Register(/* hostTarget : ITarget */, ListenerTier.FactionCore, /* hostAgent : IAgent 或 null */);
}

// ---- 10. 推进 ----
var result = loop.AdvanceTo(tick: 30);
Console.WriteLine(result);   // T30 投递=N 主体=M 新事件=K
```

**装配顺序的三条要点**：

1. `WorldState` / `WorldHistory` / `WorldStateReader` 三者**共享同一实例**（`reader` 与 `engine` 必须看到同一个 world）。
2. `PerceptionDecisionLoop` 在 `MessageBus` 之后、`Register` 之前装配即可（`Publish` 内部按 `ListenersInStableOrder()` 实时取清单，不缓存）。
3. `bus.Register` 的 `agent` 参数可为 `null` —— 表示"只登记可见性、不接投递"（纯观察者）。

---

## 4.1 最小装配示例（栈二 · `SimWorld` 系）

> 这是**要有影响阶段**的游戏的装配形状。
> 参考活体：[`verify/ShadowEmpire.WarCore/Battle.cs`](../../verify/ShadowEmpire.WarCore/Battle.cs)（`116-138` 行）。

> ### ⚠ 照上面这段装完之后，还有**三件事**引擎不替你做
> 这三条都是调用方第一次装栈二时**必然撞上**的，
> 由《神弃之地》原型 0 实测发现（见
> [ADR-0016](adr-0016-simworld-history-tiers.md) §一之二与本节末表）。
>
> | # | 引擎不做什么 | 你要做什么 |
> |---|---|---|
> | 1 | **`view.World` 恒为空** —— `Derive` 只投影 `RelationChangedFact` / `AgentSelfStateChangedFact`，而栈二唯一写入口写的是 `StateChangedFact` | **自己持有世界状态并注入 AI 上下文**。像 `WarCore` 那样绕过 `view` 是可行的，但要**明确知道自己在绕** |
> | 2 | **`IAgent` 没有桥** —— `PerceptionEvent.Message` 是**栈一**的 `Message` 类型；栈二 `EventRouter` 产出的是 `MessageEnvelope`，两者无继承关系，引擎不接 | **自己写 `MessageEnvelope` → agent 上下文**的适配层。且栈一 `Message` **连 `Kind` 字段都没有**，判类型只能走 `Payload` |
> | 3 | **`SimLoop` 不调 `OnPerception` / `TickIntent`** —— 这两个 `IAgent` 方法**没有任何调用方** | 自己在循环外补调，或在自己的流程里替代它们 |
>
> **第 1 条最危险**：它不报错、不抛异常，只是**让你的 AI 读到一片空白**。
> 与 §4 开头的「装错栈不报错」是同一类沉默失败，但方向相反——
> 栈一是**接错了管线**，栈二是**接对了管线但读不到世界**。

```csharp
using ShadowEmpire.Sim;

// ---- 1. 世界（引擎实现，sealed）----
var world = new SimWorld(worldSeed);

// ---- 2. 投递层 ----
// InFlightQueue 同时就是 IRoutePlanner —— 同一个对象传两次
var inFlight = new InFlightQueue(world);
var router   = new EventRouter(world, inFlight, inFlight, worldSeed);

// ---- 3. 动作队列 ----
var submitter = new ActionSubmitter();

// ---- 4. 接缝（全部由调用方提供，引擎不给默认实现）----
IActionTranslator  translator = /* 调用方：ResolvedAction → ImpactEvent */;
IImpactResolver    resolver   = /* 调用方：数值核算与成败判定 */;
ITargetLookup      targets    = /* 调用方：int agentId → ITarget */;
IStrategicCadence  cadence    = /* 调用方：战略 tick 节奏 / 是否挂起朝会 */;
IAiDriver[]        drivers    = /* 调用方：战术 AI，可为空 */;
// 无战略层时 strategic 传 null

// ---- 5. 影响阶段（这一段是栈一没有的）----
var impact = new ImpactPipeline(world, translator, resolver, targets);

// ---- 6. 六阶段循环 ----
var loop = new SimLoop(
    world:           world,
    router:          router,
    registry:        new AgentRegistry(agents, new DefaultSimLoopConfig()),
    submitter:       submitter,
    perceptionCache: new TickScopedViewCache(),
    cadence:         cadence,
    strategic:       null,
    drivers:         drivers.ToDictionary(d => d.Id, d => d),
    impact:          impact);

// ---- 7. 起步：两个 BeginTick 都要手动叫一次 ----
router.BeginTick(0);
submitter.BeginTick(0);
```

**推进一个 tick**（六阶段，战略层空转）：

```csharp
int t = world.CurrentTick;
var delivered = loop.RunRouting(t);
var views     = loop.RunPerception(t, delivered);
loop.RunTacticalDecisionAsync(views, ct).GetAwaiter().GetResult();
loop.RunImpact();          // ← IImpactResolver 在这里被调用
loop.RunDecay();           // 推进 tick，并自动 BeginTick 下一个
```

**两个栈二的坑**：

| 坑 | 后果 | 规避 |
|---|---|---|
| `ResolvedAction` **没有 `ScheduledTick`** | 想要「延后 T+N 送达」只能**调用方自建按 tick 的待办队列** | 队列取出即 `RemoveAt`，保证不重投 |
| `ImpactEvent.TargetId` 必须是**数字字符串** | 传非数字 → `ResolveTarget` 返回 null → 动作标 `succeeded=false` 且**不调 `ApplyImpact`**，但**世界史上仍多一条事实** | 传 agentId 的 `ToString()` |

> ⚠ 第二个坑是**静默失败 + 计数正常**的组合。只看事实条数会以为它在工作。
> **必须同时暴露「调用次数」与「事实条数」两个计数。**

---

## 5. 接缝纪律的可检查形式

| 检查项 | 命令 / 方式 | 期望 |
|---|---|---|
| 引擎不硬编码具体实现 | `rg "new ImpactResolver\(" ShadowEmpire.Sim/Core/WorldTick.cs` | 0 命中 |
| 引擎不认识任何上层命名空间 | `rg "^\s*using\s+[A-Za-z0-9_.]+\." ShadowEmpire.Sim \| rg -v "using System"` | 0 命中（注释除外） |
| 引擎不引用游戏项目 | 检查 `ShadowEmpire.Sim.csproj` 无 `ProjectReference` | 无 |
| 引擎无外部包依赖 | 检查 `*.csproj` 无 `PackageReference` | 无 |
| 引擎不含游戏数据路径 | `rg "data/(seed\|tuning)" ShadowEmpire.Sim` | 0 命中（注释除外） |
| 接缝必填（不注入=编译不过） | 阅读构造签名 | 见 [§1.1 总表](#11-调用方--引擎注入) |
| 缺表不静默降级 | `DeliveryTable.Get` / `SeedLoader.Load` 的异常路径 | 抛错 |

---

## 6. 扩写指引

### 6.1 新增一条接缝（新契约）

1. **先问"引擎是否真的不可能知道"**——若是，才建接口。参考既有接缝的头注模板：**为什么存在 / 职责划分 / 纪律 / 未决**。
2. **接口只放契约，不放实现**；数据形状用独立的 `sealed class`（如 `ImpactEvent` / `ImpactResult` / `PerceptionView`）。
3. **注入点用构造参数 + `throw new ArgumentNullException`**，消息里写清"必须注入"的理由。
4. **不提供默认实现**。
5. 在本文 [§1.1 总表](#11-调用方--引擎注入) 登记，并在 [architecture.md](architecture.md) 的对应模块补一句。

### 6.2 新增一种条件

实现 `ICondition`（需要证据链时同时实现 `IConditionDetail`），放进 `ConditionSet.Conditions`。**不要**往 `PathCondition.Compare` 加算子，也**不要**往 `WorldContext` 加 `TryRead(string)`。

### 6.3 新增一种事件反馈行为

优先用 `OnEventOccurred += ...` 追加**观察逻辑**，**不要**改引擎判定分支。"什么没有发生" / "玩家是否作答"的反馈**已不在引擎**，由调用方域层自行实现。若确实需要一个新的引擎回调，按 [§6.1](#61-新增一条接缝新契约) 的流程建接缝，并明确写"不改变任何判定"。

### 6.4 新增一种自治策略

自治主体（`AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` / `IResolutionFactory`）已整体迁出引擎，**策略扩展是纯调用方侧工作**，不再需要引擎同步任何枚举或分派。

调用方实现 `IAiDriver` 时可自由组合：行为节点（`BehaviorNodes.cs` 的 `RelationDrivenNode` / `ThreatResponseNode` 等）与可选的 `LlmCapableAgent`。引擎只约束 `IAiDriver.DecideAsync(view, ct)` 的契约与缓存键。

### 6.5 覆盖 EventEngine 的可选接缝

2026-XX 抽象清理新增的三个**可选**接缝（见 [§1.3](#13-引擎侧可选接缝非必填--2026-xx-抽象清理新增)）：

- **`IEventFormatter`**：覆盖后修改的是世界史节点的 `description` / `stateChanges` 字段。适合在不改 EventEngine 的前提下，让叙事层产出符合自家语境的描述串。**注意**：键名（如 `closedBy` / `retractionTrigger`）是引擎**机制**约定，跨调用方兼容性依赖这些键名保持稳定。
- **`IEventClassifier`**：覆盖后修改的是世界史的 `eventType` 字段。**会破存档兼容**——既有世界史 JSON 用 `"PendingCancelled"` 等字面量作 key（如分析工具按 `eventType` 分桶），自定义返回值会让旧存档"找不到"。建议**仅**新增分类前缀（如 `"PendingCancelled:BudgetShortage"`）而不是替换基类。
- **`IInitiatorClassifier`**：覆盖后修改的是 `OccurredEvent.Source`。**几乎不会破存档**——大多数分析按 `EventType` 分桶，`Source` 通常只作元信息。

**通用纪律**：默认实现就在引擎内，与旧行为字节级等价。不注入 = 用默认；**不要为了"看起来更工程化"而强行注入**（这违反"零侵入"原则）。

---

## 7. 未决与已知缺口

| 项 | 状态 | 位置 |
|---|---|---|
| `ImpactResolver` 及领域求解文件是否整体迁出引擎 | **已收口（2026-09）**：参考实现与领域求解文件已随「公共面纯化」整体迁出引擎，引擎只留接缝与数据形状 | [§2.2](#iimpactresolver) |
| ADR-0019 D4 的 `Partial` / `Retargeted` 出口 | **已随 `ITargetStateProvider` 整体移出引擎**（玩家交互属游戏逻辑） | 引擎侧不再有该出口 |
| 地理距离项 `(1 + distCoef × 距离)` | **未接线**（缺 seed 里的城市实体；距离表本身已存在） | `MessageDelivery.cs` 头注 |
| `fidelity.<listenerId>` 抽样域 | **未实现**（当前为确定性查表） | [time-and-determinism.md §6](time-and-determinism.md) |
| 无界增殖三闸 D9 / 中断配额 D6 / 涟漪密度 D10 | **未实现** | `MessageBus.cs` 头注「不负责」段 |
| 玩家投票 / 确认（`HasPassedVote` / `HasPlayerConfirmation`） | **已移出引擎**（`VoteRequirement` / `PlayerConfirmation` 类型已删） | 调用方交互层 |
| LLM 决策的**回退**实现（[§3.4](#34-两层决策) 刻意留给调用方） | **已提供**：调用方侧库 [`ShadowEmpire.AiFramework`](../../ShadowEmpire.AiFramework/README.md) 实现 `LlmDecisionDriverBase`（LLamaSharp）+ 可观测降级 | `ShadowEmpire.AiFramework` |
| `docs/engine/03-decision-system.md` 里的 `LlamaSharpDriver` 草图 | **已过时**：草图用的是 `InstructExecutor.Infer`（已废弃）与 `AntiPrompts` 位置错误；以 `ShadowEmpire.AiFramework/Driver/LlamaSharpDecisionDriver.cs` 源码为准 | 引擎草图不修，指向新库 |

> 沿革说明：源码注释中引用的 `ADR-0001`…`ADR-0019` / `control-manifest.md` / `agents/constraints.md` 等编号是**外部档案**，多数不在本仓库内。本文在引用它们时都同时自述了机制；不要假设读者持有那些档案（见 [README](README.md) 的"沿革与命名"）。
# 接缝契约 API 参考

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第四册。
> 阅读顺序：[README](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) → [架构与模块手册](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) → [时间与确定性模型](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md) → **本文** → [测试、构建与二次开发](file:///d:/kudi-project/shadow-empire-sim/docs/engine/build-and-testing.md)。

> **2026-XX 评审**：本册中的 `AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` / `KConfig` 已**整体迁出**到 policy 项目 [`Nirvana.Core/Domain/`](file:///D:/kudi-project/policy/sim/Nirvana.Core/Domain/)。本文保留**接缝契约定义**作为历史参考与跨项目沟通的依据；具体实现/数值已不在 sim 引擎内维护。

---

## 0. 什么是"接缝"

引擎的边界不是"引擎能做什么"，而是**"引擎知道什么"**。凡是引擎结构上不可能知道的（谁死了、数值怎么变、渠道走哪条、什么算伤害、哪条消息该不该送），引擎一律**只定义契约，不提供默认实现**。

这条分工的固定形状：

```
引擎：管道 + 契约 + 数据形状         宿主：判定 + 数据 + 策略
      （什么时候结算）                    （成不成功）
      （结果怎么写进世界史）              （数值怎么变）
      （接口长什么样）                    （实现是什么）
```

**三条不可协商的纪律**：

| # | 纪律 | 后果 |
|---|---|---|
| **S-1** | 接缝**必须注入**，不注入 = **编译不过** | 而不是静默退化到引擎自带的算法 |
| **S-2** | 引擎侧编排代码**不得 `new` 任何具体实现** | 可被 grep 检查：`rg "new ImpactResolver\(" ShadowEmpire.Sim/WorldTick.cs` → 0 命中 |
| **S-3** | 引擎**不提供默认实现**（`ImpactResolver` 是**参考实现**，不是默认值） | 换人 = 换注入对象，不改引擎代码 |

违反 S-1 的合理解释只有一种：**这个信息引擎真的自己知道**（如 `WorldState`、`ResolvedTick`）。除此之外一律走接缝。

---

## 1. 接缝总表

### 1.1 宿主 → 引擎（注入）

| 接口 | 注入点 | 必填 | 宿主负责回答 | 章节 |
|---|---|---|---|---|
| `IGameDataPaths` | `SeedLoader.Load` | 用此重载时必填 | 种子 / 调参 JSON 在哪 | [§2.1](#igamedatapaths) |
| `IImpactResolver` | `WorldTick` 构造 | **是** | 动作成不成功、数值怎么变 | [§2.2](#iimpactresolver) |
| `ITargetStateProvider` | `EventEngine` 构造 | **是** | 目标还有效吗 | [§2.3](#itargetstateprovider) |
| `IMessageRouting` | `MessageBus` 构造 | **是** | 这条消息走哪条渠道 | [§2.4](#imessagerouting) |
| `IPerceptionInterpreter` | `AutonomousFactionAgent` 构造 | 用自治主体时必填 | 这条事件对我意味着什么 | [§2.5](#iperceptioninterpreter) |
| `IResolutionFactory` | `AutonomousFactionAgent` 构造 | 用自治主体时必填 | 意图长成什么决议 | [§2.6](#iresolutionfactory) |
| `IEntityRegistry` | `EventEngine` 构造 / `WorldStateReader.EntityRegistry` | 否（可选） | 实体是否曾登记 / 存活 / 解散 | [§2.8](#ientityregistry) |
| `ICondition` / `IConditionDetail` | 放进 `ConditionSet.Conditions` | 否（按需） | 一条自定义条件语义 | [§2.9](#icondition--iconditiondetail) |

### 1.2 引擎 → 宿主（回调）

| 回调 | 挂在 | 触发时机 | 章节 |
|---|---|---|---|
| `OnEventOccurred` | `EventEngine` | 计划落地成事件 | [§3.1](#31-oneventoccurred) |
| `OnNotOccurred` | `EventEngine` | 决议**没能**成为事件 | [§3.2](#32-onnotoccurred) |
| `OnPlayerConfirmationRequested` | `EventEngine` | 计划挂起、等玩家作答 | [§3.3](#33-onplayerconfirmationrequested) |
| `OnVoteReconfirmRequested` | `EventEngine` | 执行 tick 需要重新投票 | [§3.4](#34-onvotereconfirmrequested) |

回调是**观察口**（`OnEventOccurred` 除外，它是投递链的起点）：**不得改变任何判定**。`OnNotOccurred` 的注释把这点写死了——"不改变任何判定，纯观察口"（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L48-L69)）。

---

## 2. 宿主实现的接缝

### `IGameDataPaths`

[IGameDataPaths.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/IGameDataPaths.cs)

```csharp
public interface IGameDataPaths
{
    string SeedPath { get; }      // 世界种子 JSON
    string TuningPath { get; }    // 调参 JSON
}
```

- **为什么存在**：解耦前引擎常量硬编码了 `"sim/seed/world_v0.6.json"` 这类路径，使引擎**知道游戏仓库长什么样**。现在引擎不持有路径常量、不做文件系统探测——**只负责"拿到一个路径 → 读 → 解析 → 返回对象"**。
- **便利实现**：`ExplicitGameDataPaths(seedPath, tuningPath)`，两个参数都为空即抛 `ArgumentNullException`。
- **配套入口**：`SeedLoader.Load(seed, IGameDataPaths)` → 转发到 `Load(seed, paths.SeedPath)`。缺文件抛 `FileNotFoundException`，**无兜底**（[SeedLoader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/SeedLoader.cs)）。
- **CI 判据**：引擎的 `.cs` / `.csproj` 中不得出现 `using` 任何宿主命名空间、不得 `ProjectReference` 游戏项目、不得硬编码 `data/` 路径或具体势力名。注释中提及迁移来源不违反本判据（仅作沿革留存）。

### `IImpactResolver`

[IImpactResolver.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/IImpactResolver.cs)

```csharp
public interface IImpactResolver
{
    ImpactResult ApplyImpact(NationState nation, ImpactEvent impact);
}
```

- **宿主负责**：数值怎么算、`ImpactResult.Verdict` / `Outcome` / `Prototype` 怎么定、以及**是否就地修改 `nation`**。
- **引擎负责**：什么时候结算、结算结果怎么入世界史、因果链怎么连。`WorldTick.ResolveTick` 会在调用前后做 `nation.Clone()` 快照，把 `hawk` / `dove` / `tendency` / `fengsheng` / `prototype` / `outcome` 六项变化写进史节点（[WorldTick.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldTick.cs#L71-L96)）。
- **`nation` 参数是可变的**：这是刻意的——宿主实现可以直接改字段。引擎随后用快照算 diff。
- **实现侧的返回契约**：`ImpactResult.NationName` 仅用于展示；引擎不使用它做定位。真正的定位靠 `impact.TargetNationId`（显式字段优先），`Description` 里的 `@xxx` 解析只是 **R-01 修复前的兼容回退**（[WorldTick.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldTick.cs#L102-L110)）——新代码一律填 `TargetNationId`。

数据形状：

```csharp
public class ImpactEvent
{
    public ImpactType  Type { get; set; }
    public FactionType TargetFaction { get; set; }        // Hawk | Dove
    public string TargetNationId { get; set; }            // 显式定位，优先
    public float  Intensity { get; set; } = 100f;
    public EventSource Source { get; set; } = EventSource.Player;
    public int    TickNumber { get; set; }                // 由 WorldTick 回填
    public string Description { get; set; }               // 仅供人读日志
}
```

`ImpactResult` 字段（[ImpactTypes.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/ImpactTypes.cs)）：`NationName` / `PrevHawk` / `NewHawk` / `PrevDove` / `NewDove` / `PhysicalLoss` / `VacHawkGain` / `VacDoveGain` / `FengSheng` / `FengShengTriggered` / `DeltaHawk` / `DeltaDove` / `PrevTendency` / `NewTendency` / `Verdict` / `Type` / `Prototype` / `Outcome`。全部为**数据形状**，引擎只读不解释。

`ImpactType` 现有 10 个枚举值（[Enums.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Enums.cs#L29-L46)）：`Assassination` / `Defection` / `Coup` / `SovereigntyTransfer` / `FamilyCoup` / `CentralPurge` / `ExternalPressure` / `FakeNews` / `MilitaryManeuver` / `EconomicDependence`。**新增类型 = 新增枚举值 + 宿主的 resolver 分支**，引擎侧不改代码。

> **参考实现已下沉宿主（✅ 已收口 · ADR-0002）**：`ImpactResolver` 的参考实现与其余领域求解文件（`FactionPowerModel` / `PropagationEngine` / `ReactionMatrix` / `PersonGenerator` 等）**已整体迁出引擎**，落于 policy 宿主域层 `Nirvana.Core.Domain`（`policy/sim/Nirvana.Core/Domain/`；因 policy engine pin 陈旧，迁入源码**暂不接入编译**）。引擎侧**只保留本接缝与 `ImpactEvent` / `ImpactResult` 数据形状**（[ImpactTypes.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/ImpactTypes.cs)）；`WorldTick` 构造不注入仍抛错。
>
> 收口凭据 = `aaa/docs/architecture/adr-0002-engine-public-surface-pure-mechanism.md`（引擎公共面冻结）。此前"三方口径冲突"（`control-manifest §二` "引擎 = 纯机制" vs `architecture.md §四.3` "L3 领域求解层在 sim 内" vs `ADR-0003 D1.1` "判据是有无专有名"）随之收口为「引擎 = 纯机制」；历史决议记录予以保留（见 ADR-0002 §Related）。

### `ITargetStateProvider`

[TargetRetraction.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/TargetRetraction.cs#L63-L70)

```csharp
public interface ITargetStateProvider
{
    RetractionTrigger EvaluateTarget(TargetRef target);   // None = 有效；其余 = 无效成因
}
```

- **宿主负责**：读游戏实体状态，回答"这一个主体现在有效吗"。
- **引擎负责**：把答案归到两条路径上（`RetractionPolicy.IsAutomatic` / `RequiresPlayerChoice`）、在三个检查点执行、把归因写进世界史。
- **三条承重墙**（写在接口注释里，属契约的一部分）：
  1. **无效 → "实际事件"无效**：目标无效时后继对该目标的实际事件不得发生。
  2. **但消息可以传**：本契约**只**作用于实际事件的落地判定，**不得**被 `MessageBus` 用来阻断投递——目标死了，关于他的消息（含假消息）照样传。两者**零耦合**。
  3. **不得用真值校正消息**：玩家散布假消息时世界真值不变（本契约照旧返回 `None`）——假消息只是让接收者**相信**。

`RetractionTrigger` 五档（[TargetRetraction.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/TargetRetraction.cs#L14-L33)）：

| 值 | 语义 | 引擎归到 |
|---|---|---|
| `None` = 0 | 仍然有效 | 照常执行 |
| `TargetDeath` = 1 | 目标死亡 | **自动**撤回 |
| `TargetExpelled` = 2 | 目标被驱逐 | **玩家选择** |
| `TargetFled` = 3 | 目标出走 | **玩家选择** |
| `TargetDisappeared` = 4 | 目标完全消失 | **自动**撤回 |
| `PrerequisiteInvalid` = 5 | 决策前提失效 | **自动**撤回 |

**复合目标的对称性由引擎保证**（[RetractionPolicy.Evaluate](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/TargetRetraction.cs#L140-L175)）：`TargetRef.IsComposite` 为 true 时，引擎**对两方都问一遍** provider，**任一方失效即失效**。所以 provider 只需回答"**这一个主体**现在有效吗"——**不要**在实现里自己判断复合目标，那正是首版漏掉的地方。

**撤回判定作用面**：只有 `TargetRole.Primary` 参与（`IsRetractionScope`）。`Bystander` 的语义本就是"只被投递、不受直接效果"，旁观者死亡**不**使决策失效。

**三个检查点**（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs)）：

| 检查点 | 位置 | 行为 |
|---|---|---|
| 1 · 决策生成时 | `SubmitResolution` | 只处理**自动类**：直接不产出计划态（"人已经死了，你还派人去"） |
| 2 · 检查点推进内 | `RunCheck` → `CancelPending` | 条件结构性破坏 → 撤销 |
| 3 · 执行 tick 中 | `ProcessDue` | **目标门先于条件重算**：自动类 → 撤回；玩家选择类 → 世界暂停等作答 |

玩家选择类刻意留到检查点 3——"临门一脚还要不要继续"的问题在生成计划时问没有意义。

> **本批次范围**：玩家选择只有两条出口——**撤回（Aborted）/ 同意（继续原计划）**。ADR-0019 D4 的 `Partial`（部分调整）/ `Retargeted`（重新定向）**尚未实现**，登记待补（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L564-L577)）。

### `IMessageRouting`

[MessageDelivery.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageDelivery.cs#L260-L263)

```csharp
public interface IMessageRouting
{
    DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
}
```

- **宿主负责**：渠道选择需要"城市间位置关系 / 电报局分布 / 通商口岸"这类**游戏层**数据，而引擎不认识具体地名。
- **返回 `null` = 该渠道对这条 listener 不可达**（本消息不投递）。注意这与机密判定不同：机密判定由 `MessageBus` 按 `tier >= secrecy` 做，本接口只管"走哪条路"。
- `DeliveryChannel` 五档：`Direct` / `Telegraph` / `Newspaper` / `Courier` / `WordOfMouth`（[MessageDelivery.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageDelivery.cs#L23-L39)）。**这是渠道的身份，不是它的参数**——延迟区间与保真度基准全部来自 `DeliveryTable`（tuning JSON），不进代码。

`DeliveryTable` 由宿主从 tuning JSON 构造并注入 `MessageBus`，其行为契约：

| 成员 | 语义 | 缺项行为 |
|---|---|---|
| `Add(DeliveryChannelRule)` | 登记渠道 | 参数越界（延迟负 / 上界小于下界 / 保真度不在 0–1）抛 `ArgumentOutOfRangeException` |
| `Get(channel)` | 取渠道参数 | **缺表 = 抛 `InvalidOperationException`**，不静默兜底 |
| `SecrecyDelayMultiplier(int)` | 机密对延迟的乘子 | 缺键 = 1.0（不减速） |
| `TierFidelityMultiplier(ListenerTier)` | 听众档对保真度的乘子 | 缺键 = 1.0（不衰减） |

投递公式（由 `MessageBus.BuildMessage` 实现，宿主只需提供表）：

```
delay    = round( rng.NextInt(delayMin, delayMax + 1) × (1 + secrecySlowdown[secrecy]) )
tArrive  = tOccur + delay
fidelity = clamp( fidelityBase[channel] × listenerDecay[tier], 0, 1 )
```

**三条约束**：`delay` / `fidelity` 一律查表（禁解析式）；`fidelity` 是"三档置信度"（≥0.7 / 0.4–0.7 / <0.4）的来源；地理只影响 `delay`，不影响可见性。

**入队判定**：`listenerTier >= event.secrecy`，**自涉豁免**——发起者无条件入队（"我做的事我不用等报纸"）。

`ListenerTier` 与事件 `Secrecy` **共用同一 0–4 标尺**（[MessageDelivery.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageDelivery.cs#L41-L65)）：

| 值 | Tier（渗透度） | Secrecy（机密程度） |
|---|---|---|
| 0 | 平民聚合层 | 公开 |
| 1 | 普通成员 | 低 |
| 2 | VIP 人物 | 中 |
| 3 | 势力核心 / 家族主事 / 党派领袖 | 高 |
| 4 | 间谍网 / 守夜司 | 绝密 |

> **这不是"重要性排序"，是"渗透度排序"**——同一把尺子的另一端。

### `IPerceptionInterpreter`

[PerceptionLedger.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionLedger.cs#L38-L42)

```csharp
public interface IPerceptionInterpreter
{
    PerceptionSignal Interpret(OccurredEvent ev, string selfId);   // null = 无可解读内容，账本忽略
}
```

- **宿主负责**：引擎**不认识事件类型字符串，也不知道什么算"伤害"**。宿主把投递事件翻译成引擎中立的 `PerceptionSignal`。
- **账本只认 `PerceptionSignal`，永远不直接读 `OccurredEvent`**——这是"感知入账"与"事件语义"解耦的机械保证。
- **纪律**：实现必须是**纯函数**（同 `ev` + 同 `selfId` → 同 `signal`），否则破坏确定性重放。

```csharp
public sealed class PerceptionSignal
{
    public int EventId { get; set; }         // 来源事件 id（供证据链）
    public int Tick { get; set; }            // 事件发生 tick
    public string InitiatorId { get; set; }  // 谁干的
    public SignalRelation Relation { get; set; }
    public string OtherSubjectId { get; set; }  // HarmedOther 时的受害方 id
    public string SchemeFamily { get; set; }    // 游戏定义的计策族（如 force / intrigue）
    public double Severity { get; set; }        // 0..1
}
```

`SignalRelation` 四档（[AutonomyTuning.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomyTuning.cs#L20-L33)）：

| 值 | 语义 | 账本据此入哪本账 |
|---|---|---|
| `HarmedMe` | 我是受害方 | 记仇 + 受威胁 + 计策模式 |
| `HelpedMe` | 我是受益方 | （当前不入账） |
| `HarmedOther` | 第三方受害，我知情 | 共同威胁（供结盟识别） |
| `NeutralToMe` | 与我无直接利害 | （当前不入账） |

**注意两个自动过滤**（[PerceptionLedger.Apply](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionLedger.cs#L113-L139)）：`InitiatorId` 为空则忽略；`InitiatorId == selfId` 则忽略（自己不入自己的账）。

**引擎补全**：`AutonomousFactionAgent.IngestNewPerceptions` 会在 `signal.EventId == 0` 时回填 `ev.Id`、在 `signal.Tick == 0` 时回填 `ev.TOccur`（[AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L156-L172)）。所以宿主实现**可以**只填语义字段。

### `IResolutionFactory`

[AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L36-L39)

```csharp
public interface IResolutionFactory
{
    Resolution Build(StrategicIntent intent);
}
```

- **引擎决定**「对谁、哪种、多强」（产出 `StrategicIntent`）；**工厂决定**「决议长什么样」。
- **工厂负责**：`EventType` / `Secrecy` / `ScheduledTick` 延迟 / `Targets` / `Conditions`。
- **引擎负责**：随后补 `CauseIds`（合并驱动事件的 id）并调用 `EventEngine.SubmitResolution`。

```csharp
public sealed class StrategicIntent
{
    public StrategyKind Kind { get; set; }      // Retaliate | CounterScheme | FormAlliance
    public string SelfId { get; set; }
    public string TargetId { get; set; }        // 报复/反间对象，或结盟对象
    public string SchemeFamily { get; set; }    // 反间时携带的计策族
    public double Strength { get; set; }        // 驱动强度（仇分 / 次数 / 结盟倾向）
    public double Threshold { get; set; }       // 命中的阈值
    public int Tick { get; set; }               // 意图产生的绝对 tick
}
```

**返回 `null` = 该意图不产出决议**（引擎静默跳过并 `continue`，不计数 `fired`）。这给宿主一个"看到意图但决定不行动"的合法出口（[AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L225-L226)）。

**`StrategyKind` 是首期有限集 = 3**（[AutonomyTuning.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomyTuning.cs#L3-L18)）。新增种类 = **刻意的引擎变更**，须同步账本查询与工厂分派——不是纯宿主扩展点。

**固定优先级**（[AutonomousFactionAgent.TickIntent](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L128-L150)）：`Retaliate` → `CounterScheme` → `FormAlliance`，受 `AutonomyTuning.MaxSubmissionsPerTick`（默认 2）约束。

### 历法：已不属于接缝

`IGameCalendar` / `SimpleGameCalendar`（原含月长、`ToDate`、`ToAbsolute` 等历法方法）已随 **ADR-0001 从引擎整块删除**——**历法已下沉宿主层，引擎不持有历法**，也不再注入历法。引擎的 `CheckAnchor` 只认"绝对 tick % IntervalTicks"，无任何历法 / 月长语义。因此本册不再有历法接缝；`EventEngine` / `WorldStateReader` 的构造签名里也不再有历法参数。

### `IEntityRegistry`

[WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L255-L262)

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
- **用途**：供给 `WorldContext` 的 `entities.X.alive` / `entities.X.exists` 路径条件（[Conditions.cs `EntityField`](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Conditions.cs#L246-L251)）。
- **与 `ITargetStateProvider` 的分工**（易混）：前者供**条件求值**读实体状态；后者供**目标撤回判定**给出成因分类。**不要用一个替代另一个**。
- **语义坑**：`Contains` 是"曾登记过"（死亡后仍 true）；生死判定**必须**用 `IsAlive`。这条在注释里被反复强调（[WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L22-L25)）。
- **便利实现**：`EntityRegistry`（内存版，`Register` 为额外方法）。

### `ICondition` / `IConditionDetail`

[Conditions.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Conditions.cs)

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

**扩写方式**：新增条件 = **新增一个 `ICondition` 实现类**，而不是往枚举 / 解析器里加分支。这条被写成"反设计警告"（[Conditions.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Conditions.cs#L20-L25)）。

**`WorldContext` 是条件与游戏世界之间的唯一通道**（[Conditions.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Conditions.cs#L152-L214)）：

```csharp
public abstract class WorldContext
{
    public abstract int  Tick { get; }

    public abstract bool Exists(string entityId);
    public abstract bool IsAlive(string entityId);
    public abstract bool IsDissolved(string entityId);

    public abstract bool NationExists(string nationId);
    public abstract bool TryGetNationValue(string nationId, string field, out double value);

    public abstract bool HasPassedVote(VoteRequirement req);
    public abstract bool HasPlayerConfirmation(PlayerConfirmation req);
}
```

**纪律**：只暴露**强类型查询方法**，**不暴露路径字符串解析**。需要新查询时**新增方法**，而不是扩展一个字符串解析器（往 `WorldContext` 加 `TryRead(string)` 会把扩展性锁死在"路径字符串 + double"的天花板下）。

`NationField` 提供 14 个势力字段名常量（`factionHawkPower` / `factionDovePower` / `minPopSensitivity` / `publicWarSupport` / `fearLevel` / `stability` / `vacHawkSide` / `vacDoveSide` / `totalForces` / `supplyBurden` / `debt` / `threatPerception` / `playerCredibility` / `decisionTendency`）——**字段名属于数据模型（引擎侧），势力名属于游戏数据（宿主层）**。

`ConditionStatus` 三态（[Conditions.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/Conditions.cs#L69-L122)）：`Match` / `Mismatch` / **`Unknown`**。`Unknown` 的语义是**结构性破坏信号**（引用的目标不存在 / 情报未探知 / 数据缺失），引擎据此判 `Cancelled` 而非 `Waiting`。旧实现把"读不到"与"读到 0 但不达标"都返回 false，这正是三态要修的问题。

---

## 3. 引擎对宿主的回调

### 3.1 `OnEventOccurred`

```csharp
public Action<OccurredEvent> OnEventOccurred { get; set; }
```

计划落地成事件时触发。**它是投递链的起点**——`PerceptionDecisionLoop` 构造时把它接到 `MessageBus.Publish`，于是"事件落地"自动产生消息（[PerceptionDecisionLoop.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionDecisionLoop.cs#L78-L79)）。

**唯一约束**：每个 `EventEngine` 只应装配一个 `PerceptionDecisionLoop`（重复装配会重复入队，被重复键检查抛错拦下）。宿主可在此回调用 `+=` 追加自己的观察逻辑。

### 3.2 `OnNotOccurred`

```csharp
public Action<SubjectRef, string, string> OnNotOccurred { get; set; }
//                (发起人, 事件类型, 原因)
```

某条决议**没能成为事件**（= "这件事没有发生"）时触发。**"什么没有发生"同样需要可见**——用户要看见的正是"称帝那条还没到就作废了"。

**为什么是中立三参数而不是"计划被撤销"**：未发生有**两个入口**：

| 入口 | 位置 | 有无 `PendingOccurrence` |
|---|---|---|
| ① 检查点 1（决策生成时目标已无效） | `SubmitResolution` | **无**（根本不产出计划态） |
| ② 执行 tick 撤销 / 超期 | `CancelPending` / `ExpirePending` | 有 |

若只对入口 ② 发通知，入口 ① 就会静默——而那恰恰是"人已经死了，你还派人去"的情形。故参数取**（发起人, 事件类型, 原因）**，与具体载体解耦。

**不改变任何判定**，纯观察口。

### 3.3 `OnPlayerConfirmationRequested`

```csharp
public Func<PendingOccurrence, bool> OnPlayerConfirmationRequested { get; set; }
```

需要玩家确认时触发（供 UI 弹窗）。**返回语义有两种**：

- **同步返回 `true`** = 玩家同意 → 引擎立即 `ResumeFromConfirmation` 结算；
- **返回 `false` 或未装回调** = "UI 未就绪 / 异步" → **计划保持挂起**，由宿主持 `pendingId` 调用 `EventEngine.ResolvePlayerConfirmation(pendingId, approved, tick)` 显式结算。

**注意**：返回 `false` **不等于撤销**——玩家可能尚未真正作答。引擎刻意不在此处撤销（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L526-L544)）。

**两个来源共用本条回调**：D7.5 分支 C（"要不要执行"）与 ADR-0019 D4（"目标没了/跑了，还继续吗"）——都是"世界暂停等玩家作答"，引擎不新造机制。后者额外填 `RetractionTrigger` / `RetractionTargetId`，宿主可据此区分提示文案。

### 3.4 `OnVoteReconfirmRequested`

```csharp
public Func<PendingOccurrence, bool> OnVoteReconfirmRequested { get; set; }
```

执行 tick 需要重新投票时触发，**返回 `true` = 投票通过**。未装回调时默认 `true`。

- 投票未通过 → `CancelPending`（"执行 tick 二次投票未通过"）。
- 投票通过 → **二次确认产出的不是"重试"，是新决议**：`SupersedeAndRetrigger` 把旧计划标 `Superseded`，新建一个计划（新 id、新 causeIds、**不继承进度**、`RevalMode = None`），然后落地。

**条件集自洽性硬约束**：`RevalMode == Reconfirm` 与 `PlayerReq != null` **不可共存**——`ConditionSet.Validate()` 会抛 `InvalidOperationException`（[EventSkeleton.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventSkeleton.cs#L361-L392)）。理由：`PlayerReq` 在首次检查即参与求值，会让计划走 `Cancelled` 分支，`Reconfirm` 被静默绕过。需要"首次确认 + 执行 tick 再确认"时用 `VoteReq.VoteOnResolve`。

---

## 4. 最小装配示例

以下是最小的可运行装配（不含宿主的具体实现细节）。**注意每个接缝都必须有实现**：

```csharp
using ShadowEmpire.Sim;

// ---- 1. 数据入口（宿主提供路径）----
IGameDataPaths paths = new ExplicitGameDataPaths(
    seedPath:   "data/seed/world.json",
    tuningPath: "data/tuning/core.json");

int worldSeed = 20260927;
WorldState world   = SeedLoader.Load(worldSeed, paths);
TuningParams tuning = JsonLoader.LoadTuning(paths.TuningPath);

// ---- 2. 时间：引擎只认 tick；day / 历法由宿主自行派生（ADR-0001）----
// （无历法可注入：IGameCalendar / SimpleGameCalendar 已从引擎删除）

// ---- 3. 世界史（append-only）----
var history = new WorldHistory();

// ---- 4. 接缝实现（宿主提供）----
IImpactResolver      resolver   = /* 宿主的实现（参考实现已迁至宿主域层 Nirvana.Core.Domain，引擎侧不再提供）*/;
ITargetStateProvider targetState= /* 宿主：谁死了 / 谁走了 */;
IMessageRouting      routing    = /* 宿主：渠道由地理与技术条件决定 */;
IEntityRegistry      entities   = new EntityRegistry();      // 可选

// ---- 5. 组装管道 ----
var tick   = new WorldTick(world, tuning, resolver);
var reader = new WorldStateReader(world) { EntityRegistry = entities };
var engine = new EventEngine(world, history, reader, targetState, entities);
engine.CheckIntervalTicks = 360;                            // 宿主按其 tick 密度换算（如 30 天 × 12 tick）

// ---- 6. 投递层 ----
DeliveryTable table = /* 从 tuning JSON 的 delivery 段构造 */;
var bus = new MessageBus(history, table, routing, worldSeed);

// ---- 7. 闭环（每个 engine 只装配一个）----
var loop = new PerceptionDecisionLoop(engine, bus);

// ---- 8. 观察口（可选）----
engine.OnNotOccurred = (initiator, eventType, reason) =>
    Console.WriteLine($"未发生：{initiator} {eventType} —— {reason}");

engine.OnPlayerConfirmationRequested = pending =>
{
    // 异步 UI：返回 false，稍后调 engine.ResolvePlayerConfirmation(...)
    ShowDialog(pending);
    return false;
};

// ---- 9. 登记 listener + 自治主体 ----
foreach (var faction in /* 宿主势力清单 */)
{
    var agent = new AutonomousFactionAgent(
        id:        faction.Index,
        factionId: faction.Id,
        worldSeed: worldSeed,
        engine:    engine,
        interpreter: /* IPerceptionInterpreter */,
        factory:     /* IResolutionFactory     */,
        tuning:      /* AutonomyTuning         */);

    bus.Register(faction.Id, ListenerTier.FactionCore, agent);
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

## 5. 接缝纪律的可检查形式

| 检查项 | 命令 / 方式 | 期望 |
|---|---|---|
| 引擎不硬编码具体实现 | `rg "new ImpactResolver\(" ShadowEmpire.Sim/WorldTick.cs` | 0 命中 |
| 引擎不认识宿主命名空间 | `rg "using Nirvana\." ShadowEmpire.Sim` | 0 命中（注释除外） |
| 引擎不引用游戏项目 | 检查 `ShadowEmpire.Sim.csproj` 无 `ProjectReference` | 无 |
| 引擎无外部包依赖 | 检查 `*.csproj` 无 `PackageReference` | 无 |
| 引擎不含游戏数据路径 | `rg "data/(seed\|tuning)" ShadowEmpire.Sim` | 0 命中（注释除外） |
| 接缝必填（不注入=编译不过） | 阅读构造签名 | 见 [§1.1 总表](#11-宿主--引擎注入) |
| 缺表不静默降级 | `DeliveryTable.Get` / `SeedLoader.Load` 的异常路径 | 抛错 |

---

## 6. 扩写指引

### 6.1 新增一条接缝（新契约）

1. **先问"引擎是否真的不可能知道"**——若是，才建接口。参考既有接缝的头注模板：**为什么存在 / 职责划分 / 纪律 / 未决**。
2. **接口只放契约，不放实现**；数据形状用独立的 `sealed class`（如 `PerceptionSignal` / `TargetRetraction`）。
3. **注入点用构造参数 + `throw new ArgumentNullException`**，消息里写清"必须注入"的理由。
4. **不提供默认实现**。
5. 在本文 [§1.1 总表](#11-宿主--引擎注入) 登记，并在 [architecture.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) 的对应模块补一句。

### 6.2 新增一种条件

实现 `ICondition`（需要证据链时同时实现 `IConditionDetail`），放进 `ConditionSet.Conditions`。**不要**往 `PathCondition.Compare` 加算子，也**不要**往 `WorldContext` 加 `TryRead(string)`。

### 6.3 新增一种回调解读行为

优先用 `OnEventOccurred += ...` / `OnNotOccurred = ...` 追加，**不要**改引擎判定分支。若确实需要一个新回调，按 [§6.1](#61-新增一条接缝新契约) 的流程建接缝，并明确写"不改变任何判定"。

### 6.4 新增一种自治策略

`StrategyKind` 是**刻意的引擎变更**：需要同步 ① 账本查询（`PerceptionLedger` 新增 `*Candidates`）、② `AutonomousFactionAgent.TickIntent` 的固定优先级、③ `AutonomyTuning` 的一组数值、④ 宿主的 `IResolutionFactory` 分派。**不要**试图用 `IResolutionFactory` 单方面"扩展"出第 4 种策略——引擎侧不会为它产出 `StrategicIntent`。

---

## 7. 未决与已知缺口

| 项 | 状态 | 位置 |
|---|---|---|
| `ImpactResolver` 及领域求解文件是否整体下沉到宿主 | **已收口（ADR-0002）**：参考实现与领域求解文件已迁往宿主域层 `Nirvana.Core.Domain`，引擎只留接缝与数据形状 | [§2.2](#iimpactresolver) |
| ADR-0019 D4 的 `Partial` / `Retargeted` 出口 | **未实现**（当前只有 Aborted / 继续） | [§2.3](#itargetstateprovider) |
| 地理距离项 `(1 + distCoef × 距离)` | **未接线**（缺 seed 里的城市实体；距离表本身已存在） | `MessageDelivery.cs` 头注 |
| `fidelity.<listenerId>` 抽样域 | **未实现**（当前为确定性查表） | [time-and-determinism.md §6](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md) |
| 无界增殖三闸 D9 / 中断配额 D6 / 涟漪密度 D10 | **未实现** | `MessageBus.cs` 头注「不负责」段 |
| `WorldStateReader.HasPassedVote` 的"任一通过即真"兜底 | **简化实现**（`VoteRequirement` 不持有决议 id） | [WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L154-L168) |

> 沿革说明：源码注释中引用的 `ADR-0001`…`ADR-0019` / `control-manifest.md` / `agents/constraints.md` 等编号是**外部档案**，多数不在本仓库内。本文在引用它们时都同时自述了机制；不要假设读者持有那些档案（见 [README](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) 的"沿革与命名"）。
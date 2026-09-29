# 架构与模块手册

本文是 `ShadowEmpire.Sim` 的架构说明与逐模块清单。源文件按职能归档为四大目录：`World/`（世界状态）、`Events/`（事件管道与投递感知）、`Decision/`（决策契约）、`Core/`（基础、装配与接缝），命名空间统一为 `ShadowEmpire.Sim`。

## 1. 分层总览

引擎内部按"离世界真相的远近"分层。**上层可以调用下层，下层不得反向依赖上层**。

```
┌──────────────────────────────────────────────────────────────────────────┐
│ J 装配层        WorldTick · SeedLoader · JsonLoader                      │
├──────────────────────────────────────────────────────────────────────────┤
│ I 调用方接缝      IGameDataPaths · IImpactResolver · IMessageRouting …        │
├──────────────────────────────────────────────────────────────────────────┤
│ F 自治决策      （已整体迁出引擎，sim 仓仅留 IAgent 契约）                  │
├──────────────────────────────────────────────────────────────────────────┤
│ E 投递与感知    MessageBus · MessageDelivery · …Loop                        │
├──────────────────────────────────────────────────────────────────────────┤
│ D 事件管道      EventEngine · EventSkeleton · PendingOccurrence            │
├──────────────────────────────────────────────────────────────────────────┤
│ C 条件系统      ICondition/WorldContext · ConditionEvaluator · 组合器 · 路径 │
├──────────────────────────────────────────────────────────────────────────┤
│ B 世界状态      WorldState · SimWorld · WorldFact · RelationKey                 │
├──────────────────────────────────────────────────────────────────────────┤
│ A 基础          SimRNG · WorldHistory · Enums                              │
└──────────────────────────────────────────────────────────────────────────┘
```

**核心数据流（三段管道 + 双相位 tick）**

```
决议 Resolution ──SubmitResolution──▶ 计划态 PendingOccurrence
                                          │  按 tick AdvanceTo / 检查点 / 到期校验
                                          ▼
                                  已发生事件 OccurredEvent（append-only）
                                          │  OnEventOccurred 回调
                                          ▼
                           MessageBus.Publish ─▶ Message（每听众一条）
                                          │  按 tick DeliverDue（稳定序）
                                          ▼
                        IAgent.OnPerception ─▶ TickIntent
                                          │
                                          ▼
                              新的 Resolution（闭环，走同一管道）
```

## 2. 依赖方向与铁律

| 铁律 | 判据 |
| --- | --- |
| 零反向依赖 | 引擎 `.csproj` 无任何 `ProjectReference`；源码不 `using` 任何上层应用命名空间 |
| 不携带游戏内容 | 无势力名 / 人名 / 地名 / 剧本数值；无默认数据路径常量 |
| 唯一随机源 | 源码不得出现 `new Random(`；随机一律经 `SimRNG` |
| 判定权外置 | `IImpactResolver` / `IMessageRouting` / `IRoutePlanner` / `ITargetLookup` / `IStrategicScheduler` 必须注入 |
| 不做静默兜底 | 缺表 / 重复登记 / 重复入队 / 越界参数一律抛错 |

`WorldTick` 曾经内部 `new ImpactResolver(tuning, kConfig)`——该硬编码已被移除，现在构造参数**必须**注入 `IImpactResolver`；不注入即编译不过（见 [seams.md](seams.md#iimpactresolver)）。

## 3. 模块手册

> 标注说明：**[核心]** 主管道必经；**[规格]** 以常量与纯函数提供的机制规格，供游戏层与测试消费；**[历史]** 沿革批次产物，接入程度以调用点为准。

### A 基础设施与确定性

- `Core/SimRNG.cs` **[核心]** — **SimRNG** — 引擎唯一 PRNG。`sfc32` 算法，状态 4×`uint`，由 `(worldSeed, streamName)` 经 FNV-1a 32 位 + `SplitMix32` 派生。提供 `NextFloat(min,max)`、`NextInt(min,max)`（半开区间）、`WeightedRandom<T>(Dictionary<T,float>)`。**分域流**是确定性基石：同一域名的流必须长期持有，不可每次调用重建。
- `World/WorldHistory.cs` **[核心]** — **CausalNode, WorldHistory** — append-only 世界史。`RecordEvent(...)` 产出因果节点（Id 单调递增，`CauseIds` 构成因果 DAG）；`FormatCausalChain(nodeId)` 可回放因果链。**投递台账**：`RecordMessage` / `RecordMessageDelivered` / `DueMessages(tick)` / `InFlightMessages(tick)` / `GetDeliveredMessageKeys`。`DueMessages` 排序键 = `(tArrive, listenerId 序数, eventId)`。本类**不得出现 Update/Delete/Clear/Remove**。
- `Core/Enums.cs` **[核心]** — **EventSource, PriorityLevel** — 全局枚举，**本文件只有这两个**。`EventSource` = Player / ThirdParty / WorldAutonomy / SimEngineTrigger（"事件从哪里来"的机制维度分类，不含任何剧本内容）。`PriorityLevel` = Minimal `20` / Low `40` / Medium `60` / High `80` / Critical `100` 共 5 档离散优先级，数值固定**仅供排序**（高者先落地），调用方不得加减、不得越界；默认档 = `Medium`。本文件**不含** `CentralLocalStructure` / `EthnicComposition` / `FactionType` / `ImpactType` / `PropagationMode` 等历史枚举——相关消费字段已改为 `int` 或随领域模块迁出引擎。

### B 世界状态与数据模型

- `World/WorldState.cs` **[核心]** — **WorldState（abstract 基类）** — 世界状态契约。引擎对世界状态的认知收敛到**三个机制维度**：
  - `Seed`（只读，确定性根基）
  - `CurrentTick`（可写，WorldTick 推进）
  - `GetEntity(string)`（返回 `object`，引擎不 cast）

  **本类不再持有容器职责**：`Nations` 字典、`SimRNG` 属性、构造参数 `rngDomain` 全部删除。调用方继承实现并自己负责容器；引擎只按上列三个机制维度与它打交道。`WorldStateReader` / 影响求解等需要访问字段的代码不再直接读字段——要么走反射协议（**调用方给的字段名** → 调用方类属性名），要么走 `IImpactResolver` 回调。**测试侧的最小实现**：`ShadowEmpire.Sim.Tests/TestWorldState.cs`。
- ~~`Stance.cs`~~ — **已迁出引擎**。原含 **AxisVector, DominantAxisLabel, StanceBand, EmergentFaction, NpcStance**（立场向量模型，ADR-0012），现随 `NationState` 等势力承载类型整体迁出引擎。引擎内**已无** `AxisVector` / `StanceBand` 等类型。
- 原 B 层内的**领域规格模块**（结构/利益向量、派系与集团姿态、阶层分层、城市开智度、经济乘子与政治强度、半殖民指数、社会基底、精英-大众互动、反精英曲线等）已随本轮「公共面纯化」**整体迁出引擎**（见 §5 与 ADR-0002）。引擎内 B 层只保留 `WorldState.cs`；`NationState` 与所有"势力承载类型"均由调用方层提供。
- **测试侧的测试桩**：`ShadowEmpire.Sim.Tests/TestNationState.cs`——模拟调用方势力状态的最小形态，只保留 4 个中性字段（`alpha` / `beta` / `gamma` / `delta`）。字段名**故意用中性值**：它证明引擎按调用方给的任意名字反射，不要求任何预设词汇。它是测试夹具的一部分，**不进仓、不接缝**。

### C 条件系统

分层纪律（硬约束）：`ICondition` 管语义、`WorldContext` 管强类型查询、`PathCondition`/`PathResolver` 是**唯一**认识路径字符串的地方。

- `Core/Conditions.cs` **[核心]** — **ICondition, ConditionStatus, ConditionVerdict, IConditionDetail, WorldContext, EntityField** — `ICondition` 只有 `Id` / `Describe()` / `bool IsMatch(WorldContext)`。`ConditionStatus` 三态：Match / Mismatch / **Unknown（=结构性破坏信号）**。`IConditionDetail`（可选）提供 `EvaluateDetail` 以给出实际值/期望值。`WorldContext` 是条件与世界的**唯一**通道，只暴露强类型方法（`Tick`/`Exists`/`IsAlive`/`IsDissolved`/`NationExists`/`TryGetNationValue` 等），**不得**加 `TryRead(string)`。`TryGetNationValue` 的 `field` 参数是**调用方自定义的字段名**，引擎不提供势力字段名表（`NationField` 已删）。仅保留机制中立的 `EntityField`：`Exists` / `Alive`。
- `Core/ConditionEvaluator.cs` **[核心]** — **ConditionResult, ConditionTrace, ConditionEvaluator** — 纯函数求值器；纪律：无副作用、**不消耗 PRNG**、短路求值（All 遇 false 停 / Any 遇 true 停）、求值顺序 = 数组序。特殊条件（投票 `VoteReq` / 玩家确认 `PlayerReq`）**先于**普通条件求值。`ConditionResult` 含 `Passed` / `StructurallyBroken` / `FailedConditionId` / `ActualValue` / `ExpectedValue` / 逐条 `Traces`；`ToEvidence()` 转世界史证据。
- `Core/ConditionCombinators.cs` **[核心]** — **CompositeCondition, AllOf, AnyOf, Not** — 布尔组合器（C# 对象，可嵌套、可单测），替代已废弃的字符串表达式解析（`CustomExpression` 字段保留仅为兼容反序列化，**不参与求值**）。
- `Core/PathCondition.cs` **[核心]** — **PathCondition, IClonableCondition, PathResolver** — 存量 JSON 条件适配器。`SubjectPath` 语法如 `nations.<id>.<field>`、`entities.<id>.alive`；算子 `Gte/Lte/Eq/Neq/In/NotIn`。坑：`entities.X.exists` 是"曾登记过"（死亡后仍 true），生死判定必须用 `.alive`。

### D 事件管道（引擎核心）

三段管道：`Resolution`（决议）→ `PendingOccurrence`（计划态，可撤销）→ `OccurredEvent`（已发生，append-only）。

**2026-XX 抽象清理（最深层）**：引擎不再持有任何具体引用类型 ——
- 删除 `TargetRef`（含 Kind/Id/Role/Weight/SecondaryId/Kind/IsComposite）
- 删除 `TargetRole` 枚举（Primary/Secondary/Beneficiary/Bystander）
- 删除 `SubjectRef`（发起人专用）
- 删除 `RefKind` 枚举（Faction/Group/Npc/City/SimEngine/Player）
- 统一为 `ITarget { string Id }` —— Resolution.Initiator / Resolution.Targets / PendingOccurrence.Targets / OccurredEvent.Targets / ListenerRegistration.Listener 全部用此接口
- RefKind / TargetRole / Weight / Bystander / 复合目标 全部迁出引擎（引擎不再区分目标角色）
- **ITarget 接口化的意义**：npc / 集团 / 国家 / 城市 在引擎视角下**就是同一物** —— 都是"可被引用、可被判定、可被投递、可被影响"的实体。游戏层语义（如"哪一方是主要目标"）由调用方在 ITarget 上加属性。
- 复合目标下沉：调用方要表达"A ↔ B 关系"用两个 ITarget，引擎对每个单独判定（任一失效则整体失效，与旧版对称性一致）
- ListenerRegistration 改为持 ITarget，listener 与 target 同一接口契约
- ⚠ **`ITarget` ≠ `IAgent`，两者不可合并**：`ITarget` 是**身份**切面（只有 `string Id`，引擎只读它，可退化成纯壳——地点也是 `ITarget`），`IAgent` 是**行为**切面（引擎主动回调 `OnPerception` / `TickIntent`，`ListenerRegistration.Agent` 允许为 `null` 表示纯观察者）。二者 id 空间不同（`string` vs `int`），中间的桥是接缝 `ITargetLookup`。完整论证见 [03-decision-system.md §2.1.5](03-decision-system.md#215-iagent--itarget--两个切面不是同一个东西不要合并)

- `Events/EventSkeleton.cs` **[核心]** — **ConditionMode, ConditionOp, ResolutionStatus, Condition, ConditionSet, ConditionEvidence, EventSkeleton, GeoRef, Resolution, ResolutionOutcome** — 管道的数据形状总集。
  - `ResolutionStatus`：**只有三态** Waiting / Triggered / Cancelled（终态 = Triggered / Cancelled；超期与撤销同样记为 `Cancelled`，仅 `ClosedBy` 文案区分）。
  - 原 `RefKind` / `TargetRole` / `TargetRef` / `RevalidationMode` / `ConfirmationRoute` / `CheckAnchor` / `CheckProgress` / `VoteRequirement` / `PlayerConfirmation` / `ConditionSet.Validate` 已随玩家交互与目标有效性判定一并移出引擎（见 [EventSkeleton.cs](../Events/EventSkeleton.cs) 头注）。
- `Events/PendingOccurrence.cs` **[核心]** — **PendingOccurrence, OccurredEvent** — 计划态与已发生事件。计划态持 `Tiebreak`（同一 tick 排序随机键，创建时一次取定）、`Status` / `ClosedBy` / `Evidence` / `SupersededBy`；`IsTerminal` = `Triggered` / `Cancelled`。`OccurredEvent` 提供 `AllTargets()`（引擎不再区分目标角色）。
- `Events/EventEngine.cs` **[核心]** — **EventEngine** — 管道引擎。
  - 构造函数 `EventEngine(world, history, reader)` —— 三参，**不接收目标有效性接缝**。
  - `SubmitResolution(r)`：决议入史；`Outcome!=Passed` 不产出计划态；配额闸门 `MaxPendingPerFaction`（**默认 30 = `[GAME-TUNING-DEFAULT]`**，调用方装配时可自行读入调参并覆盖）；**检查点 1**（决策生成时目标已无效且属自动类 → 不产出计划态）。
  - `AdvanceTo(tick)`：先推进检查点，再按**稳定序**处理到期计划。
  - 同一 tick 处理序（**三键稳定序**，`EventEngine.ComparePendingStable`）：`ScheduledTick` 升序 → `Tiebreak` 升序 → `Id` 升序（兜底保证全序）。
  - **目标门先于条件重算**；分支 A 落地 / B 结构性破坏撤销 / B' 条件不满足撤销。
  - 回调：公开回调目前只剩 `OnEventOccurred`（落地时触发，被 `PerceptionDecisionLoop` 接到 `MessageBus.Publish`）。原 `OnNotOccurred` / `OnPlayerConfirmationRequested` / `OnVoteReconfirmRequested` / `ResolvePlayerConfirmation` 已随玩家交互移出引擎。
  - 全部状态变迁写入 `WorldHistory`。
  - **可选接缝**（2026-XX 抽象清理）：
    - `Formatter : IEventFormatter`（默认 `DefaultEventFormatter`）—— 决议/事件/进度的字符串与字典形状
    - `Classifier : IEventClassifier`（默认 `DefaultEventClassifier`）—— 6 个语义 key → 落盘字符串
    - `InitiatorClassifier : IInitiatorClassifier`（默认 `DefaultInitiatorClassifier`）—— `ITarget` → `EventSource` 归并（按 ITarget.Id 字符串）
    - 三者均**非必填**；不注入 = 用默认实现。详见 [seams.md §1.3](seams.md#13-引擎侧可选接缝非必填--2026-xx-抽象清理新增)。
  - 2026-XX 全面 ITarget 化：`Initiator` / `Targets` 全部 `ITarget`，引擎只看 `ITarget.Id` —— 见 §1 D 层总览。
- `World/WorldStateReader.cs` **[核心]** — **WorldStateReader, IEntityRegistry, EntityRegistry** — `WorldContext` 实现 + 实体注册表。构造为 `new WorldStateReader(WorldState world)`——**不含任何历法参数**（原 `IGameCalendar` 参数已随 ADR-0001 删除）。
  - `WorldContext.Tick` 透传 `WorldState.CurrentTick`——"现在"的唯一权威来源。
  - **历法已整体迁出引擎**（ADR-0001）：引擎曾持有的 `IGameCalendar` / `SimpleGameCalendar`（含月长、`ToDate`、`ToAbsolute` 等历法方法）**已从引擎整块删除**；引擎不再持有历法、`day` 或月长。
  - `IEntityRegistry`：`Contains` / `IsAlive` / `IsDissolved` / `MarkDead` / `MarkDissolved`。
- 事件配额闸门：引擎侧只保留 `MaxPendingPerFaction`（`EventEngine` 属性，默认 30，见上）；原独立的密度/主副事件/涟漪配额规格模块（`EventDensityCap` / `MainEventCap` / `SideEventCap` / `RippleFrequencyCap` / `EventFifoOverflow`）已随本轮迁移**整体迁出引擎**（见 §5 与 ADR-0002）。

### E 投递与感知

- `Events/MessageDelivery.cs` **[核心]** — **DeliveryChannel, ListenerTier, Message, DeliveryChannelRule, DeliveryTable, IMessageRouting** — 投递层数据形状（不含调度）。
  - `ListenerTier` 0–4：Populace / OrdinaryMember / Vip / FactionCore / Spymaster（**渗透度排序**，与事件机密度共用同一 0–4 标尺）。
  - `DeliveryChannel`：Direct / Telegraph / Newspaper / Courier / WordOfMouth（数值在 tuning，不在枚举）。
  - `Message`：`EventId` / `ListenerId` / `TArrive` / `Fidelity` / `Channel` / `TOccur`；`IsInFlightAt(tick)` = `tOccur ≤ tick < tArrive`；去重键 `Key = eventId:listenerId`。
  - `DeliveryTable`：渠道规则 + `SecrecyDelayMul`（机密→延迟乘子）+ `TierFidelityMul`（听众档→保真度乘子）；`Get(channel)` 缺表**抛错**。
  - `IMessageRouting.ChannelFor(ev, listenerId, tier)` 返回 `null` = 该渠道对这条 listener 不可达（本消息不投递）。
- `Events/MessageBus.cs` **[核心]** — **ListenerRegistration, MessageBus** — 事件总线。`Publish(ev)` 按 `tier ≥ secrecy` + **自涉豁免**（发起者无条件入队）为每个可见 listener 生成消息并入史；`BuildMessage` 用 `deliver.<listenerId>` 域流做延迟抖动，`delay = round(baseDelay × (1 + secrecySlowdown[secrecy]))`，`fidelity = fidelityBase × tierFidelityMul`（clamp `[0,1]`）。`DeliverDue(tick)` **先记账再交付**（至多一次的可复现性）；listener 已注销时**仍记账**以防死循环。`ListenersInStableOrder()` 按 listenerId 序数排序。
- `Events/PerceptionDecisionLoop.cs` **[核心]** — **PerceptionDecisionResult, PerceptionDecisionLoop** — 感知-决策闭环（ADR-0005 D8 双相位 tick）。构造时把 `EventEngine.OnEventOccurred → MessageBus.Publish`（**唯一传播路径**）。`AdvanceTo(tick)` = `AdvanceTo` + `TickTo`；`TickTo(tick)` 相位 1 = `DeliverDue`（感知），相位 2 = 按稳定序迭代 listener，先 `ITickAwareAgent.OnTick(tick)` 再 `TickIntent(tick)`。**每个 `EventEngine` 只应装配一个本类实例**。

### F 自治决策

- `Decision/IAgent.cs` **[核心]** — **IAgent, ITickAwareAgent, BehaviorCatalog, PerceptionEvent** — 主体契约最小集（2026-XX 重构版）。`IAAgent` 只声明引擎感知主体所需的最小面：`Id / Catalog / RngStream / OnPerception / TickIntent`。曾有的 4 层主体契约（`AgentLayer` 枚举 + `IFactionAgent` / `IGroupAgent` / `INpcAgent` 三个子接口 + `Behavior` 类 + `Alertness` / `RelationshipSet` / `PersonalAgenda` / `PurgeAttempt` / `VipNpc` / `Proposal` / `VipNpcPosition` / `RelationshipType`）已**物理迁出引擎**（2026-XX），因为"宣战 / 投票 / 人际关系"等方法属领域语义而非引擎契约。`BehaviorCatalog` 引擎侧只留空壳（`Count` + `Add()`，无 23×3 上限）；调用方侧的 `BehaviorCatalog` 仍保留 23×3 = 69 上限（ADR-0005 D5 沿用）。`PerceptionEvent` 必须携带 `Message`（eventId / tArrive / fidelity / channel）——纪律：主体感知**只能**来自 `MessageBus` 投递，`Message=null` 仅表示内部触发。`ITickAwareAgent.OnTick(tick)` 为可选扩展（先于 `TickIntent` 调用，让主体在决策前先知道"当前 tick"）。⚠ **`IAgent`（行为切面）与 `Core/ITarget.cs` 的 `ITarget`（身份切面）不是同一个东西，不要合并** —— 见 D 层总览与 [03-decision-system.md §2.1.5](03-decision-system.md#215-iagent--itarget--两个切面不是同一个东西不要合并)。
- ~~`AutonomousFactionAgent.cs` / `AutonomyTuning.cs` / `PerceptionLedger.cs` / `KConfig.cs`~~ — **2026-XX 评审已整体迁出引擎**：
  - `AutonomousFactionAgent`（含 `StrategicIntent` / `IResolutionFactory` / `StrategyKind`）——自治主体的具体实现，不属引擎机制。
  - `AutonomyTuning`（含 `SignalRelation`）——自治策略阈值，属游戏内容。
  - `PerceptionLedger`（含 `PerceptionSignal` / `IPerceptionInterpreter` / `LedgerCandidate`）——感知账本与衰减半衰期，属游戏内容。
  - `KConfig`（封圣系数 k 三档）——属游戏内容（具体场观配置）。
  - **理由**：自治主体行为（`Retaliate / CounterScheme / FormAlliance` 三策略 + 阈值 / 概率 / 冷却）、感知账本衰减半衰期、封圣 k 三档都是**游戏内容**，属政策层而非引擎机制。`IAgent` / `ITickAwareAgent` 契约保留在 sim 引擎侧（最小集），自治主体的具体实现是调用方的事。
  - **回归测试**：`AutonomousDecisionTests.cs`（12 个测试）随代码迁出，不再在本仓库内。

### H 装配层

- `Core/WorldTick.cs` **[核心]** — **WorldTick** — 按 tick 结算器。`ResolveTick(impacts)` / `ResolveTick(impacts, advanceTick)`：`advanceTick=true`（默认）时 `CurrentTick++`，`false` 用于**同一 tick 内多次行动**。对每条冲击：`IImpactResolver.ApplyImpact` → 把 `ImpactResult.Changes` 按**调用方给定的键**写进 `WorldHistory`。**必须注入 resolver**。`History` 属性暴露本推进器的世界史。
  - **2026-09 通用化**：此处原先硬编码 `hawk` / `dove` / `tendency` / `fengsheng` 四个历史键，取值来自 `ImpactResult` 的具名字段；`nation.Clone()` 快照赋值后未被使用，也一并删除。
- `Core/SeedLoader.cs` **[核心]** — **SeedLoader**（静态）— 种子加载唯一入口：`Load(int seed, string seedFilePath)`、`Load(int seed, IGameDataPaths paths)`。缺文件**即抛错，不做兜底**（历史上曾有硬编码兜底与默认路径常量，均已删除）。
- `Core/JsonLoader.cs` **[核心]** — **JsonLoader** — 只提供**通用 JSON 原语**：`Load`（读文件，缺文件抛 `FileNotFoundException`）、`Require` / `GetString` / `GetDouble` / `GetInt` / `GetBool` / `ParseEnum`。引擎**不持有任何游戏 JSON 的结构知识**。`LoadSeed` 保留但调用即抛 `NotImplementedException`（seed 解析已下沉调用方层）。
- ~~`TuningParams.cs`~~ — **2026-09 已整体删除**。原含 **TuningParams**（119 个 public 字段）、**AssassinationTuning**、**AlienationTuning**，字段名编码了具体游戏政治模型（`FengShengK` / `EthnicCoef_*` / `SuccessionVacuumCoef` / `CanguPolicyModifierScale` / `ModWave*` / `Person*` …）。删除依据：**引擎对它的消费数为 0** —— `WorldTick` 曾把它存进 `_tuning` 字段后**再未引用**，而 `JsonLoader.LoadTuning` 真正反序列化的只有 10 个字段。调参属游戏内容，由调用方在自己的 `IImpactResolver` 实现里自行加载。
- ~~`KConfig.cs` **[核心]** — **KBracket, KConfig**~~ — **2026-XX 评审已整体迁出引擎**。封圣系数 k 三档（Low `0.3` / Mid `0.6` / High `1.0`）属游戏内容（具体场观配置），其原消费者 `ImpactResolver` 已迁出，sim 仓因此不再持有。
- `Core/IGameDataPaths.cs` **[核心]** — **IGameDataPaths, ExplicitGameDataPaths** — 数据路径契约：引擎不持有任何路径常量、不做文件系统探测。

### I 调用方接缝数据形状（本轮拆分件）

> 引擎保留面内的接缝契约与此前混在领域文件中的数据形状。本轮的 48 个迁出文件中有两处**从迁出文件中拆分留用**，见 §5。

- `Core/ImpactTypes.cs` **[核心]** — **ImpactEvent, FieldChange, ImpactResult** — 冲击的**数据形状**：`ImpactEvent`（`Type` / `TargetFaction` / `TargetId` / `Intensity` / `Source` / `TickNumber` / `Description`）与 `ImpactResult`（`TargetId` / `Changes` / `Verdict` / `Type` / `Prototype` / `Outcome`）。被接缝 `IImpactResolver.cs`、装配层 `WorldTick` 与 `ImpactPipeline` 引用；**判定实现（参考实现 `ImpactResolver`）已迁出引擎**（见 §5）。
  - **2026-09 通用化**：`ImpactResult` 原有 14 个具名字段（`PrevHawk` / `NewDove` / `VacHawkGain` / `FengSheng` / `PhysicalLoss` / `DeltaHawk` / `PrevTendency` …），已收拢为 `IReadOnlyList<FieldChange>`，**键由调用方定义**；`ImpactPipeline.AppendStateChanges` 同步改为按 `c.Field` 写 `StateChangedFact`。同批清理：`ImpactEvent.Type` 的文档注释里原列着 9 个具体游戏事件名，已删。
- ~~`FactionPosition.cs` **[核心]** — **FactionPosition, FactionPositionWeights**~~ — **2026-XX 评审已整体迁出引擎**。原在引擎侧担任 §15.3 职位权重（`Leader` / `MilitaryLeader` / `AssociationMember` / `Staff` / `Liaison` / `Vacated`）与 `FactionPositionWeights.PositionWeight`；本轮与 `FactionRoster` / `NpcCard` / `NpcRosterConfig` / `NpcRosterGenerator` / `FactionVacancy` / `ISuccessionHost` / `SuccessionConfig` / `SuccessionFacts` / `SuccessionSystem` 等 11 个文件 + `PosWeight_*` 5 字段 + `PublicOpinionCoef` 字段一起迁出引擎，理由：游戏内容（NPC 名册 / 继位链 / 职位权重）属政策层而非引擎机制。

## 4. 模块间调用关系（要点）

- `EventEngine` 依赖 `WorldHistory` + `WorldStateReader`(含 `IEntityRegistry`) + `ConditionEvaluator`（构造为 `EventEngine(world, history, reader)` 三参）。
- `MessageBus` 依赖 `WorldHistory` + `DeliveryTable`（**由调用方构造并注入**） + `IMessageRouting` + `worldSeed`。
- `PerceptionDecisionLoop` 是 `EventEngine` 与 `MessageBus` 的**唯一粘合处**（装配 `OnEventOccurred → Publish`）。
- ~~`AutonomousFactionAgent` 依赖 `EventEngine`（提交决议）+ `IPerceptionInterpreter` + `IResolutionFactory` + `AutonomyTuning`；**不依赖** `WorldState`/`WorldStateReader`。~~ — **2026-XX 评审已迁出引擎**（见上）。
- `WorldTick` 依赖 `WorldState` + `IImpactResolver`（构造为 `WorldTick(world, resolver)` 二参）；**不依赖** `EventEngine`（按 tick 结算与事件管道是两条并行推进轴，由调用方协调）。

## 5. 沿革与陈旧标注

- **命名**：程序集与命名空间 `ShadowEmpire.Sim` 为**历史名**，与本引擎当前内容无对应关系（改名会破坏引用），短期内不变。见 [README.md](README.md#沿革与命名重要)。
- **`CustomExpression`**：`ConditionSet` 字段保留但不参与求值（组合器取代）。
- **`Condition` 类**：`PathCondition` 的别名，仅为旧 JSON / 测试写法零改动而保留；新代码应直接用 `PathCondition` 或实现 `ICondition`。
- **[历史] 规格模块群（已迁出）**：`Ripple*` / `Resonance*` / `Preview*` / `LongWallStageNodes` / `HistoryForeshadowLink` / `EventFifoOverflow` 等属 `v0.54`–`v0.60` 批次产物，以常量与纯函数形式沉淀机制规格，主要供调用方与测试消费。它们**已随本轮「公共面纯化」整体迁出引擎**（见下条）。
- **`ImpactResolver`（已收口）**：引擎内曾有的**参考实现**已随本轮迁移迁出，"其是否整体下沉调用方层"的登记待裁项**已由 ADR-0002（引擎公共面冻结）收口**；引擎侧只保留接缝 `IImpactResolver` 与 `ImpactEvent`/`ImpactResult` 数据形状（见 [seams.md](seams.md#iimpactresolver)）。
- **2026-09-27 · 公共面纯化（领域层迁移）**：本次变更把引擎内的**领域求解层与游戏内容**（48 个产品文件 + 13 个领域测试）整体迁出引擎——迁出后这些源码由引擎之外的仓库持有，本仓库不再保留其副本（类型名与公式在迁移前后保持不变）。
  - **引擎 `.cs` 由 86 → 44**（42 个原文件 + 2 个新拆分件）；迁出清单与三色分类（红 7 / 黄 31 / 绿 10）见 ADR-0002（外部档案，不在本仓库）。
  - **两处拆分留引擎**：`ImpactTypes.cs`（`ImpactEvent` / `ImpactResult`）——见 §3 I。
  - **2026-XX 评审新迁出**：`FactionPosition.cs` + `FactionRoster.cs` + `FactionVacancy.cs` + `NpcCard.cs` + `NpcRoster.cs` + `NpcRosterConfig.cs` + `NpcRosterGenerator.cs` + `ISuccessionHost.cs` + `SuccessionConfig.cs` + `SuccessionFacts.cs` + `SuccessionSystem.cs` 共 11 个文件 + `PosWeight_*` 5 字段 + `PublicOpinionCoef` 字段，整体迁出引擎；理由：游戏内容（NPC 名册 / 继位链 / 职位权重）属政策层而非引擎机制。
  - **成为孤儿（已清理）**：`KConfig.cs` 曾因迁出而成为孤儿（引擎内无消费者），现已随封圣系数一并删除；`TuningParams` 的 `Assassination` / `Alienation` / `ModWave*` / `Person*` / `EmergencyMeeting*` / `GroupStance*` / `CovertAgent*` 等**孤儿字段**曾"保留不删、清理另立项"——该立项已执行：`TuningParams.cs` 整文件于 2026-09 删除（引擎消费数为 0），相关孤儿字段随之清零。
  - **凭据**：ADR-0002（引擎公共面冻结；外部档案，不在本仓库）。
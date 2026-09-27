# 架构与模块手册

本文是 `ShadowEmpire.Sim` 的架构说明与逐模块清单。所有文件均位于 `ShadowEmpire.Sim/`，命名空间统一为 `ShadowEmpire.Sim`。

## 1. 分层总览

引擎内部按"离世界真相的远近"分层。**上层可以调用下层，下层不得反向依赖上层**。

```
┌──────────────────────────────────────────────────────────────────────────┐
│ J 装配层        WorldTick · SeedLoader · JsonLoader · TuningParams · KConfig│
├──────────────────────────────────────────────────────────────────────────┤
│ I 宿主接缝      IGameDataPaths · IImpactResolver · ITargetStateProvider …   │
├──────────────────────────────────────────────────────────────────────────┤
│ F 自治决策      AutonomousFactionAgent · AutonomyTuning · IAgent(四层)      │
├──────────────────────────────────────────────────────────────────────────┤
│ E 投递与感知    MessageBus · MessageDelivery · PerceptionLedger · …Loop     │
├──────────────────────────────────────────────────────────────────────────┤
│ D 事件管道      EventEngine · EventSkeleton · PendingOccurrence · 配额闸门  │
├──────────────────────────────────────────────────────────────────────────┤
│ C 条件系统      ICondition/WorldContext · ConditionEvaluator · 组合器 · 路径 │
├──────────────────────────────────────────────────────────────────────────┤
│ G 领域求解/规格 PropagationEngine · FactionPowerModel · Resonance* · …      │
│ H 剧本/沙盒     ScriptLibrary · D11SandboxScenarios · CaseStudyArchive      │
├──────────────────────────────────────────────────────────────────────────┤
│ B 世界状态      WorldState/NationState · Stance · 阶层/向量/指数             │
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
                        IAgent.OnPerception ─▶ PerceptionLedger ─▶ TickIntent
                                          │
                                          ▼
                              新的 Resolution（闭环，走同一管道）
```

## 2. 依赖方向与铁律

| 铁律 | 判据 |
| --- | --- |
| 零反向依赖 | 引擎 `.csproj` 无任何 `ProjectReference`；源码无 `using NeoHarbor.*`（历史上亦无 `Nirvana.*`） |
| 不携带游戏内容 | 无势力名 / 人名 / 地名 / 剧本数值；无默认数据路径常量 |
| 唯一随机源 | 源码不得出现 `new Random(`；随机一律经 `SimRNG` |
| 判定权外置 | `IImpactResolver` / `ITargetStateProvider` / `IMessageRouting` / `IPerceptionInterpreter` / `IResolutionFactory` 必须注入 |
| 不做静默兜底 | 缺表 / 重复登记 / 重复入队 / 越界参数一律抛错 |

`WorldTick` 曾经内部 `new ImpactResolver(tuning, kConfig)`——该硬编码已被移除，现在构造参数**必须**注入 `IImpactResolver`；不注入即编译不过（见 [seams.md](seams.md#iimpactresolver)）。

## 3. 模块手册

> 标注说明：**[核心]** 主管道必经；**[规格]** 以常量与纯函数提供的机制规格，供游戏层与测试消费；**[历史]** 沿革批次产物，接入程度以调用点为准。

### A 基础设施与确定性

- `SimRNG.cs` **[核心]** — **SimRNG** — 引擎唯一 PRNG。`sfc32` 算法，状态 4×`uint`，由 `(worldSeed, streamName)` 经 FNV-1a 32 位 + `SplitMix32` 派生。提供 `NextFloat(min,max)`、`NextInt(min,max)`（半开区间）、`WeightedRandom<T>(Dictionary<T,float>)`。**分域流**是确定性基石：同一域名的流必须长期持有，不可每次调用重建。
- `WorldHistory.cs` **[核心]** — **CausalNode, WorldHistory** — append-only 世界史。`RecordEvent(...)` 产出因果节点（Id 单调递增，`CauseIds` 构成因果 DAG）；`FormatCausalChain(nodeId)` 可回放因果链。**投递台账**：`RecordMessage` / `RecordMessageDelivered` / `DueMessages(tick)` / `InFlightMessages(tick)` / `GetDeliveredMessageKeys`。`DueMessages` 排序键 = `(tArrive, listenerId 序数, eventId)`。本类**不得出现 Update/Delete/Clear/Remove**。
- `Enums.cs` **[核心]** — **CentralLocalStructure, EthnicComposition, FactionType, ImpactType, EventSource, PropagationMode** — 全局枚举。`ImpactType` 10 类（含 `EconomicDependence`）。`EventSource` = Player / ThirdParty / WorldAutonomy / SimEngineTrigger。

### B 世界状态与数据模型

- `NationState.cs` **[核心]** — **NationState, WorldState** — 势力状态与世界状态。`WorldState` 持有 `CurrentTick`、`Nations`（字典）、`RNG`、只读 `Seed`；`NationState` 含主战/主和力量、稳定度、恐惧、债务、外交关系、以及 `Npcs`（`NpcStance` 列表，**唯一主存**）。`MedianStance` / `DominantLabelKind` 由 `Npcs` **按需派生**（属性，不落盘）。`Clone()` 深拷贝引用类型字段。
- `Stance.cs` **[核心]** — **AxisVector, DominantAxisLabel, StanceBand, EmergentFaction, NpcStance** — 立场向量模型（ADR-0012）。`AxisVector` 为 `IEquatable` 值类型；`DominantAxisLabel.Kind` = Balanced / ExternalDominated / LandDominated / CentralDominated / IndustrialDominated / OrganizationDominated；`StanceBand.Band` = Ally / Rival / Foe / Nemesis。**已删除**旧的 `PoliticalSystem` 主存字段（主分类迁至 `AxisVector`）。
- `StructureVector.cs` **[规格]** — **Vector, Axis** — 结构向量规格。
- `InterestVector.cs` **[规格]** — **Vector, Dimension** — 利益向量规格。
- `FactionStance.cs` **[规格]** — **Vector, Faction, NarrativeMapping** — 派系姿态 4 维（务实/教令/武人/中间，各 ∈[0,1]），含"叙事映射"。
- `GroupStance.cs` **[规格]** — **StanceValue, VisibilityLayer, StanceType** — 集团姿态，取值 clamp 于 `[-100, 100]`（见 `TuningParams.GroupStanceClampMin/Max`）。
- `ClassStratum.cs` **[规格]** — **StratumType** — 阶层分层规格（对应 `NationState` 的 农/工/商/士 体量）。
- `CityEnlightenment.cs` **[规格]** — 城市开智度纯函数 `Update(current, delta)`，值域锁 `[0,1]`。
- `EconomyMultiplier.cs` / `PoliticalIntensity.cs` **[规格]** — 经济乘子与政治强度规格（`PoliticalIntensity.EventType`）。
- `SemiColonialIndex.cs` **[规格]** — 半殖民指数：`0.3×关税不自主 + 0.3×租界面积 + 0.2×洋行密度 + 0.2×外资渗透率`；上限 `0.8`、触发阈值 `0.5`、需持续 `3` tick（`MinSustainedTicks=3`）。
- `SocialBase.cs` / `EliteMassInteraction.cs` / `CounterEliteCurve.cs` **[规格]** — 社会基底、精英-大众互动、反精英曲线规格。

### C 条件系统

分层纪律（硬约束）：`ICondition` 管语义、`WorldContext` 管强类型查询、`PathCondition`/`PathResolver` 是**唯一**认识路径字符串的地方。

- `Conditions.cs` **[核心]** — **ICondition, ConditionStatus, ConditionVerdict, IConditionDetail, WorldContext, NationField, EntityField** — `ICondition` 只有 `Id` / `Describe()` / `bool IsMatch(WorldContext)`。`ConditionStatus` 三态：Match / Mismatch / **Unknown（=结构性破坏信号）**。`IConditionDetail`（可选）提供 `EvaluateDetail` 以给出实际值/期望值。`WorldContext` 是条件与世界的**唯一**通道，只暴露强类型方法（`Tick`/`Exists`/`IsAlive`/`IsDissolved`/`NationExists`/`TryGetNationValue`/`HasPassedVote`/`HasPlayerConfirmation` 等），**不得**加 `TryRead(string)`。`NationField` 集中 14 个势力字段名常量。
- `ConditionEvaluator.cs` **[核心]** — **ConditionResult, ConditionTrace, ConditionEvaluator** — 纯函数求值器；纪律：无副作用、**不消耗 PRNG**、短路求值（All 遇 false 停 / Any 遇 true 停）、求值顺序 = 数组序。特殊条件（投票 `VoteReq` / 玩家确认 `PlayerReq`）**先于**普通条件求值。`ConditionResult` 含 `Passed` / `StructurallyBroken` / `FailedConditionId` / `ActualValue` / `ExpectedValue` / 逐条 `Traces`；`ToEvidence()` 转世界史证据。
- `ConditionCombinators.cs` **[核心]** — **CompositeCondition, AllOf, AnyOf, Not** — 布尔组合器（C# 对象，可嵌套、可单测），替代已废弃的字符串表达式解析（`CustomExpression` 字段保留仅为兼容反序列化，**不参与求值**）。
- `PathCondition.cs` **[核心]** — **PathCondition, IClonableCondition, PathResolver** — 存量 JSON 条件适配器。`SubjectPath` 语法如 `nations.<id>.<field>`、`entities.<id>.alive`；算子 `Gte/Lte/Eq/Neq/In/NotIn`。坑：`entities.X.exists` 是"曾登记过"（死亡后仍 true），生死判定必须用 `.alive`。

### D 事件管道（引擎核心）

三段管道：`Resolution`（决议）→ `PendingOccurrence`（计划态，可撤销）→ `OccurredEvent`（已发生，append-only）。

- `EventSkeleton.cs` **[核心]** — **RefKind, TargetRole, ConditionMode, ConditionOp, RevalidationMode, ConfirmationRoute, ResolutionStatus, CheckOutcome, SubjectRef, TargetRef, Condition, ConditionSet, VoteRequirement, PlayerConfirmation, CheckAnchor, CheckProgress, CheckRecord, EventSkeleton, GeoRef, Resolution, …** — 管道的数据形状总集。
  - `TargetRef` 支持**复合目标**（`SecondaryId`/`SecondaryKind`，二元关系，`IsComposite`）；`TargetRole` = Primary / Secondary / Beneficiary / **Bystander**（只投递、不受直接效果）。
  - `ResolutionStatus`：Waiting / Triggered / Cancelled / Expired / Superseded（`InterruptedLegacy` 仅存供追溯，**引擎不产出**）。
  - `ConditionSet.Validate()` 拒绝 `RevalMode==Reconfirm` 与 `PlayerReq!=null` 共存（否则 Reconfirm 被静默绕过）。
  - `CheckAnchor` 记录**间隔内偏移**（`AnchorOffset = 绝对 tick % IntervalTicks`，-1 = 未锚定；无历法语义）、`IntervalTicks` 默认 30。
  - `RevalidationMode`：None（到期直接执行）/ Recheck（重查条件）/ Reconfirm（挂起重征意见，仅用于政治不可逆动作）。
- `PendingOccurrence.cs` **[核心]** — **PendingOccurrence, OccurredEvent** — 计划态与已发生事件。计划态持 `Tiebreak`（同一 tick 排序随机键，创建时一次取定）、`AwaitingPlayerConfirmation`、`RetractionTrigger`、`IsTerminal`（Triggered/Cancelled/Expired/Superseded）。`OccurredEvent` 提供 `PrimaryTargets()` / `Bystanders()` / `EffectTargets()`。
- `EventEngine.cs` **[核心]** — **EventEngine** — 管道引擎。
  - `SubmitResolution(r)`：决议入史；`Outcome!=Passed` 不产出计划态；配额闸门 `MaxPendingPerFaction`（默认 30）；**检查点 1**（决策生成时目标已无效且属自动类 → 不产出计划态）。
  - `AdvanceTo(tick)`：先 `AdvanceChecks`（检查点推进），再按**稳定序**处理到期计划。复检间隔由宿主注入的 `CheckIntervalTicks`（默认 30）决定。
  - 同一 tick 处理序（四级键）：`ScheduledTick` 升序 → `Priority` 降序 → 不可打断者在前 → `Tiebreak` 升序 → `Id` 升序。
  - `ProcessDue`：**目标门先于条件重算**；分支 A 落地 / B 结构性破坏撤销 / B' 条件不满足撤销 / C 二次确认（挂起）。
  - 回调：`OnEventOccurred`（落地）、`OnNotOccurred`（**未发生**，中立三参数）、`OnPlayerConfirmationRequested`、`OnVoteReconfirmRequested`。
  - `ResolvePlayerConfirmation(pendingId, approved, tick)` 是外部结算入口；二次确认撤回**不产生政治成本**。
  - 全部状态变迁写入 `WorldHistory`（**含"未发生"留痕**）。
- `WorldStateReader.cs` **[核心]** — **WorldStateReader, IEntityRegistry, EntityRegistry** — `WorldContext` 实现 + 实体注册表。构造为 `new WorldStateReader(WorldState world)`——**不含任何历法参数**（原 `IGameCalendar` 参数已随 ADR-0001 删除）。
  - `WorldContext.Tick` 透传 `WorldState.CurrentTick`——"现在"的唯一权威来源。
  - **历法已整体下沉宿主层**（ADR-0001）：引擎曾持有的 `IGameCalendar` / `SimpleGameCalendar`（含月长、`ToDate`、`ToAbsolute` 等历法方法）**已从引擎整块删除**；引擎不再持有历法、`day` 或月长。
  - `IEntityRegistry`：`Contains` / `IsAlive` / `IsDissolved` / `MarkDead` / `MarkDissolved`。
- `TargetRetraction.cs` **[核心]** — **RetractionTrigger, ITargetStateProvider, RetractionPolicy, TargetRetraction** — 目标撤回（ADR-0019）。5 类触发：None / TargetDeath / TargetExpelled / TargetFled / TargetDisappeared / PrerequisiteInvalid。自动类（Death/Disappeared/PrerequisiteInvalid）直接撤回；玩家选择类（Expelled/Fled）挂起等玩家。撤回作用面**只含 `TargetRole.Primary`**；复合目标**任一方失效即失效**（对称性由 `RetractionPolicy.Evaluate` 保证，provider 只需回答"单个主体是否有效"）。
- 事件配额闸门 **[规格]** — `MaxPendingPerFaction`（EventEngine 属性，默认 30）；`EventDensityCap`（总事件上限 5/tick）、`MainEventCap`（主事件上限 3/tick）、`SideEventCap`（副事件上限 3/tick）、`RippleFrequencyCap`（涟漪 ≤1/tick）、`EventFifoOverflow`（`OverflowPath` 溢出路径）。

### E 投递与感知

- `MessageDelivery.cs` **[核心]** — **DeliveryChannel, ListenerTier, Message, DeliveryChannelRule, DeliveryTable, IMessageRouting** — 投递层数据形状（不含调度）。
  - `ListenerTier` 0–4：Populace / OrdinaryMember / Vip / FactionCore / Spymaster（**渗透度排序**，与事件机密度共用同一 0–4 标尺）。
  - `DeliveryChannel`：Direct / Telegraph / Newspaper / Courier / WordOfMouth（数值在 tuning，不在枚举）。
  - `Message`：`EventId` / `ListenerId` / `TArrive` / `Fidelity` / `Channel` / `TOccur`；`IsInFlightAt(tick)` = `tOccur ≤ tick < tArrive`；去重键 `Key = eventId:listenerId`。
  - `DeliveryTable`：渠道规则 + `SecrecyDelayMul`（机密→延迟乘子）+ `TierFidelityMul`（听众档→保真度乘子）；`Get(channel)` 缺表**抛错**。
  - `IMessageRouting.ChannelFor(ev, listenerId, tier)` 返回 `null` = 该渠道对这条 listener 不可达（本消息不投递）。
- `MessageBus.cs` **[核心]** — **ListenerRegistration, MessageBus** — 事件总线。`Publish(ev)` 按 `tier ≥ secrecy` + **自涉豁免**（发起者无条件入队）为每个可见 listener 生成消息并入史；`BuildMessage` 用 `deliver.<listenerId>` 域流做延迟抖动，`delay = round(baseDelay × (1 + secrecySlowdown[secrecy]))`，`fidelity = fidelityBase × tierFidelityMul`（clamp `[0,1]`）。`DeliverDue(tick)` **先记账再交付**（至多一次的可复现性）；listener 已注销时**仍记账**以防死循环。`ListenersInStableOrder()` 按 listenerId 序数排序。
- `PerceptionLedger.cs` **[核心]** — **PerceptionSignal, IPerceptionInterpreter, LedgerCandidate, PerceptionLedger** — 自治体私有记忆。
  - 三类账：`_grudges`（仇分）、`_patterns`（同族计策重复）、`_threatToMe` / `_threatToOther`（威胁）。
  - `Apply(signal, tuning, nowTick)` 纯函数式累积；衰减用半衰期 `Math.Pow(0.5, Δticks/halflifeTicks)`；同方多次伤害按 `GrudgeDiminishingPerHit^count` **边际递减**。
  - 候选查询：`GrudgeCandidates` / `PatternCandidates`（窗口内去旧）/ `AllianceCandidates`（倾向 = `Σ min(我受威胁, 对方受威胁) × AllianceAffinityFactor`）。
  - `IPerceptionInterpreter.Interpret(OccurredEvent, selfId)` 由宿主实现——引擎不认识事件类型字符串，也不知道什么算"伤害"。
- `PerceptionDecisionLoop.cs` **[核心]** — **PerceptionDecisionResult, PerceptionDecisionLoop** — 感知-决策闭环（ADR-0005 D8 双相位 tick）。构造时把 `EventEngine.OnEventOccurred → MessageBus.Publish`（**唯一传播路径**）。`AdvanceTo(tick)` = `AdvanceTo` + `TickTo`；`TickTo(tick)` 相位 1 = `DeliverDue`（感知），相位 2 = 按稳定序迭代 listener，先 `ITickAwareAgent.OnTick(tick)` 再 `TickIntent(tick)`。**每个 `EventEngine` 只应装配一个本类实例**。

### F 自治决策

- `IAgent.cs` **[核心]** — **AgentLayer, Behavior, IAgent, ITickAwareAgent, IFactionAgent, IGroupAgent, INpcAgent, BehaviorCatalog, PerceptionEvent, Proposal, VipNpc, RelationshipSet, Relationship, PersonalAgenda, PurgeAttempt** — 四层主体契约（SimEngine / Faction / Group / Npc）。`BehaviorCatalog` 上限 = 69（三层各 23）。`PerceptionEvent` 必须携带 `Message`（eventId / tArrive / fidelity / channel）——纪律：主体感知**只能**来自 `MessageBus` 投递，`Message=null` 仅表示内部触发。`ITickAwareAgent.OnTick(tick)` 为可选扩展（先于 `TickIntent` 调用，让主体在决策前先知道"当前 tick"）。
- `AutonomousFactionAgent.cs` **[核心]** — **StrategicIntent, IResolutionFactory, AutonomousFactionAgent** — 引擎侧通用自治势力主体。`OnPerception` 收投递入队 → `TickIntent` 内 `IngestNewPerceptions`（经 `IPerceptionInterpreter` 解读入账）→ **固定优先级**评估 `Retaliate > CounterScheme > FormAlliance` → 阈值 + 概率 + 冷却 + 在途去重 + `MaxSubmissionsPerTick` 闸门 → `IResolutionFactory.Build(intent)` → `EventEngine.SubmitResolution`。
  - `FireProbability`：`p = min + (max−min) × clamp((strength−threshold)/saturateAt, 0, 1)`。
  - 候选稳定序：强度降序 → subject 序 → 计策族序。
  - **公理保证**：构造参数不含 `WorldState` / `WorldStateReader`——主体物理上无法偷看世界；随机只走 `agent.<factionId>` 域流。`DecisionLog` 为人类可读流水（不参与判定）。
- `AutonomyTuning.cs` **[核心]** — **StrategyKind, SignalRelation, AutonomyTuning** — 自治数值（全部可由宿主 tuning JSON 反序列化，**阈值/系数/窗口/冷却不得硬编码进判定代码**）。默认值（**全部为 tick 计数**，宿主按自身 tick 密度换算）：`GrudgeDiminishingPerHit=0.7`、`GrudgeHalflifeTicks=180`、`RetaliateThreshold=1.0`、`RetaliateMinProb=0.35`、`RetaliateMaxProb=0.95`、`RetaliateSaturateAt=2.0`、`RetaliateCooldownTicks=30`、`PatternWindowTicks=120`、`CounterSchemeRepeatsRequired=3`、`CounterSchemeMinProb=0.4`、`CounterSchemeMaxProb=0.9`、`CounterSchemeSaturateAt=3.0`、`CounterSchemeCooldownTicks=30`、`ThreatHalflifeTicks=180`、`AllianceAffinityFactor=1.0`、`AllianceThreshold=1.0`、`AllianceMinProb=0.3`、`AllianceMaxProb=0.85`、`AllianceSaturateAt=2.0`、`AllianceCooldownTicks=60`、`MaxSubmissionsPerTick=2`。
- `KConfig.cs`（同属装配层，详见 §I）— 封圣系数 k 三档。

### G 领域求解与规格

#### G1 传播与涟漪

- `PropagationEngine.cs` **[规格]** — **PropagationEngine, PropagationType, PropagationChannel**（静态类）— 传播率 = `类型 × 途径 × 距离衰减`；距离衰减 = `0.5^(d/100)`（d 单位 km）。
  - 类型权重：民 `0.3` / 经 `0.7` / 军 `0.5` / 情 `0.4`。
  - 途径权重：间（人际）`0.9` / 报（情报）`0.7` / 领（领袖）`0.5` / 民（民间）`0.3`。
  - `DistanceTier(km)` 5 档表（0-50 / 50-200 / 200-500 / 500-1000 / 1000+）。
  - `TotalRipple`、`ShouldTriggerMainEvent/SideEvent/AnyEvent`、`UpdateEnlightenment`、`CanHoldEmergencyMeeting`、`CanVipMakeDecision`、`TypeSupportDelta` 为对同层规格模块的转发。
- `RippleDecomposition.cs` **[规格]** — **Dimension** — 涟漪按 4 维（民/经/军/情）分解；合成值 = `sqrt(Σ dim²)`。
- `RippleSynthesis.cs` **[规格]** — 玩家涟漪与势力涟漪合成：`sqrt(player² + faction²)`，理论上限 `√2 ≈ 1.41421356`（**防指数爆炸**）。
- `RippleBound.cs` **[规格]** — 总涟漪 ≤ `√2` 的有界性判据 + 30 tick 以上的界（`BoundFor30PlusTicks`）。
- `RippleFrequencyCap.cs` **[规格]** — 涟漪触发上限 `1/tick`（`MaxPerTick`）。

#### G2 共振与精英反馈

- `ResonanceFormula.cs` **[规格]** — 共振 = `个体 × 利益 × 结构`（任一为 0 则全 0）；总共振为 5 维之和。
- `ResonanceFeedbackLoop.cs` **[规格]** — 反馈回路半衰期 `30` tick：`个体(t+1) = 个体(t) + Δaction · e^(−t/30)`；`HalfLifeTicks=30`。
- `ResonanceSuccessGuard.cs` **[规格]** — 成功概率 = 共振 × 情境系数；`eliteResonance < 0.3` 且 `massAwakening < 0.3` 时判**必然失败**。
- `TimeLagChain.cs` **[规格]** — **Stage { Cognition, Economy, Political }** — 时滞链，3/2/1 段（tick 计）；公共 API 仍以 `Months` 命名，tick 化需与 policy 迁移同批裁定。

#### G3 事件密度与配额

- `EventDensityCap.cs` **[规格]** — 事件总量 `MaxMainEvents=3` + `MaxSideEvents=3`，总上限 5/tick（`MaxPerTick=5`）。
- `MainEventCap.cs` / `SideEventCap.cs` **[规格]** — 主/副事件分别的闸门。
- `EventFifoOverflow.cs` **[规格]** — **OverflowPath** — FIFO 溢出的处置路径。

#### G4 势力 / 派系动力学

- `FactionPowerModel.cs` **[规格]** — **FactionPowerBreakdown, FactionPowerInputs, MemberContribution, FactionPosition** — 派系力量：`P = clamp(Σ成员影响力 + 民意共振 + 外部支持 − 内部分裂, 0, 100)`；成员影响力 = `职位权重 × (个人声望/100) × √关系网度中心性`；职位权重：Leader `3.0` / MilitaryLeader `2.0` / AssociationMember `1.5` / Staff `0.8`。这些权重经 `TuningParams.PosWeight_*` 注入。
- `FactionDissension.cs` **[规格]** — **YoungFactionDimension, FactionAlignmentStance** — 分裂概率 = `min(基础概率 0.05 + 事件冲击 × (1−凝聚力), 30%)`；少壮派维度含人数/立场/活跃度/领袖候选。
- `FactionStanceCascade.cs` **[规格]** — 派系间姿态**单向一次**反弹：务实派→教令派系数 `0.5`；反馈延迟 6–12 tick（`GroupFeedbackDelayMin/Max`）。
- `ReactionMatrix.cs` **[规格]** — **ReactionPrototype, ReactionModulation** — 反应矩阵原型与调制，供 `ImpactResolver` 消费。
- `CanguLeaguePowerModel.cs` **[规格]** — **FactionPole, LeagueAction** — 多极联盟模型：`FactionPower = base + 经济×0.4 + 军事×0.3 + 外交×0.3`；反制概率 = `力量对比×0.4 + 本土压力×0.6`，clamp `[0.3, 0.5]`；5 派制衡稳态判据 = 任一派 `< 0.5` + 力量对比 `≥ 0.3`。
- `VipDecisionBoundary.cs` **[规格]** — **VipType** — VIP 决策边界（`PropagationEngine.CanVipMakeDecision`）。
- `CovertAgent.cs` **[规格]** — **Agent, AgentStatus** — 暗援代理人（`CovertAgentMaxPerFaction=3`、`CovertAgentSkillBase=0.5`）。
- `TypeTransitionLinkage.cs` **[规格]** — 类型转变基础率（民 `0.05` / 经 `0.07` / 军 `0.04` / 情 `0.03`）与 `type_support_delta = 基础率 × 持续 tick 数`。
- `SideEffectQueue.cs` **[规格]** — **SideEffect, Queue** — 副作用队列，封顶 `15`。
- `InterventionWindow.cs` / `LongWallStageNodes.cs` / `PreviewIntelLink.cs` / `PreviewProbabilityBand.cs` / `PreviewWindow.cs` / `PreviewTrigger.cs` / `HistoryForeshadowLink.cs` / `ForeshadowVsQuest.cs`（`PlayerChoice { Intervene, NotIntervene }`）**[规格][历史]** — 预兆/预告/干预窗口与伏笔-任务关联等规格模块，多为小型值类型与常量。

#### G5 人物与阶层

- `PersonGenerator.cs` **[核心]** — **PersonRoleSlot, PersonTrigger, PersonTemplateKind, GeneratedPerson, PersonRelationEdge, PersonGenerationRequest, PersonGenerationResult, PersonGenerationLedger, PersonTemplateOffsets** — 动态人物生成器（受种子驱动，确定性）。能力 = `clamp(基准 ± 随机方差, 下限 = f(稳定度), 上限 = f(人才储备))`；1 个主模板 + 概率性次模板；可选建立关系边。数值经 `TuningParams.Person*` 注入（`PersonAbilityBaseline=50`、`PersonAbilitySpread=15`、`PersonTalentCeiling=90`、`PersonVoidStabilityThreshold=20`、`PersonRelationProbability=0.5`、`PersonSecondaryTemplateProbability≈0.3333`）。

#### G6 剧本与沙盒

- `ScriptLibrary.cs` **[规格]** — **ScriptNode, ScriptNodeType, ScriptComplexity, PlayerAction, ScriptStructure** — 历史质感剧本库（8 节点：1 核心 + 7 附录）。节点为五段结构：历史背景 / 玩家动作 / 系统反应 / 涌现后果 / 反设计警告。触发判据 = `历史背景匹配 AND 玩家可做动作 ≥ 3 AND 涌现复杂度 ≥ 中`。
- `D11SandboxScenarios.cs` **[规格]** — **SixActions, ActionRecord** — 沙盒场景（六动作）与动作记录，配套 22 个测试。
- `CaseStudyArchive.cs` **[规格]** — **Period, HistoricalCase** — 历史案例档案（4 案例，含精英共振 / 大众觉醒 / 成败）。

### H 装配层

- `WorldTick.cs` **[核心]** — **WorldTick** — 按 tick 结算器。`ResolveTick(impacts)` / `ResolveTick(impacts, advanceTick)`：`advanceTick=true`（默认）时 `CurrentTick++`，`false` 用于**同一 tick 内多次行动**。对每条冲击：`nation.Clone()` 取快照 → `IImpactResolver.ApplyImpact` → 记入 `WorldHistory`（记录 hawk/dove/tendency/fengsheng/prototype/outcome 变化）。**必须注入 resolver**。`History` 属性暴露本推进器的世界史。
- `SeedLoader.cs` **[核心]** — **SeedLoader**（静态）— 种子加载唯一入口：`Load(int seed, string seedFilePath)`、`Load(int seed, IGameDataPaths paths)`。缺文件**即抛错，不做兜底**（历史上曾有硬编码兜底与默认路径常量，均已删除）。
- `JsonLoader.cs` **[核心]** — **JsonLoader** — JSON 数据加载与校验：`LoadSeed`（解析 `nations` → `NationState`，含 `Npcs` 立场）、`LoadTuning`（解析 `tuning` → `TuningParams` 字段；`Delivery` 段缺失抛 `InvalidDataException`）。
- `TuningParams.cs` **[核心]** — **TuningParams, AssassinationTuning, AlienationTuning** — 引擎调参主模型，字段带 `[LIVE]` / `[DEAD]` / `[PLACEHOLDER·R5]` 状态标注。分组：
  - 核心求解系数（`PhysicalLossCoef=40`、`SuccessionVacuumCoef=20`、`FengShengK=0.8`、`EthnicCoef_*`）；
  - resolver 上限（`MaxImpactsPerNationPerTick=3`、`SameSourceDecay=0.5`、`StabilityCollapseThreshold=20`）；
  - 派系力量权重与决策倾向调制（`W2_Base`、`W2_Modulation=0.5`）；
  - 反应矩阵体制原型调制（`ModWave*` / `ModPivotal*` / `ModCoalition*`；**浪潮型必须保持 1.0**，见文件内长注释）；
  - 投递表 `Delivery`（**无 C# 默认值**，必须由 tuning 提供）；
  - `Assassination`（警觉 5 档逃脱概率）、`Alienation`（挑拨 Δ 档 / 归因率 / 成本）；
  - 派系分歧、经济半殖民、多极联盟、剧本库、人物生成、传播/会议/VIP/类型转变、副作用队列等批次参数。
- `KConfig.cs` **[核心]** — **KBracket, KConfig** — 封圣系数 k 三档：Low `0.3` / Mid `0.6` / High `1.0`。`record` 不可变，含 `Frozen`（跨场污染防线）。`FromScenarioIndex(1|2|3)`（**禁止倒序/越界**）、`TryParse(name)`。**in-memory 配置，不参与 JSON 序列化，客户端永不接收**；注入路径 = `宿主 → new ImpactResolver(tuning, kConfig)`。
- `IGameDataPaths.cs` **[核心]** — **IGameDataPaths, ExplicitGameDataPaths** — 数据路径契约：引擎不持有任何路径常量、不做文件系统探测。

## 4. 模块间调用关系（要点）

- `EventEngine` 依赖 `WorldHistory` + `WorldStateReader`(含 `IEntityRegistry`) + `ConditionEvaluator` + `ITargetStateProvider`。
- `MessageBus` 依赖 `WorldHistory` + `DeliveryTable`(**来自 `TuningParams.Delivery`**) + `IMessageRouting` + `worldSeed`。
- `PerceptionDecisionLoop` 是 `EventEngine` 与 `MessageBus` 的**唯一粘合处**（装配 `OnEventOccurred → Publish`）。
- `AutonomousFactionAgent` 依赖 `EventEngine`（提交决议）+ `IPerceptionInterpreter` + `IResolutionFactory` + `AutonomyTuning`；**不依赖** `WorldState`/`WorldStateReader`。
- `WorldTick` 依赖 `WorldState` + `TuningParams` + `IImpactResolver`；**不依赖** `EventEngine`（按 tick 结算与事件管道是两条并行推进轴，由宿主协调）。

## 5. 沿革与陈旧标注

- **命名**：程序集 `ShadowEmpire.Sim` 为历史名；注释中的 `Nirvana.*` 为旧宿主命名，当前宿主为 `NeoHarbor.Game`。见 [README.md](README.md#沿革与命名重要)。
- **`InterruptedLegacy`**：`ResolutionStatus` 中保留但引擎不产出（v0.2 起"失败即 Cancelled"）。
- **`CustomExpression`**：`ConditionSet` 字段保留但不参与求值（组合器取代）。
- **`Condition` 类**：`PathCondition` 的别名，仅为旧 JSON / 测试写法零改动而保留；新代码应直接用 `PathCondition` 或实现 `ICondition`。
- **[历史] 规格模块群**：`Ripple*` / `Resonance*` / `Preview*` / `LongWallStageNodes` / `HistoryForeshadowLink` / `EventFifoOverflow` 等属 `v0.54`–`v0.60` 批次产物，以常量与纯函数形式沉淀机制规格，主要供宿主与测试消费；接入主管道的程度以实际调用点为准。
- **`ImpactResolver`**：引擎内的**参考实现**，其"是否整体下沉宿主层"是**登记待裁的结构迁移项**（见 [seams.md](seams.md#iimpactresolver)）。
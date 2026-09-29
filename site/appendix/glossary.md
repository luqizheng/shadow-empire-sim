---
title: 术语表
---

# 术语表

## 时间与随机

| 术语 | 符号 | 含义 |
| --- | --- | --- |
| **tick** | `tick` | **引擎唯一的时间基元**，单调递增、无物理长度。所有事件时间字段一律用它 |
| **day** | `day` | **调用方的派生量**，引擎里不存在（ADR-0001）。`day = floor(tick / ticks_per_day)` |
| **turn** | `turn` | **调用方的派生量**，引擎里不存在 |
| **历法** | `calendar` | **调用方的派生量**，引擎里不存在。引擎不持有历法、不注入历法 |
| **世界种子** | `worldSeed` | 一个 `int`，派生所有随机流的起点 |
| **域流** | `streamName` | `(worldSeed, streamName)` 唯一确定一条 sfc32 流的**起点**（不是序列） |
| **保真度** | `Fidelity` | 0–1，这条消息有多少可信。`= 渠道基准 × 档位乘子`，**查表值，不抽样** |

## 事件管道

| 术语 | 类型 | 含义 |
| --- | --- | --- |
| **决议** | `Resolution` | 决策的产出：发起人、目标、条件、事件骨架、预定发生 tick |
| **计划态** | `PendingOccurrence` | 决议的持有可能态。**可撤销、可挂起、可被取代**。`IsTerminal == false` 时还活着 |
| **已发生事件** | `OccurredEvent` | 落地事实。**append-only，不可撤** |
| **事件骨架** | `EventSkeleton` | 决议携带的「到期后实例化成什么」的模板：`EventType` / `Geo` / `Secrecy` / `Level` / `Description` |
| **tiebreak** | `Tiebreak` | 同 tick 计划排序的第 2 键。**创建时取定**，与运行次数无关 |
| **取消** | `MessageCancelledFact` | 撤回 / 拦截。**追加一条新事实，旧消息不删** |
| **取代** | `SupersededBy` | 计划态被另一条计划顶替 |

## 投递与感知

| 术语 | 类型 | 含义 |
| --- | --- | --- |
| **消息** | `Message` | 一条事件抵达**某一个** listener 的副本。同一事件对 N 个 listener 有 N 条，各有独立的 `TArrive` 与 `Fidelity` |
| **信封** | `MessageEnvelope` | ADR-0009 链路的不可变消息对象 |
| **渠道** | `DeliveryChannel` | `Direct` / `Telegraph` / `Newspaper` / `Courier` / `WordOfMouth`。枚举只是**身份**，参数在 `DeliveryTable` |
| **投递表** | `DeliveryTable` | 渠道规则 + `SecrecyDelayMul` + `TierFidelityMul`。**数值不进代码** |
| **listener** | `ListenerRegistration` | 一个投递目的地：`ITarget` + `ListenerTier` + 可选 `IAgent` |
| **档位** | `ListenerTier` | `Populace(0)` / `OrdinaryMember(1)` / `Vip(2)` / `FactionCore(3)` / `Spymaster(4)`。**数值越高 = 渗透度越深 = 越容易收到消息**，不是重要性 |
| **保密级** | `Secrecy` | 0–4，与 `ListenerTier` **共用同一把尺**。入队判定 `tier >= secrecy` |
| **自涉豁免** | — | 发起者无条件入队，不受 `tier >= secrecy` 限制。**只覆盖 `Initiator`，不覆盖 `Targets`** |
| **感知事件** | `PerceptionEvent` | 投递到主体的东西。`Message == null` 表示非投递来源的内部触发 |
| **感知账本** | ~~`PerceptionLedger`~~ | 已随「公共面纯化」迁出引擎。主体知道什么完全由信道 + 保真度决定 |
| **在途** | `InFlightMessages(tick)` | `TOccur <= tick < TArrive`。**是世界史的投影，不是独立队列** |
| **投递台账** | `_deliveredKeys` | `HashSet<string>`，键是 `"eventId:listenerId"`。幂等追加 |
| **感知视图** | `PerceptionView` | `readonly struct`。决策层看到的东西：世界投影 + 本 tick 发件人列表 |

## 世界状态

| 术语 | 类型 | 含义 |
| --- | --- | --- |
| **世界状态** | `WorldState` | 抽象基类。调用方必须 override `Seed` / `CurrentTick` / `GetEntity` |
| **真相源** | `SimWorld` | 引擎唯一的真相来源。`Append` 是唯一写入口 |
| **事实** | `WorldFact` | 世界史的一个节点。6 个 sealed 子类：`ActionResolved` / `StateChanged` / `MessageIssued` / `MessageCancelled` / `RelationChanged` / `AgentSelfState` |
| **事实 id** | `FactId` | 64 位。`bit 63..32 = tick`、`31..16 = seq`、`15..0 = FNV(seed,"fact")` |
| **因果指针** | `CauseRef` | `CauseKind`：`None` / `Fact` / `Action` / `Message`。`IsNone` 把 `Ref == 0` 也算作无上游 |
| **因果链** | `CausalChain` | `TraceBack(start)` 从任一事实回溯到根因；`IsComplete(start)` 判断能否追到底 |
| **世界视图** | `WorldView` | 从事实流派生的**只读快照**。唯一构造是 `internal` |
| **视图哈希** | `ComputeHash()` | 决策缓存的 key 组成部分。⚠ **没有哈希主体私有字段** |
| **朝会冻结** | `SnapshotForCouncil` | 拍快照并冻结。`EndCouncil` 解冻（**不推进 tick**） |
| **世界史** | `WorldHistory` | `CausalNode` + `Message` + 投递台账。**append-only，无修改操作** |
| **因果节点** | `CausalNode` | `WorldHistory` 里的节点，带 `CauseIds` 与 `StateChanges` |
| **关系键** | `RelationKey` | 对称的 ulong。`RelationKey(a,b) == RelationKey(b,a)` |
| **变更算子** | `MutationOp` | `Set` / `Add` / `Remove`。⚠ `Remove` 是载荷值，不是删除 API |

## 决策

| 术语 | 类型 | 含义 |
| --- | --- | --- |
| **主体** | `IAgent` | **行为**切面：会决策的活体。最小集：`Id` / `Catalog` / `RngStream` / `OnPerception` / `TickIntent` |
| **目标** | `ITarget` | **身份**切面：只有 `string Id`。发起人 / 承受者 / 听众统一用它。⚠ 与 `IAgent` **不是同一个东西，别合并** |
| **AI 驱动** | `IAiDriver` | 给定 `PerceptionView` → 产出 `ResolvedAction[]` |
| **动作** | `ResolvedAction` | `{ ActionId, AgentId, Seq, Schema, Payload }`。`Schema` / `Payload` 引擎不解析 |
| **动作队列** | `ActionSubmitter` | 按 `(tick, seq)` 排序。`Seq` 是入队序，`BeginTick` 归零 |
| **行为节点** | `IBehaviorNode` | `BuiltinAiDriver` 的组成单元。`(Priority, Id)` 稳定排序 |
| **内置 AI** | `BuiltinAiDriver` | 4 个内置节点 + 显式 `IdleNode`。全不触发 → 抛错 |
| **LLM 候选** | `ILlmCapableAgent` | 可选接口。`LlmCapable` / `IsPlayer`，有硬上限（默认 50） |
| **战略调度** | `IStrategicScheduler` | 战略层 LLM 接缝。**并发/锁由你负责** |
| **战略节奏** | `IStrategicCadence` | 战略层何时跑 |
| **朝会** | council | 冻结 view + 玩家决策与 AI 决策**并行** |
| **决策缓存** | `IDecisionCache` | 派生数据。**命中与未命中必须产出相同结果** |
| **目标画像** | `ITargetProfileProvider` | 单次战略决策内的目标摘要 |

## 条件

| 术语 | 类型 | 含义 |
| --- | --- | --- |
| **条件** | `ICondition` | `Id` / `Describe()` / `IsMatch(ctx)`。必须**纯函数、不耗 PRNG、不改 ctx** |
| **条件细节** | `IConditionDetail` | 可选接口，报三态。只实现 `ICondition` 的条件永远无法表达 `Unknown` |
| **条件集** | `ConditionSet` | `All` / `Any` / `Custom` |
| **世界上下文** | `WorldContext` | 强类型查询抽象基类。**不得加 `TryRead(string)`** |
| **路径条件** | `PathCondition` | 路径式条件实现。唯一认识路径字符串的地方 |
| **组合器** | `AllOf` / `AnyOf` / `Not` | 布尔组合。`Not` 不把 `Unknown` 变成 `Match` |
| **三态** | `Match` / `Mismatch` / `Unknown` | `Unknown` 是**结构性破坏信号** |
| **证据链** | `ConditionEvidence` | 条件不满足时的 `ConditionId` / `Expected` / `Actual` / `Note` |
| **算子** | `ConditionOp` | `Gte` / `Lte` / `Eq` / `Neq` / `In` / `NotIn`。**不要往这里加新语义** |

## 装配与接缝

| 术语 | 含义 |
| --- | --- |
| **接缝**（seam） | 引擎与调用方之间的接口契约。调用方实现，引擎注入 |
| **硬约束** | 七条承重墙：零反向依赖 / 唯一随机源 / append-only / 判定权在调用方 / 不静默降级 / 可复现排序 / C# 9 上限 |
| **Sim Loop** | 六阶段：路由 → 感知 → 战术决策 → 影响 → 战略决策 → 衰变 |
| **Impact 阶段** | 决定与影响分离。动作先全部入队，统一结算 |
| **Shock 事件** | `ImpactEvent`，`IImpactResolver` 的输入 |
| **影响结果** | `ImpactResult`，含 `Verdict` / `Changes` / `Type` / `Prototype` / `Outcome` |
| **字段变化** | `FieldChange`，`{ Field, Before, After, Text }`。`Changed == false` 不写事实 |
| **翻译器** | `IActionTranslator`，动作 → `ImpactEvent`。返回 `null` = 不进入结算 |
| **数据路径** | `IGameDataPaths`，只有 `SeedPath` 一个成员 |

## 沿革留痕（读代码时的陷阱）

| 名字 | 真相 |
| --- | --- |
| `ShadowEmpire.Sim` | **历史名**，与当前内容无对应关系。改名会破坏引用 |
| `SimWorld` | 原名 `WorldContext`，因 `CS0101` 冲突而改名 |
| `Condition` | `PathCondition` 的空壳子类，仅兼容旧名 / 旧 JSON |
| `ConditionSet.CustomExpression` | 已废弃，**求值时不读**。仅为兼容反序列化 |
| `BoolExprParser` | 已废弃 |
| `ITargetLookup` | 引擎里有两个同名的（int → ITarget 解析 / 目标是否失效），语义正交 |
| `TuningParams`（119 字段） | **已迁出引擎**，连带 `IGameDataPaths.TuningPath` 与 `JsonLoader.LoadTuning` |
| `NationField` | **已迁出引擎**，字段名现由调用方自定 |
| `ImpactResult.PrevHawk` 等 14 个字段 | **已迁出引擎**，现为 `IReadOnlyList<FieldChange>` |
| `ITargetStateProvider` | **已移出引擎**。`EventEngine` 构造函数现为三参 |
| `PerceptionLedger` | **已移出引擎** |
| `SeedLoader.DefaultSeedPath` | 已删除。引擎不做任何文件系统探测 |
| `JsonLoader.LoadSeed` | 恒抛 `NotImplementedException`，已下沉调用方 |

---

返回：[课程导引](/) ｜ [接缝速查表](/appendix/seams) ｜ [常见命令](/appendix/commands)

# 01 · 引擎总览与设计哲学

> 本册是 ShadowEmpire.Sim 引擎的"地图"。读完本册应能回答：引擎由几块组成、各块怎么连、为什么这么连。

---

## 0. 引擎目的（一句话）

> **让游戏世界内的主体能够相互影响、相互决策，并使每一次决策再次影响世界。**
> "影响" 与 "决策" 都不需要明确定义一个中心调度器 —— 它们来自消息、状态、与 AI 三个系统的耦合循环。

引擎不是"模拟器"，不是"AI 框架"，也不是"游戏脚本运行时" —— 它是这三者的**最小可独立测试内核**。所有具体游戏内容都通过注入接口挂在外圈。

---

## 2. 顶层模块图

```
                  ┌─────────────────────────────────────────────────────────────┐
                  │                     ShadowEmpire.Sim                        │
                  │                          (engine)                           │
                  └─────────────────────────────────────────────────────────────┘
                                              │
            ┌─────────────────────────────────┼──────────────────────────────────┐
            │                                 │                                  │
   ┌────────▼────────┐               ┌────────▼─────────┐               ┌────────▼────────┐
   │  SimWorld   │◄──────────────│  Decision System  │──────────────►│  Event / Message │
   │  (world state)  │               │   (AI + Planner)  │               │     Routing       │
   │                 │               │                   │               │                  │
   │ · 状态读写       │               │ · 决策上下文        │ │               │ · 在途队列        │
   │ · 因果证据链     │               │ · LLM 集成         │               │ · 路由判定        │
   │ · 主体目录       │               │ · 内置 AI 系统      │               │ · 历史投影        │
   └─────────────────┘               └───────────────────┘               └──────────────────┘
            ▲                                 │                                  ▲
            │                                 ▼                                  │
            │                       ┌──────────────────┐                         │
            └───────────────────────┤   Sim Loop       ├─────────────────────────┘
                                    │  (tick scheduler) │
                                    │                  │
                                    │ · 稳定排序        │
                                    │ · 主体激活         │
                                    │ · 决议 → 影响       │
                                    └──────────────────┘
                                              │
                                              ▼
                              ┌───────────────────────────────────┐
                              │  Inject-only Boundary (outward)  │
                              │                                   │
                              │   IImpactResolver                 │
                              │   IMessageRouting                 │
                              │   IRoutePlanner                   │
                              │   IAiDriver  ← 战术层决策注入点    │
                              │   IActionTranslator               │
                              │   ITargetLookup                   │
                              │   IStrategicScheduler             │
                              │   IStrategicCadence               │
                              │   IGameDataPaths                  │
                              └───────────────────────────────────┘
                                              │
                                              ▼
                                ┌──────────────────────────────┐
                                │  调用方 / 调用方                │
                                │   引擎之外的装配层与游戏层     │
                                │   （本仓库不含实现）           │
                                └──────────────────────────────┘
```

> **接缝清单以 `ShadowEmpire.Sim/*.cs` 为准。**
> 早期草案里列过的 `ITargetStateProvider` / `IPerceptionInterpreter` /
> `IResolutionFactory` **已随自治主体重构迁出引擎（2026-09）** ——
> 引擎不评估目标是否有效、不解释事件、不做"动作 → resolver"的工厂。
> 详见 [`seams.md`](./seams.md)。

---

## 3. 三大系统的职责切分

| 系统                                                | 唯一职责                                                              | 不应做的事                                          |
| --------------------------------------------------- | --------------------------------------------------------------------- | --------------------------------------------------- |
| **世界状态系统** `SimWorld`                         | 持有"发生过什么"和"正在存在什么"，提供只读视图 + 写入通道             | 自己跑决策、自己派发消息、自己消耗 PRNG             |
| **事件 / 消息系统** `EventRouter` · `InFlightQueue` | 让"在途"事件按规则到达目标主体；记录消息即记录事实                    | 改变世界状态（除了 `QueueId → 状态投影`）、自身决策 |
| **决策系统** `IAiDriver` · `BuiltinAiDriver`        | 给定主体 + 世界视图 → 决定"做什么 / 不做什么" → 产出 `ResolvedAction` | 偷偷修改世界状态、越过路由直接调其他主体            |

三个系统的耦合点都是 **Sim Loop**（编排循环）。

> **命名留痕**：决策系统没有叫 `DecisionSystem` 的类。
> 引擎侧是接缝 `IAiDriver`（`IAiDriver.cs`）+ 内置实现 `BuiltinAiDriver`。

---

## 4. 设计哲学

### 4.1 最小可独立测试内核 (minimal testable core)

每条规则都必须能脱离 Unity、脱离具体游戏数据、脱离具体 LLM 也能跑测试 —— 因为引擎侧测试不读数据（见 `README.md` §硬约束 4）。

### 4.2 注入而非继承

判定权不在引擎 —— 引擎不知道"某某势力在做什么"。引擎只问："按你的规则，这件事该怎么处理？"。这意味着：

```
引擎:   "这条消息送给谁、什么时候到？"   → IRoutePlanner.Decide(...)
引擎:   "走哪条渠道？"                   → IMessageRouting.ChannelFor(...)
引擎:   "主体 A 本 tick 的视图是什么？"  → IPerceptionViewCache.GetOrBuild(...)
引擎:   "决议 R 对世界的影响怎么算？"   → IImpactResolver.ApplyImpact(...)
引擎:   "主体 A 下一步做什么？"         → IAiDriver.DecideAsync(view, ct)
```

> ⚠️ 引擎**不询问"事件该怎么解读"** —— `IPerceptionInterpreter` 已迁出引擎（2026-09）。
> 感知阶段引擎只做三件事：收投递、取冻结/缓存的 `WorldView`、从发件人集合构 `ObservedFrom`。

调用方可以在测试里塞一个 `StubImpactResolver`，在产品里塞一个真实规则的 `IImpactResolver`。

### 4.3 Append-only 世界史

发生过的事实只增不改。**在途消息是世界史的投影，不是独立队列。**

这意味着：如果你在 tick=100 删掉了某条"在飞"的信使消息 —— 引擎禁止这么做。即使逻辑上它"没到达"，世界史上它已经"出发了"。取消、撤回、拦截都是**新事实**，而不是旧事实的修改。

### 4.4 唯一随机源 + 域分离 PRNG

整个引擎只有一个 PRNG 类（`SimRNG`），按"域"租出独立流。
**引擎自己不规定流名** —— 命名约定与注册表见
[`time-and-determinism.md` §3.3](./time-and-determinism.md)。
调用方可以按用途这样分域（**示例，不是引擎契约**）：

| 流名 (streamName)      | 用在哪                         |
| ---------------------- | ------------------------------ |
| `"decision-tactical"`  | 战术层决策                     |
| `"decision-strategic"` | 战略层决策                     |
| `"perception"`         | 感知解释（情报可见性）         |
| `"impact"`             | 影响求解（伤害 / 暴击 / 抽卡） |
| `"routing"`            | 事件路由判定                   |
| `"world"`              | 世界创建过程性随机             |

> 主体级流名按 `SimRngWarmer` 的约定是 `agent.<id>.<streamName>`。

每个流由 `(worldSeed, streamName)` 经 FNV-1a + splitmix32 拉出独立的 4-uint sfc32 状态。同一对 (seed, streamName) 必然得到**完全相同**的随机序列 —— 这是回放 / 复现的硬约束。

### 4.5 显式稳定排序

任何跨主体 / 跨事件的迭代顺序必须显式稳定排序（按 id / hash / tick × seq 字典序）。`Dictionary<,>` 的迭代顺序不被信任。

### 4.6 不静默降级

`null` 配置、缺渠道表、重复注册、重复入队 —— 一律抛 `SimConfigurationException`。引擎从不返回"看起来像 null"的默认值。

---

## 5. Sim Loop（编排循环）—— 三大系统的耦合点

> Sim Loop 是"把三个系统串起来的那个人"。**它是显式的、确定性的、可暂停的。**

### 5.0 双时间尺度 —— 战术层与战略层

引擎内置**两个节奏**的决策循环：

| 层                      | 节奏                                     | 决策者                                         | 触发条件                |
| ----------------------- | ---------------------------------------- | ---------------------------------------------- | ----------------------- |
| **战术层**（Tactical）  | 每个 tick                                | `BuiltinAiDriver`（规则行为节点）              | 永远                    |
| **战略层**（Strategic） | **每 N tick 一次**（N 由游戏制作者注入） | 调用方实现 `IStrategicScheduler`（内部调 LLM） | 冷却结束 + 触发条件满足 |

> **命名留痕**：引擎里没有 `LlmStrategicDriver` 这个类。引擎侧提供的是
> `LlmDecisionDriverBase`（抽象基类，抽象方法全由调用方实现）与
> `IStrategicScheduler`（战略调度的接缝）—— 驱动与 SDK 绑定都在引擎之外。

**关键**：战略 tick 到来时，引擎进入朝会状态（`Suspended`），**同步调用一次 `IStrategicScheduler.RunAsync`**（不等玩家决策、不等玩家提交）。玩家可在 UI 上慢慢决策；玩家提交时，AI 通常已跑完，玩家提交即生效。

**view 冻结**：朝会启动瞬间拍下 `SimWorld.SnapshotForCouncil()`；整个朝会期间 view **只读不变**。AI 决策只进 `ActionSubmitter` 队列，不结算；玩家提交的决策同样入队；**所有动作统一在朝会结束后的 Impact 阶段一次性落地**。这是为什么"玩家决策 vs AI 决策"互不干扰的核心机制。

详见 [`05-sim-loop.md` §3.5](./05-sim-loop.md)。

> **N 的默认值不写死在引擎里**。示例：
>
> - 7 天一次朝会 → `N = ticksPerWeek`
> - 实时策略 → `N = 30`（30 秒一次）
> - 回合制 → `N = 1`（每回合）
>
> 调用方通过 `IStrategicCadence.StrategicIntervalTicks` 注入。
>
> **LLM 触发条件同样由游戏制作者决定** —— 引擎在 `IStrategicCadence` 上暴露
> `ShouldRunStrategic(int agentId, WorldView view)`，由调用方实现"何时值得跑 LLM"。
> 引擎不替调用方判定"重不重要"。**没有 `IStrategicTrigger` 这个接口。**

**两个层的产出在同一 `ActionSubmitter` 队列中合并**，由 Impact 阶段统一落地 —— 引擎不区分动作来源。

**关键不变量**：战术层**不调 LLM**。LLM 仅在战略层被调用，整局 LLM 调用次数从"~15,500（朴素全 LLM）"降到"~30-100（战略层）"。

**性能基线**：每局约 **2000 个主体**，仅 **~20 个**（`ILlmCapableAgent.LlmCapable = true` 且 `IsPlayer = false`）允许走 LLM；其余 ~1980 个主体走战术层 `BuiltinAiDriver`。这是性能指标，不是策略选择 —— 详见 [`03-decision-system.md` §2.1 / §4.3.1](./03-decision-system.md)。

> ⚠️ `LlmCapable` **不是 `IAgent` 的成员** —— `IAgent` 没有这个字段。
> 它在可选接口 `ILlmCapableAgent` 上（`LlmCapableAgent.cs`）；不实现该接口 = 默认不进 LLM 候选集。

**战术层预算**：战术层 ~92-100 ms / tick（2000 主体最坏情况），远低于战略 LLM 40 s。但有 5 个"看不见的陷阱"必须预先防（`PerceptionView` 缓存、`RelationKey` 用 `ulong`、`WorldView` 失效时机、`SubmitRange` 批量 API、`SimRngWarmer` 预热）—— 详见 [`03-decision-system.md` §7.3](./03-decision-system.md)。

### 5.1 一个 tick 的步骤

```
SimLoop.StepAsync(ct)          // 无战略层路径：① → ② → ③ → ④ → ⑥
  │
  │  ① RunRouting(at)                     → delivered: id → MessageEnvelope[]
  │     foreach 主体 in registry.All():          // 已按 id 升序
  │       收件 = EventRouter.Deliver(主体.Id, at)   ← 从在途队列取
  │
  │  ② RunPerception(at, delivered)        → views:    id → PerceptionView
  │     foreach 主体 in registry.All():
  │       view = IPerceptionViewCache.GetOrBuild(id, at, hash, build)
  │
  │  ③ RunTacticalDecisionAsync(views, ct) → SubmittedActionCount   ← 每 tick，零 LLM
  │     foreach (id, view) in views:
  │       actions = await driver.DecideAsync(view, ct)
  │       ActionSubmitter.SubmitRange(actions)
  │
  │  ④ RunImpact()                         → ActionResolvedFact[]
  │     排序 (seq, agentId, schema 序数)
  │     IActionTranslator.Translate → ITargetLookup.Get → IImpactResolver.ApplyImpact
  │     SimWorld.Append(ActionResolvedFact / StateChangedFact)   ← 世界史只增
  │
  │  ⑤ 战略决策阶段（Strategic Decision Phase）  ← 可选；朝会路径单独驱动
  │     SuspendForCouncil(ct) → PlayerSubmit(...) → WaitForStrategicCompletionAsync(ct)
  │                                                  ← 详见 05-sim-loop.md §3.5
  │
  │  ⑥ RunDecay()                          → 无返回值
  │     SimWorld.Advance()                  ← 推进 tick（唯一失效点）
  │     InvalidateTick / EventRouter.BeginTick / ActionSubmitter.BeginTick
  │
  ▼
```

> **战术层与战略层共享 `ActionSubmitter` 队列**。战略层产出的动作与战术层产出的动作
> 合并，统一进入 Impact 阶段落地 —— 引擎不区分动作来源。

### 5.2 阶段化排序的硬约束

每个阶段独立稳定排序：

- **同一主体**在同一阶段内只被访问一次
- **同一事件**在同一阶段内只被处理一次
- **动作批次**按 `(seq asc, agentId asc, schema 序数)` 处理 —— 不依赖 `Dictionary` 顺序

逐个遍历点的排序键见 [`05-sim-loop.md` §2.2](./05-sim-loop.md)。

### 5.3 可暂停 / 可中断

`SimLoop` 是**分阶段**的（不是单次全跑完）。每个阶段各有具名公开方法，上层调用方可以：

- 只跑一个阶段（如"只做路由不决策"用于调试）
- 在阶段之间自己 await（用于 UI 慢放）
- 用 `SuspendForCouncil` / `PlayerSubmit` 把人类玩家接进朝会

> ⚠️ 引擎**不提供** `IAsyncEnumerable<SimStepEvent>` 事件流，也没有 `ISimLoop` 接口。
> 引擎侧真实公开面只有 `sealed class SimLoop` 的九个方法 ——
> 见 [`05-sim-loop.md` §3.5.3 / §4](./05-sim-loop.md)。

---

## 6. 与现有代码的衔接

以下文件**已存在**于 [`ShadowEmpire.Sim/`](../../verify/ShadowEmpire.Sim/)（不再是"将新建"）：

| 现有文件                                                      | 角色                             | 在系统划分中的位置     |
| ------------------------------------------------------------- | -------------------------------- | ---------------------- |
| `SimWorld.cs`                                                 | 世界状态读写                     | 系统一                 |
| `EventRouter.cs` / `MessageRouting.cs` / `MessageEnvelope.cs` | 消息系统                         | 系统二                 |
| `IAiDriver.cs` / `BehaviorNodes.cs`                           | 决策注入点 + 内置行为节点        | 系统三                 |
| `ImpactPipeline.cs`                                           | 阶段④ 的动作 → 冲击事件 → 事实流 | 系统一/二之间的桥      |
| `SimLoop.cs`                                                  | 编排循环 + 朝会状态机            | 三系统的耦合点         |
| `ConditionEvaluator.cs`                                       | 条件求值                         | 系统一的"状态查询"工具 |
| `ConditionCombinators.cs`                                     | AllOf / AnyOf / Not              | 系统一条件系统         |
| `SimRNG.cs`                                                   | 唯一 PRNG                        | 三大系统共享基础设施   |
| `IGameDataPaths.cs`                                           | 数据路径注入                     | 装配入口               |
| `SeedLoader.cs`                                               | 种子加载                         | 装配入口               |

> 决策驱动接口的真实文件名是 **`IAiDriver.cs`**（大写 `A`、小写 `i`）——
> 没有 `IAIDriver.cs` / `DecisionDriver.cs`。逐文件手册见
> [`architecture.md` §3](./architecture.md)。

---

## 7. ADR 锚点（变更必须更新这里）

| ADR                 | 主题                                    |
| ------------------- | --------------------------------------- |
| ADR-0001            | 唯一随机源 (SimRNG / sfc32)             |
| ADR-0002            | 序列化 (JSON + 版本适配)                |
| ADR-0003            | 引擎/游戏解耦、LangVersion=9            |
| ADR-0008            | 条件系统接口化 (IConditionDetail 三态)  |
| ADR-0009            | 事件 / 消息系统（含"在途属于世界"语义） |
| ADR-0010            | 决策系统 + LLamaSharp + 双时间尺度      |
| ADR-0011            | 世界状态系统（append-only 事实流）      |
| ADR-0012            | Sim Loop 阶段化排序 + 朝会机制          |
| **ADR-0013** (草案) | **主体记忆 = per-agent 世界派生**       |

---

## 8. 阅读路径

- 想看**消息怎么流** → [`02-event-message-system.md`](./02-event-message-system.md)
- 想看**AI 怎么决策** → [`03-decision-system.md`](./03-decision-system.md)
- 想看**世界状态怎么存** → [`04-truth-world-state-system.md`](./04-truth-world-state-system.md)
- 想看**三者怎么耦合成 tick** → [`05-sim-loop.md`](./05-sim-loop.md)
- 构建与测试 → `build-and-testing.md`

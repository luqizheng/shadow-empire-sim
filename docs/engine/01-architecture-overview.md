# 01 · 引擎总览与设计哲学

> 本册是 ShadowEmpire.Sim 引擎的"地图"。读完本册应能回答：引擎由几块组成、各块怎么连、为什么这么连。

---

## 0. 引擎目的（一句话）

> **让游戏世界内的主体能够相互影响、相互决策，并使每一次决策再次影响世界。**
> "影响" 与 "决策" 都不需要明确定义一个中心调度器 —— 它们来自消息、状态、与 AI 三个系统的耦合循环。

引擎不是"模拟器"，不是"AI 框架"，也不是"游戏脚本运行时" —— 它是这三者的**最小可独立测试内核**。所有具体游戏内容（Nirvana / NeoHarbor）都通过注入接口挂在外圈。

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
                              │   ITargetStateProvider            │
                              │   IMessageRouting                 │
                              │   IPerceptionInterpreter          │
                              │   IResolutionFactory              │
                              │   IAIDriver  ← 决策注入点         │
                              │   IGameDataPaths                  │
                              └───────────────────────────────────┘
                                              │
                                              ▼
                                ┌──────────────────────────────┐
                                │  Hosts                       │
                                │   · Nirvana.Core / Cli / …    │
                                │   · NeoHarbor.Game           │
                                └──────────────────────────────┘
```

---

## 3. 三大系统的职责切分

| 系统 | 唯一职责 | 不应做的事 |
|---|---|---|
| **世界状态系统** `SimWorld` | 持有"发生过什么"和"正在存在什么"，提供只读视图 + 写入通道 | 自己跑决策、自己派发消息、自己消耗 PRNG |
| **事件 / 消息系统** `EventRouter` | 让"在途"事件按规则到达目标主体；记录消息即记录事实 | 改变世界状态（除了 `QueueId → 状态投影`）、自身决策 |
| **决策系统** `DecisionSystem` | 给定主体 + 世界视图 → 决定"做什么 / 不做什么" → 产出 `Action` | 偷偷修改世界状态、越过路由直接调其他主体 |

三个系统的耦合点都是 **Sim Loop**（编排循环）。

---

## 4. 设计哲学

### 4.1 最小可独立测试内核 (minimal testable core)

每条规则都必须能脱离 Unity、脱离具体游戏数据、脱离具体 LLM 也能跑测试 —— 因为引擎侧测试不读数据（见 `README.md` §硬约束 4）。

### 4.2 注入而非继承

判定权不在引擎 —— 引擎不知道"暗流涅槃的某某势力在做什么"。引擎只问："按你的规则，这件事该怎么处理？"。这意味着：

```
引擎:   "事件 E 应路由给谁？"   → IMessageRouting.Decide(...)
引擎:   "主体 A 对 E 的感知是什么？"   → IPerceptionInterpreter.Interpret(...)
引擎:   "决议 R 对世界的影响怎么算？"   → IImpactResolver.Resolve(...)
引擎:   "主体 A 下一步做什么？"   → IAIDriver.Choose(...)   ← 新增
```

宿主可以在测试里塞一个 `StubImpactResolver`，在产品里塞一个 `LlmImpactResolver`。

### 4.3 Append-only 世界史

发生过的事实只增不改。**在途消息是世界史的投影，不是独立队列。**

这意味着：如果你在 tick=100 删掉了某条"在飞"的信使消息 —— 引擎禁止这么做。即使逻辑上它"没到达"，世界史上它已经"出发了"。取消、撤回、拦截都是**新事实**，而不是旧事实的修改。

### 4.4 唯一随机源 + 域分离 PRNG

整个引擎只有一个 PRNG 类（`SimRNG`），按"域"租出独立流：

| 流名 (streamName) | 用在哪 |
|---|---|
| `"decision"` | AI / 决策系统 |
| `"perception"` | 感知解释（情报可见性） |
| `"impact"` | 影响求解（伤害 / 暴击 / 抽卡） |
| `"routing"` | 事件路由判定 |
| `"world"` | 世界创建过程性随机 |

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

| 层 | 节奏 | 决策者 | 触发条件 |
|---|---|---|---|
| **战术层**（Tactical） | 每个 tick | `BuiltinAiDriver`（规则 / 行为树） | 永远 |
| **战略层**（Strategic） | **每 N tick 一次**（N 由游戏制作者注入） | `LlmStrategicDriver`（LLamaSharp） | 冷却结束 + 触发条件满足 |

**关键**：战略 tick 到来时，引擎进入朝会状态（`Suspended`），**同步启动所有 AI 战略 LLM**（不等玩家决策、不等玩家提交）。玩家可在 UI 上慢慢决策；玩家提交时，AI 通常已跑完，玩家提交即生效。

**view 冻结**：朝会启动瞬间拍下 `ViewSnapshot[tick]`；整个朝会期间 view **只读不变**。AI LLM 决策只入 `ActionQueue`，不结算；玩家提交的决策同样入队；**所有动作统一在朝会结束后的 Impact 阶段一次性落地**。这是为什么"玩家决策 vs AI 决策"互不干扰的核心机制。

详见 [`05-sim-loop.md` §3.6](./05-sim-loop.md)。

> **N 的默认值不写死在引擎里**。示例：
> - 《暮城棋局》（7 天朝会） → `N = ticksPerDay * 7`
> - 实时策略 → `N = 30`（30 秒一次）
> - 回合制 → `N = 1`（每回合）
>
> 宿主通过 `IStrategicCadence.StrategicIntervalTicks` 注入。
>
> **LLM 触发条件同样由游戏制作者决定** —— 引擎暴露 `IStrategicTrigger` 接口，宿主实现"何时值得跑 LLM"。引擎不替宿主判定"重不重要"。

**两个层的产出在同一 `ActionQueue` 中合并**，由 Impact 阶段统一落地 —— 引擎不区分动作来源。

**关键不变量**：战术层**不调 LLM**。LLM 仅在战略层被调用，整局 LLM 调用次数从"~15,500（朴素全 LLM）"降到"~30-100（战略层）"。

**性能基线**：每局约 **2000 个主体**，仅 **~20 个**（`IAgent.LlmCapable = true`）允许走 LLM；其余 ~1980 个主体走战术层 `BuiltinAiDriver`。这是性能指标，不是策略选择 —— 详见 [`03-decision-system.md` §2.1 / §4.3.1](./03-decision-system.md)。

**战术层预算**：战术层 ~92-100 ms / tick（2000 主体最坏情况），远低于战略 LLM 40 s。但有 5 个"看不见的陷阱"必须预先防（`PerceptionView` 缓存、`RelationKey` 用 `ulong`、`WorldView` 失效时机、`SubmitRange` 批量 API、`PrimeAgents` 预热）—— 详见 [`03-decision-system.md` §8](./03-decision-system.md)。

### 5.1 一个 tick 的步骤

```
SimLoop.Step(worldSeed, tick)
  │
  │  ① 路由阶段（Routing Phase）
  │     foreach 主体 in <路由层稳定排序>:
  │       收件 = EventRouter.Pull(主体)         ← 从世界史投影的"在途"取
  │       EventRouter.Deliver(主体, 收件)
  │
  │  ② 感知阶段（Perception Phase）
  │     foreach 主体 in <感知层稳定排序>:
  │       ctx = SimWorld.At(tick)
  │       视图 = IPerceptionInterpreter.Interpret(主体, 收件, ctx)
  │
  │  ③ 战术决策阶段（Tactical Decision Phase）  ← 每 tick 都跑，零 LLM
  │     foreach 主体 in <决策层稳定排序>:
  │       driver = BuiltinAiDriver.For(主体)
  │       战术动作 = driver.Choose(主体, 视图)
  │     ActionQueue.Enqueue(战术动作)
  │
  │  ④ 影响阶段（Impact Phase）                ← 战术动作立刻落地
  │     foreach 决议 in <ActionQueue 稳定排序>:
  │       影响 = IImpactResolver.Resolve(决议, ctx)
  │       EventRouter.Submit(影响.SpawnedEvents)  ← 新事件入队
  │       SimWorld.Append(影响.Mutations)     ← 状态变更
  │       WorldHistory.Append(决议, 影响)         ← 世界史只增
  │
  │  ⑤ 战略决策阶段（Strategic Decision Phase） ← 每 N tick 触发
  │     if IsStrategicTick(tick) && !IsPlayerSuspended(tick):
  │       await RunStrategicPhase(tick)             ← 详见 05-sim-loop.md §3.6 朝会机制
  │
  │  ⑥ 衰变阶段（Decay Phase）
  │     TickClock.Advance()
  │     SimWorld.Advance()
  │
  ▼
```

> **战术层与战略层共享 `ActionQueue`**。战略层产出的动作（"盟约"、"宣战"）与战术层产出的动作（"追击"、"扎营"）合并，统一进入 Impact 阶段落地。

### 5.2 阶段化排序的硬约束

每个阶段独立稳定排序：
- **同一主体**在同一阶段内只被访问一次
- **同一事件**在同一阶段内只被处理一次
- **决议队列**按 `(tick, seq)` 升序处理 —— `seq` 是入队序，不依赖 `Dictionary` 顺序

### 5.3 可暂停 / 可中断

`SimLoop` 是**枚举式**的（不是单次全跑完）。上层宿主（CLI / Server / Unity 协程）可以：

- 只跑一个阶段（如"只做路由不决策"用于调试）
- 在任意决议后插入 `yield`（用于 UI 慢放）
- 在决策前 hook（用于人类玩家接管 NPC）

---

## 6. 与现有代码的衔接

| 现有文件 | 角色 | 在新设计中的位置 |
|---|---|---|
| `SimWorld.cs` (将新建) | 世界状态读写 | 系统一 |
| `EventRouter.cs` / `MessageEnvelope.cs` (将新建) | 消息系统 | 系统二 |
| `DecisionDriver.cs` / `IAIDriver.cs` (将新建) | 决策注入点 | 系统三 |
| `ConditionEvaluator.cs` | 条件求值 | 系统一的"状态查询"工具 |
| `ConditionCombinators.cs` | AllOf / AnyOf / Not | 系统一条件系统 |
| `SimRNG.cs` | 唯一 PRNG | 三大系统共享基础设施 |
| `IGameDataPaths.cs` | 数据路径注入 | 装配入口 |
| `SeedLoader.cs` | 种子加载 | 装配入口 |

---

## 7. ADR 锚点（变更必须更新这里）

| ADR | 主题 |
|---|---|
| ADR-0001 | 唯一随机源 (SimRNG / sfc32) |
| ADR-0002 | 序列化 (JSON + 版本适配) |
| ADR-0003 | 引擎/游戏解耦、LangVersion=9 |
| ADR-0008 | 条件系统接口化 (IConditionDetail 三态) |
| **ADR-0009** (待) | **事件 / 消息系统** |
| **ADR-0010** (待) | **决策系统 + LLamaSharp + 双时间尺度** |
| **ADR-0011** (待) | **世界状态系统** |
| **ADR-0012** (待) | **Sim Loop 阶段化排序 + 朝会机制** |

---

## 8. 阅读路径

- 想看**消息怎么流** → [`02-event-message-system.md`](./02-event-message-system.md)
- 想看**AI 怎么决策** → [`03-decision-system.md`](./03-decision-system.md)
- 想看**世界状态怎么存** → [`04-world-state-system.md`](./04-world-state-system.md)
- 想看**三者怎么耦合成 tick** → [`05-sim-loop.md`](./05-sim-loop.md)
- 构建与测试 → `build-and-testing.md`
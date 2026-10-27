# 暗影帝国模拟 · 三大系统设计索引

本文档集描述 `shadow-empire-sim` 的三大核心系统，以及它们之间的协作方式。

> **仓库结构注记(2026-10 起)**:引擎以 **Rust 主实现** `rust/sim` 为准
> (新特性首发,引擎语义以它为基准);C# 实现与全部推演 / 测试件收拢在 `verify/`,
> 角色是**数据推演与数据测试**(文档里的 C# 源码链接均指向该处)。
> 两侧行为由黄金向量钉成逐位一致;详见根 README「目录」与 [rust/PORTING.md](../../rust/PORTING.md)。

## 阅读顺序

| # | 文档 | 内容 |
|---|---|---|
| 01 | [架构总览](01-architecture-overview.md) | 三系统职责切分、双时间尺度、性能基线 |
| 02 | [事件/消息系统](02-event-message-system.md) | 消息信封、在途队列、取消传播 |
| 03 | [决策系统](03-decision-system.md) | 内置 AI + LLM 双层、RelationDrivenNode、性能预算 |
| 04 | [世界状态系统](04-truth-world-state-system.md) | append-only 事实流、因果链、view 冻结 |
| 05 | [Sim Loop](05-sim-loop.md) | 六阶段循环、朝会状态机 |
| — | [煤山那一夜 demo](../../verify/ShadowEmpire.Demo.CoalHill/README.md) | 唯一在库 demo：事件-消息-决策闭环的可运行装配（调用方侧，不进 `.sln`） |

## 架构决策记录（ADR）

| ADR | 主题 | 状态 |
|---|---|---|
| [0009](adr-0009-event-message-system.md) | 事件/消息系统 | 已接受 |
| [0010](adr-0010-decision-system.md) | 决策系统（内置 AI + LLM） | 已接受 |
| [0011](adr-0011-truth-world-state-system.md) | 世界状态系统 | 已接受 |
| [0012](adr-0012-sim-loop.md) | Sim Loop 与朝会 | 已接受 |
| [0013](adr-0013-agent-memory-as-world-derivation.md) | 主体记忆 = per-agent 世界派生 | 草案 |
| [0014](adr-0014-two-layer-message-propagation.md) | 消息传播的两层模型（外生广播 + 内生转述） | 草案 |
| [0015](adr-0015-two-parallel-stacks.md) | **两条并行管线：栈一（`WorldState` 系）与栈二（`SimWorld` 系）** | 已接受 |
| [0016](adr-0016-simworld-history-tiers.md) | **`SimWorld` 事实流的分层保留：推导事实不可裁，审计事实可抽干** | 已接受 |

### ⚠ 引擎有两条并行管线 —— 装配前先看 [ADR-0015](adr-0015-two-parallel-stacks.md)

| | 栈一（`WorldState` 系） | **栈二（`SimWorld` 系）** |
|---|---|---|
| 世界 | `WorldState`（abstract，调用方实现） | `SimWorld`（sealed，引擎实现） |
| 事件/消息 | `EventEngine` · `MessageBus` · `PerceptionDecisionLoop` | `EventRouter` · `InFlightQueue` |
| 动作与结算 | — | `ActionSubmitter` · **`ImpactPipeline`** |
| 循环 | 三段 | **`SimLoop` 六阶段**（含 LLM 战略层） |
| **`IImpactResolver` 会被调用** | ❌ **不会** | ✅ |
| 延后调度 `ScheduledTick` | ✅ | ❌ 需调用方自建待办队列 |
| 条件系统 / `IFieldBinder` | ✅ | ❌ |
| 活体调用方 | `demos/…Demo.CoalHill` | **`games/…WarCore`（《界河》）** |

> ⚠ **装错不报错**：栈一能跑、事件落地、世界史有记录，**而世界不变**。
> 警告写在 [seams.md §4](seams.md) 开头；栈二的最小装配见 [seams.md §4.1](seams.md)。

引擎既有文档（架构分层、时间与确定性、接缝契约）见 [引擎开发文档 README](README.md)。

## 七条硬约束（来自引擎 README，不可违反）

1. **零反向依赖** —— 引擎不依赖上层；且引擎**零第三方 NuGet**
2. **唯一随机源** —— 只能是 `SimRNG`，禁止 `new Random(`
3. **世界史 append-only** —— 一切状态变化都是追加事实
4. **裁决属于调用方** —— `IImpactResolver` / `IRoutePlanner` / `ITargetProfileCache` 等必须注入
5. **不静默降级** —— 配置错误一律抛 `SimConfigurationException`
6. **可复现 + 稳定排序** —— 一切遍历显式排序
7. **C# 9 上限** —— `LangVersion=9`，`TreatWarningsAsErrors=true`

## 实施留痕（命名与设计修正）

本轮实现中相对初版设计文档的修正，全部在代码注释与对应 ADR 中留痕：

| 项 | 初版 | 实际 | 原因 |
|---|---|---|---|
| 事实流类名 | `WorldContext` | **`SimWorld`** | 引擎已有 `WorldContext`（`Conditions.cs:152`，条件查询抽象基类），`CS0101` 冲突 |
| 路由契约名 | `IMessageRouting` | **`IRoutePlanner`** | 引擎已有 `IMessageRouting`（`MessageDelivery.cs`，渠道选择），语义正交 |
| LLM 绑定方 | 引擎引用 LLamaSharp | **调用方引用，引擎只提供接口** | 与硬约束 1（零 NuGet）冲突 |
| 消息去重键 | `MessageId` | **`(MessageId, RecipientId)`** | 一条消息投 N 人，第 2 人被误判重复 |
| 在途索引 key | `recipient(32) \| arrivesAt` | **`recipient(32) \| arrivesAt<<16 \| msgLow16`** | 漏 `<<16` → `arrivesAt` 与 id 段重叠 → 延迟投递**完全失效** |
| `Pull` 实现 | 区间 `[lo, hi]` + `break` | **逐条按段过滤** | `break` 会终止整个字典扫描，后续 recipient 消息全丢 |
| 朝会启动 | `Task.Run(...)` | **直接调用** | 引入竞态，违反"同步启动"契约 |
| view 冻结断言 | `Assert.Same(...)` | **`ComputeHash()` 相等** | 投影可能是重新计算的等价对象，内容相同才是语义 |
| `LlmCapable` | 加在 `IAgent` 上 | **可选接口 `ILlmCapableAgent`** | 硬约束：不改既有 `IAgent` |
| 战略调度器 | 引擎内调 LLamaSharp | **`IStrategicScheduler` 接缝** | `LLamaContext` 非线程安全，序列化策略是调用方决策 |
| 浮点状态载荷 | 引擎解释数值 | **`PayloadRef` 存 f32 位模式** | `ContentId` 是 `long`，不承载浮点值 |
| Impact 结算 | 引擎调 resolver | **`ImpactPipeline` 桥接** | `IImpactResolver` / `ImpactEvent` / `ImpactResult` 均为既有契约，未重定义 |

## 当前实现状态

```
ShadowEmpire.Sim/
├── MessageEnvelope.cs        消息信封 + PayloadRef + MessageId + TrustLevel
├── MessageRouting.cs         IRoutePlanner 接缝 + InFlightQueue
├── EventRouter.cs            路由 + 取消传播
├── WorldFact.cs              6 类事实 + CauseRef + CausalChain
├── SimWorld.cs               append-only 事实流 + WorldView 投影 + 朝会冻结
├── RelationKey.cs            对称关系键（ulong）
├── BehaviorNodes.cs          RelationDrivenNode 等 + BuiltinAiDriver
├── IAiDriver.cs              AI 驱动契约 + LlmCallOptions（无 LLamaSharp 类型）
├── LlmCapableAgent.cs        ILlmCapableAgent + ISimLoopConfig + 硬上限
├── IAgentRegistry.cs         注册表 + LLM 候选筛选
├── IActionSubmitter.cs       动作队列 + seq 分配
├── PerceptionViewCache.cs    感知视图 + TickScopedViewCache
├── SimRngWarmer.cs           PRNG 预热
├── ImpactPipeline.cs         动作 → ImpactEvent → IImpactResolver → 事实流
├── DecisionCaches.cs         IDecisionCache + ITargetProfileCache
└── SimLoop.cs                六阶段循环 + 朝会状态机
```

**引擎既有契约（未改动）**：`IImpactResolver.cs` / `ImpactTypes.cs`（`ImpactEvent` / `ImpactResult`）/
`ITarget.cs` / `IAgent.cs` / `Conditions.cs`（`WorldContext`）/ `SimRNG.cs` 等

**验证**：`dotnet build` 0 警告 0 错误；`dotnet test` **110/110 通过**（~90ms）

## 三个系统如何协作

```
        ┌─────────────────── 每个 tick ───────────────────┐
        │                                                    │
        ▼                                                    │
  ① Routing ──────► ② Perception ──────► ③ TacticalDecision │  零 LLM
   消息送达            只读世界投影          内置 AI 决策      │  2000 主体
        │                  ▲                                 │
        │                  │ 写事实（唯一入口）                 │
        │            ┌─────┴──────┐                          │
        │            │  SimWorld   │◄───── ④ Impact ─────────┤  一次性落地
        │            │ 事实流(真理) │      决定与影响分离      │
        │            └─────┬──────┘                          │
        │                  │                                 │
        │            ⑤ Decay：tick++，view 失效              │
        │                                                    │
        └────────────────────────────────────────────────────┘
                              ▲
                              │ 每 N tick（战略层）
                    ┌─────────┴─────────┐
                    │ ⑥ StrategicDecision│  LLM ~20 主体
                    │  关系/计划变更      │  调用方绑 LLamaSharp
                    └───────────────────┘
```

**朝会机制**（每 N tick 触发）：

```
SuspendForCouncil()
  ├─ 冻结 WorldView（玩家正在读的快照）
  ├─ 同步启动 AI LLM（~40s，不等玩家）
  └─ 玩家在 UI 决策（~30s）→ PlayerSubmit
                    ↓
        WaitForStrategicCompletionAsync()  （两者并行，等较慢的）
                    ↓
        RunImpact()  玩家动作 + AI 动作同队列一次性落地
                    ↓
        EndCouncil() → RunDecay()  tick+1，view 解冻
```

总耗时 = `max(40s, 30s)` = 40s，而非串行的 70s。

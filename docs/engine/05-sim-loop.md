# 05 · Sim Loop —— 三大系统的耦合点

> 把事件/消息、决策系统、世界状态三块按确定的、可暂停的顺序串起来。

**ADR 编号**：ADR-0012（草案）

---

## 1. 目的

Sim Loop **不是**游戏，也不是"主循环"。它是**编排器（orchestrator）**：

- 它决定每个 tick 里**先做什么、后做什么**
- 它保证三大系统不会偷偷绕过彼此
- 它暴露**枚举式** API，让上层宿主（CLI / Server / Unity）按需挂起 / 慢放 / 注入

---

## 2. 核心不变量

### 2.1 五阶段不可合并

```
Routing → Perception → Decision → Impact → Decay
```

任何相邻阶段**不可合并**。理由：

| 不合并的理由 | 例 |
|---|---|
| Routing 必须先于 Decision | 否则主体看不到"刚收到的新消息" |
| Perception 必须先于 Decision | 决策只看自己感知到的 |
| Decision 必须先于 Impact | 否则"还没决定的事先改了世界" |
| Impact 必须先于 Decay | 否则"过期的事实也算入衰减" |

### 2.2 每个阶段独立稳定排序

```csharp
public static class StableOrder
{
    /// 按 (tick, seq) 字典序升序，HashDictionary 不可信
    public static IEnumerable<T> By<T>(IEnumerable<T> items, Func<T, long> seqOf, Func<T, string> idOf);
}
```

- 同一主体在同一阶段只访问一次
- 同一决议在同一 tick 只入队一次
- `Dictionary<,>` 迭代顺序**不**被信任（README 硬约束 6）

### 2.3 决定 → 影响必须可分离

决策阶段只**收集**动作，影响阶段**统一执行**。这是为了让：

- 决策可被"全部撤销"（一次失败重跑）
- 测试可单独跑决策 / 影响
- UI 可在决定后、影响前弹出"上一回合影响"动作慢放

### 2.4 PRNG 域必须按用途租出

```
阶段              →  PRNG streamName
─────────────────────────────────────
Routing           →  "routing"
Perception        →  "perception"
TacticalDecision  →  "decision-tactical"   （战术层）
StrategicDecision →  "decision-strategic"  （战略层, 每主体独立）
Decay             →  "world"
```

**绝不跨阶段共用流**。战术层与战略层流名分开 —— 即使两者都用内置 AI/PRNG，重放时改一处不影响另一处。

---

## 3. 阶段详解

### 3.1 阶段 ① Routing —— 消息送达

```
EventRouter.PullFor(agent, tick)   ← 从 in-flight 队列取
```

- 引擎**不**写路由规则；调 `IMessageRouting.Decide` / `PullFor`
- `ArrivesAt == tick` 的消息被投影为"已送达"
- 不会发生"决策阶段主体看到尚未路由的消息"

**稳定排序键**：`agentId asc, messageId asc`

### 3.2 阶段 ② Perception —— 主体感知

```
foreach agent in <all agents sorted by id>:
    view = SimWorld.ViewFor(agent, perception)
    yield AgentPerceived(agent, view)
```

- `IPerceptionInterpreter` 是**注入**的（README 硬约束 4）
- 同一 agent 在同一 tick 只能调一次 Interpret
- `view` 写入当 tick 的 `PerceptionLog`，用于决策缓存 key（见 §6）

**稳定排序键**：`agentId asc`

### 3.3 阶段 ③ Tactical Decision —— 战术层决策（每 tick）

```
foreach agent in <agents sorted by id>:
    driver = BuiltinAiDriver.For(agent)        ← 零 LLM, 纯规则
    actions = await driver.DecideAsync(view, decisionCtx, ct)
    ActionQueue.Enqueue(actions)
```

- 战术层**绝不**调 LLM —— 引擎硬约束
- 决策上下文拿 **该主体专属的** `"decision-tactical"` PRNG
- 不修改世界状态，只把动作挂入 `ActionQueue`
- 失败 / 超时 → 战术层极少见（纯规则）；若发生抛 `OperationCanceledException`
- 玩家取消 → 抛 `OperationCanceledException`，战术层动作仍可回滚（未进 Impact）

**稳定排序键**：`agentId asc`

**提前优化**：被感知层标记为"无变化"的 agent 可跳过决策 —— 用 `(tick, viewHash)` 命中 `IDecisionCache` 即视为已决策。

### 3.4 阶段 ④ Impact —— 影响落地

```
foreach action in <ActionQueue sorted by (action.seq, action.id)>:
    try:
        resolver   = IResolutionFactory.Create(action.Schema)
        result    = resolver.Resolve(action, impactCtx)   ← IImpactResolver
        spawned   = result.SpawnedEvents                   ← 新事件
        mutations = result.Mutations                       ← 状态变更
        EventRouter.Submit(spawned)                        ← → MessageIssuedFact
        SimWorld.Append(mutations)                     ← → StateChangedFact
        SimWorld.Append(new ActionResolvedFact{...})   ← → 决议落定
    except ResolutionException:
        SimWorld.Append(new ActionResolvedFact{Succeeded=false, Reason=...})
```

- 每个 `ResolvedAction` 的 `Schema` 对应一个 `IImpactResolver` —— `IResolutionFactory` 注入
- **战术层与战略层的动作统一落地**；引擎不区分动作来源
- 一个 action 失败不影响后续 action
- 决议落定 = append-only（即使 resolver 内部抛异常，事实也会写入"失败")

**稳定排序键**：`(action.seq asc, action.id asc)`

### 3.5 阶段 ⑤ Decay —— 时间推进

```
TickClock.Advance()             ← tick++ 或 gameTime += dt
SimWorld.Advance()          ← 清 _cachedView
// 宿主层可以挂更多衰减（人口 / 资源 / 寿命）
```

**不**在 Decay 阶段写状态变更 —— 衰减由宿主层在自定义阶段（`Phase.AfterDecay`）注入。

### 3.6 阶段 ⑥ Strategic Decision —— 战略层决策（朝会机制）

> **核心场景**：战略游戏（暮城棋局）每 7 天召开朝会。tick **不增加**；**朝会一开始即并行启动 AI 战略 LLM**（不等玩家、不等玩家提交）；玩家可在 UI 上慢慢决策；玩家提交决策后，引擎等所有 AI 完成后才进 Impact 与下一 tick。

#### 3.6.1 朝会的生命周期

```
状态机:
  ┌──────────┐   战略 tick 到来 & IsPlayerSuspended     ┌──────────────┐
  │  Running  │ ──────────────────────────────────────→ │  Suspended   │
  │  (正常推进)│                                         │ (朝会进行中)  │
  └─────▲────┘                                         └──────┬───────┘
        │                                                     │ 玩家提交决策
        │                                                     ▼
        │                                              ┌──────────────┐
        │                                              │ AwaitingAi   │
        │                                              │ (等 AI 完成) │
        │                                              └──────┬───────┘
        │                                                     │ AI 全部完成
        │                                                     ▼
        └──────────────  Impact + AdvanceToTick  ────────── Running
```

**三种状态**：

| 状态 | 引擎行为 |
|---|---|
| `Running` | tick 正常推进，战术层跑 |
| `Suspended` | tick **不增加**；玩家可调 `IDecisionDriver.Choose`；**AI 战略 LLM 已并行启动** |
| `AwaitingAi` | 玩家已提交决策；等待 AI 完成 → 进 Impact → 下一 tick |

#### 3.6.2 关键不变：朝会启动瞬间 = AI LLM 启动

> **进入朝会的同一刻，引擎并行发起所有 AI 战略 LLM 调用**，**不等玩家决策、不等玩家提交**。

理由：
- LLM 调用慢（秒级-分钟级），玩家决策时间是宝贵的"并行时段"
- 玩家通常思考时间比 AI LLM 长（玩家阅读局势、权衡关系）
- **玩家提交决策时，AI 大概率已经跑完** —— 引擎不浪费任何 tick 时间

#### 3.6.2.1 AI 决策 vs 玩家决策的隔离（关键）

> **AI 的决策结果进入 ActionQueue，但**不立即结算**；玩家朝会期间看到的 view 是**朝会开始时拍下的快照**，AI 决策不改变这个快照。**

理由：
- LLM 调用有 latency，期间玩家已经在读 view、做决策
- 如果 AI 决策**立即影响** view（改了关系、动了状态），玩家读到一半突然 UI 跳变 → 反人类
- **朝会期间 view 是只读的冻结快照**

```
朝会启动瞬间:
   1. 引擎对每个主体 (包括玩家) 拍下 ViewSnapshot[tick]
       └─ 此后整个朝会期间 view 永远是这个快照, 不会再变
   2. AI LLM 同步启动 (后台并发, 不阻塞)

朝会进行中:
   玩家读 view  ─→ 永远是 ViewSnapshot[tick] (冻结)
   AI LLM 完成  ─→ ResolvedAction 入 ActionQueue (只是排队)
   玩家提交    ─→ 玩家 ResolvedAction 入 ActionQueue

朝会结束 (Impact 阶段):
   ActionQueue 一次性结算
   SimWorld.Append(...)  → StateChangedFact 写入
   SimWorld.Advance()    → view 失效, 下次读取重算
```

**反例**（被否决的旧写法）：
```
❌ AI LLM 完成 → 立即改 SimWorld.Relations[(帝国, 叛军)] = Hostile
   ↓
   玩家朝会 UI 中"(帝国, 叛军) 关系"的格子突然从"中立"跳成"敌对"
   ↓
   玩家已经在拖鼠标选朝会内容, 看到 UI 跳变会以为自己点错了
```

**正例**（当前约定）：
```
✅ AI LLM 完成 → ActionQueue.Enqueue(RelationChangedAction{帝国, 叛军, 敌对})
   ↓
   view 不变 (玩家朝会期间看到的世界冻结)
   ↓
   朝会结束 → Impact 阶段 → RelationChangedFact 写入世界史
   ↓
   下一 tick 玩家才会看到"关系变成敌对"的效果
```

**对应不变量**：

| 不变量 | 含义 |
|---|---|
| **view 冻结** | 朝会启动瞬间 view = ViewSnapshot[tick]；朝会期间 view **只读、不变** |
| **ActionQueue 隔离** | 朝会期间所有 AI/玩家决策**只入队不执行** |
| **结算时间窗唯一** | 结算 = 朝会结束 → Impact 阶段（一次性）→ 下一 tick |
| **玩家决策也走同队列** | 玩家提交的决策与 AI 决策**同等地位**，统一在 Impact 阶段落地 |

> view 冻结的**实现层细节**（`SimWorld.SnapshotForCouncil` / `_frozenSnapshot`）见 [`04-truth-world-state-system.md` §6.4](./04-truth-world-state-system.md)。

#### 3.6.3 序列协议

```csharp
public interface ISimLoop
{
    /// 正常推进一个 tick
    void Step();

    /// 进入朝会（不增加 tick）—— 同时**立即启动** AI 战略 LLM
    void SuspendForCouncil();

    /// 玩家提交自己的决策 —— 引擎仍等 AI 完成后才进 Impact
    void PlayerSubmit(IReadOnlyList<ResolvedAction> actions);

    /// 等待 AI 完成（通常玩家提交后已就绪；保险用）
    Task WaitForStrategicCompletionAsync(CancellationToken ct);
}
```

**一次朝会的完整序列**：

```csharp
// t = 7 (战略 tick 到来, IStrategicCadence.IsPlayerSuspended(7) = true)

loop.SuspendForCouncil();
//   → 引擎立即进入 Suspended
//   → 引擎**同步**启动 AI 战略 LLM 任务（后台并发, 不等玩家）
//       └─ RunStrategicPhase(7) 在后台跑: 所有非玩家主体并行调 LLamaSharp
//   → 引擎**不阻塞**, 立刻返回
//   → 玩家可以开始决策

// 玩家 UI: 暮城棋局朝会界面, 玩家慢慢决策 (改关系、派战略行动)
//   此时 AI LLM 在后台跑 —— 与玩家决策时间重叠

// 玩家决策提交:
loop.PlayerSubmit(playerActions);
//   → 玩家动作进入 ActionQueue
//   → 引擎检查 AI 状态:
//       ├─ AI 已全部完成 → 立刻进 Impact, AdvanceToTick(8)
//       └─ AI 仍在跑  → 引擎进入 AwaitingAi, 等 AI 完成

// (AwaitingAi 路径) 引擎等 AI:
await loop.WaitForStrategicCompletionAsync(ct);
//   → 所有 AI 战略决策完成
//   → 引擎自动进 Impact 阶段 (玩家 + AI 动作统一落地)
//   → 然后 AdvanceToTick(8)
```

**两种完成路径**：

| 玩家提交时 AI 状态 | 引擎行为 |
|---|---|
| AI 已全部完成 | 立刻进 Impact，0 等待 |
| AI 仍在跑 | 进入 AwaitingAi，等剩余 AI |

#### 3.6.4 AI 并行 LLM 调用

朝会启动时 AI 战略决策**并行执行**（详见 [`03-decision-system.md` §4.3](./03-decision-system.md)）：

```
SuspendForCouncil():
   进入 Suspended 状态
   // 立即启动 AI LLM 任务 (不等玩家, fire-and-forget)
   _aiStrategicTask = Task.Run(() => RunStrategicPhase(tick), ct);
   // ↑ 玩家决策期间 AI 持续进行; 玩家提交时大概率已完成
```

```
RunStrategicPhase(tick):
   candidates = AllAgents.Where(a =>
                  a.LlmCapable &&                   // ← 硬过滤: 2000 主体 → ~20 主体
                  cadence.ShouldRunStrategic(a, view) &&  // 触发条件
                  !a.IsPlayer)                       // 玩家走另一路径
   // 玩家不在 candidates 里 —— 玩家在 UI 线程决策
   await Parallel.ForEachAsync(candidates, async (agent, ct) => {
       var driver = LlamaSharpStrategicDriver.For(agent);
       var actions = await driver.DecideAsync(view, ctx, ct);
       submitter.Submit(actions);
   });
   // 完成后 → 通知引擎 (AwaitingAi 中等待)
```

> **LLamaContext 锁串行化 LLM 调用**；多进程并行由宿主实现。

#### 3.6.5 时间线示例（暮城棋局朝会）

```
t=0   朝会开始
       ├─ 玩家开始思考 (可能 30 秒-5 分钟)
       └─ AI 战略决策并行执行
            ├─ 叛军 LLM 完成 (15 秒)
            ├─ 商会 LLM 完成 (20 秒)
            └─ 帝国 (玩家) 不跑 LLM

t=30秒  玩家提交决策
       ├─ AI 已全部完成 (30 秒足够) → 立刻进 Impact
       └─ (罕见) AI 仍在跑 → 进 AwaitingAi

t=30.1秒  Impact + Decay + t=8
```

**典型情况：玩家决策时间内 AI 已跑完，玩家提交即生效。**

#### 3.6.6 触发条件 = 游戏制作者决定

```csharp
public interface IStrategicCadence
{
    int  StrategicIntervalTicks { get; }        // 例: ticksPerDay * 7
    bool IsPlayerSuspended(Tick tick);          // 暮城棋局: 战略 tick 必挂
    bool ShouldRunStrategic(AgentId a, WorldView v);  // "新事件 ≥ 3 才跑"
}
```

**引擎不替游戏制作者决定"什么时候值得"。** 调用方注入。

### 3.4 阶段 ④ Impact —— 影响落地

```
foreach action in <ActionQueue sorted by (action.seq, action.id)>:
    try:
        resolver   = IResolutionFactory.Create(action.Schema)
        result    = resolver.Resolve(action, impactCtx)   ← IImpactResolver
        spawned   = result.SpawnedEvents                   ← 新事件
        mutations = result.Mutations                       ← 状态变更
        EventRouter.Submit(spawned)                        ← → MessageIssuedFact
        SimWorld.Append(mutations)                     ← → StateChangedFact
        SimWorld.Append(new ActionResolvedFact{...})   ← → 决议落定
    except ResolutionException:
        SimWorld.Append(new ActionResolvedFact{Succeeded=false, Reason=...})
```

- 每个 `ResolvedAction` 的 `Schema` 对应一个 `IImpactResolver` —— `IResolutionFactory` 注入
- 一个 action 失败不影响后续 action
- 决议落定 = append-only（即使 resolver 内部抛异常，事实也会写入"失败")

**稳定排序键**：`(action.seq asc, action.id asc)`

### 3.5 阶段 ⑤ Decay —— 时间推进

```
TickClock.Advance()             ← tick++ 或 gameTime += dt
SimWorld.Advance()          ← 清 _cachedView
// 宿主层可以挂更多衰减（人口 / 资源 / 寿命）
```

**不**在 Decay 阶段写状态变更 —— 衰减由宿主层在自定义阶段（`Phase.AfterDecay`）注入。

---

## 4. 枚举式 API

```csharp
public enum SimPhase
{
    Routing,
    Perception,
    TacticalDecision,    // 每 tick
    Impact,              // 战术动作落地
    StrategicDecision,   // 每 N tick（朝会机制）
    Decay,
}

public enum SimLoopState
{
    Running,             // 正常推进
    Suspended,           // 玩家朝会中, tick 不推进
    AwaitingAi,          // 玩家已提交, 等 AI 完成
}

public interface ISimLoop
{
    /// 同步跑完一个 tick —— 用于 CLI / 回放
    void Step(Tick tick);

    /// 异步 / 流式枚举 —— 用于 Unity 协程 / Server 流
    IAsyncEnumerable<SimStepEvent> StepAsync(Tick tick, CancellationToken ct);

    /// 单阶段跑（调试 / 单测）
    void RunPhase(SimPhase phase, Tick tick);

    // ---- 朝会机制 ----
    SimLoopState State { get; }

    /// 挂起 tick（玩家朝会开始）—— 仅在战略 tick 触发
    void SuspendForCouncil();

    /// 玩家提交自己的决策
    void PlayerSubmit(IReadOnlyList<ResolvedAction> actions);

    /// 等待所有 AI 战略决策完成
    Task WaitForStrategicCompletionAsync(CancellationToken ct);

    /// 朝会结束, 进 Impact 阶段
    Task ResumeAfterCouncilAsync(CancellationToken ct);
}

public abstract class SimStepEvent
{
    public Tick        At    { get; init; }
    public SimPhase    Phase { get; init; }
    public SimLoopState State { get; init; }
}

// 子类型（yield 给上层观察）
public sealed class MessageDelivered  : SimStepEvent { /* ... */ }
public sealed class AgentPerceived    : SimStepEvent { /* ... */ }
public sealed class ActionResolved    : SimStepEvent { /* ... */ }
public sealed class TickAdvanced      : SimStepEvent { /* ... */ }
public sealed class CouncilEntered    : SimStepEvent { State = SimLoopState.Suspended; }
public sealed class CouncilPlayerDone : SimStepEvent { State = SimLoopState.AwaitingAi; }
public sealed class CouncilFinished   : SimStepEvent { State = SimLoopState.Running; }
```

**好处**：Unity 协程可以 `await foreach (var ev in loop.StepAsync())` 逐事件更新 UI；Server 可以订阅相同流做事件流输出。

---

## 5. 回滚 / 失败语义

| 场景 | 行为 |
|---|---|
| 玩家 UI 取消决策阶段 | 抛 `OperationCanceledException`；路由 / 感知已经写入的事实**保留**（路由也是 append-only），决策阶段未写 → 自然回滚 |
| `IImpactResolver` 抛异常 | 该 action 写 `ActionResolvedFact{Succeeded=false}`；其他 action 继续 |
| 阶段内 PRNG 被用尽（不该发生） | `SimRNG` 抛 `RngExhaustedException`，整个 tick 失败 |
| `SimWorld.Append` 写过去 tick | 抛 `SimConfigurationException`；当前 action 标失败 |

**绝不**让一个阶段的失败吞掉其他阶段。

---

## 6. 决策缓存的接入点

```
Perception 阶段末 → (agent, tick, viewHash) 写入 IDecisionCache.PendingDecision
Decision 阶段开始 → 命中 → 跳过；未命中 → 走 IDecisionDriver
Decision 阶段末 → (agent, tick, viewHash) 写入 IDecisionCache.DecidedActions
```

缓存失效的唯一理由是 `viewHash` 变了；这通常意味着新事件到达、或者世界状态投影变更。

**回放确定性保证**：回放时只要 (agent, tick, viewHash) 命中缓存，必然得到原决议。

---

## 7. 与三大系统的接口汇总

```
IMessageRouting   →  Routing
IPerceptionInterpreter →  Perception
IDecisionDriver / IDecisionDriverRegistry → Decision
IImpactResolver / IResolutionFactory → Impact
IActionSubmitter / IDecisionCache → 跨阶段
SimWorld      →  跨阶段（事实流唯一来源）
SimRNG            →  跨阶段（域流租出）
```

全部按 README 硬约束 4 —— **注入式，引擎不提供默认实现**。

---

## 8. 与现有代码的衔接

| 现有文件 | 角色 | 备注 |
|---|---|---|
| `Conditions.cs` | 条件查询 | **已有 `WorldContext` 抽象基类** —— 与本设计的 `SimWorld` 无关，两者并存 |
| `ConditionEvaluator.cs` | 状态查询 | 走既有 `WorldContext` 路径，不受 `SimWorld` 影响 |
| `SimRNG.cs` | PRNG | `SimRngWarmer` 预热 + 域隔离（`routing` / `perception` / `decision-tactical` / `decision-strategic`） |
| `SeedLoader.cs` | 种子 | `SimWorld(worldSeed)` 构造时传入 |
| `IGameDataPaths.cs` | 路径 | 不变 —— 数据装配在更外圈 |

---

## 9. 测试要点

| 测试 | 断言 |
|---|---|
| 阶段顺序错误（先决策再路由） | 抛 `SimLoopOrderException` |
| 同一 agent 两阶段内访问两次 | 抛异常 |
| `ActionQueue` 排序稳定 | 同一输入两次跑 → 同输出 |
| 玩家取消决策 | 路由 / 感知写入保留，决策空 |
| resolver 异常隔离 | 一个 action 失败不影响其他 |
| 决策缓存命中 | 决策阶段不调 LLM |
| 战术层绝不调 LLM | mock LLM, 战术层 tick 内 LLM 计数 = 0 |
| 战略层 tick 未到 | 整 tick LLM 计数 = 0 |
| 战略层触发条件 = false | 候选主体 = 空集, LLM 计数 = 0 |
| 战略层并行 | N 个主体同时调 LLM, 总耗时 < N × 单次 (锁串行化下时间 < N × 单次) |
| **战术层 2000 主体单 tick** | **≤ 150 ms (集成测试, 60 tick 量)** |
| **`IPerceptionViewCache` 命中** | **第二次 Interpret 返回同一 PerceptionView 引用** |
| **`PrimeAgents` PRNG 预热** | **装配后首次 PRNG 调用 ≤ 100 ns** |
| **`RelationKey` 是 `ulong`** | **类型检查, 不接受 `Tuple<>` key** |
| 朝会开始 | `SimLoopState = Suspended`, `CurrentTick` 不变; **AI LLM 同步启动** (不等玩家) |
| 朝会期间玩家决策 | 进入 ActionQueue, 仍 Suspended; AI LLM 在后台并发跑 |
| 朝会结束 (玩家提交时 AI 已完成) | 立刻进 Impact, `CurrentTick++`, 0 等待 |
| 朝会结束 (玩家提交时 AI 未完成) | 进 AwaitingAi, 等剩余 AI, 然后 Impact + Advance |
| **朝会期间 view 冻结** | **AI LLM 完成后 view 哈希必须等于朝会开始时的快照** |
| **朝会期间 ActionQueue 不结算** | **AI 决策只入队不落地, SimWorld.View 哈希不变** |
| **朝会结束才落地** | **Impact 阶段后, SimWorld.Advance(), view 才失效重算** |
| 朝会期间 LLM 锁 | 并行 AI 主体 LLM 调用串行化, 不抛异常 |
| PRNG 流隔离 | decision-tactical 与 decision-strategic 互不影响 |
| 关系 = 敌对触发 RelationDrivenNode | 产出 Attack, 不调 LLM |

---

## 10. 待澄清问题

1. 是否需要"人类玩家在中间插入"？ —— 建议：`Decision` 阶段前预留 `phase.PauseFor(agent)` hook。
2. `Decay` 是否要独立成一个可注入阶段？ —— 建议**是**（`IAdvancePhase` 接口）。
3. 多 sim 实例并行（同一世界多视图）？ —— 留作 v1+；v0 单实例线性推进。

---

## 附 · 五份文档阅读路径

| 你想看…… | 跳到 |
|---|---|
| 全局鸟瞰 | [`01-architecture-overview.md`](./01-architecture-overview.md) |
| 消息怎么流 | [`02-event-message-system.md`](./02-event-message-system.md) |
| 决策怎么来 | [`03-decision-system.md`](./03-decision-system.md) |
| 状态怎么存 | [`04-truth-world-state-system.md`](./04-truth-world-state-system.md) |
| 三者怎么耦合 | 本册 |
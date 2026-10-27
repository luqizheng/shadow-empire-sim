# 05 · Sim Loop —— 三大系统的耦合点

> 把事件/消息、决策系统、世界状态三块按确定的、可暂停的顺序串起来。

**ADR 编号**：ADR-0012（已接受）

---

## 1. 目的

Sim Loop **不是**游戏，也不是"主循环"。它是**编排器（orchestrator）**：

- 它决定每个 tick 里**先做什么、后做什么**
- 它保证三大系统不会偷偷绕过彼此
- 它暴露**分阶段** API（`RunRouting` / `RunPerception` / `RunTacticalDecisionAsync` /
  `RunImpact` / `RunDecay`），让上层调用方按需挂起 / 慢放 / 注入

> 真实的公开面只有一个类：[`ShadowEmpire.Sim/Core/SimLoop.cs`](../../verify/ShadowEmpire.Sim/Core/SimLoop.cs)。
> 本册不重复抄它的签名；需要逐字对照时直接读那个文件。

---

## 2. 核心不变量

### 2.1 六阶段不可合并

```
Routing → Perception → TacticalDecision → Impact → StrategicDecision → Decay
```

对应 `SimPhase` 枚举（`SimLoop.cs`）：`Routing / Perception / TacticalDecision /
Impact / StrategicDecision / Decay` —— **六个，不是五个**。
`StrategicDecision` 是**可选阶段**：它由调用方在朝会状态机里驱动（§3.5），
`StepAsync` 走的无战略层路径不经过它。

任何相邻阶段**不可合并**。理由：

| 不合并的理由 | 例 |
|---|---|
| Routing 必须先于 Decision | 否则主体看不到"刚收到的新消息" |
| Perception 必须先于 Decision | 决策只看自己感知到的 |
| Decision 必须先于 Impact | 否则"还没决定的事先改了世界" |
| Impact 必须先于 Decay | 否则"过期的事实也算入衰减" |
| Impact 必须先于 StrategicDecision | 否则玩家读到的冻结快照会被 AI 决策改掉（§3.5.2.1） |

### 2.2 每个阶段独立稳定排序

引擎里**不存在** `StableOrder` 这类通用排序工具 —— 每个遍历点自己排：

| 遍历点 | 排序键 | 位置 |
|---|---|---|
| Routing / Perception / TacticalDecision 的主体遍历 | `agentId asc` | `AgentRegistry.All()` 返回已排序序列；`RunRouting` / `RunPerception` 用 `SortedDictionary` |
| Impact 动作批次 | `seq asc → agentId asc → schema 序数` | `ImpactPipeline.CompareActions`（`Internal` static，骨架路径由 `SimLoop.RunImpact` 复用） |
| 战略结果入队 | `agentId asc` | `SimLoop.WaitForStrategicCompletionAsync` |

- 同一主体在同一阶段只访问一次
- 同一决议在同一 tick 只入队一次
- `Dictionary<,>` 迭代顺序**不**被信任（README 硬约束 6）

### 2.3 决定 → 影响必须可分离

决策阶段只**收集**动作，影响阶段**统一执行**。这是为了让：

- 决策可被"全部撤销"（一次失败重跑）
- 测试可单独跑决策 / 影响
- UI 可在决定后、影响前弹出"上一回合影响"动作慢放

### 2.4 PRNG 流必须按用途分域

引擎**不替调用方规定流名**。`SimLoop` 的阶段方法里没有任何 `new SimRNG(...)` ——
PRNG 流由调用方按需持有，命名约定见
[`time-and-determinism.md` §3.3](./time-and-determinism.md)。

一种常见的**分域选择**（示例，不是引擎契约）：

```
Routing           →  "routing"
Perception        →  "perception"
TacticalDecision  →  "decision-tactical"   （战术层）
StrategicDecision →  "decision-strategic"  （战略层，每主体独立）
Impact            →  "impact"
```

**绝不跨阶段共用流**。战术层与战略层流名分开 —— 重放时改一处不影响另一处。
主体级流名按 `SimRngWarmer` 的约定是 `agent.<id>.<streamName>`。

---

## 3. 阶段详解

### 3.1 阶段 ① Routing —— 消息送达

```
SimLoop.RunRouting(at):
   foreach agent in registry.All():            // 已按 id 升序
       msgs = EventRouter.Deliver(agent.Id, at)   ← 从在途队列取
```

- 引擎**不**写路由规则：收件人由注入的 `IRoutePlanner.Decide` 裁决（`EventRouter.Send` 内），
  取出由 `EventRouter.Deliver` → `InFlightQueue.Pull` 完成
- `ArrivesAt == at` 的消息被投影为"已送达"
- 不会发生"决策阶段主体看到尚未路由的消息"

**稳定排序键**：`agentId asc`（`RunRouting` 的返回值是 `SortedDictionary<int, IReadOnlyList<MessageEnvelope>>`）

> ⚠️ `EventRouter.PullFor` **不存在**。`EventRouter` 上的取件方法叫 **`Deliver`**；
> `PullFor` 是 `IRoutePlanner` 上的另一个成员（签名多一个 `WorldView` 参数），
> `InFlightQueue` 作为默认实现提供了它。两者别混。

### 3.2 阶段 ② Perception —— 主体感知

```
SimLoop.RunPerception(at, delivered):
   world = _world.View                         // 朝会期间返回冻结快照
   hash  = world.ComputeHash()
   foreach agent in registry.All():
       observed = 去重排序(delivered[agent.Id] 的发件人)
       views[agent.Id] = _perceptionCache.GetOrBuild(agent.Id, at, hash, build)
```

- `IPerceptionViewCache` 是**注入**的（README 硬约束 4），默认实现 `TickScopedViewCache`
- 同一 agent 在同一 tick 只构建一次视图
- 视图不是"事件列表" —— 只有 `EventCount` 与去重排序后的 `ObservedFrom`

**稳定排序键**：`agentId asc`

### 3.3 阶段 ③ TacticalDecision —— 战术层决策（每 tick）

```
SimLoop.RunTacticalDecisionAsync(views, ct):
   foreach (agentId, view) in views:           // SortedDictionary → id 升序
       ct.ThrowIfCancellationRequested()
       driver = _drivers[agentId]
       actions = await driver.DecideAsync(view, ct)     ← 注意：没有 decisionCtx
       _submitter.SubmitRange(actions)
```

- 战术层**绝不**调 LLM —— 引擎硬约束
- `IAiDriver.DecideAsync` 的签名就是 **`(PerceptionView view, CancellationToken ct)`**
  （`IAiDriver.cs`）—— **没有 `decisionCtx` / `DecisionContext` 参数**，
  决策只能拿到只读视图这一个输入
- 不修改世界状态，只把动作挂进 `ActionSubmitter` 队列
- 取消 → 抛 `OperationCanceledException`，已投递 / 已感知的事实保留（append-only）

**稳定排序键**：`agentId asc`

**提前优化**：命中 `(tick, viewHash)` 缓存即可视为已决策 —— 由调用方自己的
`IDecisionCache` 实现承担，引擎编排代码里没有这一步。

### 3.4 阶段 ④ Impact —— 影响落地

```
SimLoop.RunImpact():
   actions = _submitter.DrainForImpact()
   若注入了 ImpactPipeline:
       facts = _impact.ResolveBatch(actions).Facts      ← 生产路径
   否则（骨架记账路径）:
       按 ImpactPipeline.CompareActions 排序 → 逐条 ActionResolvedFact(succeeded=true)

ImpactPipeline.ResolveBatch(actions) 的内部三步:
   1. 翻译    impact  = IActionTranslator.Translate(action, view)   // null = 不需结算
   2. 解析目标 target = ITargetLookup.Get(agentId)
   3. 裁决    result  = IImpactResolver.ApplyImpact(target, impact)
   成功 → ActionResolvedFact(succeeded=true) + StateChangedFact
   失败 → ActionResolvedFact(succeeded=false, reason=...)        ← 异常也被吃掉
```

- **没有 `IResolutionFactory`**。那个类型已随自治主体重构迁出引擎（2026-09）；
  引擎侧的等价物是 `ImpactPipeline` 里的 `IActionTranslator`（`ImpactPipeline.cs`）
- **战术层与战略层与玩家动作统一落地**；引擎不区分动作来源
- 一个 action 失败（翻译抛错 / 目标不存在 / resolver 抛错 / resolver 返回 null）
  **不影响后续 action**
- 决议落定 = append-only（失败也写事实）

**稳定排序键**：`(seq asc, agentId asc, schema 序数)` —— `ImpactPipeline.CompareActions`

### 3.5 阶段 ⑤ Strategic Decision —— 战略层决策（朝会机制）


> **核心场景**：朝会制策略游戏每 7 天召开一次朝会。tick **不增加**；**朝会一开始即并行启动 AI 战略 LLM**（不等玩家、不等玩家提交）；玩家可在 UI 上慢慢决策；玩家提交决策后，引擎等所有 AI 完成后才进 Impact 与下一 tick。

#### 3.5.1 朝会的生命周期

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
| `Suspended` | tick **不增加**；玩家可调 `SimLoop.PlayerSubmit`；**AI 战略 LLM 已并行启动** |
| `AwaitingAi` | 玩家已提交决策；等待 AI 完成 → 进 Impact → 下一 tick |

**非法转移一律抛错**（硬约束 5）：`SuspendForCouncil` 只在 `Running`、
`PlayerSubmit` 只在 `Suspended`、`StepAsync` 只在 `Running` ——
违反时抛 **`SimConfigurationException`**（不是 `SimLoopOrderException`，那个类型不存在）。

#### 3.5.2 关键不变：朝会启动瞬间 = AI LLM 启动

> **进入朝会的同一刻，引擎并行发起所有 AI 战略 LLM 调用**，**不等玩家决策、不等玩家提交**。

理由：
- LLM 调用慢（秒级-分钟级），玩家决策时间是宝贵的"并行时段"
- 玩家通常思考时间比 AI LLM 长（玩家阅读局势、权衡关系）
- **玩家提交决策时，AI 大概率已经跑完** —— 引擎不浪费任何 tick 时间

#### 3.5.2.1 AI 决策 vs 玩家决策的隔离（关键）

> **AI 的决策结果进入 ActionSubmitter 队列，但**不立即结算**；玩家朝会期间看到的 view 是**朝会开始时拍下的快照**，AI 决策不改变这个快照。**

理由：
- LLM 调用有 latency，期间玩家已经在读 view、做决策
- 如果 AI 决策**立即影响** view（改了关系、动了状态），玩家读到一半突然 UI 跳变 → 反人类
- **朝会期间 view 是只读的冻结快照**

```
朝会启动瞬间:
   1. SimWorld.SnapshotForCouncil()   ← 拍下冻结 view (此后不再变)
   2. AI LLM 同步启动 (不等玩家, 见 §3.5.4)

朝会进行中:
   玩家读 view  ─→ 永远是冻结快照
   AI LLM 完成  ─→ ResolvedAction 进 _strategicTask 的返回值 (只是排队)
   玩家提交    ─→ PlayerSubmit → 玩家 ResolvedAction 进 ActionSubmitter 队列

朝会结束 (Impact 阶段):
   WaitForStrategicCompletionAsync → AI 动作按 agentId 升序 SubmitRange
   RunImpact() 一次性结算
   SimWorld.Append(...)  → ActionResolvedFact / StateChangedFact 写入
   SimWorld.EndCouncil() → 解冻 view, **不推进 tick**
   SimWorld.Advance()    → 推进 tick, 下次读取重算
```

**反例**（被否决的旧写法）：
```
❌ AI LLM 完成 → 立即改 world.Relation(A, B) = hostile
   ↓
   玩家朝会 UI 中"(A, B) 关系"的格子突然从"中立"跳成"敌对"
   ↓
   玩家已经在拖鼠标选朝会内容, 看到 UI 跳变会以为自己点错了
```

**正例**（当前约定）：
```
✅ AI LLM 完成 → ResolvedAction{ Schema="relation.set", Payload="{...}" } 进队列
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
| **view 冻结** | 朝会启动瞬间 view = `SimWorld.SnapshotForCouncil()`；朝会期间 view **只读、不变** |
| **队列隔离** | 朝会期间所有 AI/玩家决策**只入队不执行** |
| **结算时间窗唯一** | 结算 = 朝会结束 → Impact 阶段（一次性）→ 下一 tick |
| **玩家决策也走同队列** | 玩家提交的决策与 AI 决策**同等地位**，统一在 Impact 阶段落地 |

> view 冻结的**实现层细节**（`SimWorld.SnapshotForCouncil` / `_frozenSnapshot`）
> 见 [`04-truth-world-state-system.md` §7](./04-truth-world-state-system.md)。

#### 3.5.3 序列协议

> **命名留痕**：本节早期版本描述过一个 `ISimLoop` 接口（`Step()` / `SuspendForCouncil()`
> / `PlayerSubmit()` / `WaitForStrategicCompletionAsync()` 四方法）。
> **`ISimLoop` 从未进入引擎** —— 朝会状态机是 `sealed class SimLoop` 上的具体方法，
> 不是接口。需要另写一个编排器时，请在引擎外自己定义接口，不要指望引擎提供。
>
> 引擎侧真实签名（`SimLoop.cs`）：

```csharp
public sealed class SimLoop
{
    public SimLoopState State => _state;
    public int         CurrentTick => _world.CurrentTick;

    // 朝会相关 —— 这四个就是 §3.5 的全部公开面
    public void SuspendForCouncil(CancellationToken ct = default);
    public void PlayerSubmit(IReadOnlyList<ResolvedAction> actions);
    public Task<bool> WaitForStrategicCompletionAsync(CancellationToken ct);

    // 阶段
    public IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> RunRouting(int at);
    public IReadOnlyDictionary<int, PerceptionView> RunPerception(int at, delivered);
    public Task<int> RunTacticalDecisionAsync(views, CancellationToken ct);
    public IReadOnlyList<ActionResolvedFact> RunImpact();
    public void RunDecay();

    // 无战略层的完整 tick
    public Task<int> StepAsync(CancellationToken ct = default);
}
```

> `SimPhase` / `SimLoopState` 两个枚举也声明在同一个文件里（§4）。
> 完整构造签名见 [`SimLoop.cs`](../../verify/ShadowEmpire.Sim/Core/SimLoop.cs)。

**一次朝会的完整序列**：

```csharp
// t = 7 (战略 tick 到来, cadence.IsStrategicTick(7) && cadence.IsPlayerSuspended(7))

loop.SuspendForCouncil(ct);
//   → SimWorld.SnapshotForCouncil() 冻结 view；状态置 Suspended
//   → 引擎**同步**调用一次 IStrategicScheduler.RunAsync(candidates, world, ct)
//       └─ 返回 Task 存进 _strategicTask；实现方在内部决定并发方式
//   → 引擎**不 await**, 立刻返回
//   → 玩家可以开始决策

// 玩家 UI: 朝会界面, 玩家慢慢决策 (改关系、派战略行动)
//   此时 AI LLM 在跑 —— 与玩家决策时间重叠

// 玩家决策提交:
loop.PlayerSubmit(playerActions);
//   → 玩家动作 SubmitRange 进同一队列
//   → 状态置 AwaitingAi（无论 AI 是否已跑完）

// 等 AI:
bool anyAi = await loop.WaitForStrategicCompletionAsync(ct);
//   → 已有结果时立刻返回（0 等待），否则等剩余 AI
//   → AI 动作按 agentId 升序 SubmitRange 进同一队列
//   → 调用方接着: RunImpact(); SimWorld.EndCouncil(); RunDecay();
```

**两种完成路径**：

| 玩家提交时 AI 状态 | 引擎行为 |
|---|---|
| AI 已全部完成 | `WaitForStrategicCompletionAsync` 立刻返回，0 等待 |
| AI 仍在跑 | 进入 `AwaitingAi`，等剩余 AI |

#### 3.5.4 AI 并行 LLM 调用

朝会启动时 AI 战略决策**并行执行**（详见 [`03-decision-system.md` §4.3](./03-decision-system.md)）。
**引擎侧的真实写法**（`SimLoop.SuspendForCouncil`，逐行对应 `SimLoop.cs`）：

```
SuspendForCouncil(ct):
   1. 若 _state != Running → throw SimConfigurationException
   2. _world.SnapshotForCouncil()            // 冻结 view（朝会期间 tick 不增加）
   3. _state = Suspended
   4. 若 _strategic == null → return        // 无战略层的游戏到此为止
   5. view = _world.View
      candidates = registry.LlmCandidates()          // 引擎硬过滤（玩家已排除）
                     .Where(a => cadence.ShouldRunStrategic(a.Id, view))
      若 candidates.Count == 0 → return
   6. _strategicTask = _strategic.RunAsync(candidates, _world, ct)
```

> **⚠ 第 6 步刻意不包 `Task.Run`。**
> `SimLoop.cs` 的原注释写得很直白：「不包 `Task.Run` —— 那样会引入竞态
> （"同步启动"的语义要求调用返回时 `RunAsync` 已经被调用过一次）」。
> **并发的决定权在 `IStrategicScheduler` 实现方手里**，不在引擎的编排代码里。
> 本节早期版本写的 `Task.Run(() => RunStrategicPhase(tick), ct)` **与代码不符，已删除** ——
> 照它写就会引入上面那条竞态。

**`IStrategicScheduler.RunAsync` 的实现侧骨架**（调用方代码，**不在引擎里**）：

```
IStrategicScheduler.RunAsync(candidates, world, ct):
   return Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>>.Run(
       async () => {
           // world 是 SimWorld —— 战略层本来就要看全局，不是 PerceptionView
           await Parallel.ForEachAsync(candidates, async (agent, ct2) => {
               var view = /* 战略层自建的提示视图 */;
               var actions = await _driverFor(agent)
                   .DecideAsync(view, ct2);          // ← 只有 (view, ct)，没有 ctx
               result[agent.Id] = actions;
           });
           return result;
       }, ct);

> 实现方负责并发/锁（LLM 上下文非线程安全 → 引擎内串行化）；多进程并行由调用方实现。
> 引擎只保证："RunAsync 在 SuspendForCouncil 返回前已被调用过一次"。
```

> **`LlmStrategicDriver` 这个类不存在。** 引擎侧的战略层基类是
> `LlmDecisionDriverBase`（`IAiDriver.cs`，抽象方法由调用方实现），
> 但**它不经过 `IStrategicScheduler` 的自动调度** —— 引擎没有内置任何 LLM 驱动。
> 调用方要么在 `IStrategicScheduler.RunAsync` 里自己调 LLM，要么在 `IAiDriver`
> 派生类里调（`03-decision-system.md` §3.4 明确：降级与编排策略由调用方决定）。

#### 3.5.5 时间线示例（一次朝会）

```
t=0   朝会开始 (tick 不增加)
       ├─ 玩家开始思考 (可能 30 秒-5 分钟)
       └─ AI 战略决策并行执行
            ├─ 主体甲 LLM 完成 (15 秒)
            ├─ 主体乙 LLM 完成 (20 秒)
            └─ 玩家主体 不跑 LLM

t=30秒  玩家 PlayerSubmit
       ├─ AI 已全部完成 → WaitForStrategicCompletionAsync 立刻返回，0 等待
       └─ (罕见) AI 仍在跑 → AwaitingAi，等剩余 AI

t=30.1秒  RunImpact → EndCouncil → RunDecay → tick 前进
```

**典型情况：玩家决策时间内 AI 已跑完，玩家提交即生效。**

#### 3.5.6 触发条件 = 游戏制作者决定

```csharp
public interface IStrategicCadence
{
    int  StrategicIntervalTicks { get; }              // 例: ticksPerWeek
    bool IsPlayerSuspended(int tick);                 // 战略 tick 必挂
    bool ShouldRunStrategic(int agentId, WorldView view);  // "新事件 ≥ 3 才跑"
    bool IsStrategicTick(int tick);                   // 默认接口方法 —— C# 9 必须显式转发
}
```

**引擎不替游戏制作者决定"什么时候值得"。** 调用方注入。

> ⚠️ `IStrategicTrigger` / `ILlmStrategicTrigger` **不存在** ——
> "间隔"与"触发条件"合并在 `IStrategicCadence` 这一个接口里。
> `IsStrategicTick` 在 `LangVersion=9` 下不会被实现类继承，
> 必须显式转发，否则调用即 `MissingMethodException`（详见
> [`03-decision-system.md` §4.2.1](./03-decision-system.md)）。

### 3.6 阶段 ⑥ Decay —— 时间推进

```
SimLoop.RunDecay():
   _world.Advance()                                  ← 推进 tick（唯一失效点）
   _perceptionCache.InvalidateTick(_world.CurrentTick)
   _router.BeginTick(_world.CurrentTick)             ← EventRouter 重置 msg seq
   _submitter.BeginTick(_world.CurrentTick)          ← ActionSubmitter 重置 action seq
```

- `RunDecay` 是引擎里**唯一**调 `InvalidateTick` 的地方
- **不**在 Decay 阶段写状态变更；`SimPhase` 里没有 `AfterDecay` 这样的扩展位
- **不**存在 `TickClock` 类型。tick 推进只有一条路：`SimWorld.Advance()`

---

## 4. 阶段枚举与公开面

引擎侧只有**两个枚举**（都在 `SimLoop.cs` 里）：

```csharp
public enum SimPhase
{
    Routing = 0,           // 每 tick
    Perception = 1,        // 每 tick
    TacticalDecision = 2,  // 每 tick，零 LLM
    Impact = 3,            // 战术 + 战略 + 玩家动作统一落地
    StrategicDecision = 4, // 每 N tick（朝会机制，见 §3.5）
    Decay = 5,             // 推进 tick
}

public enum SimLoopState
{
    Running = 0,       // 正常推进
    Suspended = 1,     // 玩家朝会中, tick 不推进
    AwaitingAi = 2,    // 玩家已提交, 等 AI 完成
}
```

> **命名留痕（两个 API 家族从未进入引擎）**：
>
> | 草案条目 | 现状 |
> |---|---|
> | `ISimLoop` 接口 | **不存在**。朝会状态机是 `sealed class SimLoop` 的具体方法 |
> | `IAsyncEnumerable<SimStepEvent> StepAsync(...)` 流式枚举 | **不存在**。`SimLoop.StepAsync` 返回 `Task<int>`（提交的动作数） |
> | `SimStepEvent` 及其子类 `MessageDelivered` / `AgentPerceived` / `ActionResolved` / `TickAdvanced` / `CouncilEntered` / `CouncilPlayerDone` / `CouncilFinished` | **全部不存在** |
> | `void RunPhase(SimPhase phase, Tick tick)` | **不存在**。每个阶段各有具名公开方法（见 §3.5.3） |
> | `Task ResumeAfterCouncilAsync(CancellationToken ct)` | **不存在**。解冻是 `SimWorld.EndCouncil()`，引擎不代跑 |
>
> **要逐事件观察 tick？引擎不提供事件流。** 每个阶段方法都有返回值
> （`RunRouting` 返回 `id → envelopes`、`RunPerception` 返回 `id → view`、
> `RunImpact` 返回 `ActionResolvedFact[]`），调用方在自己那一层订阅即可。
>
> 完整公开面见 [`ShadowEmpire.Sim/Core/SimLoop.cs`](../../verify/ShadowEmpire.Sim/Core/SimLoop.cs)
> 或本册 §3.5.3 的签名摘要。

---

## 5. 回滚 / 失败语义

| 场景 | 行为 |
|---|---|
| 玩家 UI 取消决策阶段 | 抛 `OperationCanceledException`；路由 / 感知已经写入的事实**保留**（路由也是 append-only），决策阶段未写 → 自然回滚 |
| `IActionTranslator` / `IImpactResolver` 抛异常 | 该 action 写 `ActionResolvedFact{Succeeded=false, Reason=...}`；其他 action 继续（`ImpactPipeline.ResolveBatch` 内的 try/catch） |
| resolver 返回 `null` 或目标查不到 | 该 action 标 `succeeded=false`；其他 action 继续 |
| `SimWorld.Append` 写过去 tick / id 重复 | 抛 `SimConfigurationException`（`SimWorld.Append` 的三条硬校验，见 `04` §5.1） |
| 非法状态转移（`SuspendForCouncil` 已在 `Suspended`） | 抛 `SimConfigurationException` |

> **`RngExhaustedException` 不存在。** `SimRNG` 是 sfc32，没有"流用尽"这回事 ——
> 构造时从 `(worldSeed, streamName)` 派生出一个无限序列。
> 真正的失败模式是**派生参数非法**（如 `MessageId.NewId` 的 `seq` 越界），那抛 `SimConfigurationException`。

**绝不**让一个阶段的失败吞掉其他阶段。

---

## 6. 决策缓存的接入点

`IDecisionCache` 是**引擎提供的可选组件**（`DecisionCaches.cs`），
但 `SimLoop` 的编排代码**不调它** —— 阶段方法里没有缓存查询这一步。
缓存的接入点在调用方那一层：

```
调用方在 Perception 与 TacticalDecision 之间:
   key = DecisionCacheKeys.Build(worldSeed, agentId, tick, viewHash, sysPrompt, usrPrompt)
   命中 → 复用缓存里的 ResolvedAction（跳过 LLM）
   未命中 → driver.DecideAsync(view, ct) → cache.Put(key, actions)
```

缓存失效的唯一理由是 `viewHash` 变了；这通常意味着新事件到达、或者世界状态投影变更。

**回放确定性保证**：回放时只要 (agent, tick, viewHash) 命中缓存，必然得到原决议。
详见 [`03-decision-system.md` §6.1](./03-decision-system.md)。

---

## 7. 与三大系统的接口汇总

```
IRoutePlanner / IMessageRouting    →  Routing（选收件人 / 选渠道）
IPerceptionViewCache               →  Perception（视图构建与失效）
IAiDriver                          →  TacticalDecision
IStrategicCadence                  →  战略 tick 是否到期 / 挂起 / 触发
IStrategicScheduler                →  StrategicDecision（接缝；可为 null）
IActionTranslator / IImpactResolver / ITargetLookup → Impact
IActionSubmitter / IDecisionCache  →  跨阶段
SimWorld                           →  跨阶段（事实流唯一来源）
SimRNG                             →  跨阶段（域流租出）
```

全部按 README 硬约束 4 —— **注入式，引擎不提供默认实现**。

> **`IPerceptionInterpreter` / `IDecisionDriver` / `IDecisionDriverRegistry` /
> `IResolutionFactory` 均不存在**：
> 事件解读与动作翻译已随自治主体重构迁出引擎（2026-09），
> 决策驱动接口的真实名字是 `IAiDriver`（注册表是 `AgentRegistry`，不是 `IDecisionDriverRegistry`）。

---

## 8. 与现有代码的衔接

| 现有文件 | 角色 | 备注 |
|---|---|---|
| `SimLoop.cs` | **本册描述的对象** | `SimPhase` / `SimLoopState` / `IStrategicCadence` / `IStrategicScheduler` / `SimLoop` |
| `Conditions.cs` | 条件查询 | **已有 `WorldContext` 抽象基类** —— 与 `SimWorld` 无关，两者并存 |
| `ConditionEvaluator.cs` | 状态查询 | 走既有 `WorldContext` 路径，不受 `SimWorld` 影响 |
| `SimRNG.cs` | PRNG | `SimRngWarmer` 预热 + 分域（`agent.<id>.<streamName>`；流名由调用方定，demo 选了 5 个） |
| `SeedLoader.cs` | 种子 | `SimWorld(worldSeed)` 构造时传入 |
| `IGameDataPaths.cs` | 路径 | 数据装配在更外圈 |

---

## 9. 测试要点

| 测试 | 断言 |
|---|---|
| 阶段顺序错误（`SuspendForCouncil` 已在 `Suspended`） | 抛 **`SimConfigurationException`**（不是 `SimLoopOrderException` —— 该类型不存在） |
| 同一 agent 两阶段内访问两次 | 抛异常 |
| `ActionSubmitter` 排序稳定 | 同一输入两次跑 → 同输出（`ImpactPipeline.CompareActions`） |
| 玩家取消决策 | 路由 / 感知写入保留，决策空 |
| resolver 异常隔离 | 一个 action 失败不影响其他 |
| 决策缓存命中 | 决策阶段不调 LLM |
| 战术层绝不调 LLM | mock LLM, 战术层 tick 内 LLM 计数 = 0 |
| 战略层 tick 未到 | 整 tick LLM 计数 = 0 |
| 战略层触发条件 = false | 候选主体 = 空集, LLM 计数 = 0 |
| 战略层并行 | N 个主体同时调 LLM, 总耗时 < N × 单次 (锁串行化下时间 < N × 单次) |
| **战术层 2000 主体单 tick** | **≤ 150 ms (集成测试, 60 tick 量)** |
| **`IPerceptionViewCache` 命中** | **第二次 `GetOrBuild` 不再执行 `build` 委托** |
| **`SimRngWarmer.PrimeAll` PRNG 预热** | **装配后首次 PRNG 访问不再有冷启动 spike；重复 `PrimeAll` 返回 0（幂等）** |
| **`RelationKey` 是 `ulong`** | **类型检查, 不接受 `Tuple<>` key** |
| 朝会开始 | `SimLoopState = Suspended`, `CurrentTick` 不变; **`IStrategicScheduler.RunAsync` 在返回前已被调用一次**（不等玩家） |
| 朝会期间玩家决策 | 进入 `ActionSubmitter` 队列, 仍 Suspended; AI LLM 并行跑 |
| 朝会结束 (玩家提交时 AI 已完成) | `WaitForStrategicCompletionAsync` 立刻返回, 0 等待 |
| 朝会结束 (玩家提交时 AI 未完成) | 进 AwaitingAi, 等剩余 AI, 然后 Impact + Advance |
| **朝会期间 view 冻结** | **AI LLM 完成后 view 哈希必须等于朝会开始时的快照** |
| **朝会期间队列不结算** | **AI 决策只入队不落地, SimWorld.View 哈希不变** |
| **朝会结束才落地** | **Impact 阶段后, SimWorld.Advance(), view 才失效重算** |
| 朝会期间 LLM 锁 | 并行 AI 主体 LLM 调用串行化, 不抛异常 |
| PRNG 流隔离 | decision-tactical 与 decision-strategic 互不影响 |
| 关系 = 敌对触发 RelationDrivenNode | 产出 Attack, 不调 LLM |

---

## 10. 待澄清问题

1. 是否需要"人类玩家在中间插入"？ —— **已由朝会状态机覆盖**：
   `SuspendForCouncil` / `PlayerSubmit` 就是那个暂停点。`phase.PauseFor(agent)` 这样的
   逐主体 hook **不存在**，也不需要 —— 玩家主体根本不进 `LlmCandidates()`。
2. `Decay` 是否要独立成一个可注入阶段？ —— **当前不可注入**：
   `RunDecay` 是 `SimLoop` 上的具体方法，调用方要挂衰减只能在
   `IImpactResolver` 的返回值里表达。`IAdvancePhase` 接口**不存在**。
3. 多 sim 实例并行（同一世界多视图）？ —— 留作以后；当前 `SimWorld` 是单实例线性推进。

---

## 附 · 五份文档阅读路径

| 你想看…… | 跳到 |
|---|---|
| 全局鸟瞰 | [`01-architecture-overview.md`](./01-architecture-overview.md) |
| 消息怎么流 | [`02-event-message-system.md`](./02-event-message-system.md) |
| 决策怎么来 | [`03-decision-system.md`](./03-decision-system.md) |
| 状态怎么存 | [`04-truth-world-state-system.md`](./04-truth-world-state-system.md) |
| 三者怎么耦合 | 本册 |
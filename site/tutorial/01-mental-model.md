---
title: 第 1 课 · 三大系统与六阶段循环
---

# 第 1 课 · 三大系统与六阶段循环

## 一张图记住整个引擎

```text
        ┌──────────────────── 每个 tick ────────────────────┐
        │                                                     │
        ▼                                                     │
  ① Routing ──────► ② Perception ──────► ③ TacticalDecision │  零 LLM
   消息送达            只读世界投影           内置 AI 决策      │  2000 主体
        │                  ▲                                  │
        │                  │ 写事实（唯一入口）                 │
        │            ┌─────┴──────┐                           │
        │            │  SimWorld  │◄───── ④ Impact ──────────┤  一次性落地
        │            │ 事实流(真理) │     决定与影响分离       │
        │            └─────┬──────┘                           │
        │                  │                                  │
        │            ⑤ Decay：tick++，view 失效              │
        │                                                     │
        └─────────────────────────────────────────────────────┘
                              ▲
                              │ 每 N tick（战略层）
                    ┌─────────┴─────────┐
                    │ ⑥ StrategicDecision│  LLM ~20 主体
                    │  关系/计划变更      │  调用方绑 LLamaSharp
                    └───────────────────┘
```

## 三个系统，各管一件事

| 系统 | 代表类型 | **唯一职责** | **绝不做**的事 |
| --- | --- | --- | --- |
| **世界状态** | `SimWorld` | 持有「发生过什么」和「正在存在什么」，提供只读视图 + 唯一写入口 | 自己跑决策、自己派发消息、自己消耗 PRNG |
| **事件/消息** | `EventEngine` · `MessageBus` · `EventRouter` | 让在途事件按规则到达目标主体 | 改变世界状态（`QueueId → 状态投影` 除外）、自身决策 |
| **决策** | `IAiDriver` · `BuiltinAiDriver` | 给定主体 + 世界视图 → 产出 `Action` | 偷改世界状态、越过路由直接调其他主体 |

三者**唯一的耦合点是 Sim Loop**。这一点值得反复强调：

::: warning 这不是风格偏好，是可测试性的前提
「事件系统不许改世界状态」这条纪律换来的是：你可以在完全不启动决策层的情况下，测试事件与消息的完整传播链路。引擎测试里大量用例就是这么干的——`PerceptionDecisionBridgeTests` 从头到尾没有构造任何 `IAiDriver`。

同理，「决策层不许偷改世界状态」意味着任何一个主体的决策都可以被单独重放、单独断言，而不会污染其他主体的推理。
:::

## 两个入口，两种节奏

引擎实际上有**两条独立的推进链路**，很多新手会把它们混在一起：

| | 轻量链路（`PerceptionDecisionLoop`） | 完整链路（`SimLoop`） |
| --- | --- | --- |
| 入口类 | `PerceptionDecisionLoop(engine, bus)` | `SimLoop(world, router, registry, submitter, cache, cadence, scheduler, drivers, impact)` |
| 装配量 | 2 个对象 | 8～9 个对象 + 3 个接缝 |
| 每 tick 做什么 | 到期计划落地 → 消息送达 → 各主体起意 | 六阶段 |
| 适用 | 原型验证、小规模模拟、demo | 需要战略层 / 朝会 / LLM 的正式玩法 |
| 结算 | 你自己接 `OnEventOccurred` | `RunImpact()` + `RunDecay()` |

`verify/ShadowEmpire.Demo.CoalHill` 用的是**轻量链路**——因为它要演的是「消息怎么走、谁先知道」，不需要六阶段。本教程的 [第 2 课](/tutorial/02-first-assembly) 也用它起步。

## 六阶段，逐个讲

```csharp
public async Task<int> StepAsync(CancellationToken ct = default)
```

内部按顺序跑 ①②③④⑥；⑤ 由朝会状态机承载。

### ① Routing — 路由

```csharp
public IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> RunRouting(int at)
```

遍历注册表里所有主体（**已按 agentId 升序**），调 `EventRouter.Deliver(agentId, at)`，非空的塞进 `SortedDictionary`。用 `SortedDictionary` 而不是 `Dictionary` 是刻意的——它让遍历序天然稳定，不需要事后排序。

### ② Perception — 感知

```csharp
public IReadOnlyDictionary<int, PerceptionView> RunPerception(
    int at, IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> delivered)
```

取 `_world.View`（朝会期就是冻结快照），`ComputeHash()`，从收到的消息里抽出发件人列表（`SortedSet<int>`，去重 + 升序），然后通过 `_perceptionCache.GetOrBuild(ownerId, at, hash, …)` 构造 `PerceptionView`。

`PerceptionView` 是 **`readonly struct`**——2000 个主体每 tick 各持一份，不能让它变成堆分配。

### ③ TacticalDecision — 战术决策

```csharp
public async Task<int> RunTacticalDecisionAsync(
    IReadOnlyDictionary<int, PerceptionView> views, CancellationToken ct)
```

按 `views`（`SortedDictionary` 序 = agentId 升序）逐个调 `driver.DecideAsync(view, ct)`，结果 `SubmitRange(actions)` 全部入队。返回提交总数。

::: tip 没注册 driver 的主体会被静默跳过
`SimLoop.cs:206` 对没有 driver 的 agent 直接 `continue`。如果你装配时漏了一个，会看到世界「什么都不发生」而不是报错。这是当前实现的一个坑，见 [第 12 课](/tutorial/12-pitfalls)。
:::

### ④ Impact — 影响

```csharp
public IReadOnlyList<ActionResolvedFact> RunImpact()
```

先把队列 `DrainForImpact()` 一次性取走（快照 + 清空），然后交给 `ImpactPipeline.ResolveBatch(actions)`。

**「决定与影响分离」是这个阶段存在的全部理由**：如果每个主体决策完立刻结算世界，后决策的主体就会看到被前一个主体改变过的世界，而它本不该知道。分两阶段之后，同一批动作全部基于**同一个 `WorldView` 快照**（`ImpactPipeline` 在批次开始时取一次，:147）。

::: danger 如果没注入 `ImpactPipeline`
`RunImpact` 会走一条「骨架记账路径」，把所有动作标成 `succeeded = true, reason = null`（`SimLoop.cs:242-256`）。**这会掩盖「忘了注入 ImpactPipeline」这个装配错误**——你看到的世界史上全是成功。写代码时不要依赖这条路径。
:::

### ⑤ StrategicDecision — 战略决策

它没有独立方法，因为它的语义不是「每 tick 跑一下」，而是「**每 N tick 开一次会，会上要等很久**」。由朝会状态机承载：

```text
Running ──SuspendForCouncil()──▶ Suspended ──PlayerSubmit()──▶ AwaitingAi
                                                                  │
                                                    WaitForStrategicCompletionAsync()
                                                                  ▼
                                                   RunImpact() → EndCouncil() → RunDecay()
```

**总耗时 = max(AI 的 40 秒, 玩家的 30 秒) = 40 秒**，而不是串行的 70 秒。

```csharp
public void SuspendForCouncil(CancellationToken ct = default)   // 同步发起，不等
public void PlayerSubmit(IReadOnlyList<ResolvedAction> actions)   // 玩家提交
public async Task<bool> WaitForStrategicCompletionAsync(CancellationToken ct)  // 等 AI
public void RunDecay()
```

### ⑥ Decay — 衰变

```csharp
public void RunDecay()
```

```csharp
_world.Advance();                                  // tick++ 且 view 缓存失效
_perceptionCache.InvalidateTick(_world.CurrentTick);
_router.BeginTick(_world.CurrentTick);
_submitter.BeginTick(_world.CurrentTick);
```

**这是整个引擎唯一让 `tick++` 和 view 失效的地方。** 别在别处调。

::: danger 两个当前实现的结构性缺口
1. `WaitForStrategicCompletionAsync` **不把状态复位为 `Running`**——`SimLoop` 一个实例只能开一次朝会，之后所有 `StepAsync` / `SuspendForCouncil` 都会抛错。
2. `SimLoop` **从不调用 `_world.EndCouncil()`**——解冻是调用方的责任。你不调，view 会永远停在冻结快照上。

这两条不是设计，是当前代码的现状。写上层循环时请显式处理，见 [第 9 课](/tutorial/09-seams-checklist)。
:::

## 朝会里的 view 冻结

`SimWorld` 上只有四个相关成员：

```csharp
public WorldView View { get; }                 // 有冻结快照就返回快照，否则返回派生视图
public WorldView SnapshotForCouncil()          // 拍快照并冻结
public bool IsCouncilFrozen => _frozenSnapshot != null;
public void EndCouncil()                       // 清快照、清 view 缓存。【不推进 tick】
```

不变量：**`Append` 不触发 view 重算**，view 只在 `Advance()` 时失效。所以朝会期间 AI 往世界里写事实，玩家读到的仍是**他刚才看到的那一版**。玩家可以看着屏幕想十分钟，期间世界史已经变了，但他的界面不会自己刷新——这是刻意的。

## 本课小测

1. 「决定与影响分离」如果不做，会出现什么 bug？
2. 为什么 `SimLoop` 的「无 driver 静默跳过」是危险的？
3. 朝会期间 AI 写了新事实，玩家的界面会变吗？为什么？

::: details 参考答案
1. 后决策的主体会看到被先决策主体改过的世界，而它本不该知道那条消息——上帝视角污染，毁掉「信息不对称」这个设计前提。
2. 装配漏了一个 driver，世界表现是「那个主体什么都不做」，没有任何错误提示。静默降级直接违反硬约束 5。
3. 不会。朝会期间 `_frozenSnapshot` 非空，`View` 直接返回它，`Append` 也不失效缓存。这正是「冻结」的意义：玩家做的决定基于他看到的那一版。
:::

---

上一课：[第 0 课 · 这是什么](/tutorial/00-orientation) ｜ 下一课：[第 2 课 · 第一次装配](/tutorial/02-first-assembly)

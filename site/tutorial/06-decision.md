---
title: 第 6 课 · 决策层
---

# 第 6 课 · 决策层

## 四个接口，三层能力

```text
ITarget          主体身份（只有 string Id）        ← 发起人 / 承受者 / 听众共用
IAgent           感知回调 + 起意                  ← 会决策的主体才有（与上一行是两个切面，不是串联）
    ↓
IAiDriver        给定 PerceptionView → ResolvedAction[]   ← 战术层（每 tick，2000 主体，零 LLM）
    ↓
IStrategicScheduler                              战略层（每 N tick，约 20 主体，可 LLM）
```

## `IAgent`：最小契约

```csharp
public interface IAgent
{
    int Id { get; }
    BehaviorCatalog Catalog { get; }
    SimRNG RngStream { get; }
    void OnPerception(PerceptionEvent evt);   // 相位 1 · 感知
    void TickIntent(int tick);                // 相位 2 · 起意
}

public interface ITickAwareAgent { void OnTick(int tick); }   // 可选
```

只有五个成员。这是 2026-XX 评审收口的结果——历史上这里曾有 4 层主体契约（`SimEngine/Faction/Group/Npc`）+ `AgentLayer` + 三个子接口，接口里塞满了「宣战 / 投票 / 暗杀」这类**游戏语义**。它们全被删了，因为它们不属于引擎。

### IAgent 和 ITarget：两个切面，别合并

这是最容易搞混的地方，单独说一次：

```csharp
public interface ITarget { string Id { get; } }        // 身份：引擎只读这一个成员
public interface IAgent   { int Id { get; } /* + 4 个行为成员 */ }   // 行为：引擎主动回调
```

它们**常常指向同一批实体**，但是两个**正交切面**，**不要合并**：

| | `ITarget` | `IAgent` |
| --- | --- | --- |
| 引擎怎么用 | 只读 `Id`——比对 listener、归并发起人、交给 resolver | 主动回调 `OnPerception` / `TickIntent` |
| 能是纯壳吗 | **能**——`TargetAdapter.AsTarget(任意 object)` | 不能，必须是活的 |
| 例子 | 地点（"京师"）、纯观察者（`Agent == null`） | 会写脚本、会起意的主体 |

**「`ITarget` 收到影响后本来就要反馈，所以两者该合并」——这条推理不成立。**

反馈的接收端是 **`IAgent`**：

```text
事件落地 → Publish → Message → DeliverDue → listener.Agent.OnPerception(...)
                                                  ↑ 引擎回调的是 Agent，不是 Target
```

引擎**从不回调 `ITarget`**。而且"数值变了"和"主体知道了"是两件事——`IImpactResolver.ApplyImpact(ITarget, impact)` 是**你的**裁决器拿着这个 `ITarget` 去算数值写 `Changes`，引擎在这步是旁路的。城市的 GDP 掉了不会"反思"，它没有 `OnPerception`。

另外注意：**发起人也是 `ITarget`**（`Resolution.Initiator`）。所以"影响方 vs 承受方"根本不是这两个接口的分野线——引擎把发起人 / 承受者 / 听众三者统一成了 `ITarget`（身份），把"会不会决策"单独留给了 `IAgent`（行为）。

要在一个 `ListenerRegistration` 里同时拿到两者，就配对登记——注意传的可以是两个对象：

```csharp
bus.Register(new CourtRef(name), agent.Tier, agent);   // ITarget + IAgent
```

**如果你真的想让目标对影响作出反应**，正确形状是**可选接口**（像 `ITickAwareAgent` 那样），不是合并后的接口。

### `PerceptionDecisionLoop` 怎么调你

```csharp
// 相位 1：消息送达
foreach (var reg in _bus.ListenersInStableOrder())        // 按 listenerId 序数
    _bus.DeliverDue(tick);                                  // 触发所有 OnPerception

// 相位 2：各主体起意
foreach (var reg in _bus.ListenersInStableOrder())
{
    if (reg.Agent is ITickAwareAgent aware) aware.OnTick(tick);
    reg.Agent.TickIntent(tick);
}
```

两个相位之间没有屏障——**先收到消息的主体和后收到的主体，起意时看到的私有账本内容是一样的，但顺序固定**。Demo 的「一天最多一策」就是靠这个：每个 `TickIntent` 扫一遍剧本，命中即 `return`。

## `IAiDriver`：战术决策

```csharp
public interface IAiDriver
{
    int OwningAgentId { get; }
    Task<IReadOnlyList<ResolvedAction>> DecideAsync(PerceptionView view, CancellationToken ct);
}
```

注意它拿的是 **`PerceptionView`**，不是 `SimWorld`、不是 `WorldState`。它看到的是「这个主体的认知视角」——世界投影 + 本 tick 的发件人列表。**上帝视角在决策层也不存在**。

### `ResolvedAction`：引擎不解析的载荷

```csharp
public sealed class ResolvedAction
{
    public int ActionId { get; set; }    // ★ 引擎从不赋值
    public int AgentId  { get; set; }
    public int Seq      { get; set; }    // 同 tick 内入队序
    public string Schema { get; set; }   // "order.v1" / "move.v2" / "no_op" —— 引擎不解析
    public string Payload { get; set; }  // JSON 或你自己的格式
}
```

::: danger `ActionId` 引擎从不赋值
`ActionSubmitter.Submit` 只赋 `Seq`。所有内置行为节点也都不设 `ActionId` → 全是 0 → `CauseRef.FromAction(0)` 因为 `Ref == 0` 被判为 `IsNone` → **内置 AI 产生的 `ActionResolvedFact` 因果字段是 `Cause(none)`，链追不上**。

如果你依赖因果链，自己在构造动作时填 `ActionId`。
:::

## `BuiltinAiDriver`：开箱能跑的行为节点

```csharp
public interface IBehaviorNode
{
    string Id { get; }
    int Priority { get; }
    bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                 out IReadOnlyList<ResolvedAction> actions);
}

public sealed class BuiltinAiDriver : IAiDriver
{
    public BuiltinAiDriver(int owningAgentId, IEnumerable<IBehaviorNode> nodes);
    public int NodeCount { get; }
}
```

### 语义

- 构造时按 **`(Priority asc, Id ordinal)` 稳定排序**——不依赖你传入的顺序。
- `DecideAsync` 是**同步**的（`Task.FromResult`，不是 `async`）。
- 逐节点 `TryFire`，**第一个返回 true 者胜出**。
- **全都不触发 → 抛 `SimConfigurationException`**。

::: tip 「不触发就抛错」是刻意的
引擎不愿意静默产出 `NoOp`。想让它安静下来，你得**显式**放一个 `IdleNode`——这让「这个主体这一 tick 什么都不做」成为一个被声明的事实，而不是一个被猜出来的结果。
:::

### 四个内置节点

| 节点 | Id | Priority | 行为 |
| --- | --- | --- | --- |
| `ReactiveDefendNode` | `reactive_defend` | 10 | 只在自己有 `in_danger` 私有字段时触发，产出 `retreat` |
| `ThreatResponseNode` | `threat_response` | 50 | 无条件反击 `observedFrom` 里最后一个非自己的发件人，产出 `counter_attack` |
| `RelationDrivenNode` | `relation_driven` | 100 | 按关系分流，见下 |
| `IdleNode` | `idle` | `int.MaxValue` | **永远触发**，产出 `no_op` |

```csharp
public RelationDrivenNode(string hostileAction = "declare_war",
                          string alliedAction  = "send_aid",
                          string tradeAction   = "open_trade")
```

逻辑：从 `observedFrom` **末尾向前**扫，跳过自己，`world.Relation(agentId, other)` 取 `Relation.Kind`（`string`），对 `"hostile"` / `"allied"` / `"trade"` 分别产对应动作。其余（中立 / 未知 / 无关系）→ `continue`，交给后续节点——**不强行决策**。

::: tip `world.AgentField(agentId, "in_danger")` 这个字段名写在引擎里
`ReactiveDefendNode` 硬编码了字段名 `"in_danger"`，`BuiltinAiDriver` 硬编码了 `"hostile"` / `"allied"` / `"trade"` 三个关系字面量和 `"retreat"` / `"counter_attack"` / `declare_war` / `send_aid` / `open_trade` / `no_op` 六个 schema。

严格说这是通用性纪律的**小瑕疵**——换游戏要改引擎。它们能活下来是因为「开箱能用」的价值大于「绝对纯净」。你的游戏一旦要自己的词汇，就自己写 `IBehaviorNode`。
:::

## LLM 为什么在引擎之外

::: danger 引擎里没有任何 vendor 类型
`ShadowEmpire.Sim.csproj` 没有 `PackageReference`。`LLamaSharp` 这四个字在引擎里只出现在**注释**中，接口上流转的只有三个纯数据类型。
:::

```csharp
public sealed class LlmCallOptions
{
    public int MaxTokens { get; set; } = 1024;
    public float Temperature { get; set; } = 0f;               // 回放要求严格 = 0
    public uint Seed { get; set; }                              // 派生自 worldSeed
    public string[] StopSequences { get; set; } = { "</actions>" };
}

public sealed class LlmReply { public string Text { get; set; } public int Tokens { get; set; } }
```

```csharp
public abstract class LlmDecisionDriverBase : IAiDriver
{
    protected LlmDecisionDriverBase(int owningAgentId);
    protected abstract string RenderSystemPrompt();
    protected abstract string RenderUserPrompt(PerceptionView view);
    protected abstract Task<LlmReply> CallLlmAsync(
        string systemPrompt, string userPrompt, LlmCallOptions opts, CancellationToken ct);
    protected abstract IReadOnlyList<ResolvedAction> ParseActions(LlmReply reply, PerceptionView view);
    protected virtual void BeginCall() { }
    protected virtual void EndCall() { }
}
```

`DecideAsync` 是引擎里唯一的模板方法：

```text
BeginCall() → RenderPrompt → CallLlmAsync → ParseActions → finally EndCall()
```

你要做的只有一件事：实现 `CallLlmAsync`。LLamaSharp 的模型定位、并发控制、降级策略全在调用方侧库 `ShadowEmpire.AiFramework` 里——**那个库允许有 `PackageReference`，因为它不属于引擎**。

::: warning `Seed` 引擎不填
`new LlmCallOptions()` 每次新建，`Seed` 默认是 `0`，**引擎从不从 `worldSeed` 填充它**。

但决策缓存的不变量要求「`Seed` 由 `WorldSeed` 派生，不可覆盖」。**这个前提目前没有由引擎强制**——你得在派生类里自己填，否则同 seed 回放可能走出不同结果。
:::

## 谁够格进 LLM

```csharp
public interface ILlmCapableAgent        // 可选接口，不是在 IAgent 上加字段
{
    bool LlmCapable { get; }
    bool IsPlayer { get; }
}

public interface ISimLoopConfig
{
    int MaxLlmCapableAgents { get; }
    int StrategicIntervalTicks { get; }
}

public sealed class DefaultSimLoopConfig : ISimLoopConfig   // 50 / 7
```

```csharp
public sealed class AgentRegistry
{
    public AgentRegistry(IEnumerable<IAgent> agents, ISimLoopConfig config);
    public IEnumerable<IAgent> All();                  // 每次复制 Keys 并按 id 升序 Sort
    public IReadOnlyList<IAgent> LlmCandidates();      // 已按 id 升序
    public IAgent Get(int agentId);                    // 不存在返回 null
    public int Count { get; }
    public int LlmCapableCount { get; }
}
```

装配期三道闸：

```csharp
// 1. 重复 id → SimConfigurationException
// 2. LlmCapable && IsPlayer → 直接跳过，不进候选
// 3. LlmCapableCount > MaxLlmCapableAgents → 抛错
```

51 个 `LlmCapable` 的主体会拿到：

```text
Too many LLM-capable agents
```

这是硬约束 5 在 LLM 场景的具体形态：**2000 个主体里只允许约 20 个烧 LLM，超过就拒绝启动**，而不是悄悄降级成全部用内置 AI。

注册表**装配后不可改**——避免 `LlmCapable` 在 tick 中途漂移。

## 朝会：战略层怎么调 LLM

```csharp
public interface IStrategicCadence
{
    int StrategicIntervalTicks { get; }
    bool IsPlayerSuspended(int tick);
    bool ShouldRunStrategic(int agentId, WorldView view);
    // C# 8 默认接口方法
    bool IsStrategicTick(int tick) => tick % StrategicIntervalTicks == 0;
}

public interface IStrategicScheduler
{
    Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
        IReadOnlyList<IAgent> candidates, SimWorld world, CancellationToken ct);
}
```

`SuspendForCouncil` 的完整流程：

```text
SuspendForCouncil()
  ├─ 非 Running → SimConfigurationException
  ├─ world.SnapshotForCouncil() 冻结 view      ← 玩家正在读的快照
  ├─ state = Suspended
  ├─ 候选 = registry.LlmCandidates() ∩ cadence.ShouldRunStrategic(id, view)
  └─ _strategicTask = _strategic.RunAsync(candidates, world, ct)   ← 同步发起，不等
                                    │
PlayerSubmit(actions)                │  AI 跑着（约 40 秒）
  ├─ 非 Suspended → 抛错
  ├─ _submitter.SubmitRange(actions)
  └─ state = AwaitingAi              │  玩家在 UI 上想（约 30 秒）
                                    ▼
WaitForStrategicCompletionAsync()
  └─ await _strategicTask（更慢的那个赢，总计 40 秒而非 70 秒）
  └─ keys.Sort() 后逐个 SubmitRange
                                    ▼
RunImpact()   玩家动作 + AI 动作同队列一次性落地
EndCouncil()  →  RunDecay()  →  tick+1，view 解冻
```

::: danger 四个必须自己处理的点
1. **`SimLoop` 从不调用 `world.EndCouncil()`**。你不调，view 永远冻结。
2. **`WaitForStrategicCompletionAsync` 不复位状态为 `Running`**。一个 `SimLoop` 实例只能开一次会。
3. **`SimLoop` 从不调用 `IsPlayerSuspended` / `IsStrategicTick`**。宿主循环必须自己轮询它们来决定何时开会。
4. **`IStrategicScheduler` 的并发/锁由你负责**——`LLamaContext` 非线程安全，「引擎内串行化」还是「调用方自己排队」是一个策略决定，不是引擎能替你做的。
:::

::: warning `SimLoop` 不包 `Task.Run`
注释写得很明确：不包 `Task.Run` 是为了避免引入竞态，「同步启动」的语义要求方法返回时 `RunAsync` 已经被调用过一次。你自己实现 `IStrategicScheduler` 时也别在 `RunAsync` 里再包一层。
:::

## 决策缓存

两个缓存，**都是派生数据**——丢了可以从世界史重建。

::: danger 缓存不参与可复现性判定：命中与未命中必须产出相同结果
这是设计前提。前提不成立时，正确做法是**关掉缓存**，不是「让缓存更聪明」。
:::

### `IDecisionCache`

```csharp
public readonly struct DecisionCacheKey
{
    public int AgentId; public int Tick; public ulong ViewHash; public ulong PromptHash;
}

public static DecisionCacheKey DecisionCacheKeys.Build(
    int worldSeed, int agentId, int tick, ulong viewHash, string systemPrompt, string userPrompt);
```

```csharp
public sealed class InMemoryDecisionCache : IDecisionCache   // maxEntries 默认 4096
{
    public int HitCount { get; }
    public int MissCount { get; }
    public int Count { get; }
    public void Clear();
}

public sealed class NullDecisionCache : IDecisionCache     // 永不命中
```

`PromptHash = Fnv1a64(Fnv1a64((ulong)(uint)worldSeed, systemPrompt), userPrompt)`——**`worldSeed` 混进了 promptHash 而不是独立字段**，所以「防跨存档污染」是隐式的。

::: danger 三个缓存的现实问题
1. **键里含 `Tick`**，所以文件头宣称的「跨 tick 复用」在当前键下**不可能命中**——它实际上只在同一 tick 内有用。
2. **满 4096 时整表 `Clear()`**，不是 LRU。存活条目集合依赖历史 Put/Hit 顺序。
3. 上面两条之所以「还不算灾难」，全靠「同键必然同结果」兜底——而那个前提又依赖 `Temperature = 0` 且 `Seed = WorldSeed`。**这个前提目前没有引擎强制**（见上面 `Seed` 那条）。
:::

### `ITargetProfileProvider`

```csharp
public interface ITargetProfileProvider
{
    TargetProfile Build(int observerId, int targetId, WorldView view);
}

public sealed class TargetProfile
{
    public int TargetId { get; set; }
    public string Relation { get; set; }                       // 来自 RelationChangedFact
    public IReadOnlyDictionary<string, PayloadRef> Fields { get; set; }
    public string RecentHistory { get; set; }
    public ulong SourceViewHash { get; internal set; }
}
```

`DisposableTargetProfileCache`（类，不是接口）在构造时快照 `view.ComputeHash()`，`Build` 时发现 hash 变了**抛 `SimConfigurationException`**——好设计：不给过期画像。它因此**不能跨 tick 复用**，朝会结束必须 `Dispose()`。

::: warning 但它没有实现 `IDisposable`
`Dispose()` 是普通方法，`using` 语法无效。手动调。
:::

## 动作到世界事实

```csharp
public sealed class ImpactPipeline
{
    public ImpactPipeline(SimWorld world, IActionTranslator translator,
                          IImpactResolver resolver, ITargetLookup targets);
    public ImpactBatchResult ResolveBatch(IReadOnlyList<ResolvedAction> actions);
}
```

```text
ResolvedAction[]
  └─ 排序 (Seq asc, AgentId asc, Schema ordinal)          ← 排的是副本，不改你的集合
  └─ per action：
       ① _translator.Translate(action, view) → ImpactEvent | null
            抛异常 → ActionResolvedFact(succeeded=false, "translate: ...")
            返回 null → ActionResolvedFact(succeeded=true, "no-impact")
       ② ResolveTarget(impact.TargetId, impact) → ITargetLookup.Get(int)
            null → ActionResolvedFact(succeeded=false, "unknown target '<id>'")
       ③ _resolver.ApplyImpact(target, impact) → ImpactResult
            抛异常 → "resolve: ..."
            返回 null → "resolver returned null"
       ④ world.Append(new ActionResolvedFact(... succeeded: true, reason: result.Verdict))
       ⑤ per FieldChange（Changed == true 才写）：
            world.Append(new StateChangedFact(nextId, at, CauseRef.FromFact(actionFactId),
                "entities." + result.TargetId + "." + c.Field,
                MutationOp.Set,
                new PayloadRef("f32.v1", BitConverter.SingleToInt32Bits(c.After), 4)))
```

五个要点：

1. **每个动作无论成败都产生一条事实**——失败也进历史。
2. **一个坏动作不拖垮整批**：翻译失败、目标不存在、resolver 抛异常，都只把这一个标成失败。
3. **`FieldChange.Changed` 为 false 不写事实**——避免历史堆满无意义的行。
4. **浮点按 f32 位模式存**：`PayloadRef.ContentId` 是 `long`，不承载浮点值，所以用 `SingleToInt32Bits` 把位模式塞进去。位模式无损、调用方可逆，但**引擎不解释这个数值**。
5. **`ImpactPipeline` 在批次开始取一次 `view`**，整批复用——这是「决定与影响分离」的实现。

`ITargetLookup.Get(int agentId)` 与 `IActionTranslator` 产出的 `ImpactEvent.TargetId` 之间**没有任何约定**——`ResolveTarget` 只接受能 `int.TryParse` 的 id，全靠调用方自律。

::: danger `WorldTick` 已作废（`[Obsolete]`）
```csharp
[Obsolete("…改用 ImpactPipeline…")]
public WorldTick(WorldState world, IImpactResolver resolver)
public List<ImpactResult> ResolveTick(List<ImpactEvent> impacts);
public List<ImpactResult> ResolveTick(List<ImpactEvent> impacts, bool advanceTick);
```

**2026-09-30 起，它不再是一个"可选的第二条路径"，而是一条死路。**

它同时踩中两件事：

1. **全仓无人调用** —— 原先 `docs/engine/README.md` 的最小装配里有一行
   `new WorldTick(world, resolver)`，但它建出来之后**从未被使用**。
2. **它属于「栈一」，而栈一没有影响阶段接线** ——
   `PerceptionDecisionLoop` 里**没有任何东西调用 `IImpactResolver`**。
   走栈一的调用方会得到一个**能产出事件、世界史有记录、而世界不变**的循环，
   **静默失败**。见 [ADR-0015](../../docs/engine/adr-0015-two-parallel-stacks.md)。

下表解释它当年为什么会写出这些行为——**现在只是历史，供读旧代码时对照**：

| | `ImpactPipeline`（**用这个**） | `WorldTick`（`[Obsolete]`） |
| --- | --- | --- |
| 推进 tick | ❌（Decay 的事） | ✅ **自己 `CurrentTick++`** |
| 写进哪 | `SimWorld` 事实流 | **自己的 `WorldHistory`**，不产生 `ActionResolvedFact` |
| 目标不存在 | 标失败并记事实 | **`continue` 静默丢弃**，不记也不抛 |
| 状态键 | `entities.<id>.<Field>` | `Dictionary<string,string>`，硬编码 `verdict` / `prototype` / `outcome` 三个键 |

> **`IImpactResolver` 这条接缝没死**，只是换了注入点。
> `ImpactResolverSeamTests` 的 S1–S4 已**改测 `ImpactPipeline`**
> ——而不是用 `#pragma` 压掉 CS0618（那会让一条已死的路径继续看起来有覆盖）。
:::

## 本课小测

1. `BuiltinAiDriver` 一个节点都不触发时会怎样？为什么不是返回空列表？
2. 你的游戏想让 40 个主体用 LLM，怎么处理？
3. 「缓存命中与未命中必须产出相同结果」——如果做不到，你应该怎么办？

::: details 参考答案
1. 抛 `SimConfigurationException`。引擎不愿静默产出 `NoOp`——因为「这个主体这一 tick 什么都不做」应该是一个被声明的事实。想安静下来就显式放一个 `IdleNode`。
2. 装配时把 `MaxLlmCapableAgents` 调高，或者在 `ILlmCapableAgent.LlmCapable` 里做你自己的分批策略。但别指望引擎兜底——它只会拒绝启动。
3. **关掉缓存**，用 `NullDecisionCache`。正确性优先于性能。让缓存「更聪明」来掩盖模型不确定性，是在制造看起来像结果的东西。
:::

---

上一课：[第 5 课 · 世界状态与因果链](/tutorial/05-world-state) ｜ 下一课：[第 7 课 · 条件系统](/tutorial/07-conditions)

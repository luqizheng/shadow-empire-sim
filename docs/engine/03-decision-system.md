# 03 · 决策系统 (Decision System)

> 给定主体 + 世界视图 → 决定"做什么 / 不做什么" → 产出 `ResolvedAction`。
> 决策可由 LLM 完成，也可由内置 AI（行为节点）完成。
>
> **本文是已落地实现的描述**，不是施工图。文中每一条签名都与
> `ShadowEmpire.Sim/*.cs` 逐字对应 —— **本文与代码冲突时以代码为准**。

**ADR 编号**：ADR-0010（已接受）

---

## 0. 本文的修订记录（重要）

> 本文此前是**实现前设计草案**，描述了一批**从未进入引擎**的类型，以及若干**已经改变原型的类型**。
> 本次修订把它们全部替换为实际 API。为了留痕，被删除的内容在
> [§13 未实现 / 已迁出引擎](#13-未实现--已迁出引擎留痕清单) 集中列名，
> **不要**按旧版本正文里的任何签名写代码。

**类型原型的三处重大修正**（最容易踩）：

| 项 | 草案写的 | **实际** |
|---|---|---|
| `PerceptionView` | `sealed class`，含 `Self` / `Events` / `PublicState` / `Memory` | **`readonly struct`**，只有 6 个 `readonly` 字段，`Memory` 根本不存在 |
| `ResolvedAction` | `abstract` 基类 + `SendMessageAction` / `ApplyMutationAction` / `NoOpAction` 三个子类 | **单个 `sealed class`**，载荷是一个字符串 `Payload` |
| 驱动接口 | `IDecisionDriver.DecideAsync(view, ctx, ct)` | **`IAiDriver.DecideAsync(view, ct)`**，没有 `ctx` |

---

## 1. 目的与边界

决策系统的输入与输出边界**只有一条**：

```
INPUT : int agentId + PerceptionView 主体感知到的世界视图
OUTPUT: ResolvedAction[]   一个或多个动作
```

它**不**持有世界状态，**不**直接发消息，**不**直接改状态，**不**消耗全局 PRNG。
世界状态的唯一写入口是 Impact 阶段的 `SimWorld.Append`。

引擎侧只有两个决策驱动实现：

| 实现类 | 位置 | 用于 |
|---|---|---|
| **`BuiltinAiDriver`** | 引擎自带（`BehaviorNodes.cs`） | 战术层：纯规则、零 LLM、不消耗 PRNG |
| **`LlmDecisionDriverBase`** | 引擎抽象基类（`IAiDriver.cs`），**抽象方法全由调用方实现** | 战略层：LLM 驱动 |

> **其余驱动一律由调用方注入**：`IAiDriver` 是引擎接缝（README 硬约束 4 / S-1）。
> 引擎不提供"规则派" / "行为树派" / "效用派"的通用框架 —— 调用方需要就自己实现 `IAiDriver`。

---

## 2. 接口契约

### 2.1 主体抽象 `IAgent`

引擎**不知道**什么是"主体"。它只持有一份"可问它问题"的接口 —— 而且这份接口是
**收口后的最小集**（`IAgent.cs`）：

```csharp
public interface IAgent
{
    int Id { get; }                       // 主体 id（注册表内唯一）；注意是 int，不是 AgentId 类型
    BehaviorCatalog Catalog { get; }      // 行为目录 —— 引擎只观察 Count，不消费条目
    SimRNG RngStream { get; }             // 主体专享的 RNG 域流
    void OnPerception(PerceptionEvent evt);   // 感知入口（相位 1 · 投递到达）
    void TickIntent(int tick);                // 意图入口（相位 2 · tick 推进）
}

/// 可选的「tick 感知」主体 —— 实现后 PerceptionDecisionLoop 会在 TickIntent 之前调 OnTick
public interface ITickAwareAgent
{
    void OnTick(int tick);
}

/// 行为目录 —— 引擎侧只观察条目数量
public class BehaviorCatalog
{
    public int Count { get; private set; }
    public void Add() { Count++; }
}
```

配套的感知事件（`IAgent.cs`）：

```csharp
public class PerceptionEvent
{
    public int Tick { get; set; }
    public object Payload { get; set; }   // 约定为 OccurredEvent（不强类型化）
    public Message Message { get; set; }   // ← MessageBus 路径的 Message，不是 MessageEnvelope
}
```

> **⚠ `PerceptionEvent.Message` 在 SimLoop 路径下恒为 null。**
> 它的类型是 **`MessageBus` 路径的 `Message`**，**不是** `MessageEnvelope`。
> 走 `SimLoop.RunPerception` 时只填 `Tick` + `Payload`；`Message` 非 null 仅发生在
> 主体直接消费 `MessageBus` 投递的路径上，且它只是"本次投递副本"的元数据，
> **不得**当作读取世界真相的入口。

调用方层把"势力"、"派系"、"人物"、"单位"全部映射为 `IAgent`。**引擎不假设**主体有属性、
HP、忠诚度 —— 这些都是调用方数据。

> **命名留痕**：`IAgent` 曾是 4 层主体契约（`SimEngine` / `Faction` / `Group` / `Npc`），
> 由 `AgentLayer` 枚举 + `IFactionAgent` / `IGroupAgent` / `INpcAgent` 三个子接口组成。
> 那些"宣战 / 投票 / 暗杀"方法属游戏层领域语义，**引擎不再预设**，全部删除。
> 同批删除的还有 `IAgent.DisplayName` 与 `IAgent.Archetype`。

#### 2.1.1 LLM 能力是**可选接口**，不是 `IAgent` 的字段

> **命名留痕**：本文早期版本把 `bool LlmCapable { get; }` 直接写进 `IAgent`。
> 实现时**刻意没有这么做** —— `IAgent` 已在评审后收口为最小集，再加字段等于把
> 层化子接口的历史包袱请回来。改为**可选接口（optional interface）**模式。

```csharp
public interface ILlmCapableAgent
{
    bool LlmCapable { get; }   // 是否允许进入 LLM 候选集
    bool IsPlayer { get; }     // 是否是玩家 —— 战略层调度时排除
}
```

用法：

```csharp
// 想跑 LLM 的主体（主势力 / 关键 NPC）
class MyAgent : IAgent, ILlmCapableAgent { ... }

// 普通主体（小兵 / 野兽）
class MyAgent : IAgent { }
```

**为什么这是引擎契约而非调用方配置**

> **2000 个主体的世界里，`LlmCapable = true` 的只有 ~20 个 —— 这是性能基线，不是策略选择。**

| 收益 | 说明 |
|---|---|
| **静态可达性** | 引擎装配时一次遍历统计 LLM 候选数 |
| **零运行时过滤成本** | 战略阶段直接遍历 `registry.LlmCandidates()` |
| **静态约束可见** | 测试可断言"`LlmCapable=true` 的主体数 ≤ 上限"（如 50） |
| **回放安全性** | `LlmCapable` 是只读 bool，不参与 PRNG，改它不破坏确定性 |

#### 2.1.2 `LlmCapable` 的契约边界

| 引擎保证 | 含义 |
|---|---|
| `LlmCapable = false` ⇒ **永不**进战略层候选集 | 硬约束；引擎在 `AgentRegistry` 构造时就把它排除 |
| `IsPlayer = true` ⇒ **永不**进战略层候选集 | 硬约束；玩家决策由人类驱动（`SimLoop.PlayerSubmit`） |
| `LlmCapable = true` ⇒ **可能**进候选集（还要看 `ShouldRunStrategic`） | 软约束 |
| `LlmCapable` 只能在**装配期**设定 | 注册表构造后不可改（见 §2.1.4） |
| **`LlmCapable=true` 且非玩家的主体数 ≤ `MaxLlmCapableAgents`**（默认 50） | **装配期硬上限，超过抛 `SimConfigurationException`** |

#### 2.1.3 性能护栏 —— `MaxLlmCapableAgents`

```csharp
public interface ISimLoopConfig
{
    /// LLM 候选主体硬上限。默认 50。装配阶段静态校验：
    ///   if (agents.Count(a => a.LlmCapable) > MaxLlmCapableAgents)
    ///       throw new SimConfigurationException(...);
    int MaxLlmCapableAgents { get; }

    /// 战略层触发节奏（每 N tick 一次）。由游戏制作者注入 —— 不写死。
    int StrategicIntervalTicks { get; }
}

public sealed class DefaultSimLoopConfig : ISimLoopConfig
{
    public int MaxLlmCapableAgents { get; set; } = 50;
    public int StrategicIntervalTicks { get; set; } = 7;

    public DefaultSimLoopConfig() { }
    public DefaultSimLoopConfig(int maxLlm, int strategicInterval)
    {
        MaxLlmCapableAgents = maxLlm;
        StrategicIntervalTicks = strategicInterval;
    }
}

public class SimConfigurationException : Exception
{
    public SimConfigurationException(string message) : base(message) { }
    public SimConfigurationException(string message, Exception inner) : base(message, inner) { }
}
```

**为什么需要硬上限**

- 引擎不替游戏制作者判断"多少 LLM 主体合理"
- 但必须有**默认护栏**，防止调用方误把 500 个主体标 `LlmCapable=true`，导致单 tick LLM 调用 1000+
- **典型朝会制场景**：真实数据约 20 个；上限 50 是个工程信号 —— "30 个就该考虑分批了"

**调高** = 你明确知道性能预算够；**保持 50** = 默认安全；**调低（如 20）** = 极端场景。

#### 2.1.4 `AgentRegistry`

```csharp
public sealed class AgentRegistry
{
    public AgentRegistry(IEnumerable<IAgent> agents, ISimLoopConfig config);

    /// 所有主体的稳定序列（id asc）。
    public IEnumerable<IAgent> All();

    /// LLM 候选主体（LlmCapable=true 且 IsPlayer=false），已按 id 升序。
    /// 战略层并行调度直接 foreach 本集合 —— 性能基线 2000 → ~20。
    public IReadOnlyList<IAgent> LlmCandidates();

    public IAgent Get(int agentId);   // 不存在返回 null
    public int Count { get; }
    public int LlmCapableCount { get; }
}
```

| 性质 | 说明 |
|---|---|
| **装配期校验** | 重复 id ⇒ `SimConfigurationException`；LLM 候选数超上限 ⇒ `SimConfigurationException` |
| **玩家被引擎硬排除** | `IsPlayer=true` 的主体**不会**出现在 `LlmCandidates()` 里 —— 这条在注册表构造函数里就 `continue` 掉了，调用方绕不过去 |
| **稳定排序** | `All()` 与 `LlmCandidates()` 都按 `Id` 升序（README 硬约束 6） |
| **构造后事实不可变** | 注册表不提供任何写 API —— `LlmCapable` 不可能在 tick 中漂移 |

> **命名留痕**：`All()` 每次调用都新建 `List<int>` 并 `Sort()`，**不**依赖 `Dictionary`
> 的枚举序（硬约束 6）。`LlmCandidates()` 返回内部 `List` 的只读视图，不做拷贝。

#### 2.1.5 `IAgent` ≠ `ITarget` —— 两个切面，不是同一个东西，**不要合并**

> **本节回答一个反复出现的误读**：
> 「`IAgent` 是发起决策、影响世界的主体，`ITarget` 是承受影响的主体，
> 所以两者应该是同一个东西；`ITarget` 收到影响后本来就要反馈，合并掉一个接口正好。」

**结论：同一批实体、两个正交切面 —— 身份（`ITarget`）与行为（`IAgent`）。不合并。**

| | `ITarget` | `IAgent` |
|---|---|---|
| 位置 | `Core/ITarget.cs` | `Decision/IAgent.cs` |
| 成员 | `string Id` —— **仅此一个** | `int Id` / `Catalog` / `RngStream` / `OnPerception` / `TickIntent` |
| 引擎怎么用 | **只读 Id**：比对 listener、归并发起人、交给 resolver | **主动回调**：`OnPerception` / `TickIntent` |
| 生命周期 | **可以退化成纯壳** —— `TargetAdapter.AsTarget` 接受任意 `object` | **必须是活的** —— 域流要长期持有 |
| 出现在哪 | `Resolution.Initiator` / `.Targets`、`PendingOccurrence` / `OccurredEvent` 的 `Targets`、`ListenerRegistration.Listener`、`IImpactResolver.ApplyImpact` 与 `IInitiatorClassifier.Classify` 的入参 | `AgentRegistry` / `SimLoop` 候选集 / `ListenerRegistration.Agent` / `SimRngWarmer.PrimeAll` |

**第 ① 条：id 空间不同，且中间的映射是一条接缝。**
`IAgent.Id` 是 `int`（`AgentRegistry` 按 `Dictionary<int, IAgent>` 索引），
`ITarget.Id` 是 `string`。两者的桥是调用方接缝
`ITargetLookup.Get(int agentId)`（`ImpactPipeline` 构造第四参）。
**若两者本是一物，这条接缝根本不需要存在。**

**第 ② 条：覆盖集合互不包含 —— 这是"不是同一个东西"的硬证据。**

| 代码事实 | 位置 |
|---|---|
| 地点（如"京师/宁远"）是 `ITarget`，**永远不会** `TickIntent` | demo `CourtAgent.Commit`：`Targets = { new CourtRef(step.Place) }` |
| **发起人**也是 `ITarget`（`Resolution.Initiator : ITarget`）——按"影响方 vs 承受方"的说法，发起方该是 `IAgent`，代码里恰恰是 `ITarget` | `Events/EventSkeleton.cs` |
| `ListenerRegistration.Agent` **合法为 `null`** —— 纯观察者只登记可见性、不接投递：它是 `ITarget` 但没有 `IAgent` | `Events/MessageBus.cs` 头注 |
| `TargetAdapter.AsTarget(object)` 能把**任意**对象包成 `ITarget`，甚至不要求它有状态 | `Core/TargetAdapter.cs` |

> 注意第 ② 行：所谓"影响方 vs 承受方"这条线**根本不是**这两个接口的分野线 ——
> 引擎把发起人、承受者、听众三者**统一**成了 `ITarget`（这正是 2026-XX 抽象清理的成果），
> 把"会不会决策"**单独**留给了 `IAgent`。

**第 ③ 条："`ITarget` 收到影响后要反馈"这条推理不成立 —— 反馈路径不经过 `ITarget`。**

```
事件落地 ──▶ MessageBus.Publish ──▶ Message ──▶ DeliverDue
                                                 │
        ITarget 在此只贡献一个字符串 ──────────────┤  按 ListenerId 匹配
                                                 ▼
                                    listener.Agent.OnPerception(...)   ← 反馈的接收端是 IAgent
```

引擎**从不回调 `ITarget`**。而且"数值变了"与"主体知道了"本来就是两件事：
`IImpactResolver.ApplyImpact(ITarget, ImpactEvent)` 是**调用方的裁决器**拿着这个
`ITarget` 去算数值、填 `ImpactResult.Changes`；引擎在这个环节是旁路的。
一个城市的 GDP 掉了不会"反思" —— 它没有 `OnPerception`。

**代码里已经把这个"配对"表达出来了，而不是"合一"。**
`ListenerRegistration(ITarget listener, ListenerTier tier, IAgent agent)`
—— 一个登记项同时挂两者；demo 的注册调用传的是**两个不同对象**：

```csharp
bus.Register(new CourtRef(name), agent.Tier, agent);   // CourtRef : ITarget + CourtAgent : IAgent
```

#### 合并的代价（如果真要 `interface IAgent : ITarget`）

| 代价 | 说明 |
|---|---|
| **世界史拖着活对象** | `OccurredEvent.Targets` 会变成 `List<IAgent>` —— append-only 的历史事实从此持有行为体引用，直接违反硬约束 3 与可重放性。`ITarget` 退化到纯壳是**刻意**的 |
| **接口污染** | 地点、纯观察者被迫实现 `OnPerception` / `TickIntent` —— 这正是 `MessageBus.cs` 头注在防的事（"把投递/行为语义塞进决策接口"） |
| **合法状态消失** | `ListenerRegistration.Agent == null`（纯观察者）不再是合法形状 |
| **id 类型打架** | `int Id` vs `string Id`；强行统一会废掉 `AgentRegistry` 的 int 键或逼 `IAgent` 额外带一个 string |
| **接缝失去存在理由** | `ITargetLookup`（int → `ITarget`）正是两个 id 空间之间的桥；合并即等于把两个空间焊死 |

#### 如果你真的想要"`ITarget` 也能对影响作出反应"

正确形状是**可选接口**，正如 `ITickAwareAgent`（§2.1）那样 —— 而不是一个合并后的接口：

```csharp
// 调用方自定义，引擎不预设立场
public interface ITargetResponder   // ← 名字也是示例，由调用方决定
{
    void OnImpacted(ImpactEvent impact);
}
```

引擎侧已留的口子是 `PerceptionEvent.Message == null`（表示"非投递来源的内部触发"），
但**引擎从不主动产生它**，也不得把它当作读取世界真相的入口。
接入方式按 [`seams.md` §6.1](seams.md#61-新增一条接缝新契约) 走。

> **命名留痕**：本节所论证的"两者不合并"与 `ITarget.cs` 头注记录的
> 2026-XX 抽象清理是**同一次裁决的两面** —— 那一轮把 `SubjectRef` / `TargetRef`
> 合并成了 `ITarget`（身份统一），并把层化主体契约收口成了 `IAgent`（行为收口）。
> 两者是互补的两步，不是重复的两步。

### 2.2 主体感知视图 `PerceptionView`

主体不可读 `SimWorld` 的全部 —— 它只能读**它应该读到的**。

```csharp
public readonly struct PerceptionView
{
    public readonly int AgentId;
    public readonly int Tick;
    public readonly ulong ViewHash;
    public readonly int EventCount;                  // 只给"数量"，不是事件列表
    public readonly WorldView World;                 // 只读世界投影
    public readonly IReadOnlyList<int> ObservedFrom; // 去重、稳定排序的发件人 id 列表

    public PerceptionView(int agentId, int tick, ulong viewHash, int eventCount);
    public PerceptionView(int agentId, int tick, ulong viewHash, int eventCount, WorldView world);
    public PerceptionView(int agentId, int tick, ulong viewHash, int eventCount,
                          WorldView world, IReadOnlyList<int> observedFrom);
}
```

**`readonly struct`，不是 class** —— 2000 个主体每 tick 各持一份，值类型避免堆分配；
若用 class，2000 次 GC 压力会让战术层单 tick 从 100 ms 暴涨到 500 ms+。

**公理 2（再强调）**：决策不得读到未探知的信息。`PerceptionView.World` 是 `WorldView`
（只有 `Relation` / `AgentField` / `ComputeHash`，**没有 `Append`**），
拿不到 `SimWorld` 的写入口 —— 这条在**类型层就不可能违反**。

> **⚠ 本视图上已删除的字段**（草案里有、代码里没有）：
> `Self`（→ 改由 `IAgent.Id` 与 `TryFire(view, agentId, …)` 的入参承担）、
> `Events`（→ 降级为 `EventCount` + `ObservedFrom`）、
> `PublicState`（→ 改为 `World`）、`Memory`（→ 未实现，见 §2.2.1）。
> **`ObservedFrom` 是契约的核心**：战术层节点不再逐条读事件，只读"我今天听见了谁"。

#### 2.2.1 主体私有记忆 —— ⏳ 未实现（ADR-0013 草案）

> **状态：全部 ⏳ 未实现。** 引擎侧**不存在** `PerceptionView.Memory`、
> `MemorizedFact`、`AgentMemoryView`、`IPersonalityDerivation`、
> `MemoryFactRecorded` / `MemoryFactExpired` 中的任何一个。
> 正式提案见 [ADR-0013 · 主体记忆 = 世界事实的 per-agent 派生](./adr-0013-agent-memory-as-world-derivation.md)（状态：草案）。

**目前这件事由调用方负责**：记仇 / 知恩 / 威胁模式 / 计策这些具体记忆语义，
已随自治主体重构**整体迁出引擎**（2026-09）。

**为什么引擎还没做**（草案阶段的取舍，实现尚未开始）：

| 选项 | 现状 |
|---|---|
| ❌ 决策上下文里 per-tick 临时构建 | "我记仇"会随 tick 重算丢失 —— 记忆断裂。**已否决** |
| ⏳ 世界派生 per-agent 持久化 | ADR-0013 的方向，**尚未实现** |
| ✅ 留在调用方层 | **当前实际状态** |

> **⚠ 别把 ADR-0013 当成已实现**：它的正文里写的 `PerceptionView.Memory`、
> `AgentMemoryView`、`WorldContext.Memories` 同样都不存在于引擎代码中。
> 引擎现在给决策的唯一输入就是 §2.2 那 6 个字段。

### 2.3 决策驱动接口 `IAiDriver`

```csharp
public interface IAiDriver
{
    int OwningAgentId { get; }   // 该驱动所属主体（仅用于日志 / 调试）

    Task<IReadOnlyList<ResolvedAction>> DecideAsync(PerceptionView view, CancellationToken ct);
}
```

**关键设计**

- 返回 `Task<>` —— LLM 调用天然异步；规则实现返回 `Task.FromResult(...)`
- **没有 `DecisionContext` 参数** —— 决策只能拿到 `PerceptionView` 这一个只读输入
- `CancellationToken` —— 调用方取消时能立刻中止
- 接口名叫 `IAiDriver`（不是 `IDecisionDriver`）

> **命名留痕**：`DecisionContext`（含 `Rng` / `PublicState` / `Submitter` / `Logger` /
> `MaxActions` / `Budget`）**从未进入引擎**。设计阶段设想的"双闸门"
> （`MaxActions` 动作数上限 + `Budget` 时间预算）最终**没有落地** ——
> `IAiDriver` 签名里没有它们，截断与超时现在由调用方的驱动实现自行负责。
> 这样决策驱动就**不可能**持有提交器或 PRNG，"决策只收集、不改世界"成为类型级保证。

### 2.4 动作 `ResolvedAction`

```csharp
public sealed class ResolvedAction
{
    public int    ActionId { get; set; }
    public int    AgentId  { get; set; }
    public int    Seq      { get; set; }      // 同 tick 内入队序 —— 由 ActionSubmitter 赋值
    public string Schema   { get; set; }      // "order.v1" / "move.v2" / "no_op" ...
    public string Payload  { get; set; }      // JSON 或调用方自定义格式
}
```

**单个 `sealed class`，全部属性可写**（`Nullable=disable`，无 `init` 访问器 ——
C# 9 没有 `init`）。

**`Schema` 字符串**保证引擎不解析具体动作内容。"order.v1" / "move.v2" / "no_op"
都只是字符串 —— 真正"翻译"动作成影响的是调用方的 `IImpactResolver`（走
`IActionTranslator` → `IImpactResolver` 管道）。

> **命名留痕**：草案里的 `abstract class ResolvedAction` +
> `SendMessageAction` / `ApplyMutationAction` / `NoOpAction` **三个子类全部不存在**。
> 原因：动作的**形态**属游戏层语义，引擎预设子类等于预设游戏内容。
> 现在统一为"Schema 字符串 + Payload 字符串"，把解释权完整交给调用方。
> `Seq` 由 `ActionSubmitter.Submit` 在入队时覆盖写入（见 §9）。

---

## 3. LLM 集成 —— `LlmDecisionDriverBase`

> **⚠ 实施修正（已落实）**：本文初版写的是「**引擎**绑 LLamaSharp」，与引擎硬约束 1
> （**零第三方 NuGet**）直接冲突。实施时确认无法共存，已修正为：
>
> - **调用方**（引擎之外的调用方）引用 `LLamaSharp` NuGet 包
> - **引擎**只提供 `IAiDriver` / `LlmCallOptions` / `LlmDecisionDriverBase`，**零 LLamaSharp 类型出现在公开 API**
> - 调用方继承基类，覆写 `CallLlmAsync` 注入真实的 SDK 调用

### 3.1 设计目标

- **调用方绑 SDK** —— 引擎零 NuGet、零 vendor 类型
- **战略层专用** —— LLM **只**在战略层调用，战术层零 LLM（详见 §4）
- **温度 0 + 种子注入** —— `LlmCallOptions.Temperature` 默认 `0f`，`Seed` 由调用方从 `worldSeed` 派生，保证回放确定性

### 3.2 `LlmDecisionDriverBase` 抽象基类

```csharp
// 引擎侧（ShadowEmpire.Sim/Decision/IAiDriver.cs）—— 不含任何 vendor SDK 类型
public sealed class LlmCallOptions
{
    public int     MaxTokens     { get; set; } = 1024;
    public float   Temperature   { get; set; } = 0f;     // 回放要求严格 = 0
    public uint    Seed          { get; set; }          // 派生自 worldSeed
    public string[] StopSequences { get; set; } = new[] { "</actions>" };
}

public sealed class LlmReply
{
    public string Text   { get; set; }
    public int    Tokens { get; set; }
}

public abstract class LlmDecisionDriverBase : IAiDriver
{
    public int OwningAgentId { get; protected set; }

    protected LlmDecisionDriverBase(int owningAgentId);

    protected abstract string RenderSystemPrompt();
    protected abstract string RenderUserPrompt(PerceptionView view);

    /// 派生类在此注入具体 SDK（LLamaSharp / OpenAI / ...）。
    protected abstract Task<LlmReply> CallLlmAsync(
        string systemPrompt,
        string userPrompt,
        LlmCallOptions opts,
        CancellationToken ct);

    protected abstract IReadOnlyList<ResolvedAction> ParseActions(LlmReply reply, PerceptionView view);

    protected virtual void BeginCall();   // 默认无操作 —— 调用方可重写以记录日志
    protected virtual void EndCall();
}
```

**基类的 `DecideAsync` 是 sealed 流程**（不是抽象的）：

```
BeginCall()
  ├─ RenderSystemPrompt()
  ├─ RenderUserPrompt(view)
  ├─ await CallLlmAsync(sys, usr, new LlmCallOptions(), ct)   // 调用方填 Seed
  └─ ParseActions(reply, view)
finally → EndCall()
```

`BeginCall` / `EndCall` 由基类保证**配对调用**，调用方在此挂日志 / 性能探针。

**关键不变量**

| 项 | 引擎约束 | 调用方负责 |
|---|---|---|
| SDK 绑定 | **零 vendor 类型**（接口即契约） | 引入 `LLamaSharp` 等 NuGet |
| `Temperature` | 契约默认 `0f` | **不得覆盖** —— 覆盖即破坏回放确定性 |
| `Seed` | 契约留空，由调用方从 `worldSeed` 派生 | 必须填，且必须可复现 |
| 模板 | `RenderSystemPrompt` / `RenderUserPrompt` 抽象 | ChatML / Llama-3-Instruct / … |
| 并发 | 引擎不管 | 调用方持锁（`LLamaContext` 非线程安全）或每主体独立上下文并行 |

> **⚠ `Temperature` 与 `Seed` 为什么"看起来可写"却不能动**：
> `InMemoryDecisionCache` 的核心不变量是"**命中与未命中必须产出相同结果**"。
> 这只在 `Temperature=0` + `Seed=worldSeed` 时成立。调用方一旦覆盖这两项，
> 决策缓存就会**撒谎**（同键两次决策不同），回放结果不可信。

### 3.3 调用方侧实现示例（**不在引擎里**）

```csharp
// 调用方侧 Strategic/LlamaSharpDriver.cs —— 仅示意结构，不是引擎代码
public sealed class LlamaSharpDriver : LlmDecisionDriverBase
{
    private readonly LLamaContext _ctx;               // LLamaSharp 类型只出现在这里
    private readonly SemaphoreSll _gate = new(1, 1); // 非线程安全 → 串行化
    private readonly uint _seed;                      // 从 worldSeed 派生

    public LlamaSharpDriver(int owningAgentId, uint seed)
        : base(owningAgentId) { _seed = seed; }

    protected override string RenderSystemPrompt() => "……";

    protected override string RenderUserPrompt(PerceptionView view)
    {
        // 唯一输入就是 view：ObservedFrom / World.Relation / World.AgentField
        return "……";
    }

    protected override async Task<LlmReply> CallLlmAsync(
        string sys, string usr, LlmCallOptions opts, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            opts.Temperature = 0f;     // 与契约默认一致，不要覆盖
            opts.Seed = _seed;         // 与 worldSeed 派生，不要改成随机
            var text = await Task.Run(() =>
            {
                var ex = new InstructExecutor(_ctx);
                return ex.Infer(BuildChatml(sys, usr), new InferenceParams
                {
                    MaxTokens   = opts.MaxTokens,
                    Temperature = opts.Temperature,
                    Seed        = opts.Seed,
                    AntiPrompts = opts.StopSequences
                });
            }, ct);
            ct.ThrowIfCancellationRequested();
            return new LlmReply { Text = text, Tokens = 0 };
        }
        finally { _gate.Release(); }
    }

    protected override IReadOnlyList<ResolvedAction> ParseActions(
        LlmReply reply, PerceptionView view) { /* 调用方自定义 schema */ }
}
```

### 3.4 LLM ↔ 内置 AI 的切换 —— ⏳ 未实现

> **命名留痕**：草案 §3.4 描述过 `FallbackAiDriver`（LLM 超时 / 模型未加载时
> 自动切回内置 AI）与 `CompositeAiDriver`（战略层 + 战术层合并）。
> **两个类都没有进入引擎。** `LlmUnavailableException` 这个异常类型同样不存在。
>
> 现状：切换逻辑是**调用方的自由**。调用方可以自己在 `LlmDecisionDriverBase` 的派生类里
> 实现 try/catch + 降级，也可以在 `IStrategicScheduler.RunAsync` 里编排。
> 引擎不预设降级策略 —— **不静默降级**（硬约束 5）：引擎宁可让调用方抛错，
> 也不自己吞掉一次 LLM 失败。

### 3.5 模型文件路径 —— ⏳ 未实现

> 草案建议给 `IGameDataPaths` 加 `string LlamaModelPath { get; }`。
> **该字段未加入引擎**：`IGameDataPaths` 当前**只有 `SeedPath` 一个成员**（`TuningPath` 已于 2026-09 随调参一并移出），
> 而它本身就是**引擎不读文件**的配置声明（见硬约束 1）。
> GGUF 路径属调用方部署细节，由调用方自己持有。

---

## 4. 双时间尺度 —— 战术层与战略层

> **核心结论**：关系画像 / 战略意图 = 战略层 LLM 负责；战术层只看 `PerceptionView`，
> 零 LLM。整局 LLM 调用从 ~15,500 降到 ~30–100。

### 4.1 量化动机

| 方案 | 每 tick LLM 调用 | 整局（500 tick, 31 主体） |
|---|---|---|
| 朴素全 LLM | 31 | **15,500 次** ≈ 8.6 小时 |
| 全 LLM + 决策缓存 | 0–31 | ~500 次 |
| **战略/战术分层** | 0–3 | **~100 次** |
| **战略/战术 + 严格触发** | 0–1 | **~30 次** |

LLM 7B Q4 在 RTX 3060 上单次 ~2 s；31×2 s = 62 s/tick 完全无法玩。
**分层是必要的，不是可选优化。**

### 4.2 节奏由游戏制作者注入 —— `IStrategicCadence`

引擎**不写死**战略层节奏（ADR-0012 D5）：

```csharp
public interface IStrategicCadence
{
    /// 战略层触发的 tick 间隔。例：7 天一次朝会 = ticksPerWeek；实时 = 30；回合制 = 1
    int StrategicIntervalTicks { get; }

    /// 该 tick 是否挂起等玩家开朝会
    bool IsPlayerSuspended(int tick);

    /// 该主体本 tick 是否值得跑 LLM（触发条件由游戏制作者决定）
    bool ShouldRunStrategic(int agentId, WorldView view);

    /// 战略 tick 是否到期 —— 默认接口方法
    bool IsStrategicTick(int tick)
    {
        if (StrategicIntervalTicks <= 0)
            throw new SimConfigurationException(
                $"StrategicIntervalTicks must be positive, got {StrategicIntervalTicks}");

        return tick % StrategicIntervalTicks == 0;
    }
}
```

**引擎不替游戏制作者判断"什么时候值得"。**

#### 4.2.1 ⚠⚠ 必读陷阱：`IsStrategicTick` 是**默认接口方法**

> **工程锁在 `LangVersion=9`（C# 9）。默认接口实现（default interface method）需要 C# 8 起的
> 运行时支持，但 C# 9 编译器的实现类**不会**自动继承它** —— 调用即 `MissingMethodException`。**

必须**显式转发**：

```csharp
// ✅ 正确：像 TestSimLoopCouncil.StubCadence 那样显式转发
internal sealed class StubCadence : IStrategicCadence
{
    public int StrategicIntervalTicks { get; set; } = 7;
    public bool IsPlayerSuspended(int tick) => true;
    public bool ShouldRunStrategic(int agentId, WorldView view) => true;

    // C# 9 下接口默认方法不会被继承 —— 显式转发
    public bool IsStrategicTick(int tick)
    {
        if (StrategicIntervalTicks <= 0)
            throw new SimConfigurationException(
                $"StrategicIntervalTicks must be positive, got {StrategicIntervalTicks}");
        return tick % StrategicIntervalTicks == 0;
    }
}
```

> **这是真实的调用方侧陷阱**，不是理论风险：引擎测试
> `ShadowEmpire.Sim.Tests/TestSimLoopCouncil.cs` 里的 `StubCadence` **显式转发了**。
> 漏写不会编译报错，只会在运行到战略 tick 时炸 —— 写完 `IStrategicCadence` 实现，
> **第一件事就是检查 `IsStrategicTick` 有没有转发**。

### 4.3 战略层的并行约定 —— `IStrategicScheduler`

```csharp
public interface IStrategicScheduler
{
    /// 为一批主体并行跑战略决策。
    /// 实现方需自己处理并发/锁（LLM 上下文非线程安全 → 引擎内串行化）。
    Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
        IReadOnlyList<IAgent> candidates,
        SimWorld world,
        CancellationToken ct);
}
```

**引擎编排侧的实际流程**（`SimLoop.SuspendForCouncil`）：

```
SuspendForCouncil(ct):
   1. _world.SnapshotForCouncil()                 // 冻结 view（朝会期间 tick 不增加）
   2. _state = Suspended
   3. candidates = registry.LlmCandidates()       // 引擎硬过滤：2000 → ~20（玩家已被排除）
                    .Where(a => cadence.ShouldRunStrategic(a.Id, view))
   4. _strategicTask = strategic.RunAsync(candidates, _world, ct)
```

**⚠ 第 4 步刻意不包 `Task.Run`** —— 那会引入竞态。"同步启动"的语义要求
`SuspendForCouncil` 返回时 `RunAsync` **已经被调用过一次**（AI 战略与玩家决策同时进行）。
并发策略由 `IStrategicScheduler` 实现方自行决定。

> **命名留痕**：`IAiDriver` **不经过** `IStrategicScheduler`。战略调度器是独立接缝，
> 直接拿到 `SimWorld`（不是 `PerceptionView`）—— 因为战略层本来就要看全局。
> `IAiDriver` 只服务**战术层**与调用方的其他驱动场景。

#### 4.3.0 决策在 Sim Loop 中的落点

`SimLoop`（`sealed`）把上述两个尺度编排进**六阶段**（阶段顺序不可合并）：

```csharp
public sealed class SimLoop
{
    public SimLoop(
        SimWorld world,
        EventRouter router,
        AgentRegistry registry,
        ActionSubmitter submitter,
        IPerceptionViewCache perceptionCache,
        IStrategicCadence cadence,
        IStrategicScheduler strategic,        // 可为 null（无战略层的游戏）
        Dictionary<int, IAiDriver> drivers,
        ImpactPipeline impact = null);        // 可为 null（骨架记账路径）

    public SimLoopState State { get; }        // Running / Suspended / AwaitingAi
    public int CurrentTick { get; }
}
```

**普通 tick**（`StepAsync(ct)` —— 前四阶段 + Decay）：

```
① RunRouting(at)                    → delivered: id → MessageEnvelope[]
② RunPerception(at, delivered)       → views:    id → PerceptionView（走缓存）
③ RunTacticalDecisionAsync(views,ct) → SubmittedActionCount   ← 决策系统全部发生在这里
④ RunImpact()                        → ActionResolvedFact[]
⑥ RunDecay()                         → world.Advance() + InvalidateTick + router/submitter BeginTick
```

**朝会 tick**（战略层插在 ④ 与 ⑥ 之间，状态机驱动）：

```
SuspendForCouncil(ct)                   // Running → Suspended；冻结 view；同步发起 _strategicTask
  → PlayerSubmit(actions)               // Suspended → AwaitingAi；玩家动作进同一队列
  → WaitForStrategicCompletionAsync(ct) // 等 AI；结果按 agentId 升序 SubmitRange
  → RunImpact()                         // 战术 + 战略 + 玩家动作一视同仁
  → EndCouncil()                        // ← SimLoop 的方法：解冻 view + 状态机复位 Running，**不推进 tick**
  → RunDecay()                          // ← SimLoop 的方法：推进 tick
```

> **两个 `EndCouncil()` 不再是同一件事**（2026-09 变更）：
> `SimWorld.EndCouncil()` 只解冻 view + 清 view 缓存；
> `SimLoop.EndCouncil()` 调前者并把 `_state` 写回 `Running`。
>
> **为什么必须有后者**：状态机此前只有 `Running → Suspended → AwaitingAi` 两条边，
> **没有任何路径写回 `Running`**，而 `StepAsync` 与 `SuspendForCouncil` 都要求 `Running`
> —— 于是**一个 `SimLoop` 实例一生只开得成一次朝会**，第二次必抛 `SimConfigurationException`。
> 旧文档曾把"没有 `SimLoop.EndCouncil`"写成设计意图，那只是**当时没人走完第二次**，
> 不是正确设计：ADR-0012 §4 的时序图本就以 `EndCouncil() → RunDecay()` 收尾。
>
> `RunImpact()` 必须排在 `EndCouncil()` **之前** —— 解冻后 `View` 即为非冻结快照，
> 影响结算会读到玩家本不该看到的状态。推进 tick 仍与解冻分成两步，
> 原因见 `04-truth-world-state-system.md` §5。

| 状态迁移前置条件 | 违反时 |
|---|---|
| `SuspendForCouncil` 只在 `Running` | `SimConfigurationException` |
| `PlayerSubmit` 只在 `Suspended` | `SimConfigurationException` |
| `EndCouncil` 不在 `Running` | `SimConfigurationException` |
| `StepAsync` 只在 `Running` | `SimConfigurationException` |

> **六阶段里的"决策"只有第 ③ 步**。第 ⑤ 步（战略）是接缝回调 —— 引擎自己不做
> 任何战略决策，只是**在正确的时机、按正确的候选集**调用调用方实现。

#### 4.3.1 性能基线：2000 主体 / 20 LLM

> **场景**：每局 ~2000 个主体（派系 / 势力 / 关键 NPC），其中仅 ~20 个 `LlmCapable = true`。

| 层 | 候选数 | 每 tick 调用次数 | 备注 |
|---|---|---|---|
| **战术层** | 全部 2000 | **0** LLM | 纯函数，每个主体几十微秒 |
| **战略层 - 装配时** | ~20 | — | `LlmCandidates()`，静态统计，超 50 抛错 |
| **战略层 - 平时** | ~20 | **0** | `ShouldRunStrategic` 返回 false |
| **战略层 - 触发时** | ~20 | **0–20** | 受触发条件控制 |

**单 tick 最坏情况**：20 次 LLM × ~2 s = 40 s 单进程串行。多进程可线性加速。
**全 LLM（反例）**：2000 × 2 s = 4000 s/tick —— 完全不可玩。

**结论**：**`LlmCapable` 过滤是性能硬指标**，不是优化项。

### 4.4 战略层产出：只写关系 / 角色 / 战略动作

战略层 LLM 的**典型产出**（不是细节动作）：

| 动作类型 | 落地形式 | 例子 |
|---|---|---|
| 关系变更 | `RelationChangedFact` 写入世界史 | "宣战"、"结盟" |
| 主体姿态变更 | 主体私有字段（`WorldView.AgentField`） | "积极防御"、"战略进攻" |
| 战略计划 | 主体私有字段 | "三年内统一北方" |

**绝不**产出"追击"、"扎营"、"派一队斥候"这类战术细节 —— 那是战术层的事。
落地路径同样是 `ResolvedAction{ Schema, Payload }`，**引擎不区分"战略动作"和"战术动作"**：
两者进同一个 `ActionSubmitter` 队列，由调用方 `IImpactResolver` 决定含义。

### 4.5 触发条件 —— `ShouldRunStrategic`

```csharp
// 草案里的 ILlmStrategicTrigger / AlwaysTrigger / MajorChangeTrigger **均未实现**。
// 实际形态：它是 IStrategicCadence 上的一个方法，由调用方在同一个类里自行实现。

public sealed class MajorChangeCadence : IStrategicCadence
{
    public int StrategicIntervalTicks => 7;
    public bool IsPlayerSuspended(int tick) => true;

    public bool ShouldRunStrategic(int agentId, WorldView view)
    {
        // 例：关系刚发生变化的主体才值得跑 LLM
        return view.RelationCount > _lastRelationCount(agentId);
    }

    // ... 显式转发 IsStrategicTick（见 §4.2.1）
}
```

**游戏制作者选哪个注入，就用哪个。引擎不替游戏选。**

> **命名留痕**：把"间隔"与"触发条件"合并进同一个 `IStrategicCadence`（而不是拆成
> `ILlmStrategicTrigger` + cadence 两套）是因为它们回答的是同一个问题 ——
> "这个主体在**这个 tick** 值不值得跑 LLM"。拆开反而要维护两份节奏。

---

## 5. `RelationDrivenNode` —— 战术层的核心节点

> **关系 = 战略层 LLM 写，战术层节点读、出动作。零 LLM。**

### 5.1 是什么

`RelationDrivenNode` 是引擎内置行为节点，**不调 LLM、不消耗 PRNG**，
依据"我对眼前这个主体的关系"直接产出动作。

```
眼前的事：A 听见 B 给他发了消息（B 在 ObservedFrom 里）
   ↓
A 倒着遍历 ObservedFrom，跳过自己，查 world.Relation(A, B)
   ↓
命中 hostile → 输出 {"Schema":"declare_war","Payload":"{\"target\":B}"}
```

### 5.2 具体场景

场景：某款朝会制策略游戏，玩家开了 7 天朝会，决定：
- 把 `帝国(玩家) ↔ 叛军(AI)` 关系改成 `hostile`
- 把 `帝国(玩家) ↔ 商会(AI)` 关系改成 `allied`

战略层 LLM 写两条世界史事实（`RelationChangedFact`）：

```
Fact#42  RelationChanged (帝国, 叛军): neutral → hostile
Fact#43  RelationChanged (帝国, 商会): neutral → allied
```

之后 7 天内，战术层每个 tick 不需要 LLM，**`RelationDrivenNode`** 就能让帝国军队
做出所有合理战术决策 ——

- 叛军进入视野 → `declare_war`
- 商会求援 → `send_aid`
- 商会提议结盟 → `send_aid`（`allied` 分支）
- 叛军使者来谈和 → `hostile` 分支照旧触发

**因为"关系 = hostile"已经写在世界史上，战术层只看这个关系就能决策。**

### 5.3 代码（引擎自带）

```csharp
public interface IBehaviorNode
{
    string Id { get; }
    int Priority { get; }    // 数字小者先试

    bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                 out IReadOnlyList<ResolvedAction> actions);
}

public sealed class RelationDrivenNode : IBehaviorNode
{
    public RelationDrivenNode(
        string hostileAction = "declare_war",
        string alliedAction = "send_aid",
        string tradeAction = "open_trade");

    public string Id => "relation_driven";
    public int Priority => 100;
}
```

**`TryFire` 的真实行为**（引擎实现要点）：

1. `view.World == null` ⇒ 不触发
2. `observedFrom` 为 null / 空 ⇒ 不触发
3. **从后往前**遍历 `observedFrom`（最近的说话人优先），跳过 `other == agentId`
4. `world.Relation(agentId, other)` 返回 null ⇒ 跳过（让其他节点处理）
5. `switch (rel.Kind)`：
   - `"hostile"` → `hostileAction`，触发
   - `"allied"` → `alliedAction`，触发
   - `"trade"` → `tradeAction`，触发
   - **`neutral` / 任何未知值 → `continue`**（继续往前找；找完都不中则返回 false）
6. Payload 恒为 `{"target":<other>}`（不变文化的 `string.Format`）

> **"中立不决策"是刻意的不对称**：中立关系下强行产出动作 = 引擎替游戏做外交决策。
> 返回 `false` 让后续节点（或 `IdleNode` 的 `no_op`）接手。

### 5.4 关系从哪里来？

| 来源 | 谁写 | 何时写 |
|---|---|---|
| **LLM 战略层** | 调用方 `IStrategicScheduler` → `ResolvedAction` → Impact | 每 `StrategicIntervalTicks` 会议 |
| **ImpactResolver** | 调用方注入的 `IImpactResolver` | 事件落地自动衍生（被攻击 → 关系恶化） |

**前者 = 玩家定性**；**后者 = 世界自演化**。两者都写到 `RelationChangedFact`，进世界史。
战术层只管查。

### 5.5 引擎自带的四个节点

| 节点 | `Id` | `Priority` | 触发条件 | 输出 `Schema` |
|---|---|---|---|---|
| `ReactiveDefendNode` | `"reactive_defend"` | **10**（最高） | `agentId == selfAgentId` 且 `world.AgentField(agentId, "in_danger").SizeBytes != 0` | `retreat`（payload `{"reason":"in_danger"}`） |
| `ThreatResponseNode` | `"threat_response"` | 50 | `observedFrom` 非空，取**最后一个**发件人（若是自己则跳过），**无条件**反击 | `counter_attack`（payload `{"target":<last>}`） |
| **`RelationDrivenNode`** | `"relation_driven"` | 100 | 倒序遍历 `observedFrom` 命中 `hostile`/`allied`/`trade` | 构造函数三参之一 |
| `IdleNode` | `"idle"` | `int.MaxValue`（最后） | **无条件永远触发** | `no_op`（payload `{}`） |

**⚠ `ReactiveDefendNode` 不解析 HP 数值** —— 引擎里没有任何"血量"概念。
调用方把"濒危"判定结果写进 `AgentField(agentId, "in_danger")`，节点**只读这个标记**。
这是硬约束 1（引擎不认识游戏概念）的直接体现：引擎不猜 30% 血量该怎么算。

> **命名留痕**：草案里列过的 `OpportunityNode` / `DiplomacyNode` / `IdleWanderNode`
> **均未实现**。它们需要引擎理解"脆弱邻居"、"友好度"等游戏概念 —— 与硬约束冲突。
> 需要就在调用方写自己的 `IBehaviorNode`（接口是公开的，调用方可自由扩展）。

### 5.6 `BuiltinAiDriver`

```csharp
public sealed class BuiltinAiDriver : IAiDriver
{
    public BuiltinAiDriver(int owningAgentId, IEnumerable<IBehaviorNode> nodes);
    public int NodeCount { get; }
    public int OwningAgentId { get; }
}

public sealed class IdleNode : IBehaviorNode { }      // Id="idle", Priority=int.MaxValue
```

行为：

| 情况 | 结果 |
|---|---|
| `nodes` 为空 | 构造抛 `SimConfigurationException` |
| 节点按 `(Priority asc, Id 序数)` 稳定排序 | 排序在**构造函数**里做一次 |
| 首个 `TryFire` 返回 true 的节点胜出 | `Task.FromResult(actions)` —— 零 LLM |
| 遍历中 `ct` 被取消 | `Task.FromCanceled` |
| **全部节点都不触发** | **抛 `SimConfigurationException`**（消息提示"Add an IdleNode for fallback"） |

**⚠ 没有 `IdleNode` 就会抛错** —— 引擎**不**静默产出空动作集（硬约束 5）。
战术层必须保证"任何 view 都至少有一个节点能决策"。

---

## 6. 缓存

> 引擎里有**三个**缓存，它们是三件不同的事，别混：

| 缓存 | 接口 | 生命周期 | 作用 |
|---|---|---|---|
| 决策缓存 | `IDecisionCache` | 跨 tick | 复用"同一情境下的同一决策"，省 LLM 调用 |
| 目标画像 | `ITargetProfileProvider` + `DisposableTargetProfileCache` | **单次决策内** | 省 prompt 组装 |
| 感知视图 | `IPerceptionViewCache` | 单 tick | 省 2000 次视图重建 |

### 6.1 决策缓存 `IDecisionCache`

```csharp
public readonly struct DecisionCacheKey : IEquatable<DecisionCacheKey>
{
    public readonly int AgentId;
    public readonly int Tick;
    public readonly ulong ViewHash;     // 世界投影哈希
    public readonly ulong PromptHash;   // prompt 内容哈希

    public DecisionCacheKey(int agentId, int tick, ulong viewHash, ulong promptHash);
}

public interface IDecisionCache
{
    bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions);
    void Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions);
}

public sealed class NullDecisionCache : IDecisionCache
{
    public static readonly NullDecisionCache Instance;   // 永不命中
}

public sealed class InMemoryDecisionCache : IDecisionCache
{
    public InMemoryDecisionCache(int maxEntries = 4096);  // <= 0 抛 SimConfigurationException
    public int HitCount { get; }
    public int MissCount { get; }
    public int Count { get; }
    public void Clear();
}

public static class DecisionCacheKeys
{
    public static DecisionCacheKey Build(
        int worldSeed, int agentId, int tick, ulong viewHash,
        string systemPrompt, string userPrompt);
}
```

**两个必守的不变量**

| # | 不变量 | 为什么 |
|---|---|---|
| 1 | 缓存键**必须含 `worldSeed`** | 防止跨存档污染 —— 同一 prompt 在不同存档里是两个不同的决策 |
| 2 | 缓存键**必须含 `PromptHash`** | prompt 变了而 view 没变 = 决策前提变了，必须重算 |

**核心不变量：命中与未命中必须产出**相同**结果。**
这只在 `Temperature=0` + `Seed=worldSeed` 时为真（§3.2）。
若调用方覆盖了这两项，缓存就**撒谎** —— 回放不可信。

**容量行为**：`Put` 时若 `_map.Count >= _maxEntries` ⇒ **整表清空**（不是 LRU）。
源码注释的理由：LRU 需要访问序，收益不抵复杂度。

**用途**

1. **回放** —— 同一 tick 重跑时命中
2. **多视角观察** —— 旁观者模式（不消耗 LLM 配额）
3. **调试** —— UI 可以"复看"某次决策的 LLM 输入

### 6.2 目标画像 `ITargetProfileProvider`

> **结论：采用"可丢弃缓存"，不写世界史。** 画像能从世界史派生，缓存只是性能优化；
> 缓存丢了重算，结果必须一致。

```csharp
public sealed class TargetProfile
{
    public int TargetId { get; set; }
    public string Relation { get; set; }                               // 关系标签
    public IReadOnlyDictionary<string, PayloadRef> Fields { get; set; } // 路径 → 字段
    public string RecentHistory { get; set; }                           // 自由文本摘要
    public ulong SourceViewHash { get; internal set; }                  // 由缓存填写
}

public interface ITargetProfileProvider
{
    /// 为 (观察者, 目标) 构造画像；无信息返回 null
    TargetProfile Build(int observerId, int targetId, WorldView view);
}

public sealed class DisposableTargetProfileCache : ITargetProfileProvider
{
    public DisposableTargetProfileCache(ITargetProfileProvider inner, WorldView view);
    public int BuildCount { get; }
    public int HitCount { get; }
    public void Dispose();
}
```

**⚠ 一次性缓存 —— 这是 ADR-0010 D8 的刻意设计**

| 性质 | 说明 |
|---|---|
| **构造时捕获** | ctor 立刻算 `view.ComputeHash()` 存下 |
| **世界一变就抛** | `Build` 时若 `view.ComputeHash() != _viewHash` ⇒ `SimConfigurationException` |
| **每次决策新建** | 朝会结束 / 战略决策完成时调 `Dispose()` 丢弃全部画像 |
| **比"按 tick 失效"更严** | 同一 tick 内若主体 A 的决策落地了事实，主体 B 也不该看到过期画像 |

**为什么这么严**：跨 tick 复用画像 = **LLM 拿着过期认知决策** —— "AI 记得三年前的事"。
而且同一 tick 内复用会让**主体之间互相偷看**：先决策的主体能看到后决策主体本不该知道的新事实。
画像是**派生数据**，重建成本可接受（LLM 决策本就低频）。

> **命名留痕**：草案 §6 的 `ITargetProfileCache.GetOrCompute` /
> `NoOpTargetProfiles` / `LruTargetProfiles` / `TargetProfile.Summary` / `ComputedAt`
> **全部不存在**。实际形态是 `ITargetProfileProvider.Build`（返回 `null` 即"无信息"）+
> `DisposableTargetProfileCache`（一次性包装）。**没有 LRU 版本** —— 那与 D8 的
> "一次性"语义直接矛盾。

**与决策系统的衔接**：画像仅在**战略层**使用（调用方在 `IStrategicScheduler` 里自行取用）。
战术层不读画像 —— `RelationDrivenNode` 只查 `World.Relation` 快照。

### 6.3 感知视图缓存 `IPerceptionViewCache`

```csharp
public interface IPerceptionViewCache
{
    /// 取 (agentId, tick, viewHash) 的缓存视图。未命中调用 build 重建并写入。
    PerceptionView GetOrBuild(int agentId, int tick, ulong viewHash,
                               Func<PerceptionView> build);

    /// tick 推进时调用 —— 清空当前 tick 的缓存
    void InvalidateTick(int tick);

    /// 调试用 —— 当前缓存条目数
    int Count { get; }
}

public sealed class TickScopedViewCache : IPerceptionViewCache
{
    public TickScopedViewCache();
}
```

**缓存键**：`agent(32) | tick(32) | viewHash 低 16 位(16)` 三段拼成一个 `ulong`。

| 性质 | 说明 |
|---|---|
| **tick 切换即清** | `GetOrBuild` 发现 `tick != _currentTick` 时先 `Clear()`（防御性） |
| **同 tick 内 viewHash 变了也失效** | 这是世界状态变更的**正确语义** —— 不允许拿过期视图决策 |
| **不是 LRU** | 简单 `Dictionary`，初始容量 2048；长局 + 内存敏感时调用方可注入自己的实现 |
| `InvalidateTick` | 只在 `tick == _currentTick` 时清 |

`SimLoop.RunDecay()` 是引擎里**唯一**调 `InvalidateTick` 的地方。

---

## 7. 战术层 2000 主体性能预算

> **场景**：每局 ~2000 个主体（其中 ~20 个 `LlmCapable=true`），战术层每 tick
> 跑 2000 次 `BuiltinAiDriver.DecideAsync`。本节给战术层设**性能护栏**。

### 7.1 战术层单 tick 成本构成（估算）

| 操作 | 单位耗时 | 2000 主体/tick | 单 tick 总耗时 |
|---|---|---|---|
| `BuiltinAiDriver.DecideAsync` 调用 | ~10 μs | 2000 | 20 ms |
| 行为节点遍历（平均 5 节点/主体） | ~5 μs | 10,000 | 50 ms |
| `RelationDrivenNode` 查 `WorldView.Relation` | ~3 μs | 2000 | 6 ms |
| `ResolvedAction` 入队 | ~2 μs | 2000×N 动作 | 4 ms + N×2 ms |
| PRNG 租出 / 冷启动 | ~5 μs | 2000 | 10 ms（装配后预热 → 0） |
| **战术层总开销** | | | **~90 ms** |

> 表中"锁争用"一行已删除 —— `ActionSubmitter` **不持锁**（见 §9），
> 战术层 2000 主体是单线程顺序遍历。

### 7.2 性能对比表

| 主体数 | 战术层单 tick | 60 tick | 一局（500 tick） |
|---|---|---|---|
| 200 | 9 ms | 540 ms | 4.5 s |
| 500 | 23 ms | 1.4 s | 11.5 s |
| **2000** | **~95 ms** | **~6 s** | **~50 s** |
| 5000 | ~230 ms | 13.8 s | 115 s |

**结论**：战术层 2000 主体单 tick ~95 ms **可接受**（远低于战略 LLM 的 40 s）。
但有 5 个"看不见的陷阱"必须预先设计。

### 7.3 五个陷阱与对策

#### 陷阱 #1 ⚠️ `PerceptionView` 每次重建

若战术层每 tick 都为 2000 主体**重新构建** `PerceptionView`，
每次 `GetOrBuild` 未命中都要重新过滤投递 + 拼 `ObservedFrom` + 取 `WorldView`：

| 操作 | 单位耗时 | 2000× | 总计 |
|---|---|---|---|
| `TickScopedViewCache.GetOrBuild`（未命中） | ~200 μs | 2000 | 400 ms |
| 世界投影引用 / `ComputeHash` | ~50 μs | 2000 | 100 ms |
| `ObservedFrom` 去重排序 | ~30 μs | 2000 | 60 ms |
| **总开销** | | | **~560 ms** |

**对策** —— `IPerceptionViewCache.GetOrBuild(int, int, ulong, Func<PerceptionView>)`：
命中即返回，**不重建**。缓存键含 `viewHash` —— 世界变了才失效。
引擎头注（`PerceptionViewCache.cs`）给出的口径是 2000 次查找 ~5 ms、约 **80× 加速** ——
**注意那是引擎注释里的估算，本仓库没有任何基准测试支撑它**（§12 无对应用例）。
真要用它做容量规划，请先自己测。

> **⚠ 签名变了**：草案让 `GetOrBuild` 直接收一个解释器对象 + 一个 `SimWorld`，
> 由缓存自己去重建视图。现在**那两个参数都已不存在** ——
> 引擎**只认** `(int agentId, int tick, ulong viewHash, Func<PerceptionView> build)`。
> 重建逻辑由调用方（`SimLoop.RunPerception`）包在 lambda 里传进来。

#### 陷阱 #2 ⚠️ `WorldView.Relation` 查询

2000 主体互相查询关系，关系表可达 4,000,000 单元：

```
6000 queries / tick（每主体平均被查 3 次）× 5 μs = 30 ms / tick
```

**对策** —— `RelationKey` 强类型 `ulong`（声明见
[`04-truth-world-state-system.md` §3](./04-truth-world-state-system.md)）：
`WorldView.Relation` 内部走 `Dictionary<RelationKey, Relation>.TryGetValue`，**无装箱**。

**禁止** `Tuple<int,int>` 作 key —— hash 慢且装箱。

#### 陷阱 #3 ⚠️ `WorldView` 缓存失效过频

若 Impact 阶段每次 `Append` 都让 `WorldView` 缓存失效：

```
4000 mutations / tick × cache invalidation = 4000 × 50 μs = 200 ms / tick ← 灾难
```

**对策**（已落在 `SimWorld` 里）：

- `WorldView` 缓存**只在** `SimWorld.Advance()` 时清
- `Append` 只写世界史，**不**触发 view 重算
- 朝会期间 `View` 返回**冻结快照**（`SnapshotForCouncil`），进一步压住抖动

> **⚠ `ComputeHash()` 的覆盖面（2026-09 变更）**：`WorldView.ComputeHash` 覆盖
> `At` + 关系集合 + **主体私有字段集合**（按 subjectId 升序 + 字段名序数升序排序），
> 三段之间有分隔标记。
>
> 此前**只覆盖 `At` + 关系集合**，而 `viewHash` 同时是 `TickScopedViewCache` 与
> `DecisionCacheKey` / `DisposableTargetProfileCache` 的失效依据 —— 于是
> 「主体间只落地 `AgentField` 事实」不改变哈希，画像缓存声称的
> "世界一变就抛错，否则主体间互相偷看"护栏**静默失效**。
> 调用方若**不**希望某类字段影响决策缓存，现在需要自己另建键，不能再靠
> "引擎不哈希它"来达成。

#### 陷阱 #4 ⚠️ `ActionQueue` 排序

4000 元素排序：`O(n log n)` ≈ 24 ms / tick —— **可接受**。
但 `Seq` **不能**用 `Dictionary` 派生。

**对策** —— `Seq` 是提交器内部的单调 `int`，由 `BeginTick` 每 tick 重置为 0。
`RunImpact` 的骨架路径用 `ImpactPipeline.CompareActions` 排序 `(seq, agentId, schema 序数)`。

#### 陷阱 #5（已解决）⚠️ PRNG 冷启动 spike

首次访问每个主体的 PRNG 流会触发 FNV-1a 派生 + splitmix32 拉 sfc32 状态，
2000 主体集中在 tick 1 构造会触发 ~50 ms spike。

**对策** —— `SimRngWarmer`（见 §8）。

### 7.4 性能护栏清单

| # | 护栏 | 引擎责任 | 状态 |
|---|---|---|---|
| 1 | `IPerceptionViewCache` 默认实现 | 必须 | ✅ `TickScopedViewCache` |
| 2 | `RelationKey` 是 `ulong` 强类型 | 必须 | ✅ `RelationKey.cs` |
| 3 | `WorldView` 缓存只在 `Advance` 清 | 已隐含 | ✅ `SimWorld` |
| 4 | `IActionSubmitter.SubmitRange(IEnumerable)` 批量 API | 必须 | ✅ `ActionSubmitter` |
| 5 | PRNG 流预热 | 必须 | ✅ `SimRngWarmer`（**不是** `ISimLoop.PrimeAgents`） |

> **命名留痕**：草案 §8.4 写的 `SimLoop.PrimeAgents(IAgentRegistry)` **不存在**，
> `ISimLoop` 接口本身也不存在。预热是**独立的一次性装配动作**：
> `new SimRngWarmer(worldSeed).PrimeAll(registry.All(), streamNames)`。

### 7.5 数字汇总

```
总 tick 时间预算: ~545 ms
├─ 战术层 BuiltinAiDriver:    90 ms  (17%)  ← 主要
├─ PerceptionView (缓存命中):  5 ms  (1%)   ← 缓存是关键
├─ WorldView 派生 (Advance): 200 ms  (37%)  ← 一次性成本
├─ ActionQueue 排序:         24 ms  (4%)
├─ Impact 阶段 (4000 决议): 150 ms  (28%)  ← resolver 主导
└─ Routing / Decay:           29 ms  (5%)   ← 可忽略

vs 战略 LLM: 40,000 ms (占 99%) ← 真正瓶颈
```

> **结论**：即使最坏情况，战术层 ~95 ms / tick **可接受**。
> **战略 LLM 才是性能瓶颈**，战术层的优化优先级低。但 5 个陷阱必须**预先防**。

---

## 8. PRNG 与决策系统

### 8.1 分域流

`SimRNG` 按 `(worldSeed, streamName)` 派生独立流（sfc32）。已文档化的域：

| `streamName` | 用途 |
|---|---|
| `"routing"` | 事件路由判定 |
| `"perception"` | 感知 / 情报可见性 |
| `"decision-tactical"` | 战术层决策 |
| `"decision-strategic"` | 战略层决策 |
| `"impact"` | 影响求解 |
| `"world"` | 世界创建过程性随机 |

**分域流必须长期持有，不可每次调用重建** —— 重建即破坏可复现性。

> **⚠ 草案 §8 写的 `SimRNG(streamName: "decision")` 单域流已细化为
> `"decision-tactical"` / `"decision-strategic"` 两条**。
> 原因是 Sim Loop 六个阶段各自有 PRNG 需求，战术层每 tick 消耗、战略层每
> `StrategicIntervalTicks` 消耗 —— 混在一条流里会导致"加一次战略调用，
> 战术层后续行为全变"。

**决策层的 PRNG 纪律**：

| 规则 | 说明 |
|---|---|
| 引擎自带的**全部**行为节点**不消耗** PRNG | 纯函数；`BuiltinAiDriver` 的 PRNG 消耗 = 0 |
| `LlmDecisionDriverBase` **不消耗** PRNG | 随机性由 `Temperature` / `Seed` 承担，不是 PRNG 流 |
| 决策**不得**读全局 RNG | 只能读 `IAgent.RngStream`（主体专享） |
| 需要随机选择的节点由调用方自己实现 | 调用方在自己节点的 `IBehaviorNode` 里用 `RngStream` |

```csharp
// ❌ 反例
var x = new Random().NextDouble();          // BCL RNG —— 硬约束 2 禁止
// ✅ 正例：主体专享分域流，由 IAgent.RngStream 提供，长期持有
var y = agent.RngStream.NextFloat(0f, 1f);
```

### 8.2 `SimRngWarmer`

```csharp
public sealed class SimRngWarmer
{
    public SimRngWarmer(int worldSeed);   // worldSeed == int.MinValue 抛 ArgumentException

    /// 预热指定主体指定域名的 PRNG 流。
    /// 返回 true = 本次实际预热；false = 已预热（idempotent）。
    public bool Prime(int agentId, string streamName);

    /// 批量预热 —— 装配阶段一次性预热所有主体的所有常用流。返回实际预热条数。
    public int PrimeAll(IEnumerable<IAgent> agents, IEnumerable<string> streamNames);

    public int WarmedCount { get; }
}
```

| 性质 | 说明 |
|---|---|
| **流命名** | `"agent.<id>.<streamName>"` —— 与 `IAgent.RngStream` 的约定一致 |
| **幂等** | `(agentId, streamName)` 去重；重复 `Prime` 返回 `false` |
| **不消耗 entropy** | 只调 `new SimRNG(...)` 做派生，**不调 `NextRaw()`** |
| **用途** | 把 tick 1 的 ~50 ms 冷启动 spike 摊到装配期 |

---

## 9. 提交动作 —— `IActionSubmitter`

决策系统**不直接修改世界**。它把动作提交给 `IActionSubmitter`，由 Sim Loop 的影响阶段统一落地：

```csharp
public interface IActionSubmitter
{
    void Submit(ResolvedAction action);
    void SubmitRange(IEnumerable<ResolvedAction> actions);
    int Count { get; }
    IReadOnlyList<ResolvedAction> DrainForImpact();
}

public sealed class ActionSubmitter : IActionSubmitter
{
    public ActionSubmitter();
    public void BeginTick(int tick);
}
```

| 性质 | 说明 |
|---|---|
| **`Seq` 由提交器赋值** | `Submit` / `SubmitRange` 覆盖写入 `action.Seq = _seq++`，决策侧不用管 |
| **`BeginTick` 重置 `Seq`** | tick 切换时 `_seq = 0` |
| **`BeginTick` 抛错** | 若上一 tick 有未 flush 的动作 ⇒ `SimConfigurationException`（不静默丢数据） |
| **`SubmitRange` 预估容量** | `ICollection` 输入时先抬 `Capacity`，省掉 List 翻倍 |
| **`DrainForImpact()` 返回快照** | `ToArray()` 后清内部队列；调用方拿到稳定副本，后续 `Submit` 不影响它 |
| **`null` 元素** | `Submit` 抛 `ArgumentNullException`；`SubmitRange` 跳过 |

**⚠ 不持锁** —— 决策层通常单线程跑（Sim Loop 每 tick 顺序遍历主体），
本类**无锁**。调用方若并行决策，**须自己注入同步实现**。

**好处**

- 决策阶段是"只读 + 收集"，"真改世界"统一在影响阶段做
- 决策可被"全部撤销" —— 影响阶段前的 cancel 不留副作用
- 测试更简单 —— 决定驱动只需检查"它提交了什么"，不用 mock 世界状态

---

## 10. 与 LLamaSharp 的工程边界

> **实施修正**：初版此表写「引擎唯一绑 LLamaSharp」，与硬约束 1（零 NuGet）冲突。
> 现为**引擎零 vendor 类型，调用方绑 LLamaSharp**。

| 关注点 | 引擎责任 | 调用方责任 |
|---|---|---|
| LLM SDK | **零 vendor 类型**（`IAiDriver` / `LlmCallOptions` 即全部契约） | 引入 `LLamaSharp` NuGet 并覆写 `CallLlmAsync` |
| 模型文件路径 | **不感知**（`IGameDataPaths` 未加字段） | 自行持有 GGUF 路径 |
| `LLamaContext` 生命周期 | **不感知** | 单例 + 持锁（或每主体独立上下文） |
| Prompt 模板 | `RenderSystemPrompt` / `RenderUserPrompt` 抽象 | ChatML / Llama-3-Instruct / … |
| Token 预算 | `LlmCallOptions.MaxTokens` 默认 1024，可改 | 运行时监控 |
| 输出解析 | `ParseActions(LlmReply, PerceptionView)` 抽象 | 实现自己的 schema + 容错 |
| 降级策略 | **不提供**（见 §3.4） | 自己写 |
| 多进程并行 | 不感知 | 启动多个进程 |
| 速率限制 / 成本核算 | 不感知 | 资源监控 |

---

## 11. 调用方侧落地陷阱（务必检查）

| # | 陷阱 | 后果 | 对策 |
|---|---|---|---|
| 1 | **`IStrategicCadence.IsStrategicTick` 是默认接口方法**，`LangVersion=9` 下实现类**不继承** | 调用即 `MissingMethodException`，**编译不报错** | **显式转发**（§4.2.1） |
| 2 | **`PerceptionEvent.Message` 在 SimLoop 路径下恒为 null** | 把它当 `MessageEnvelope` 用 → 空引用 / 误判 | 走 SimLoop 时只读 `Tick` + `Payload`（§2.1） |
| 3 | **`BuiltinAiDriver` 无 `IdleNode` 会抛** | 某 tick 全节点不触发 → `SimConfigurationException` | 节点链末尾必挂 `IdleNode`（§5.6） |
| 4 | **覆盖 `LlmCallOptions.Temperature` / `Seed` 破坏回放** | 决策缓存撒谎，回放不一致 | 保持 `0f` + `worldSeed` 派生（§3.2） |
| 5 | **`LlmCandidates()` 已排除玩家** | 玩家主体永远不进战略层 | 玩家走 `SimLoop.PlayerSubmit`（§2.1.2） |
| 6 | **`DisposableTargetProfileCache` 单次决策内换 view 会抛** | 主体间决策顺序不同 → 行为不同 | 一次战略决策全程用同一个 view 实例（§6.2） |
| 7 | **`IAiDriver` 没有 `DecisionContext`** | 想在驱动里拿 PRNG / 提交器 → 编译不过 | 用 `view` + 构造时注入的依赖（§2.3） |
| 8 | **`ActionSubmitter` 无锁** | 并行决策 → `List.Add` 竞态 | 决策保持串行，或注入同步实现（§9） |

---

## 12. 测试要点

| 测试 | 断言 |
|---|---|
| `AgentRegistry` 重复 id | 抛 `SimConfigurationException` |
| `AgentRegistry` LLM 候选超上限 | 抛 `SimConfigurationException`（默认 50） |
| `LlmCandidates()` 顺序 | 按 `Id` 升序（硬约束 6） |
| `LlmCandidates()` 玩家排除 | `IsPlayer=true` 的主体不在结果里 |
| `BuiltinAiDriver` 空节点链 | 构造抛 `SimConfigurationException` |
| `BuiltinAiDriver` 全部节点不触发 | `DecideAsync` 抛 `SimConfigurationException` |
| `BuiltinAiDriver` 挂 `IdleNode` | 永远返回 `Schema="no_op"`、`Payload="{}"` |
| `RelationDrivenNode` 关系 = `hostile` | 产 `declare_war`（或构造函数指定 schema），**不调 LLM** |
| `RelationDrivenNode` 关系 = `neutral` | **不产出**，让后续节点处理 |
| `ReactiveDefendNode` 无 `in_danger` | 不触发 |
| `TickScopedViewCache` 同 tick 同 viewHash | 第二次命中（`build` 不再执行） |
| `TickScopedViewCache` 同 tick viewHash 变 | 失效重建 |
| `TickScopedViewCache` tick 切换 | 清空后重建 |
| `SimRngWarmer.Prime` 重复调用 | 第二次返回 `false`，`WarmedCount` 不变 |
| `InMemoryDecisionCache` 同键 | `HitCount++`，不进 LLM |
| `InMemoryDecisionCache` 满容量 | 整表清空（非 LRU） |
| `DecisionCacheKeys.Build` 换 worldSeed | `PromptHash` 不同 ⇒ 键不同 |
| `DisposableTargetProfileCache` view 变了 | 抛 `SimConfigurationException` |
| `ActionSubmitter.BeginTick` 有未 flush 动作 | 抛 `SimConfigurationException` |
| `ActionSubmitter.Seq` | tick 内单调递增，`BeginTick` 后归零 |
| **`IsStrategicTick` 显式转发** | `StrategicIntervalTicks=7` ⇒ tick 0/7/14 真、tick 3 假 |
| **`IsStrategicTick` 间隔 ≤ 0** | 抛 `SimConfigurationException` |
| **`LlmCapable=false` 硬过滤** | **该主体绝不被加进战略层候选集（即使 `ShouldRunStrategic=true`）** |
| **`LlmCapable=true` 但 `ShouldRunStrategic=false`** | **不进候选集，不调 LLM** |
| **单 tick 最大 LLM 调用** | **≤ `MaxLlmCapableAgents`（默认 50）** |
| PRNG 隔离 | 决策流变化不影响 impact / perception / routing 流 |

---

## 13. 未实现 / 已迁出引擎（留痕清单）

> 本节列的是**草案写过、但没有进入引擎**的东西。它们的去向分三类：
> **已整体迁出引擎（2026-09）** / **草案未实现** / **被另一个抽象取代**。
> 任何一条都不该再按草案正文里的签名写代码。

### 13.1 已整体迁出引擎（2026-09）

这些类型**属游戏层领域语义**，引擎不再预设（随自治主体重构一并迁出）。
**留痕的意义**：记住"它们曾经属于引擎、现在是**刻意的缺席**"，
防止有人看到缺口就顺手补回来。

| 类型 | 去向 |
|---|---|
| `AutonomousFactionAgent` | 已整体迁出引擎（2026-09） |
| `AutonomyTuning` | 已整体迁出引擎（2026-09） |
| `PerceptionLedger` | 已整体迁出引擎（2026-09） |
| `IPerceptionInterpreter` | 已整体迁出引擎（2026-09）；引擎侧的同类职责是 `IPerceptionViewCache` |
| `PerceptionSignal` | 已整体迁出引擎（2026-09） |
| `IResolutionFactory` | 已整体迁出引擎（2026-09）；引擎侧的同类职责是 `IActionTranslator` |
| `StrategicIntent` / `StrategyKind` | 已整体迁出引擎（2026-09） |
| `KConfig` | 已整体迁出引擎（2026-09） |

> 引擎现在只持有**最小**的 `IAgent` / `ITickAwareAgent` / `ILlmCapableAgent` 三个契约。

### 13.2 被 `ITarget` 统一取代（已删除）

| 被删类型 | 说明 |
|---|---|
| `ITargetStateProvider` | 引擎**不评估**目标是否有效 —— 该判断调用方做 |
| `TargetRetraction` / `RetractionTrigger` | 撤回逻辑整体删除（`EventEngine` 构造函数现为 `EventEngine(world, history, reader)` 三参） |
| `TargetRole` | 引擎不再区分 Primary / Bystander |
| `SubjectRef` / `RefKind` / `TargetRef` | 三套独立引用机制统一为 **`ITarget`（`string Id`）** |

> `ITarget` 只要求 `string Id` —— 引擎不识别 NPC / 集团 / 国家 / 城市任何分类。

### 13.3 草案未实现（引擎中不存在）

| 草案条目 | 状态 |
|---|---|
| `DecisionContext`（`Rng` / `PublicState` / `Submitter` / `Logger` / `MaxActions` / `Budget`） | ❌ 从未进入引擎 |
| `IDecisionDriver` | ❌ 真实名字是 **`IAiDriver`** |
| `RuleBasedDriver` / `BehaviorTreeDriver` / `UtilityAIDriver` | ❌ 引擎不提供通用决策框架 |
| `FallbackAiDriver` / `CompositeAiDriver` / `LlmUnavailableException` | ❌ 降级策略留给调用方 |
| `ITargetProfileCache` / `NoOpTargetProfiles` / `LruTargetProfiles` | ❌ 由 `ITargetProfileProvider` + `DisposableTargetProfileCache` 取代 |
| `ILlmStrategicTrigger` / `AlwaysTrigger` / `MajorChangeTrigger` | ❌ 并入 `IStrategicCadence.ShouldRunStrategic` |
| `OpportunityNode` / `DiplomacyNode` / `IdleWanderNode` | ❌ 需要引擎理解游戏概念；调用方可自行实现 `IBehaviorNode` |
| `IGameDataPaths.LlamaModelPath` | ❌ 未加字段 |
| `ISimLoop` / `SimLoop.PrimeAgents(registry)` | ❌ 预热由独立的 `SimRngWarmer` 承担 |
| `PerceptionView.Memory` / `MemorizedFact` / `AgentMemoryView` | ⏳ ADR-0013 草案，未实现（§2.2.1） |
| `IPersonalityDerivation` / `MemoryFactRecorded` / `MemoryFactExpired` | ⏳ 同上 |

### 13.4 ADR-0013（草案 · 未实现）

> 正式文档：[ADR-0013 · 主体记忆 = 世界事实的 per-agent 派生](./adr-0013-agent-memory-as-world-derivation.md)
> **状态：草案。** 提出的 `PerceptionView.Memory` / `MemorizedFact` / `AgentMemoryView` /
> `IPersonalityDerivation` / `MemoryFactRecorded` / `MemoryFactExpired` **全部 ⏳ 未实现**。
> 该 ADR 正文里的签名（含 `AgentId` / `Tick` 类型）同样**不适用于当前代码**。
> 当前"主体记忆"由调用方的 `PerceptionLedger` 承担。

---

## 14. 待澄清问题

1. LLM 调用的"工具调用（function calling）"是否要进 `LlmCallOptions`？
   建议：**作为调用方的 `ParseActions` 内部实现**，不进引擎契约 —— 引擎不解析 LLM 输出。
2. `IBehaviorNode.Priority` 排序键冲突怎么办？
   **已解决**：`(Priority asc, Id 序数)` 稳定排序，在 `BuiltinAiDriver` 构造时做一次。
3. 是否需要"玩家接管"模式？
   **已支持**：`ILlmCapableAgent.IsPlayer = true` 即被引擎排除出 LLM 候选集，
   玩家动作通过 `SimLoop.PlayerSubmit(actions)` 进同一队列 —— 与 AI 决策同等地位。

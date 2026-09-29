---
title: 接缝速查表
---

# 接缝速查表

一页看完：你必须实现什么、引擎提供什么、哪些是抽象基类。

## 必须由你实现

### `WorldState`（抽象类，3 个 override）

```csharp
public abstract class WorldState
{
    public abstract int  Seed { get; }
    public abstract int  CurrentTick { get; set; }
    public abstract object GetEntity(string entityId);
}
```

`GetEntity` 返回的实体：条件系统能读的字段必须是 `public float` / `public double` / `public int`。

### `IAgent`

```csharp
public interface IAgent
{
    int Id { get; }
    BehaviorCatalog Catalog { get; }
    SimRNG RngStream { get; }                       // ★ 字段里长期持有
    void OnPerception(PerceptionEvent evt);         // 相位 1 · 感知
    void TickIntent(int tick);                      // 相位 2 · 起意
}
```

### `IMessageRouting`

```csharp
public interface IMessageRouting
{
    DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
}
```

返回 `null` = 该 listener 不可达。

### `IImpactResolver`

```csharp
public interface IImpactResolver
{
    ImpactResult ApplyImpact(ITarget target, ImpactEvent impact);
}
```

## 完整链路还需要

```csharp
// 动作 → 冲击事件的翻译。返回 null = 不进入结算
public interface IActionTranslator
{
    ImpactEvent Translate(ResolvedAction action, WorldView view);
}

// int → ITarget
public interface ITargetLookup
{
    ITarget Get(int agentId);
}

// 每主体的战术决策
public interface IAiDriver
{
    int OwningAgentId { get; }
    Task<IReadOnlyList<ResolvedAction>> DecideAsync(PerceptionView view, CancellationToken ct);
}

// 战略层：何时跑
public interface IStrategicCadence
{
    int StrategicIntervalTicks { get; }
    bool IsPlayerSuspended(int tick);
    bool ShouldRunStrategic(int agentId, WorldView view);
    // C# 8 默认接口方法 —— 实现类必须显式转发（C# 9 下 DIM 不会自动继承）
    bool IsStrategicTick(int tick);
}

// 战略层：跑什么。★ 并发/锁由你负责（LLamaContext 非线程安全）
public interface IStrategicScheduler
{
    Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
        IReadOnlyList<IAgent> candidates, SimWorld world, CancellationToken ct);
}

// 数据路径。只有 SeedPath —— TuningPath 随 TuningParams 一起删了
public interface IGameDataPaths
{
    string SeedPath { get; }
}
```

## 可选

```csharp
public interface ITickAwareAgent { void OnTick(int tick); }

public interface ILlmCapableAgent { bool LlmCapable { get; } bool IsPlayer { get; } }

public interface ISimLoopConfig
{
    int MaxLlmCapableAgents { get; }      // DefaultSimLoopConfig = 50
    int StrategicIntervalTicks { get; }   // DefaultSimLoopConfig = 7
}

public interface IBehaviorNode
{
    string Id { get; }
    int Priority { get; }
    bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                 out IReadOnlyList<ResolvedAction> actions);
}

public interface IEntityRegistry
{
    bool Contains(string entityId);
    bool IsAlive(string entityId);
    bool IsDissolved(string entityId);
    void MarkDead(string entityId);
    void MarkDissolved(string entityId);
}

public interface ICondition
{
    string Id { get; }
    string Describe();
    bool IsMatch(WorldContext ctx);
}

public interface IConditionDetail { ConditionVerdict EvaluateDetail(WorldContext ctx); }

public interface ITarget { string Id { get; } }   // 身份切面，≠ IAgent（行为切面）
```

> ⚠ **`ITarget` 和 `IAgent` 是两个接口，别合并。**
> `ITarget` 只有 `string Id`，引擎**只读**它，可以退化成纯壳（`TargetAdapter.AsTarget` 接受任意 `object`，地点也是 `ITarget`）；
> `IAgent` 是引擎**主动回调**的行为体（`OnPerception` / `TickIntent`），`Agent` 参数可以为 `null` 表示纯观察者。
> 两者 id 空间也不同（`string` vs `int`），中间的桥是 `ITargetLookup`。
> "ITarget 收到影响后要反馈"不成立——反馈的接收端是 `IAgent.OnPerception`，引擎从不回调 `ITarget`。
> 详见 [第 6 课 · 决策层](/tutorial/06-decision)（"IAgent 和 ITarget：两个切面，别合并"）。

## 引擎提供默认实现的例外（都在纯展示 / 纯派生范畴）

| 类型 | ⚠ 备注 |
| --- | --- |
| `DefaultEventFormatter` | 与旧实现字节级等价 |
| `DefaultEventClassifier` | 6 个语义 key → 落盘字符串 |
| `DefaultInitiatorClassifier` | ⚠ **把 `"player"` 字面量烤进了引擎** |
| `EntityRegistry` | 内存实现 |
| `TickScopedViewCache` | ⚠ 不适合 >1000 tick 长局，应注入 LRU |
| `NullDecisionCache` | 永不命中 |
| `IdleNode` | `BuiltinAiDriver` 兜底 |
| `RelationDrivenNode` 等 4 个行为节点 | ⚠ 内置了 `"hostile"` / `"declare_war"` / `"in_danger"` 等具体词汇 |
| `ExplicitGameDataPaths` | 路径显式给出 |
| `AllOf` / `AnyOf` / `Not` / `PathCondition` | 条件组合器 |
| `TargetAdapter.AsTarget(object)` | 把任意对象包成 `ITarget`（只看 `Id`） |

## 构造函数速查

```csharp
// 事件引擎 —— 三参，没有第四个
new EventEngine(WorldState world, WorldHistory history, WorldStateReader reader)

// 消息总线
new MessageBus(WorldHistory history, DeliveryTable table, IMessageRouting routing, int worldSeed)

// 感知决策闭环（轻量链路）
new PerceptionDecisionLoop(EventEngine engine, MessageBus bus)
    .AdvanceTo(int tick)     // → PerceptionDecisionResult { Tick, Delivered, AgentsTicked, EventsOccurred }
    .TickTo(int tick)

// 事实流
new SimWorld(int worldSeed, int startTick = 0)

// 状态读取器（条件查询适配器）
new WorldStateReader(WorldState world)

// 事件路由器（ADR-0009 链路）
new EventRouter(SimWorld world, InFlightQueue inFlight, IRoutePlanner planner, int worldSeed)
new InFlightQueue(SimWorld world)

// Impact 管线
new ImpactPipeline(SimWorld world, IActionTranslator translator, IImpactResolver resolver, ITargetLookup targets)

// 完整 Sim Loop
new SimLoop(
    SimWorld world,
    EventRouter router,
    AgentRegistry registry,
    ActionSubmitter submitter,
    IPerceptionViewCache perceptionCache,
    IStrategicCadence cadence,
    IStrategicScheduler strategic,
    Dictionary<int, IAiDriver> drivers,
    ImpactPipeline impact = null)          // ⚠ 不传会走「骨架记账路径」，掩盖装配错误

// 动作提交
new ActionSubmitter()
    .BeginTick(int tick)      // tick 切换；队列非空则抛错
    .Submit(ResolvedAction)   // 自动赋 Seq
    .SubmitRange(IEnumerable<ResolvedAction>)
    .DrainForImpact()         // 快照 + Clear

// 注册表
new AgentRegistry(IEnumerable<IAgent> agents, ISimLoopConfig config)
    .All()                   // 每次复制 Keys 并按 id 升序 Sort
    .LlmCandidates()         // 已按 id 升序
    .Get(int agentId)        // 不存在返回 null

// 内置 AI
new BuiltinAiDriver(int owningAgentId, IEnumerable<IBehaviorNode> nodes)

// 随机
new SimRNG(int worldSeed, string streamName)
    .NextFloat(min, max)                     // 半开 [min, max)
    .NextInt(min, max)                       // 半开 [min, max)；max == min 会除零
    .WeightedRandom<T>(Dictionary<T,float>)  // ⚠ 破坏确定性

new SimRngWarmer(int worldSeed).Prime(int agentId, string streamName)

// 投递表
new DeliveryTable()
    .Add(DeliveryChannelRule)                // ⚠ 同渠道静默覆盖
    .Has(DeliveryChannel)
    .Get(DeliveryChannel)                    // ⚠ 缺表抛 InvalidOperationException
    .SecrecyDelayMul[0..4]                   // ★ 存倍率本身，不是减速量
    .TierFidelityMul[0..4]

// 条件
new ConditionEvaluator(WorldContext ctx).Evaluate(ConditionSet set)

// 决策缓存
new InMemoryDecisionCache(maxEntries: 4096)   // 满时整表 Clear，不是 LRU
new NullDecisionCache.Instance                 // 永不命中
new DisposableTargetProfileCache(...)          // view hash 变了会抛错；Dispose() 是普通方法，不实现 IDisposable
```

## 数据形状速查

```csharp
// PayloadRef —— 引擎不解析载荷，只持有 (Schema, ContentId, SizeBytes)
public readonly struct PayloadRef { public readonly string Schema; public readonly long ContentId; public readonly int SizeBytes; }

// ResolvedAction —— ActionId 引擎从不赋值
public sealed class ResolvedAction { int ActionId; int AgentId; int Seq; string Schema; string Payload; }

// ImpactEvent —— Type / TargetFaction 都是 int，引擎零知识
public class ImpactEvent { int Type; int TargetFaction; string TargetId; float Intensity = 100f;
                           EventSource Source; int TickNumber; string Description; }

// ImpactResult —— Verdict 是引擎唯一真正需要知道的语义
public class ImpactResult { string TargetId; IReadOnlyList<FieldChange> Changes;
                            string Verdict; int Type; string Prototype; string Outcome; }

// FieldChange —— float 而非 double：世界史以 f32 位模式存储
public struct FieldChange { string Field; float Before; float After; string Text;
                            bool Changed => Before != After; }   // 未变化不写事实

// Message —— 一次事件 → 一个 listener
public class Message { int EventId; string ListenerId; int TArrive; double Fidelity;
                       DeliveryChannel Channel; int TOccur;
                       bool IsInFlightAt(int tick) => TOccur <= tick && tick < TArrive;
                       string Key => EventId + ":" + ListenerId; }   // ★ 没有 Delivered 字段

// PerceptionEvent
public class PerceptionEvent { int Tick; object Payload; Message Message; }
//                                  ↑ 约定 OccurredEvent   ↑ null = 非投递来源

// PerceptionView —— readonly struct：2000 主体每 tick 各持一份
public readonly struct PerceptionView { int AgentId; int Tick; ulong ViewHash; int EventCount;
                                        WorldView World; IReadOnlyList<int> ObservedFrom; }

// EventSource
public enum EventSource { Player, ThirdParty, WorldAutonomy, SimEngineTrigger }

// PriorityLevel —— 数值固定仅供排序；默认档 = Medium(60)
public enum PriorityLevel { Minimal=20, Low=40, Medium=60, High=80, Critical=100 }
```

## 条件系统

```csharp
// WorldContext 抽象成员（6 个）
public abstract int  Tick { get; }
public abstract bool Exists(string entityId);          // 曾登记过（死后仍 true）
public abstract bool IsAlive(string entityId);         // 现在还在
public abstract bool IsDissolved(string entityId);
public abstract bool EntityExists(string entityId);    // ⚠ 真相来源与 Exists 不同
public abstract bool TryGetEntityValue(string entityId, string field, out double value);
// 便利封装
public bool EntityValueAtLeast(string entityId, string field, double threshold);
public bool EntityValueAtMost(string entityId, string field, double threshold);
```

```csharp
// 三态
public enum ConditionStatus { Match, Mismatch, Unknown }
public static ConditionVerdict Match();
public static ConditionVerdict Mismatch(string actual, string expected);
public static ConditionVerdict Unknown(string note);     // 结构性破坏信号

// 组合器传播规则
AllOf : 任一 Mismatch → 短路 Mismatch；有 Unknown → Unknown；否则 Match
AnyOf : 任一 Match → 短路 Match；  有 Unknown → Unknown；否则 Mismatch
Not   : Match→Mismatch、Mismatch→Match、Unknown→Unknown（不把「不知道」变成「知道」）

// 路径语法
"tick" | "entities.<entityId>.<fieldName>" | "entities.<entityId>.exists" | "entities.<entityId>.alive"
// ⚠ .exists / .alive 是死代码，三段路径分支在特判之前就 return 了
```

## 排序键全表

| 排序点 | 键 |
| --- | --- |
| 主体全量遍历 | `AgentId` asc |
| LLM 候选 | `AgentId` asc（构造时） |
| 路由投递 / 战术决策 | `SortedDictionary` 序 = agentId asc |
| 感知发件人 | `SortedSet<int>`（去重 + 升序） |
| 行为节点 | `Priority asc` → `Id` ordinal asc |
| 动作队列 | `(tick, seq)` asc |
| Impact 批次 | `Seq asc` → `AgentId asc` → `Schema` ordinal |
| 消息到期 | `(TArrive, ListenerId ordinal, EventId)` |
| listener 遍历 | `ListenerId` 序数 |
| 同 tick 到期计划 | `ScheduledTick` → `Tiebreak` → `Id` |
| 在途队列索引 | `recipient ↑ \| arrivesAt ↑ \| msgId 低16 ↑` |
| 战略层收件人 | `(To, ArrivesAt, Trust)` |
| WorldView 哈希 | `RelationKey.Value` asc 后 FNV |

## 域流全表

| streamName | 用途 | 位置 | 持有 |
| --- | --- | --- | --- |
| `tiebreak.<pendingId>` | 同 tick 计划 Tiebreak | `EventEngine.DrawTiebreak` | 建流即取一次 |
| `deliver.<listenerId>` | 投递延迟抽样 | `MessageBus.DeliverStream` | 字典缓存 |
| `agent.<agentId>.<streamName>` | 主体分域 | 你自己 | **字段里长期持有** |

## 异常速查

| 异常 | 触发 |
| --- | --- |
| `SimConfigurationException` | 写过去 tick / 重复 fact id / seq 越界 / 重复入队 / 重复登记 agent id / LLM 超上限 / planner 返回非法值 / 取消不存在的消息 |
| `InvalidOperationException` | **重复登记 listener** / `DeliveryTable.Get` 缺渠道 / `TargetAdapter.AsTarget` 类型不符 |
| `CausalityViolationException` | 事实引用了不存在的上游（⚠ **不继承** `SimConfigurationException`） |
| `ArgumentNullException` / `ArgumentException` / `ArgumentOutOfRangeException` | 入参校验 |
| `NotImplementedException` | `JsonLoader.LoadSeed` 恒抛 |
| `FileNotFoundException` | seed 文件不存在 |
| `InvalidDataException` | `JsonLoader.Require` 缺属性 / `ParseEnum` 未知值 |

---

返回：[课程导引](/) ｜ [术语表](/appendix/glossary) ｜ [常见命令](/appendix/commands)

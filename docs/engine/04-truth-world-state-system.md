# 04 · 世界状态系统 (Truth / World State)

> 持有"发生过什么"和"正在存在什么"，提供只读视图 + 写入通道。
> **事实只增不改**；任何主体看到的都是同一个事实流上的投影。

**ADR 编号**：ADR-0011（草案）

---

## 1. 目的与边界

世界状态系统回答三个问题：

1. **世界是什么样的？** —— 只读视图（不同主体可见范围不同）
2. **世界怎么变化的？** —— append-only 写入（决议 / 影响 / 事件）
3. **为什么这样？** —— 因果链（每条事实带 `CauseRef`）

它**不**回答：
- 怎么决策 → `IDecisionDriver`
- 消息怎么投 → `IMessageRouting`
- 影响怎么落地 → `IImpactResolver`（生成 `Mutation`，由 `SimWorld` 落地）

---

## 2. 核心不变量

### 2.1 Append-only（追加语义）

世界史是**事实流**：每条事实一旦写入，永远不变。"撤回"、"拦截"、"失败" 都是**新事实**，不是旧事实的修改。

```csharp
public abstract class WorldFact
{
    public FactId  Id       { get; init; }
    public Tick    At       { get; init; }
    public CauseRef Cause   { get; init; }   // 触发这条事实的上游
}
```

引擎测试可以用 `List<WorldFact>` 当做世界史的最小实现。

### 2.2 派生状态 = 投影

一切"当前世界状态"都是**从事实流重算**出来的。引擎**不**维护"主状态对象"，只维护事实流 + 派生索引。

```csharp
public sealed class WorldView
{
    public Tick At { get; init; }

    // 投影（懒算，引擎侧可缓存到 tick 边界）
    public IReadOnlyDictionary<AgentId, AgentStatus>    Agents    { get; init; }
    public IReadOnlyDictionary<RelationKey, Relation>   Relations { get; init; }
    public IReadOnlyDictionary<PlaceId, PlaceState>     Places    { get; init; }

    // ⚠ 在途消息索引 —— 属于世界，不属于消息系统
    //    见 02 §4 / §8：InFlightView 是 SimWorld 的派生视图
    public InFlightView InFlight { get; init; }

    // ... 任何投影都由 WorldHistory.Replay() 派生
}
```

**好处**：撤销一个错误决议 = 重新计算视图，不需要"反转"状态机。

> **InFlightView 在 `WorldView` 内，不在 `EventRouter` 内。** 详见
> [`02-event-message-system.md` §4](./02-event-message-system.md)。
> 消息系统只写事实、不持有队列；`PullFor` 是 `SimWorld.PullFor` 的转发。

### 2.3 主体只看到它能看见的

引擎绝不向任何主体返回完整 `WorldView`。它返回 `PerceptionView`（已在 `03-decision-system.md` §2.2 定义）。

```
SimWorld              — 完整事实流（仅引擎自己 + 内部决策接口持有）
   ↓ IPerceptionInterpreter.Interpret(主体, 世界, 视图)
PerceptionView            — 主体可见的视图（决策 / 渲染 / UI 全部走它）
```

---

## 3. 事实类型 `WorldFact`

引擎内置 5 类事实；宿主可派生新类型：

```csharp
public abstract class WorldFact { /* 见 §2.1 */ }

/// 决议落定 (一个 ResolvedAction 的最终判定)
public sealed class ActionResolvedFact : WorldFact
{
    public ActionId  ActionId { get; init; }
    public AgentId   From     { get; init; }
    public string    Schema   { get; init; }
    public bool      Succeeded { get; init; }
    public string    Reason    { get; init; }   // "target_missing" / "rejected_by_guard"
}

/// 状态变更 (IImpactResolver.Mutations[] 的落地)
public sealed class StateChangedFact : WorldFact
{
    public string    SubjectPath { get; init; }   // "agents.<id>.HP"
    public MutationOp Op         { get; init; }   // Add / Set / Remove
    public PayloadRef Value      { get; init; }   // 不存裸值
}

/// 消息入队 (EventRouter.Submit 的写入)
public sealed class MessageIssuedFact : WorldFact
{
    public MessageId MessageId { get; init; }
    public AgentId   From      { get; init; }
    public AgentId   To        { get; init; }
    public Tick      ArrivesAt { get; init; }
}

/// 消息被取消 (撤回 / 拦截)
public sealed class MessageCancelledFact : WorldFact
{
    public MessageId MessageId { get; init; }
    public string    Reason    { get; init; }
}

/// 关系变更 (势力关系、外交)
public sealed class RelationChangedFact : WorldFact
{
    public RelationKey Key  { get; init; }
    public Relation    New  { get; init; }
    public Relation    Prev { get; init; }
}

/// 关系键 —— 强类型 `ulong`,用于 2000 主体 × 2000 主体关系表查询
/// (详见 [`03-decision-system.md` §8.3 陷阱 #2](./03-decision-system.md))
public readonly struct RelationKey : IEquatable<RelationKey>
{
    public readonly ulong Value;
    public RelationKey(AgentId a, AgentId b)
        => Value = HashHelpers.Combine(a.Value, b.Value);
    public bool Equals(RelationKey other) => Value == other.Value;
    public override int GetHashCode() => (int)(Value ^ (Value >> 32));
}

/// 主体私有状态变更 (战略层 LLM 写的"自我规划"、"威胁评估")
public sealed class AgentSelfStateChangedFact : WorldFact
{
    public AgentId     Subject { get; init; }
    public string      Field   { get; init; }   // "StrategicPlan" / "ThreatMap"
    public PayloadRef  Value   { get; init; }   // 序列化值, 不解析内容
}
```

**为什么 `PayloadRef` 而不是裸值**：与 `02-event-message-system.md` §6 同一理由 —— 引擎不解析载荷。

### 3.1 关系与决策的衔接

`RelationChangedFact` 是**双时间尺度决策系统**的关键事实：

- **战略层**（`LlamaSharpStrategicDriver`）每 N tick 产出 `RelationChangedAction` → 落地为 `RelationChangedFact`
- **战术层**（`BuiltinAiDriver`）每 tick 通过 `RelationDrivenNode` 读 `WorldView.Relations[(self, target)]` → 直接产动作

```
战略层 (每 N tick, LLM):
   RelationChangedAction → IImpactResolver → RelationChangedFact 写入

战术层 (每 tick, 内置 AI):
   RelationDrivenNode.TryFire(view) →
      查 view.PublicState.Relation(self, lastEvent.From) →
      关系=敌对 → SendMessageAction{attack}
      关系=同盟 → SendMessageAction{aid}
      关系=中立 → 不产动作, 让其他节点处理
```

详见 [`03-decision-system.md` §5 RelationDrivenNode](./03-decision-system.md)。

---

## 4. 因果链 `CauseRef`

每条 `WorldFact` 通过 `CauseRef` 指向"触发它的上游事实 / 决议 / 状态"：

```csharp
public readonly struct CauseRef
{
    public CauseKind Kind { get; init; }

    // 以下字段依据 Kind 取一：
    public FactId?     FactId;
    public ActionId?   ActionId;
    public MessageId?  MessageId;
    public ConditionId? ConditionId;   // 条件触发的事实

    public static CauseRef From(WorldFact f);
    public static CauseRef From(ResolvedAction a);
    public static CauseRef From(MessageEnvelope m);
}
```

**因果链 UI / 调试**直接遍历 `CauseRef` 形成有向无环图（DAG）。Nirvana 现有 `ConditionEvidence` 已经被引用进 `ConditionEvaluator.cs:31`，新系统延续这一风格。

---

## 5. `SimWorld` —— 引擎侧核心

```csharp
public sealed class SimWorld
{
    public Tick CurrentTick { get; }

    // append-only 世界史（实现可换为持久化层）
    private readonly List<WorldFact> _history;

    // 派生索引（懒算；tick 切换时清空）
    private WorldView? _cachedView;

    public IReadOnlyList<WorldFact> History { get; }   // 公开只读

    /// 唯一事实写入入口（硬约束）
    public FactId Append(WorldFact fact);

    /// 读取：返回当前 tick 的投影视图
    public WorldView View { get; }

    /// 读取：返回某主体可见的视图（决策系统唯一入口）
    public PerceptionView ViewFor(AgentId agent, IPerceptionInterpreter interp);

    /// 推进 tick
    public void Advance();
}
```

### 5.1 `Append` 的硬约束

| 约束 | 含义 |
|---|---|
| `fact.At > SimWorld.Tick` | 不可写"过去"的事实；超出会抛 `SimConfigurationException` |
| `fact.Id` 全局唯一 | 重复入抛 `SimConfigurationException` |
| `fact.Cause` 必须指向已存在的上游 | 否则抛 `CausalityViolationException` |

### 5.2 `SimWorld` 不做静态 vs 动态分离

- 不区分"游戏数据"和"运行态"
- 引擎**不知道**某个字段是数值、还是玩家角色名 —— 一切经 `PayloadRef`

---

## 6. 投影（Derivation）

### 6.1 默认投影 `IDecoderProvider`

```csharp
public interface IDecoderProvider
{
    bool TryReadInt   (PayloadRef r, out int v);
    bool TryReadFloat  (PayloadRef r, out float v);
    bool TryReadString(PayloadRef r, out string v);
    bool TryReadAgent (PayloadRef r, out AgentId v);
}
```

**与 `ConditionEvaluator` 的衔接**：

> **命名留痕（实施中修正）**：本设计初版把事实流类命名为 `WorldContext`，
> 编译报 `CS0101: 命名空间已包含 "WorldContext" 的定义`。
> 原因：引擎**已有** `public abstract class WorldContext`（`Conditions.cs:152`）——
> 条件与世界的唯一查询通道，是 `WorldStateReader` 的父类。
> 两者语义正交（查询接口 vs append-only 事实流），故事实流改名 **`SimWorld`**。
> 既有 `WorldContext` **未受影响**，照常编译。

- 既有 `ConditionEvaluator.cs:94` 用的仍是 `WorldContext`（条件查询契约）—— 本设计不破坏它
- `IDecoderProvider` 是 `SimWorld.View` 的依赖 —— `View` 内部用 provider 把 `PayloadRef` 翻译成可比较值

### 6.2 重算时机

| 时机 | 重算策略 |
|---|---|
| `tick == tick` 内读 | 命中 `_cachedView` |
| `SimWorld.Advance()` | 清缓存 |
| 调试 / replay | 强制 `View.Invalidate()` |

### 6.3 派生算法签名

```csharp
public interface IDerivationRule
{
    string Name { get; }                      // "agents_rebuilt" / "relations_rebuilt"
    int    Version { get; }                   // 升级时显式改
    void   Derive(IReadOnlyList<WorldFact> history, WorldViewBuilder into);
}
```

- 引擎内置 `AgentsDerivation`、`RelationsDerivation`、`InFlightDerivation`
- 宿主可注入自定义派生（不影响引擎内部）

### 6.4 朝会期间的 view 冻结（关键不变量）

> **朝会启动时引擎拍下 `ViewSnapshot[tick]`；整个朝会期间 view 只读、不可变；AI / 玩家决策只入 `ActionQueue`，不落地、不改 view。**

```csharp
public sealed class SimWorld
{
    private WorldView _frozenSnapshot;   // 朝会期间 set; 非朝会期间 null

    /// 朝会启动时调用 —— 拍下快照
    public WorldView SnapshotForCouncil(Tick at);

    /// 朝会期间读 view —— 必须返回冻结快照
    public WorldView View
    {
        get
        {
            if (_frozenSnapshot != null) return _frozenSnapshot;   // ← 关键
            return _cachedView ?? ComputeView();                     // 正常推进路径
        }
    }

    /// 朝会结束 —— 清快照, 推进 tick
    public void EndCouncilAndAdvance();
}
```

**对应不变量**：

| 不变量 | 含义 |
|---|---|
| **view 冻结** | 朝会期间 `SimWorld.View` 永远 = `SnapshotForCouncil(at)` |
| **Append 仍可写世界史** | 朝会期间 `ActionResolvedFact` / `MessageIssuedFact` 可正常 append —— 写的是事实流, 不是 view |
| **ActionQueue 不结算** | 朝会期间 `IActionSubmitter.Enqueue` 只入队; 不调 `IImpactResolver` |
| **Advance 推迟** | `SimWorld.Advance()` 在 `EndCouncilAndAdvance` 一次性调用; view 缓存清空 |
| **玩家与 AI 决策隔离** | AI LLM 完成不影响 view; 玩家正在读 view 不被 AI 决策污染 |

详见 [`05-sim-loop.md` §3.6.2.1](./05-sim-loop.md) 的"反例 vs 正例"。

---

## 7. 决策系统如何与 `SimWorld` 协作

```
SimWorld (完整事实流)
   │
   ├── IDecoderProvider   (读路径)
   │
   ├── IPerceptionInterpreter.Interpret(agent, ctx)
   │     │
   │     └──→ PerceptionView (主体可见的视图)
   │                │
   │                └──→ IDecisionDriver.DecideAsync(view, ctx)
   │
   └── IActionSubmitter.Submit(action)
         │
         └──→ IImpactResolver.Resolve(action, ctx)
                  │
                  ├──→ SpawnedEvents[]   → EventRouter.Submit → MessageIssuedFact
                  └──→ Mutations[]       → SimWorld.Append → StateChangedFact
```

**关键**：决策系统从不直接拿 `SimWorld`；只拿 `PerceptionView` + `DecisionContext`。这样保证"公理 2：决策不得引入玩家未探知的信息"在类型层面就不可能违反。

---

## 8. 与现有代码的兼容

| 现有文件 | 影响 |
|---|---|
| `Conditions.cs` | **已有 `WorldContext`（条件查询抽象基类）** —— 保留不动。事实流改用 `SimWorld` 避免 `CS0101` 冲突 |
| `ConditionEvaluator.cs` | 仍用既有 `WorldContext` 求值路径 —— 未受影响 |
| `WorldStateReader.cs` | 仍是既有 `WorldContext` 的子类 —— 未受影响 |
| `ConditionCombinators.cs` | 无影响 |
| `SimRNG.cs` | 无影响 —— `SimWorld` 的事实 id 由 `(worldSeed, tick, seq)` 确定性派生，不消耗 RNG |

---

## 9. 测试要点

| 测试 | 断言 |
|---|---|
| 重复 `Append` 同 `FactId` | 抛异常 |
| `Append` 写入过去 tick | 抛异常 |
| `Cause` 指向不存在 | 抛 `CausalityViolationException` |
| `Advance` 后 `View` 缓存清空 | 重新计算 |
| 取消消息可追溯 | `MessageCancelledFact` 存在 |
| `PerceptionView` 不含未授权信息 | `IPerceptionInterpreter` 过滤后断言 |
| `IDecoderProvider` 失败 | 返回 `false`，调用方决定兜底 |

---

## 10. 待澄清问题

1. 事实**压缩**（compression）怎么做？ —— 引擎层**不**做；宿主层可定期"把 1 千条原子事实合并为 1 条聚合事实"。这是历史层（`HistoryLayer`）的责任。
2. `WorldView` 的投影是否分**多视图**（按主体可见性预分桶）？ —— 建议**支持**，但留作优化，先单视图实现。
3. **持久化**是否进入引擎？ —— 建议**不进入**。引擎只持事实流，序列化由宿主层（`WorldSerializer` 接口）实现。
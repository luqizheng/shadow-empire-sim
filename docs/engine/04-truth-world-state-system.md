# 04 · 世界状态系统 (Truth / World State)

> 持有"发生过什么"和"正在存在什么"，提供只读视图 + 写入通道。
> **事实只增不改**；任何主体看到的都是同一个事实流上的投影。

**ADR 编号**：[ADR-0011](adr-0011-truth-world-state-system.md)（已接受）

> **本文以代码为准。** 初版设计稿里的 `AgentId` / `Tick` / `ActionId` 强类型、
> `IDecoderProvider` / `IDerivationRule` / `InFlightView` / `ViewFor` 均**未落地**，
> 现已从设计中删除。实际签名见 [`architecture.md`](./architecture.md) 与源码。

---

## 1. 目的与边界

世界状态系统回答三个问题：

1. **世界是什么样的？** —— 只读投影 `WorldView`（关系集 + 主体私有字段）
2. **世界怎么变化的？** —— append-only 写入 `SimWorld.Append`
3. **为什么这样？** —— 因果链 `CausalChain`（每条事实带 `CauseRef`）

它**不**回答：

| 问题 | 归谁 |
|---|---|
| 怎么决策 | `IAiDriver` / `IStrategicScheduler`（见 [03](03-decision-system.md)） |
| 消息投给谁、什么时候到 | `IRoutePlanner`（见 [02](02-event-message-system.md)） |
| 动作成不成功、数值怎么变 | `IActionTranslator` + `IImpactResolver`（`ImpactPipeline` 桥接） |

**引擎不知道任何游戏知识**：不认势力名 / 人名 / 地名，不解析载荷。

---

## 2. 核心不变量

### 2.1 Append-only（追加语义）

世界史是**事实流**：每条事实一旦写入，永远不变。"撤回"、"拦截"、"失败" 都是**新事实**，
不是旧事实的修改。

```csharp
public abstract class WorldFact
{
    public FactId    Id     { get; private set; }
    public int       At     { get; private set; }   // 写入时的 tick（int，不是 Tick 类型）
    public CauseRef  Cause  { get; private set; }   // 触发这条事实的上游

    protected WorldFact(FactId id, int at, CauseRef cause);
    public abstract string Describe();               // 人类可读摘要（UI / 日志）
}
```

`At` / `Id` / `Cause` **全部 `private set`** —— 构造后不可变，这是 append-only 在**类型层**的保证。

> **命名留痕**：初版把事实流类命名为 `WorldContext`，与引擎既有的
> `public abstract class WorldContext`（`Conditions.cs`，条件查询契约）撞名，`CS0101`。
> 事实流因此改名 **`SimWorld`**；既有 `WorldContext` 未受影响，照常是 `WorldStateReader` 的父类。

### 2.2 派生状态 = 投影

一切"当前世界状态"都从事实流**重算**。引擎不维护"主状态对象"，只维护事实流 + 派生缓存。

```csharp
public sealed class WorldView
{
    public int At { get; }                                       // 投影所在的 tick

    public Relation  Relation(int agentA, int agentB);            // 无记录返回 null
    public PayloadRef AgentField(int agentId, string field);      // 无记录返回 default
    public int       RelationCount { get; }
    public ulong     ComputeHash();                               // FNV-1a，见下
}
```

**好处**：撤销一个错误决议 = 重新计算视图，不需要"反转"状态机。

> **只有两个强类型查询方法，没有 `TryRead(string path)`。**
> 需要新查询就**新增方法** —— 往 `WorldView` 加路径字符串解析器，会把扩展性
> 锁死在"路径字符串 + double"的天花板下（同 `WorldContext` 的纪律）。

#### `ComputeHash()` 的覆盖范围 —— **重要且反直觉**

`ComputeHash()` 只覆盖 **`At` + 关系集**：

```
h = FNV-1a( At, RelationKey×(按 Value 升序), Relation.Kind 字节 )
```

- **主体私有字段（`AgentSelfStateChangedFact`）不参与哈希**
- **完全不覆盖 `StateChangedFact`** —— 因为 `StateChangedFact` 根本不进投影（见 §4）
- 因此 **worldSeed 改变时 `ComputeHash()` 不变**

它被用作决策缓存 / 画像缓存的 key 组成部分，**不能**当作"整个世界的指纹"。

### 2.3 主体只看到它能看见的

引擎**从不**把 `SimWorld` 交给决策层。决策只拿到 `PerceptionView`，而它只持
`WorldView`（只读投影），拿不到 `SimWorld` 的写入口：

```
SimWorld          — 完整事实流（只有引擎内部持有）
   ↓ SimLoop.RunPerception（走 IPerceptionViewCache）
PerceptionView    — 主体可见的只读投影（决策 / 渲染 / UI 全走它）
```

**公理 2**（决策不得引入未探知信息）在**类型层**就不可能违反：
`PerceptionView.World` 是 `WorldView`，没有 `Append`。

> 注意"可见性过滤"由**调用方的 `IRoutePlanner`** 负责 —— 引擎不做。
> 引擎只保证主体拿到的 `ObservedFrom` 是**本 tick 实际投递到它**的消息发件人。

---

## 3. 事实类型 `WorldFact`

引擎内置 **6 类**事实（初版设计写 5 类，`AgentSelfStateChangedFact` 后补）；调用方可派生新类型：

| 事实 | 字段 | 谁写 | 进 `WorldView` 投影？ |
|---|---|---|---|
| `ActionResolvedFact` | `ActionId` / `From` / `Schema` / `Succeeded` / `Reason` | `ImpactPipeline`（或 `SimLoop` 骨架路径） | ❌ |
| `StateChangedFact` | `SubjectPath` / `Op` / `Value` | `ImpactPipeline` | ❌ |
| `MessageIssuedFact` | `MessageId` / `From` / `To` / `ArrivesAt` | `EventRouter.Send` | ❌ |
| `MessageCancelledFact` | `MessageId` / `Reason` | `EventRouter.Cancel` | ❌（→ 投影为**取消集合**） |
| `RelationChangedFact` | `Key` / `Prev` / `New` | **调用方**（战略层 / 结算） | ✅ |
| `AgentSelfStateChangedFact` | `Subject` / `Field` / `Value` | **调用方** | ✅ |

**`Prev` / `New` 是 `string` 不是 `Relation`** —— 引擎只当它是关系标签，不解释语义。

```csharp
/// 关系键 —— 强类型 ulong，**顺序无关**（关系是对称的）
public readonly struct RelationKey : IEquatable<RelationKey>
{
    public readonly ulong Value;
    public RelationKey(int agentIdA, int agentIdB)
    {
        int lo = Math.Min(agentIdA, agentIdB);
        int hi = Math.Max(agentIdA, agentIdB);
        Value = unchecked((ulong)(uint)lo | ((ulong)(uint)hi << 32));
    }
    public override int GetHashCode() => (int)(Value ^ (Value >> 32));
}
```

> **为什么是 ulong 而不是 `Tuple<int,int>`**：2000 主体 × 2000 主体 = 4M 关系单元；
> tuple 作 Dictionary key 会触发 tuple hash + 装箱（~15μs/次），ulong 降到 ~3μs。
> 全 tick 6000 次查询 ≈ 节省 72ms/tick。

**为什么 `PayloadRef` 而不是裸值**：引擎不解析载荷（与 [02](02-event-message-system.md) §6 同一理由）。

`PayloadRef.ContentId` 是 `long`，**不承载浮点值**。要存 f32 就塞位模式：

```csharp
new PayloadRef("f32.v1", BitConverter.SingleToInt32Bits(value), 4)   // 位模式无损
```

---

## 4. 投影（Derivation）—— **只有两类事实进视图**

`SimWorld.Derive(int at)` 是**唯一的投影算法**，它是私有的、硬编码的：

```csharp
private WorldView Derive(int at)
{
    var relations  = new Dictionary<RelationKey, Relation>();
    var agentFields = new Dictionary<int, Dictionary<string, PayloadRef>>();

    for (int i = 0; i < _history.Count; i++)
    {
        var f = _history[i];
        if (f.At > at) break;                    // 历史有序（At 单调不减），可提前终止

        var rel = f as RelationChangedFact;                 // → 关系集
        if (rel != null) { relations[rel.Key] = new Relation(rel.New); continue; }

        var self = f as AgentSelfStateChangedFact;          // → 主体私有字段
        if (self != null) { /* agentFields[self.Subject][self.Field] = self.Value */ }
    }
    return new WorldView(at, relations, agentFields);
}
```

### 4.1 初版设计的 `IDecoderProvider` / `IDerivationRule` 已删除

初版设计了 `IDecoderProvider`（把 `PayloadRef` 译成可比较值）与
`IDerivationRule`（可插拔派生规则）。**两者都未落地**：

- 调用方若要读 `PayloadRef` 里的内容，自己按 `Schema` 解（`ContentId` 是调用方序列化层的索引）
- 派生规则**不可插拔** —— 引擎硬编码"关系 + 主体字段"两类

> **想加第三类投影**（如"把 `StateChangedFact` 也投进 view"）= **引擎变更**，须走 ADR。
> demo 的 §5「RunImpact 后 viewHash 不变」正是这条规则的直接后果。

### 4.2 取消集合是唯一的"非视图"派生

`MessageCancelledFact` 不进视图，但 `Append` 会把它投影进 `_cancelledMessages`：

```csharp
var cancel = fact as MessageCancelledFact;
if (cancel != null) _cancelledMessages.Add(cancel.MessageId.Value);
```

`InFlightQueue.Pull` 据此过滤掉已取消的消息 —— **原消息仍在历史里，可审计**。

### 4.3 重算时机

| 时机 | 行为 |
|---|---|
| `Append` | **不**触发重算（`_cachedView` 保持） |
| 读 `View` | 命中 `_cachedView`；未命中则 `Derive(CurrentTick)` |
| `Advance()` | `_currentTick++`；`_cachedView = null`；**`_factSeq = 0`**（tick 内 seq 重置） |
| `EndCouncil()` | `_frozenSnapshot = null`；`_cachedView = null` |
| `InvalidateView()` | 强制重算（调试 / replay 用） |

> **注意**：`View` 在同 tick 内 `Append` 后**不会**自动失效 ——
> 要看到新事实必须 `InvalidateView()` 或 `Advance()`。demo 里"解冻后 viewHash 才变"
> 就是这条规则的直接体现。

---

## 5. `SimWorld` —— 引擎侧核心

```csharp
public sealed class SimWorld
{
    public SimWorld(int worldSeed, int startTick = 0);

    public int                      CurrentTick { get; }
    public int                      WorldSeed   { get; }
    public IReadOnlyList<WorldFact> History     { get; }
    public int                      FactCount   { get; }
    public CausalChain              CausalChain { get; }   // 按需构建

    public FactId NextFactId();                       // (worldSeed, CurrentTick, _factSeq++)
    public FactId Append(WorldFact fact);             // ★ 唯一写入口

    public WorldView View { get; }                    // 朝会期间返回冻结快照
    public WorldView SnapshotForCouncil();            // 拍快照并冻结
    public bool       IsCouncilFrozen { get; }
    public void       EndCouncil();                   // 清冻结 + 清缓存（**不推进 tick**）

    public void Advance();                            // 推进 tick（唯一失效点）
    public void InvalidateView();
    public bool IsCancelled(MessageId id);
    public string Dump(int lastN = 20);
}
```

> **`EndCouncil()` 与 `Advance()` 是两个独立方法。** 初版设计的
> `EndCouncilAndAdvance()` 未落地 —— 拆开是为了让 Impact 阶段能**先落地再推进**。

### 5.1 `Append` 的三条硬校验

| 校验 | 触发条件 | 异常 |
|---|---|---|
| 不写过去 | `fact.At < CurrentTick` | `SimConfigurationException` |
| id 唯一 | `FactId.Value` 重复 | `SimConfigurationException` |
| 因果不断裂 | `fact.Cause.Kind == Fact` 且上游不存在 | `CausalityViolationException` |

**一个坏事实不静默**（硬约束 5）。注意 `ImpactPipeline` 是**先** `NextFactId()`
再翻译/裁决的，所以失败的翻译与裁决**同样占用**一个 FactId。

### 5.2 `FactId` 的确定性派生

```csharp
FactId.NewId(worldSeed, tick, seq)
// 高 32 位 = tick │ 中 16 位 = seq │ 低 16 位 = FNV-1a16(worldSeed, "fact")
```

**不消耗 RNG** —— 纯哈希派生。`Advance()` 把 `_factSeq` 归零，
所以"同 tick 内 seq 单调递增、跨 tick 各自从 0 开始"。

---

## 6. 因果链 `CauseRef` / `CausalChain`

```csharp
public enum CauseKind { None = 0, Fact = 1, Action = 2, Message = 3 }

public readonly struct CauseRef : IEquatable<CauseRef>
{
    public readonly CauseKind Kind;
    public readonly ulong     Ref;      // FactId / MessageId / ActionId 的 ulong 形式

    public static CauseRef None          { get; }
    public static CauseRef FromFact(FactId id);
    public static CauseRef FromMessage(MessageId id);
    public static CauseRef FromAction(int actionId);
    public bool IsNone => Kind == CauseKind.None || Ref == 0;
}

public sealed class CausalChain
{
    public CausalChain(IEnumerable<WorldFact> history);   // 按需建索引
    public IReadOnlyList<WorldFact> TraceBack(FactId start);   // 从最新回溯到根因
    public bool IsComplete(FactId start);                      // 能否追到无上游的根因
}
```

> **初版设计的 `CauseRef` 用 4 个可空字段**（`FactId?` / `ActionId?` / `MessageId?` /
> `ConditionId?`）。实际实现是 **`Kind` + `ulong Ref` 二元组** ——
> 无装箱、无可空字段，且 `ConditionId` 从未存在。

`TraceBack` 用 `HashSet` 防环（`seen.Add`），`Cause.Kind != Fact` 时停止。

---

## 7. 朝会期间的 view 冻结（关键不变量）

> **朝会启动时拍下快照；整个朝会期间 `View` 只读、不可变；AI / 玩家决策只入队，不改 view。**

```csharp
public WorldView SnapshotForCouncil()  => _frozenSnapshot = Derive(_currentTick);

public WorldView View
{
    get
    {
        if (_frozenSnapshot != null) return _frozenSnapshot;   // ← 关键
        if (_cachedView == null) _cachedView = Derive(_currentTick);
        return _cachedView;
    }
}
```

| 不变量 | 含义 |
|---|---|
| **view 冻结** | 朝会期间 `SimWorld.View` 永远 = 冻结快照 |
| **Append 仍可写** | 朝会期间 `ActionResolvedFact` / `StateChangedFact` 可正常 append —— 写的是**事实流**，不是 view |
| **tick 不推进** | `Advance()` 是独立方法，朝会期间不调 |
| **玩家与 AI 隔离** | AI LLM 完成不影响 view；玩家正在读的快照不被污染 |

**可观测后果**（demo 实测）：冻结期间 `ComputeHash()` 恒等于冻结值 ——
即使 `RunImpact()` 写了 13 条新事实也一样。原因有二：① 冻结快照优先返回；
② `StateChangedFact` 本就不进投影（§4）。

详见 [05-sim-loop.md](05-sim-loop.md) §3.5 与 `ShadowEmpire.Sim.Tests` 里
`TestSimLoopCouncil` 这类用例的实测输出。

---

## 8. 决策 / 影响如何与 `SimWorld` 协作

```
SimWorld (完整事实流)
   │
   ├── WorldView (只读投影)  →  PerceptionView  →  IAiDriver.DecideAsync
   │                                              →  IStrategicScheduler.RunAsync
   │                                              →  ResolvedAction[]
   │                                                      │
   │                                          ActionSubmitter.SubmitRange（只入队）
   │                                                      │
   │                                     SimLoop.RunImpact()   ← 决定与影响分离
   │                                                      │
   │                              ImpactPipeline.ResolveBatch()
   │                                 ├─ 稳定排序 (seq, agentId, schema)
   │                                 ├─ IActionTranslator.Translate  → ImpactEvent?
   │                                 ├─ ITargetLookup.Get(targetNationId)
   │                                 ├─ IImpactResolver.ApplyImpact   → ImpactResult
   │                                 └─ Append(ActionResolvedFact / StateChangedFact)
   │
   └── EventRouter.Send  →  Append(MessageIssuedFact) + InFlightQueue.Append
```

**关键**：决策层**从不**直接拿 `SimWorld`；只拿 `PerceptionView`。
`ImpactPipeline` 是**唯一**把动作变成事实的桥（README 硬约束 4/5）。

---

## 9. 测试要点

| 测试 | 断言 | 现状 |
|---|---|---|
| `Append_DuplicateId_Throws` | 重复 `FactId` 抛 `SimConfigurationException` | ✅ |
| `Append_PastTick_Throws` | `fact.At < CurrentTick` 抛 `SimConfigurationException` | ✅ |
| `Append_BrokenCausality_Throws` | `Cause` 指向不存在 → `CausalityViolationException` | ✅ |
| `View_Cached_UntilAdvance` | 同 tick 内命中 `_cachedView` | ✅ |
| `View_NotRecomputed_OnAppend` | **`Append` 不触发重算**（见 §4.3） | ✅ |
| `CouncilFreeze_ViewIsStable` | 冻结期间追加事实，`ComputeHash()` 不变 | ✅ |
| `Relation_ProjectsFromFacts` / `Relation_LastWriteWins` | 关系从事实流投影；后写覆盖先写 | ✅ |
| `AgentField_Projects` | `AgentSelfStateChangedFact` → `AgentField` | ✅ |
| `ViewHash_Stable_ForSameContent` | 同内容 → 同哈希（不同世界实例） | ✅ |
| `CausalChain_TracesBackToRoot` | `TraceBack` 到根 + `IsComplete` | ✅ |
| `RelationKey` 顺序无关（`TestRelationKey`） | `RelationKey(a,b) == RelationKey(b,a)` | ✅ |
| `ImpactPipeline` 因果完整（`TestImpactPipeline.cs:301`） | `CausalChain.IsComplete(actionFact.Id)` | ✅ |
| 取消消息可追溯 | `MessageCancelledFact` 存在且原消息仍在历史 | ⚠️ **引擎行为已实现，但无测试覆盖** |
| ~~`IDecoderProvider` 失败~~ | — | ❌ 该类型不存在，测试作废 |

> ⚠️ 上一行是已知测试缺口：`EventRouter.Cancel` → `MessageCancelledFact` →
> `_cancelledMessages` 这条链**有实现无测试**。若要补，断言
> `Cancel` 后原 `MessageEnvelope` 仍在 `History` 中且 `InFlightQueue.Pull` 不再返回它。

---

## 10. 未决与已知缺口

| 项 | 状态 |
|---|---|
| 事实**压缩**（1 千条原子事实 → 1 条聚合） | **不做**。引擎层不压缩；调用方可自行追加聚合事实 |
| **多视图**（按主体可见性预分桶） | **不做**。当前单视图 + 调用方侧 `IRoutePlanner` 过滤 |
| **持久化**是否进引擎 | **不进**。引擎只持事实流，序列化由调用方负责 |
| `ComputeHash()` 不覆盖主体私有字段 | **已知局限**。若要把主体字段纳入决策缓存 key，须扩 `Derive`（引擎变更） |
| `StateChangedFact` 不进投影 | **已知局限**。结算后的世界状态无法通过 `WorldView` 读回（见 §4.1） |
| 主体记忆（`PerceptionView.Memory`） | **草案**：[ADR-0013](adr-0013-agent-memory-as-world-derivation.md) 尚未实现 |

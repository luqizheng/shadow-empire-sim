---
title: 第 5 课 · 世界状态与因果链
---

# 第 5 课 · 世界状态与因果链

## 三个类，别搞混

| | `WorldState` | `SimWorld` | `WorldStateReader` |
| --- | --- | --- | --- |
| 形态 | `abstract class` | `sealed class` | `class : WorldContext` |
| 谁写 | **你必须派生** | 引擎 `new` | 引擎 `new` |
| 职责 | 三个机制事实：**种子 / 当前 tick / 取实体** | 「发生过什么」+「正在存在什么」 | 把 `WorldState` 适配成条件查询契约 |
| 持历史 | ❌ | ✅ `_history` + `_factIds` + `_cancelledMessages` | ❌ |
| 持 PRNG | ❌ | ❌ | ❌ |

一句话：`WorldState` 是**你的游戏世界**，`SimWorld` 是**引擎的事实流**，`WorldStateReader` 是**架在两者之间的反射适配器**。

## `SimWorld`：唯一写入口

```csharp
public sealed class SimWorld
{
    public SimWorld(int worldSeed, int startTick = 0)

    public int CurrentTick { get; }
    public int WorldSeed { get; }
    public IReadOnlyList<WorldFact> History { get; }
    public int FactCount { get; }
    public CausalChain CausalChain { get; }

    public FactId NextFactId();
    public FactId Append(WorldFact fact);      // ← 唯一写入口

    public bool IsCancelled(MessageId id);
    public WorldView View { get; }
    public WorldView SnapshotForCouncil();
    public bool IsCouncilFrozen { get; }
    public void EndCouncil();
    public void Advance();
    public void InvalidateView();

    public string Dump(int lastN = 20);
}
```

### `Append` 的三道校验

```csharp
public FactId Append(WorldFact fact)
{
    if (fact == null) throw new ArgumentNullException(nameof(fact));
    if (fact.At < _currentTick)
        throw new SimConfigurationException($"Cannot append fact at past tick: ...");
    if (!_factIds.Add(fact.Id.Value))
        throw new SimConfigurationException($"Duplicate fact id: {fact.Id}");
    if (fact.Cause.Kind == CauseKind.Fact && !_factIds.Contains(fact.Cause.Ref))
        throw new CausalityViolationException($"Fact {fact.Id} references non-existent upstream fact 0x{...}");

    _history.Add(fact);
    var cancel = fact as MessageCancelledFact;
    if (cancel != null) _cancelledMessages.Add(cancel.MessageId.Value);
    return fact.Id;
}
```

三条纪律用三条异常守住：

| 校验 | 异常 | 保护的是 |
| --- | --- | --- |
| 不写过去的 tick | `SimConfigurationException` | 历史的时序单调 |
| id 不重复 | `SimConfigurationException` | 事实可寻址 |
| 因果上游必须存在 | `CausalityViolationException` | 因果链可回溯 |

::: warning `CausalityViolationException` **不继承** `SimConfigurationException`
它直接继承 `Exception`。你 `catch (SimConfigurationException)` 抓不到因果断裂——这是当前实现的现状，不是设计意图。
:::

### `FactId` 的位布局

```csharp
ulong high = unchecked((ulong)(uint)tick) << 32;   // bit 63..32 = tick
ulong mid  = (ulong)(ushort)(seq & 0xFFFF) << 16;  // bit 31..16 = seq
ulong low  = unchecked((ushort)(Fnv1a16(worldSeed, "fact")));  // bit 15..0 = 种子摘要
return new FactId(high | mid | low);
```

**同一个 `(worldSeed, tick, seq)` 永远得到同一个 id**——不需要计数器，不需要中心化分配，因此天然可复现。

::: danger `seq` 静默截断
`seq & 0xFFFF` 没有范围校验。同一 tick 内追加第 65537 条事实时，id 会回绕，然后被 `Append` 的「重复 id」检查拦下——**报错信息指向「重复」，真实原因是「溢出」**。

对比：`MessageId.NewId` 对 `seq` 越界会抛 `SimConfigurationException`。两套 id 派生对越界的处理不一致。
:::

## 六类事实

```csharp
public abstract class WorldFact
{
    public FactId Id { get; private set; }
    public int At { get; private set; }        // 写入时的 tick（不写入过去）
    public CauseRef Cause { get; private set; }
    public abstract string Describe();
}
```

| 类型 | 记录什么 | 关键字段 |
| --- | --- | --- |
| `ActionResolvedFact` | 动作结算落定 | `ActionId` / `From` / `Schema` / `Succeeded` / `Reason` |
| `StateChangedFact` | 数值变更 | `SubjectPath`（如 `"entities.42.Order"`）/ `Op` / `Value` |
| `MessageIssuedFact` | 消息发出 | `MessageId` / `From` / `To` / `ArrivesAt` |
| `MessageCancelledFact` | 消息撤回 / 拦截 | `MessageId` / `Reason` |
| `RelationChangedFact` | 主体间关系变化 | `Key`（`RelationKey`）/ `Prev` / `New` |
| `AgentSelfStateChangedFact` | 主体私有状态变化 | `Subject` / `Field` / `Value` |

`MutationOp` 是变更算子：

```csharp
public enum MutationOp { Set = 0, Add = 1, Remove = 2 }
```

::: tip grep `Remove` 会在这里误报
`MutationOp.Remove` 是一个**事实载荷值**（「把某个字段清掉」），与「`WorldHistory` 上不得有 `Remove` 方法」这条纪律毫无关系。做边界自检时记得区分。
:::

## 因果链

```csharp
public enum CauseKind { None = 0, Fact = 1, Action = 2, Message = 3 }

public readonly struct CauseRef
{
    public readonly CauseKind Kind;
    public readonly ulong Ref;

    public static CauseRef None { get; }
    public static CauseRef FromFact(FactId id);
    public static CauseRef FromMessage(MessageId id);
    public static CauseRef FromAction(int actionId);
    public bool IsNone => Kind == CauseKind.None || Ref == 0;
}
```

`CausalChain` 的遍历：

```csharp
public IReadOnlyList<WorldFact> TraceBack(FactId start)
{
    var chain = new List<WorldFact>();
    var seen = new HashSet<ulong>();
    var cursor = start;
    while (cursor.Value != 0 && seen.Add(cursor.Value))
    {
        if (!_byId.TryGetValue(cursor.Value, out var f)) break;   // 链在此断裂
        chain.Add(f);
        if (f.Cause.Kind != CauseKind.Fact) break;                  // Action / Message 链到此为止
        cursor = new FactId(f.Cause.Ref);
    }
    return chain;
}
```

`seen` 同时防环和防死循环。`IsComplete(start)` 告诉你能不能追到无上游的根因。

::: warning 两个让因果链变空的细节
1. `IsNone` 把 `Ref == 0` 也算作「无上游」。所以 `CauseRef.FromAction(0)` 等于 `CauseRef.None`。
2. `ActionResolvedFact.Cause` 的来源是 `CauseRef.FromAction(action.ActionId)`，而 **`ResolvedAction.ActionId` 引擎从不赋值**（`ActionSubmitter` 只赋 `Seq`），内置的四个行为节点也都不设——全是 0。**结果是：内置 AI 产生的动作，其因果字段是 `Cause(none)`，链追不上。** 如果你在用 `BuiltinAiDriver` 又依赖因果链，请自己填 `ActionId`。
:::

### 因果指针该怎么填

Demo 里的做法值得抄——**剧本的触发函数返回的不只是 `bool`，而是「促成这次决定的那条情报」**：

```csharp
// CourtAgent.TickIntent
var cause = step.Trigger(this);          // 返回 null = 不起念
if (cause == null) return;
_commit(...);
var resolution = new Resolution { ... };
resolution.Causes.Add(cause.CausalNodeId);   // ← 因果指针取自「触发门返回的那条情报」
_engine.SubmitResolution(resolution);
```

所以「魏藻德倡言南迁」这件事的因果链能一路追到「他听说的那个消息」，而不会串台成别人的消息。

## `WorldView`：从事实流派生的只读投影

```csharp
public sealed class WorldView
{
    public int At { get; }
    public Relation Relation(int agentA, int agentB);   // 无记录返回 null
    public PayloadRef AgentField(int agentId, string field);
    public int RelationCount { get; }
    public ulong ComputeHash();
}
```

`ComputeHash` 是**决策缓存 / 画像缓存的 key 组成部分**。它内部先排序再哈希：

```csharp
keys.Sort((a, b) => a.Value.CompareTo(b.Value));   // 先按 RelationKey.Value 排序
// 再做 FNV-1a
```

必须排序，因为 `Relation.GetHashCode()` 走 `string.GetHashCode()`，而 .NET Core 里 **string 哈希是每进程随机化的**——不排序的话同一个世界在不同进程里哈希不同。

::: danger 但哈希面本身是不完整的
`ComputeHash` 只混入了 `At` + 关系表，**完全没有哈希 `_agentFields`（主体私有字段）**。同名不同值的 `AgentSelfStateChangedFact` 会得到同一个 hash。

把它当缓存 key 时存在串味风险。
:::

::: warning `AgentField` 的文档撒谎
XML 注释写「无记录返回 null」，实际返回 `default(PayloadRef)`——它是 `readonly struct`，判空得写 `value.ContentId == 0 && value.Schema == null` 之类。
:::

### view 的失效点只有一个

```csharp
public void Advance()          // tick++、清 view 缓存、_factSeq 归零
public void EndCouncil()       // 清快照、清 view 缓存。【不推进 tick】
public void InvalidateView()   // 调试用
```

**`Append` 不触发 view 重算。** 所以一整个 tick 内，视图是稳定的——这正是「同批动作看到同一世界投影」的前提。

## `WorldStateReader`：反射适配器

```csharp
public class WorldStateReader : WorldContext
{
    public WorldStateReader(WorldState world)
    public IEntityRegistry EntityRegistry { get; set; }   // 由 EventEngine 注入
    // + WorldContext 的 6 个抽象成员
}
```

`TryGetEntityValue` 的反射规则：

1. 先 `GetProperty(field, Public | Instance)`
2. 再 `GetField(field, Public | Instance)`
3. **类型必须是 `float` / `double` / `int` 三者之一**
4. `Convert.ToDouble(..., InvariantCulture)`
5. **无缓存**，每次两次反射

所以：条件系统要读的值，请暴露成 `public double Xxx { get; set; }`。`long`、`decimal`、可空类型都读不到。

::: danger `EntityRegistry` 可空，且为 null 时静默返回 false
`Exists` / `IsAlive` / `IsDissolved` 三者在 `EntityRegistry == null` 时**一律返回 false**，不抛错。

后果：条件会被判成 `Unknown`（结构性破坏），而不是显式的配置错误。而且 `EntityExists` 走的是 `_world.GetEntity(...) != null`——**两条路径真相来源不同，可以互相矛盾**。
:::

## 两套历史系统

初学者最容易在这里绕晕。引擎里有两个历史容器：

| | `SimWorld._history` | `WorldHistory._nodes / _messages / _deliveredKeys` |
| --- | --- | --- |
| 元素 | `WorldFact`（6 型） | `CausalNode` + `Message` + 投递台账 |
| 唯一写入口 | `SimWorld.Append` | `RecordEvent` / `RecordMessage` / `RecordMessageDelivered` |
| 派生 | `WorldView`、`CausalChain` | `InFlightMessages` / `DueMessages` / `FormatCausalChain` |

**它们互不引用。** 消息事实走 `SimWorld`，消息台账走 `WorldHistory`。两条链路各自完整。

## `WorldHistory` 上没有修改操作

这是硬约束 3，可以用四种方式验证：

**① grep**：只有 2 处命中，**全是注释行**：

```text
WorldHistory.cs:30  //   本区只有 Record* 写入与 Get* 读取，**不得出现 Update/Delete/Clear/Remove**。
WorldHistory.cs:31  //   "已投递"不写成 Message 上的可变布尔位（那等于 Update），
```

剔除注释 = **0 命中**。

**② 成员穷举**：12 个 public 方法，动词前缀只有 `Record*` / `Get*` / `Is*` / `Format*`。

**③ 写入点穷举**（全文件 4 处）：`_nodes.Add` / `_messages.Add` / `_deliveredKeys.Add` / `_nextId++`。`HashSet.Add` 对已存在 key 是 no-op——**投递台账也是幂等追加**。

**④ 防御性拷贝**：`GetAllNodes()` / `GetAllMessages()` / `GetDeliveredMessageKeys()` 都返回 `new(...)` 副本，调用方改不动内部。

而且 `Message` 这个类里**压根没有 `Delivered` / `Cancelled` 布尔字段**：

```csharp
public class Message
{
    public int EventId; public string ListenerId;
    public int TArrive; public double Fidelity;
    public DeliveryChannel Channel; public int TOccur;
    public bool IsInFlightAt(int tick) => TOccur <= tick && tick < TArrive;
    public string Key => EventId + ":" + (ListenerId ?? "");
}
```

「已投递」这件事以台账键的形式追加，而不是消息上的一个可变位。这条纪律落在**数据模型**上，不只是 API 风格。

## `JsonLoader`：引擎只给原语

```csharp
public static JsonDocument Load(string path);                    // 允许注释 + 允许尾逗号
public static JsonElement Require(JsonElement parent, string prop);
public static string GetString(JsonElement parent, string prop, string fallback = null);
public static double GetDouble(JsonElement parent, string prop, double fallback = 0.0);
public static int GetInt(JsonElement parent, string prop, int fallback = 0);
public static bool GetBool(JsonElement parent, string prop, bool fallback = false);
public static T ParseEnum<T>(string s) where T : struct, Enum;
```

`JsonLoader.LoadSeed(path, seed)` **恒抛 `NotImplementedException`**：

> `JsonLoader.LoadSeed` 已下沉到调用方层……sim 引擎不再持有 seed 解析所需的 `NationState` / `NpcStance` / `AxisVector`。

`SeedLoader.Load` 存在的唯一意义是**在正确的位置抛错**：路径空 → `ArgumentNullException`；文件不存在 → `FileNotFoundException`；存在 → 交给 `LoadSeed` 抛 `NotImplementedException`。它是一个形状良好的错误信息生成器。

::: danger `JsonLoader.Get*` 在类型不符时静默返回 fallback
`Require` 会抛 `InvalidDataException`，但 `GetDouble("Hp", 100)` 在 `Hp` 是个字符串时返回 `100`——不报错。

这就是 CLAUDE.md 说的「`data/(seed|tuning)` 有 1 处真实命中」那类静默降级的同族问题。想要「不静默降级」就**先 `Require` 再 `GetX`**。
:::

## 本课小测

1. 举一个「向过去的 tick 追加事实」会破坏什么？
2. `WorldState` 和 `SimWorld` 都能存东西，为什么不能合并成一个？
3. 你的实体类里有个 `public long Population` 属性，条件系统读得到吗？

::: details 参考答案
1. `Derive()` 靠 `if (f.At > at) break;` 提前终止，**依赖历史严格按 `At` 有序**这个不变量。乱序会让投影静默出错——不报错，只是结果错。
2. `WorldState` 是**你的**（可以随便加字段、可以换容器类型、可以序列化）；`SimWorld` 是**引擎的**（append-only、有 `CauseRef`、派生 `WorldView`）。合并意味着引擎得知道你的实体结构，违反零反向依赖。
3. 读不到。`TryReadEntityField` 只接受 `float` / `double` / `int`。请暴露成 `public double Population`。
:::

---

上一课：[第 4 课 · 消息与感知](/tutorial/04-message-perception) ｜ 下一课：[第 6 课 · 决策层](/tutorial/06-decision)

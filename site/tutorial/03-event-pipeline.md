---
title: 第 3 课 · 事件三段管道
---

# 第 3 课 · 事件三段管道

## 三段与两个不变量

```text
Resolution ──SubmitResolution()──▶ PendingOccurrence ──到期──▶ OccurredEvent
  决议                              计划态                      已发生
（决策产出）                    （可撤销 · 可挂起）          （append-only · 不可撤）
```

两个不变量：

1. **决议与计划态的转换只发生一次**，转换时挂上 `Tiebreak`。
2. **条件只在提交那一刻求值一次，引擎永不重算**。

## 第一段：`Resolution` — 决议

```csharp
public class Resolution
{
    public int Id;
    public int ResolvedTick;                  // 决议做出时的 tick
    public int ScheduledTick;                 // 预定发生 tick
    public ITarget Initiator;
    public List<ITarget> Targets = new List<ITarget>();
    public ConditionSet Conditions;
    public EventSkeleton Skeleton;            // 「到期后实例化成什么」的模板
    public ResolutionOutcome Outcome;         // Passed / Rejected
    public ResolutionStatus Status = ResolutionStatus.Waiting;
    public int SecrecyAtResolution;
    public List<int> Causes = new List<int>();  // 世界史节点 id，因果指针
    public string ClosedBy;
    public ConditionEvidence Evidence;         // 条件不满足时的证据链
    public int HistoryNodeId = -1;
}
```

`EventSkeleton` 是决议携带的模板：

```csharp
public class EventSkeleton
{
    public string EventType;      // 你的事件名，引擎不解析
    public GeoRef Geo;            // { PlaceId, RadiusKm }
    public int Secrecy;           // 0-4，与 ListenerTier 同一把尺
    public int Level;
    public string Description;
}
```

::: tip `EventType` / `Schema` / `Prototype` / `Outcome` 全是**不透明字符串**
引擎把它们当 `string` 持有和透传，取值域由你定。引擎侧不设枚举、不列取值、不解释含义——这是「通用性纪律」的直接体现。
:::

## 提交：`SubmitResolution`

```csharp
public PendingOccurrence SubmitResolution(Resolution r)
```

流程（`EventEngine.cs:107-116` 的 XML 注释逐条）：

```text
1. 决议入史（"1.1 号定的"）
2. Resolution.Outcome != Passed → 不产出计划态（决议未通过）
3. 配额检查：MaxPendingPerFaction 满 → 不产出计划态
4. 条件求值（仅在 SubmitResolution 时刻；引擎不重算）
5. 产出计划态，挂上 StableId / CauseIds
```

**返回 `null` 表示决议没有变成计划态。** 调用方要自己检查返回值——Demo 里就是这么做的：

```csharp
var pending = _court.Engine.SubmitResolution(resolution);
if (pending != null) RegisterStep(step.Key, pending.Id);
```

::: warning 返回 `null` 有四个不同原因，别混为一谈
- 决议本身没通过（`Outcome != Passed`）
- 计划态配额满了（`MaxPendingPerFaction`）
- 条件不满足（看 `Status == Cancelled` 和 `Evidence`）
- 入参为 null（抛 `ArgumentNullException`，不是返回 null）

引擎不会告诉你「为什么返回了 null」以外的更多信息。要区分前三种，你得自己在提交前检查，或者提交后读 `Engine.GetPending(id)`。
:::

## 第二段：`PendingOccurrence` — 计划态

```csharp
public class PendingOccurrence
{
    public int Id;
    public int FromResolution;
    public int ScheduledTick;
    public double Tiebreak { get; set; }     // 同一 tick 排序的随机键，创建时取定
    public ResolutionStatus Status = ResolutionStatus.Waiting;
    public ITarget Initiator;
    public List<ITarget> Targets = new List<ITarget>();
    public EventSkeleton Skeleton;
    public int ResolvedTick;
    public List<int> CauseIds = new List<int>();
    public int SupersededBy = -1;             // 被哪条计划取代了
    public string ClosedBy;
    public ConditionEvidence Evidence;
    public int HistoryNodeId = -1;
    public bool IsTerminal => Status == ResolutionStatus.Triggered
                          || Status == ResolutionStatus.Cancelled;
}
```

`IsTerminal` 是计划态的**全部意义所在**：只要它还是 `false`，这条计划就还能被撤销、被取代。终局之前的一切都可以反悔。

### `Tiebreak`：同 tick 排序的随机键

```csharp
private float DrawTiebreak(int pendingId)
    => new SimRNG(_world.Seed, "tiebreak." + pendingId).NextFloat(0f, 1f);
```

三个要点：

1. **创建时取定一次**，之后无论推进多少 tick 都不变（`SameTickOrderingTests` 第 ② 例专门验证这点）。
2. 它是**私有确定性流** `tiebreak.<pendingId>` 的一次性消费——建流即抽，抽完丢弃。因为键里带了 `pendingId`（全局唯一），这是唯一允许「每次调用重建流」的用法。
3. 它的作用是**打破并列**，不是制造不确定性。有测试专门防退化：

```csharp
var distinct = new HashSet<double>();
foreach (var p in pendings) distinct.Add(p.Tiebreak);
Assert.Equal(pendings.Count, distinct.Count);   // 防止退化成"按 Id 升序"而假通过
```

## 到期：三键稳定序

```csharp
// EventEngine.AdvanceTo 到期计划的三键排序
ScheduledTick 升序 → Tiebreak 升序 → Id 升序
```

第三键 `Id` 是**兜底**：即使前两键全部碰撞，`Id` 也能保证一个全序。这不是理论洁癖——碰撞概率不为零，而**碰撞时的顺序必须仍然是确定的**，否则同种子不可复现。测试第 ④ 例把 `Tiebreak` 全置 0，断言退化为按 `Id` 升序：

```csharp
foreach (var p in pendings) p.Tiebreak = 0d;
// → 断言按 Id 升序
```

## 第三段：`OccurredEvent` — 已发生

```csharp
public class OccurredEvent
{
    public int Id;
    public int TOccur;
    public GeoRef Geo;
    public int Secrecy;
    public int Level;
    public EventSource Source;              // Player / ThirdParty / WorldAutonomy / SimEngineTrigger
    public List<int> Causes = new List<int>();
    public ITarget Initiator;
    public List<ITarget> Targets = new List<ITarget>();
    public int FromResolution;
    public int ResolvedTick;
    public string EventType;
    public string Description;
    public int HistoryNodeId = -1;
}
```

落地即终局：没有 `Status`，没有 `SupersededBy`，没有任何表示「还能改」的字段。

## 取消不是删除，是新事实

这是最容易被误解的一点。**取消一条已发生的消息**，引擎的做法是**追加一条新事实**，旧消息原封不动留在世界史里：

```csharp
_world.Append(new MessageCancelledFact(factId, _world.CurrentTick, cause, id, reason));
```

`SimWorld.Append` 看到 `MessageCancelledFact`，就把 `MessageId` 投进 `_cancelledMessages`：

```csharp
_history.Add(fact);
var cancel = fact as MessageCancelledFact;
if (cancel != null) _cancelledMessages.Add(cancel.MessageId.Value);
```

之后所有读取在途的地方都用 `_world.IsCancelled(id)` **过滤**。取消重复调用会抛 `SimConfigurationException`。

::: tip 这就是 append-only 的价值
你可以从世界史回答这些问题：
- 「这条消息是什么时候被撤的？」
- 「它原本几点送达？」
- 「撤回它的那个决定，本身是因为什么？」

如果取消是「从队列里删掉」，这些答案就永久丢失了。
:::

## 条件只在提交时求值

```csharp
public ConditionEvaluator(WorldContext ctx)
public ConditionResult Evaluate(ConditionSet set)
```

- `ConditionSet.Mode` 决定 `All` / `Any` / `Custom`。
- `EvaluateAll` **短路**：遇到第一个不满足就返回。
- `EvaluateAny` **不短路**：跑完全部以收集完整证据链。
- 每条子条件的 `IConditionDetail.EvaluateDetail` 返回 `ConditionStatus` 三态：

| 状态 | 含义 | 引擎的反应 |
| --- | --- | --- |
| `Match` | 满足 | — |
| `Mismatch` | 可判定但不满足 | 决议 `Cancelled` |
| `Unknown` | **无法判定**：目标不存在 / 情报未探知 / 数据缺失 | `ConditionResult.StructurallyBroken = true` |

`Unknown` 是**结构性破坏信号**，不是「暂时不满足」。两者的区别是决定性的：

- 「秩序不够 50」→ `Mismatch` → 这条决议没通过
- 「我根本不知道京师秩序是多少」→ `Unknown` → **这不是决议失败，是世界信息断了**

::: danger 三态的历史教训
早期实现里，「路径读不到」和「读到 0 但不满足」都返回 `false`。上层无法区分，于是「情报不足」被当成「条件失败」——主角会因为一条自己根本没听说过的消息而放弃计划。三态是为了修好这个。
:::

详见 [第 7 课 · 条件系统](/tutorial/07-conditions)。

## 三段管道里的三个数字

Demo 跑完 42 天后的统计（真实输出）：

```text
 〔消息账〕
   世界史节点  76（append-only，不删不改）
   消息副本    386 条，已抵达 352 条
   谣言变形    16 次（保真度 < 0.40 时，故事会走形）
   仍未抵达    34 条（在途投影里，它们仍在路上）
```

- **76 个世界史节点**：40+ 个已发生事件，加上消息发出/取消、状态变更等事实。
- **386 条消息副本**：39 个事件 × 平均约 10 个够得着的 listener。
- **34 条仍未抵达**：终局收卷时还在路上——这就是「在途是世界史投影」的直接体现。

## 本课小测

1. 条件在提交时求值一次。如果玩家在第 5 天下达一个「秩序 ≥ 50 时生效」的决议，而第 7 天秩序跌到 20，这事会怎样？
2. `Tiebreak` 为什么要在创建时取定，不能等到落地时再抽？
3. 取消一条在途消息，引擎改了 `Message` 对象吗？

::: details 参考答案
1. 照常发生。引擎不重算条件——条件是**决议被接受时的判据**，不是**事件发生时的判据**。想要「发生前再检查一次」的语义，就应该在条件里表达时间窗口，或者在调用方自己加一道检查。这是刻意的设计选择，不是 bug。
2. 如果落地时才抽，同一 tick 到期的多条计划里，「谁先落地」就变成了一个依赖调用次数的过程——而调用次数本身可能随实现细节变化。创建时取定，顺序就变成了**数据的属性**而不是**运行过程的产物**。
3. 没有。引擎追加了一条 `MessageCancelledFact`，并在读取时用 `IsCancelled(id)` 过滤。`Message` 对象本身一个字段都没变。
:::

---

上一课：[第 2 课 · 第一次装配](/tutorial/02-first-assembly) ｜ 下一课：[第 4 课 · 消息与感知](/tutorial/04-message-perception)

# 时间与确定性模型

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第三册。
> 阅读顺序建议：[README](README.md) → [架构与模块手册](architecture.md) → **本文** → [接缝契约 API 参考](seams.md) → [测试、构建与二次开发](build-and-testing.md)。

---

## 0. 为什么"时间"与"确定性"合成一册

这两件事在引擎里是**同一件事的两面**：

- **时间**决定"谁先谁后"。只要先后顺序依赖于任何非显式因素（哈希表枚举序、注册顺序、线程调度、真实时钟），结果就不可复现。
- **确定性**要求"同种子 + 同输入 = 逐位相同的世界史"。要做到这一点，仅"用固定种子的伪随机数生成器"远远不够——**所有排序都必须是全序且与插入序无关**，所有随机都必须**分域、持久**。

所以本册的结构是：先把时间轴讲清楚（§1–§2），再把支撑它的确定性不变式讲清楚（§3），最后是禁止清单与验证方法（§4–§6）。

一句话概括引擎的时间与随机纪律：

> **时间是 int tick，随机是唯一一条 PRNG，顺序一律显式全序。**

---

## 1. 时间模型

### 1.1 唯一基元：tick

引擎内部**只有一种时间基元：`int tick`（单调递增、无物理长度）**，从 `0` 起算。**引擎里不存在 `day` / `turn` / 历法**——`day`、回合与历法都是**调用方层的派生量**，引擎不接收、不存储、也不换算它们（ADR-0001）。

| 时间概念 | 语义 | 承载者 | 典型用途 |
|---|---|---|---|
| **tick** | **引擎唯一的时间基元**、单调递增、无物理长度 | `WorldState.CurrentTick` + 所有 `*Tick` / `*TArrive` / `*TOccur` 字段 | 事件预定、投递抵达、检查点、在途判定、主体决策相位（`IAgent.TickIntent(tick)`） |
| 天 `day` | **调用方的派生量**（引擎不认识） | 调用方自己（`day = floor(tick / ticks_per_day)`，如 `ticks_per_day = 12`） | 界面日期显示、调用方按自身历法口径校准的数值 |
| 回合 `turn` | **调用方的派生量**（引擎不认识） | 调用方自己（如 `TurnLengthDays = 3`） | 调用方的行动点预算、界面节奏、调度分组 |

硬约束：**所有时间字段一律 `int`，不得用 `DateTime` / `TimeSpan` / 浮点时间**。见 [EventSkeleton.cs](../../verify/ShadowEmpire.Sim/Events/EventSkeleton.cs#L11-L17) 头注。

**"回合"在引擎里此前已被彻底移除**（本轮重构）：`WorldState.CurrentTurn`、`IGameCalendar.CurrentTurn` / `TotalDays`、`SimpleGameCalendar.MonthsPerTurn`、`WorldContext.Turn`、`WorldTick.ResolveTurn`、`IAgent.TickIntent(int turn)`、`*PerTurn` 系列常量与字段名，曾全部改名为 `*Day` 或直接删除。**同日稍后由 ADR-0001 反转为 `tick`**：`day` 亦下沉调用方，引擎连 `*Day` 系列符号 / 历法都不再持有（见 §1.2–§1.3）。若你在旧笔记、旧 ADR 或旧测试里看到 `turn` 或 `day` 参数，那是重构前的形态。

由此推出两条纪律：

- 引擎侧**不得**出现 `tick / 12`、`tick / <调用方每日 tick 数>`、`tick / TurnLengthDays` 这类"把 tick 折算成天/回合"的算式——那是调用方的换算，引擎不该知道任何 tick 的物理长度。
- 引擎侧**不得**出现 `day` / `turn` / `Calendar` 命名，也不得新增 `*PerDay` / `*PerTurn` 常量。

### 1.2 `day` 与历法已迁出引擎

引擎**不持有历法，也不再持有 `day`**（ADR-0001）：`IGameCalendar` / `SimpleGameCalendar` 及一切 `ToDate` / `ToAbsolute` / 月长等历法逻辑**已从引擎整块删除**。`WorldState.CurrentTick` 是"现在"的唯一权威来源；`day` 由调用方自行派生：

```
day = floor(tick / ticks_per_day)      // ticks_per_day 是调用方常量，引擎不持有
```

- 引擎**不假定任何历法**——一个月几天、绝对 tick 如何映射到年月日，全部由调用方决定，引擎无从反推"当前时刻"。
- 引擎内也不存在"按固定间隔复检"的时间锚点：`CheckAnchor` / `CheckProgress` / `CheckRecord` 已随「公共面纯化」从引擎删除（[EventSkeleton.cs](../../verify/ShadowEmpire.Sim/Events/EventSkeleton.cs#L13-L19) 头注）。

### 1.3 `tick` 是唯一持久化时间字段

- `WorldState.CurrentTick` 是引擎内唯一的时间基元，也是**唯一被序列化的时间字段**。
- 任何 `day` / `turn_index` / `sub_tick` 若出现在存档里，都是**派生字段**：载入时以 `tick` 重算，不得反向信任（ADR-0001）。
- 引擎**不感知 tick 的物理长度**：1 tick 是 2 小时还是一整天，由调用方定义。

> **调用方如何得到 day / 回合**：由调用方自行定义换算常量（如 `ticks_per_day = 12` 表示"1 tick = 2h"、`TurnLengthDays = 3` 表示 3 天一回合），用 `tick / 12` 派生出 `day`、再用 `day / TurnLengthDays` 派生出回合索引（用于行动点预算等）。这**完全发生在调用方层**，引擎只看到 `tick`。所以"1 tick = 多久""1 回合 = 几天"都是**调用方的策略**，不是引擎的常量——文档与测试凡涉及时长，都要以调用方为准。

### 1.4 三个时间推进入口

引擎提供三个层次的推进 API，**从低到高**：

| 入口 | 位置 | 职责 |
|---|---|---|
| ⚠ `WorldTick.ResolveTick(impacts, advanceTick)` | **已 `[Obsolete]`**（2026-09-30，见下） | 结算一批冲击、写世界史、可选推进"当前 tick" |
| `EventEngine.AdvanceTo(tick)` | [EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L282-L308) | 按 tick 推进计划态：先跑检查点，再落地到期计划 |
| `PerceptionDecisionLoop.AdvanceTo(tick)` | [PerceptionDecisionLoop.cs](../../verify/ShadowEmpire.Sim/Events/PerceptionDecisionLoop.cs#L93-L108) | `AdvanceTo` + 双相位 tick（完整闭环，推荐入口） |

#### `advanceTick` 的意义

> ⚠ **`WorldTick` 已 `[Obsolete]`（2026-09-30）** —— 全仓无人调用，
> 且它属于**栈一**，而栈一没有影响阶段接线（[ADR-0015](adr-0015-two-parallel-stacks.md)）。
> 下面的 `advanceTick` 语义**只供读旧代码时对照**。
>
> **栈二里 tick 的推进只有 `SimLoop.RunDecay`（`SimWorld.Advance()`）一个地方**——
> 这正是 ADR-0012 D1「`Decay` 是唯一失效 `WorldView` 缓存的地方」的单点化。
> `advanceTick` 那个重载**不再有替代品，也不需要**。
> 同一 tick 内的多次行动**共用一个 tick**：把该 tick 的全部动作收集成一批，
> 一次 `SimLoop.RunImpact()` 结算。**反模式**是每个动作各调一次结算。

<details>
<summary>旧语义（`WorldTick`）</summary>

`ResolveTick` 有一个关键重载语义（`WorldTick.cs`）：

```csharp
WorldTick.ResolveTick(impacts)                      // advanceTick: true —— 开新的一 tick
WorldTick.ResolveTick(impacts, advanceTick: false)  // 同一 tick 内的第 2..N 次行动
```

`advanceTick = true` 时执行 `_world.CurrentTick++`，然后把新的一 tick 写进本批全部 `ImpactEvent.TickNumber` 与世界史节点；**为 `false` 时"当前 tick"不变**。这修掉了"每个玩家行动都推进一 tick"的早期 mock 行为。契约是：**tick 只在"开新 tick"时 +1，同一 tick 内的多次行动共用一个 `tick`**。

反模式：同一 tick 内对每个 impact 各调一次 `ResolveTick(impacts)`。正确做法是把该 tick 的全部 impact 收集成一批，一次调用。

</details>

### 1.5 一个 tick 内部的时序（双相位）

`PerceptionDecisionLoop` 是"世界动起来"的地方，其顺序有明确因果（[PerceptionDecisionLoop.cs](../../verify/ShadowEmpire.Sim/Events/PerceptionDecisionLoop.cs#L93-L141)）：

```
AdvanceTo(tick)
  │
  ├─ ① EventEngine.AdvanceTo(tick)
  │      ├─ 收集 ScheduledTick <= tick 的未终结计划
  │      └─ 三键稳定序排序后逐个落地(Pending → Occurred)
  │              └─ 落地瞬间触发 OnEventOccurred → MessageBus.Publish(ev)
  │                     （延迟为 0 的亲见/同城消息，就地在本 tick 入队）
  │
  └─ ② TickTo(tick)                        双相位 tick（ADR-0005 D8）
         ├─ 相位 1 · 感知：MessageBus.DeliverDue(tick)
         │      └─ 把 TArrive <= tick 的消息交给 listener.Agent.OnPerception
         └─ 相位 2 · 意图：按 listenerId 字符串序遍历主体
                ├─ ITickAwareAgent.OnTick(tick)   先告知"当前 tick"
                └─ IAgent.TickIntent(tick)        主体产出决议
                       └─ EventEngine.SubmitResolution(r) → 新计划态
                              （新计划在未来某 tick 到期，回到 ①，闭环合上）
```

**顺序不可交换**，理由：

- **① 先于 ②**：`AdvanceTo` 落地的事件会立即入投递；若其延迟为 0，**同一 tick 的相位 1 就能把它送到主体手上**。这正是"势力层立刻知道"（S-D-01）的机械形态。若先跑相位 1，零延迟消息要等下一个 tick。
- **相位 1 先于相位 2**：主体在本 tick 的决策必须基于本 tick 已送达的全部消息；否则同一 tick 内"知道"与"反应"的先后会取决于遍历顺序。
- **`OnTick` 先于 `TickIntent`**：主体用 `ITickAwareAgent.OnTick(tick)` 把"当前 tick"先告知，再用 `IAgent.TickIntent(tick)` 决策。引擎侧仅保留 `IAgent` / `ITickAwareAgent` 契约（[PerceptionDecisionLoop.cs](../../verify/ShadowEmpire.Sim/Events/PerceptionDecisionLoop.cs#L124-L128)），具体主体实现由调用方提供。
- **每个 `EventEngine` 只装配一个 `PerceptionDecisionLoop`**：构造时会把 `OnEventOccurred += Publish` 挂上；重复装配会重复入队，由 `WorldHistory.RecordMessage` 的重复键检查抛错拦下（[PerceptionDecisionLoop.cs](../../verify/ShadowEmpire.Sim/Events/PerceptionDecisionLoop.cs#L72-L79)）。

### 1.6 检查点复检机制已移出引擎

"每隔 N tick 复检一次条件、连续达标才生效"这类**检查点进度**（`CheckAnchor` / `CheckProgress` / `CheckRecord`）**已从引擎删除**，记录在 [EventSkeleton.cs](../../verify/ShadowEmpire.Sim/Events/EventSkeleton.cs#L13-L19) 与 [PendingOccurrence.cs](../../verify/ShadowEmpire.Sim/Events/PendingOccurrence.cs#L10-L16) 的头注里。同期删除的还有 `RetractionTrigger` / `AwaitingPlayerConfirmation` / `RevalMode` / `VoteReq` / `PlayerReq` 等字段。

**留在引擎里的只有一件事**：条件**只在 `SubmitResolution` 那一刻求值一次**（[EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L157-L174)）——不达标即 `Cancelled`，不达标项写进世界史的 `PendingCancelled` 节点。推进到 tick 时引擎**不再重算任何条件**。

需要"连续 N 次达标"或"每隔 N tick 复检"这类机制的调用方，应自行在本地的时间推进里实现，不要往引擎加回这些字段。

---

## 2. 一次事件的四个时刻

引擎把"一件事"沿时间轴切开成四个显式字段，**不得合并**：

| 字段 | 含义 | 承载类型 | 产地 |
|---|---|---|---|
| `ResolvedTick` | **决议 tick**（"tick 1.1 定的"） | `Resolution` / `PendingOccurrence` / `OccurredEvent` | 决策相位 |
| `ScheduledTick` | **预定发生 tick**（"定在 tick 1.4"） | `Resolution` / `PendingOccurrence` | 调用方直接填 `Resolution.ScheduledTick`（引擎不再有 `IResolutionFactory`） |
| `TOccur` | **实际发生 tick** | `OccurredEvent` / `Message` | 落地那 tick（`AdvanceTo` 传入的 `tick`） |
| `TArrive` | **抵达某人手上之 tick** | `Message` | `TOccur + delay(渠道, 机密, 抖动)` |

`leadTime = TOccur - ResolvedTick` 会写进世界史的 `stateChanges`（`IEventFormatter.BuildOccurredChanges` → [IEventFormatter.cs](../../verify/ShadowEmpire.Sim/Core/IEventFormatter.cs#L77)），供复盘与 UI 使用。

这条切分的意义：**"我决定了" ≠ "它发生了" ≠ "对手知道了"**。三个时刻之间各自可以出岔子（计划被撤销 / 目标已死 / 消息还在路上），而这些岔子都必须能在世界史里追溯。

### 在途 = 投影，不是队列

`Message.IsInFlightAt(tick) := TOccur <= tick < TArrive`（[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs#L107-L111)）。

`TOccur` 字段是 ADR-0006 **D7 的必要补全**——D7 把在途消息定义为 `投影查询(tOccur ≤ now < tArrive)`，缺了 `tOccur` 这条查询就得回读事件表，"纯投影"就名不副实（[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs#L93-L105)）。**不要把它当成冗余字段删掉。**

---

## 3. 确定性模型

### 3.1 五条不变式

| # | 不变式 | 违反后的症状 |
|---|---|---|
| **D-1** | 随机只有一个入口：`SimRNG` | 同种子结果漂移，重放对不上 |
| **D-2** | 随机**分域**（每域一条流），域名为 `"<模块>.<id>"` | 一处新增随机调用，扰动全部下游随机序列 |
| **D-3** | 流对象**必须持久持有** | 每次调用都从同一初值开始 → 抖动恒等、概率恒定 |
| **D-4** | 所有排序**显式全序**，与插入序/注册序/哈希序无关 | 新增一个主体，其他主体的先后全变 |
| **D-5** | 世界史 **append-only**，无 Update/Delete/Clear/Remove | 重放到第 N tick 无法重建状态，因果链断裂 |

### 3.2 `SimRNG`：唯一的伪随机数生成器

[SimRNG.cs](../../verify/ShadowEmpire.Sim/Core/SimRNG.cs) 是**引擎内随机性的唯一入口**。CI 扫描禁止 `ShadowEmpire.Sim` 内出现 `new Random(`。

**算法组合**（选型理由见文件头注）：

| 层 | 算法 | 作用 |
|---|---|---|
| 种子派生 | FNV-1a 32-bit（手写） | `(worldSeed, streamName)` → 32 位哈希；byte 序取 `BitConverter.GetBytes(int)` |
| 状态扩展 | SplitMix32 | 32 位哈希 → 4×32 位 sfc32 状态 |
| 生成器 | sfc32 | 逐位可跨语言复现（C#/TS/Python 同输出） |

**API 与区间语义**（易错点）：

```csharp
float NextFloat(float min, float max)      // [min, max)，内部用 double 映射后转 float
int   NextInt(int min, int max)            // 半开区间 [min, max) —— 上界取不到！
T     WeightedRandom<T>(Dictionary<T, float> weights)   // 按权重抽样，返回命中键
```

`NextInt` 是**半开区间**，这是最常见的 off-by-one 来源。`MessageBus.BuildMessage` 里的写法可作范例（[MessageBus.cs](../../verify/ShadowEmpire.Sim/Events/MessageBus.cs#L197-L199)）：

```csharp
// 想要 [DelayMinTicks, DelayMaxTicks] 闭区间 → 上界 +1
int baseDelay = rng.NextInt(rule.DelayMinTicks, rule.DelayMaxTicks + 1);
```

### 3.3 分域流命名注册表

**每条逻辑随机域一条流，域名即契约**。下表是引擎内**实际注册**的全部域（新增域必须登记在此，且遵守 `<模块>.<id>` 命名）：

| 域名 | 产地 | 用途 | 持久性要求 |
|---|---|---|---|
| `tiebreak.<pendingId>` | [EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L210-L216) | 同一 tick 到期计划的排序键 | 每域只取一次（pendingId 单调不复用） |
| `deliver.<listenerId>` | [MessageBus.cs](../../verify/ShadowEmpire.Sim/Events/MessageBus.cs#L226-L235) | 投递延迟抖动 | **必须持久**：字典缓存，首次访问时创建 |
| `agent.<agentId>.<streamName>` | [SimRngWarmer.cs](../../verify/ShadowEmpire.Sim/Core/SimRngWarmer.cs#L109-L116) | 主体级流预热（`SimRngWarmer.Prime` / `PrimeAll`），**域名由调用方定** | 装配阶段持有；预热只做哈希派生，不消耗熵 |

> **引擎内没有任何预置域**：既没有 `"decision"` / `"perception"` / `"impact"` / `"routing"` / `"world"` 这样的固定域名，也没有"按模块预置流"的注册表——`rg '"(decision|perception|impact|routing|world)"' ShadowEmpire.Sim` 除注释外 0 命中。调用方若需要主体级随机，自行按 `<模块>.<id>` 命名，并**长期持有流实例**。

**为什么"每域只取一次"能成立**：`tiebreak.<pendingId>` 的域键是单调递增、从不复用的计划 id，故每个域恰好被访问一次，不存在"重复初值"问题。**这条推理不适用于可重复访问的域**——那些域必须由对象持有流实例（`_deliverStreams` / `SimRngWarmer` 的 `_warmed`）。

`SimRNG` 的构造是 `new SimRNG(worldSeed, streamName)`：**世界种子来自 `WorldState.Seed`（只读）**，流名来自上表。两者共同决定流初值——所以改流名 = 改随机结果，**流名一经发布即视为对外契约**。

### 3.4 稳定排序清单

引擎内所有"批量处理"都必须显式排序。当前共三处（第四处见下方 ④，属调用方实现），**级别最高的纪律是不依赖插入序**：

#### ① 消息到期出队 —— `WorldHistory.DueMessages`

键 = **`(TArrive, listenerId 序数, EventId)`**（[WorldHistory.cs](../../verify/ShadowEmpire.Sim/World/WorldHistory.cs#L117-L136)）：

```csharp
if (a.TArrive != b.TArrive) return a.TArrive.CompareTo(b.TArrive);
int byListener = StringComparer.Ordinal.Compare(a.ListenerId ?? "", b.ListenerId ?? "");
if (byListener != 0) return byListener;
return a.EventId.CompareTo(b.EventId);
```

`listenerId` 取**字符串序（`Ordinal`）**而非注册序 —— 于是**新增/删除一个 listener 不改变其余消息的处理次序**（ADR-0006 D8 · R-13 教训）。

#### ② 同一 tick 到期计划 —— `EventEngine.ComparePendingStable`（三键 + 兜底）

键 = **`ScheduledTick` 升序 → `Tiebreak` 升序 → `Id` 升序**（[EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L195-L208)）：

```csharp
private static int ComparePendingStable(PendingOccurrence a, PendingOccurrence b)
{
    if (a.ScheduledTick != b.ScheduledTick)
        return a.ScheduledTick.CompareTo(b.ScheduledTick);
    int byTiebreak = a.Tiebreak.CompareTo(b.Tiebreak);
    if (byTiebreak != 0) return byTiebreak;
    return a.Id.CompareTo(b.Id);
}
```

| 级 | 键 | 方向 | 作用 |
|---|---|---|---|
| 1 | `ScheduledTick` | 升序 | 跨 tick：早预定者先落地 |
| 2 | `Tiebreak` | 升序（**必要的随机**） | 同 tick 内按创建时抽定的随机键定序，保证同种子逐位可复现 |
| 3 | `Id` | 升序（**兜底**） | 保证全序，防 `Tiebreak` 浮点碰撞；承 R-13 |

**`PendingOccurrence` 只有这三个排序键——既没有 `Priority`，也没有 `Interruptible`**（[PendingOccurrence.cs](../../verify/ShadowEmpire.Sim/Events/PendingOccurrence.cs#L24-L45)）。"谁先落地""能不能被打断"属游戏判定，已随「公共面纯化」迁出引擎；引擎只保证**顺序可复现**，不决定**顺序是什么**。

`Tiebreak` 在**计划创建时**由 `tiebreak.<pendingId>` 域取定并**存进 `PendingOccurrence`**（[EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L176-L189)），而不是排序时现算。这保证"同一 tick 新增/删除一个计划不会改变其余计划的先后"——若改成"排序时对整批洗一次牌"，多一个事件就会重洗，别人跟着变。回归见 [SameTickOrderingTests.cs](../../verify/ShadowEmpire.Sim.Tests/SameTickOrderingTests.cs)（5 个用例，守硬约束 6）。

#### ③ 主体遍历（双相位 tick 相位 2）—— `MessageBus.ListenersInStableOrder`

键 = **`listenerId` 字符串序（`Ordinal`）**（[MessageBus.cs](../../verify/ShadowEmpire.Sim/Events/MessageBus.cs#L136-L141)）。`Publish` 的入队迭代也走同一序。

#### ④ 候选评估（自治主体侧 · 引擎不实现，但同一纪律适用）

引擎**不实现自治主体**（`AutonomousFactionAgent` / `PerceptionLedger` / `AutonomyTuning` 已随「公共面纯化」迁出引擎，2026-09）。但**D-4 对调用方的实现同样成立**：候选若来自内部字典，**不得直接遍历**，必须先按显式键排序。典型形状：

```csharp
candidates.Sort((a, b) => {
    int byStrength = b.Strength.CompareTo(a.Strength);          // 强度降序
    if (byStrength != 0) return byStrength;
    int bySubject = string.CompareOrdinal(a.Subject ?? "", b.Subject ?? "");   // 对方 id 序
    if (bySubject != 0) return bySubject;
    return string.CompareOrdinal(a.SchemeFamily ?? "", b.SchemeFamily ?? "");  // 计策族序
});
```

**排序必须用 `string.CompareOrdinal`，不能用 `string.Compare`（默认 CurrentCulture）**，否则结果随宿主机的区域设置漂移。

> 引擎侧只保留 `IAgent` / `ITickAwareAgent` 最小契约；自治主体的具体策略（`Retaliate` / `CounterScheme` / `FormAlliance` 等）与它们内部的排序实现，都由调用方决定。

### 3.5 append-only 世界史与投影

`WorldHistory`（[WorldHistory.cs](../../verify/ShadowEmpire.Sim/World/WorldHistory.cs)）是整个确定性的**存储底座**：

- 本区**只有 `Record*` 写入与 `Get*` 读取**，不得出现 `Update` / `Delete` / `Clear` / `Remove`。
- "已投递"**不是** `Message` 上的可变布尔位（那等于 Update），而是**追加一条台账键** `_deliveredKeys`（`RecordMessageDelivered`），使"投递"本身也是一条世界史事实。
- 队列状态不独立存放：若队列是独立的可变状态，"队列里有什么"就不在世界史里 → 重放到第 N tick 无法重建 → 同种子不可复现，且因果回溯断裂。
- 重复入队 = 调用方 bug，`RecordMessage` 按 `(eventId, listenerId)` 键**抛错不静默覆盖**。

`CausalNode.StateChanges` 让每条史节点自带"状态从什么变成什么"（如 `hawk: "12.0 -> 18.5"`），`FormatCausalChain(nodeId)` 可递归打印完整因果链——这是 P4「复盘可追溯」的数据基础。

**投递的记账顺序**（[MessageBus.DeliverDue](../../verify/ShadowEmpire.Sim/Events/MessageBus.cs#L253-L281)）：**先记账，再交付**。

```csharp
_history.RecordMessageDelivered(msg.EventId, msg.ListenerId, tick);  // ← 先
...
listener.Agent.OnPerception(new PerceptionEvent { ... });            // ← 后
```

理由 = 保证"至多一次"的可复现性：若反序且回调抛错，重跑会**重复投递**。listener 已注销时**仍记账**——否则该消息会被 `DueMessages` 永久返回，形成死循环。

---

## 4. 禁止清单（可 grep 检查）

| 禁止 | 检查命令 | 为什么 |
|---|---|---|
| `new Random(` | `rg "new Random\(" ShadowEmpire.Sim` → 0 命中 | 破坏 D-1 |
| `new SimRNG(` 出现在**循环/方法体内**（除合法的域创建点） | 人工审查 | 破坏 D-3：每次新建 = 初值重复 |
| `DateTime.Now` / `DateTime.UtcNow` / `Environment.TickCount` | `rg "DateTime\.(Now|UtcNow)\|Environment\.TickCount" ShadowEmpire.Sim` → 0 命中 | 引入真实时钟 = 不可复现 |
| 浮点时间轴 | `rg "double .*Tick\|float .*Tick"` 人工审查 | 时间字段必须 `int` |
| `WorldHistory` 的 `Update/Delete/Clear/Remove` | `rg "(Update\|Delete\|Clear\|Remove)\w*\(" ShadowEmpire.Sim/World/WorldHistory.cs` | 破坏 D-5 |
| 依赖 `Dictionary` / `HashSet` 枚举序做**有序**处理 | 人工审查（候选必须先 `Sort` 或先按显式键收集） | 破坏 D-4 |
| `string.Compare`（非 Ordinal）参与排序 | `rg "string\.Compare\(" ShadowEmpire.Sim` 人工审查 | 区域设置漂移 |
| 投递延迟的解析式（`decay^(t−t_m)` 等） | 人工审查 | ADR-0006 D3：一律查表 |
| `Math.Pow` 用于**tick/锚点**计算 | `rg "Math\.Pow" ShadowEmpire.Sim` 人工审查 | ADR-0001 D4 禁超越函数（注：`PropagationEngine.DistanceDecay` 的距离衰减曾属引擎内允许的**模块公式**；该模块已随「公共面纯化」**整体迁出引擎**（2026-09）——故引擎侧不再有此例外） |
| `new ImpactResolver(` 在编排代码内 | `rg "new ImpactResolver\(" ShadowEmpire.Sim/Core/WorldTick.cs` → 0 命中 | 接缝纪律，见 [seams.md](seams.md#iimpactresolver) |

---

## 5. 如何验证复现性

判定标准：**同种子 + 同输入序列 → 世界史逐节点相同**。

可断言的对象（都是只读快照，直接构造期望值即可）：

| 断言点 | 取数方式 |
|---|---|
| 世界史节点序列 | `history.GetAllNodes()` 的 `(TickNumber, EventType, Description, CauseIds)` 全等 |
| 事件序列 | `engine.Occurred` 的 `(Id, TOccur, EventType, Targets)` 全等 |
| 投递台账 | `history.GetDeliveredMessageKeys()` 集合全等 |
| 在途投影 | `history.InFlightMessages(tick)` 的 `(EventId, ListenerId, TArrive, Fidelity, Channel)` 全等 |
| 计划态快照 | `engine.Pending` 的 `(Id, ScheduledTick, Tiebreak, Status)` 全等 |

写测试时的三条要点：

1. **`Tiebreak` 是浮点**，比较时用容差或直接比较两次运行的取值是否完全一致（同种子应逐位相同）。
2. **两次运行必须各自完整构造一遍**引擎装配（`WorldState` / `WorldHistory` / `EventEngine` / `MessageBus` / agents），不要复用实例。
3. **改变一个与目标无关的输入**（如多注册一个 listener、多提交一个 plan）后，**不受影响的部分必须逐位不变**——这是对 D-4 的直接检验。

测试项目的构建与判据见 [build-and-testing.md](build-and-testing.md)。

---

## 6. 已知边界与扩展注意

以下是**当前的实现边界**，二次开发时需自行处理，不要假定引擎已覆盖：

| 项 | 现状 | 说明 |
|---|---|---|
| `NextFloat` 的浮点精度 | 内部 `double` 映射后转 `float` | 跨语言复现时注意 `float` 转换点一致；`NextRaw()` 是逐位精确的 |
| `WeightedRandom` 的枚举序 | 遍历 `weights` 的 `Dictionary` 枚举 | 同插入序的 `Dictionary` 枚举序在 .NET 上是确定的，但**权重相等的键的命中顺序**依赖插入序；如需强保证，调用方应先按显式键构建 |
| `Tiebreak` 浮点碰撞 | 由第 3 级 `Id` 升序兜底 | 不会挂，但两条计划的先后可能不反映"随机意图" |
| 延迟取整 | `Math.Round(..., MidpointRounding.AwayFromZero)`（[MessageBus.cs](../../verify/ShadowEmpire.Sim/Events/MessageBus.cs#L201-L205)） | 改动取整方式会改全部投递时刻 → 视为破坏性变更 |
| `WorldHistory` 的内存增长 | 无裁剪 | append-only 是刻意的；长局的内存策略由调用方决定，引擎不提供 `Clear` |
| 地理距离项 | **未实现** | ADR-0006 D3 公式第二项 `(1 + distCoef × 距离)` 未接线；缺的是 seed 里的**城市实体**（城名 + 大区），距离表本身已存在 |
| `fidelity.<listenerId>` 抽样域 | **未实现** | 当前保真度 = 基准 × 档位乘子，为确定性查表，非抽样 |
| 无界增殖三闸 / 事件 TTL | **未实现** | D9 未落地，当前依赖 `MaxPendingPerFaction = 30`（[EventEngine.cs](../../verify/ShadowEmpire.Sim/Events/EventEngine.cs#L53-L57)）；原密度配额模块已随「公共面纯化」**迁出引擎**（2026-09，见 [architecture.md](architecture.md) §5） |

> 沿革说明：源码注释中出现的 `ADR-0001`…`ADR-0019` / `control-manifest.md` / `agents/constraints.md` / `§十五.x` 等编号，是**外部档案**的引用，多数不在本仓库内。引用它们的注释在本文中都被翻译为**自述机制**；不要假设读者持有那些档案（见 [README](README.md) 的"沿革与命名"）。
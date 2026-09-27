# 时间与确定性模型

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第三册。
> 阅读顺序建议：[README](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) → [架构与模块手册](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) → **本文** → [接缝契约 API 参考](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md) → [测试、构建与二次开发](file:///d:/kudi-project/shadow-empire-sim/docs/engine/build-and-testing.md)。

---

## 0. 为什么"时间"与"确定性"合成一册

这两件事在引擎里是**同一件事的两面**：

- **时间**决定"谁先谁后"。只要先后顺序依赖于任何非显式因素（哈希表枚举序、注册顺序、线程调度、真实时钟），结果就不可复现。
- **确定性**要求"同种子 + 同输入 = 逐位相同的世界史"。要做到这一点，仅"用固定种子的伪随机数生成器"远远不够——**所有排序都必须是全序且与插入序无关**，所有随机都必须**分域、持久**。

所以本册的结构是：先把时间轴讲清楚（§1–§2），再把支撑它的确定性不变式讲清楚（§3），最后是禁止清单与验证方法（§4–§6）。

一句话概括引擎的时间与随机纪律：

> **时间是 int 天，随机是唯一一条 PRNG，顺序一律显式全序。**

---

## 1. 时间模型

### 1.1 唯一粒度：天（day）

引擎内部**只有一种时间刻度：`int day`（绝对天）**，从日历起点起算。**引擎里不存在 `turn` 这个概念**——回合是**宿主层的派生量**，引擎不接收、不存储、也不换算它。

| 粒度 | 语义 | 承载者 | 典型用途 |
|---|---|---|---|
| **天 `day`** | **引擎唯一的时间粒度**、绝对天 | `WorldState.CurrentDay` + 所有 `*Day` / `*TArrive` / `*TOccur` 字段 | 事件预定、投递抵达、检查日、在途判定、主体决策相位（`IAgent.TickIntent(day)`） |
| 回合 | **宿主的派生量**（引擎不认识） | 宿主自己（本项目为 `NeoHarbor.Game.TurnLengthDays = 3`） | 宿主的行动点预算、界面节奏、调度分组 |

硬约束：**所有时间字段一律 `int`，不得用 `DateTime` / `TimeSpan` / 浮点时间**。见 [EventSkeleton.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventSkeleton.cs#L11-L17) 头注。

**"回合"在引擎里已经被彻底移除**（本轮重构）：`WorldState.CurrentTurn`、`IGameCalendar.CurrentTurn` / `TotalDays`、`SimpleGameCalendar.MonthsPerTurn`、`WorldContext.Turn`、`WorldTick.ResolveTurn`、`IAgent.TickIntent(int turn)`、`*PerTurn` 系列常量与字段名，全部改名为 `*Day` 或直接删除。若你在旧笔记、旧 ADR 或旧测试里看到 `turn` 参数，那是重构前的形态。

由此推出两条纪律：

- 引擎侧**不得**出现 `day / 90`、`day / TurnLengthDays` 这类"把天折算成回合"的算式——那是宿主的换算，引擎不该知道回合长度。
- 引擎侧**不得**新增 `*PerTurn` 命名或 `turn` 参数。

### 1.2 `IGameCalendar`：唯一的时间换算入口

定义在 [WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L171-L181)：

```csharp
public interface IGameCalendar
{
    int DaysInMonth(int year, int month);                   // 月的日数（CheckAnchor 月末顺延用）
    void ToDate(int absoluteDay, out int year, out int month, out int day);
    int ToAbsolute(int year, int month, int day);
}
```

**只有三个成员**——刻意**没有** `TotalDays`、也**没有** `CurrentTurn`：

- "今天是第几天"的唯一权威来源是 `WorldState.CurrentDay`（[WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L77-L80) 直接透传）。引擎不再从日历反推"当前时刻"。
- 日历只负责**历法换算**（绝对天 ↔ 年月日 ↔ 月长），不负责计时。

引擎**不假定任何具体历法**——一个月是 30 天还是真实月历，全部由宿主注入的实现决定。

### 1.3 `SimpleGameCalendar`：引擎内的参考实现

[WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L190-L218) 提供的实现，常量即规格：

```csharp
public const int DaysPerMonth = 30;
public const int StartYear    = 1911;
public const int StartMonth   = 12;
```

无 `MonthsPerTurn`、**无构造函数参数**（不再需要传起始回合）。几点必须注意：

1. **读"今天"要用 `WorldState.CurrentDay`**，日历上已经没有任何"当前天"属性。
2. **`ToDate` 在起始日返回 day = 1**（`dayInMonth + 1`），而 `ToAbsolute(1911, 12, 1) = 0`。二者在"月初是否从 1 计"上是自洽的，但**不要混用**："绝对天"从 0 起、"月内日号"从 1 起。
3. **固定 30 天月是刻意的反设计**（[WorldStateReader.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldStateReader.cs#L183-L189) 头注）：为了让 `CheckAnchor` 的"日号锚定"有确定性行为。**若替换为真实历法，必须同步 `CheckAnchor` 的月末顺延逻辑并补黄金基线测试**——这不是可选项。
4. 引擎内**只有一处**引用了 `SimpleGameCalendar.DaysPerMonth` 常量作为间隔（[EventEngine.SubmitResolution](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L257-L264)），其余一律走 `IGameCalendar` 注入。

> **宿主如何得到"回合"**：本项目宿主 `NeoHarbor.Game` 定义了 `TurnLengthDays = 3`，用 `day / TurnLengthDays` 派生出回合索引（用于行动点预算等）。这**完全发生在宿主层**，引擎只看到 `day`。所以"1 回合 = 几天"是**宿主的策略**，不是引擎的常量——文档与测试凡涉及回合长度，都要以宿主为准。

### 1.4 三个时间推进入口

引擎提供三个层次的推进 API，**从低到高**：

| 入口 | 位置 | 职责 |
|---|---|---|
| `WorldTick.ResolveDay(impacts, advanceDay)` | [WorldTick.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldTick.cs#L44-L99) | 结算一批冲击、写世界史、可选推进"当前天" |
| `EventEngine.AdvanceTo(day)` | [EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L282-L308) | 按天推进计划态：先跑检查点，再落地到期计划 |
| `PerceptionDecisionLoop.AdvanceToDay(day)` | [PerceptionDecisionLoop.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionDecisionLoop.cs#L93-L108) | `AdvanceTo` + 双相位 tick（完整闭环，推荐入口） |

#### `advanceDay` 的意义

`ResolveDay` 有一个关键重载语义（[WorldTick.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldTick.cs#L44-L66)）：

```csharp
WorldTick.ResolveDay(impacts)                     // advanceDay: true —— 开新的一天
WorldTick.ResolveDay(impacts, advanceDay: false)  // 同一天内的第 2..N 次行动
```

`advanceDay = true` 时执行 `_world.CurrentDay++`，然后把新的一天写进本批全部 `ImpactEvent.DayNumber` 与世界史节点；**为 `false` 时"当前天"不变**。这修掉了"每个玩家行动都推进一天"的早期 mock 行为。契约是：**天数只在"开新天"时 +1，同一天内的多次行动共用一个 `day`**。

反模式：同一天内对每个 impact 各调一次 `ResolveDay(impacts)`。正确做法是把该天的全部 impact 收集成一批，一次调用。

### 1.5 一个 tick 内部的时序（双相位）

`PerceptionDecisionLoop` 是"世界动起来"的地方，其顺序有明确因果（[PerceptionDecisionLoop.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionDecisionLoop.cs#L93-L141)）：

```
AdvanceToDay(day)
  │
  ├─ ① EventEngine.AdvanceTo(day)
  │      ├─ AdvanceChecks(day)            推进所有计划的周期性检查点
  │      ├─ 收集 ScheduledDay <= day 的未终结计划
  │      └─ 四级稳定序排序后逐个 ProcessDue(Pending → Occurred)
  │              └─ 落地瞬间触发 OnEventOccurred → MessageBus.Publish(ev)
  │                     （延迟为 0 的亲见/同城消息，就地在今天入队）
  │
  └─ ② TickTo(day)                        双相位 tick（ADR-0005 D8）
         ├─ 相位 1 · 感知：MessageBus.DeliverDue(day)
         │      └─ 把 TArrive <= day 的消息交给 listener.Agent.OnPerception
         └─ 相位 2 · 意图：按 listenerId 字符串序遍历主体
                ├─ IDayAwareAgent.OnTickDay(day)   先告知"今天几号"
                └─ IAgent.TickIntent(day)          主体产出决议
                       └─ EventEngine.SubmitResolution(r) → 新计划态
                              （新计划在未来某天到期，回到 ①，闭环合上）
```

**顺序不可交换**，理由：

- **① 先于 ②**：`AdvanceTo` 落地的事件会立即入投递；若其延迟为 0，**同一天的相位 1 就能把它送到主体手上**。这正是"势力层立刻知道"（S-D-01）的机械形态。若先跑相位 1，零延迟消息要等下一个 tick。
- **相位 1 先于相位 2**：主体在本 tick 的决策必须基于本 tick 已送达的全部消息；否则同一天内"知道"与"反应"的先后会取决于遍历顺序。
- **`OnTickDay` 先于 `TickIntent`**：`AutonomousFactionAgent` 用 `_today` 做冷却判定与账本衰减，若 `TickIntent` 先跑，它拿到的是上一次的天号（[AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L114-L117)）。
- **每个 `EventEngine` 只装配一个 `PerceptionDecisionLoop`**：构造时会把 `OnEventOccurred += Publish` 挂上；重复装配会重复入队，由 `WorldHistory.RecordMessage` 的重复键检查抛错拦下（[PerceptionDecisionLoop.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/PerceptionDecisionLoop.cs#L60-L66)）。

### 1.6 检查锚点：日号锚定，不是"每月"

`CheckAnchor`（[EventSkeleton.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventSkeleton.cs#L488-L532)）承载"连续 N 次达标才生效"这类计划的时间基准：

```
用户语义："支持率达标是 1 月 9 号 → 下次检查是 2 月 9 号"
     ↓ 锚定日号（9），不锚定"每 30 天"
CheckAnchor.AnchorDayOfMonth  = 9
CheckAnchor.IntervalDays      = 日历的 DaysPerMonth
CheckAnchor.FirstCheckDay     = 首次检查的绝对天
CheckAnchor.LastCheckDay      = -1 表示"尚未检查"
```

`EventEngine.SubmitResolution` 在计划创建时初始化锚点（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L257-L264)）：

```csharp
p.Progress.Anchor = new CheckAnchor(
    anchorDayOfMonth: DayOfMonth(r.ResolvedDay),            // 取决议日的日号
    intervalDays:     SimpleGameCalendar.DaysPerMonth,      // 参考日历的月长
    firstCheckDay:    r.ResolvedDay + SimpleGameCalendar.DaysPerMonth);
```

推进逻辑在 [AdvanceChecks](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L371-L398)：

```
nextCheck = (LastCheckDay < 0) ? FirstCheckDay : LastCheckDay + IntervalDays
if (nextCheck > day) 跳过
RunCheck(p, nextCheck)      // 求值条件 → 达标 +1 / 不达标 Cancelled / 结构性破坏 Cancelled
```

**v0.2 裁定（不可回退）**：任一检查失败 → **直接 `Cancelled`，不重置、不续算**。`ResolutionStatus.InterruptedLegacy` 保留枚举值仅供追溯，引擎**不得产出**（[EventSkeleton.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventSkeleton.cs#L138-L152)）。

**挂起中的计划不推进检查**（`AwaitingPlayerConfirmation == true` 时 `continue`）——世界暂停期间不应悄悄消耗检查次数。

硬约束：锚点计算**只能整数天加法**，不得出现 `Math.Pow`（承 ADR-0001 D4）。`AnchorDayOfMonth = -1` 表示"月末语义"（首次求值日超出某月长度时的顺延标记）。

---

## 2. 一次事件的四个时刻

引擎把"一件事"沿时间轴切开成四个显式字段，**不得合并**：

| 字段 | 含义 | 承载类型 | 产地 |
|---|---|---|---|
| `ResolvedDay` | **决议日**（"1.1 号定的"） | `Resolution` / `PendingOccurrence` / `OccurredEvent` | 决策相位 |
| `ScheduledDay` | **预定发生日**（"定在 1.4 日"） | `Resolution` / `PendingOccurrence` | `IResolutionFactory` 决定延迟 |
| `TOccur` | **实际发生日** | `OccurredEvent` / `Message` | 落地那天（`AdvanceTo` 传入的 `day`） |
| `TArrive` | **抵达某人手上之日** | `Message` | `TOccur + delay(渠道, 机密, 抖动)` |

`leadTime = TOccur - ResolvedDay` 会写进世界史的 `stateChanges`（[EventEngine.BuildOccurredChanges](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L921-L930)），供复盘与 UI 使用。

这条切分的意义：**"我决定了" ≠ "它发生了" ≠ "对手知道了"**。三个时刻之间各自可以出岔子（计划被撤销 / 目标已死 / 消息还在路上），而这些岔子都必须能在世界史里追溯。

### 在途 = 投影，不是队列

`Message.IsInFlightAt(day) := TOccur <= day < TArrive`（[MessageDelivery.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageDelivery.cs#L107-L111)）。

`TOccur` 字段是 ADR-0006 **D7 的必要补全**——D7 把在途消息定义为 `投影查询(tOccur ≤ now < tArrive)`，缺了 `tOccur` 这条查询就得回读事件表，"纯投影"就名不副实（[MessageDelivery.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageDelivery.cs#L93-L105)）。**不要把它当成冗余字段删掉。**

---

## 3. 确定性模型

### 3.1 五条不变式

| # | 不变式 | 违反后的症状 |
|---|---|---|
| **D-1** | 随机只有一个入口：`SimRNG` | 同种子结果漂移，重放对不上 |
| **D-2** | 随机**分域**（每域一条流），域名为 `"<模块>.<id>"` | 一处新增随机调用，扰动全部下游随机序列 |
| **D-3** | 流对象**必须持久持有** | 每次调用都从同一初值开始 → 抖动恒等、概率恒定 |
| **D-4** | 所有排序**显式全序**，与插入序/注册序/哈希序无关 | 新增一个主体，其他主体的先后全变 |
| **D-5** | 世界史 **append-only**，无 Update/Delete/Clear/Remove | 重放到第 N 天无法重建状态，因果链断裂 |

### 3.2 `SimRNG`：唯一的伪随机数生成器

[SimRNG.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/SimRNG.cs) 是**引擎内随机性的唯一入口**。CI 扫描禁止 `ShadowEmpire.Sim` 内出现 `new Random(`。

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

`NextInt` 是**半开区间**，这是最常见的 off-by-one 来源。`MessageBus.BuildMessage` 里的写法可作范例（[MessageBus.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageBus.cs#L197-L199)）：

```csharp
// 想要 [DelayMinDays, DelayMaxDays] 闭区间 → 上界 +1
int baseDelay = rng.NextInt(rule.DelayMinDays, rule.DelayMaxDays + 1);
```

### 3.3 分域流命名注册表

**每条逻辑随机域一条流，域名即契约**。下表是引擎内现有的全部域（新增域必须登记在此，且遵守 `<模块>.<id>` 命名）：

| 域名 | 产地 | 用途 | 持久性要求 |
|---|---|---|---|
| `agent.<factionId>` | [AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L96) | 自治势力的开火概率抽样 | 构造时创建，随主体存活 |
| `deliver.<listenerId>` | [MessageBus.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageBus.cs#L223-L232) | 投递延迟抖动 | **必须持久**：字典缓存，首次访问时创建 |
| `tiebreak.<pendingId>` | [EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L360-L363) | 同日到期计划的排序键 | 每域只取一次（pendingId 单调不复用） |
| `world.bootstrap` | 装配层（宿主/生成器） | 世界初始化抽样 | 由装配层持有 |

**为什么"每域只取一次"能成立**：`tiebreak.<pendingId>` 的域键是单调递增、从不复用的计划 id，故每个域恰好被访问一次，不存在"重复初值"问题。**这条推理不适用于可重复访问的域**——那些域必须由对象持有流实例（`_deliverStreams` / `RngStream` 字段）。

`SimRNG` 的构造是 `new SimRNG(worldSeed, streamName)`：**世界种子来自 `WorldState.Seed`（只读）**，流名来自上表。两者共同决定流初值——所以改流名 = 改随机结果，**流名一经发布即视为对外契约**。

### 3.4 稳定排序清单

引擎内所有"批量处理"都必须显式排序。当前共四处，**级别最高的纪律是不依赖插入序**：

#### ① 消息到期出队 —— `WorldHistory.DueMessages`

键 = **`(TArrive, listenerId 序数, EventId)`**（[WorldHistory.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldHistory.cs#L117-L136)）：

```csharp
if (a.TArrive != b.TArrive) return a.TArrive.CompareTo(b.TArrive);
int byListener = StringComparer.Ordinal.Compare(a.ListenerId ?? "", b.ListenerId ?? "");
if (byListener != 0) return byListener;
return a.EventId.CompareTo(b.EventId);
```

`listenerId` 取**字符串序（`Ordinal`）**而非注册序 —— 于是**新增/删除一个 listener 不改变其余消息的处理次序**（ADR-0006 D8 · R-13 教训）。

#### ② 同日到期计划 —— `EventEngine.ComparePendingStable`（四级键 + 兜底）

键 = **`ScheduledDay` 升序 → `Priority` 降序 → 不可打断者在前 → `Tiebreak` 升序 → `Id` 升序**（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L310-L344)）：

| 级 | 键 | 方向 | 首次被消费的条款 |
|---|---|---|---|
| 1 | `ScheduledDay` | 升序 | — |
| 2 | `Priority` | **降序**（高者先落地） | ADR-0008 D8.6.1（原用途"闸门满时谁被挤掉"，此处扩展到同日排序） |
| 3 | `Interruptible` | **不可打断者在前**（`false` 排前） | ADR-0008 D8.6.2「不让路」 |
| 4 | `Tiebreak` | 升序（**必要的随机**） | 用户裁定：甲称帝 vs 张山暗杀同日，两种先后都必须可达 |
| 5 | `Id` | 升序（**兜底**） | 保证全序，防 `Tiebreak` 浮点碰撞；承 R-13 |

`Tiebreak` 在**计划创建时**由 `tiebreak.<pendingId>` 域取定并**存进 `PendingOccurrence`**，而不是排序时现算。这保证"同日新增/删除一个计划不会改变其余计划的先后"——若改成"排序时对整批洗一次牌"，多一个事件就会重洗，别人跟着变（[EventEngine.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/EventEngine.cs#L346-L359)）。

#### ③ 主体遍历（双相位 tick 相位 2）—— `MessageBus.ListenersInStableOrder`

键 = **`listenerId` 字符串序（`Ordinal`）**（[MessageBus.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageBus.cs#L136-L141)）。`Publish` 的入队迭代也走同一序。

#### ④ 自治主体的候选评估 —— `AutonomousFactionAgent.Evaluate`

键 = **强度降序 → 对方 id 序 → 计策族序**（[AutonomousFactionAgent.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/AutonomousFactionAgent.cs#L184-L192)）：

```csharp
candidates.Sort((a, b) => {
    int byStrength = b.Strength.CompareTo(a.Strength);          // 强度降序
    if (byStrength != 0) return byStrength;
    int bySubject = string.CompareOrdinal(a.Subject ?? "", b.Subject ?? "");   // 对方 id 序
    if (bySubject != 0) return bySubject;
    return string.CompareOrdinal(a.SchemeFamily ?? "", b.SchemeFamily ?? "");  // 计策族序
});
```

注释明写"**禁依赖字典枚举序**"——因为候选来自 `PerceptionLedger` 的内部字典，不排序就直接遍历会依赖 `Dictionary` 的枚举顺序。

**排序必须用 `string.CompareOrdinal`，不能用 `string.Compare`（默认 CurrentCulture）**，否则结果随宿主机的区域设置漂移。

### 3.5 append-only 世界史与投影

`WorldHistory`（[WorldHistory.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/WorldHistory.cs)）是整个确定性的**存储底座**：

- 本区**只有 `Record*` 写入与 `Get*` 读取**，不得出现 `Update` / `Delete` / `Clear` / `Remove`。
- "已投递"**不是** `Message` 上的可变布尔位（那等于 Update），而是**追加一条台账键** `_deliveredKeys`（`RecordMessageDelivered`），使"投递"本身也是一条世界史事实。
- 队列状态不独立存放：若队列是独立的可变状态，"队列里有什么"就不在世界史里 → 重放到第 N 天无法重建 → 同种子不可复现，且因果回溯断裂。
- 重复入队 = 调用方 bug，`RecordMessage` 按 `(eventId, listenerId)` 键**抛错不静默覆盖**。

`CausalNode.StateChanges` 让每条史节点自带"状态从什么变成什么"（如 `hawk: "12.0 -> 18.5"`），`FormatCausalChain(nodeId)` 可递归打印完整因果链——这是 P4「复盘可追溯」的数据基础。

**投递的记账顺序**（[MessageBus.DeliverDue](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageBus.cs#L253-L281)）：**先记账，再交付**。

```csharp
_history.RecordMessageDelivered(msg.EventId, msg.ListenerId, day);   // ← 先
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
| 浮点时间轴 | `rg "double .*Day\|float .*Day"` 人工审查 | 时间字段必须 `int` |
| `WorldHistory` 的 `Update/Delete/Clear/Remove` | `rg "(Update\|Delete\|Clear\|Remove)\w*\(" ShadowEmpire.Sim/WorldHistory.cs` | 破坏 D-5 |
| 依赖 `Dictionary` / `HashSet` 枚举序做**有序**处理 | 人工审查（候选必须先 `Sort` 或先按显式键收集） | 破坏 D-4 |
| `string.Compare`（非 Ordinal）参与排序 | `rg "string\.Compare\(" ShadowEmpire.Sim` 人工审查 | 区域设置漂移 |
| 投递延迟的解析式（`decay^(t−t_m)` 等） | 人工审查 | ADR-0006 D3：一律查表 |
| `Math.Pow` 用于**天数/锚点**计算 | `rg "Math\.Pow" ShadowEmpire.Sim` 人工审查 | ADR-0001 D4 禁超越函数（注：`PropagationEngine.DistanceDecay` 的距离衰减是**模块公式**，属允许范围） |
| `new ImpactResolver(` 在编排代码内 | `rg "new ImpactResolver\(" ShadowEmpire.Sim/WorldTick.cs` → 0 命中 | 接缝纪律，见 [seams.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md#iimpactresolver) |

---

## 5. 如何验证复现性

判定标准：**同种子 + 同输入序列 → 世界史逐节点相同**。

可断言的对象（都是只读快照，直接构造期望值即可）：

| 断言点 | 取数方式 |
|---|---|
| 世界史节点序列 | `history.GetAllNodes()` 的 `(DayNumber, EventType, Description, CauseIds)` 全等 |
| 事件序列 | `engine.Occurred` 的 `(Id, TOccur, EventType, Targets)` 全等 |
| 投递台账 | `history.GetDeliveredMessageKeys()` 集合全等 |
| 在途投影 | `history.InFlightMessages(day)` 的 `(EventId, ListenerId, TArrive, Fidelity, Channel)` 全等 |
| 计划态快照 | `engine.Pending` 的 `(Id, ScheduledDay, Tiebreak, Status)` 全等 |

写测试时的三条要点：

1. **`Tiebreak` 是浮点**，比较时用容差或直接比较两次运行的取值是否完全一致（同种子应逐位相同）。
2. **两次运行必须各自完整构造一遍**引擎装配（`WorldState` / `WorldHistory` / `EventEngine` / `MessageBus` / agents），不要复用实例。
3. **改变一个与目标无关的输入**（如多注册一个 listener、多提交一个 plan）后，**不受影响的部分必须逐位不变**——这是对 D-4 的直接检验。

测试项目的构建与判据见 [build-and-testing.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/build-and-testing.md)。

---

## 6. 已知边界与扩展注意

以下是**当前的实现边界**，二次开发时需自行处理，不要假定引擎已覆盖：

| 项 | 现状 | 说明 |
|---|---|---|
| `NextFloat` 的浮点精度 | 内部 `double` 映射后转 `float` | 跨语言复现时注意 `float` 转换点一致；`NextRaw()` 是逐位精确的 |
| `WeightedRandom` 的枚举序 | 遍历 `weights` 的 `Dictionary` 枚举 | 同插入序的 `Dictionary` 枚举序在 .NET 上是确定的，但**权重相等的键的命中顺序**依赖插入序；如需强保证，调用方应先按显式键构建 |
| `Tiebreak` 浮点碰撞 | 由第 5 级 `Id` 升序兜底 | 不会挂，但两条计划的先后可能不反映"随机意图" |
| 延迟取整 | `Math.Round(..., MidpointRounding.AwayFromZero)`（[MessageBus.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/MessageBus.cs#L201-L205)） | 改动取整方式会改全部投递时刻 → 视为破坏性变更 |
| `WorldHistory` 的内存增长 | 无裁剪 | append-only 是刻意的；长局的内存策略由宿主决定，引擎不提供 `Clear` |
| 地理距离项 | **未实现** | ADR-0006 D3 公式第二项 `(1 + distCoef × 距离)` 未接线；缺的是 seed 里的**城市实体**（城名 + 大区），距离表本身已存在 |
| `fidelity.<listenerId>` 抽样域 | **未实现** | 当前保真度 = 基准 × 档位乘子，为确定性查表，非抽样 |
| 无界增殖三闸 / 事件 TTL | **未实现** | D9 未落地，当前依赖 `MaxPendingPerFaction = 30` 与密度配额模块（见 [architecture.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) G3） |

> 沿革说明：源码注释中出现的 `ADR-0001`…`ADR-0019` / `control-manifest.md` / `agents/constraints.md` / `§十五.x` 等编号，是**外部档案**的引用，多数不在本仓库内。引用它们的注释在本文中都被翻译为**自述机制**；不要假设读者持有那些档案（见 [README](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) 的"沿革与命名"）。
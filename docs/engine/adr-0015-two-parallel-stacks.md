# ADR-0015 · 两条并行管线：栈一（`WorldState` 系）与栈二（`SimWorld` 系）

- **状态**：已接受（记录现状 + 选型归属；**不合并、不删除任何一条**）
- **日期**：2026-09-30
- **相关**：[ADR-0011](adr-0011-truth-world-state-system.md)（`WorldView` 冻结）、[ADR-0012](adr-0012-sim-loop.md)（六阶段 Sim Loop）、[seams.md](seams.md) §4 最小装配
- **触发**：《神弃之地》R-10 spike —— 同一进程内两个引擎实例 + 延后战报交付，`dotnet run` → 6/6 通过，但暴露了本条

---

## 1. 背景

引擎里存在**两条互不相通的管线**。它们连"世界"都不是同一个类型：

| 栈一 · `WorldState` 系 | 栈二 · `SimWorld` 系 |
|---|---|
| `WorldState`（**abstract**，调用方实现） | `SimWorld`（**sealed**，引擎实现） |
| `WorldStateReader` · `ConditionEvaluator` | `WorldView`（冻结投影） |
| `WorldHistory`（消息台账） | `SimWorld._history`（`List<WorldFact>`） |
| `EventEngine` | `EventRouter` · `InFlightQueue`(`IRoutePlanner`) |
| `MessageBus`（`IMessageRouting`） | `ActionSubmitter`（`IActionSubmitter`） |
| `PerceptionDecisionLoop` | **`ImpactPipeline`**（`IActionTranslator`→`IImpactResolver`→`ITargetLookup`） |
| — | `AgentRegistry` · `SimLoop`（六阶段）· `IAiDriver` · `IStrategicScheduler` |

两条栈都自洽、都编译、都有活体调用方：

- **栈一** ← `verify/ShadowEmpire.Demo.CoalHill`（`Court.Build`）
- **栈二** ← `verify/ShadowEmpire.WarCore`（《界河》，`Battle.cs:116-138`）
  与 `ShadowEmpire.Sim.Tests` 的多数用例

**问题**：`docs/engine/seams.md` §4 的「最小装配」只示范了**栈一**。
按它装配的调用方**不会得到影响阶段** —— 世界不会因为决议而改变，且**不报错**。

---

## 2. 事实（本次 spike 测得，非推断）

### 2.1 栈一有调度、**没有接收端**

```
EventEngine.SubmitResolution(Resolution{ ScheduledTick = T+8 })   ✅ 入史 + 建计划态
EventEngine.AdvanceTo(T+8)                                       ✅ 产出 OccurredEvent + 写 WorldHistory
MessageBus.Publish → 投递                                        ✅ 有消息
PerceptionDecisionLoop.AdvanceTo                                 ❌ 无任何 IImpactResolver 调用
```

**结果**：事件发生、世界史记账，**而世界不变**。

> ⚠ **这是硬约束 5「不静默降级」的一个反例形态**：
> 失败是**静默**的，且**世界史计数是增长的** —— 只看条数会以为它在工作。
> 这是 `InFlightQueue.Pull` 漏投（ADR-0009 D5 已修）之后的**第三个同类问题**。

### 2.2 栈二有结算、**没有调度**

`ResolvedAction`（`IActionSubmitter.cs:32-39`）**没有 `ScheduledTick` 字段**；
`ActionSubmitter` 只在**当 tick** 结算。

「延后 T+N 送达」必须由**调用方**持有一个按 tick 的待办队列：

```csharp
for (int i = pending.Count - 1; i >= 0; i--) {
    if (pending[i].Key != tick) continue;
    var a = pending[i].Value;
    pending.RemoveAt(i);        // 一次性移除 ⇒ 不可能重投
    submitter.Submit(a);
}
```

**归属**：不重保证来自**队列的一次性移除**，不是来自引擎。
引擎的贡献是 `RunImpact` 会 `DrainForImpact` —— **一个动作不会被结算两次**。
但**「把同一条投两次」这个 bug，引擎兜不住**。

### 2.3 一个会静默失败的目标解析

`ImpactPipeline.ResolveTarget`（`ImpactPipeline.cs:228-239`）只做 `int.TryParse`：

```csharp
if (int.TryParse(targetId, ..., out agentId)) return _targets.Get(agentId);
return null;      // → AppendFailure(succeeded:false) + 不调用 ApplyImpact
```

`ImpactEvent.TargetId` 传非数字 → 动作记失败，**世界史上仍多一条事实**。

---

## 3. 决策

### D1 · **不合并、不删除**任何一条

两条栈都保留、都可用。合并它们要同时改动 `WorldState`（abstract）与
`SimWorld`（sealed）两套世界模型，**收益不足以支撑风险**。

> **`WorldTick` 标 `[Obsolete]`（2026-09-30 定）。**
> 它同时踩中两条：全仓无人调用，**且**它属于栈一（无影响阶段接线）。
> 类与全部 public 成员均已标注，并指明替代者 `ImpactPipeline`。
>
> **保留而不删除**：它仍在 `public` 面上，删了破坏下游引用；下个大版本移除。
>
> 连带：`ImpactResolverSeamTests` 的 S1–S4 **改测 `ImpactPipeline`**，
> 而不是用 `#pragma` 压掉 CS0618——后者会让一条已死的路径继续看起来有覆盖。
> **接缝没死，只是换了个注入点。**

### D2 · **`docs/engine/seams.md` §4 最小装配必须补一条选型提示

现有「最小装配」只给栈一，且**不提示它没有影响阶段**。
补一句显式警告，并在同节给出栈二的最小装配形状。

### D3 · 调用方的选型**不属于引擎文档**，但引擎必须让选型**可判**

`WorldTick` 的孤儿状态、`ResolvedAction` 无 `ScheduledTick`、
`ResolveTarget` 只认数字 —— 这三处共同导致选型**无法从公共面一眼看出**。
把它们在 `docs/engine/00-index.md` 汇总成一张两栈对照表。

### D4 · 第三方游戏的归属：**栈二**

| 理由 | |
|---|---|
| 《界河》已在其上跑通 | 零迁移成本 |
| 有影响阶段 → 世界会因决议而改变 | 决定性 |
| 有 LLM 战略层（ADR-0012 D6） | 多主体各自算账 |
| 完整六阶段 | 感知/决策/影响/衰变分离 |

**代价（已知并接受）**：
1. 失去引擎侧 tick 调度 → 调用方自建待办队列（~15 行）
2. 失去 `IFieldBinder` / `IEntityRegistry` / `ConditionEvaluator` 整套声明式条件
   —— 这些**只挂在栈一的 `WorldStateReader` 上**
3. 栈二读状态靠**调用方直接持有自己的对象**，不走路径字符串

> **第 2 条的缓解**：栈二里 `IImpactResolver.ApplyImpact(ITarget, ImpactEvent)`
> 拿到的是**调用方自己的对象**，直接读即可。声明式条件的价值在"剧本化规则"，
> 规则由调用方写时，路径字符串是**净负担**。
> **`IFieldBinder` / `FieldKey` 不删** —— 它属于栈一，栈一还在。

---

## 4. 后果

### 正面

- 选型问题对下游游戏**一次性消解**（不必各自踩一遍 spike）
- 两条栈的边界写进档案，不再靠"读代码猜哪条能跑"

### 负面 / 待办

- **引擎有两套公共面**这件事本身是负债。第三方可能照 `seams.md` §4 装出栈一，
  然后**静默拿到一个不改变世界的循环**。→ D2 的警告是唯一防线，**必须落实**。
- 栈一的条件系统（`Conditions` / `PathCondition` / `IFieldBinder` / `FieldKey`）
  在栈二里**完全用不上**。**新游戏只应写一套**。
- 引擎侧无 `ScheduledTick` 调度，**每个需要延时的调用方都要自己写一遍队列**。
  同一段逻辑写 N 遍的风险实在。→ **已记为候选缺口**，是否给 `ResolvedAction`
  补 `ScheduledTick` 留待后续。

### 未决

- `InFlightQueue` 与 `MessageBus` 两套投递层是否该收敛？—— 本 ADR 不处理
- 引擎侧无 `ScheduledTick` 调度，是否给 `ResolvedAction` 补一个？—— 候选缺口，**每个需要延时的调用方都要自己写一遍队列**（同一段逻辑写 N 遍）
- `WorldTick` 的下个大版本移除计划 —— 见 D1，暂不定日期

---

## 5. 证据

| 结论 | 出处 |
|---|---|
| 《界河》跑栈二 | `verify/ShadowEmpire.WarCore/Battle.cs:116-138` |
| CoalHill 跑栈一 | `verify/ShadowEmpire.Demo.CoalHill/Court.cs:58-109` |
| 栈一产事件不产影响 | `Events/PerceptionDecisionLoop.cs` 全文无 `Impact` 引用 |
| `ResolvedAction` 无 `ScheduledTick` | `Core/IActionSubmitter.cs:32-39` |
| 目标解析只做 `int.TryParse` | `Core/ImpactPipeline.cs:228-239` |
| 双实例 6/6 通过 | 某调用方《神弃之地》`prototypes/r10-nested-world-spike/`（`dotnet run`） |

> **后续补强**：该 spike 初版的 6 条判据里，**并存 / 不串 / 隔离 / 无残留 全跑在栈一**，
> 而选型最终落在栈二——即核心结论当时在选定栈上**没有直接证据**。
> 已补 **A2 / B2 / C2 / F2** 四条栈二版本，现 **10/10**。
> 补测时 C2 第一版是**空洞通过**（主世界事实流本来就是空的，"空摘要 vs 空摘要"恒相等），
> 现已显式断言非空洞才算通过。
> 教训与记录见 [ADR-0016](adr-0016-simworld-history-tiers.md)。

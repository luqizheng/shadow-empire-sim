# ADR-0016 · `SimWorld` 事实流的分层保留：推导事实不可裁，审计事实可抽干

- 状态：**已接受**（记录问题与提案，尚未实施）
- 日期：2026-09-30
- 相关：[ADR-0015](adr-0015-two-parallel-stacks.md)（两条并行管线）· [ADR-0001](00-index.md)（唯一时间基元）
- 来源：某调用方（《神弃之地》私有仓）的落盘设计。
  该设计在核实"栈二用了哪些历史存储"时提出本 ADR 的问题清单。
  **本文所有结构性论断均已对源码逐条复核**，出处见每节。
  引用其结论是为了记录**触发来源**，不是让引擎依赖那个项目。

---

## 一、背景：栈二只有**一个**历史存储

常见的误解是"引擎有两个历史存储：`WorldHistory` 与 `SimWorld._history`"。
**这只对栈一成立。**

复核（`rg -c "WorldHistory"`，排除 `obj`/`bin`）：全部 33 处引用都在
`EventEngine` / `MessageBus` / `MessageDelivery` / `MessageRouting` /
`PerceptionDecisionLoop` / `WorldTick` / `IEventClassifier` / `ImpactTypes`、
CoalHill demo、测试与文档。
**`SimWorld.cs`、`ImpactPipeline.cs`、`SimLoop.cs`、`EventRouter.cs` 四处零引用。**

| | 栈一 | **栈二** |
| --- | --- | --- |
| 历史存储 | `WorldHistory`（消息台账，append-only）**+** 调用方的 `WorldState` | **`SimWorld._history`（`List<WorldFact>`）—— 仅此一个** |
| 状态住在哪 | `WorldState`（调用方实现） | **就在事实流里**（`Derive` 从历史投影出 `WorldView`） |

**推论：ADR-0001 D1「在途消息是世界史的投影」在栈二里不适用。**
栈二没有那条依赖。分层保留的方案必须**只针对 `SimWorld._history` 设计**。

---

## 一之二、🔴 BUG-1：栈二的 `WorldView` **可证明恒为空**

> **本条比 E1–E8 任何一条都严重**：它不是性能问题，是**功能级**的。
> 且它与本 ADR 原本的主题（记录档位）无关，是 R-4 基准程序顺带挖出来的。
> 发现者：R-4 基准（`benchmarks/`）；**结构事实已逐条复核**（见下）。

### 事实链

| # | 事实 | 出处 |
| --- | --- | --- |
| 1 | `SimWorld.Derive` **只**投影 `RelationChangedFact` 与 `AgentSelfStateChangedFact` | `SimWorld.cs:290-320` |
| 2 | 引擎里 `new RelationChangedFact` 出现 **0 次** | 全文件 `rg` 实测 |
| 3 | 引擎里 `new AgentSelfStateChangedFact` 出现 **0 次** | 全文件 `rg` 实测 |
| 4 | 栈二**唯一**的写入口 `ImpactPipeline` 写的是 `StateChangedFact` | `ImpactPipeline.cs:289` |
| 5 | 而 `Derive` **不读** `StateChangedFact` | 同事实 1 |
| ⇒ | **栈二没有任何代码路径能产出 `Derive` 认的那两种事实 ⇒ 投影恒为空** | |

两种推导事实**只在测试里被手工 `Append`**（`TestWorldStateSystem` / `TestSimLoopCouncil` / `TestBehaviorNodes`），
用来搭场景——**于是 158 项测试全绿，却从未走过真实生产路径**。

### 后果（三条，全部静默）

1. `IAiDriver` 收到的 `PerceptionView.World` 读不到任何主体状态 —— `WorldView.AgentField(...)` 恒返回 `default`。
2. `WorldView.ComputeHash()` 只随 `At` 变 ⇒ `TickScopedViewCache` 声明的"世界变了就失效"**永不因世界变化而触发**。
3. `IActionTranslator.Translate(action, view)` 拿到的 `view` 恒空 —— 翻译器无法经引擎读当前世界。

### 为什么《界河》没暴露它

`verify/ShadowEmpire.WarCore/Seams.cs:64` 的 `BattleTranslator.Translate(ResolvedAction, WorldView)`
**完全不使用 `view` 参数**，改读自己持有的 `_battle` 状态。
全仓 `rg` 确认 WarCore 里 `RelationChangedFact` / `AgentSelfStateChangedFact` 出现 **0 次**。

⇒ **活体调用方是靠"绕过 `WorldView`"工作的**，代价是这条投影链从未被真正使用过。

### 讽刺之处

R-4 实测到的 **O(ticks²) 漂移（`ms/tick(t) = a + b·t`）100% 来自阶段②**，
机制是 `SimWorld.Advance()` 每 tick 把 `_cachedView` 置 null，
下一 tick `RunPerception` 第一个读 `_world.View`，于是 `Derive()` **每 tick 全量重扫整条历史**。

> **而它每 tick 扫出来的，是一个可证明恒空的字典。**
> 这不是一个"有代价的功能"，是一个**什么都不产出的 O(history) 循环**。

### 处置

**这不是"引擎缺一个 API"，是"栈二的核心读路径从未接通"。**
§二 推导事实不可裁的结论**依然成立且更重要了**——
但前提是先有东西写进那两种事实。

修法有两个方向：

| 方向 | 含义 | 优点 | 代价 |
| --- | --- | --- | --- |
| **A · 让 `Derive` 认 `StateChangedFact`** | 读侧补上唯一已经在写的那个事实 | **零额外写入**；事实条数不变（`_factIds` 不涨）；调用方无需任何改动 | 需定义 `StateChangedFact` → 字段的投影规则；`StateChangedFact` 带 `TargetId`/`SubjectPath`，要映射成 `WorldView` 的 `(subject, field)` |
| **B · 让写入口也产出推导事实** | `ImpactPipeline` 额外 append 推导事实 | `Derive` 契约不变 | **事实条数上升**，而 `_factIds` 永不回收（E2）⇒ **放大那个 1.12 GB 问题**；每次状态变更写两遍 |

> **建议 A。** 决定性理由是 B 会**加剧 E2**——
> 而 E2 已经是本次实测里最硬的墙（~5.2 GB 常驻）。
> 用一个放大内存墙的方案去修一个读路径 bug，方向是反的。
>
> A 的额外好处：它让 §二 的"推导集不可裁"这条约束**变得可度量**
> —— 投影事实 = 状态变更事实，条数由动作数决定，而不是由主体数 × 决策轮数决定。

⚠ **在选定之前，任何依赖 `view.World` 的调用方都是在读空气。**
本项目的对策见 [`R-16`](file:///D:/kudi-project/godforsaken/design/engine-validation.md)
——它与本 ADR 无关，是游戏侧自己的实现纪律，但**记在这里以免下一个人重新踩一遍**。

> ### ✅ 三次独立确认
> 1. **R-4 基准程序**（从 tick 吞吐方向）
> 2. **我**（从 E4/E5 的 CPU 成本方向推）
> 3. **《神弃之地》原型 0**（从"影响管道改了数值、AI 读不到"的方向）
>
> 三条路径**互不知情**，结论重合。**该项已无疑问，可以按上面的建议排期。**

> ### ⚠ 原型 0 撞出的另两条栈二缺口（已补进 `seams.md` §4.1）
> 这两条与 BUG-1 无关，是**独立**的装配缺口：
>
> | # | 缺口 | 后果 |
> | --- | --- | --- |
> | **A-2** | **`IAgent` 没有桥** —— `PerceptionEvent.Message` 是**栈一**的 `Message`（`Events/MessageDelivery.cs:76`），栈二 `EventRouter` 产出 `MessageEnvelope`，无继承关系、引擎不接 | 任何栈二调用方都得自己写这层适配。且栈一 `Message` **没有 `Kind` 字段**，判类型只能走 `Payload` |
> | **A-3** | **`SimLoop` 不调 `IAgent.OnPerception` / `IAgent.TickIntent`** —— 这两个方法**没有任何调用方** | 调用方必须自己搭桥，否则主体收不到感知也发不出意图 |

> ### ⚠ 修 A 之后，E8 里的 PERF-3 会变成 routing 的新主导项
> `AgentRegistry.All()` 每次 `new List<int>(keys)` + `Sort()`，
> `RunRouting` 与 `RunPerception` 每 tick 各调一次。
> 在 BUG-1 存在时它被 `Derive` 的开销盖住；**修完 A 之后它会浮出来**。
> 两者应当一起排期，否则会出现"修完这个，那个变成瓶颈"的来回。

---

`SimWorld.Derive`（`World/SimWorld.cs:290-320`）构造 `WorldView` 时
**只读两种事实**：

| 类别 | 事实类型 | 谁读 | 能否裁 |
| --- | --- | --- | --- |
| **推导事实** | `RelationChangedFact`（:300）<br>`AgentSelfStateChangedFact`（:307） | `Derive` → `WorldView` → **每个 AI 的决策输入** | ❌ **绝对不可裁** |
| **审计事实** | `ActionResolvedFact`<br>`StateChangedFact`<br>`MessageIssuedFact`<br>`MessageCancelledFact` | 引擎**从不读回**。只被人看 | ✅ 可抽干 |

> ### ⚠ 这是本 ADR 最要紧的一条
>
> **"不记"如果按"清空审计事实"实现，是正确的。**
> **如果按"清空全部事实"实现，每个 AI 会立刻失明**——因为 `WorldView` 就是从历史投影出来的。
>
> 所以记录档位的定义必须是：
> **推导事实永远写；审计流（`ActionResolvedFact` + `StateChangedFact` + 消息事实）才是被分档的对象。**
>
> 推论（对调用方的硬约束）：每个主体每决策轮**至多 1 条**
> `AgentSelfStateChangedFact`，多个字段打包进一个 `PayloadRef.ContentId`。
> 否则推导集本身就不可裁，内存地板会比审计流大得多。

---

## 三、现状：分档**当前不可实现**

以下均为本轮复核结果，非推测。

| # | 缺口 | 证据 |
| --- | --- | --- |
| **E1** | **不存在抽干/导出 API。** `rg "Trim\|Compact\|Drain\|Evict\|Flush\|Persist\|Serializ"` 只命中 `ActionSubmitter.DrainForImpact`（动作队列，与历史无关） | `Core/IActionSubmitter.cs:68,126` |
| **E2** | **`_factIds`（`HashSet<ulong>`）只增不减。** `Append` 只 `Add`，全仓无 `Remove` | `World/SimWorld.cs:169,214` |
| **E3** | **没有分档开关。** 7 处 `_world.Append(...)` **全部无条件** | `EventRouter.cs:120,151`；`ImpactPipeline.cs:212,244,254,289`；`SimLoop.cs:253` |
| **E4** | `ImpactPipeline.FindFact` 在整个 `History` 上倒序线性扫描 —— **但实测不是当前热点**（见下） | `Core/ImpactPipeline.cs:299-306` |
| **E5** | `CausalChain` 是**属性**，每次访问 `new CausalChain(_history)` —— **实测单次 205.5 ms @ 4 M 事实**，但不在六阶段循环内 | `World/SimWorld.cs:189` |
| **E6** | `MessageIssuedFact` 只有 `MessageId / From / To / ArrivesAt` —— **没有 `Kind`、没有 `Payload`**。账本物理上说不出一条消息说了什么 | `World/WorldFact.cs:201-216` |
| **E7** | `MessageRouting.cs:72-74` 注释称消息体存放在 `MessageIssuedFact` —— **事实错误**（见 E6） | `Events/MessageRouting.cs:72-74` |
| **E8** | **`InFlightQueue` 的索引退化 + 永不裁剪 ⇒ 每 tick O(主体数 × 累计消息数)**。三重叠加，见下文 | `MessageRouting.cs:79,159-165,181-214`；`MessageEnvelope.cs:89-99`；`SimLoop.cs:151-155` |

### E8 的三重叠加（本次 R-4 实测的头号发现）

**① 索引的"逐消息判别位"是常数。**
`MakeKey` = `recipient(32) | arrivesAt(16) | (id & 0xFFFF)`，
但 `MessageId.NewId` 的布局是 **高 32 = tick · 中 16 = seq · 低 16 = Fnv1a16(worldSeed,"msg")**
（`MessageEnvelope.cs:86,97`）——**低 16 位对整局是同一个常量**。

⇒ 同一 `(recipient, arrivesAt)` 的所有消息**塌进同一个 key**，
桶里的 `List<MessageEnvelope>` 无限增长。索引从"每消息一个 key"退化成"每 (收件人, 到达刻) 一个 key"。

**② 桶永不裁剪。**
`Pull` 的注释明写「不删除元素」（`MessageRouting.cs:174-175`），
而 `_byRecipient` 上**没有任何 `Remove` / `Clear` / `Prune`**
（全文件仅 5 处引用，全部是声明 / 构造 / 插入 / 遍历）。
`InFlightQueue` 由调用方注入，**活到整局结束**。

**③ 每个主体每刻都全表扫。**
`SimLoop.RunRouting` 对 `_registry.All()` 逐个调 `_router.Deliver(agent.Id, at)`
（`SimLoop.cs:151-155`），每次把整个 `_byRecipient` 走一遍。

**三者相乘：**

```
每 tick 成本 ≈ 主体数 × 累计消息总数
```

> ### ⚠ 这不是"2000 主体有点慢"，这是**结构性的**
> 累计消息数随刻数**线性增长**，而每刻都要全扫一遍 ⇒ **整局 O(n²)**。
> 2000 主体 × 5000 刻在有稳定消息率时**不可行**，
> **且靠调参救不回来**——必须改引擎（裁剪 + 让判别位真正起作用）。
>
> 本项由 R-4 基准程序发现（tick 吞吐扫主体数与在途消息数两维），
> 结构事实由本文逐条对源码复核。**这是本次「用游戏验证引擎」最实质的一个产出。**

### E8 的修法（含一处必须避开的陷阱）

`_byRecipient` 已经是 `SortedDictionary`（`:79`），
且 `recipient` 占键的高 32 位 ⇒ **同一收件人的 key 天然连续**。

**可安全做的**（O(m) → O(log m + k)）：
下界 seek 到第一个 `keyRecipient == target` 的 key，
向前迭代，**一旦 `keyRecipient != target` 就 `break`**。

> ### ⚠ 别和 pitfall 42 搞混，也别和本项的 ① 搞混
> `site/tutorial/12-pitfalls.md` 第 42 条禁的是
> 「预计算 `lo/hi` 双界 + `break`」——某收件人的 key 超过 `hi` 时会终止**整个字典**的扫描。
> 上面这个 `break` 不是那一种：它以「当前 key 的收件人 ≠ 目标」为条件，
> 而在 `SortedDictionary` 上这**恰好等价于"已越过目标区段"**。
>
> 但 seek **只解决②③的一部分**：桶内那条 `List` 仍然要全扫，
> 而它的长度随累计消息数增长。**要真正压平 O(n²)，必须同时解决 ① 和 ②**：
> 让判别位真正逐消息唯一（桶长度回到常数级），并给已投递的桶一个裁剪时机。
>
> ⚠ 改 ① 动的是 key 布局，**pitfall 43（`<<16` 不可"简化"）与 42 的推理都建立在当前布局上**，
> 改之前必须重跑这两条对应的回归测试。

**顺序约束**：本项是 R-4 tick 预算的**头号结论**，
但基线已在**未优化**代码上测出。改完必须用同一套基准重测拿增量。

### E3 的隐藏地雷：抽干会打断因果

`SimWorld.Append` 校验三条，其中一条是
`fact.Cause.Kind == CauseKind.Fact && !_factIds.Contains(fact.Cause.Ref)` → 抛
`CausalityViolationException`（`SimWorld.cs:217`）。

**所以裁掉 `ActionResolvedFact` 会让指向它的 `StateChangedFact.Cause` 变成孤儿，
下一次 `Append` 直接抛错。** 分档策略**必须同时改写因果指针**
（把被裁事实的 cause 重挂到其上游，或标记为 `CauseKind.None`），
否则"不记"档一开就崩。

### E2 的量级

游戏侧估算：56 M 条事实时 `_factIds` 约 **1.12 GB**，**与分档无关**——
它记录的是"曾经存在过的所有 id"，不看你保不保留那些事实。

`Advance()` 已经重置 `_factSeq`，说明**每 tick 的 id 窗口**是天然边界。
但跨 tick 的 `Cause` 引用需要一个明确契约（例如"只允许回指 N tick 内"）。

## 三之二、抽干能砍常数，**砍不掉 O(ticks²)**

R-4 实测：阶段② 漂移 100% 来自 `Derive` 每 tick 全量重扫历史
（`Advance()` 每 tick 把 `_cachedView` 置 null，`RunPerception` 第一个读 `View`）。
容易的结论是「抽干就修好了」。**不是。**

```
不抽干：每 tick 净增 2 000 条审计事实（2000 主体 × 1 动作 × 2 条）
       ⇒ tick t 时 |history| ≈ 4 000·t          ⇒ 总时长 O(N · ticks²)

抽干后：审计事实每刻抽走，但**推导事实不可裁**（§二），
       每 12 tick 增 1 轮 × 2 000 主体 ⇒ 每刻净增 ≈ 167 条
       ⇒ tick t 时 |history| ≈ 167·t           ⇒ **仍是 O(N · ticks²)**
```

**抽干把斜率压掉约 24×**（4 000 → 167），R-4 那 416 s 大概落到十几秒量级——
**这是个真实的、可观的收益，但它不是修好**：
曲率还在，2 000 主体 × 5 000 tick 之所以能跑，
只是因为 5 000 还不够大。

> **要真正压平，投影必须增量化**——在 `Append` 时顺手更新投影，
> 而不是每 tick 从头重算。**这和 BUG-1 是同一件工作**：
> 修 BUG-1 的方向 A（让 `Derive` 认 `StateChangedFact`）
> 与"让投影增量化"是同一处改动的两面。
>
> ⇒ **排期上应当合并**：先定 A，然后一次性把
> 「读对 + 增量更新」做完。只做读对不做增量，二次项仍在。

---

## 四、另一类静默失败：栈二**不记录任何投递**

`MessageRouting.cs:85` 明写：

> 但同样**只在内存**：投递是过程不是事实，不进 append-only 世界史。

`_deliveredCopies`（`HashSet<ulong>`）只活在内存里，**没有任何
`MessageDeliveredFact`**。

**后果**：栈二的世界史能说"消息 M 在 tick 3 从 1 发给 2，约定 tick 9 到达"，
但**不能说它到没到**。而"至多一次投递"是本引擎的硬承诺
（硬约束 3 + `InFlightQueue.Pull` 的语义）。

**这与已知的 G1 / G2 / R-10 发现 2 属于同一类**：
事实计数在增长，但关键的那部分根本没被记下来，**看条数会以为一切正常**。

> G-1：目标解析失败仍记一条事实，计数正常但状态未变
> G-2：`ImpactPipeline.ResolveTarget` 只做 `int.TryParse`，非数字 id 静默丢弃
> **G-3（本条）**：投递完全不进世界史

登记为待决，不在本文提议修复——投递是否算"事实"涉及 ADR-0003 的边界。

---

## 五、提案（尚未实施）

按依赖顺序：

| 顺序 | 项 | 内容 | 前置 |
| --- | --- | --- | --- |
| 1 | **E3+causal** | 分档开关 + **cause 指针改写**。这是唯一让"不记"档能存在的东西 | — |
| 2 | **E1** | `SimWorld` 的抽干/落盘出口。**不要**用 `(List<WorldFact>)w.History` 强转 —— 那是调用方改引擎内部状态，违反接缝纪律 S-2，且不解决 E2 | E3 |
| 3 | **E2** | `_factIds` 改为**按 tick 窗口**回收，并明确定义跨 tick `Cause` 契约 | E1 |
| 4 | **E6** | `MessageIssuedFact` 增加不透明载荷槽。**调用方也可自行 `WorldFact` 子类化解决**（构造函数 `protected`，`NextFactId`/`Append` 均为 `public`）—— **零引擎改动** | — |
| 5 | **E4 / E5 / E8** | 纯性能。**E4 实测非热点，不必改**（是潜伏陷阱）。E5 优先做**调用方缓存**，引擎侧改缓存字段要定失效点。**E8 见上文"三重叠加"** —— 须同时解决"判别位恒定"与"桶永不裁剪"，**只做下界 seek 压不平 O(n²)** | — |
| 6 | **PERF-3** | `AgentRegistry.All()` 每次 `new List<int>(keys)` + `Sort()`，而 `RunRouting`/`RunPerception` 每 tick 各调一次 ⇒ **2 × O(N log N)/tick 分配+排序**。注册表装配后不可变，**排序本可一次缓存**。当前占比小，但**修完 BUG-1 后它会变成 routing 的主导项** | — |
| 7 | **PERF-4** | `RunPerception` 每主体每 tick 分配一个闭包 + delegate，外加每 tick 重建一个 `SortedDictionary` ⇒ 2 000 主体约 **4 000 次分配/tick** | — |
| 8 | **E7** | 改注释 | — |

### 关于 E4/E5 的一个额外理由

> ### ⚠ E4 的实测结论与我原先的判断相反（2026-09-30 R-4 修正）
>
> 我原以为 `FindFact` 的倒序扫描是 **O(动作数 × 累计条数)**。
> **实测阶段④ 的 1 000 tick 拟合是 `1.5414 + 0.000782·t` —— 斜率是平的。**
>
> 原因：事实在 `FindFact` **之前刚刚**被 `Append`，
> 所以它永远是 `_history[Count-1]`，倒序扫描第 1 次迭代就退出。
>
> **定性：潜伏的 O(history) 陷阱，不是当前热点。**
> 一旦有人在 `Append` 与 `FindFact` 之间插一条事实，它立刻爆炸。
> 但**不必现在改**——保持当前顺序即可，改它没有收益。

> ### ⚠ E5 的实测结论（同样与我的判断不同）
> `CausalChain` **不在**六阶段主循环里，所以它**没进** R-4 的 ms/tick。
> 实测**单次读取 205.5 ms**（4 000 000 条事实时）。
>
> **但它是一个调用方陷阱**：任何 UI / AI / 复盘代码若写成
> 「每主体每 tick 读一次」，在 2 000 主体上就是 **2 000 × 205 ms**。
> ⇒ **调用方必须缓存**。这条比"引擎侧改成缓存字段"更可执行——
> 引擎改缓存要定失效点（ADR-0012 D1「Decay 是唯一失效点」），
> 而调用方缓存是它自己的事。

`Derive` 每次调用都从 `_history[0]` 扫到当前 tick（遇 `f.At > at` 才 break）。
**它只读推导事实**，但仍然每 tick 扫一遍**全部**历史。

因此**抽干不只是内存需求，是 CPU 需求**：
不抽干时单局总比较次数随 tick 数**平方增长**。
游戏侧估算 5000 tick 约 1.4×10¹¹ 次比较，抽干后约 5.6×10⁷ 次。
> 该数字为**估算**，待原型 0 实测（R-4 的 tick 预算会顺带覆盖）。

---

## 六、后果

- **引擎必须为"记录档位"提供一等公民支持**，否则已定的三档设计不可实现。
- 硬约束 3「append-only」需要**一条例外**：抽干是**截断**，不是 `Update`/`Delete`。
  必须显式写进硬约束，且**只允许丢弃推导事实之外的审计事实**。
- 调用方会开始依赖 `SimWorld` 的 drain 契约 → 这是**新增 public API**，
  按 CLAUDE.md 清单需先过「换一个游戏还成立吗」这一问：
  抽干能力与游戏无关，成立。
- `MessageIssuedFact` 若加字段，是**引擎里出现"消息内容"这一概念**。
  按通用性纪律，必须是**不透明字符串 + `PayloadRef`**，不得出现任何游戏词汇。

## 七、未决

- 投递是否要进世界史（G-3）—— 待 ADR-0003 边界复核
- 跨 tick `Cause` 引用的最大回溯窗口
- 「不记」档是否仍然要求推导事实落盘（当前判断：是，否则 AI 失明）
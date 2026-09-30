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

## 二、事实分两类，只有一类可裁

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
| **E4** | `ImpactPipeline.FindFact` 在整个 `History` 上倒序线性扫描 | `Core/ImpactPipeline.cs:299-306` |
| **E5** | `CausalChain` 是**属性**，每次访问 `new CausalChain(_history)` —— 每次读都重建全量索引 | `World/SimWorld.cs:189` |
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
| 5 | **E4 / E5 / E8** | 纯性能。`CausalChain` 应为**缓存字段 + 显式失效**，与 ADR-0012 D1「Decay 是唯一失效点」对齐；**E8 见上文"三重叠加"** —— 须同时解决"判别位恒定"与"桶永不裁剪"，**只做下界 seek 压不平 O(n²)** | — |
| 6 | **E7** | 改注释 | — |

### 关于 E4/E5 的一个额外理由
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
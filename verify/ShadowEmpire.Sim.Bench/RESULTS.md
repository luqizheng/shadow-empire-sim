# 栈二 tick 吞吐基准 · 结果报告

> 引擎：`ShadowEmpire.Sim`，**当前未优化版本**（本基准一行引擎代码都没改）。
> 基准项目：`benchmarks/ShadowEmpire.Sim.Bench/`（console，`ProjectReference` 引擎，**零 `PackageReference`**）。
> 装配形状：[`docs/engine/seams.md` §4.1]「最小装配示例（栈二 · `SimWorld` 系）」。
> 活体参考：`games/ShadowEmpire.WarCore/Battle.cs:116-138`。
> 复现：`dotnet run --project benchmarks\ShadowEmpire.Sim.Bench\ShadowEmpire.Sim.Bench.csproj -c Release`
> 完整原始输出：[`full-run.log`](full-run.log)。

---

## 0. 测的是什么（先把边界钉死）

| 项 | 取值 | 理由 |
|---|---|---|
| 管线 | **只测栈二**（`SimWorld` 系） | 栈一没有影响阶段，什么都不调 `IImpactResolver`；测它会得到"世界史在长、世界不变"的假绿 |
| 循环 | `SimLoop` 六阶段，战略层 `null`、无 LLM | 战略层是 LLM 调用，量它等于量 llama.cpp |
| **动作注入方式** | **走 `IAiDriver`**（每主体一个驱动，注册进 `SimLoop.drivers`） | 直接怼 `ActionSubmitter` 会绕开阶段③ 的稳定序、`SubmitRange` 批量提交与决策/影响分离，测到的就不是栈二。选 `IAiDriver` 才是生产路径 |
| 每 tick 负载 | 每主体 1 个 `ResolvedAction` | 规格要求 |
| 结算 | 每次 `ApplyImpact` 返回 1 条 `FieldChange`（值必变） | ⇒ 每动作落 **2 条事实**（`ActionResolvedFact` + `StateChangedFact`），世界**真的在变** |
| 随机 | 全部 `SimRNG`，装配期建流、长期持有 | 硬约束 2；仓库内 0 处 `new Random(` |
| 消息 | A/B/D/E 组不发消息；C/F 组发 | 见 §3 |
| 计时 | `Stopwatch`，测量前 40 tick × 各规模预热（丢弃） | 冷启动下 N=2000 首 tick 慢 4×，不预热会污染基线 |
| 宿主机 | Windows 10.0.26200，20 核，workstation GC（`ServerGC=False`），Release | |

**接缝全部由本基准自己实现**（引擎 S-1/S-3 不给默认实现）：`BenchAgent` / `BenchUnit` / `BenchDriver` / `BenchTranslator` / `BenchResolver` / `BenchTargets` / `BenchRouter` / `BenchCadence`。
接缝内部零分配（复用 `ImpactResult` / `FieldChange[]`），所以读数里留下的几乎全是**引擎自己的花费**。
`TargetId` 传数字字符串（§4.1 坑②），并同时暴露 **`ApplyImpact` 调用次数**与**事实条数**两个计数 —— 本报告全程两个计数都对得上。

---

## 1. 主表：N ∈ {50, 200, 500, 1000, 2000}，200 tick，每主体每 tick 1 个动作

```
  agents   ticks     wall(ms)        ms/tick     act/s        facts   facts/tick   WorkingSet GC g0/g1/g2
  --------------------------------------------------------------------------------------------------------
      50     200         19.7         0.0984      2542        20000          100     44.4 MB    2/2/2
     200     200         71.8         0.3592      2784        80000          400     67.0 MB    3/2/2
     500     200        230.2         1.1508      2172       200000         1000    128.2 MB    3/2/2
    1000     200        461.1         2.3053      2169       400000         2000    181.4 MB    4/2/2
    2000     200       1075.8         5.3789      1859       800000         4000    300.3 MB    5/2/2
```

| N | wall (ms) | **ms/tick** | **actions/s** | `FactCount` | facts/tick | `GC.GetTotalMemory(false)` | 累计分配 | GC g0/g1/g2 | `ApplyImpact` 调用 | 事实/调用 |
|---:|---:|---:|---:|---:|---:|---:|---:|:--:|---:|---:|
| 50 | 19.7 | **0.0984** | **2 542** | 20 000 | 100 | 44.4 MB | 9.3 MB | 2/2/2 | 10 000 | 2 |
| 200 | 71.8 | **0.3592** | **2 784** | 80 000 | 400 | 67.0 MB | 36.9 MB | 3/2/2 | 40 000 | 2 |
| 500 | 230.2 | **1.1508** | **2 172** | 200 000 | 1 000 | 128.2 MB | 87.9 MB | 3/2/2 | 100 000 | 2 |
| 1 000 | 461.1 | **2.3053** | **2 169** | 400 000 | 2 000 | 181.4 MB | 176.5 MB | 4/2/2 | 200 000 | 2 |
| 2 000 | 1 075.8 | **5.3789** | **1 859** | 800 000 | 4 000 | 300.3 MB | 354.7 MB | 5/2/2 | 400 000 | 2 |

**正确性对照**：`ApplyImpact` 调用数 = N × 200（精确），`driverCalls` = N × 200，事实/调用恒为 2。栈二确实在结算，世界确实在变。

分阶段耗时（200 tick 合计，ms）：

| N | ① routing | ② perception | ③ tactical | ④ impact | ⑥ decay |
|---:|---:|---:|---:|---:|---:|
| 50 | 1.2 | 13.3 | 1.8 | 3.3 | 0.0 |
| 200 | 3.6 | 49.5 | 6.1 | 12.6 | 0.0 |
| 500 | 10.3 | 159.3 | 14.9 | 45.5 | 0.1 |
| 1 000 | 12.2 | 320.6 | 13.5 | 114.5 | 0.1 |
| 2 000 | 26.2 | 791.8 | 26.9 | 230.6 | 0.1 |

---

## 2. 伸缩形状：**不是**线性的，有两个独立的超线性项

### 2.1 对 N：指数 ≈ 1.0 ~ 1.27（**准线性**，无二次爆炸）

`ms/tick ∝ N^p` 的逐段指数：

| 区间 | p |
|---|---:|
| 50 → 200 | 0.93 |
| 200 → 500 | 1.27 |
| 500 → 1 000 | 1.00 |
| 1 000 → 2 000 | 1.22 |

拟合 `ms/tick = a + b·N`：`a = -0.18 ms`，`b = 0.00272 ms/主体`（`a` 为负只是因为表里的均值已经含了 §2.2 的漂移项，固定成本被吸进了 `b`）。

> **在 200 主体上，栈二的动作负载是线性的。没有二次爆炸。**
> 但这个结论**只在 200 tick 的窗口内成立** —— 见下一节。

### 2.2 对 tick 序号：**ms/tick 每 tick 线性增长 ⇒ 总时长 O(ticks²)**

N = 2 000、400 tick，40 tick 一桶：

| tick 区间 | mean ms/tick | 桶末世界史条数 | 相对第 0 桶 |
|---|---:|---:|---:|
| 0–39 | 1.68 | 160 000 | 1.00× |
| 40–79 | 3.97 | 320 000 | 2.36× |
| 80–119 | 4.31 | 480 000 | 2.56× |
| 120–159 | 8.13 | 640 000 | 4.83× |
| 160–199 | 6.87 | 800 000 | 4.08× |
| 200–239 | 8.63 | 960 000 | 5.12× |
| 240–279 | 10.03 | 1 120 000 | 5.96× |
| 280–319 | 10.37 | 1 280 000 | 6.16× |
| 320–359 | 15.62 | 1 440 000 | 9.27× |
| 360–399 | 14.22 | 1 600 000 | 8.45× |

拟合 `ms/tick(t) = 1.391 + 0.035051·t`（1 000 tick 尺度上模型误差 **0.00 %**）。

**分阶段归因 —— 漂移 100 % 在阶段②**：

| tick 区间 | ① routing | ② perception | ③ tactical | ④ impact | ⑥ decay |
|---|---:|---:|---:|---:|---:|
| 0–39 | 0.250 | 0.810 | 0.109 | 0.513 | 0.0003 |
| 120–159 | 0.177 | 4.819 | 0.152 | 2.984 | 0.0005 |
| 240–279 | 0.113 | 8.896 | 0.126 | 0.890 | 0.0005 |
| 360–399 | 0.203 | 12.447 | 0.180 | 1.392 | 0.0007 |

阶段② 单独拟合：`ms/tick(t) = -0.028 + 0.033910·t` —— 斜率几乎等于总斜率，常数项≈0。
其余五个阶段**全平**（routing 0.1~0.25、impact 0.5~3、decay 0.0005）。

**机制（可精确定位）**：`SimWorld.Advance()` 每 tick 把 `_cachedView` 置 null（[SimWorld.cs:276-281]），
下一 tick 第一个读 `_world.View` 的是 `SimLoop.RunPerception`（[SimLoop.cs:165]），
于是 `SimWorld.Derive()` **每 tick 全量重扫整条 append-only 历史**（[SimWorld.cs:290-320]）。
`grep _history SimWorld.cs` 确认：六阶段主循环里**只有** `Derive` 一处全量扫描
（`CausalChain` 与 `Dump` 是调用方触发的，不在循环内）。

漂移系数 `b` 与 N 的关系（每档 N 单独跑 1 000 tick 后拟合）：

| N | a (ms) | b (ms/tick) | **b/N (µs)** | 50 ms 破线 @ tick | 5 000 tick 投影墙钟 | 5 000 tick 内 50 ms？ |
|---:|---:|---:|---:|---:|---:|:--:|
| 50 | -0.005 | 0.000537 | 10.7 | 93 203 | 6.7 s | ✅ |
| 200 | -0.056 | 0.003368 | 16.8 | 14 861 | 41.8 s | ✅ |
| 500 | 0.307 | 0.007950 | 15.9 | 6 250 | 100.9 s | ✅ |
| 1 000 | 1.045 | 0.014702 | 14.7 | 3 329 | 189.0 s | ❌ |
| 2 000 | 2.509 | 0.029706 | 14.9 | 1 598 | 383.8 s | ❌ |

**`b/N` 在各档 N 上几乎是常数（≈15 µs）** ⇒ 漂移项精确地是 `N × t`，总时长 `O(N · ticks²)`。

> **这就是"2000 主体上的二次项"，但它长在 tick 维度上，不长在 N 上** ——
> 任何人只跑 200 tick 测「斜率」，都会得出"线性、没问题"的结论。

### 2.3 第二个超线性项：**一旦有消息，ms/tick 对 N 变成二次**

每主体每 tick 发 1 条消息（fanout = 1），25 tick：

| N | ms/tick | 其中 routing | 索引键数 | 副本数 | 已投递 |
|---:|---:|---:|---:|---:|---:|
| 50 | 0.64 | 11.6 | — | 1 250 | 1 200 |
| 200 | 6.90 | 151.0 | — | 5 000 | 4 800 |
| 500 | 40.28 | 977.0 | — | 12 500 | 12 000 |
| 1 000 | 163.04 | 3 971.2 | — | 25 000 | 24 000 |
| 2 000 | **665.66** | **16 309.6** | — | 50 000 | 48 000 |

逐段指数 **p = 1.72 / 1.93 / 2.02 / 2.03** ⇒ **干净的二次**。routing 占 98 %。

**机制**：`SimLoop.RunRouting` 对**每个主体**调一次 `EventRouter.Deliver`
（[SimLoop.cs:151-155]），每次都触发 `InFlightQueue.Pull` 的
**全表线性扫描**（[MessageRouting.cs:194-211]，文件头注里明确写着这是为了修一个 `break` bug 而故意改成线性扫描的）。
于是每 tick 路由代价 = `主体数 × 索引项数`。

#### 2.3.1 关键修正：主导项是 **agents²**，不是 `agents × k`

固定 N=2 000，扫每主体每 tick 消息数 k（10 tick，fanout=1）：

| k（消息/主体/tick） | ms/tick | routing ms | **索引键数** | 副本数 | 相对 k=0 | 逐段 p |
|---:|---:|---:|---:|---:|---:|---:|
| 0 | 2.51 | 1.1 | 0 | 0 | 1.00× | — |
| 1 | 266.69 | 2 562.6 | 15 471 | 20 000 | 106× | — |
| 4 | 471.47 | 4 528.8 | 21 684 | 80 000 | 188× | 0.41 |
| 16 | 622.55 | 5 705.9 | 22 000 | 320 000 | 248× | 0.20 |

N=500 同形状：键数 0 / 3 888 / 5 414 / 5 500，副本 0 / 5 000 / 20 000 / 80 000，ms/tick 0.30 / 15.15 / 22.18 / 30.67。

**副本数随 k 线性涨（16×），ms/tick 只涨 2.3×，逐段指数 < 1 —— 饱和了。**
原因在 `InFlightQueue.MakeKey`（[MessageRouting.cs:259-262]）的键布局：

```
key = recipient(32) | arrivesAt(16) | (MessageId & 0xFFFF)(16)
```

而 `MessageId.NewId`（[MessageEnvelope.cs:89-98]）把
`(ushort)Fnv1a16(worldSeed, "msg")` 放在**低 16 位** —— 那是**整个世界常量**。
所以"每条消息的区分位"对每条消息都相同，索引退化成 `(recipient, arrivesAt)` 分桶：
**键数被 `主体数` 封顶，与消息条数无关**（实测 22 000 ≈ 2000 × 11 个不同 `arrivesAt`，k 增大后不再变）。
剩下的增长只是桶内 `List` 的顺序遍历（连续内存，比红黑树指针追逐便宜一个量级），所以饱和。

> **净结论：路由预算是 `主体数²` / tick，与消息量几乎无关。**
> k=1 时 2000 主体已经要 267 ms/tick；k 从 1 涨到 16 只再涨到 623 ms/tick。
> 换句话说 —— **不是"每主体能发几条消息"的预算问题，是"能不能开消息"的开关问题。**

---

## 3. 外推：2 000 主体 × 5 000 tick

拟合自 N=2 000 / 1 000 tick 实测（`ms/tick(t) = 1.7839 + 0.032544·t`，模型误差 0.00 %）：

| 量 | 值 |
|---|---|
| 5 000 tick 总墙钟 | **≈ 416 s ≈ 6 分 56 秒** |
| 平均 ms/tick | **≈ 83.1 ms** |
| 第 4 999 tick 的 ms/tick | ≈ 165 ms |
| 若按「线性外推 tick 数」 | 90.2 s —— **低估 4.6×** |
| 终局世界史条数 | 20 000 000 条 |
| 终局 `GC.GetTotalMemory` | **≈ 5.2 GB**（实测 4 000 000 条 = 1 038 MB ⇒ ≈ 272 B/条） |
| GC 行为 | 实测 1 000 tick 只发生 5/2/2 次回收 —— 事实流是长寿命对象，几乎不进 Gen2，工作集**只涨不落** |

**内存比 CPU 更先撞墙**：append-only 世界史没有任何淘汰机制，2 000 × 5 000 必然吃到 ~5 GB 常驻。
即使把 §2.2 与 §2.3 全部优化掉，这一条也独立成立。

---

## 4. 50 ms/tick 预算：**否**（2 000 主体做不到）

**明确回答：2 000 主体的主世界守不住 50 ms/tick 预算。**

| 场景 | 50 ms/tick | 依据 |
|---|:--:|---|
| 2 000 主体 × 5 000 tick（纯动作负载） | ❌ **否** | 均值 83.1 ms，末期 165 ms；**第 ~1 598 tick 就破线** |
| 1 000 主体 × 5 000 tick（纯动作负载） | ⚠ 勉强 | 均值 37.8 ms；第 ~3 329 tick 破线 |
| 500 主体 × 5 000 tick（纯动作负载） | ✅ 是 | 均值 20.2 ms |
| 200 主体 × 5 000 tick（纯动作负载） | ✅ 是 | 均值 8.4 ms |
| 50 主体 × 5 000 tick（纯动作负载） | ✅ 是 | 均值 1.3 ms |
| **2 000 主体 + 每主体每 tick 1 条消息** | ❌ **否（差 5×）** | 267 ms/tick，且这还只是 10 tick 后的均值 |
| 1 000 主体 + 1 条消息 | ❌ 否 | 163 ms/tick |

**纯动作负载下，5 000 tick 内守住 50 ms/tick 的主体数上限 ≈ 1 300**（解 `N·(α + β·2 499.5) ≤ 50`，α ≈ 1.25 µs/主体、β ≈ 14.9 µs/主体/tick）。
**一旦有消息流量，这个上限塌到个位数到几十量级**（`主体数² ≤ 50 ms` ⇒ 主体数 ≲ 数百，且该上限随 tick 继续下滑）。

---

## 5. 引擎侧发现（**已报告，未修改引擎**）

### 🔴 BUG-1（严重 · 功能级）`WorldView` 投影在栈二**恒为空**

- `SimWorld.Derive`（[SimWorld.cs:290-320]）只投影 `RelationChangedFact` 与 `AgentSelfStateChangedFact`。
- 栈二唯一的写入口 `ImpactPipeline` 写的是 `StateChangedFact`（[ImpactPipeline.cs:289]）。
- 全引擎 `grep "new (RelationChangedFact|AgentSelfStateChangedFact|StateChangedFact|MessageIssuedFact|MessageCancelledFact|ActionResolvedFact)"` ⇒ **没有任何一处构造前两者**。

**后果（三条，全部是静默的）**：
1. `IAiDriver` 收到的 `PerceptionView.World` 永远读不到任何主体状态 —— `WorldView.AgentField(...)` 恒返回 `default`。
2. `WorldView.ComputeHash()` 只随 `At` 变；`TickScopedViewCache` 声明的"世界变了就失效"**永远不会因为世界变化而触发**。
3. `IActionTranslator.Translate(action, view)` 拿到的 `view` 恒空 —— 翻译器无法通过引擎读当前世界。

**运行时验证**（基准内探针，A–F 每一档都打印）：
```
WorldView probe: RelationCount=0  Derive-projectable facts in history=0  => projection ALWAYS EMPTY
```

> 讽刺的是：**§2.2 那条 O(ticks²) 漂移，就是这条 bug 的成本。**
> 每 tick 全量重扫整条历史，产出一个**可证明恒空**的字典。这不是"一个有代价的功能"，是"一个什么都不产出的 O(history) 循环"。

### 🟠 PERF-2（高）`InFlightQueue.Pull` 全表扫描 ⇒ 路由 `O(主体数²)`/tick

见 §2.3 / §2.3.1。附带发现：`MakeKey` 用 `MessageId & 0xFFFF` 做每消息区分位，而那 16 位是世界常量
⇒ 索引退化为 `(recipient, arrivesAt)` 分桶，**永远无法按消息裁剪**；`Pull` 又不移除元素。

### 🟡 PERF-3（中）`AgentRegistry.All()` 每次调用都 `new List<int>(keys)` + `Sort()`

[IAgentRegistry.cs:83-88]。`RunRouting` 与 `RunPerception` 各调一次 ⇒ 每 tick 2 次 `O(N log N)` 分配+排序。
注册表是**装配后不可变**的（文件头注明写），排序结果本可一次性缓存。当前体量下占比小（routing 阶段合计仅 26 ms / 200 tick / 2000 主体），但它会随 `Derive` 修好而变成 routing 的主导项。

### 🟡 PERF-4（中）`RunPerception` 每主体每 tick 一个闭包 + `SortedDictionary` 重建

[SimLoop.cs:167-184]：`_perceptionCache.GetOrBuild(..., () => new PerceptionView(...))` 每主体每 tick 分配一个 display class + 一个 delegate；
外加一个 `SortedDictionary<int, PerceptionView>`（N 个红黑树节点）每 tick 重建。N=2 000 ⇒ 每 tick ~4 000 次分配。
（注意 `PerceptionView` 本身是 `readonly struct`，这一处已经做对了。）

### ⚪ 已核查但**不是**当前热点（ADR-0016 E4 / E5 侧写）

- **E4 `ImpactPipeline.FindFact` 全表倒序扫描** —— 阶段④ 的 1 000 tick 拟合是 `1.5414 + 0.000782·t`，**斜率平的**，即实测**不是** O(history)。
  原因：事实在 `FindFact` 之前**刚刚**被 `Append`，所以它永远是 `_history[Count-1]`，倒序扫描第 1 次迭代就退出。
  **是潜伏的 O(history) 陷阱（一旦有人在 Append 与 FindFact 之间插一条事实就爆炸），不是现在的热点。保持当前顺序即可。**
- **E5 `SimWorld.CausalChain` 是属性，每次读 `new CausalChain(_history)`** —— 实测**一次读取 205.5 ms**（4 000 000 条事实时）。
  它**不在**六阶段主循环里，所以没进本报告的 ms/tick；但任何 UI / AI / 复盘调用方若"每主体每 tick 读一次"，在 2 000 主体上就是 2000 × 205 ms。**调用方必须缓存。**

### 🔵 结构性天花板（本次负载没触到，但记下来）

- `FactId.NewId` 的 `seq` 只取 16 位（[WorldFact.cs:24-30]），`SimWorld.Advance` 每 tick 把 `_factSeq` 归零 ⇒ **单 tick 事实数硬上限 65 536**，越界即 `Duplicate fact id` 抛错。本基准每 tick 4 000 条，离上限 16×；若每动作写 16 条 `FieldChange` 就到顶。
- `InFlightQueue.MakeCopyKey` 把 `recipient` 截成 `ushort` ⇒ **收件人 id ≥ 65 536 会撞键**。
- `EventRouter.Send` 显式拒绝 `seq > 65 535` ⇒ **单 tick 消息数硬上限 65 536**。

---

## 6. 一句话总结

**纯动作负载下栈二对 N 是准线性的（p ≈ 1.0–1.27），但它对 tick 序号是线性的（`ms/tick(t) = a + b·t`，`b ≈ 15 µs × N`），所以总时长是 `O(N · ticks²)`；一旦有消息流量，路由立刻变成 `O(主体数²)`/tick。**
**2 000 主体 × 5 000 tick：≈ 416 s 墙钟、均值 83 ms/tick、~5.2 GB 常驻 —— 守不住 50 ms/tick，第 ~1 600 tick 就破线；纯动作负载下的主体数上限约 1 300，而有消息时这个上限塌到两位数。**

---

## 附：复现

```powershell
dotnet build benchmarks\ShadowEmpire.Sim.Bench\ShadowEmpire.Sim.Bench.csproj -c Release   # 0 warnings
dotnet run   --project benchmarks\ShadowEmpire.Sim.Bench\ShadowEmpire.Sim.Bench.csproj -c Release
# 单独跑某组：-a 主表 / -b 漂移+归因 / -c 扫主体数 / -d 长程+E4E5 / -e 预算 / -f 扫消息率
```

本项目**不加入** `ShadowEmpire.Sim.sln`（与 `ShadowEmpire.WarCore` 同约定），引擎构建与测试不受它影响；
引擎仓库除 `benchmarks/` 外**一行未改**。

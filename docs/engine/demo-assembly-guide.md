# Demo 装配说明

> 本文说明 **demo 要做什么、怎么装、怎么验证**。
> demo 源码已落地（见 §8 跑法与 §9 落地偏差）；本文是它的**施工图**，
> 实现与本文冲突处**以实现为准**——差异逐条记在 §9。

---

## 1. Demo 的目的

引擎的 16 个文件是**契约**，不是**可运行程序**。Demo 的唯一职责是证明一件事：

> **这些接缝真的可以在不改动引擎一行代码的前提下，装出一个能跑的世界。**

具体回答四个问题：

| 问题 | 由哪个接缝回答 |
|---|---|
| 消息送给谁、什么时候到？ | `IRoutePlanner` |
| 动作成不成功、数值怎么变？ | `IImpactResolver` + `IActionTranslator` |
| 战略层多久跑一次、哪些主体值得跑？ | `IStrategicCadence` |
| LLM 怎么调、怎么防并发炸？ | `IStrategicScheduler` / `LlmDecisionDriverBase` |

---

## 2. 为什么 Demo 不进引擎

引擎的硬约束之一是**零游戏知识** —— 引擎不能出现"帝国""派系""鹰鸽倾向"这些词。

Demo 恰恰**充满了**游戏知识。如果把它放进引擎，就等于让引擎开始认识具体游戏；
不放进引擎，它就是一份**活的可执行文档**：读不懂契约时，去看 demo 怎么用。

Demo 工程 `demos/ShadowEmpire.Sim.Demos.csproj` 通过 `<Reference HintPath>` 直接引用
引擎 DLL，**不接入 `.sln`** —— 改引擎后无需先 build demos。

---

## 3. 装配清单：14 个接缝，demo 全部要提供

引擎**不提供任何默认实现**（README 硬约束 5）。以下每一项 demo 都必须显式给。

### 3.1 事件 / 消息系统

| 接缝 | Demo 实现 | 职责 |
|---|---|---|
| `IRoutePlanner` | `NearestNeighborPlanner` | 把消息投给"同区域内"的主体，`ArrivesAt = 当前 tick + 距离/速度` |
| `IActionTranslator` | `SchemaTranslator` | `"attack"` → `ImpactEvent{ Type=6, Intensity=距离衰减 }`；`"no_op"` → `null` |

**`IRoutePlanner` 演示的语义**：延迟投递。demo 会显式打印"第 0 tick 发出，第 3 tick 送达"，
证明 `Pull` 的 `ArrivesAt` 过滤真的生效（这正是实施中修掉的那个 `<<16` bug 的回归防线）。

### 3.2 决策系统

| 接缝 | Demo 实现 | 职责 |
|---|---|---|
| `IStrategicCadence` | `DemoCadence` | `StrategicIntervalTicks = 7`；`ShouldRunStrategic` = 战力 > 阈值 |
| `IStrategicScheduler` | `EchoStrategicScheduler`（无 LLM）| 返回固定动作，**不调任何模型** |
| `IAiDriver` | `BuiltinAiDriver` | 战术层：`RelationDrivenNode` + `IdleNode` |
| `ILlmCapableAgent` | Demo agent 实现它 | 标记哪些主体允许进战略层 |

**Demo 第一版不接 LLamaSharp**。理由：先证明接缝装得对，再引入 2GB 模型文件的依赖。
接 LLM 只是把 `EchoStrategicScheduler` 换成 `LlamaSharpDriver`（见 §6），其余不动。

### 3.3 世界状态与结算

| 接缝 | Demo 实现 | 职责 |
|---|---|---|
| `ITargetLookup` | `DemoTargets` | `int agentId → ITarget` |
| `IImpactResolver` | `LinearImpactResolver` | 按 `Intensity` 线性改 hawk/dove，**成功/失败由距离是否在射程内决定** |
| `ITargetProfileProvider` | `DemoProfileProvider` | 关系标签 + 最近互动 |
| `IDecisionCache` | `InMemoryDecisionCache` | 演示命中/未命中统计 |

### 3.4 基础设施

| 组件 | Demo 实现 |
|---|---|
| `SimWorld` | `new SimWorld(worldSeed)` |
| `EventRouter` + `InFlightQueue` | 引擎自带，直接用 |
| `AgentRegistry` | demo agent 集合 + `DefaultSimLoopConfig` |
| `ActionSubmitter` | 引擎自带 |
| `TickScopedViewCache` | 引擎自带 |
| `SimRngWarmer` | 预热全部主体（避免首 tick 的 RNG 冷启动尖峰） |
| `SimLoop` | 组装以上全部 |

**合计 14 个注入点**。少任何一个 → 编译错误或运行时报 `SimConfigurationException`。
这就是"不静默降级"的实际效果。

---

## 4. Demo 场景：一个可复现的小世界

### 4.1 初始状态

```
主体 1  玩家（暗潮）    首都 (0,0)   战力 100   关系: 对 2 = neutral
主体 2  AI（铁盟）      首都 (2,0)   战力 120   关系: 对 3 = hostile
主体 3  AI（碎星团）    首都 (0,3)   战力 80    关系: 对 2 = hostile
主体 4  AI（自由城）    首都 (5,5)   战力 60    关系: 全部 neutral
```

`LlmCapable`：`1=false`（玩家）、`2=true`、`3=true`、`4=false` → 满足 50 上限。

### 4.2 跑 7 个 tick，然后开一次朝会

| tick | 发生了什么 |
|---|---|
| 0 | 主体 1 发诏书，`IRoutePlanner` 判定 2/3/4 都在射程内 → **即时送达** |
| 0 | 主体 2 收到后 `RelationDrivenNode` 查 `(2,1)` = neutral → 不决策 → `IdleNode` → `no_op` |
| 1 | 主体 2 主动向 3 发最后通牒 → `ArrivesAt = 1 + ceil(3/2) = 3` → **延迟 2 tick** |
| 1,2 | 主体 3 **收不到**（还没到）—— 这条断言专门盯 `ArrivesAt` 过滤 |
| 3 | 主体 3 收到，`RelationDrivenNode` 查 `(3,2)` = hostile → `counter_attack` |
| 4-6 | 无事件（demo 的 `IRoutePlanner` 只投"有冲突关系"的主体） |
| 7 | **朝会**：`SimLoop.SuspendForCouncil()` |

### 4.3 朝会时序（Demo 要打印的关键证据）

```
[7] SuspendForCouncil()
     ├─ WorldView 冻结         → 打印 viewHash
     ├─ AI 战略同步启动        → 打印 "EchoStrategicScheduler 被调用，候选 = [2, 3]"
     └─ 玩家决策（demo 模拟：立即提交）
          ↓
    WaitForStrategicCompletionAsync()
          ↓
    RunImpact()                → 打印结算明细
          ↓
    EndCouncil() → RunDecay()  → tick = 8，viewHash 变化
```

**要验证的四条断言**：

1. 朝会期间 `tick` 不变（`7 → 7`）
2. AI 战略在玩家决策**之前**就已启动（打印顺序证明）
3. 玩家提交后 `viewHash` 仍与冻结时一致（AI 决策没污染玩家视图）
4. `RunImpact` 后 `viewHash` 才变

---

## 5. Demo 要打印什么

Demo 的价值全在**输出可读**。建议固定六段：

```
=== 1. 装配 ===
  SimWorld(seed=20260925)  CurrentTick=0
  AgentRegistry 4 主体，LlmCapable=2（2,3），≤ 上限 50 ✓
  SimRngWarmer 预热 4 主体 × 5 域 = 20 条流
  14 个接缝全部注入 ✓

=== 2. tick 0..6 战术层 ===
  [t1] 玩家发诏书 → 收件人 2,3,4  ArrivesAt=0（即时）
  [t1] 主体2 收到（from=1）关系(2,1)=neutral → 无动作
  [t2] 主体2 发通牒 → 收件人 3  ArrivesAt=3（延迟）
  [t3] 主体3 收到（from=2）关系(3,2)=hostile → counter_attack
  ...

=== 3. 延迟投递验证 ===
  主体3 在 tick 1,2 收到消息数 = 0     ← 盯 ArrivesAt 过滤
  主体3 在 tick 3      收到消息数 = 1

=== 4. 朝会 ===
  冻结 viewHash = 0x...
  SuspendForCouncil()  State: Running → Suspended
  战略调度已启动，候选 = [2, 3]        ← 同步，不等玩家
  玩家提交 2 个动作
  AI 返回 4 个动作 → 全部入同一队列
  WaitForStrategicCompletionAsync() → gotAi = true

=== 5. 结算 ===
  动作 6 条（玩家 2 + AI 4），稳定排序 (seq, agentId, schema)
  成功 5，失败 1（主体3 的通牒因 3 已在别处被攻击而失败）
  Impact 产生 StateChangedFact 5 条，因果全部指向 ActionResolvedFact

=== 6. 推进 ===
  EndCouncil() → RunDecay()  tick 7 → 8
  解冻后 viewHash = 0x...（与冻结值不同 ✓）
```

---

## 6. 之后接 LLamaSharp（demo v2）

只需替换**一个对象**，其余 13 个接缝与全部引擎代码不动：

```csharp
// v1：回声调度器
var scheduler = new EchoStrategicScheduler();

// v2：LLamaSharp（调用方层，引擎零感知）
var scheduler = new LlamaSharpDriver(modelPath, temperature: 0f, seed: worldSeed);
```

`LlamaSharpDriver` 继承引擎的 `LlmDecisionDriverBase`，只需实现 4 个方法：

| 方法 | 实现要点 |
|---|---|
| `CallLlmAsync` | 持 `SemaphoreSlim`（`LLamaContext` 非线程安全）；填 `InferenceParams` |
| `RenderSystemPrompt` | 主体身份 + 当前关系 + 战略目标 |
| `RenderUserPrompt` | 用 `ITargetProfileCache` 渲染目标画像 |
| `ParseActions` | JSON schema + 容错（解析失败抛 `LlmParseException`） |

**确定性保证**：`Temperature=0` + `Seed=worldSeed` 由引擎的 `LlmCallOptions` 固定，调用方不得覆盖。
接上 LLM 后 demo 应仍能复现同一条世界史（`FactId` 序列完全一致）。

---

## 7. Demo 的验收标准

| # | 标准 | 怎么验 |
|---|---|---|
| 1 | 不改引擎任何 `.cs` | `git diff ShadowEmpire.Sim/` 为空 |
| 2 | 只引用 DLL，不进 `.sln` | csproj 用 `<Reference HintPath>` |
| 3 | 14 个接缝全部显式注入 | 少一个就编译不过 |
| 4 | 同 seed 两次运行输出完全一致 | 跑两遍 diff |
| 5 | 延迟投递断言通过 | 主体3 在 tick 1,2 收到 0 条 |
| 6 | 朝会四条断言全过 | 见 §4.3 |
| 7 | demo 不泄漏进引擎 | `grep -r "暗潮\|铁盟" ShadowEmpire.Sim/` = 0 命中 |

---

## 8. 当前状态

| 项 | 状态 |
|---|---|
| `demos/ShadowEmpire.Sim.Demos.csproj` | ✅ 已存在（`<OutputType>Exe</OutputType>`，走 `<Reference HintPath>` 引用引擎 DLL） |
| demo 源码 | ✅ 已落地：`Program.cs` / `DemoRig.cs` / `DemoSeams.cs` / `DemoAgents.cs` / `DemoScenario.cs` |
| 引擎 | ✅ `dotnet build ShadowEmpire.Sim.sln` 0 警告 0 错误 |
| 引擎测试 | ✅ 110/110 通过 |
| demo 运行 | ✅ 15/15 断言通过，退出码 0，两次运行输出逐字节相同 |

### 跑法

```powershell
dotnet build ShadowEmpire.Sim.sln                    # 先建引擎（demo 引用 DLL，不建就没有产物）
dotnet build demos\ShadowEmpire.Sim.Demos.csproj
dotnet run   --project demos\ShadowEmpire.Sim.Demos.csproj
dotnet run   --project demos\ShadowEmpire.Sim.Demos.csproj -- --seed 777   # 换种子（剧本与断言不变）
```

**demo 不在 `.sln` 里**（本文 §2），所以 `dotnet build ShadowEmpire.Sim.sln` 不覆盖它——
这是刻意的：改引擎后无需先 build demos。

> 早期版本把 demos 加进过 `.sln`，导致 `dotnet build ShadowEmpire.Sim.sln` 报
> `CS5001: 程序不包含适合于入口点的静态 "Main" 方法`。该工程已移出 `.sln`，
> 此错误随之消失。

---

## 9. 落地时的偏差（实现与本文不符之处）

本文是**施工图**，demo 是**竣工图**。以下 6 处实现与本文不同，以实现为准：

| # | 本文写的 | 实际 | 原因 |
|---|---|---|---|
| 1 | §3「14 个接缝，demo 全部要提供」 | 实际装配 **20 个**注入点 | `BuiltinAiDriver` / `InMemoryDecisionCache` / `TickScopedViewCache` / `ActionSubmitter` 都是**引擎自带实现**（本文 §3.4 自己就把它们标为"引擎自带"）。引擎对 `IAiDriver` / `IDecisionCache` / `IPerceptionViewCache` / `IActionSubmitter` 提供了默认实现——**这与 README 硬约束 4/5「不提供默认实现」的表述互相矛盾**，值得单独立项澄清。真正一个都不能少的是 9 个硬接缝：`IRoutePlanner` / `IActionTranslator` / `ITargetLookup` / `IImpactResolver` / `IStrategicCadence` / `IStrategicScheduler` / `ILlmCapableAgent` / `ITargetProfileProvider` / `ISimLoopConfig` |
| 2 | §5「失败 1（主体3 的通牒因 3 已在别处被攻击而失败）」 | 失败的是**玩家**的 `levy.v1→#4`（暗潮(0,0)→自由城(5,5)，距离 5 > 射程 4） | §3.3 规定"成功/失败由距离是否在射程内决定"，§5 的理由与之矛盾。数字对齐（仍是 5 成功 / 1 失败 / 5 条 StateChangedFact） |
| 3 | （未提） | 失败由 resolver **抛异常**表达 | `ImpactResult` **没有"失败"态**，而 `ImpactPipeline.ResolveBatch` 把任何非 null 的 `ImpactResult` 计入成功。调用方抛错 → 引擎 catch → 落成 `ActionResolvedFact(succeeded:false, reason:"resolve: …")`，且**不中断整批** |
| 4 | （未提） | demo 自带 `DemoImpactContext` 在 translator / resolver 间传递发起者 | `ImpactEvent` **不携带发起者**（引擎刻意与渠道解耦），但射程判定必须知道"谁打到谁"。两个接缝都在调用方手里，这个传递是游戏层自己的事 |
| 5 | （未提） | demo 自带 `DemoDeliveryLedger` 做恰好一次投递 | `InFlightQueue.Pull` 是**投影**：所有 `ArrivesAt <= at` 的副本**每个 tick 都会重新捞出**（append-only 世界史的必然结果）。不去重的话主体3 在 tick 1/2/3 都会再收到 tick 0 的诏书，§4.2 的 `0/0/1` 断言就不可能成立。**`ArrivesAt` 过滤本身没有被绕过**——回归防线仍然是引擎那道过滤 |
| 6 | §4.3 断言 4「`RunImpact` 后 viewHash 才变」 | viewHash 在 **`EndCouncil()`** 时才变 | `WorldView.ComputeHash()` 只覆盖 `At` + 关系集 + 主体字段；`ImpactPipeline` 只写 `StateChangedFact`（`SimWorld.Derive` 不投影它），且 `SnapshotForCouncil()` 一直返回冻结快照。demo 因此由**调用方**追加 `RelationChangedFact`（§5「判定权在调用方」的最好演示），变化可见于解冻那一刻 |

另外两点本文未涵盖、但实现时踩到的引擎侧陷阱：

- **`IStrategicCadence.IsStrategicTick` 是默认接口方法，而工程锁在 `LangVersion=9`** ——
  实现该接口的类**不会继承**默认实现，必须像 `TestSimLoopCouncil.StubCadence` 那样**显式转发**，
  否则调用即 `MissingMethodException`。这是真实的调用方侧陷阱。
- **`PerceptionEvent.Message` 在 SimLoop 路径下恒为 null** —— 它的类型是 `MessageBus`
  路径的 `Message`，不是 `MessageEnvelope`。走 `SimLoop` 时只填 `Tick` + `Payload`。

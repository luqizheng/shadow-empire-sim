---
title: 第 9 课 · 接缝清单
---

# 第 9 课 · 接缝清单

## 三条接缝纪律

| # | 纪律 | 后果 |
| --- | --- | --- |
| **S-1** | 接缝**必须注入**，不注入 = **编译不过** | 而不是静默退化到引擎自带算法 |
| **S-2** | 引擎侧编排代码**不得 `new` 任何具体实现** | 可 grep 检查 |
| **S-3** | 引擎**不提供默认实现** | 换人 = 换注入对象，不改引擎代码 |

违反 S-1 的唯一合法理由：**这个信息引擎真的自己知道**（如 `WorldState`、`ResolvedTick`）。其余一律走接缝。

## 必须由你实现

### 核心四件

| 接口 | 成员 | 在 Demo 里 |
| --- | --- | --- |
| `WorldState`（抽象类） | `Seed` / `CurrentTick` / `GetEntity` | `CourtWorld` |
| `IAgent` | `Id` / `Catalog` / `RngStream` / `OnPerception` / `TickIntent` | `CourtAgent` |
| `IMessageRouting` | `DeliveryChannel? ChannelFor(OccurredEvent, string, ListenerTier)` | `CourtRouting` |
| `IImpactResolver` | `ImpactResult ApplyImpact(ITarget, ImpactEvent)` | Demo 不用（见下） |

### 走完整链路时还需要

| 接口 | 成员 | 说明 |
| --- | --- | --- |
| `IAiDriver` | `int OwningAgentId` / `Task<IReadOnlyList<ResolvedAction>> DecideAsync(PerceptionView, CancellationToken)` | 每主体的决策策略 |
| `IActionTranslator` | `ImpactEvent Translate(ResolvedAction, WorldView)` | 动作 → 冲击事件。**返回 `null` 表示不进入结算** |
| `ITargetLookup` | `ITarget Get(int agentId)` | `int` → `ITarget`。⚠ 与引擎另一个同名接口语义正正交 |
| `IStrategicCadence` | `StrategicIntervalTicks` / `IsPlayerSuspended` / `ShouldRunStrategic` | ⚠ `IsStrategicTick` 是 C# **默认接口方法** |
| `IStrategicScheduler` | `Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(IReadOnlyList<IAgent>, SimWorld, CancellationToken)` | **并发/锁由你负责**（`LLamaContext` 非线程安全） |
| `IGameDataPaths` | `string SeedPath` | 或用引擎自带的 `ExplicitGameDataPaths` |

### 可选

| 接口 | 成员 | 默认实现 |
| --- | --- | --- |
| `ITickAwareAgent` | `void OnTick(int tick)` | — |
| `ILlmCapableAgent` | `bool LlmCapable` / `bool IsPlayer` | — |
| `IBehaviorNode` | `Id` / `Priority` / `TryFire(...)` | 引擎有 4 个 |
| `ICondition` / `IConditionDetail` | 见 [第 7 课](/tutorial/07-conditions) | 引擎有组合器 + `PathCondition` |
| `IEntityRegistry` | `Contains` / `IsAlive` / `IsDissolved` / `MarkDead` / `MarkDissolved` | 引擎有 `EntityRegistry` |

## 引擎提供默认实现的例外

S-3 有几个刻意的例外，全都在**纯展示 / 纯派生**范畴：

| 类型 | 为什么可以是默认 |
| --- | --- |
| `DefaultEventFormatter` | 展示职责抽出的接缝，默认实现与旧实现字节级等价 |
| `DefaultEventClassifier` | 6 个语义 key → 落盘字符串，与游戏无关 |
| `DefaultInitiatorClassifier` | ⚠ **把 `"player"` 字面量烤进了引擎**（`IInitiatorClassifier.cs:67`），是通用性纪律的一处自述豁免 |
| `EntityRegistry` | 内存实现，你自己也可以写 |
| `TickScopedViewCache` | ⚠ 不适合 >1000 tick 的长局，届时应注入 LRU 实现 |
| `NullDecisionCache` | 永不命中的空实现 |
| `IdleNode` | `BuiltinAiDriver` 需要它才能不抛错 |
| `RelationDrivenNode` 等 | ⚠ 内置节点里有 `"hostile"` / `"declare_war"` / `"in_danger"` 等具体词汇 |

## 接一个 LLM 决策器

```csharp
public sealed class MyLlmDriver : LlmDecisionDriverBase
{
    public MyLlmDriver(int agentId) : base(agentId) { }

    protected override string RenderSystemPrompt() => "……";

    protected override string RenderUserPrompt(PerceptionView view) => "……";

    protected override async Task<LlmReply> CallLlmAsync(
        string systemPrompt, string userPrompt, LlmCallOptions opts, CancellationToken ct)
    {
        // ⚠ 必须自己填 Seed，引擎不填
        opts.Seed = unchecked((uint)_worldSeed);
        opts.Temperature = 0f;            // 回放要求严格 = 0

        var text = await _llama.InvokeAsync(systemPrompt, userPrompt, opts, ct);
        return new LlmReply { Text = text, Tokens = count };
    }

    protected override IReadOnlyList<ResolvedAction> ParseActions(LlmReply reply, PerceptionView view)
        => ActionParser.Parse(reply.Text, OwningAgentId);
}
```

四件事，按重要性排：

1. **`opts.Seed` 引擎不填**——必须自己从 `worldSeed` 派生。
2. **`opts.Temperature = 0f`**——回放要求严格为 0。
3. **不要在 `RunAsync` 里包 `Task.Run`**——会引入竞态。
4. **`LLamaContext` 非线程安全**——串行化策略是你自己的决定，不是引擎的。

## Demo 为什么没有 `IImpactResolver`

`Court.cs:10-12` 说得很清楚：

> 本 demo 用不到 `WorldTick` / `IImpactResolver`：那条链路结算的是「数值冲击」，而这里要演的是「消息怎么走、谁先知道、知道之后做什么」——三段事件管道（决议 → 计划态 → 已发生）+ 投递层就够用了。

它用 `OnEventOccurred += court.OnOccurred` 替代：查 `_stepByResolution` 拿 `Step` → `World.Apply(step.Effects)` → 判 `Terminal` → `Chronicle.RecordEvent`。

**这是合法用法**：`+=` 是追加观察，不改引擎判定。

## 朝会：调用方必须负责的四件事

`SimLoop` 给了你状态机，但**有四个缺口得你自己填**。完整宿主循环：

```csharp
while (running)
{
    var loop = new SimLoop(world, router, registry, submitter, cache, cadence, scheduler, drivers, impact);

    await loop.StepAsync(ct);                       // ①②③④⑥

    // ⑤ 战略层 —— SimLoop 自己从不调用这两个判定
    if (loop.State == SimLoopState.Running
        && cadence.IsStrategicTick(loop.CurrentTick))
    {
        loop.SuspendForCouncil(ct);                 // 冻结 view + 同步发起 AI
        ShowPlayerDialogue();                        // 玩家决策
        loop.PlayerSubmit(playerActions);            // 状态 → AwaitingAi
        await loop.WaitForStrategicCompletionAsync(ct);   // 等 AI（更慢的赢）
    }

    world.EndCouncil();                             // ★ SimLoop 从不调，你必须调
    loop.RunImpact();                               // 玩家 + AI 同批结算
    loop.RunDecay();                                // tick++
}
```

::: danger 四个缺口
1. **`SimLoop` 从不调用 `world.EndCouncil()`**。不调，view 永远冻结在朝会开始那一刻。
2. **`WaitForStrategicCompletionAsync` 不把状态复位为 `Running`**。一个 `SimLoop` 实例只能开一次会——所以上面的循环每次都 `new` 一个。
3. **`SimLoop` 从不调用 `IsPlayerSuspended` / `IsStrategicTick`**。何时开会必须宿主自己轮询。
4. **`SimLoopState.AwaitingAi` 没有出口**。当前状态机 `Running → Suspended → AwaitingAi` 是单向的，靠新建实例重置。
:::

## 什么该进引擎，什么不该

唯一的判据：**换一个政治模型完全不同的游戏接入，引擎应零改动。**

| 你的东西 | 放哪 | 理由 |
| --- | --- | --- |
| 「秩序」「民心」这两个字段 | 你的 `WorldState` 实体 | 游戏词汇 |
| 渠道延迟 3-7 天 | 你的 `DeliveryTable` | 数值调参 |
| 「绝密不出宫城」 | 你的 `IMessageRouting` | 游戏规则 |
| 「情报不足」判 `Unknown` | 你的 `ICondition` | 游戏语义 |
| 「同 tick 计划按三键排序」 | **引擎** | 机制 |
| 「在途是世界史的投影」 | **引擎** | 机制 |
| 「决议 → 计划态 → 已发生」 | **引擎** | 机制 |
| 「投递前先记账」 | **引擎** | 机制 |
| 「取消追加新事实」 | **引擎** | 机制 |

历史证据：119 字段的 `TuningParams`、`NationField` 势力字段名常量表、`ImpactResult` 的 14 个具名字段（`PrevHawk` / `NewDove` / `FengSheng` …）——**全部已迁出引擎**。删掉它们比留着更难，但留着会让下一个游戏没法用这个引擎。

## 装配自检

```powershell
$e = "ShadowEmpire.Sim"
function Ck($pattern, $path = $e) {
  @(rg -nH --no-heading $pattern $path | rg -v '^\S+:\d+:\s*(///|//|\*)')
}

Ck '^\s*using\s+[A-Za-z0-9_.]+\.' | rg -v 'using System'   # 外部命名空间  → 应 0
Ck 'new Random\('                                             # 唯一随机源   → 应 0
Ck 'DateTime\.(Now|UtcNow)|Environment\.TickCount'            # 真实时钟     → 应 0
Ck 'Update|Delete|Clear|Remove' "$e/WorldHistory.cs"           # append-only  → 应 0
Ck 'new ImpactResolver\(' "$e/Core/WorldTick.cs"                # 接缝不 new   → 应 0
```

::: warning 必须剔除注释行
本仓库大量注释在讨论规则本身，直接 `rg` 会误报：

| 模式 | 直接 rg | 剔除注释后 |
| --- | --- | --- |
| `new Random\(` | 1 处（`SimRNG.cs` 注释里写「禁止 `new Random(`」） | **0** |
| `Update\|Delete\|Clear\|Remove` in `WorldHistory.cs` | 2 处（都是「不得出现…」的注释） | **0** |
| `data/(seed\|tuning)` | 7 处 | **1**（`MessageDelivery.cs:227` 的异常文案，给运维看的，不读写文件） |
:::

## 你的项目接入检查清单

```text
□ WorldState 派生，数值字段暴露成 public double
□ IAgent 实现，RngStream 字段里长期持有
□ IMessageRouting 实现，null 语义明确（不可达）
□ DeliveryTable 登记了所有会用到的渠道（Telegraph 之类按需）
□ 所有 tick 时间字段都是 int，不用 DateTime
□ 每条随机都走 SimRNG，字段里持有
□ 跨主体遍历显式排序，不依赖 Dictionary 枚举序
□ 同 seed 跑两次输出逐字符相同
□ 关掉所有缓存后输出仍然相同
□ 进程重启后同 seed 输出仍然相同
```

## 本课小测

1. `ITargetLookup` 这个名字在引擎里出现了两次，语义一样吗？
2. 朝会结束后你什么都不做，会怎样？
3. 你的游戏有「补给线」概念，要让条件读它，该怎么做？

::: details 参考答案
1. 不一样。一个是「**对象怎么拿到**」（`int` → `ITarget` 解析，在 `ImpactPipeline.cs`），另一个是「**目标是否失效 / 要不要撤回**」（`TargetRetraction.cs`）。两者正交；重名曾导致干净 HEAD 上 `CS0101` 编译失败。
2. view 永远冻结（`SimLoop` 从不调 `EndCouncil()`），且 `SimLoop` 状态永久停在 `AwaitingAi`，后续 `StepAsync` / `SuspendForCouncil` 全部抛错。
3. 在你的 `WorldState` 实体上加 `public double SupplyLine { get; set; }`，然后写一条自己的 `ICondition`（或用 `PathCondition` + `entities.<id>.SupplyLine`）。**不要**给 `WorldContext` 加 `TryRead(string)`，也不要给 `ConditionOp` 加算子。
:::

---

上一课：[第 8 课 · 确定性](/tutorial/08-determinism) ｜ 下一课：[第 10 课 · 动手扩展](/tutorial/10-extend)

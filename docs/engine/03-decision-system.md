# 03 · 决策系统 (Decision System)

> 给定主体 + 世界视图 → 决定"做什么 / 不做什么" → 产出 `Action`。
> 决策可由 LLM 完成，也可由内置 AI（行为树/效用函数/规则）完成。

**ADR 编号**：ADR-0010（草案）

---

## 1. 目的与边界

决策系统的输入与输出边界**只有一条**：

```
INPUT : AgentId 主体 + PerceptionView 主体感知到的世界视图
OUTPUT: ResolvedAction[]   一个或多个动作；空 = "什么都不做"
```

它**不**持有世界状态，**不**直接发消息，**不**直接改状态，**不**消耗全局 PRNG（**消耗的是 `decision` 域 PRNG**）。

宿主可注入的决策实现：

| 实现类 | 适合 |
|---|---|
| `RuleBasedDriver` | 玩家阵营 / 卫兵 / 野兽 / 默认 NPC |
| `BehaviorTreeDriver` | 复杂 NPC 行为 |
| `UtilityAIDriver` | 玩家辅助推荐 |
| **`LlmDecisionDriver`** | 高级 NPC / 剧情角色 |
| `CachedDriver` | 回放 / 重放同一 tick 时复用上次结果 |

---

## 2. 接口契约

### 2.1 主体抽象 `IAgent`

引擎**不知道**什么是"主体"。它只持有一份"可问它问题"的接口：

```csharp
public interface IAgent
{
    AgentId        Id           { get; }
    string         DisplayName  { get; }      // 仅用于日志 / UI
    AgentArchetype Archetype    { get; }      // 玩家 / NPC / AI / Scripted —— 仅做粗分类

    /// 是否允许调 LLM。
    /// 真实场景: 2000 个主体中约 20 个勾选 true (主势力/关键 NPC);
    ///           其余 1980 个 false (走战术层 BuiltinAiDriver)。
    /// 引擎据此过滤 LLM 候选, 避免"小兵也跑 LLM"的灾难。
    bool           LlmCapable   { get; }
}
```

宿主层把"势力"、"派系"、"人物"、"单位"全部映射为 `IAgent`。**引擎不假设**主体有属性、HP、忠诚度 —— 这些是宿主数据。`LlmCapable` 字段决定**该主体是否能进入战略层 LLM 候选集**——这是个轻量 bool,引擎用它在每个战略 tick 做 O(1) 过滤。

#### 2.1.1 为什么这是引擎契约而非宿主配置

> **2000 个主体的世界里,LlmCapable = 20 个 —— 这是性能基线,不是策略选择。**

如果允许宿主层任意配置"哪些主体能进 LLM 候选",引擎每 tick 都要调一次 `IAgentRegistry.Filter(...)`,这是性能 + 复杂性的双重负担。把 `LlmCapable` 提进 `IAgent` 契约意味着:

| 收益 | 说明 |
|---|---|
| **静态可达性** | 引擎装配时一次遍历统计 LLM 候选数 |
| **零运行时过滤成本** | 战略阶段循环直接 `if (agent.LlmCapable && ShouldRunStrategic(...))` |
| **静态约束可见** | 测试可断言"`LlmCapable=true` 的主体数 ≤ 上限"`(如 50) |
| **回放安全性** | `LlmCapable` 是只读 bool,不参与 PRNG,改它不破坏确定性 |

**反例**（被否决）:

```csharp
// ❌ 引擎不暴露注册表 API 让宿主运行时改"哪些能跑 LLM"
// ❌ LLM 候选集合在 SimWorld 里维护 —— 错, 这是决策系统的事
// ❌ LlmCapable 由 ImpactResolver 派生 —— 错, 这是静态属性, 不参与影响求解
```

#### 2.1.2 `LlmCapable` 的契约边界

| 引擎保证 | 含义 |
|---|---|
| `LlmCapable = false` ⇒ **永不**进 `LlmDecisionDriverBase` 候选集 | 硬约束,违反抛 `SimConfigurationException` |
| `LlmCapable = true` ⇒ **可能**进候选集(还要看 `ShouldRunStrategic` / 缓存命中) | 软约束 |
| `LlmCapable` 改动 = 装配阶段,不在 tick 中修改 | 静态属性 |
| 主体死亡 / 移除 ⇒ `LlmCapable` 字段被 `EntityRegistry` 一起 GC | 生命周期一致 |
| **`LlmCapable=true` 主体数 ≤ `MaxLlmCapableAgents`(默认 50)** | **装配阶段硬上限,超过抛 `SimConfigurationException`** |

#### 2.1.3 性能护栏 —— `MaxLlmCapableAgents`

```csharp
public interface ISimLoopConfig
{
    /// LLM 候选主体硬上限。装配阶段静态校验:
    ///   if (agents.Count(a => a.LlmCapable) > MaxLlmCapableAgents)
    ///       throw new SimConfigurationException(
    ///           $"Too many LLM-capable agents: {n} > {MaxLlmCapableAgents}");
    int MaxLlmCapableAgents { get; }  // 默认 50
}
```

**为什么需要硬上限**:

- 引擎不替游戏制作者判断"多少 LLM 主体合理"
- 但必须有**默认护栏**,防止宿主误把 500 个主体标 `LlmCapable=true`,导致单 tick LLM 调用 = 1000+
- **暮城棋局场景**: 真实数据是 20 个;上限 50 是个工程信号 —— "30 个就该考虑分批了"

**`MaxLlmCapableAgents` 调高** = 你明确知道性能预算够(多进程并行 / 更强 GPU);
**保持 50** = 默认安全; **调低(如 20)** = 极端场景。

### 2.2 主体感知视图 `PerceptionView`

主体不可读 `SimWorld` 的全部 —— 它只能读**它应该读到的**。

```csharp
public sealed class PerceptionView
{
    public AgentId              Self        { get; init; }
    public Tick                 At          { get; init; }
    public IReadOnlyList<PerceivedEvent> Events { get; init; }  // IPerceptionInterpreter 过滤后
    public IPublicStateReader   PublicState { get; init; }      // 公共世界状态的视图
    public ISelfPrivateState    SelfState   { get; init; }      // 自己拥有的私有字段
}
```

**公理 2（再强调）**：决策不得读到未探知的信息。`IPerceptionInterpreter` 是唯一的过滤器，引擎测试时可用 `StubPerception` 直接喂固定视图。

### 2.3 决策驱动接口 `IDecisionDriver`

```csharp
public interface IDecisionDriver
{
    AgentId OwningAgent { get; }

    /// 同步决策 —— 上层会 await 整个批次
    Task<IReadOnlyList<ResolvedAction>> DecideAsync(
        PerceptionView view,
        DecisionContext ctx,
        CancellationToken ct);
}
```

**关键设计**

- 返回 `Task<>` —— LLM 调用天然异步；规则实现返回 `Task.FromResult(...)`
- 传入 `DecisionContext` 而不是 `SimWorld` —— 决策上下文只能拿到"自己能用"的工具
- `CancellationToken` —— 玩家在 UI 上取消时能立刻中止

### 2.4 决策上下文 `DecisionContext`

```csharp
public sealed class DecisionContext
{
    public SimRNG             Rng         { get; init; }  // 已租出 "decision" 域
    public IPublicStateReader PublicState { get; init; }
    public IActionSubmitter   Submitter   { get; init; }  // 见 §6
    public ILogger            Logger      { get; init; }
    public int                MaxActions   { get; init; }  // 上限保护
    public TimeSpan           Budget      { get; init; }  // 决策时间预算
}
```

**`MaxActions` + `Budget` 是双闸门** —— 防止 LLM 在关键 tick 返回无限动作导致卡死。

### 2.5 动作 `ResolvedAction`

```csharp
public abstract class ResolvedAction
{
    public ActionId     Id        { get; init; }   // 决议去重 / 因果链
    public AgentId      From      { get; init; }
    public CauseRef     Resume        { get; init; }   // 哪条事件 / 状态触发了这个动作
    public int          Seq       { get; init; }   // 同一 tick 内序号，由决策系统分配
    public string       Schema    { get; init; }   // "order.v1" / "move.v2" / "no_op"
}

public sealed class SendMessageAction : ResolvedAction
{
    public AgentId            To        { get; init; }
    public PayloadRef         Payload   { get; init; }
    public Trust              Trust     { get; init; }
}

public sealed class ApplyMutationAction : ResolvedAction
{
    public MutationRef        Mutation  { get; init; }
}

public sealed class NoOpAction : ResolvedAction { }
```

**`Schema` 字段**保证引擎不解析具体动作。`IImpactResolver` 才是真正"翻译"动作成影响的人。

---

## 3. LLM 集成 —— `LlmDecisionDriverBase`

> **⚠ 实施修正（重要）**：本节初版写的是「**引擎**绑 LLamaSharp」，与引擎硬约束 1
> （**零第三方 NuGet**）直接冲突。实施时确认无法共存，已修正为：
>
> - **宿主**（`Nirvana.Core` / `NeoHarbor.Game`）引用 `LLamaSharp` NuGet 包
> - **引擎**只提供 `IAiDriver` / `LlmDecisionDriverBase` 抽象基类，**零 LLamaSharp 类型出现在公开 API**
> - 宿主继承基类，覆写 `CallLlmAsync` 注入真实的 `LLamaContext` 调用
>
> 详见 [ADR-0010 D2](adr-0010-decision-system.md)。

### 3.1 设计目标

- **宿主绑 LLamaSharp** —— 宿主通过 `IGameDataPaths.LlamaModelPath` 提供 GGUF 模型，引擎零 NuGet、零 vendor SDK 类型
- **战略层专用** —— LLM **只**在战略层调用，战术层零 LLM（详见 §4 双时间尺度）
- **可降级** —— 模型加载失败 / 超时 → 切回内置 AI
- **可缓存** —— 同一 (view hash, agent id, tick) 命中即跳过
- **温度 0 + 种子注入** —— 引擎在 `LlmCallOptions` 中强制 `Temperature=0f` + `Seed=WorldSeed`，宿主不得覆盖，保证回放确定性

### 3.2 `LlmDecisionDriverBase` 抽象基类

```csharp
// 引擎侧（ShadowEmpire.Sim/IAiDriver.cs）—— 不含任何 LLamaSharp 类型
public abstract class LlmDecisionDriverBase : IAiDriver
{
    public int OwningAgentId { get; }

    /// 宿主覆写：真正调用 LLamaSharp / 任何 vendor SDK
    protected abstract Task<LlmReply> CallLlmAsync(
        string systemPrompt, string userPrompt,
        LlmCallOptions options, CancellationToken ct);

    /// 解析 PerceptionView → prompt 的策略
    protected abstract string RenderSystemPrompt(IAgent self);
    protected abstract string RenderUserPrompt(PerceptionView view, ITargetProfileCache profiles);

    /// 把 LLM 字符串回复解析为 ResolvedAction[]
    protected abstract IReadOnlyList<ResolvedAction> ParseActions(
        string llmReply, PerceptionView view, DecisionContext ctx);

    public async Task<IReadOnlyList<ResolvedAction>> DecideAsync(
        PerceptionView view, DecisionContext ctx, CancellationToken ct)
    {
        // 1) 取 target 画像（可丢弃缓存，见 §6）
        var profiles = ctx.TargetProfiles?.TargetProfileCache
                       ?? new NoOpTargetProfiles();

        // 2) prompt 渲染
        var sys = RenderSystemPrompt(view.Self);
        var usr = RenderUserPrompt(view, profiles);

        // 3) 调用 LLM（宿主注入实现，引擎零 vendor 类型）
        //    超时 / token 上限 / LLamaContext 锁 由宿主负责
        var reply = await CallLlmAsync(sys, usr, new LlmCallOptions {
            MaxTokens    = 1024,
            Temperature  = 0f,           // 严格回放
            Seed         = ctx.WorldSeed, // 与 worldSeed 派生
            Timeout      = ctx.Budget,
            StopSequences = new[] { "</actions>" }
        }, ct);

        // 4) 解析 → 校验 → 截断到 MaxActions
        var actions = ParseActions(reply, view, ctx);
        return Truncate(actions, ctx.MaxActions);
    }

    protected abstract Task<LlmReply> CallLlmAsync(
        string systemPrompt, string userPrompt,
        LlmCallOptions options, CancellationToken ct);

    public async Task<IReadOnlyList<ResolvedAction>> DecideAsync(
        PerceptionView view, DecisionContext ctx, CancellationToken ct)
    {
        // 1) 一次性目标画像缓存（§6）
        var profiles = new DisposableTargetProfileCache(view, ctx.Registry);

        // 2) 渲染 prompt
        var sys = RenderSystemPrompt(ctx.Self);
        var usr = RenderUserPrompt(view, profiles);

        // 3) 调用 LLM（宿主注入实现，引擎零 vendor 类型）
        var reply = await CallLlmAsync(sys, usr, new LlmCallOptions {
            MaxTokens     = 1024,
            Temperature   = 0f,            // 严格回放
            Seed          = ctx.WorldSeed, // 与 worldSeed 派生
            StopSequences = new[] { "</actions>" }
        }, ct);

        // 4) 解析 → 校验 → 截断到 MaxActions
        var actions = ParseActions(reply.Text, view, ctx);
        return Truncate(actions, ctx.MaxActions);
    }
}
```

**宿主侧实现示例**（在 `Nirvana.Core` 中，不在引擎里）：

```csharp
// Nirvana.Core/Strategic/LlamaSharpDriver.cs
public sealed class LlamaSharpDriver : LlmDecisionDriverBase
{
    private readonly LLamaContext _ctx;          // LLamaSharp 类型只出现在这里
    private readonly SemaphoreSll _gate = new(1, 1);   // 非线程安全 → 串行化

    protected override async Task<LlmReply> CallLlmAsync(
        string sys, string usr, LlmCallOptions opts, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var prompt = BuildChatml(sys, usr);
            return await Task.Run(() =>
            {
                var ex = new InstructExecutor(_ctx);
                var inf = ex.Infer(prompt, new InferenceParams {
                    MaxTokens   = opts.MaxTokens,
                    Temperature = opts.Temperature,
                    Seed        = opts.Seed,
                    AntiPrompts = opts.StopSequences
                });
                ct.ThrowIfCancellationRequested();
                return new LlmReply { Text = inf };
            }, ct);
        }
        finally { _gate.Release(); }
    }
    // ... RenderSystemPrompt / RenderUserPrompt / ParseActions
}
```

**关键不变量**

| 项 | 引擎约束 | 宿主负责 |
|---|---|---|
| SDK 绑定 | **零 vendor 类型**（接口即契约） | 引入 `LLamaSharp` NuGet |
| `Temperature` | 构造 `LlmCallOptions` 时固定 `0f` | 不得覆盖 |
| `Seed` | 固定为 `WorldSeed` | 不得覆盖 |
| 模板 | 抽象方法 | `ChatML` / `Llama-3-Instruct` / `Mistral-Instruct` |
| 并发 | 引擎不管 | 宿主持锁（`LLamaContext` 非线程安全）或每主体独立上下文并行 |

### 3.3 C# 内置 AI 系统 —— 内置 fallback 决策栈

**重点**：用户要求"引入 llm + C# 内置 AI 系统" —— 引擎内置一个**不依赖外部 LLM** 的 AI 决策栈，作为兜底或独立方案。

```csharp
public sealed class BuiltinAiDriver : IDecisionDriver
{
    private readonly List<IBehaviorNode> _tree;

    public BuiltinAiDriver(IEnumerable<IBehaviorNode> tree)
    {
        _tree = tree.ToList();
        if (_tree.Count == 0)
            throw new SimConfigurationException("BuiltinAiDriver requires at least one behavior node");
    }

    public Task<IReadOnlyList<ResolvedAction>> DecideAsync(
        PerceptionView view, DecisionContext ctx, CancellationToken ct)
    {
        foreach (var node in StableSortByPriority(_tree))
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<ResolvedAction>>(ct);
            if (node.TryFire(view, ctx, out var actions))
                return Task.FromResult(actions);
        }
        return Task.FromResult(new ResolvedAction[] { new NoOpAction { /*...*/ } });
    }
}

public interface IBehaviorNode
{
    string  Id        { get; }
    int     Priority  { get; }     // 同层排序键
    bool    TryFire(PerceptionView view, DecisionContext ctx, out IReadOnlyList<ResolvedAction> actions);
}
```

**C# 内置 AI 的现成能力**（引擎可选内置）：

| 节点 | 触发条件 | 输出 |
|---|---|---|
| `ReactiveDefendNode` | `SelfState.HP < 0.3 * MaxHP` | `ApplyMutationAction{revive, retreat}` |
| `ThreatResponseNode` | `Events.Any(e => e.Kind == "attack" && e.From == Self)` | `SendMessageAction{counter-attack}` |
| `OpportunityNode` | `PublicState.HasVulnerableNeighbor(self)` | `SendMessageAction{exploit}` |
| `DiplomacyNode` | `PublicState.Relation(self) == Friendly` | `SendMessageAction{alliance}` |
| `IdleWanderNode` | (fallback) | `NoOpAction` |
| **`RelationDrivenNode`** | `Events.Any(...)` 且能查到关系 | → 关系映射的动作（详见 §5） |

**`RelationDrivenNode` 是战术层的核心** —— LLM 战略层写关系，战术层读关系出动作。

宿主可以**直接 new 一棵树**，也可以**复用 LLM 决策做高层 + 内置 AI 做低层**：

```
LlmDecisionDriverBase (战略层) ─┐
                                     ├─→ CompositeAiDriver → merge → ResolvedAction[]
BuiltinAiDriver        (战术层) ─┘
```

`CompositeAiDriver` 内置：策略层产出动作优先，战术层只在策略层 `NoOpAction` 时补位。

### 3.4 LLM ↔ 内置 AI 的切换

```csharp
public sealed class FallbackAiDriver : IDecisionDriver
{
    private readonly LlmDecisionDriverBase _primary;
    private readonly IDecisionDriver           _fallback;
    private readonly TimeSpan                  _budget;

    public async Task<IReadOnlyList<ResolvedAction>> DecideAsync(
        PerceptionView view, DecisionContext ctx, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_budget);
        try
        {
            return await _primary.DecideAsync(view, ctx, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 主动超时 → 切 fallback（不视作错误）
            ctx.Logger.Info("LlamaSharp timeout, fallback to builtin");
            return await _fallback.DecideAsync(view, ctx, ct);
        }
        catch (LlmUnavailableException)
        {
            // 模型未加载 / 上下文耗尽 / OOM → 切 fallback
            return await _fallback.DecideAsync(view, ctx, ct);
        }
    }
}
```

### 3.5 `IGameDataPaths` 增字段

```csharp
public interface IGameDataPaths
{
    string SeedPath        { get; }
    string TuningPath      { get; }
    string LlamaModelPath  { get; }  // ← 新增：GGUF 文件绝对路径
}
```

---

## 4. 决策缓存 `IDecisionCache`

```csharp
public interface IDecisionCache
{
    bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions);
    void   Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions);
}

public readonly struct DecisionCacheKey
{
    public AgentId Agent  { get; init; }
    public Tick    Tick   { get; init; }
    public ulong   ViewHash { get; init; }   // SHA-256(PerceptionView) 截前 8 字节
}
```

**用途**：
1. **回放** —— 同一 tick 重跑时命中
2. **多视角观察** —— 旁观者模式（不消耗 LLM 配额）
3. **调试** —— UI 可以"复看"某次决策的 LLM 输入

---

## 4. 双时间尺度 —— 战术层与战略层

> **核心结论**：target 记忆 / 关系画像 = 战略层 LLM 负责；战术层只看快照，不调 LLM。整局 LLM 调用从 ~15,500 降到 ~30-100。

### 4.1 量化动机

| 方案 | 每 tick LLM 调用 | 整局（500 tick, 31 主体） |
|---|---|---|
| 朴素全 LLM | 31 | **15,500 次** ≈ 8.6 小时 |
| 全 LLM + 决策缓存 | 0-31 | ~500 次 |
| **战略/战术分层** | 0-3 | **~100 次** |
| **战略/战术 + 严格触发** | 0-1 | **~30 次** |

LLM 7B Q4 在 RTX 3060 上单次 ~2s；31×2s=62s/tick 完全无法玩。**分层是必要的，不是可选优化。**

### 4.2 节奏由游戏制作者注入

引擎**不写死**战略层节奏。宿主实现：

```csharp
public interface IStrategicCadence
{
    /// 战略层触发的 tick 间隔
    /// 例: 暮城棋局 = ticksPerDay * 7 (朝会每 7 天)
    /// 例: 实时策略 = 30 tick (= 30 秒)
    /// 例: 回合制 = 1 tick
    int StrategicIntervalTicks { get; }

    /// 玩家挂起 = true 时, 战略阶段不自动跑, 等玩家手动开朝会
    /// (暮城棋局专用 —— 玩家开始朝会时才推进)
    bool IsPlayerSuspended(Tick tick);

    /// 触发条件 —— "这次 world 是否值得跑 LLM"
    /// 由游戏制作者决定: "新事件 ≥ 3" / "关系改变 ≥ 1" / ...
    bool ShouldRunStrategic(AgentId agent, WorldView view);
}
```

**引擎不替游戏制作者判断"什么时候值得"。**

### 4.3 战略层的并行约定

LLM 调用 IO 慢，但 LLM 决策之间**互不依赖**（同一 tick 各主体决策不依赖彼此的输出）：

```csharp
// 引擎内的并行调度约定:
RunStrategicPhase(tick):
   // 1) 收集本 tick 需要跑 LLM 的主体
   //    关键: 必须先按 LlmCapable 过滤 —— 2000 个主体中仅 ~20 个能跑 LLM
   candidates = AllAgents.Where(a =>
                a.LlmCapable &&                       // ← 引擎硬过滤 (2000→~20)
                cadence.ShouldRunStrategic(a, view) && // 触发条件 (游戏制作者)
                !a.IsPlayer);                          // 玩家走另一路径
   // 2) 并行调 LLM (LLamaContext 锁串行化调用, 但 IO 调度可重叠)
   // 3) 等所有完成 → 进 Impact 阶段
   await Parallel.ForEachAsync(candidates, parallelOpts, async (agent, ct) => {
       var driver = registry.Resolve(agent);
       var actions = await driver.DecideAsync(view, ctx, ct);
       submitter.Submit(actions);
   });
```

> **单进程内 LLM 调用串行化**（`LLamaContextLock`）—— LLamaSharp 上下文非线程安全。
> 多进程并行由宿主实现（多 LLamaContext）。

#### 4.3.1 性能基线：2000 主体 / 20 LLM

> **场景**：每局 ~2000 个主体 (派系 / 势力 / 关键 NPC),其中仅 ~20 个 `LlmCapable = true`。

| 层 | 候选数 | 每 tick 调用次数 | 备注 |
|---|---|---|---|
| **战术层** | 全部 2000 | **0** LLM | 纯规则, 每个主体几十微秒 |
| **战略层 - 装配时** | 20 | - | `LlmCapable=true` 的子集, 静态统计 |
| **战略层 - 平时** | 20 | **0** | `ShouldRunStrategic = false`(无重大变化) |
| **战略层 - 触发时** | 20 | **0-20** | 受 `MajorChangeTrigger` 控制 |

**单 tick 最坏情况**：20 次 LLM × ~2s = 40s 单进程串行。 多进程可线性加速。

**全 LLM(反例)**：2000 × 2s = 4000s/tick —— 完全不可玩。

**结论**：**`LlmCapable` 过滤是性能硬指标**,不是优化项。

### 4.4 战略层产出：只写关系 / 角色 / 战略动作

LLM 战略层的**典型产出**（不是细节动作）：

| 动作类型 | 落地形式 | 例子 |
|---|---|---|
| `RelationChangedAction` | `RelationChangedFact` 写入世界史 | "宣战"、"结盟" |
| `PostureAction` | 主体 `Posture` 字段变更 | "积极防御"、"战略进攻" |
| `StrategicPlanAction` | 主体私有 `SelfState.StrategicPlan` | "三年内统一北方" |

**绝不**产出"追击"、"扎营"、"派一队斥候"这类战术细节 —— 那是战术层的事。

### 4.5 `LlmStrategicTrigger` —— 触发条件

```csharp
public interface ILlmStrategicTrigger
{
    /// 给定主体 + 当前 view + 上次战略 tick, 返回是否值得跑 LLM
    bool ShouldTrigger(AgentId agent, WorldView view, Tick lastStrategicTick);
}

/// 引擎内置默认实现:
public sealed class AlwaysTrigger : ILlmStrategicTrigger
{
    public bool ShouldTrigger(...) => true;   // 冷却到就跑
}

public sealed class MajorChangeTrigger : ILlmStrategicTrigger
{
    /// 例: 新事件 ≥ 3 或 关系变更 ≥ 1 才跑
    public bool ShouldTrigger(AgentId agent, WorldView view, Tick last) {
        return view.CountNewActionsSince(last, agent) >= 3;
    }
}
```

**游戏制作者选哪个注入，就用哪个**。引擎不替游戏选。

---

## 5. `RelationDrivenNode` —— 战术层的核心节点

> **关系 = 战略层 LLM 写，战术层节点读、出动作。零 LLM。**

### 5.1 是什么

`RelationDrivenNode` 是一个内置 AI 行为树节点，**不调 LLM**，依据"我对眼前这个人/势力的关系"直接产出动作。

```
眼前的事: A 看见 B 攻击了 A 的盟友
   ↓
A 心里查 (A, B) 关系 = 敌对
   ↓
RelationDrivenNode 命中 → 输出 "SendMessageAction{攻击 B}"
```

### 5.2 具体场景

场景：暮城棋局，玩家开了 7 天朝会，决定：
- 把 `帝国(玩家) ↔ 叛军(AI)`关系改成 `敌对`
- 把 `帝国(玩家) ↔ 商会(AI)`关系改成 `同盟`

战略层 LLM 写两条世界史事实：
```
Fact#42  RelationChanged (帝国, 叛军): 中立 → 敌对
Fact#43  RelationChanged (帝国, 商会): 友好 → 同盟
```

之后 7 天内，战术层每个 tick 不需要 LLM，**RelationDrivenNode** 就能让帝国军队做出所有合理战术决策 ——

- 叛军进入视野 → 攻击
- 商会求援 → 出兵
- 商会提议结盟 → 接受
- 叛军使者来谈和 → 拒绝

**因为"关系 = 敌对"已经写在世界史上，战术层只看这个关系就能决策。**

### 5.3 代码长什么样

```csharp
// 引擎内置（无需宿主写代码）
public sealed class RelationDrivenNode : IBehaviorNode
{
    public string Id => "relation_driven";
    public int    Priority => 100;  // 较高 — 关系驱动的反应先于其他节点

    public bool TryFire(PerceptionView view, DecisionContext ctx,
                        out IReadOnlyList<ResolvedAction> actions)
    {
        actions = null;
        var self = view.Self;

        // 1) 取最近一条"主体收到"的事件（攻击 / 求援 / 提议 / ...）
        var lastEvent = view.Events.LastOrDefault();
        if (lastEvent == null) return false;

        // 2) 查 self 对 lastEvent.From 的关系
        var relation = view.PublicState.Relation(self, lastEvent.From);
        if (relation == null) return false;

        // 3) 关系 → 动作的映射表（每条映射是引擎内置）
        actions = relation.Kind switch
        {
            RelationKind.Hostile => new[] { Attack(lastEvent.From) },
            RelationKind.Allied  => new[] { Aid(lastEvent.From) },
            RelationKind.Trade   => new[] { Trade(lastEvent.From) },
            RelationKind.Neutral => null,        // 中立 → 让其他节点处理
            _ => null
        };
        return actions != null;
    }
}
```

**它完全跑在战术层，每 tick 调用，零 LLM。**

### 5.4 关系从哪里来？

| 来源 | 谁写 | 何时写 |
|---|---|---|
| **LLM 战略层** | `LlmStrategicDriver` | 每 7 tick 会议（玩家朝会） |
| **ImpactResolver** | `IImpactResolver`（宿主注入） | 事件落地自动衍生（被攻击 → 敌对+1） |

**前者 = 玩家定性**；**后者 = 世界自演化**。两者都写到 `RelationChangedFact`，进世界史。战术层只管查。

### 5.5 和其他内置节点的对比

| 节点 | 触发条件 | 输出 | 例子 |
|---|---|---|---|
| `ReactiveDefendNode` | 自身 HP < 30% | 撤退 / 求援 | "我快死了 → 跑" |
| `ThreatResponseNode` | 收到攻击事件 | 反击 | "我被打 → 还手" |
| **`RelationDrivenNode`** | **收到任何事件 + 有关系** | **关系映射的动作** | **"关系 = 敌对 → 攻击"** |
| `IdleWanderNode` | fallback | NoOp | "没事做 → 休息" |

**`RelationDrivenNode` 是战术层最核心的节点** —— 它把"AI 是否聪明"和"AI 是否调用 LLM"完全解耦。

---

## 6. Target 画像缓存 —— `ITargetProfileCache`

> **结论：采用"可丢弃缓存"，不写世界史。** 这是因为：target 画像能从世界史派生，缓存只是性能优化；缓存丢了重算，结果必须一致。

### 6.1 是什么

LLM 战略层决策时，prompt 里通常需要"我对 target 的整体评估"。这个评估 = 一段文本（"X 强大但傲慢，可短期结盟"），由 LLM 自己产出，**下一次 prompt 又要拿出来当上下文**。

直接每次重算 → 浪费 LLM 调用。缓存它 → 减少调用。**但缓存可丢失 —— 重算结果与缓存一致。**

### 6.2 接口

```csharp
public interface ITargetProfileCache
{
    /// 取 (agent, target) 的画像 —— 命中则返，未命中则用 LLM 摘要一次
    TargetProfile GetOrCompute(AgentId agent, AgentId target,
                               WorldView view, DecisionContext ctx);

    /// 当 viewHash 变化时, 旧缓存自动失效
    void InvalidateIfStale(ulong viewHash);
}

public sealed class TargetProfile
{
    public AgentId Self      { get; init; }
    public AgentId Target    { get; init; }
    public string  Summary   { get; init; }   // LLM 生成的摘要 (e.g. "强大但傲慢, 倾向短期结盟")
    public ulong   ViewHash  { get; init; }   // 派生此画像时的 view 哈希
    public Tick    ComputedAt { get; init; }
}

/// 引擎默认实现 —— 永不命中, 每次重算 (适合测试)
public sealed class NoOpTargetProfiles : ITargetProfileCache { /* ... */ }

/// 引擎默认实现 —— LRU + viewHash 失效
public sealed class LruTargetProfiles : ITargetProfileCache { /* ... */ }
```

### 6.3 与决策系统的衔接

```
LlmDecisionDriverBase.DecideAsync(view, ctx):
   1. 取 target list = view.Events.Select(e => e.From).Distinct()
   2. foreach target:
        profile = ctx.TargetProfiles.GetOrCompute(self, target, view, ctx)
        //   └─ 命中 → 直接用
        //   └─ 未命中 → 调一次小 LLM 摘要 "Self 对 Target 评估" → 写缓存
   3. prompt = RenderUserPrompt(view, profiles)
   4. call LLamaSharp → actions
```

**关键**：画像仅在**战略层**使用。战术层不读画像（RelationDrivenNode 只读 `PublicState.Relation` 快照）。

### 6.4 回放安全性

- 缓存是**纯函数缓存**：`f(viewHash) → profile`
- viewHash 一致 → profile 一致 → LLM prompt 一致 → LLM 输出一致
- 回放时缓存为空 → 重算 → 得到原 profile → LLM 调用相同 → 输出相同
- **结论**：缓存丢失不影响回放正确性 ✅

---

## 7. 决策缓存 `IDecisionCache`

```csharp
public interface IDecisionCache
{
    bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions);
    void   Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions);
}

public readonly struct DecisionCacheKey
{
    public AgentId Agent  { get; init; }
    public Tick    Tick   { get; init; }
    public ulong   ViewHash { get; init; }   // SHA-256(PerceptionView) 截前 8 字节
}
```

**用途**：
1. **回放** —— 同一 tick 重跑时命中
2. **多视角观察** —— 旁观者模式（不消耗 LLM 配额）
3. **调试** —— UI 可以"复看"某次决策的 LLM 输入

---

## 8. 战术层 2000 主体性能预算

> **场景**:每局 ~2000 个主体 (其中 20 个 `LlmCapable=true`),战术层每 tick 跑 2000 次 `BuiltinAiDriver`。这一节给战术层设**性能护栏**,避免被遗忘的 2000 主体成为瓶颈。

### 8.1 战术层单 tick 成本构成

| 操作 | 单位耗时 | 2000 主体/tick | 单 tick 总耗时 |
|---|---|---|---|
| `BuiltinAiDriver.DecideAsync` 调用 | ~10 μs | 2000 | 20 ms |
| 行为树节点遍历（平均 5 节点/主体） | ~5 μs | 10,000 | 50 ms |
| `RelationDrivenNode` 查 `PublicState.Relation` | ~3 μs | 2000 | 6 ms |
| `ResolvedAction` 入队 | ~2 μs | 2000×N 动作 | 4 ms + N×2ms |
| `IActionSubmitter.Submit` 锁争用 | ~1 μs | 2000 | 2 ms |
| PRNG 租出 / 冷启动 | ~5 μs | 2000 | 10 ms (装配后预热 → 0) |
| **战术层总开销** | | | **~92 ms** |

**最坏情况**（每主体平均产 2 动作,触发 5 节点,预热完成）:

```
~92 ms + 4000 × 2 ms = ~100 ms / tick
```

### 8.2 性能对比表

| 主体数 | 战术层单 tick | 60 tick | 一局 (500 tick) |
|---|---|---|---|
| 200 | 9 ms | 540 ms | 4.5 s |
| 500 | 23 ms | 1.4 s | 11.5 s |
| **2000** | **~100 ms** | **6 s** | **50 s** |
| 5000 | ~230 ms | 13.8 s | 115 s |

> **结论**:战术层 2000 主体单 tick ~100 ms **可接受**（远低于战略 LLM 的 40 s）。但有 5 个"看不见的陷阱"必须预先设计。

### 8.3 五个陷阱与对策

#### 陷阱 #1 ⚠️ `PerceptionView` 每次重建（暴涨 7 倍）

如果战术层每个 tick 都为 2000 主体**重新构建** `PerceptionView`:

| 操作 | 单位耗时 | 2000× | 总计 |
|---|---|---|---|
| `IPerceptionInterpreter.Interpret` | ~200 μs | 2000 | 400 ms |
| `SelfState` 拷贝 | ~50 μs | 2000 | 100 ms |
| `Events` 列表 filtering | ~30 μs | 2000 | 60 ms |
| **总开销** | | | **~560 ms** ← 7 倍 |

**对策**——`IPerceptionViewCache`:

```csharp
public interface IPerceptionViewCache
{
    /// 给定 (agent, tick) → 返回缓存的 PerceptionView; 未命中则调 interp.Interpret
    PerceptionView GetOrBuild(AgentId agent, Tick tick,
                              IPerceptionInterpreter interp, SimWorld ctx);

    /// tick 推进时调用 —— 清空缓存
    void InvalidateTick(Tick tick);
}
```

**缓存键**:`(agent, tick, viewHash)` —— viewHash 变了才失效。

#### 陷阱 #2 ⚠️ `PublicState.Relation` 查询

2000 主体互相查询关系,关系表 4,000,000 单元:
```
6000 queries / tick (每个主体平均被查询 3 次) × 5 μs = 30 ms / tick
```

**对策**——`RelationKey` 强类型 `ulong`(声明见 [`04-truth-world-state-system.md` §3](./04-truth-world-state-system.md)):

```csharp
// (声明在 04 §3, 这里只引用)
public readonly struct RelationKey : IEquatable<RelationKey>
{
    public readonly ulong Value;   // 由 (agentA, agentB) id 经 HashHelpers.Combine 派生
    // ...
}
```

**禁止** `Tuple<AgentId, AgentId>` 作 key —— hash 慢且装箱。

#### 陷阱 #3 ⚠️ `WorldView` 缓存失效过频

如果 Impact 阶段每次 `Append` 都让 `WorldView` 缓存失效:

```
4000 mutations / tick × cache invalidation = 4000 × 50 μs = 200 ms / tick ← 灾难
```

**对策**(已隐含在 `04 §6.2`):
- `WorldView` 缓存**只在** `SimWorld.Advance()` 时清
- `Append` 只写世界史, **不** 触发 view 重算

#### 陷阱 #4 ⚠️ `ActionQueue` 排序

4000 元素排序:`O(n log n)` ≈ 24 ms / tick —— **可接受**。但 `seq` 不能用 `Dictionary` 派。

**对策**——`seq` 是单调递增 `int`(每 tick 重置为 0)。

#### 陷阱 #5 ⚠️ PRNG 冷启动 spike

首次访问每个主体的 `decision-tactical` PRNG 流会触发 lazy init + FNV 派生 + sfc32 splitmix,冷启动可能 50 ms spike。

**对策**——`SimLoop.PrimeAgents(registry)`:

```csharp
public interface ISimLoop
{
    /// 装配阶段调用 —— 预热所有主体的 PRNG 流,避免 tick 冷启动
    void PrimeAgents(IAgentRegistry registry);
}
```

**PrimeAgents 做的事**:
```
foreach agent in registry.All():
    SimRNG.WarmUp("decision-tactical", agent.Id)  // 预派生状态, 不消耗 entropy
```

### 8.4 性能护栏清单（引擎必须满足）

| # | 护栏 | 引擎责任 |
|---|---|---|
| 1 | `IPerceptionViewCache` 默认实现 | 必须 |
| 2 | `RelationKey` 是 `ulong` 强类型 | 必须 |
| 3 | `WorldView` 缓存只在 `Advance` 清 | 已隐含 |
| 4 | `IActionSubmitter.SubmitRange(IEnumerable)` 批量 API | 必须 |
| 5 | `SimLoop.PrimeAgents(registry)` PRNG 预热 | 必须 |

### 8.5 数字汇总 —— 2000 主体单 tick 时间预算

```
总 tick 时间预算: ~545 ms
├─ 战术层 BuiltinAiDriver:    92 ms   (17%)  ← 主要
├─ PerceptionView (缓存命中):  5 ms   (1%)   ← 缓存是关键
├─ WorldView 派生 (Advance): 200 ms  (37%)  ← 一次性成本
├─ ActionQueue 排序:         24 ms   (4%)
├─ Impact 阶段 (4000 决议): 150 ms  (28%)  ← resolver 主导
└─ Routing / Decay:           29 ms   (5%)  ← 可忽略

vs 战略 LLM: 40,000 ms (占 99%) ← 真正瓶颈
```

> **结论**:即使最坏情况,战术层 ~100 ms / tick **可接受**。**战略 LLM 才是性能瓶颈**,战术层的优化优先级低。但 5 个陷阱必须**预先防**。

---

## 8. PRNG 与决策系统

- `SimRNG(streamName: "decision")` —— 每个主体独立流，**主体级租出**
- 决策**不得**读全局 RNG
- `LlmDecisionDriverBase` 自身**不消耗** RNG；只有在解析 LLM 回复里"选哪个动作"的歧义时才消耗
- **C# 内置 AI** 在 `UtilityAIDriver` 等带随机选择时消耗 "decision" 流

```csharp
// 反例
var x = UnityEngine.Random.value;          // ❌ 用 Unity RNG
var y = new Random().NextDouble();          // ❌ 用 BCL RNG
var z = SimRNG.GetGlobal().NextFloat();    // ❌ 用全局流
// 正例
var z = ctx.Rng.NextFloat(0, 1);           // ✅ 决策上下文提供的 PRNG
```

---

## 9. 提交动作 —— `IActionSubmitter`

决策系统**不直接修改世界**。它把动作提交给 `IActionSubmitter`，由 Sim Loop 的影响阶段统一落地：

```csharp
public interface IActionSubmitter
{
    void Submit(ResolvedAction action);
    int  Count { get; }   // 当前 tick 已提交的动作数
}
```

**好处**：
- 决策阶段是"只读 + 收集"，"真改世界"统一在影响阶段做（见 [`05-sim-loop.md`](./05-sim-loop.md) §3.4）
- 决策可被"全部撤销" —— 影响阶段前的 cancel 不会留下副作用
- 测试更简单 —— 决定驱动只需检查"它提交了什么"，不用 mock 世界状态

---

## 10. 与 LLamaSharp 的工程边界

> **实施修正**：初版此表写「引擎唯一绑 LLamaSharp」，与硬约束 1（零 NuGet）冲突。
> 现改为**引擎零 vendor 类型，宿主绑 LLamaSharp**。

| 关注点 | 引擎责任 | 宿主责任 |
|---|---|---|
| LLM SDK | **零 vendor 类型**（`IAiDriver` / `LlmCallOptions` 即全部契约） | 引入 `LLamaSharp` NuGet 并覆写 `CallLlmAsync` |
| 模型文件路径 | 抽象（`IGameDataPaths` 已有扩展点） | `LlamaModelPath` 路径注入 |
| `LLamaContext` 生命周期 | **不感知** | 单例 + 持锁（或每主体独立上下文） |
| Prompt 模板 | `RenderSystemPrompt` / `RenderUserPrompt` 抽象 | 注入模板（ChatML / Llama-3-Instruct / …） |
| Token 预算 | `LlmCallOptions.MaxTokens` 固定上限 | 运行时监控 |
| 输出解析 | `ParseActions` 是抽象方法 | 实现 JSON schema + 容错 |
| 多进程并行 | 不感知 | 启动多个进程 |
| 速率限制 | 不感知 | 资源监控 |
| 成本核算 | 不感知 | `UnitMonitor` |

---

## 11. 测试要点

| 测试 | 断言 |
|---|---|
| `BuiltinAiDriver` 无节点 | 抛 `SimConfigurationException` |
| `FallbackAiDriver` LLM 超时 | 切到 fallback 且返回 fallback 的动作 |
| `FallbackAiDriver` 玩家取消 | 直接抛 `OperationCanceledException`，不切 fallback |
| `DecisionCache` 同 key 命中 | 第二次调用不进 LLM |
| `LruTargetProfiles` viewHash 变化 | 缓存失效, 重算 |
| `NoOpTargetProfiles` 永远未命中 | 每次都算 |
| `LlmDecisionDriverBase` 解析失败 | 抛 `LlmParseException`，无动作写空库 |
| `RelationDrivenNode` 关系=敌对 | 产 Attack 动作, 不调 LLM |
| `RelationDrivenNode` 关系=中立 | 不产出, 让其他节点处理 |
| `IActionSubmitter` 累计 | 提交数与驱动返回值一致 |
| 战略层 + 战术层合并 | ActionQueue 含两类动作, 都落地 |
| 触发条件 = 严格 | 无变化时整 tick LLM 调用数 = 0 |
| **性能基线: 2000 主体** | **`LlmCapable=true` 主体数 ≤ 50 (默认), 超过抛 `SimConfigurationException`** |
| **`LlmCapable=false` 硬过滤** | **该主体绝不被加进战略层候选集 (即使 `ShouldRunStrategic=true`)** |
| **`LlmCapable=true` 但 `ShouldRunStrategic=false`** | **不进候选集, 不调 LLM** |
| **2000 主体最大 LLM 调用** | **单 tick ≤ 50 (受 LlmCapable 上限保护)** |
| PRNG 隔离 | 决策流变化不影响 impact / perception 流 |

---

## 12. 待澄清问题

1. LLM 调用的"工具调用 (function calling)"是否在 `LlmCallOptions` 内置？建议：**抽象为 `LlmCallOptions.Tools[]`**，由宿主填充。
2. `BehaviorNode.Priority` 排序键冲突怎么办？建议：**`(priority asc, id asc)` 字典序稳定排序**。
3. 是否需要"玩家接管"模式？建议：**支持** —— `IDecisionDriver` 注册表里塞一个 `HumanDriver`，由 UI 提供动作。
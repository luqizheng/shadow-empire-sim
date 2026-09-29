---
title: 第 10 课 · 动手扩展
---

# 第 10 课 · 动手扩展

三个动手练习，从易到难。每一个都遵守同一条纪律：**先问「换个游戏还成立吗」**。

## 练习一：加一条自己的条件

**目标**：一条「某主体仍存活」的条件，能区分「不满足」和「不知道」。

```csharp
public sealed class AgentAliveCondition : ICondition, IConditionDetail
{
    private readonly string _entityId;

    public AgentAliveCondition(string entityId)
    {
        if (string.IsNullOrEmpty(entityId)) throw new ArgumentException("entityId", nameof(entityId));
        _entityId = entityId;
    }

    public string Id => _entityId + ".alive";

    // 只陈述条件本身 —— 不泄漏"为什么"不满足
    public string Describe() => _entityId + " 尚在";

    public bool IsMatch(WorldContext ctx) => EvaluateDetail(ctx).Status == ConditionStatus.Match;

    public ConditionVerdict EvaluateDetail(WorldContext ctx)
    {
        if (!ctx.Exists(_entityId))
            return ConditionVerdict.Unknown(_entityId + " 尚未被记录");   // 结构性破坏
        if (!ctx.IsAlive(_entityId))
            return ConditionVerdict.Mismatch(_entityId + " 已不在", "存活");
        return ConditionVerdict.Match();
    }
}
```

用起来：

```csharp
var set = new ConditionSet { Mode = ConditionMode.All };
set.Conditions.Add(new AgentAliveCondition("nanjing"));
set.Conditions.Add(new AllOf(
    new PathCondition("京师秩序 ≥ 50", "entities.beijing.Order", ConditionOp.Gte, 50d),
    new Not(new AgentAliveCondition("beijing"))));
```

**没碰任何引擎文件。** 没有新枚举、没有新算子、没有解析器改动。

::: danger 为什么不直接写 `entities.nanjing.exists`？
因为 `PathResolver.TryResolve` 的三段路径分支在 `.exists` / `.alive` 特判**之前**就 return 了，这两个常量是死代码。`entities.nanjing.exists` 会走到 `TryGetEntityValue("nanjing", "exists")`——除非你的实体恰好有个 public 小写属性叫 `exists`，否则恒 false。
:::

**自检**：

```text
□ 同一个 ctx 调两次，结果一样吗？          □ 抽 PRNG 了吗？
□ 改了 ctx 吗？                           □ Describe() 会泄漏未探知的事实吗？
□ 实现 IConditionDetail 了吗？（否则永远无法表达 Unknown）
```

## 练习二：加一种事件原型

**目标**：让不同的事件有不同的机密度与延迟行为，且不碰引擎。

原型本身就是 `EventSkeleton`，你只需要在起意时填不同的值：

```csharp
var skeleton = ev.Secrecy >= 3
    ? new EventSkeleton { EventType = "coup",  Secrecy = 4, Level = 5, Geo = geo, Description = "……" }
    : new EventSkeleton { EventType = "riot",  Secrecy = 1, Level = 3, Geo = geo, Description = "……" };
```

然后在 `IMessageRouting` 里按 `EventType` 分流：

```csharp
public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
{
    switch (ev.EventType)
    {
        case "coup":
            // 政变只走密使，跨城一律不可达
            return SameCity(listenerId, ev.Geo.PlaceId)
                 ? DeliveryChannel.Direct
                 : (DeliveryChannel?)null;

        case "riot":
            // 骚乱只在本城扩散
            return SameCity(listenerId, ev.Geo.PlaceId)
                 ? DeliveryChannel.WordOfMouth
                 : (DeliveryChannel?)null;

        default:
            return DeliveryChannel.Courier;
    }
}
```

**引擎侧完全不知道** `coup` / `riot` 是什么。`EventType` 是不透明字符串。

::: tip 如果你想要「同类事件共享一套投递规则」
在你的 `IMessageRouting` 实现里建一张 `EventType → 投递策略` 的表，从你自己的数据文件加载。**不要**试图让引擎持有它——`TuningParams` 的 119 个字段就是这么被删掉的。
:::

## 练习三：写一个自己的 `IBehaviorNode`

**目标**：一个「按威胁值反应的」战术节点。

```csharp
public sealed class ThreatResponseNode : IBehaviorNode
{
    private readonly Func<int, double> _threatOf;   // 你的游戏数据，引擎无关

    public ThreatResponseNode(Func<int, double> threatOf) { _threatOf = threatOf; }

    public string Id => "my_threat_response";
    public int Priority => 50;

    public bool TryFire(PerceptionView view, int agentId,
                        IReadOnlyList<int> observedFrom,
                        out IReadOnlyList<ResolvedAction> actions)
    {
        actions = null;

        int worst = -1;
        double worstThreat = 0;
        for (int i = 0; i < observedFrom.Count; i++)
        {
            int other = observedFrom[i];
            if (other == agentId) continue;
            double t = _threatOf(other);
            if (t > worstThreat) { worstThreat = t; worst = other; }
        }

        if (worst < 0 || worstThreat < 0.5) return false;      // 不触发，交给后续节点

        actions = new[]
        {
            new ResolvedAction
            {
                ActionId = view.AgentId * 1000 + view.Tick,     // ★ 引擎不填，你自己填
                AgentId  = agentId,
                Schema   = "counter_attack",
                Payload  = "{\"target\":" + worst + "}",
            },
        };
        return true;
    }
}
```

装进去：

```csharp
var driver = new BuiltinAiDriver(agentId, new IBehaviorNode[]
{
    new MyNode(...),
    new ThreatResponseNode(threatOf),      // Priority 50
    new IdleNode(),                         // Priority int.MaxValue，兜底
});

drivers[agentId] = driver;
```

::: tip 三个细节
1. **`Priority` 决定顺序**，`BuiltinAiDriver` 构造时按 `(Priority asc, Id ordinal)` 稳定排序——不依赖你传入的顺序。
2. **必须放 `IdleNode`**，否则全都不触发时抛 `SimConfigurationException`。
3. **`ActionId` 引擎不填**，内置节点也都不填 → 全是 0 → 因果链追不上。自己填（如上）。
:::

## 练习四（进阶）：写一个 `IAiDriver` 而不用内置节点

如果你想要完全自定义的决策逻辑，绕过 `BuiltinAiDriver`：

```csharp
public sealed class MyDriver : IAiDriver
{
    private readonly int _id;
    private readonly Func<PerceptionView, IReadOnlyList<ResolvedAction>> _decide;

    public MyDriver(int id, Func<PerceptionView, IReadOnlyList<ResolvedAction>> decide)
    {
        _id = id; _decide = decide;
    }

    public int OwningAgentId => _id;

    public Task<IReadOnlyList<ResolvedAction>> DecideAsync(PerceptionView view, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_decide(view));      // 同步决策就 Task.FromResult
    }
}
```

::: warning `SimLoop.RunTacticalDecisionAsync` 对没有注册 driver 的 agent 直接 `continue`，无任何告警
装配时漏了一个，你会看到「那个主体什么都不做」，而不是一个错误。当前实现与硬约束 5 有张力。

自检办法：`registry.All().Select(a => a.Id)` 和 `drivers.Keys` 做一次差集断言，放在启动时跑。
:::

## 改动引擎的检查清单

如果你要改的是**引擎本身**（不是调用方）：

```text
□ 引入了调用方依赖？（using 调用方命名空间 / ProjectReference）—— 禁止
□ 硬编码了游戏数据路径或具体势力名？—— 禁止
□ 新增的 public 字段/类型，换一个游戏还成立吗？—— 不成立就别进引擎
□ 用了 C# 10+ 语法或可空引用标注？—— 禁止（LangVersion=9 / Nullable disable）
□ 引入了新的外部包？—— 禁止
□ 新增随机调用走了分域流且流被持久持有？
□ 新增批量处理显式排序且与插入序无关？
□ 往 WorldHistory 加了 Update/Delete/Clear/Remove？—— 禁止
□ 在编排代码里 new 了具体实现？—— 走接缝
□ 新增开关是否静默降级了？—— 缺表/重复登记/越界一律抛错
□ 补了测试（不读文件、不依赖势力名）？
□ 新增的每个排序点都配了「不得依赖插入序」的检验？
□ 构建通过？（TreatWarningsAsErrors=true，警告即失败）
```

::: danger 最常见的构建失败
**未使用的私有字段 / 未使用的方法参数。**

加了接缝参数但暂不消费时，用 `_` 前缀命名或显式消费：

```csharp
public MyThing(SimWorld world, IMySeam seam)
{
    _world = world ?? throw new ArgumentNullException(nameof(world));
    _seam = seam;                 // ★ 暂不消费也要赋值，否则 CS0414 警告 → 错误
}
```
:::

## 下一个该做什么

| 你想做的事 | 去看 |
| --- | --- |
| 让引擎支持 LLM 决策 | `ShadowEmpire.AiFramework`（调用方侧库，有 `PackageReference`） |
| 加数值结算逻辑 | 实现 `IImpactResolver` + `IActionTranslator` + `ITargetLookup` |
| 换一套投递机制 | 实现 `IMessageRouting`（三段管道）或 `IRoutePlanner`（ADR-0009 链路） |
| 给引擎写测试 | [第 11 课 · 测试纪律](/tutorial/11-testing) |
| 加新子系统 | `docs/engine/build-and-testing.md` §「如何扩展一个新子系统」 |

## 本课小测

1. 你的游戏想让「宣战」这个动作有一整套专属的结算规则。放哪？
2. 你想在 `PathResolver` 里加一个 `StartsWith` 算子。为什么不行？
3. 练习三里如果不放 `IdleNode`，会发生什么？

::: details 参考答案
1. 实现 `IImpactResolver`（判定） + `IActionTranslator`（把 `"declare_war"` 这个 schema 翻译成 `ImpactEvent`） + `ITargetLookup`（int → ITarget）。全部在调用方，引擎零改动。
2. 源码的反设计警告：加了之后，所有条件语义就被永久锁死在「数值 + 六个算子」的天花板上。新语义应该是**新的 `ICondition` 实现类**。
3. 所有节点都不触发 → 抛 `SimConfigurationException`。引擎不愿静默产出 `NoOp`。
:::

---

上一课：[第 9 课 · 接缝清单](/tutorial/09-seams-checklist) ｜ 下一课：[第 11 课 · 测试纪律](/tutorial/11-testing)

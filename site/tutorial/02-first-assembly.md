---
title: 第 2 课 · 第一次装配
---

# 第 2 课 · 第一次装配

这一课的目标：**写出一个能跑的调用方程序**。我们不复述文档，直接用仓库里真实存在的 Demo。

## 直接跑一个

```powershell
dotnet run --project verify/ShadowEmpire.Demo.CoalHill            # 完整模式
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- --brief  # 精简模式，每天一行
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- 1644     # 指定种子
```

输出长这样（`--brief` 模式，节选）：

```text
  第 0 日 · 崇祯十七年 三月十九
 直闻帝崩  3/12 ██░░░░░░░░   闻京城之变  3/12 ██░░░░░░░░
   本日：事件 1 · 抵达 3 · 在途 0

    ● 帝崩        崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 大顺内应  亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 清国耳目  亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 王承恩    亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
```

同一颗种子跑一百次，输出逐字符相同。这就是本引擎存在的理由。

## 装配的 12 步

`Court.Build(seed)` 就是一份**可复制的最小装配模板**：

```csharp
// 1) 世界状态（接缝 A：WorldState 的实现）
court.World = new CourtWorld(seed);

// 2) append-only 世界史（引擎自带的容器）
court.History = new WorldHistory();

// 3) 状态读取器：把 WorldState 适配成条件系统的查询契约
var reader = new WorldStateReader(court.World);

// 4) 事件引擎 —— 三参构造，目标有效性判定已下沉调用方
court.Engine = new EventEngine(court.World, court.History, reader);

// 5) 唯一的引擎调参（引擎默认 30，调用方按 tick 密度覆盖）
court.Engine.MaxPendingPerFaction = 8;

// 6) 消息总线（接缝 C：IMessageRouting）
court.Bus = new MessageBus(court.History, DeliveryRules.Build(), new CourtRouting(), seed);

// 7) 闭环：把 EventEngine.OnEventOccurred 自动接到 MessageBus.Publish
court.Loop = new PerceptionDecisionLoop(court.Engine, court.Bus);

// 8) 调用方自己的记录/渲染层
court.Chronicle = new Chronicle(court.History);

// 9) 观察事件落地（+= 追加观察，不改引擎判定）
court.Engine.OnEventOccurred += court.OnOccurred;

// 10) 登记 listener
court.Roster(new[] { Roles.Wang, Roles.DashunSpy /* …共 12 个… */ });

// 11) 落下第一个事件
court.SeedTheDeath();
```

登记一个 listener 就是三行：

```csharp
var agent = new CourtAgent(i + 1, name, TierOf(name), this);
Agents.Add(agent);
Bus.Register(new CourtRef(name), agent.Tier, agent);
```

推进一整天就两行：

```csharp
public PerceptionDecisionResult RunDay(int tick)
{
    World.CurrentTick = tick;
    return Loop.AdvanceTo(tick);   // 到期计划落地 → 消息送达 → 各部起意
}
```

## 你必须实现的第一个东西：`WorldState`

引擎只要求你 override **三个**成员：

```csharp
public abstract class WorldState
{
    public abstract int Seed { get; }
    public abstract int CurrentTick { get; set; }
    public abstract object GetEntity(string entityId);
}
```

Demo 的实现里，值得学的两件事：

```csharp
public override int CurrentTick { get; set; }          // 可写：推进 tick 归属调用方
public override object GetEntity(string entityId) => _factions.TryGetValue(entityId, out var f) ? f : null;
```

::: warning `GetEntity` 返回的实体类型决定你能读什么
`WorldStateReader.TryGetEntityValue` 用**反射**读字段，只接受 `float` / `double` / `int` 三种类型的 public 属性或字段。`long`、`decimal`、`string?` 一律读不到（返回 false）。

所以：条件系统要读的值，请暴露成 `public double Order { get; set; }`。
:::

**引擎明确不关心的**（`WorldState.cs:23-32` 逐条列出）：实体容器的具体类型、PRNG 的持有与域注册、历史快照/序列化/复制策略、以及**任何游戏内容字段**。

## 你必须实现的第二个东西：`IMessageRouting`

只有一个成员：

```csharp
public interface IMessageRouting
{
    DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
}
```

返回 `null` = **这个 listener 收不到这条消息**。Demo 的三条规则（都在调用方）：

```csharp
// 绝密不出宫城（Secrecy >= 3）：不同城一律不可达
if (ev.Secrecy >= 3 && !sameCity) return null;

// 机密走内线，但江南不在驿路网内
if (ev.Secrecy == 2 && (target == "suzhou" || target == "nanjing")) return null;

// 公开消息按距离分档
return dist == 1 ? DeliveryChannel.Courier
     : dist == 2 ? DeliveryChannel.Newspaper
     : DeliveryChannel.Courier;
```

## 你必须提供的第三样东西：投递参数表

```csharp
var t = new DeliveryTable();
t.Add(new DeliveryChannelRule(DeliveryChannel.Direct,      0,  3, 1.00));
t.Add(new DeliveryChannelRule(DeliveryChannel.WordOfMouth, 1,  3, 0.62));
t.Add(new DeliveryChannelRule(DeliveryChannel.Courier,     3,  7, 0.80));
t.Add(new DeliveryChannelRule(DeliveryChannel.Newspaper,  6, 14, 0.88));

t.SecrecyDelayMul[0] = 1.00;  t.SecrecyDelayMul[1] = 1.00;
t.SecrecyDelayMul[2] = 0.60;  t.SecrecyDelayMul[3] = 0.45;
t.SecrecyDelayMul[4] = 0.30;

t.TierFidelityMul[0] = 0.45;  t.TierFidelityMul[1] = 0.60;
t.TierFidelityMul[2] = 0.80;  t.TierFidelityMul[3] = 0.92;
t.TierFidelityMul[4] = 1.00;
```

两条必须记住的规则：

::: danger `SecrecyDelayMul` 存的是**倍率本身**，不是「减速量」
代码是 `delay = baseDelay * multiplier`，**没有 `1 +`**。存 `0.30` 表示机密消息跑得**更快**（因为密报送的是加急件），存 `2.0` 才是慢一倍。字段文档里引用的 `delay × (1 + secrecySlowdown)` 是旧版说明，代码没有 `1 +`。

存反了不会报错，只会得到一个反直觉的世界。
:::

::: danger 少登记一个渠道，投递时会抛 `InvalidOperationException`
`DeliveryChannel.Telegraph` 如果你的路由返回了它而表里没登记，`DeliveryTable.Get` 直接抛错：

```text
投递参数表缺渠道 Telegraph … 请检查 data/tuning 的 delivery 段
```

这就是「不静默降级」的具体长相：**宁可炸，也不悄悄给所有人即时送达。**
:::

## 最小可运行示例

下面这段代码（从真实 API 抄下来的）能独立编译并跑通「事件 → 消息 → 投递」：

```csharp
using System.Collections.Generic;
using ShadowEmpire.Sim;

sealed class N : ITarget { public string Id { get; set; } public N(string id) { Id = id; } }

sealed class Routing : IMessageRouting
{
    public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
        => DeliveryChannel.Direct;        // null = 该 listener 不可达
}

sealed class A : IAgent
{
    public int Id => 1;
    public BehaviorCatalog Catalog { get; } = new BehaviorCatalog();
    public SimRNG RngStream { get; } = new SimRNG(42, "agent.1.perception");
    public void OnPerception(PerceptionEvent e) { }   // 相位 1 · 感知
    public void TickIntent(int tick) { }              // 相位 2 · 意图
}

static class Demo
{
    public static void Main()
    {
        var history = new WorldHistory();
        var table = new DeliveryTable();
        table.Add(new DeliveryChannelRule(DeliveryChannel.Direct, 1, 3, 1.0));

        var bus = new MessageBus(history, table, new Routing(), worldSeed: 42);
        bus.Register(new N("a"), ListenerTier.OrdinaryMember, new A());

        var ev = new OccurredEvent { Id = 1, TOccur = 5, Secrecy = 1, Level = 3, EventType = "Rumor" };
        List<Message> produced = bus.Publish(ev);   // tier(1) >= secrecy(1) → 1 条消息
        int delivered = bus.DeliverDue(8);         // 先记账 → 再 A.OnPerception(...)
    }
}
```

注意 `ListenerTier` 的方向：**tier 高 = 渗透度深 = 容易看到消息**。不是重要性。

## 完整链路长什么样

```text
CourtAgent.TickIntent(tick)
   └─ 造 Resolution { ScheduledTick = tick + leadDays, Skeleton = { EventType, Secrecy, Geo, Level } }
   └─ Engine.SubmitResolution(resolution)           ← 决策层入口
        ├─ 条件求值（只在此刻一次，引擎永不重算）
        ├─ 配额检查（MaxPendingPerFaction）
        └─ 产出 PendingOccurrence { Tiebreak = 随机取定 }   ← 计划态，可撤销
   │
   │  ……若干 tick 后……
   │
PerceptionDecisionLoop.AdvanceTo(tick)
   ├─ 到期计划按 (ScheduledTick, Tiebreak, Id) 排序落地 → OccurredEvent
   ├─ OnEventOccurred → MessageBus.Publish(ev)
   │     ├─ 按 listenerId 序数排序遍历已登记 listener
   │     ├─ 闸门 1：tier >= secrecy（发起者自涉豁免）
   │     ├─ 闸门 2：routing.ChannelFor(...) → null 则跳过
   │     ├─ 闸门 3：table.Get(channel) → 缺表抛错
   │     ├─ 算 delay / fidelity，_history.RecordMessage(msg)   ← 入队即入史
   │     └─ 返回产出的消息列表
   └─ MessageBus.DeliverDue(tick)
         ├─ history.DueMessages(tick) 按 (TArrive, listenerId, eventId) 稳定排序
         ├─ 先 RecordMessageDelivered（先记账再交付）
         └─ listener.Agent.OnPerception(new PerceptionEvent { … })
```

## 上手清单

::: tip 第一次接入时按这个顺序做
- [ ] 建一个 `net8.0` 类库或控制台，`ProjectReference` 指向 `ShadowEmpire.Sim`
- [ ] 继承 `WorldState`，override 三个成员；数值字段暴露成 `public double`
- [ ] 实现 `IMessageRouting.ChannelFor`
- [ ] 建 `DeliveryTable`，把你用到的渠道**全部**登记
- [ ] 实现 `IAgent`（五个成员）
- [ ] 按上面 12 步装配，跑通第一个 tick
- [ ] 确认输出可复现：换 `seed` 再跑一次，应当不同；同 seed 再跑一次，逐字符相同
:::

## 本课小测

1. `EventEngine` 的构造函数有几个参数？为什么不是四个？
2. 你把 `SecrecyDelayMul[4]` 写成 `2.0`，会发生什么？
3. `tier = 1` 的 listener 听到 `secrecY = 2` 的事件吗？如果他是事件的发起者呢？

::: details 参考答案
1. 三个：`(WorldState, WorldHistory, WorldStateReader)`。曾经有第四个 `ITargetStateProvider`（判断目标是否有效），已随公共面纯化移出引擎——引擎不评估目标还有效无效。
2. 延迟变成 2 倍。听起来无害，但机密事件通常是加急件——你要的是「更快送达」，那应该写 `0.30`。**不报错**才是可怕的地方。
3. 听不到（`tier < secrecy`，闸门 1 直接 `continue`）。但如果他是 `Initiator`，**自涉豁免**让他无条件入队。注意：豁免只覆盖 `Initiator`，不覆盖 `Targets`——受害目标不会自动知情。
:::

---

上一课：[第 1 课 · 三大系统与六阶段循环](/tutorial/01-mental-model) ｜ 下一课：[第 3 课 · 事件三段管道](/tutorial/03-event-pipeline)

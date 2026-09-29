---
title: 第 4 课 · 消息与感知
---

# 第 4 课 · 消息与感知

这一课讲引擎里最有意思的部分：**同一条消息，在不同人耳朵里是不同的东西。**

## 一条事件的完整扩散

```text
OccurredEvent 落地
   └─ MessageBus.Publish(ev)
        ├─ ① 按 listenerId 序数排序遍历已登记 listener
        ├─ ② 闸门 1：tier >= secrecy（发起者自涉豁免）
        ├─ ③ 闸门 2：routing.ChannelFor(...) → null 则跳过
        ├─ ④ 闸门 3：table.Get(channel) → 缺表抛错
        ├─ ⑤ 算 delay / fidelity
        └─ ⑥ _history.RecordMessage(msg)   ← 入队即入史
   │
   │  ……delay 个 tick 之后……
   │
MessageBus.DeliverDue(tick)
   ├─ history.DueMessages(tick) 按 (TArrive, listenerId, eventId) 稳定排序
   ├─ 先 RecordMessageDelivered（先记账再交付）
   └─ listener.Agent.OnPerception(new PerceptionEvent { Tick, Payload, Message })
```

## 闸门一：`tier >= secrecy`

```csharp
bool selfInvolved = ev.Initiator != null
    && string.Equals(ev.Initiator.Id, listener.Listener?.Id, StringComparison.Ordinal);

if (!selfInvolved && (int)listener.Tier < ev.Secrecy) continue;
```

两个关键点：

::: danger `ListenerTier` 的方向是「渗透度」，不是「重要性」
```csharp
public enum ListenerTier { Populace = 0, OrdinaryMember = 1, Vip = 2, FactionCore = 3, Spymaster = 4 }
```
数值越高 = 离消息源头越近 = **越容易**收到消息。它和 `EventSkeleton.Secrecy`（0-4）**共用同一把尺子**：一把尺子的这一头是「多秘密」，另一头是「多接近」。

Demo 里平民档的乘子是 `0.45`，所以同一条消息传到汝州流民耳朵里保真度只剩 `0.28`。
:::

::: warning 自涉豁免只覆盖 `Initiator`，不覆盖 `Targets`
被刺杀的人不会因为「自己是目标」而自动知情——他要**通过渠道**听到。这是对的：他应该先看到刺客的袭击，再知道有人要杀他。
:::

## 闸门二：`IMessageRouting` 决定可达性

```csharp
DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier);
```

返回 `null` 表示**这个 listener 收不到**。这是你表达地理、电力、组织结构的唯一入口。Demo 的三条规则：

| 规则 | 效果 |
| --- | --- |
| `Secrecy >= 3`（绝密）且不同城 → `null` | **绝密不出宫城**。帝崩那天，宁远的吴三桂什么也没听到 |
| `Secrecy == 2`（机密）且目标是苏州/南京 → `null` | 江南不在驿路网内，只能等公开消息 |
| 否则按距离分档 | 同城走口耳，近省走驿马，江南走邸报 |

Demo 的渠道表：

| 渠道 | 延迟（tick） | 保真基准 | 走哪里 |
| --- | --- | --- | --- |
| `Direct` 亲见 | 0–3 | 1.00 | 同城且够得着 |
| `WordOfMouth` 口耳 | 1–3 | 0.62 | 同城 |
| `Courier` 驿马 | 3–7 | 0.80 | 近省、塞外 |
| `Newspaper` 邸报 | 6–14 | 0.88 | 江南 |

## 闸门三：缺渠道表即抛错

```csharp
public DeliveryChannelRule Get(DeliveryChannel channel)
    => _rules.TryGetValue(channel, out var r) ? r
       : throw new InvalidOperationException("投递参数表缺渠道 " + channel + " … 请检查 data/tuning 的 delivery 段");
```

Demo 故意**不登记 `Telegraph`**——大明没有电报。如果某条规则返回了它，投递时会立刻炸掉而不是悄悄即时送达。

## 延迟与保真度的计算

```csharp
var rule = _table.Get(channel);
SimRNG rng = DeliverStream(listenerId);
int baseDelay = rng.NextInt(rule.DelayMinTicks, rule.DelayMaxTicks + 1);

int delay = (int)Math.Round(
    baseDelay * _table.SecrecyDelayMultiplier(ev.Secrecy),
    MidpointRounding.AwayFromZero);
if (delay < 0) delay = 0;

double fidelity = rule.FidelityBase * _table.TierFidelityMultiplier(listener.Tier);
if (fidelity < 0.0) fidelity = 0.0;
if (fidelity > 1.0) fidelity = 1.0;

return new Message {
    EventId = ev.Id, ListenerId = listenerId, TOccur = ev.TOccur,
    TArrive = ev.TOccur + delay, Fidelity = fidelity, Channel = channel,
};
```

四点值得注意：

1. **`NextInt(min, max)` 是半开区间 `[min, max)`**，所以要含上界必须 `+1`。Demo 登记 `(0, 3)` 表示 `[0, 3)`，实际延迟 0/1/2 tick。
2. **机密只做乘子**，不改区间。`MidpointRounding.AwayFromZero` 是为了跨平台舍入一致——`ToEven` 在不同运行时上可能给出不同结果。
3. **保真度是查表确定性值，不抽样**。也就是说它只取决于「渠道 × 档位」，同一个人在同一渠道上听到的版本质量是一样的。
4. **每条消息抽一次随机**（抽延迟），走 `deliver.<listenerId>` 域流，而且这条流**被缓存复用**：

```csharp
private SimRNG DeliverStream(string listenerId)
{
    SimRNG s;
    if (!_deliverStreams.TryGetValue(listenerId, out s))
    {
        s = new SimRNG(_worldSeed, "deliver." + listenerId);
        _deliverStreams[listenerId] = s;   // 长期持有，不重建
    }
    return s;
}
```

## 在途队列是世界史的投影

这是硬约束 3 的核心。**引擎里没有一个「消息队列」容器。**

```csharp
// MessageBus.Publish 的最后一步
_history.RecordMessage(msg);

// MessageBus.InFlight —— 一行转发
public List<Message> InFlight(int tick) => _history.InFlightMessages(tick);

// WorldHistory.InFlightMessages —— 谓词投影，不是队列
public List<Message> InFlightMessages(int tick)
{
    var list = new List<Message>();
    foreach (var m in _messages)
        if (m.IsInFlightAt(tick)) list.Add(m);
    return list;
}

// Message.IsInFlightAt
public bool IsInFlightAt(int tick) => TOccur <= tick && tick < TArrive;
```

::: tip 为什么不做一个真队列？
如果「在途消息」是一个独立的可变容器，那么**重放到第 N tick 时，你没有办法从世界史重建那个容器的状态**。历史里只说「消息 M 发出了」，没说「消息 M 现在还在队列里第 3 位」。

做成投影之后，整条消息链路的状态都可以从「事实 + 送达台账」两个只增不减的集合重建出来。这是「同种子同世界」能成立的前提之一。

对应的引擎测试：`T5_InFlightMessagesAreAProjectionOfWorldHistory`。
:::

## 先记账，再交付

```csharp
public int DeliverDue(int tick)
{
    var due = _history.DueMessages(tick);
    int delivered = 0;
    foreach (var msg in due)
    {
        _history.RecordMessageDelivered(msg.EventId, msg.ListenerId, tick);
        delivered++;
        var listener = Find(msg.ListenerId);
        if (listener == null || listener.Agent == null) continue;
        listener.Agent.OnPerception(new PerceptionEvent { Tick = tick, Payload = ev, Message = msg });
    }
    return delivered;
}
```

**顺序不能反**，注释里给了两条理由：

1. **可复现性**：如果先回调后记账，而回调里抛了异常，重跑时这条消息会因为「没记账」而被再投一次。
2. **防死循环**：listener 已注销时**仍然记账**，否则这条消息会被 `DueMessages` 永久返回，每 tick 都遍历一次，永远出不来。

## 稳定排序：`DueMessages`

```csharp
private static int CompareMessageStable(Message a, Message b)
{
    int c = a.TArrive.CompareTo(b.TArrive);
    if (c != 0) return c;
    c = StringComparer.Ordinal.Compare(a.ListenerId ?? "", b.ListenerId ?? "");
    if (c != 0) return c;
    return a.EventId.CompareTo(b.EventId);
}
```

为什么 `ListenerId` 要用**字符串序**而不是注册序？因为「新增或删除一个 listener，不应该改变其余消息的处理次序」。这是硬约束 6 的直接产物，也是引擎测试 `T3` 的断言内容：

```csharp
// 两种注册顺序 + 两种 publish 顺序 → 处理序必须逐位相同
Assert.Equal(orderA, orderB);
```

## 谣言是怎么长出来的

Demo 的终局统计（真实输出）：

```text
 〔帝崩之信：谁在第几日听见〕
   主体         地      直闻帝崩    闻京城之变    他听到的说法
   王承恩       京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   大顺内应     京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   清国耳目     京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   曹变蛟       京师    始终未闻    第 7 日       神机营夜取内库，金…
   魏藻德       京师    始终未闻    第 7 日       神机营夜取内库，金…
   张遇春       京师    始终未闻    第 8 日       神机营夜取内库，金…
   河南流民     汝州    始终未闻    第 9 日       「守军的反了，把皇宫抢了个精光」（谣言）
   吴三桂       宁远    始终未闻    第 11 日      神机营夜取内库，金…
   沈阳朝廷     沈阳    始终未闻    第 10 日      神机营夜取内库，金…
   闯营中枢     西安    始终未闻    第 10 日      神机营夜取内库，金…
   南京宗室     南京    始终未闻    第 12 日      神机营夜取内库，金…
   江南士绅     苏州    始终未闻    第 17 日      神机营夜取内库，金…

   谣言变形    16 次（保真度 < 0.40 时，故事会走形）
```

读这张表：

- **只有三个人「直闻帝崩」**——亲见者与两方内线。其余 9 人终身未闻。
- **最沉得住气的是沈阳朝廷**：第 10 日知道，一直等到第 25 日大顺入京才「遣使责关」。
- **汝州流民第 9 日听到的是谣言**：「守军的反了，把皇宫抢了个精光」。它从「京师大哗」这条（保真度已经 0.62 的口耳消息）再衰减一次，穿过了完全错误的因果。
- **江南士绅第 17 日才知道**——最晚，因为他所在的苏州既不在驿路网内，又只吃公开消息。

::: tip 「谣言变形」是**你的**文案表
Demo 里的 30 条变体文案写在 `Chronicle.Rumour`，分档阈值（0.70 实信 / 0.40 半信半疑 / 以下谣言）也在调用方。引擎只给你一个 `double Fidelity`。
:::

## 主体的视角：只能看见送到自己手上的

```csharp
public void OnPerception(PerceptionEvent evt)
```

`PerceptionEvent` 有三个字段：

```csharp
public int Tick { get; set; }
public object Payload { get; set; }   // 约定是 OccurredEvent，不强类型化
public Message Message { get; set; }   // null = 非投递来源的内部触发
```

Demo 的 `CourtAgent.OnPerception` 第一件事就是排除非投递来源：

```csharp
var evt = PerceptionEvent.Payload as OccurredEvent;
if (evt == null) return;   // 不是投递来的，忽略
_learned.Add(Chronicle.Make(evt, PerceptionEvent.Message));   // 存进私有账本
```

::: danger 主体没有上帝视角
`IAgent` 能拿到的信息只有两样：投递到它的 `PerceptionEvent`，和它自己的私有账本。引擎不提供「查询全世界的当前状态」的 API 给主体——`WorldView` 只在决策层（`IAiDriver`）手上。

这不是建议，是结构：**你没法作弊，因为你手上没有作弊用的东西。**
:::

引擎测试 `T6` 专门守这条线：主体拿到的 `Message.EventId` 必须是它收到的那一条，`Fidelity` 必须与投递副本一致。

## `PerceptionView`：决策层看到的

```csharp
public readonly struct PerceptionView   // readonly struct：2000 主体每 tick 各持一份
{
    public readonly int AgentId;
    public readonly int Tick;
    public readonly ulong ViewHash;
    public readonly int EventCount;
    public readonly WorldView World;                    // 只读世界投影，不可写
    public readonly IReadOnlyList<int> ObservedFrom;    // 本 tick 收到消息的发件人列表（去重 + 稳定排序）
}
```

`ObservedFrom` 是**关系驱动的入口**：内置的 `RelationDrivenNode` 就是沿着这个列表往回扫，看「谁给我发了消息、我和他什么关系」，然后产出对应动作：

```csharp
public RelationDrivenNode(string hostileAction = "declare_war",
                          string alliedAction  = "send_aid",
                          string tradeAction   = "open_trade")
```

关系值本身也是**不透明字符串**（`"hostile"` / `"allied"` / `"trade"`）——这三个字面量在引擎里，但你换成别的也行，代价是要自己写一个 `IBehaviorNode`。

## 两套消息系统，别搞混

引擎里有**两套互不相通**的消息机制：

| | `Message` + `WorldHistory` | `MessageEnvelope` + `SimWorld` |
| --- | --- | --- |
| 谁在用 | `MessageBus`（三段管道链路） | `EventRouter`（ADR-0009 链路） |
| 排他判定 | `tier >= secrecy` + `IMessageRouting` | 全在 `IRoutePlanner.Decide` 里 |
| 在途 | `WorldHistory.InFlightMessages`（投影） | `InFlightQueue`（内部是 `SortedDictionary` 索引） |
| 取消 | `MessageCancelledFact` + `_cancelledMessages` | 同左 |

它们不互相引用。Demo 走的是左边那条。

::: warning 两个容易踩的语义差异
- `InFlightQueue.Pull` **不删除、不记账**，只要没被取消就永远返回；`MessageBus.DeliverDue` 才通过投递台账保证「至多一次」。
- `InFlightQueue` 虽然实现了 `IRoutePlanner`，但 `Decide()` **恒抛异常**（引擎没有默认路由策略）。把它当 planner 注入会编译通过、首次 `Send` 即炸。
:::

## 本课小测

1. 为什么 `tier >= secrecy` 里，发起者要豁免？如果不豁免会怎样？
2. 「先记账再交付」如果反过来写，会有什么后果？
3. 某事件 `Secrecy = 2`，一个 `FactionCore(3)` 的 listener 和一个 `Vip(2)` 的 listener 都能收到吗？他们的 `fidelity` 一样吗？
4. 你的主体想读「全世界的当前状态」来做决策，为什么引擎不给你这个 API？

::: details 参考答案
1. 否则发起者自己做的决定不会回来告诉他「你做的那件事怎么样了」。在 Demo 里，这会让所有 agent 变成瞎子。
2. 回调抛异常时重跑会重复投递（因为没记账）；listener 已注销时消息会被 `DueMessages` 永久返回，每 tick 都遍历一次，形成死循环。
3. 都能收到（`2 >= 2` 和 `3 >= 2`）。但 fidelity 不同：`fidelity = rule.FidelityBase × TierFidelityMultiplier(tier)`，档位不同则乘子不同。
4. 给了就等于允许作弊。`IAgent` 手上只有 `PerceptionEvent` 和自己的私有账本，**没有作弊用的东西**。决策层（`IAiDriver`）才有 `PerceptionView.World`，而那代表的是「这个主体的认知视角」，不是引擎的真相。
:::

---

上一课：[第 3 课 · 事件三段管道](/tutorial/03-event-pipeline) ｜ 下一课：[第 5 课 · 世界状态与因果链](/tutorial/05-world-state)

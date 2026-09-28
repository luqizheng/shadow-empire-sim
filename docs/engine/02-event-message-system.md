# 02 · 事件 / 消息系统 (EventRouter)

> 让"在途"事件按规则到达目标主体；记录消息即记录事实。

**ADR 编号**：ADR-0009（草案）

---

## 1. 目的与边界

事件 / 消息系统回答三个问题：

1. **谁发给谁？** —— 路由决策（注入式）
2. **什么时候到？** —— 时间模型（延迟 / 拦截 / 撤回的语义）
3. **到时主体看见了什么？** —— 投递投影（不复制世界史）

它**不**回答：
- 这条消息对世界有什么影响 → 那是 `IImpactResolver`
- 收到消息后主体怎么做 → 那是 `IDecisionDriver`
- 世界状态具体怎么存 → 那是 `SimWorld`

---

## 2. 消息本体 `MessageEnvelope`

`MessageEnvelope` 是**不可变的派生值对象**：它在某个 tick 派生时由 `InFlightDerivation` 从事实流里构造，
之后不再变化 —— 因为它只是世界事实的一个视图。"它是否被取消"不再通过 envelope 上的字段表达，
而是通过"InFlightView 是否还存在此 envelope"来推断。

```csharp
public sealed class MessageEnvelope    // 不可变快照
{
    public MessageId      Id          { get; init; }   // 全局唯一
    public FactId         FactId      { get; init; }   // ← 指向世界事实流的本源
    public AgentId        From        { get; init; }
    public AgentId        To          { get; init; }   // 单 recipient —— 每个 envelope 对应一个收件
    public MessageKind    Kind        { get; init; }   // 信使 / 诏令 / 谣言 / 攻击...
    public PayloadRef     Payload     { get; init; }   // 不存裸对象 —— 见 §6
    public Tick           IssuedAt    { get; init; }
    public Tick           ArrivesAt   { get; init; }   // 路由阶段计算
    public Trust          Trust       { get; init; }   // 该收件对此消息的初始可信度
    public CauseRef       Cause       { get; init; }   // 哪条事实导致它被发出去
    // ⚠ 没有 Cancelled 字段 —— 取消是另一条 MessageCancelledFact
}
```

**关键不变量**

| 不变量 | 含义 |
|---|---|
| `Id` 全局唯一 | 由 `MessageId.NewId(worldSeed, tick, seq)` 派生 —— 见 §5 |
| `FactId` 必有 | envelope **必须**指向一条事实 —— 不存在"凭空"消息 |
| `IssuedAt <= ArrivesAt` | 任何消息至少延迟 0 tick |
| 不可变 | envelope 一旦构造不可改；"取消"通过派生层把它从 InFlightView 移除 |
| `Payload` 是 `PayloadRef`，不是裸对象 | 见 §6 |

> **字段保留 vs 删除（重要决策记录）**：早期设计在 `MessageEnvelope` 上有 `Cancelled` 字段。
> 因 append-only 铁律与"envelope 不可变"原则，已于 v0.4 删除该字段。
> 语义保留方式：取消 = 写一条 `MessageCancelledFact`，派生时过滤掉该 `FactId` 的所有 envelope。
> 见 §7 与 ADR-0009 §取消决策。

---

## 3. 路由判定 —— 注入式 `IRoutePlanner`

> **命名留痕（实施中修正的命名冲突）**：本契约初版名为 `IMessageRouting`，
> 但引擎**已有同名契约**（`MessageDelivery.cs:265`）—— 那是**渠道选择**接口
> （`ChannelFor(OccurredEvent, string listenerId, ListenerTier tier)`）。
> 两者语义正交（选路 vs 选收件人），但同名会造成严重混淆。
> 故本设计改名 **`IRoutePlanner`**，既有 `IMessageRouting` 未受任何影响。

引擎**不**写任何"怎么投递给谁"的规则。它向宿主问：

```csharp
public interface IRoutePlanner
{
    /// 给定一条新事件，返回一组 (收件主体, 预计到达 tick, 初始可信度)。
    IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view);

    /// 给定主体 + 当前在途消息，决定"这次 tick 投递哪几条"。
    IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view);
}

public readonly struct RoutedRecipient
{
    public int        To        { get; }
    public int        ArrivesAt { get; }
    public TrustLevel Trust     { get; }
}
```

**两个契约的分工**：

| 契约 | 回答的问题 | 判定内容 |
|---|---|---|
| `IMessageRouting`（既有） | **走哪条路** | `DeliveryChannel?` —— 传音符 / 信使 / 公开布告 |
| `IRoutePlanner`（本设计） | **送给谁、什么时候到** | `RoutedRecipient[]` —— 收件主体 + `ArrivesAt` + `TrustLevel` |

正交关系：一条消息可以走"传音符"渠道（既有契约决定），投给 3 个收件人、
其中 2 个 3 tick 后到（本契约决定）。

### 3.1 为什么路由是注入的？

- 同一条"皇帝驾崩"消息，在《暗流涅槃》里可能需要 5 tick 才能到达属地，在《暮城棋局》里可能是即时同步
- 注入到引擎外后，引擎测试可以塞 `BroadcastRouter` / `StubRouter`，确定性回放

### 3.2 `PullFor` vs 推送模型

引擎采用"主体拉取"模型（pull-based）而不是"路由推送"（push-based）：

- **优势**：决策阶段才能看到"消息"，感知阶段自动只看到"已到"的消息
- **优势**：路由表与决策表天然解耦 —— 同一条消息可以"先到但还没看"
- **代价**：路由系统必须能 O(1) 列出"某主体在 tick T 的在途消息"

### 3.3 撤回 / 拦截 / 失败的语义

```
撤回   = CancelMessage(originalId, causeId)   // 一条新事件
拦截   = CancelMessage(originalId, causeId)   // 同一类型，由 Reaper 发出
失败   = 投递后 IImpactResolver 算出失败 → 写新事实
```

**绝不删除**通过 `Send` 写入的原始事件 —— 那属于 append-only 世界史。

---

## 4. 在途队列 (In-Flight Queue) —— 世界状态的投影

### 4.1 它不属于消息系统

> **设计要点：`InFlightQueue` 不是引擎子系统持有的数据结构，而是世界状态 (`SimWorld`) 的一个派生索引。**
> 消息系统**不**持有队列 —— 它只是把事实写入世界状态，然后**问**世界状态"现在谁应该看到什么"。

理由：

| 队列属于消息系统的后果 | 队列属于世界状态的后果 |
|---|---|
| 在途消息有"引擎内存"和"世界事实"两份 | 在途消息 = 世界事实的索引视图（与 `WorldView` 同地位） |
| `EventRouter.Cancel` 要在两边同步 | `Cancel` 就是写一条 `MessageCancelledFact`，索引自动重算 |
| 重启 sim 会丢失在途 | sim 可以从世界史**重放**出在途（确定性） |
| 第三方工具想看"现在谁还没收到"必须穿透消息系统 | 第三方只看 `SimWorld`，看到的就是全部真相 |

### 4.2 `InFlightQueue` 的位置

```csharp
// 属于 SimWorld，不属于 EventRouter
public sealed class SimWorld
{
    // ... 已有字段

    /// 当前 tick 的"在途索引"投影（懒算；tick 切换或事实追加时失效）
    public InFlightView InFlight { get; }

    /// 询问题：某主体在 tick T 应该收到什么
    public IReadOnlyList<MessageEnvelope> PullFor(AgentId agent, Tick at);
}

public sealed class InFlightView
{
    public IReadOnlyDictionary<(AgentId recipient, Tick arrivesAt),
                               IReadOnlyList<MessageEnvelope>> ByRecipientArrival { get; }

    public IReadOnlyDictionary<MessageId, MessageEnvelope> ById { get; }

    // 只读 —— 没有 Append / Cancel / Remove
}
```

### 4.3 `EventRouter` 改写为"事实的入口 + 查询的出口"

```csharp
public sealed class EventRouter
{
    public EventRouter(SimWorld world, IRoutePlanner planner);

    /// 唯一"动作"：把一条事件写入世界状态
    ///     → SimWorld.Append(MessageIssuedFact{...})
    ///     → IRoutePlanner.Decide(...) 返回收件列表
    ///     → 但不直接写 in-flight！只写事实
    ///     → in-flight 是 SimWorld 看到事实后自动投影出来的
    public MessageId Send(SendRequest req, SimWorld ctx, CauseRef cause);

    /// 唯一"动作"：撤回 / 拦截 —— 写一条 MessageCancelledFact
    public bool Cancel(MessageId id, string reason, CauseRef cause);

    /// 查询：当前 tick 谁该收到什么 —— 直接转给 SimWorld
    public IReadOnlyList<MessageEnvelope> PullFor(AgentId agent, Tick at)
        => _world.InFlight.PullFor(agent, at);
}
```

### 4.4 派生算法 `InFlightDerivation`

```csharp
public sealed class InFlightDerivation : IDerivationRule
{
    public string Name    { get { return "in_flight_index"; } }
    public int    Version { get { return 1; } }

    public void Derive(IReadOnlyList<WorldFact> history, WorldViewBuilder into)
    {
        var index = new Dictionary<(AgentId, Tick), List<MessageEnvelope>>();
        var byId  = new Dictionary<MessageId, MessageEnvelope>();

        foreach (var fact in StableSort(history, by => x.At))
        {
            switch (fact)
            {
                case MessageIssuedFact issued:
                    var routing = /* 调用 IRoutePlanner */;
                    foreach (var r in routing.Decide(issued, /*ctx*/))
                    {
                        var env = new MessageEnvelope {
                            FactId    = issued.Id,
                            From      = issued.IssuedBy,
                            To        = r.To,
                            ArrivesAt = r.ArrivesAt,
                            Trust     = r.Trust,
                            // ... IssuedAt/Kind/Payload 从 fact 复制
                        };
                        byId[env.Id] = env;
                        Append(index, (r.To, r.ArrivesAt), env);
                    }
                    break;

                case MessageCancelledFact cancelled:
                    byId.Remove(/* envelope id for fact id */);
                    // 同时从所有 (recipient, arrival) 桶里移除
                    break;
            }
        }

        into.SetInFlight(new InFlightView(index, byId));
    }
}
```

**关键性质**：

- 派生**只读**事实流，从不写
- 同一 (worldSeed, fact 流) 必然产生同一 InFlightView
- 在途消息的"删除"由 `MessageCancelledFact` 在下次派生时过滤掉 —— **从不真正删**

### 4.5 硬约束（修订）

| 约束 | 含义 |
|---|---|
| `InFlightView` 是只读 | 没有 `Append` / `Remove` / `Cancel` 方法 |
| 写操作的唯一入口 | `SimWorld.Append(fact)` —— 包括新发、撤回、订正 |
| 重复 `MessageId` 入事实流 | `SimWorld.Append` 抛 `SimConfigurationException` |
| 不存在的 id 想取消 | 抛 `SimConfigurationException` |
| 派生是确定性 | 同一事实流 + 同一 `IRoutePlanner` 实现 → 同一 InFlightView |
| 派生可缓存 | `SimWorld.Advance()` 时清缓存 |

### 4.6 与原 `EventRouter.Append` 的兼容性

旧设计里 `EventRouter.Append(envelope)` 现在**不存在**：

```csharp
// ❌ 旧 API（已删除）
public void EventRouter.Append(MessageEnvelope envelope);

// ✅ 新 API（等价于发新事实）
public MessageId EventRouter.Send(SendRequest req, SimWorld ctx, CauseRef cause);
                  ↓
                  SimWorld.Append(MessageIssuedFact{...})
                  ↓
                  SimWorld.InFlight 自动出现新 envelope
```

`SendRequest` 里**不含** `MessageId` / `ArrivesAt` / `To` —— 这些由 `IRoutePlanner.Decide` 派生。

---

## 5. ID 生成 —— `MessageId.NewId`

```csharp
public readonly struct MessageId
{
    public readonly ulong Value;

    public static MessageId NewId(int worldSeed, Tick tick, int seq)
    {
        // 64 位：32 位 tick + 16 位 seq + 16 位 FNV-1a(worldSeed, "msg")
        // 跨世界必要，跨 tick 必要
        ulong high = (ulong)(uint)tick.Value << 32;
        ulong mid  = (ulong)(ushort)seq << 16;
        ulong low  = (ushort)((Fnv1a(worldSeed) ^ Fnv1a("msg")) & 0xFFFF);
        return new MessageId(high | mid | low);
    }
}
```

`seq` 来自 `EventRouter._seqCounter`，在同一 tick 内单调递增。**绝不**依赖 `Dictionary` 顺序 —— 见 `README.md` §硬约束 6。

---

## 6. Payload 引用 —— `PayloadRef`

事件载荷**绝不**直接持有 C# 引用。引擎不假设宿主怎么序列化。

```csharp
public readonly struct PayloadRef
{
    public readonly string   Schema;     // "rumor.v3" / "decree.v2" / "attack.v1"
    public readonly long     ContentId;  // 在宿主序列化层（JSON 段）中的索引
    public readonly int      SizeBytes;  // 用于预算检查，不解析内容
}
```

理由：
- 引擎序列化时（save / replay）只存 `Schema + ContentId + 字节大小`
- 宿主层（Nirvana.Core）负责"ContentId → JSON 字节"的查表
- 引擎测试时填一个 `StubPayloadRef{Schema="test",ContentId=0,SizeBytes=0}`

**禁止**：

```csharp
// ❌ 绝不
public sealed class MessageEnvelope {
    public object Payload { get; init; }    // 引擎不知道 payload 是什么类型
}
```

---

## 7. 取消传播 (Cancellation Propagation)

撤回 / 拦截**不是**修改 envelope 上的 `Cancelled` 字段 —— 那是 in-flight 自己的可变状态，
违反 append-only。**正确做法**是向世界史写入一条新事实。

```
t=10  EventRouter.Send(M1: 皇帝驾崩, IssuedAt=10, ArrivesAt=15)
       → SimWorld.Append(MessageIssuedFact{Id=4711, ...})
       → In-flightQueue 派生时出现 envelope #4711-A (To=A, ArrivesAt=15)

t=12  EventRouter.Cancel(M1, Cause="实际没死, 但被隐瞒了")
       → SimWorld.Append(MessageCancelledFact{RefFactId=4711, At=12, Reason=...})
       → In-flightQueue **派生失效**，下次重新派生时
          RefFactId==4711 的所有 envelope 不再出现于查询

t=15  EventRouter.PullFor(recipient)
       → envelope #4711-A 不返回（已被取消）
       → 但 InFlightView.ById 仍可查 —— 因为对应的事实（已发 + 已取消）还在
```

**好处**：审计 / replay / 因果链 UI 都能看到"为什么没到"。
**额外好处**：撤回 / 拦截本身可作为新事实参与因果链（"谁在 t=12 撤回了 4711"）。

> **字段保留 vs 删除**：`MessageEnvelope.Cancelled` 字段**不再作为运行态标志**存在。
> envelope 是不可变快照；"是否已取消"通过查 InFlightView 是否还存在该 envelope 来推断。

---

## 8. 与世界史的投影关系

```
WorldHistory (append-only 事实流)
   ├── MessageIssuedFact[]      ← EventRouter.Send 写入
   ├── MessageCancelledFact[]   ← EventRouter.Cancel 写入
   └── ... 其他事实

SimWorld (持有事实流 + 派生索引)
   ├── AgentsView         ← 派生自事实流
   ├── RelationsView     ← 派生自事实流
   └── InFlightView      ← 派生自事实流        ← 在途队列在这里！
                                       ↑
                                       │ 不是 EventRouter 的字段
                                       │ 是 SimWorld 的派生

主体的"已收件" = SimWorld.PullFor(主体, tick)
```

**在途队列属于世界，不属于消息系统。**
消息系统的职责只有两条：
1. **写** —— `EventRouter.Send / Cancel` 把事实写入 `SimWorld`
2. **问** —— `EventRouter.PullFor` 把"谁该看什么"的问题转给 `SimWorld`

它不持有任何可变状态 —— 所有"现在谁还没收到"的状态都从事实流派生。

---

## 8.5 传播示例 —— "1 fact + N envelopes"

> **设计要点：同一个事件，多个 envelope。** 事件本体只写一次；传播是其投影。
> 改 / 删事件禁止 —— 只能写新事实（撤回、订正、补充）让旧 envelope 在投影层失效。

### 8.5.1 场景

```
海市(t=100)  ──→  广市(t=101)  ──→  XX城(t=102)  ──→  新石城(t=103)
   ↑                                                              ↑
   │                                                              │
   └────── 同一事件 Fact#4711 "市场死亡" ───────────────────────┘
```

### 8.5.2 写入事实流（一次性）

```
t=100   海市发生事件
        → SimWorld.Append(MessageIssuedFact{
              Id=4711,
              Kind="market_death",
              IssuedBy=海市,
              IssuedAt=tick=100,
              Payload=PayloadRef("market_death.v1", contentId=...),
              CauseRef=Cause("""
              Why='some prior fact'
          })

        → IRoutePlanner.Decide(4711, ctx)
            返回三个 RoutedRecipient：
              { To=广市,   ArrivesAt=101, Trust=High   }
              { To=XX城,   ArrivesAt=102, Trust=Medium }
              { To=新石城, ArrivesAt=103, Trust=Low    }

        → InFlightView（SimWorld 派生）现在索引三条 envelope，都 FactId=4711
          EventRouter 本身没有"队列" —— 它只写了一条 MessageIssuedFact
```

**事实流里只有一条 `MessageIssuedFact#4711`**，但 in-flight 视图里有三个 envelope 索引它。

### 8.5.3 逐 tick 路由（被动投影）

```
t=101   SimLoop.Routing 阶段
        EventRouter.PullFor(广市, t=101)
          → Envelope#A (FactId=4711, ArrivesAt=101)
        广市的 PerceptionView 看到它（Fact#4711.High 信任度版本）

t=102   EventRouter.PullFor(XX城, t=102)
          → Envelope#B (FactId=4711, ArrivesAt=102)
        XX城 PerceptionView 看到（Medium 版本 —— 已是"传闻"，Trust 衰减）

t=103   EventRouter.PullFor(新石城, t=103)
          → Envelope#C (FactId=4711, ArrivesAt=103)
        新石城 PerceptionView 看到（Low 版本 —— "听说有这么回事"）
```

**关键观察**：

| 维度 | 体现 |
|---|---|
| 抵达时间不同 | Envelope#A/B/C 的 `ArrivesAt` 分别是 101/102/103 |
| 同一事件本体 | 三个 envelope 都 `FactId=4711` |
| 信任度可不同 | 路由层每个 recipient 拿自己的 Trust —— 在 envelope 上 |
| 回放确定性 | 同一 (worldSeed, factId) 必然得到同样的路由决策 |

> **补充**：上述是"被动传播" —— 路由层自动展开。下面 §8.5.4 是"主动传播" —— 主体读了事件后主动转发。两者的 FactId 都指向同一事件本体。

### 8.5.4 衍生类中转传播（广市主动传信）

```
t=102   广市的某个主体 A1 读完市场死亡的消息，决定告知盟友 XX城：
        → ResolvedAction: SendMessageAction{
              To=XX城,
              FactRef=4711,           ← 引用同一事实！
              Trust=Medium            ← 中转信任度低
            }
        IImpactResolver 看到 FactRef → 重新从 SimWorld 读出 Fact#4711
        → EventRouter.Send(...) 内部写一条新的 MessageIssuedFact{ RefFactId=4711, To=XX城, ... }
        → InFlightView 自动派生 Envelope#D (FactId=4711, To=XX城, ArrivesAt=104)
```

> **中转 = 把已有 fact 转发给新 recipient**，不是创建新事件。
> XX城 在 t=104 会**收到两条**：自己写的 Envelope#B（从海市传来，Medium），
> 和 Envelope#D（从广市主动传来，Medium）—— `IPerceptionInterpreter` 决定主体是
> 把它们合并为"一条事件",还是看成两条互相佐证。

### 8.5.5 撤回（写新事实，不删旧事实）

```
t=200   朝廷正式否认海市市场死亡（或者市场重新开张）
        → SimWorld.Append(MessageCancelledFact{
              RefFactId=4711,
              Reason="officially_dispelled",
              At=200
          })
        → InFlightView（SimWorld 的派生）在每次查询时根据事实流重算投影：
            所有 FactId==4711 的 envelope 自动不出现在 PullFor 里
        → WorldHistory 上现在有两条事实：
            ① MessageIssuedFact#4711   "t=100 海市发生市场死亡"
            ② MessageCancelledFact     "t=200 朝廷否认此事"
          两者都不会被删除；事件UI/因果链全可追溯。
```

### 8.5.6 订正（也是新事实，不是改旧事实）

```
t=300   朝廷发布更正："市场没死，只是关张三天"
        → SimWorld.Append(MessageIssuedFact{
              Id=4712,                     ← 新 FactId
              Kind="market_death_correction",
              PayloadRef=PayloadRef("correction.v1"),
              CauseRef=Cause.From(fact#4711)   ← 因果指向旧事实
          })
        → 投递给所有原先收到 Fact#4711 的主体
        → UI 因果图会显示两条并联：原始事件 + 订正事件，都可被点击查看
```

### 8.5.7 语义速查

| 术语 | 是什么 | 何时创建 / 谁持有 |
|---|---|---|
| **事件本体** | 一条 `WorldFact`（`MessageIssuedFact#4711`） | `EventRouter.Send` → `SimWorld.Append` |
| **在途消息** | `MessageEnvelope`，指向某个 FactId | `SimWorld.InFlightView` 派生（**不属于** EventRouter） |
| **已送达消息** | `MessageEnvelope`，已被某次 `PullFor` 取走 | 在 `PerceptionView` 持有 |
| **撤回** | 一条新的 `MessageCancelledFact` | 任何主体决议 / 系统触发 |
| **订正** | 一条新的 `MessageIssuedFact`（带 `CauseRef` 指向旧事实） | 任何主体决议 / 系统触发 |
| **中转传播** | `ResolvedAction` 携带 `FactRef` 复用旧事实 | 主体决策 |

> **铁律**：改事件 / 删事件 —— 一律视为违反 append-only。只能"写新事实改未来"。

---

## 9. 与决策系统的衔接

决策阶段之前必须先做路由 + 投递：

```
EventRouter.PullFor(主体, tick)        → 在途消息
IPerceptionInterpreter.Interpret(主体,…,ctx)  → 主体看到的视图
IDecisionDriver.Choose(主体, 视图)         → 决议 (含 Send / Apply)
IImpactResolver.Resolve(决议, ctx)         → 影响 (含新事件)
EventRouter.Submit(新事件)                → 回灌到世界史
```

详见 [`05-sim-loop.md`](./05-sim-loop.md)。

---

## 10. 测试要点

| 测试 | 断言 |
|---|---|
| 重复 `MessageId` 入事实流 | `SimWorld.Append` 抛 `SimConfigurationException` |
| `PullFor` 在 tick 边界 | 只返回 `ArrivesAt == tick` 的 |
| 撤回后可追溯 | `SimWorld.History` 仍含 `MessageIssuedFact` + `MessageCancelledFact`；`InFlightView` 中 envelope 已消失 |
| `Cancel` 一个不存在 FactId | 抛 `SimConfigurationException` |
| 路由注入替换 | `StubRouter` 完全可控 |
| 稳定排序 | 同 tick 多条消息按 `(tick, seq)` 序返回 |
| PayloadRef 不解析 | 引擎代码中不能有 `Payload.GetType()` |
| 派生确定性 | 同一事实流 + 同一 `IRoutePlanner` → 同一 `InFlightView` |

---

## 11. 待澄清问题

1. `MessageKind` 是引擎侧枚举还是宿主字符串？建议：**字符串 Schema**（与 `PayloadRef.Schema` 对齐）。
2. 是否需要"广播"原语？建议：**支持**，但实现走"路由层展开为多个 recipients"，不引入独立 API。
3. 同主体给自己的消息是否走同一路径？建议：**是**，但 `From == To` 也要经 `PullFor`，延迟可设 0。
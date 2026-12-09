# 02 · 事件 / 消息系统 (EventRouter)

> 让"在途"事件按规则到达目标主体；记录消息即记录事实。

**决策锚点**：[ADR-0009 · 事件 / 消息系统](./adr-0009-event-message-system.md)（已接受）

---

## 1. 目的与边界

事件 / 消息系统回答三个问题：

1. **谁发给谁？** —— 路由决策（注入式）
2. **什么时候到？** —— 时间模型（延迟 / 拦截 / 撤回的语义）
3. **到时主体看见了什么？** —— 投递投影（不复制世界史）

它**不**回答：
- 这条消息对世界有什么影响 → 那是 `IImpactResolver`
- 收到消息后主体怎么做 → 那是 `IAiDriver`
- 世界状态具体怎么存 → 那是 `SimWorld`

---

## 2. 消息本体 `MessageEnvelope`

`MessageEnvelope` 是**不可变的派生值对象**：它由 `EventRouter.Send` 在发送时构造，
随后只被 `InFlightQueue` 索引 —— 之后不再变化，因为它只是世界事实的一个视图。
"它是否被取消"不再通过 envelope 上的字段表达，
而是通过 `SimWorld.IsCancelled(id)` 在取件时推断。

```csharp
// MessageEnvelope.cs · 实际声明（逐字对应）
public sealed class MessageEnvelope
{
    public MessageId  Id        { get; private set; }
    public int        From      { get; private set; }   // 发件主体（内部触发可为 0）
    public int        To        { get; internal set; }  // 收件主体
    public string     Kind      { get; private set; }   // "decree" / "rumor" / "attack" / "envoy"
    public PayloadRef Payload   { get; private set; }
    public int        IssuedAt  { get; private set; }   // 发出 tick
    public int        ArrivesAt { get; internal set; }  // 预计到达 tick（路由阶段计算）
    public TrustLevel Trust     { get; internal set; }  // 该收件对此消息的初始可信度
    public CauseRef   Cause     { get; private set; }   // 哪条事实导致它被发出去
    // ⚠ 没有 FactId 字段 —— 见下方不变量
    // ⚠ 没有 Cancelled 字段 —— 取消是另一条 MessageCancelledFact
}
```

> ⚠️ **`FactId` 属性不存在。** 早期草案在 envelope 上挂了 `FactId FactId`，
> 并列了"`FactId` 必有"这条不变量。实际实现的语义是**反过来的**：
> `EventRouter.Send` 为**每个收件人**写一条独立的 `MessageIssuedFact`
> （`MessageIssuedFact(factId, issuedAt, cause, id, from, to, arrivesAt)`），
> 而 envelope 只持有 `MessageId` + `CauseRef`。要回溯到世界事实，走 `CauseRef`；
> 要找"这条消息的全部事实副本"，走 `MessageId`。

**关键不变量**

| 不变量 | 含义 |
|---|---|
| `Id` 全局唯一 | 由 `MessageId.NewId(worldSeed, issuedAt, seq)` 派生 —— 见 §5 |
| 每个收件人一份 envelope | `EventRouter.Send` 对 `IRoutePlanner.Decide` 的每个返回项建一份独立副本 |
| `IssuedAt <= ArrivesAt` | 构造函数即校验，越界抛 `SimConfigurationException` |
| 不可变 | envelope 一旦构造不可改；取消不修改 envelope，只在取件时按 `SimWorld.IsCancelled(id)` 过滤 |
| `Payload` 是 `PayloadRef`，不是裸对象 | 见 §6 |
| `Kind` 是 `string` 不是枚举 | 引擎不认消息种类；`null` 抛 `ArgumentNullException` |

> **字段保留 vs 删除（重要决策记录）**：早期设计在 `MessageEnvelope` 上有 `Cancelled` 字段。
> 因 append-only 铁律与"envelope 不可变"原则，已删除该字段。
> 语义保留方式：取消 = 写一条 `MessageCancelledFact`，`InFlightQueue.Pull` 时按
> `SimWorld.IsCancelled(id)` 过滤。见 §7 与 ADR-0009。

---

## 3. 路由判定 —— 注入式 `IRoutePlanner`

> **命名留痕（实施中修正的命名冲突）**：本契约初版名为 `IMessageRouting`，
> 但引擎**已有同名契约**（`MessageDelivery.cs:265`）—— 那是**渠道选择**接口
> （`ChannelFor(OccurredEvent, string listenerId, ListenerTier tier)`）。
> 两者语义正交（选路 vs 选收件人），但同名会造成严重混淆。
> 故本设计改名 **`IRoutePlanner`**，既有 `IMessageRouting` 未受任何影响。

引擎**不**写任何"怎么投递给谁"的规则。它向调用方问：

```csharp
public interface IRoutePlanner
{
    /// 给定一条"待发消息"的试探信封，返回一组 (收件主体, 预计到达 tick, 初始可信度)。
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

- 同一条"皇帝驾崩"消息，在某款游戏里可能需要 5 tick 才能到达属地，在另一款里可能是即时同步
- 注入到引擎外后，引擎测试可以塞一个固定收件人的 `IRoutePlanner` 替身，确定性回放

### 3.2 `Pull` vs 推送模型

引擎采用"主体拉取"模型（pull-based）而不是"路由推送"（push-based）：

- **优势**：决策阶段才能看到"消息"，感知阶段自动只看到"已到"的消息
- **优势**：路由表与决策表天然解耦 —— 同一条消息可以"先到但还没看"
- **代价**：路由系统必须能高效列出"某主体在 tick T 的在途消息"（`InFlightQueue` 用
  `SortedDictionary<(recipient, arrivesAt, msgId)>` 主索引承担）

### 3.3 撤回 / 拦截 / 失败的语义

```
撤回   = EventRouter.Cancel(id, reason, cause)   // 写一条 MessageCancelledFact
拦截   = 同上（同一类型，cause 不同）
失败   = 投递后 IImpactResolver 算出失败 → 写新事实
```

**绝不删除**通过 `Send` 写入的原始事件 —— 那属于 append-only 世界史。

---

## 4. 在途队列 (In-Flight Queue) —— 世界状态的投影

### 4.1 它不属于消息系统的判定逻辑

> **设计要点：`InFlightQueue` 只是世界事实的一个派生索引，不是裁决来源。**
> 它做的是三件事：按 `(recipient, arrivesAt)` 建索引、`Pull` 时按
> `SimWorld.IsCancelled(id)` 过滤、给 `IRoutePlanner.PullFor` 提供默认实现。
> **收件人怎么定、什么渠道、什么延迟** —— 引擎一概不写，全部走接缝。

理由：

| 队列变成裁决来源的后果 | 队列只做索引投影的后果 |
|---|---|
| 在途消息有"引擎内存"和"世界事实"两份真相 | 在途消息 = 世界事实的索引视图（与 `WorldView` 同地位） |
| `EventRouter.Cancel` 要在两边同步 | `Cancel` 就是写一条 `MessageCancelledFact`，`Pull` 时自动过滤 |
| 重启 sim 会丢失在途 | sim 可以从世界史**重放**出在途（确定性） |
| 第三方工具想看"现在谁还没收到"必须穿透消息系统 | 第三方只看 `SimWorld.History`，看到的就是全部真相 |

### 4.2 `InFlightQueue` 的位置

```csharp
// MessageRouting.cs · 实际声明
public sealed class InFlightQueue : IRoutePlanner
{
    public InFlightQueue(SimWorld world);

    public int Count                 { get; }   // 在途副本总数（一条消息投 N 人 = N 份）
    public int DistinctMessageCount  { get; }   // 去重后的消息条数（投 N 人 = 1 条）

    public void Append(MessageEnvelope envelope);                    // 唯一入队入口
    public IReadOnlyList<MessageEnvelope> Pull(int recipient, int at);
    public bool TryGet(MessageId id, out MessageEnvelope envelope);
    public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view);

    // 只读查询为主；Append 是唯一写口，且**不删**任何东西
}
```

> ⚠️ **它不是 `SimWorld` 的成员。** 早期草案写的是
> `SimWorld.InFlight` 属性 + `SimWorld.PullFor(agent, tick)` + 一个只读的 `InFlightView` 类 ——
> **三者都不存在**。`SimWorld` 只有 `Append` / `NextFactId` / `View` / `IsCancelled` 等
> 世界真相相关的成员；在途索引是一个**独立注入**的对象，
> 装配时构造并同时交给 `EventRouter` 与需要查询的调用方。
>
> 唯一性约束在 `Append`：同一 `(MessageId, RecipientId)` 重复入队 ⇒
> 抛 `SimConfigurationException`。

### 4.3 `EventRouter` = "事实的写入口 + 在途的取件口"

```csharp
// EventRouter.cs · 实际声明
public sealed class EventRouter
{
    public EventRouter(SimWorld world, InFlightQueue inFlight,
                       IRoutePlanner planner, int worldSeed);

    public InFlightQueue InFlight { get; }
    public int SentThisTick { get; }
    public void BeginTick(int tick);          // tick 切换时重置 seq（与 world.CurrentTick 不符即抛错）

    /// 唯一的写动作：发一条消息
    ///   1. MessageId.NewId(worldSeed, issuedAt, _msgSeq++)
    ///   2. IRoutePlanner.Decide(probeEnvelope, world.View) → 收件列表
    ///      · 空列表 ⇒ SimConfigurationException（不静默）
    ///      · 重复收件人 ⇒ SimConfigurationException
    ///      · ArrivesAt < IssuedAt ⇒ SimConfigurationException
    ///   3. 按 (to asc, arrivesAt asc, trust asc) 稳定排序（不依赖调用方返回顺序）
    ///   4. 每个收件人：建 envelope → SimWorld.Append(MessageIssuedFact) → InFlightQueue.Append
    public IReadOnlyList<MessageEnvelope> Send(
        int from, string kind, PayloadRef payload, TrustLevel trust, CauseRef cause);

    /// 唯一的撤回动作 —— 写一条 MessageCancelledFact
    ///   · id 不在途 ⇒ SimConfigurationException
    ///   · 已取消过  ⇒ SimConfigurationException（不静默）
    public void Cancel(MessageId id, string reason, CauseRef cause);

    /// 取件：本 tick 该主体应收到的消息（稳定排序）
    public IReadOnlyList<MessageEnvelope> Deliver(int recipient, int at);
}
```

> ⚠️ `Send` **不接收 `SendRequest` 对象，也不返回单个 `MessageId`** ——
> 一条消息对 N 个收件人生成 N 份 envelope，所以返回 `IReadOnlyList<MessageEnvelope>`。
> `SendRequest` 这个类型不存在。
> 取件方法叫 **`Deliver`**，不是 `PullFor` —— `PullFor` 是 `IRoutePlanner` 上的另一个成员。

### 4.4 在途索引的维护 —— `InFlightQueue`

**不存在 `InFlightDerivation` 这类"派生规则"类**（`IDerivationRule` / `WorldViewBuilder`
在本仓库也不存在）。实际做法是**增量维护**而非每次重算：

```
EventRouter.Send(from, kind, payload, trust, cause):
   id = MessageId.NewId(worldSeed, issuedAt, _msgSeq++)
   probe = new MessageEnvelope(id, from, kind, payload, issuedAt, issuedAt, trust, cause)
   recipients = planner.Decide(probe, world.View)
   sort recipients by (to, arrivesAt, trust)        // 稳定排序，不依赖调用方返回序
   foreach r in recipients:
       env = new MessageEnvelope(id, from, kind, payload, issuedAt, r.ArrivesAt, r.Trust, cause) { To = r.To }
       factId = world.NextFactId()
       world.Append(new MessageIssuedFact(factId, issuedAt, cause, id, from, r.To, r.ArrivesAt))
       inFlight.Append(env)

EventRouter.Cancel(id, reason, cause):
   if !inFlight.TryGet(id, out _)  ⇒ throw SimConfigurationException
   if world.IsCancelled(id)        ⇒ throw SimConfigurationException
   world.Append(new MessageCancelledFact(world.NextFactId(), world.CurrentTick, cause, id, reason))
   // 注意：envelope 本身**不动**，inFlight 里也**不删**

InFlightQueue.pull(recipient, at):                      ← PERF-ROUTING-03-R1 起（Rust 为主）
   主索引 BTreeMap<(recipient, arrivesAt, messageId)> 有界区间查询:
     range((recipient, i32::MIN, 0) ..= (recipient, at, MessageId::MAX))   ← 只访问该收件人已到期记录, O(log N + 命中数)
   过滤 world.is_cancelled(env.id)                        ← 取消在这里生效
   过滤 delivered_copies.contains((env.id, env.to))       ← 已投过不在这里重投（元组键, 无位打包）
   按 (recipient, arrivesAt, messageId) 序返回

EventRouter.Deliver(recipient, at):                     ← 先记账再交付
   due = inFlight.Pull(recipient, at)
   foreach env in due: inFlight.RecordDelivered(env)     ← 记账在交付之前
   return due
```

**关键性质**：

- 索引写操作**只有** `Append` 一个 —— 没有 `Remove` / `Cancel`
- 取消的 envelope **仍留在索引里**，只是 `Pull` 时被过滤 —— **从不真正删**
- **投递至多一次** —— 台账键 = `(MessageId, RecipientId)`
- 同一 `(worldSeed, fact 流, IRoutePlanner 实现)` 必然产生同一批 envelope 与同一投递序列

> **投递台账（2026-XX 补）**：`Pull` 曾只按 `ArrivesAt <= at` 过滤、不记录"这份副本送过了没有"，
> 于是每 tick 调一次 `Deliver` 就会把该收件人**历史上所有已到期的消息全量重投**。
> 后果是主体把旧报告当成刚收到的（据点被反复刷新成"现在"），情报永远不过期。
> 另一条管道（`MessageBus` + `WorldHistory.DueMessages`）一直有台账，其注释也点名过这个死循环；
> 本管道当时漏了。现已对齐：`InFlightQueue._deliveredCopies`（内存，与 `_byCopies` 同键域）。
>
> **为什么键必须是 `(MessageId, RecipientId)`**：`EventRouter.Send` 给每个收件人建一份独立信封，
> 但它们**共用同一个 `MessageId`**。只按 `MessageId` 记账的话，一条消息只有 id 最小的
> 那个收件人拿得到，其余收件人永远收不到。
>
> **为什么台账只在内存**：投递是**过程**不是**事实**，不进 append-only 世界史 ——
> 这与管道 A 的 `WorldHistory._deliveredKeys` 一致（同为内存台账）。
>
> **为什么先记账再交付**：反序（先回调、后记账）且回调中途抛错时，重跑会把同一份副本
> 再交一次，主体就重复感知了。「至多一次」是可复现性的前提，不是优化。

> **索引与台账键形(2026-12-10,PERF-ROUTING-03-R1 起)**:主索引与台账弃用手工
> u64 位打包,改复合元组键 —— 主索引 `(recipient, arrivesAt, messageId)`
> (BTreeMap,Pull 走有界区间查询而非全扫),副本键/台账键 `(MessageId, RecipientId)`。
> 旧打包键有三处截断碰撞:recipient 截 u16(-1↔65535、1↔65537)、arrivesAt 截 u16
> (≥65536 回绕未到先达)、MessageId 只保留低 48/16 位(同 seed 同 seq 同收件人、
> tick 相差 65536 的两条消息塌缩,第二条被误判重复丢弃)。详见
> `verify/routing-bench/RESULTS.md` 与 `rust/sim/tests/routing_index.rs` 回归用例。
>
> **⚠ 破坏性 API 变更(有意)**:`InFlightQueue::get_delivered_copy_keys()` 的返回类型
> 由 `HashSet<u64>`(位打包整数键)改为 `HashSet<(MessageId, i32)>`(元组键)。
> 仓库内无调用方;若仓外有旧调用方,迁移方式 = 把整数键 `k` 的解码
> (`recipient = (k >> 48) as u16 as i32`、`id = k & 0xFFFF_FFFF_FFFF`)替换为直接使用
> 元组的 `(id, recipient)` 两个字段 —— 截断域内的旧键与新元组一一对应,域外
> (越界 recipient / 高位 id)旧键本身有碰撞,没有等价迁移,应改用新键。
> 该变更有意随 0.1.0 未发布周期落地(0.x 阶段,semver 允许);C# 镜像已
> archived,不再提供对应迁移。

### 4.5 硬约束

| 约束 | 含义 |
|---|---|
| 索引**只增不删** | `InFlightQueue` 只有 `Append`，没有 `Remove` / `Cancel` |
| 写事实的唯一入口 | `SimWorld.Append(fact)` —— 包括新发、撤回、订正 |
| 重复 `(MessageId, RecipientId)` 入队 | `InFlightQueue.Append` 抛 `SimConfigurationException` |
| 路由返回空收件人 | `EventRouter.Send` 抛 `SimConfigurationException`（不静默） |
| 路由返回 `ArrivesAt < IssuedAt` | 抛 `SimConfigurationException` |
| 取消不存在的 id | 抛 `SimConfigurationException` |
| 取消已取消的 id | 抛 `SimConfigurationException` |
| **投递至多一次** | 台账键 = `(MessageId, RecipientId)`；`Deliver` 先记账再交付 |
| 取件是确定性的 | 同一在途集合 + 同一取消集 + 同一台账 → 同一投递序列 |

### 4.6 与旧 `EventRouter.Append(envelope)` 的关系

旧设计里"直接塞一个 envelope 进队列"的 `EventRouter.Append` **不存在**。
真实路径只有一条 —— 发事实 + 建 envelope 是一体的：

```csharp
// ❌ 旧 API（不存在）
public void EventRouter.Append(MessageEnvelope envelope);

// ✅ 真实 API（发消息 = 问路由 + 写事实 + 入在途）
public IReadOnlyList<MessageEnvelope> EventRouter.Send(
    int from, string kind, PayloadRef payload, TrustLevel trust, CauseRef cause);
        ↓ MessageId.NewId(worldSeed, issuedAt, _msgSeq++)
        ↓ IRoutePlanner.Decide(probe, world.View) 决定 To / ArrivesAt / Trust
        ↓ SimWorld.Append(MessageIssuedFact)  —— 每个收件人一条
        ↓ InFlightQueue.Append(envelope)        —— 每个收件人一份
```

`Send` 的入参里**没有** `MessageId` / `ArrivesAt` / `To` —— 前者由引擎派生，
后两者由 `IRoutePlanner.Decide` 裁决。

---

## 5. ID 生成 —— `MessageId.NewId`

```csharp
public readonly struct MessageId
{
    public readonly ulong Value;

    public static MessageId NewId(int worldSeed, Tick tick, int seq)
    {
        // 64 位：32 位 tick + 16 位 seq + 16 位 FNV-1a16(worldSeed, "msg")
        // 跨世界必要，跨 tick 必要
        ulong high = unchecked((ulong)(uint)tick) << 32;
        ulong mid  = (ulong)(ushort)seq << 16;
        ulong low  = unchecked((ushort)Fnv1a16(worldSeed, "msg"));
        return new MessageId(high | mid | low);
    }
}
```

> ⚠️ 三个入参都是 **`int`**（`worldSeed, tick, seq`）—— 引擎里没有 `Tick` 结构体。
> `seq` 越界（< 0 或 > 65535）即抛 `SimConfigurationException`。

`seq` 来自 `EventRouter._msgSeq`，在同一 tick 内单调递增，由 `EventRouter.BeginTick` 每 tick 重置。**绝不**依赖 `Dictionary` 顺序 —— 见 `README.md` §硬约束 6。

---

## 6. Payload 引用 —— `PayloadRef`

事件载荷**绝不**直接持有 C# 引用。引擎不假设调用方怎么序列化。

```csharp
public readonly struct PayloadRef
{
    public readonly string   Schema;     // "rumor.v3" / "decree.v2" / "attack.v1"
    public readonly long     ContentId;  // 在调用方序列化层（JSON 段）中的索引
    public readonly int      SizeBytes;  // 用于预算检查，不解析内容
}
```

理由：
- 引擎序列化时（save / replay）只存 `Schema + ContentId + 字节大小`
- 调用方层负责"ContentId → JSON 字节"的查表
- 引擎测试时可直接填 `new PayloadRef("test", 0, 0)`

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
t=10  EventRouter.Send(from, "emperor_death", payload, TrustLevel.High, cause)
       → MessageId #M1（三个收件人各一份 envelope，共 3 条 MessageIssuedFact）
       → 每个收件人：SimWorld.Append(MessageIssuedFact) + InFlightQueue.Append(envelope)

t=12  EventRouter.Cancel(#M1, "实际没死, 但被隐瞒了", cause)
       → SimWorld.Append(MessageCancelledFact{Ref=#M1, At=12, Reason=...})
       → **envelope 不动，InFlightQueue 不删**
       → 之后每次 Pull 都会看到 world.IsCancelled(#M1) == true 而过滤掉

t=15  EventRouter.Deliver(recipient, 15)
       → envelope 不返回（已被取消）
       → 但 InFlightQueue.TryGet(#M1, out env) 仍能查到 —— 事实（已发 + 已取消）都在
```

**好处**：审计 / replay / 因果链 UI 都能看到"为什么没到"。
**额外好处**：撤回 / 拦截本身可作为新事实参与因果链（"谁在 t=12 撤回了 #M1"）。

> **`MessageEnvelope.Cancelled` 字段不存在。** envelope 是不可变快照；
> "是否已取消"通过 `SimWorld.IsCancelled(env.Id)` 推断 —— 该判断发生在 `Pull` 里，不在 envelope 上。

---

## 8. 与世界史的投影关系

```
SimWorld.History (append-only 事实流)
   ├── MessageIssuedFact[]      ← EventRouter.Send 为每个收件人各写一条
   ├── MessageCancelledFact[]   ← EventRouter.Cancel 写入（引用 MessageId，不是 FactId）
   └── ... 其他事实

SimWorld
   ├── WorldView.At / Relation / AgentField   ← 从事实流派生
   └── IsCancelled(MessageId)                 ← 从事实流派生的取消集合

InFlightQueue（独立注入对象，索引在途 envelope）
   ↑ 由 EventRouter.Send / Cancel 维护
   ↑ 取件由 EventRouter.Deliver → InFlightQueue.Pull 完成

主体的"本 tick 收件" = EventRouter.Deliver(主体, tick)
```

**在途索引是投影，裁决权在接缝。**
消息系统的职责只有两条：
1. **写** —— `EventRouter.Send / Cancel` 把事实写入 `SimWorld`
2. **问** —— `EventRouter.Deliver` 从 `InFlightQueue` 取该主体本 tick 的 envelope

它不持有任何"该不该到"的判定 —— 收件人与渠道都在注入的接缝里。

---

## 8.5 传播示例 —— "1 次 Send + N 份 envelope"

> **设计要点：一次 `Send`，N 份 envelope。** 改 / 删事件禁止 —— 只能写新事实
> （撤回、订正、补充）让旧 envelope 在取件时被过滤。

> ⚠️ **早期草案写的是"1 fact + N envelopes"**（三个 envelope 共享一个 `FactId`）。
> 实际实现是**每个收件人一条 `MessageIssuedFact`** ——
> 因为 `MessageIssuedFact` 的 ctor 就带 `To` 与 `ArrivesAt`，一个收件人一条事实才说得通。
> `envelope.FactId` 这个属性**不存在**（见 §2）。

### 8.5.1 场景

```
海市(t=100)  ──→  广市(t=101)  ──→  XX城(t=102)  ──→  新石城(t=103)
   ↑                                                              ↑
   │                                                              │
   └────── 同一次 Send #M1 "市场死亡" ───────────────────────┘
```

### 8.5.2 一次写入，三个收件人

```
t=100   海市发生事件，调用方执行：
        EventRouter.Send(from=海市, "market_death",
                         PayloadRef("market_death.v1", contentId=...),
                         TrustLevel.High, cause)

        → MessageId #M1 = MessageId.NewId(worldSeed, 100, seq)

        → IRoutePlanner.Decide(probeEnvelope, world.View)
             返回三个 RoutedRecipient：
               { To=广市,   ArrivesAt=101, Trust=High   }
               { To=XX城,   ArrivesAt=102, Trust=Medium }
               { To=新石城, ArrivesAt=103, Trust=Low    }

        → 引擎按 (to asc, arrivesAt asc, trust asc) 稳定排序，不依赖调用方返回序

        → 对**每个**收件人：
             SimWorld.Append(MessageIssuedFact{ id=NextFactId(), at=100, cause,
                                                messageId=#M1, from=海市, to=r.To,
                                                arrivesAt=r.ArrivesAt })
             InFlightQueue.Append(new MessageEnvelope(#M1, 海市, "market_death",
                                                     payload, 100, r.ArrivesAt, r.Trust, cause) { To = r.To })

        → 事实流里因此有 **3 条 MessageIssuedFact**（同一个 MessageId #M1，三个不同 FactId）
          在途索引里有 **3 份 envelope**（同 MessageId，不同 To / ArrivesAt / Trust）
```

### 8.5.3 逐 tick 取件

```
t=101   SimLoop 阶段① RunRouting
        EventRouter.Deliver(广市, 101)
          → Envelope#A (Id=#M1, To=广市, ArrivesAt=101, Trust=High)
        广市的 PerceptionView 只拿到发件人 id 与数量 —— 消息本体在 payload 里

t=102   EventRouter.Deliver(XX城, 102)
          → Envelope#B (Id=#M1, To=XX城, ArrivesAt=102, Trust=Medium)
        XX城 看到的是 Medium 版本的同一件事 —— Trust 衰减发生在路由层

t=103   EventRouter.Deliver(新石城, 103)
          → Envelope#C (Id=#M1, To=新石城, ArrivesAt=103, Trust=Low)
        新石城 看到 Low 版本 —— "听说有这么回事"
```

**关键观察**：

| 维度 | 体现 |
|---|---|
| 抵达时间不同 | 三份 envelope 的 `ArrivesAt` 分别是 101/102/103 |
| 同一消息本体 | 三份 envelope 共享 `MessageId` `#M1`，但各有自己的 `FactId` |
| 信任度可不同 | 路由层每个 recipient 拿自己的 `Trust` —— 落在 envelope 上 |
| 回放确定性 | 同一 `(worldSeed, fact 流)` + 同一 `IRoutePlanner` ⇒ 同一批 envelope |

> **补充**：上述是"被动传播" —— 路由层自动展开。下面 §8.5.4 是"主动传播" —— 主体读了消息后主动转发。
> 两者的 envelope 共享**新的** `MessageId`；若要指向同一事件本体，靠 `CauseRef` 回溯。

### 8.5.4 衍生类中转传播（广市主动传信）

```
t=102   广市的某个主体读完市场死亡的消息，决定告知盟友 XX城：
        → ResolvedAction{ Schema="...", Payload="{ ... }" }     // Schema/Payload 字符串由调用方定
        IImpactResolver 看到载荷 → 决定用哪个 TrustLevel 再发一次
        → EventRouter.Send(广市, kind, payload, TrustLevel.Medium, cause)
             内部产生**新的 MessageId #M2** 与新的 MessageIssuedFact
        → InFlightQueue 里出现 Envelope#D (#M2, To=XX城, ArrivesAt=104)
```

> **中转 = 用新 `MessageId` 重发**，不是复用旧 id。envelope 上没有 `FactRef` 字段；
> 若调用方需要"引用同一事件本体"，把它写进 `Payload`，或用 `CauseRef` 指向原事实。
> XX城 在 t=104 会**收到两条**：#B（从海市传来，Medium）与 #D（从广市转来，Medium）——
> 至于主体把它们看成"一条事件"还是"两条互相佐证"，由调用方在决策层决定，引擎不合并。

### 8.5.5 撤回（写新事实，不删旧事实）

```
t=200   朝廷正式否认海市市场死亡（或者市场重新开张）
        → EventRouter.Cancel(#M1, "officially_dispelled", cause)
        → SimWorld.Append(MessageCancelledFact{
              id=NextFactId(), at=200, cause,
              messageId=#M1, reason="officially_dispelled"
          })
        → 从此 SimWorld.IsCancelled(#M1) == true
        → InFlightQueue **不删任何 envelope**；取件时按 IsCancelled 过滤，
          #A / #B / #C 都不再出现在 EventRouter.Deliver 的结果里
        → 事实上现在有四类事实：3 条 MessageIssuedFact(#M1) + 1 条 MessageCancelledFact(#M1)
          都不会被删除；事件 UI / 因果链全可追溯。
```

### 8.5.6 订正（也是新事实，不是改旧事实）

```
t=300   朝廷发布更正："市场没死，只是关张三天"
        → EventRouter.Send(from=朝廷, "market_death_correction",
                           PayloadRef("correction.v1", contentId=...),
                           TrustLevel.High,
                           CauseRef.FromFact(<原 MessageIssuedFact 的 FactId>))
             ← 新 MessageId、新 MessageIssuedFact，因果指向旧事实
        → 投递给所有原先收到 #M1 的主体
        → UI 因果图会显示两条并联：原始事件 + 订正事件，都可被点击查看
```

### 8.5.7 语义速查

| 术语 | 是什么 | 何时创建 / 谁持有 |
|---|---|---|
| **事件本体** | 一条 `WorldFact`（`MessageIssuedFact#4711`） | `EventRouter.Send` → `SimWorld.Append` |
| **在途消息** | `MessageEnvelope`（由 `InFlightQueue` 索引，不属于 `EventRouter` 内部状态） | `EventRouter.Send` 建，`InFlightQueue.Append` 索引 |
| **已送达消息** | `EventRouter.Deliver` 返回的 envelope 子集 | `SimLoop.RunRouting` 持有，喂给 `RunPerception` |
| **撤回** | 一条新的 `MessageCancelledFact` | 任何主体决议 / 系统触发 |
| **订正** | 一条新的 `MessageIssuedFact`（带 `CauseRef` 指向旧事实） | 任何主体决议 / 系统触发 |
| **中转传播** | 一次新的 `EventRouter.Send`（新 `MessageId`，`CauseRef` 指向旧事实） | 主体决策 → `IImpactResolver` |

> **铁律**：改事件 / 删事件 —— 一律视为违反 append-only。只能"写新事实改未来"。

---

## 9. 与决策系统的衔接

决策阶段之前必须先做路由 + 投递：

```
EventRouter.Deliver(主体, at)                  → 本 tick 投递给该主体的 envelope
IPerceptionViewCache.GetOrBuild(id, at, hash, build)  → 主体看到的视图
IAiDriver.DecideAsync(view, ct)               → ResolvedAction
ImpactPipeline: IActionTranslator.Translate → ITargetLookup.Get → IImpactResolver.ApplyImpact
SimWorld.Append(ActionResolvedFact / StateChangedFact)
EventRouter.Send(...)                          → 写入新的 MessageIssuedFact
```

详见 [`05-sim-loop.md`](./05-sim-loop.md)。

---

## 10. 测试要点

| 测试 | 断言 |
|---|---|
| `Deliver` 在 tick 边界 | 只返回 `ArrivesAt == at` 的 |
| 撤回后可追溯 | `SimWorld.History` 仍含 `MessageIssuedFact` + `MessageCancelledFact`；`Deliver` 不再返回该 envelope，但 `InFlightQueue.TryGet` 仍查得到 |
| `Cancel` 一个不存在的 `MessageId` | 抛 `SimConfigurationException` |
| `Cancel` 已取消的 `MessageId` | 抛 `SimConfigurationException` |
| 路由返回空收件人 | `Send` 抛 `SimConfigurationException`（不静默） |
| 路由返回重复收件人 | `Send` 抛 `SimConfigurationException` |
| 路由返回 `ArrivesAt < IssuedAt` | `Send` 抛 `SimConfigurationException` |
| 同一 `(MessageId, To)` 重复入队 | `InFlightQueue.Append` 抛 `SimConfigurationException` |
| `BeginTick` tick 不符 | `EventRouter.BeginTick` 抛 `SimConfigurationException` |
| 路由注入替换 | 测试自写 `IRoutePlanner` 替身，完全可控 |
| 稳定排序 | 收件人按 `(to, arrivesAt, trust)` 排序后再处理，不依赖调用方返回序 |
| PayloadRef 不解析 | 引擎代码中不能有 `Payload.GetType()` |
| 确定性 | 同一 `(worldSeed, 事实流)` + 同一 `IRoutePlanner` ⇒ 同一批 envelope 与同一投递序列 |

---

## 11. 待澄清问题

1. ~~`MessageKind` 是引擎侧枚举还是调用方字符串？~~ —— **已定**：`MessageEnvelope.Kind` 是
   `string`（`"decree"` / `"rumor"` / `"attack"` / `"envoy"`），与 `PayloadRef.Schema` 同为字符串契约。
   `MessageKind` 枚举**不存在**。
2. 是否需要"广播"原语？—— **不需要**：走 `IRoutePlanner.Decide` 返回多个 `RoutedRecipient`
   即可，引擎不引入独立 API。
3. 同主体给自己的消息是否走同一路径？—— **是**，但那是 `IRoutePlanner` 实现方的选择：
   返回 `To == From` 且 `ArrivesAt == IssuedAt` 的收件项即可，引擎不特殊处理。
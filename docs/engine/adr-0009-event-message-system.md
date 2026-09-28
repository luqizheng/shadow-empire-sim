# ADR-0009 · 事件 / 消息系统

- **状态**：已接受（实现落地于 `MessageEnvelope.cs` / `MessageRouting.cs` / `EventRouter.cs`）
- **日期**：2026-XX
- **相关**：[ADR-0001](time-and-determinism.md)（唯一随机源）、[ADR-0006](architecture.md)（投递与感知）、[ADR-0011](adr-0011-truth-world-state-system.md)（世界状态）

---

## 1. 背景

引擎需要一个"在途消息"机制：主体 A 发出的消息经过若干 tick 后抵达主体 B。核心问题是**消息的生命周期语义** —— 撤回、拦截、重复投递、延迟、审计各该怎么表达。

## 2. 决策

### D1 · 消息本体用不可变 `MessageEnvelope`

```csharp
public sealed class MessageEnvelope
{
    MessageId Id;  int From;  int To;  string Kind;
    PayloadRef Payload;  int IssuedAt;  int ArrivesAt;
    TrustLevel Trust;  CauseRef Cause;
}
```

**理由**：消息一旦发出就是**已经发生过的事**。可变信封会让"改写历史"成为可能，破坏 append-only（ADR-0001 D3）。

**替代方案（否决）**：可变信封 + `Cancelled` 标志位。否决理由：调用方能顺手改 `To` / `ArrivesAt`，审计链断裂。

### D2 · `Id` 由 `(worldSeed, tick, seq)` 确定性派生

```
id = (tick << 32) | (seq << 16) | fnv1a16(worldSeed, "msg")
```

**理由**：同 seed + 同调用序列 → 同 id。回放时不需要额外存储消息 id（README 硬约束 1 的可复现性基础）。

**代价**：`seq` 上限 65536/tick。超出抛 `SimConfigurationException`（不静默回绕）。

### D3 · 载荷用 `PayloadRef` 引用，不持裸对象

```csharp
public readonly struct PayloadRef { string Schema; long ContentId; int SizeBytes; }
```

**理由**：引擎不认识"谣言"/"诏令"/"攻击"这些游戏概念，也不该认识。调用方负责 `ContentId → JSON 字节` 的查表。

**禁止**：`public object Payload { get; }` —— 那会让引擎被迫 `GetType()` / 反射，破坏解耦。

### D4 · 路由判定权在调用方 —— `IRoutePlanner`

```csharp
public interface IRoutePlanner
{
    IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope env, WorldView view);
    IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view);
}
```

**理由**：同一条"皇帝驾崩"在慢节奏游戏可能要 5 tick 才到属地，在实时同步的游戏里则可能即时抵达。引擎不替游戏决定投递延迟（README 硬约束 4）。

**`InFlightQueue.Decide` 显式抛 `SimConfigurationException`** —— 引擎不提供兜底路由策略，误用会立刻暴露。

> **命名留痕**：本契约初版名为 `IMessageRouting`，但引擎已有同名契约（`MessageDelivery.cs`，语义是**选渠道** `ChannelFor`）。两者正交（选路 vs 选收件人），故改名 `IRoutePlanner`，既有契约不受影响。

### D5 · 取消是**新事实**，不删除原消息

```csharp
router.Cancel(id, reason, cause);
// → 追加 MessageCancelledFact；原 MessageEnvelope 仍可按 id 查到
// → 但 Pull 时被 SimWorld.IsCancelled 过滤，不再投递
```

**理由**："为什么没送到"本身是重要事实。删除原消息会让审计链断裂，也会让 UI 无法解释"我发的东西怎么没到"。

**反例（否决）**：`InFlightQueue.Remove(id)` —— 直接删除。世界史上看不出曾经有过这条消息。

### D6 · 在途队列是**世界史的投影**，不是独立队列

```csharp
MessageIssuedFact  → 写入 SimWorld（真相）
                ↘
                 InFlightQueue（索引投影，加速查询）
```

**理由**：README 硬约束 3。队列是派生索引，丢了可以从世界史重建；世界史丢了队列就没意义。

### D7 · 去重键是 `(MessageId, RecipientId)`，不是 `MessageId`

> **变更留痕（实施中修正）**：初版按 `MessageId` 去重，导致"一条消息投给 3 个收件人"时第 2 个被判重复而抛错。正确语义是**一条消息对每个收件人各有一份副本**。

```csharp
ulong copyKey = (id.Value & 0xFFFFFFFFFFFF) | ((ulong)(ushort)recipient << 48);
```

`InFlightQueue` 因此暴露两个计数：
- `Count` —— 副本总数（N 人 = N 份）
- `DistinctMessageCount` —— 去重后的消息条数

### D8 · 索引键布局：`recipient(32) | arrivesAt(16) | msgLow16(16)`

> **变更留痕（实施中修正的真实 bug）**：初版 `MakeKeyPrefix` 写成
> `((ulong)(uint)recipient << 32) | (ulong)(ushort)arrivesAt`，
> **漏了 `<<16`** —— `arrivesAt` 落在第 0-15 位，与 `msgLow16` 段重叠。
> 后果：延迟投递的 `arrivesAt` 过滤**完全失效**（延迟 3 tick 的消息当场抵达）。

```csharp
// 正确
return ((ulong)(uint)recipient << 32) | ((ulong)(ushort)arrivesAt << 16);
```

`Pull` 按段解码，不做区间 `break`（见 D9）。

### D9 · `Pull` 逐条过滤，不用区间 break

> **变更留痕（实施中修正的真实 bug）**：初版用 `lo`/`hi` 双界 + `break`。
> 由于 key 高位是 recipient，一旦某 recipient 的 key 超过 `hi`，`break` 会终止
> **整个字典**的扫描 —— 后续所有 recipient 的消息全部丢失。

```csharp
foreach (var kvp in _byRecipient) {
    int keyRecipient = (int)(key >> 32);
    if (keyRecipient != target) continue;
    int keyArrives = (int)((key >> 16) & 0xFFFF);
    if (keyArrives > at) continue;
    ...
}
```

数据量小（每 tick 数千条），线性扫描可接受，语义绝对正确。

---

## 3. 不变量清单（可 CI 检查）

| # | 不变量 | 检查方式 |
|---|---|---|
| 1 | 同一 `(MessageId, RecipientId)` 不可重复入队 | `InFlightQueue.Append` 抛错 |
| 2 | `ArrivesAt >= IssuedAt` | `MessageEnvelope` 构造校验 |
| 3 | 取消不存在的消息 → 抛错 | `EventRouter.Cancel` 抛错 |
| 4 | 重复取消同一条 → 抛错 | `EventRouter.Cancel` 抛错 |
| 5 | 路由返回零收件人 → 抛错 | `EventRouter.Send` 抛错 |
| 6 | 路由返回重复收件人 → 抛错 | `EventRouter.Send` 抛错 |
| 7 | 引擎不提供默认路由策略 | `InFlightQueue.Decide` 抛错 |
| 8 | 同 (seed, tick, seq) 派生同 id | 回放测试 |

## 4. 后果

**正面**
- 消息生命周期可完整审计
- 回放确定性由 `(seed, tick, seq)` 保证
- 路由策略完全由游戏决定，引擎零游戏知识

**负面**
- 线性扫描 `Pull`（放弃 SortedDictionary 的区间查询优势）—— 在每 tick 数千条量级下可接受
- 维护两套 id 派生逻辑（`MessageId` / `FactId`）—— 有意为之，语义不同

## 5. 验证

`ShadowEmpire.Sim.Tests/TestEventMessageSystem.cs` —— 12 个测试覆盖上述全部不变量。

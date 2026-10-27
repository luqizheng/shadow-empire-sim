# ADR-0014 · 消息传播的两层模型 —— 外生广播 + 内生转述

> **状态**：草案（Proposed，2026-09-27）
> **范围**：引擎 `ShadowEmpire.Sim` 消息系统的**传播拓扑**语义（不改动投递机制本身）
> **影响**：[02-event-message-system.md](./02-event-message-system.md)、
> [03-decision-system.md §2.1.5](./03-decision-system.md)（`IAgent` ≠ `ITarget`）

## Summary

一条消息在人群里的传播有两种性质相反的形态：**游戏主导的外生广播**（收件人集合在发布瞬间已知，
到达时刻可一次排定）与**主体主导的内生转述**（收件人集合在传播发生时尚不存在）。
本 ADR 确认二者**并存于同一个 `MessageBus`**，并给出三条硬约束：
转述必须造新事件（否则保真度不衰减，信息差消失）、
防循环靠**根事件 id 作 seen-set 键**而非投递台账（台账只管幂等，不管洪水）、
relay 只能建在管道 A 上（管道 B 的 `MessageId` 是发送级标识，装不下"同一条消息的多次传播"）。
唯一需要改引擎的是 **per-copy 撤回**（D6）。

---

## 依赖

| 字段 | 内容 |
|---|---|
| **Depends On** | [ADR-0009](adr-0009-event-message-system.md)（消息系统 —— 两管道的形状来源）<br>[ADR-0011](adr-0011-truth-world-state-system.md)（append-only 世界史 —— 转述事件亦须入史） |
| **Enables** | 谣言 / 谣言市价类玩法；`verify/ShadowEmpire.Demo.CoalHill` 的转述用例 |
| **Blocks** | `production/epics/` 下的故事系统**不存在**（本仓库无 GDD / 无故事）→ 无 |
| **Ordering Note** | **无未接受的依赖**。ADR-0009 / 0011 均已接受，故本 ADR 可独立推进。<br>[ADR-0013](adr-0013-agent-memory-as-world-derivation.md)（主体记忆，**草案**）方向一致但**非前置** —— D4 只需普通实现即可满足，不依赖它落地。 |
| **不冲突声明** | 与 ADR-0013 唯一的交集是"主体私有状态存哪"。即便 0013 被否决或重写，D4 依然成立。 |

---

## 1. 背景

引擎提供了两套并行的消息投递机制（"两条管道"）：

| | **管道 A**（ADR-0006） | **管道 B**（ADR-0009） |
|---|---|---|
| 承载 | `WorldHistory.RecordMessage`（append-only） | `InFlightQueue`（内存索引） |
| 消息 | `Message`（`EventId:int` + `ListenerId:string`） | `MessageEnvelope`（`MessageId:ulong` + `To:int`） |
| 收件人裁决 | `IMessageRouting.ChannelFor` —— 选**渠道** | `IRoutePlanner.Decide` —— 选**收件人 + 到达时刻** |
| 准入门槛 | `tier >= secrecy` + 自涉豁免 | 无 |
| 去重键 | `Message.Key = EventId:listenerId` | `MakeCopyKey = (MessageId, RecipientId)` |
| 投递台账 | `WorldHistory._deliveredKeys` | `InFlightQueue._deliveredCopies` |
| 在用 | `verify/ShadowEmpire.Demo.CoalHill` | `verify/ShadowEmpire.Demo.WarMap` |

实际玩法需要两种**性质不同**的传播形态：

- **场景 1（外生广播）**：一条消息抵达某座城市，**游戏**按自身逻辑把城里所有 NPC 都告知。
  收件人集合在发布瞬间就是**已知的**，到达时刻可以在 t=0 一次排定。
- **场景 2（内生转述）**：一条消息先到城里**某一个** NPC 手上（比其他人早），
  该 NPC 出于自身策略（赚钱）**自发**把它散播开。收件人集合在传播发生时**尚不存在**。

本 ADR 的核心结论：**这是两种用法并存，不是二选一；且第二层必须建在管道 A 上。**

---

## 2. 变更留痕：一处被推翻的说法

在讨论本 ADR 期间，**"管道 A 的投递台账天然就是 gossip 协议的 seen-set，
所以 relay 必然终止"这个说法被推翻**。它混淆了两件不同的事：

| relay 的做法 | 投递台账的效果 | 结论 |
|---|---|---|
| 重发**同一个** `OccurredEvent` | 收过的人被 `Message.Key` 过滤 → 只能"补发"给尚未听过的人 | **扩散不出去**，且保真度一分不损（不是转述） |
| 每跳造一条**新** `OccurredEvent` | 每跳都是新 `EventId` → 台账**完全不起作用** | A→B→A→B… 可无限循环 |

**`Message.Key = EventId:ListenerId` 是幂等投递的去重，不是防循环的闸门。**
真正的 seen-set 必须是**内容级**的 —— "这条消息的**根事件**我处理过了没有" ——
而根 id 必须跟着转述事件一路传下去（见 D4）。

> 这条留痕写在这里，是因为"至多一次"的台账（D5 于管道 B 已实现）
> 与"防洪水"的 seen-set 是**两个正交的东西**，极易再次混淆。

---

## 3. 决策

### D1 · 传播分两层，两层共用同一个 `MessageBus`

| | 第一层：外生广播（场景 1） | 第二层：内生转述（场景 2） |
|---|---|---|
| 谁决定收件人 | 游戏的路由接缝 | 主体自己的策略 |
| 何时确定 | 发布瞬间（t=0） | 每一跳各自确定 |
| 到达时刻 | 发布时排定 | 每跳各自排定 |
| 引擎支持 | 现有能力 | 现有能力 |

两者产出**同一种 `Message`、进同一本台账**，因此可以共存于一次模拟中。

### D2 · 场景 1 = 发布时一次性扇出，判定权全在调用方

**这不是新增功能，而是既有能力的正确用法。** 发布时排期本来就是两条管道**唯一**的模式：

- 管道 A：`MessageBus.BuildMessage` 对每个 listener 各建一条 `Message`，
  `TArrive = ev.TOccur + delay`，`delay` 来自 `DeliveryTable` 查表 + `deliver.<listenerId>` 分域流
- 管道 B：`IRoutePlanner.Decide` 直接返回 N 条 `RoutedRecipient(to, arrivesAt, trust)`

**错峰是白送的**：`deliver.<listenerId>` 是**按 listener 分域**的流，
同一渠道的 20 个城市抽到的延迟值各不相同，无需调用方做任何事。

引擎中**没有任何路径会在运行时重算 `ArrivesAt`**
（`MessageEnvelope.ArrivesAt` 虽是 `internal set`，但无代码写入）。

### D3 · 场景 2 必须造「转述事件」，不得重发原事件

理由是**保真度**：重发原事件时，已收件人的那份被台账过滤，而未收件人拿到的是
与第一跳**完全相同**的渠道与保真度 —— 二手消息不衰减，信息不对称消失，
"抢先散播赚钱"的玩法失去立足之地。

转述事件是一条**新的 `OccurredEvent`**，其 `Initiator` 是**转述者**而非原事件发起人，
`Causes` 指回原事件。衰减由路由接缝按新事件重算：

```csharp
// 管道 A 的 ChannelFor 拿得到 ev.Initiator，于是可以按"谁在传"分档
DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
//   转述者的熟人       → Direct        → 高保真
//   同城的旁人         → WordOfMouth   → 低保真
//   外城               → Courier       → 更低
//   不告诉这个人       → null          → 本副本不投递
```

**"只告诉谁"不需要新 API** —— `ChannelFor` 返回 `null` 即为"不可达"，`Publish` 自然跳过。

### D4 · 防循环 = 根事件 id 作 seen-set 键，由主体私有记忆承担

引擎**给不了也不该给**这个保护。每个主体私有地记：

> 「以根事件 `#R` 为根的消息，我已处理过（散播过或拒绝过）了。」

根 id 随 `OccurredEvent.Causes` 链一路传递，因此每跳都能问出"这条消息的根是哪条"。

**传播必然终止**，且终止条件是"信息被每个接收者独立判断过一次"，
比"图有限"这类结构性论证更贴近真实语义。

> 主体私有状态属调用方实现。`IAgent` 契约不约束，但实现可以持有
> （`verify/ShadowEmpire.Demo.CoalHill/CourtAgent` 已有私有感知账本）。
> 与 [ADR-0013](adr-0013-agent-memory-as-world-derivation.md)（草案）方向一致，
> 但**不依赖它** —— 本条只需普通实现即可满足。

### D5 · relay 只能建在管道 A 上（数据形状决定，非风格偏好）

| | 管道 A | 管道 B |
|---|---|---|
| 幂等键语义 | `EventId:ListenerId` = **"这个事件到没到过这个人"** | `(MessageId, RecipientId)` = **"这次发送的第几份"** |
| 支持 relay？ | ✅ 语义正合 | ❌ 每跳新 `MessageId` → 消息量指数增长 + 无收敛 |

管道 B 的 `MessageId` 是**发送级**标识，**装不下**"同一条消息的多次传播"。
若在管道 B 上做 relay，一个 25 节点连通图可产生指数级消息量。

### D6 · 唯一的引擎缺口：per-copy 撤回

```csharp
public sealed class MessageCancelledFact : WorldFact
{
    public MessageId MessageId { get; private set; }   // ← 没有收件人维度
    public string Reason { get; private set; }
}
```

取消按整条 `MessageId` 记 → **撤回一份就是撤回全部 N 份**。
场景 1 的常见需求「围城解除了，只撤回发往宁远那一份，其余 19 城照旧知道战事」
当前无法表达。

**待决**：给 `MessageCancelledFact` 加可空 `To`（`null` = 整条取消），
`IsCancelled` 按 `(MessageId, To)` 判 —— 与投递台账的 `MakeCopyKey` 完全同构。
形态已由 2026-09 的台账实现铺好。见 §9 后续工作。

---

## 4. 不变量（永久承重墙）

1. **场景 1 的扇出必须留时间差** —— 若同城 `Direct` 的 `DelayMin/MaxTicks` 为 0，
   全城同刻知情，场景 2 的信息不对称**当场消失**。给 `Direct` 留 ≥1 tick 的窗口
   是整个玩法成立的前提（这是 `data/tuning` 的数，不是代码约束，但必须被盯住）。
2. **转述必须造新事件** —— 不得重发原事件绕过保真度衰减。
3. **地理不参与投递** —— `OccurredEvent.Geo` 被记录但 `Publish` 从不读取它。
   地理 100% 是调用方 `ChannelFor` 的责任（通用性纪律）。
4. **投递次数与传播次数无关** —— 至多一次由投递台账保证（D5 于管道 B 已实现），
   防循环由主体 seen-set 保证（D4）。**两者正交，不得互相顶替。**

---

## 5. 测试要点

| 测试 | 断言 |
|---|---|
| 场景 1：一次 `Publish` 到 N 个 listener | 产生 N 条 `Message`，`TArrive` 两两不同 |
| 场景 1：错峰 | 同渠道的 N 个 listener 延迟值不全相同（`deliver.<listenerId>` 分域） |
| 场景 2：重发原事件 | 已收件人收不到第二份；**未收件人拿到的 `Fidelity` 与第一跳相同**（即衰减失效，反例） |
| 场景 2：转述新事件 | 新事件 `Initiator` = 转述者；`Causes` 指回原事件；`Fidelity` 按转述档位衰减 |
| D4：环 A→B→A | 主体 seen-set 以根 id 为键时，**不会**无限转述 |
| D5：管道 B 上 relay | 不支持（数据结构层）—— 由 D5 的论证保证，暂无对应用例 |
| D6：per-copy 撤回 | ⏳ 待 `To` 字段实现后补 |

> ⚠️ **教训（来自 WarMap 开发）**：全局确定性与局部正确性不是同一件事。
> `--verify` 逐条比对世界史通过，**完全不代表**"每个收件人都收到了"。
> 跨主体的一致性断言必须单独写一条用例钉死。

---

## 6. 已拒绝的备选方案

### 6.1 在管道 B 上实现 relay

**理由**：管道 B 的 `IRoutePlanner.Decide` 收件人裁决更自由（可完全选择性）。

**否决**：见 D5 —— 每跳新 `MessageId` 使幂等键失效，消息量指数增长。

### 6.2 引擎提供全局 seen-set / 洪水闸门

**理由**：让"该不该继续传"成为引擎的统一机制。

**否决**：那是**游戏规则**，不是机制。"这条消息对我有没有价值"由主体策略决定，
引擎不认识"谣言""赚钱""市价"。引擎只保证"每份副本至多投递一次"（机制），
不保证"每条消息至多传播几次"（玩法）。

### 6.3 运行时重算 `ArrivesAt`

**理由**：让到达时刻可随局势调整。

**否决**：两条管道都只在发布时排定；`ArrivesAt` 无运行时写入路径。
要改就是改发布语义，超出本 ADR 范围。真有需求时应走 D6 的 per-copy 撤回。

---

## 7. 后果

### 正面

- **两个场景不需要引擎新机制** —— 现状能力已足够，本 ADR 的价值在于**把用法讲清楚**，避免重复发明。
- **判定权始终在调用方** —— 场景 1 的收件人裁决、场景 2 的传播意愿，都不进入引擎。
- **把"幂等"与"防洪水"彻底分开** —— 这是本 ADR 最实际的一处防呆（见 §2 留痕）。

### 负面 / 接受的代价

- **每跳转述都是一条新事件** —— 消息量随传播广度增长，且世界史会变长。
  这是"转述"语义的必然代价，不是缺陷。
- **转述要走 `EventEngine.SubmitResolution` 完整三段管道** —— 对"一条谣言被转述"而言偏重。
  保留现状是为了不动既有语义；若日后成为瓶颈，应单开 ADR 讨论轻量入口，**不要顺手改**。
- **防循环责任在调用方** —— 引擎不保证传播终止。漏写 seen-set 的调用方会拿到无限谣言，
  且**引擎不会报错**（不静默降级约束 5 管的是配置缺失，不是玩法逻辑）。

---

## 8. 风险

| 风险 | 后果 | 缓解 |
|---|---|---|
| **调用方漏写 seen-set**（D4） | A→B→A→B 无限转述，世界史爆量 | 引擎不兜底；靠 §5 的 D4 环状用例在**引擎测试**里钉死语义，调用方 demo 自行覆盖 |
| **同城 `Direct` 延迟配成 0** | 全城同刻知情，场景 2 玩法失效（不变量 1） | 这是 `data/tuning` 的数，引擎测不到；**必须在 demo 侧断言延迟窗口 > 0** |
| **用重发原事件"实现"转述** | 保真度不衰减 → 信息差消失，玩法静默失效 | 不变量 2 + §5 对应反例用例 |
| **D6 长期不做** | 场景 1 的部分撤回无法表达，调用方各自造轮子 | 已在 §9 列为 1 号后续工作 |
| **误把台账当 seen-set**（即 §2 那条错说法） | relay 在管道 B 上实现，消息量指数增长 | 本 ADR §2 留痕 + D5 的数据形状论证 |

---

## 9. 后续工作

1. ⏳ **D6 · per-copy 撤回** —— `MessageCancelledFact` 加可空 `To` + `IsCancelled` 按二元组判
2. ⏳ 在 [02-event-message-system.md](./02-event-message-system.md) 增一节「传播的两层模型」，与本 ADR 交叉引用
3. ⏳ 在 `verify/ShadowEmpire.Demo.CoalHill` 落一个场景 2 的最小用例（谣言转述 + 根 id seen-set）
4. ⏳ 补 §5 中标记 ⏳ 的用例

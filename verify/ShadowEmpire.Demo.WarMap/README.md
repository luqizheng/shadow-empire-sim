# 《界河》· 单机类战棋 Demo

> 一条界河，河上只有一处渡口，河两岸各有一座砦。
> 你指挥西军四个单位，对岸东军四个单位同时在动。
> **你不能暂停这个世界。**

```powershell
dotnet run --project verify/ShadowEmpire.Demo.WarMap
```

---

## 一、这个 demo 只想证明三件事

### ① 世界不会因为你发呆而停下

引擎的挂起点**有且只有一个** —— `SimLoop.SuspendForCouncil()`，而它只由 `IStrategicCadence` 授权。
本 demo 的实现（`Seams.cs` → `NeverSuspend`）：

```csharp
public bool IsPlayerSuspended(int tick) => false;   // 永远不挂起
```

不是「被禁用」，是**这套代码里根本没写过暂停**。
所以键盘上的空格不是暂停键 —— 它把**选中的那一个兵**改成「原地整备」。
停的是那个兵，不是这盘棋。你发呆，对面的兵照样过河。

### ② 回合是**输入权窗口**，不是世界暂停

`Turn = Tick / 20`（`Rules.TurnLength`）。偶数回合你能改指令，奇数回合不能。
但**对方的回合里，你上一条持续指令照旧每刻兑现**（`Battle.ApplyPlayerStances` 每刻都跑，不看回合号）。

少了这一条，对方回合就变成白送的先手 —— 同时演进的手感立刻塌掉。

> 模拟层**从不读取回合号**。`Turn` 只出现在 `Program.cs` 的输入闸门和屏幕标题上。
> 你可以把它改成 7 刻、31 刻，改成"谁先按空格谁赢"——世界史都不会变。

### ③ 玩家的订单和 AI 的订单进同一批结算

`Battle.Queue` 是**双方唯一的下单入口**。玩家的按键和 AI 的 `TickIntent` 调用的是同一个方法，
进同一个 `ActionSubmitter` 队列，在同一个 tick 由 `ImpactPipeline.ResolveBatch` 结算。

批次内的次序由引擎的全序键 `(Seq, AgentId, Schema)` 决定 —— **与阵营无关**。
所以"我先手"这件事在这个引擎里根本不存在：西军 1 号和东军 101 号在排序里只看 id。

---

## 二、跑法

| 命令 | 作用 |
|---|---|
| `dotnet run --project verify/ShadowEmpire.Demo.WarMap` | 人机对局（你指挥西军） |
| `... -- --auto` | 两边全 AI，逐刻打日志 |
| `... -- --verify` | 同种子跑两遍，**逐条比对整条世界史** |
| `... -- --frames 14` | 逐帧演示（无键盘，适合录屏 / 截图） |
| `... -- --trace` | 每刻并排打出「真相」与「双方的信念」，调感知用 |
| `... -- 1937 --speed 200` | 指定种子 / 每刻毫秒（`--speed 0` = 不限速） |
| `... -- --no-color` | 关 ANSI（输出被重定向时自动关） |

### 按键

| 键 | 作用 |
|---|---|
| `1` `2` `3` `4` / `Tab` | 选兵 |
| `WASD` / 方向键 | 给选中的兵下**持续**推进令（每刻自动执行，直到你改它） |
| **`空格`** | **让选中的这一个兵原地整备**（士气 +5）——不是暂停 |
| `Enter` | 交出本回合剩余输入权（世界照走） |
| `Q` | 收兵 |

---

## 三、引擎负责 / demo 负责

| 关注点 | 引擎 `ShadowEmpire.Sim` | 本 demo |
|---|---|---|
| 时间 | 唯一基元是 `tick`。**没有** day / turn / 历法 / 真实时钟 | 派生 `Turn = Tick / 20`，只用于输入闸门 |
| 暂停 | 有且只有 `SuspendForCouncil()` 一个挂起点，由接缝授权 | `NeverSuspend` 永久返回 false |
| 随机 | 唯一随机源 `SimRNG`，按 `(worldSeed, streamName)` 分域 | 命名自己的流：`world.autonomy` / `agent.<id>.contact` / `combat.<id>` / `dispatch.<id>` |
| 排序 | 批次按 `(Seq, AgentId, Schema)` 全序；路由结果按收件人序 | 遍历自己的单位/情报前自己排序，不依赖插入序 |
| 判定 | **不给默认实现**（S-1/S-2/S-3）：物理、伤害、补给、士气、地形变更全在调用方 | `Seams.cs` 的 `BattleTranslator` / `BattleResolver` |
| 世界史 | append-only，只增不改 | 战后复盘 = 折叠 `StateChangedFact` |
| 地图 | **完全没有空间概念**（`Position/Coordinate/Grid/Pathfind` 零命中） | `GameMap` 全部在 demo 里：通行、视野、地形、渡口 |
| 回合先后 | 不存在"玩家回合"这种东西 | 纯 UI 概念 |
| 胜负 | 不判 | `CheckOutcome`：歼灭 / 断补给 24 刻 / 320 刻僵局 |

> demo **不在** `verify/ShadowEmpire.Sim.sln` 里，**不**添加 `PackageReference`，**不**反向引用调用方命名空间。
> 删掉整个 `demos/` 目录，引擎测试应当仍然全绿。

---

## 四、为什么 demo 自己驱动感知与意图

`SimLoop` 六阶段里，本 demo 只用三个：

| 阶段 | 用不用 | 原因 |
|---|---|---|
| `RunRouting` | ✅ | 引擎管得最好：稳定序、在途队列 |
| `RunPerception` | ❌ demo 自己 | `PerceptionView` 是个刻意做薄的 struct，**装不下消息载荷**。要传递「谁在哪、什么强度、几刻前的」，只能走 `IAgent.OnPerception` + `PerceptionEvent.Payload` |
| `RunTacticalDecisionAsync` | ❌ demo 自己 | `IAiDriver` 刻意留空未登记。战棋的"决策"就是"往哪挪一格 / 朝哪格打一枪"，写死在 demo 里比塞进驱动更诚实 |
| `RunImpact` | ✅ | `ImpactPipeline` 是本 demo 的中心：全序批次 + 逐字段写史 |
| `RunStrategicDecision` | ❌ | 无战略层 |
| `RunDecay` | ✅ | 推进 `SimWorld` 的 tick |

引擎之所以把 `PerceptionView` 做薄，是对的：感知是**主体私有**的东西，引擎没资格定义它的形状。
本 demo 因此把"`IAgent` 持有信念、`IActionTranslator` 持有真相"这条分界贯彻到底：

- `BattleTranslator` 查**真地图**决定这一枪打在谁身上 —— 物理必须全知；
- `UnitAgent` 只能读**自己那份信念账本** —— 玩家不，全知。

---

## 五、战争迷雾是怎么实现的

一条情报就是三样东西：**`(x, y, 强度档)`**。没有单位 id。

这意味着 AI **无法**追踪某个特定单位，也无法在没有新目击的情况下更新旧位置。

- 目击者自己：延迟 0
- 同侧其他人：延迟 **1~3 刻**（`BattleRouter` 用该目击者的 `dispatch` 分域流抽）
- 可信度：目击者离得近 = High，远 = Medium
- 情报超过 `FreshTicks = 6` 刻作废 —— 届时 AI **不再开火**，改为推进
- 开火落空 → 射手把那条情报**划掉**（"我朝那格开了一枪，那里没人"本身就是情报）

最后一条是必须的：没有它，单位会对着一块早已空无一人的格子一直扣扳机
（这是开发中真实踩到的坑，用 `--trace` 定位）。

界河自己也会动（`Autonomy.cs`）：约每 10~17 刻淤塞或重开一处河段。
渡口堵死时，双方只能绕远，或者在原地互相等。

---

## 六、复盘是折叠出来的，不是录出来的

战后每一帧地图，都是把 `SimWorld.History` 里的 `StateChangedFact` **从头叠一遍**得到的：

```
StateChangedFact { At = tick, SubjectPath = "entities.7.hp", PayloadRef.ContentId = <f32 位模式> }
```

三件事凑齐就够复盘：

1. 引擎保证事实**只增不改**（硬约束 3）；
2. 路径形如 `entities.<id>.<field>`，键名由**调用方**定义（通用性纪律）；
3. 值以 f32 **位模式**装在 `PayloadRef.ContentId` 里，引擎不解释这个数。

援军也是这么"复活"的：`Muster` 动作把新单位的 `kind` / `hp` / `x` / `y` 逐字段写进世界史，
复盘时按 id 段位（`< 50` 是西军）认出它的阵营。**全程没有一个录像文件。**

---

## 七、开发中修掉的两个引擎缺陷

> 两条都已修进引擎，`dotnet test verify/ShadowEmpire.Sim.sln` **149/149** 全绿。
> 记在这里是因为它们**从代码表面完全看不出来** —— 用起来毫无异常，跑出来是错的。

### 缺陷 1 · `InFlightQueue.Pull` 没有投递台账

**症状**：情报**永远不会过期**。单位对着早已空无一人的格子一直开火。

**根因**：`Pull` 的契约是「在途 = 世界史的投影，不删除元素」，但它**不记录"这份副本送过了没有"**。
于是 `Pull(recipient, at)` 返回的是该收件人**历史上所有 `ArrivesAt <= at` 的消息**，每 tick 全量重投。
一条 t=3 的旧报告会在 t=4、5、6… 反复送达，把信念账本的 `ReportedAt` 一直刷新成"现在"。

另一条管道（`MessageBus` + `WorldHistory.DueMessages`）一直有台账，其注释**点名过这个死循环**；
本管道当时漏了。

**修法**：`InFlightQueue._deliveredCopies`（内存台账，键 = `(MessageId, RecipientId)`），
`EventRouter.Deliver` **先记账再交付** —— 与 `MessageBus.DeliverDue` 同构。
回归测试 `TestEventMessageSystem.Deliver_AtMostOnce_NotRedeliveredOnLaterTicks`。

### 缺陷 2 · 副本键不能只用 `MessageId`

`EventRouter.Send` 给每个收件人建一份独立信封，但**共用同一个 `MessageId`**。
按 `MessageId` 单独去重的话，一条消息只有 id 最小的收件人拿得到，**其余收件人永远收不到**。

本 demo 第一版就中招了，而且 `--verify` 抓不到——两种写法都是确定性的。
是 `--trace` 打出「四个单位的年龄全都是 +1」才暴露的。
回归测试 `TestEventMessageSystem.Deliver_LedgerKey_IsMessageIdAndRecipient_NotMessageIdAlone`。

> **教训**：全局确定性和局部正确性不是同一件事。
> `--verify` 逐条比对世界史通过，**完全不代表**"每个收件人都收到了"——
> 跨主体的一致性断言必须单独写一条测试钉死。

---

## 八、确定性

```powershell
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify
#   ✓ 逐条相同   1497 条事实 · 29 刻 · 西军胜
```

同一颗种子从头跑两遍，**整条 append-only 世界史逐条相同**。

- 无 `DateTime.Now`、无 `Environment.TickCount` —— 引擎里没有真实时钟，本 demo 也不引入；
- 每条分域流都**长期持有**，用完不重建（重建即破坏可复现性）；
- 所有跨主体遍历前显式排序（收件人、情报、存活单位）；
- `ActionSubmitter` 非线程安全 → 全部单线程，键循环也是。

> `--verify` 里两边都由 AI 指挥（`humanPlayer: false`），这样比较的是纯模拟。
> 默认人机模式下西军由键盘驱动，自然不可复现 —— 那是人，不是不确定性。

---

## 九、文件

| 文件 | 职责 |
|---|---|
| `Program.cs` | 入口、键盘、回合闸门、确定性校验 |
| `Battle.cs` | 装配 + 七阶段主循环 + 胜负判定 + 诊断输出 |
| `Map.cs` | 地图、通行、视野、地形生成 |
| `Units.cs` | 单位 / 兵种 / 接触信念 / `UnitAgent`（AI 意图） |
| `Orders.cs` | 动作 schema、字段名、规则常量、载荷编解码 |
| `Seams.cs` | 五个接缝实现（含 `NeverSuspend`） |
| `Autonomy.cs` | 世界自治：河段淤塞、援军入场 |
| `Board.cs` | 渲染：主盘面、情报面板、战后复盘 |
| `Ink.cs` | 显示宽度对齐、着色、复盘快照 |

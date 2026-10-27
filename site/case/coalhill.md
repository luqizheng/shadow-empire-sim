---
title: 案例精读 · 煤山那一夜
---

# 案例精读 · 煤山那一夜

> 一个 `ShadowEmpire.Sim` 引擎的演示程序（**调用方**，不是引擎的一部分）。

崇祯十七年三月十九，帝自缢于煤山。这件事当天只有三类人知道：**亲见者**、**闯军内应**、**清国耳目**。

往后的四十多天里，它才一站一站地扩散到西安、沈阳、宁远、南京、苏州、汝州——**每个人听到的版本还不一样**。

这个 Demo 把 [第 1 课](/tutorial/01-mental-model) 到 [第 8 课](/tutorial/08-determinism) 讲的所有机制，全部落成了一局可以看的棋。

## 跑

```powershell
dotnet run --project verify/ShadowEmpire.Demo.CoalHill              # 完整模式（每天一段）
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- --brief   # 精简模式（每天一行）
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- 1644      # 指定种子
```

- 默认种子 `1644`（崇祯十七年的公历年份）。
- **同一种子必得同一局**：随机只走 `SimRNG` 分域流，不用真实时钟。
- 典型一局 34~42 天结束（终局事件落地即收卷）。

## 十二个 listener

| 主体 | 地点 | 渗透度 | 剧本上的位置 |
| --- | --- | --- | --- |
| 王承恩 | 京师 | 档 4 · 间谍网 | 亲见者。秘不发丧 → 廷议密商 → 殉国 |
| 大顺内应 | 京师 | 档 4 | 闯军内线。密报西安 → 约降 → 开门 |
| 清国耳目 | 京师 | 档 4 | 满洲内线。密报沈阳 → 结内监 |
| 曹变蛟 | 京师 | 档 3 | 神机营。封门 → 夜取内库 → 鼓噪 → 溃散 |
| 魏藻德 | 京师 | 档 2 | 内阁首辅。廷议南迁 → **议而未决** → 迎降 |
| 张遇春 | 京师 | 档 2 | 兵部尚书。闭九门 → 部院空堂 → 开城迎驾 |
| 吴三桂 | 宁远 | 档 3 | 关门。按兵 → 发丧 → 撤兵 → **开关** |
| 闯营中枢 | 西安 | 档 3 | 定鼎 → 檄文 → 三路东征 → 入京 |
| 沈阳朝廷 | 沈阳 | 档 3 | 最沉得住气的一个。观变 → 待命 → 遣使 → **入关** |
| 江南士绅 | 苏州 | 档 2 | 观望 → 避地 → 迎降 |
| 南京宗室 | 南京 | 档 2 | 备武 → 立弘光 → 北望 |
| 河南流民 | 汝州 | 档 0 | 谣言的放大器。讹传 → 聚众 → 北走 |

::: tip 「渗透度」不是重要性
`ListenerTier` 是**离消息源头有多近**。平民档乘子 `0.45`，所以同一条消息到流民耳朵里保真度只剩 `0.28`——「神机营夜取内库」传到汝州变成了「守军的反了，把皇宫抢了个精光」。
:::

## 消息怎么走

渠道由本 Demo 决定（引擎只认契约），大明没有电报，所以四条渠道：

| 渠道 | 延迟（tick） | 保真基准 | 走哪里 |
| --- | --- | --- | --- |
| `Direct` 亲见 | 0–3 | 1.00 | 同城且够得着 |
| `WordOfMouth` 口耳 | 1–3 | 0.62 | 同城 |
| `Courier` 驿马 | 3–7 | 0.80 | 近省、塞外 |
| `Newspaper` 邸报 | 6–14 | 0.88 | 江南 |

三条另定的规则（全在 `CourtRouting.cs`）：

1. **绝密不出宫城**（`Secrecy ≥ 3`）：不同城一律不可达。帝崩那天，宁远的吴三桂什么也没听到。
2. **江南不在驿路网内**（`Secrecy == 2` 且目的地是苏州 / 南京）：密信送不到，江南只能等公开消息——所以它是最后一个知道的。
3. **机密走内线，路上时间打折**：`SecrecyDelayMul` 存的是**倍率本身**（`delay = base × mul`），不是「1 + slowdown」里的 slowdown。

`Telegraph` 一条都没登记——路由一旦返回它，`DeliveryTable.Get` 直接抛错。

## 装配：12 个 listener 与一条龙

```csharp
// Court.Build(seed) —— 可复制的最小装配模板
court.World   = new CourtWorld(seed);                                   // 接缝 A：WorldState
court.History = new WorldHistory();
var reader    = new WorldStateReader(court.World);
court.Engine  = new EventEngine(court.World, court.History, reader);
court.Engine.MaxPendingPerFaction = 8;
court.Bus     = new MessageBus(court.History, DeliveryRules.Build(), new CourtRouting(), seed);
               //                                                          ↑ 接缝 C：IMessageRouting
court.Loop    = new PerceptionDecisionLoop(court.Engine, court.Bus);
court.Chronicle = new Chronicle(court.History);
court.Engine.OnEventOccurred += court.OnOccurred;                        // 追加观察，不改引擎判定
court.Roster(new[] { Roles.Wang, Roles.DashunSpy, /* …12 个… */ });
court.SeedTheDeath();
```

推进一整天就两行：

```csharp
public PerceptionDecisionResult RunDay(int tick)
{
    World.CurrentTick = tick;
    return Loop.AdvanceTo(tick);   // ① 到期计划落地 → ② 消息送达 → ③ 各部起意
}
```

## 主体：一天最多一策

```csharp
// CourtAgent.TickIntent
public void TickIntent(int tick)
{
    foreach (var step in _script)          // 剧本顺序扫
    {
        if (_committed.Contains(step.Key)) continue;
        var cause = step.Trigger(this);    // 触发门
        if (cause == null) return;         // 不起念
        _committed.Add(step.Key);
        Commit(step, cause, tick);
        return;                            // ★ 一日一策
    }
}
```

::: tip 因果指针取自触发门
剧本的触发函数返回的不只是 `bool`，而是**「促成这次决定的那条情报」**。它成为决议的 `Causes`，因果链才不会串台——魏藻德倡言南迁的因果，指向的是**他听说的那个版本**，不是别人听说的。
:::

## 边界：谁做了什么

### 引擎负责，且只负责这些机制

- 三段管道：决议 → 计划态 → 已发生事件（`EventEngine`）
- 传播的唯一路径：事件落地自动生成消息副本（`MessageBus.Publish`）
- 入队闸门 `tier ≥ secrecy`、自涉豁免、延迟与保真度的查表计算
- 在途 = 世界史的投影（`WorldHistory.InFlightMessages`，append-only）
- 到期投递的稳定排序 `(tArrive, listenerId, eventId)`
- 决议的条件求值（只在提交时一次，不重算）与 `Tiebreak` 三键排序
- 确定性：`SimRNG` 分域流 + 显式稳定排序

### 本 Demo 负责，一个字都不进引擎

- 崇祯、王承恩、吴三桂这些人和地名（引擎里不存在）
- 「秘密」「公开」分别是 4 和 0（`Secrecy` 是调用方定的 0–4 标尺）
- 谁在第几日听见、听见什么版本、听完做什么决定（`Roles.cs` 里的剧本）
- 「秩序 / 民心 / 兵备 / 财赋 / 机心 / 惊惧」六个字段（`CourtWorld.cs`）
- 谣言变体表（`Chronicle.Rumour`）、控制台排版、崇祯十七年的日历

**验证点**：`ImpactResolverSeamTests.cs:190` 断言 `Assert.False(node.StateChanges.ContainsKey("hawk"))`——引擎不产生任何预设词汇。

## 终局输出

seed 1644，真实运行结果（节选）：

```text
  第 0 日 · 崇祯十七年 三月十九
 直闻帝崩  3/12 ██░░░░░░░░   闻京城之变  3/12 ██░░░░░░░░
   本日：事件 1 · 抵达 3 · 在途 0

    ● 帝崩        崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 大顺内应  亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 清国耳目  亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…
    · 王承恩    亲见 崇祯十七年三月十九，帝自缢于煤山，衣袖留血…

  第 2 日 · 崇祯十七年 三月廿一
   本日：事件 1 · 抵达 7 · 在途 20

    ● 京营封门    神机营封九门，围内库自守，不发一矢
    · 大顺内应  口耳 死士昼夜兼程，驰报西安闯营：京城破了
    · 张遇春    口耳 死士昼夜兼程，驰报西安闯营：京城破了
```

第 0 日到第 42 日的完整推进里，值得单独看的三处：

### 「议而未决」——条件求值的一次现场

魏藻德倡言南迁要「京师秩序 ≥ 50」，而大哗之后秩序已崩——**决议被引擎当场撤下并写进世界史**，控制台印出：

```text
议而未决（京师秩序 ≥ 50）
```

这就是 [第 3 课](/tutorial/03-event-pipeline) 讲的：条件在 `SubmitResolution` 时刻求值一次，**不通过就不产出计划态**，并且 `Evidence` 留痕。

### 关外的人最沉得住气

沈阳朝廷第 10 日就知道「大顺入京」，但不动声色，一直等到第 25 日才「遣使责关」；吴三桂开关之后，这条消息还要再走三到七天才回到沈阳——**终局落在第 42 日**。

慢消息被快消息超车是引擎的常态（`T4b` 测试专门守这条）：`EventId 402` 先于 `EventId 401` 送达，因为它们的 `TArrive` 不同。

### 终局统计

```text
  终局 · 第 42 日
  清师逾山海关而入，故明之局，就此终了

 〔帝崩之信：谁在第几日听见〕
   主体         地      直闻帝崩    闻京城之变    他听到的说法
   王承恩       京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   大顺内应     京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   清国耳目     京师    第 0 日     第 0 日       亲见 · 崇祯十七年三月十…
   曹变蛟       京师    始终未闻    第 7 日       神机营夜取内库，金…
   魏藻德       京师    始终未闻    第 7 日       神机营夜取内库，金…
   张遇春       京师    始终未闻    第 8 日       神机营夜取内库，金…
   河南流民     汝州    始终未闻    第 9 日       「守军的反了，把皇宫抢了个精光」（谣言）
   沈阳朝廷     沈阳    始终未闻    第 10 日      神机营夜取内库，金…
   闯营中枢     西安    始终未闻    第 10 日      神机营夜取内库，金…
   吴三桂       宁远    始终未闻    第 11 日      神机营夜取内库，金…
   南京宗室     南京    始终未闻    第 12 日      神机营夜取内库，金…
   江南士绅     苏州    始终未闻    第 17 日      神机营夜取内库，金…

 〔消息账〕
   世界史节点  76（append-only，不删不改）
   消息副本    386 条，已抵达 352 条
   谣言变形    16 次（保真度 < 0.40 时，故事会走形）
   仍未抵达    34 条（在途投影里，它们仍在路上）

  ────────────────────────────────────────────────────────────────
  同一种子必得同一局：随机只走 SimRNG 分域流，无真实时钟。
```

读这张表：

- **只有三个人「直闻帝崩」**，其余 9 人终身未闻。
- **汝州流民第 9 日听到的是谣言**——它从一条保真度已经 0.62 的口耳消息再衰减一次，穿过了完全错误的因果。
- **江南士绅第 17 日才知道**，最晚——他既不在驿路网内，又只吃公开消息。
- **34 条消息终局时仍在路上**。这就是「在途是世界史的投影」的直接体现：它们还在 `WorldHistory` 里，只是还没到 `TArrive`。

## 文件导览

| 文件 | 作用 | 对应课程 |
| --- | --- | --- |
| `Program.cs` | 逐日推进、终止判定、卷首与尾声 | [第 2 课](/tutorial/02-first-assembly) |
| `Court.cs` | 引擎装配（最小装配 + 12 个 listener 登记） | [第 2 课](/tutorial/02-first-assembly) |
| `Roles.cs` | **全部游戏内容**：名录、渗透度、12 份剧本 | [第 3 课](/tutorial/03-event-pipeline) |
| `CourtAgent.cs` | `IAgent` 实现：感知 → 起意 → 提交决议 | [第 6 课](/tutorial/06-decision) |
| `CourtWorld.cs` | `WorldState` 实现与六项数值 | [第 5 课](/tutorial/05-world-state) |
| `CourtRouting.cs` | 地理距离表、`IMessageRouting`、投递参数表 | [第 4 课](/tutorial/04-message-perception) |
| `Chronicle.cs` | 逐日记录、谣言表、控制台渲染 | — |
| `Fmt.cs` | 中英混排的显示宽度（中文占两列） | — |

## 试试改点什么

按难度递增，每一项都只需要改**调用方**：

1. **换一颗种子**：`dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- 7`，看另一个 42 天。
2. **加一个 listener**：在 `Court.Build` 的 `Roster(...)` 数组里加一个名字，给它一个档位，看谁先听到什么。
3. **改一条渠道**：把 `Courier` 的延迟从 `(3, 7)` 改成 `(1, 2)`，看整局时间线怎么塌缩。
4. **关掉绝密豁免**：把 `CourtRouting` 里 `Secrecy >= 3` 的自涉豁免去掉——注意这需要改 `MessageBus`，属于改引擎，会影响所有 listener。
5. **加一条条件**：给某份剧本加一个 `AgentAliveCondition`，看议程如何因为一个人死了而改变。

做完回头看一遍 [第 12 课 · 陷阱清单](/tutorial/12-pitfalls)，你会认出其中好几条。

---

上一课：[第 12 课 · 陷阱清单](/tutorial/12-pitfalls) ｜ 附录：[术语表](/appendix/glossary) ｜ [接缝速查表](/appendix/seams)

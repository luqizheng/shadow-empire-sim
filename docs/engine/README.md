# ShadowEmpire.Sim 引擎开发文档

> 本目录是 `ShadowEmpire.Sim`（下称"引擎"）的**独立开发文档**。它描述引擎自身的架构、契约与纪律，不依赖任何调用方游戏的设定、数值或文档。引擎可被单独发布、单独引用、单独测试。

## 这是什么

`ShadowEmpire.Sim` 引擎是一套**确定性、可重放、无渲染**的世界模拟内核。主实现为
Rust crate [`rust/sim`](../../rust/sim)（新特性在此首发，引擎语义以它为基准）；本目录
描述的 **.NET 8 类库**（`net8.0`，无 `PackageReference`，无第三方依赖，现居
`verify/ShadowEmpire.Sim`）是引擎的 C# 镜像实现，当前用于**数据推演与数据测试**
（口径见根 README「维护策略」与 [verify/README](../../verify/README.md)）：

- 一个**事件管道**：决议（决议态）→ 计划态（可撤销、可挂起）→ 已发生事件（append-only）。
- 一套**投递与感知层**：事件落地后按渠道、延迟、保真度生成"消息副本"，按 tick 投递到各主体。
- 一套**自治决策层**：主体只从投递获知世界，基于私有"感知账本"产生意图，走与玩家完全相同的决议管道。
- 一套**条件系统**：以接口驱动的世界查询 + 路径式适配器 + 布尔组合器。
- 一套**接缝与数据形状**：`IImpactResolver` 等把判定权外置给调用方的契约。领域求解实现（势力力量、传播、涟漪、共振、人物生成、剧本触发等）**已随本轮「公共面纯化」迁出引擎**（见 [沿革与命名](#沿革与命名重要) 与 `docs/architecture/adr-0002-*.md`）。

引擎**不认识**任何具体势力名、人名、地名或剧本数值；所有数据与判定策略由调用方注入。

## 这不是什么

- **不是游戏**：不含 UI、渲染、存档、网络、音频。引擎只是逻辑内核。
- **不持有游戏数据**：没有默认路径、没有兜底数据、没有内置数值表（数值一律经 `IGameDataPaths` 注入）。
- **不替游戏做判定**：事件是否成功、目标是否有效、渠道怎么选、意图长什么样——这些都由调用方实现接缝接口决定。
- **不做随机退化**：缺少必需注入时**编译不过或直接抛错**，绝不静默回退到引擎自己的算法。

## 阅读导航

| 文档 | 内容 | 适合谁 |
| --- | --- | --- |
| [architecture.md](architecture.md) | 分层架构、模块手册（逐文件职责）、依赖方向、沿革与命名 | 想了解"引擎里有什么" |
| [time-and-determinism.md](time-and-determinism.md) | 单基元 tick 时间模型（day / 历法归调用方）、同一 tick 排序、`SimRNG` 分域随机、append-only 世界史 | 关心可复现性与因果链 |
| [seams.md](seams.md) | 引擎↔调用方全部接缝的精确契约与用法（含装配示例） | 要把引擎接进游戏 |
| [build-and-testing.md](build-and-testing.md) | 编译约束、测试布局与运行、如何扩展一个新子系统 | 要改引擎或加功能 |

## 硬约束速览

这些是引擎的承重墙，改动它们等于改引擎的语义：

1. **零反向依赖**：引擎**不得**引用任何调用方项目、不得出现具体势力名/人名/地名、不得硬编码数据路径。依赖方向恒为 `调用方 → 引擎`。
2. **唯一随机源**：随机只能走 `SimRNG`；引擎源码中**禁止出现 `new Random(`**。
3. **append-only 世界史**："发生过的事实"只增不改；在途消息是世界史的**投影**，不是独立队列。
4. **判定权在调用方**：`IImpactResolver`、`ITargetStateProvider`、`IMessageRouting`、`IPerceptionInterpreter`、`IResolutionFactory` 一律**必须注入**，引擎不提供默认实现。
5. **不静默降级**：缺配置、缺渠道表、重复登记、重复入队一律**报错**。
6. **可复现排序**：任何跨主体/跨事件的迭代顺序都必须**显式稳定排序**，禁止依赖字典枚举序或集合插入序。
7. **语言上限 C# 9**（`LangVersion=9`，`Nullable=disable`，`TreatWarningsAsErrors=true`）——见 [build-and-testing.md](build-and-testing.md)。

## 最小装配（示意）

引擎没有唯一的"入口类"，装配由调用方完成。典型链路：

```csharp
// 1) 数据入口（调用方给出路径；历法/日期由调用方自行派生，引擎不持有）
var paths    = new ExplicitGameDataPaths(seedPath);
var world    = SeedLoader.Load(seed: 42, paths);
var history  = new WorldHistory();
var entities = new EntityRegistry();

// 调参不在此列 —— 引擎不持有调参对象。投递渠道表等由调用方自己构造后注入 MessageBus。

// 2) 事件引擎（构造函数三参；目标有效性判定、玩家交互均已下沉调用方，引擎不接收）
var engine = new EventEngine(
    world, history, new WorldStateReader(world));
engine.MaxPendingPerFaction = 30;                     // 调用方可按 tick 密度覆盖

// 3) 投递与感知-决策闭环（渠道由调用方策略决定；DeliveryTable 自行 new 并 Add 规则）
var bus  = new MessageBus(history, myDeliveryTable, /* IMessageRouting */ routing, world.Seed);
var loop = new PerceptionDecisionLoop(engine, bus);   // 自动把 OnEventOccurred 接到 Publish

// 4) 推进：事件 + 投递 + 意图按 tick 推进
loop.AdvanceTo(tick: 90);
```

> ### ⚠ 这套装配**没有影响阶段**
>
> 上面的 `WorldState` / `EventEngine` / `MessageBus` / `PerceptionDecisionLoop`
> 是**栈一**。**它能跑、事件会落地、世界史会有记录——而世界不会变。**
> `PerceptionDecisionLoop` 里没有任何东西调用 `IImpactResolver`。
>
> ⚠ 原先这里还有一行 `new WorldTick(world, resolver)`——
> 它**建出来之后从未被使用**，`WorldTick` 已于 2026-09-30 标记 `[Obsolete]`。
>
> **要结算冲击请用栈二**（`ImpactPipeline` + `SimLoop`）——
> 装配形状见 [seams.md §4.1](seams.md)，决策依据见 [ADR-0015](adr-0015-two-parallel-stacks.md)。

各接口的完整签名与语义见 [seams.md](seams.md)。

## 代码位置

```
verify/ShadowEmpire.Sim.sln
├── ShadowEmpire.Sim/        引擎本体（44 个 .cs；不含 `NationState.cs` / `Stance.cs` —— 2026-XX 已迁至调用方层）
│   ├── ShadowEmpire.Sim.csproj
│   ├── ShadowEmpire.Sim.asmdef   Unity 调用方的程序集定义
│   └── *.cs
├── ShadowEmpire.Sim.Tests/  引擎测试（15 个 .cs：12 个含用例 + 3 个测试替身；110 个 [Fact]/[Theory]）
│   ├── ShadowEmpire.Sim.Tests.csproj
│   └── *.cs
└── docs/engine/             引擎开发文档（本目录）
```

引擎测试项目**不读任何数据文件**——判据是"删掉调用方的 `data/` 目录后，引擎测试必须全绿"。

## 术语速查

| 术语 | 英文/符号 | 含义 |
| --- | --- | --- |
| tick | tick | **引擎唯一的时间基元**，单调递增、无物理长度。所有事件时间字段一律用 tick；`WorldState.CurrentTick` |
| 天 | day | **调用方的派生量**（引擎里不存在，ADR-0001）。调用方自行派生，如 `day = floor(tick / ticks_per_day)` |
| 回合 | turn | **调用方的派生量**（引擎里不存在）。调用方自行把天折算成回合，如 `turn = day / TurnLengthDays` |
| 历法 | calendar | **调用方的派生量**（引擎里不存在）。绝对 tick ↔ 年月日由调用方换算；引擎不持有历法 |
| 决议 | `Resolution` | 决策的产出；含发起人、目标、条件、骨架、预定发生 tick |
| 计划态 | `PendingOccurrence` | 决议的持有可能态；可撤销、可挂起、可被取代 |
| 已发生事件 | `OccurredEvent` | 落地事实；append-only，不可撤 |
| 消息 | `Message` | 一条事件抵达**某一个**听众的副本；TArrive/Fidelity 独立 |
| 主体 | `IAgent` | **行为**切面：会决策的活体（最小集：`Id / Catalog / RngStream / OnPerception / TickIntent`） |
| 目标 | `ITarget` | **身份**切面：`string Id` 一个成员的引用壳（发起人 / 承受者 / 听众统一用它） |
| 感知账本 | ~~`PerceptionLedger`~~（已随「公共面纯化」迁出引擎） | 主体的私有记忆：记仇/计策模式/威胁 |
| 接缝 | seam | 引擎与调用方之间的接口契约；调用方实现，引擎注入 |
| 世界史 | `WorldHistory` | append-only 的因果节点 + 投递台账 |

> ⚠ **`IAgent` 与 `ITarget` 不是同一个东西，别合并。**
> 它们常指向同一批实体，但是**两个正交切面**：`ITarget` 只有 `string Id`（引擎只读它，
> 可退化成纯壳，地点也是 `ITarget`）；`IAgent` 是引擎**主动回调**的行为体（`int Id`，
> `Agent` 允许为 `null` 表示纯观察者）。"ITarget 收到影响后要反馈"这条推理不成立 ——
> 反馈的接收端是 `IAgent.OnPerception`，引擎从不回调 `ITarget`。
> 完整论证见 [03-decision-system.md §2.1.5](03-decision-system.md#215-iagent--itarget--两个切面不是同一个东西不要合并)。

## 沿革与命名（重要）

引擎在历史上曾作为某个具体游戏的内部模块开发，因此代码注释与类型名中保留了若干**历史命名**。阅读时请注意：

- **程序集名 `ShadowEmpire.Sim` 与命名空间 `ShadowEmpire.Sim` 是历史名**，与本项目当前定位无关，短期内不会变更（改名会破坏已有引用）。
- 注释里引用的 `ADR-0001`…`ADR-0019`、`control-manifest`、`agents/constraints.md`、`§15.x / §十六 / §二十二` 等**是引擎开发期的外部设计档案编号**，其中大部分不在本仓库内。本文档在引用它们时，都会同时**给出机制本身的说明**，不假设读者持有那些档案。
- csproj 顶部注释提到"Unity 6 / Unity 引用"的目标曾一度存在；**当前引擎是纯 .NET 类库**（`net8.0`），不含任何引擎/平台引用。

## 成熟度现状

- **已闭环并落地测试**：事件三段管道、条件系统、投递/感知闭环、决策缓存与行为节点、世界史与因果链、确定性随机。
- **已收口（ADR-0002）**：`IImpactResolver` 接缝与 `ImpactEvent` / `ImpactResult` 数据形状**留引擎**；其参考实现 `ImpactResolver` 与其余领域求解文件（势力力量、传播、涟漪、共振、人物生成、剧本等）**已整体迁出引擎**（见 [seams.md](seams.md#iimpactresolver) 与 [architecture.md](architecture.md) §5）。
- **登记待补（代码内明确标注）**：`ADR-0019` D4 的 `Partial` / `Retargeted` 两条目标撤回出口；`MessageBus` 的部分 D5/D6/D9/D10 能力（幕僚议程门槛、中断配额、事件 TTL、涟漪密度）。
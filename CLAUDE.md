# CLAUDE.md — ShadowEmpire.Sim 引擎

> 本文件是本仓库的**编码标准与架构约束入口**，供 AI 助手与新成员快速对齐。
> 深度内容在 [docs/engine/](docs/engine/)，本文件只写"改代码前必须知道的事"。
> **本文与代码冲突时以代码为准**，并请顺手修正 `docs/engine/`。

## 这是什么

本仓库是一套**确定性、可重放、无渲染**的世界模拟内核仓库(2026-10 起):
引擎为 **Rust 实现**,引擎语义与性能结论以它为基准;.NET/C# 侧是引擎的
**C# 镜像实现** —— **2026-12-10 曾归档,2026-12-12 起恢复维护**
(引擎算法改动恢复两侧同步,见下方维护纪律)。

| 侧 | 位置 | 角色 |
|---|---|---|
| **Rust 引擎** | `rust/sim`(零依赖 crate) | **引擎主实现**,新引擎特性在此**首发**,引擎语义、正确性与性能结论以它为基准;`games/ShadowEmpire.Bevy` 消费它,后继游戏特性在此独走 |
| **.NET 数据侧** | `verify/`(C#,.NET 8) | **引擎的 C# 镜像与快速验证环**(2026-12-12 恢复维护):机制测试 / 种子推演与对拍(`--verify` / `--climate`)/ 黄金向量对拍 —— build/test 秒级,引擎两侧改动后在这里快速确认没断 |

**维护纪律**(2026-12-10 归档,2026-12-12 恢复):
- **引擎算法两侧同步** —— `verify/ShadowEmpire.Sim`(C# 镜像)恢复同步维护:
  引擎算法改动先改 Rust,再镜像 C#,两侧测试全绿;黄金向量由
  `dotnet run --project verify/ParityDump` 重生成并提交 —— 向量变了而两侧
  测试不同绿 = 对拍断裂。C# benchmark 仍不属于当前 Rust 性能基线
  (性能结论只基于 Rust 实测)。
- **游戏层 Rust 独走** —— 后继游戏特性只落 Bevy 侧;`verify/ShadowEmpire.WarCore`(界河)
  已冻结,仅作为气候跨语言 golden 的生成器存在。
- 移植规约、映射表与显式差异见 [rust/PORTING.md](rust/PORTING.md);
  verify/ 目录的角色与命令清单见 [verify/README.md](verify/README.md)。

**引擎不是游戏**:不含 UI、渲染、存档、网络、音频,不持有任何游戏数据,也不知道任何势力名 / 人名 / 地名。

**引擎也不是应用**:它没有入口类、没有可执行程序,装配由调用方完成(见 [docs/engine/README.md](docs/engine/README.md) 最小装配)。
`verify/ShadowEmpire.Sim.sln` 只含引擎的 C# 镜像实现与其测试两个项目(快速验证环的底座)。
[`ShadowEmpire.AiFramework`](ShadowEmpire.AiFramework/README.md) 是调用方侧 C# LLM 库,留在仓库根,不属验证侧。

## 七条硬约束（承重墙，改动等于改引擎语义；Rust 侧同守，映射见 rust/PORTING.md）

| # | 约束 | 可 grep 验证 |
|---|---|---|
| 1 | **零反向依赖** —— 引擎不得 `using` 任何上层命名空间、不得 `ProjectReference` 外部项目、无 `PackageReference` | `rg "^\s*using\s+[A-Za-z0-9_.]+\." verify/ShadowEmpire.Sim \| rg -v "^\S+:\d+:\s*///" \| rg -v "using System"` → 0 命中 |
| 2 | **唯一随机源** —— 随机只走 `SimRNG`，禁 `new Random(` | `rg "new Random\(" verify/ShadowEmpire.Sim` → 0 命中 |
| 3 | **append-only 世界史** —— 发生过的事实只增不改；在途消息是世界史的**投影**，不是独立队列 | `rg "Update\|Delete\|Clear\|Remove" verify/ShadowEmpire.Sim/World/WorldHistory.cs` → 0 命中 |
| 4 | **判定权在调用方** —— `IImpactResolver` / `IMessageRouting` / `IAiDriver` / `IRoutePlanner` / `ITargetLookup` / `IActionTranslator` / `IStrategicScheduler` 等必须注入，引擎不给默认实现 | 见下方自检（**不要**再扫 `WorldTick.cs`，它已 `[Obsolete]`） |
| 5 | **不静默降级** —— 缺配置 / 缺渠道表 / 重复登记 / 重复入队 / 越界参数一律抛错 | `rg "SimConfigurationException"` 应有命中 |
| 6 | **可复现排序** —— 跨主体 / 跨事件迭代必须显式稳定排序，禁止依赖 `Dictionary` 枚举序或集合插入序 | 见下方"排序纪律" |
| 7 | **C# 9 上限** —— `LangVersion=9` + `Nullable=disable` + `TreatWarningsAsErrors=true` | 见"编译约束" |

### 边界自检（可复制运行，已验证）

```powershell
$e = "verify/ShadowEmpire.Sim"
# -H 强制输出路径前缀（单文件时 ripgrep 默认省略），第二段 rg 剔除纯注释行
function Ck($pattern, $path = $e) {
  @(rg -nH --no-heading $pattern $path | rg -v '^\S+:\d+:\s*(///|//|\*)')
}

Ck '^\s*using\s+[A-Za-z0-9_.]+\.' | rg -v 'using System'   # 外部命名空间   → 应 0
Ck 'new Random\('                                             # 唯一随机源     → 应 0
Ck 'DateTime\.(Now|UtcNow)|Environment\.TickCount'            # 真实时钟       → 应 0
Ck 'Update|Delete|Clear|Remove' "$e/World/WorldHistory.cs"   # append-only    → 应 0
Ck 'new (ImpactResolver|BuiltinAiDriver|EventEngine|MessageBus|PerceptionDecisionLoop|JsonLoader|SeedLoader)\('   # S-2 接缝不 new → 应 0
```

> ### ⚠ 别再用旧版那条 `Ck 'new ImpactResolver\(' "$e/Core/WorldTick.cs"`
>
> 它**恒返回 0，因此永远"通过"**——`WorldTick.cs` 里从来没有 `new ImpactResolver(`。
> 就算明天有人在里面写了一个，它也照样返回 0。
>
> **这是一条空洞的自检，和 C2 第一版「空摘要 vs 空摘要」是同一个毛病。**
>
> 判据：**一条 grep 自检如果不匹配任何东西，你要先确认它是"合规"还是"根本查不到东西"。**
> 上面的 S-2 版本扫**整个引擎**并列出全部已知具体实现类型，
> 所以它真的能发现 `new EventEngine(` 之类的新增违规。
>
> **本条已用注入法验证过**（不是"跑了一次看到 0"就算数）：
> 临时写入一个含 `new EventEngine()` 的探针文件 → 自检命中该行 → 删除探针 → 回到 0。
> **改动这条自检后，请重做这个注入验证。**

**必须剔除注释行**——本仓库大量注释在讨论规则本身，直接 `rg` 会误报：

| 模式 | 直接 rg | 剔除注释后 |
|---|---|---|
| `new Random\(` | 1 处（`SimRNG.cs` 注释里写"禁止 `new Random(`"） | **0** |
| `Update\|Delete\|Clear\|Remove` in `WorldHistory.cs` | 2 处（都是"不得出现…"的注释） | **0** |
| `data/(seed\|tuning)` | 7 处 | **1**（见下） |

> **`data/(seed|tuning)` 的 1 处真实命中**：`MessageDelivery.cs:227` 的异常消息
> `"投递参数表缺渠道 … 请检查 data/tuning 的 delivery 段"`。
> 它是给运维看的报错文案，不用于读写文件，与硬约束 5「不静默降级」一致，
> 故保留；但它确实让引擎字符串里出现了调用方路径布局——若将来收紧判据，优先改这一处。
> 其余 6 处命中均为 `///` 注释或 csproj 头注，不构成违规。

## 编译约束

`ShadowEmpire.Sim.csproj` 与 `.Tests.csproj` 共享：

| 项 | 值 | 后果 |
|---|---|---|
| `TargetFramework` | `net8.0` | — |
| `LangVersion` | **`9`** | 禁用 C# 10+ 语法：`record struct` / file-scoped namespace / `required` / 集合表达式 `[...]` |
| `Nullable` | **`disable`** | 禁用 `string?` 可空标注与 `!` 抑制符 |
| `TreatWarningsAsErrors` | **`true`** | **任何警告都会让构建失败** |
| `NoWarn` | `CS1591` | 仅抑制"缺少 XML 注释" |
| 外部依赖 | **无** | 不得添加 `PackageReference` |

> **调用方侧补充**：[`ShadowEmpire.AiFramework`](ShadowEmpire.AiFramework/README.md) 是引擎的**消费者**
> （调用方侧库，不是引擎的一部分），封装 LLamaSharp 驱动的 LLM 决策、模型自动定位与可观测降级。
> 它**允许**有 `PackageReference` —— 硬约束 1 只约束 `ShadowEmpire.Sim`。
> 引擎侧因此仍满足「零 vendor 类型」：LLamaSharp 类型止步于该库内部。
> ⚠ 它**不在** `verify/ShadowEmpire.Sim.sln` 里（该 sln 只含引擎的 C# 镜像与引擎测试）。

**最常见的构建失败**：未使用的私有字段 / 未使用的方法参数。加接缝参数但暂不消费时，用 `_` 前缀命名或显式消费。

`LangVersion=9` 不得擅自放宽——沿革理由见 [docs/engine/build-and-testing.md](docs/engine/build-and-testing.md) §3。

## 构建与测试

在仓库根目录执行：

```powershell
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln

dotnet test verify/ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~ImpactResolverSeamTests"
dotnet test verify/ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~PerceptionDecisionBridgeTests"
```

- `dotnet test` 会自动先构建，改完代码不必手动 `build`。
- 期望输出 `Failed: 0`。**用例总数随迭代变化，请以实际运行输出为准**（`docs/engine/` 里的计数可能滞后）。
- 还原报 NuGet 审核错误时追加 `-p:NuGetAudit=false`。
- **不要用 `--filter "DisplayName~中文"`**：本项目没有任何 `[Fact(DisplayName=…)]`，xUnit 回落到 `命名空间.类.方法`，中文关键字过滤会**静默匹配 0 个用例**并"通过"。要按主题筛就用 `FullyQualifiedName~<类名>`。

### 测试纪律（两套测试的分工）

| | 引擎测试 `ShadowEmpire.Sim.Tests` | 游戏测试（调用方侧）|
|---|---|---|
| **测什么** | **只测机制**：事件三段管道、条件求值、调度器、世界状态读取 | 游戏数据与游戏行为：seed / tuning、势力口径、剧本回归 |
| **读数据文件** | **绝不** | 读 |
| **依赖具体势力名 / 数值** | **绝不**，用 `"a"` / `"b"` 中性 id | 依赖 |

**唯一判定标准**：把调用方整个数据目录删掉，`ShadowEmpire.Sim.Tests` 仍须全绿。任何让这条判据失败的新测试，都是在把游戏内容漏进引擎。

引擎**不提供接缝的默认实现**，所以测试必须自己写替身。现有公共替身在 [TestWorldState.cs](verify/ShadowEmpire.Sim.Tests/TestWorldState.cs)（`WorldState` 抽象基类的最小实现）与 [TestTarget.cs](verify/ShadowEmpire.Sim.Tests/TestTarget.cs)（`ITarget` 桩）；其余接缝替身以内联私有类写在各自测试文件里（如 [PerceptionDecisionBridgeTests.cs](verify/ShadowEmpire.Sim.Tests/PerceptionDecisionBridgeTests.cs) 的 `FixedRouting` / `UnreachableFor`）。

> 原 `TestTargetStates.cs`（`AlwaysValidTargets` / `ScriptedTargetStates`）已随 `ITargetStateProvider` 一并移出引擎——`EventEngine` 构造函数现为 `EventEngine(world, history, reader)` 三参，不再接收该接缝。写新测试时**不要**再找这个文件。

替身可写字面量但**不得读文件**；用 `Calls` 计数器把"引擎是否按契约调用了我"变成可断言事实。

## 分层与依赖方向

引擎按"离世界真相的远近"分层，**上层可调下层，下层禁止反向依赖**：

```
J 装配层    WorldTick(已 Obsolete) · SeedLoader · JsonLoader
I 调用方接缝  IGameDataPaths · IImpactResolver · IMessageRouting · IRoutePlanner
            IAiDriver · ITargetLookup · IActionTranslator · IStrategicScheduler
            IStrategicCadence · IEntityRegistry · IFieldBinder · IEventFormatter/Classifier
E 投递与感知 MessageBus · MessageDelivery · EventRouter · PerceptionViewCache
D 事件管道  EventEngine · EventSkeleton · PendingOccurrence · ImpactPipeline
C 条件系统  Conditions · ConditionEvaluator · ConditionCombinators · PathCondition
B 世界状态  WorldState · SimWorld · WorldFact · RelationKey
A 基础      SimRNG · WorldHistory · Enums · SimLoop · ImpactTypes
```

> **已迁出引擎的接缝与数据模型**（源码中仅剩注释留痕，勿再按它们写代码）：
> - 接缝：`ITargetStateProvider`（引擎不评估目标是否有效）、`IResolutionFactory`、
>   `IPerceptionInterpreter`（现为 `IPerceptionViewCache`）
> - 数据模型：`TuningParams`（119 字段、引擎消费 0，连带 `IGameDataPaths.TuningPath` 与
>   `JsonLoader.LoadTuning` 一起删除）、`NationField`（势力字段名常量表 —— 字段名现由调用方自定）、
>   `ImpactResult` 的 14 个具名字段（现为 `IReadOnlyList<FieldChange>`，键由调用方定义）

完整逐文件手册见 [docs/engine/architecture.md](docs/engine/architecture.md) §3。

### 三大系统职责切分

| 系统 | 唯一职责 | **不应做**的事 |
|---|---|---|
| **世界状态** `SimWorld` | 持有"发生过什么"和"正在存在什么"，只读视图 + 写入通道 | 自己跑决策、自己派发消息、自己消耗 PRNG |
| **事件/消息** `EventRouter` · `MessageBus` | 让在途事件按规则到达目标主体 | 改变世界状态（`QueueId → 状态投影` 除外）、自身决策 |
| **决策** `IAiDriver` · `BuiltinAiDriver` | 给定主体 + 世界视图 → 产出 `Action` | 偷改世界状态、越过路由直接调其他主体 |

三者唯一的耦合点是 **Sim Loop**（六阶段：路由 → 感知 → 战术决策 → 影响 → 战略决策 → 衰变）。

## 接缝纪律

| # | 纪律 | 后果 |
|---|---|---|
| **S-1** | 接缝**必须注入**，不注入 = **编译不过** | 而非静默退化到引擎自带算法 |
| **S-2** | 引擎侧编排代码**不得 `new` 任何具体实现** | 可 grep 检查 |
| **S-3** | 引擎**不提供默认实现** | 换人 = 换注入对象，不改引擎代码 |

违反 S-1 的唯一合法理由：**这个信息引擎真的自己知道**（如 `WorldState`、`ResolvedTick`）。其余一律走接缝。

完整契约、数据形状与扩写指引见 [docs/engine/seams.md](docs/engine/seams.md)。

## 确定性纪律

### 唯一时间基元

引擎**只认 tick**（单调递增、无物理长度）。`day` / `turn` / 历法**是调用方的派生量，引擎里不存在**（ADR-0001）。引擎不持有历法、不注入历法。

### 唯一随机源与分域流

`SimRNG`（sfc32）按 `(worldSeed, streamName)` 派生独立流。**引擎自己建的流只有三种**：

| streamName | 用途 | 位置 |
|---|---|---|
| `tiebreak.<pendingId>` | 同 tick 计划的 `Tiebreak` 取定 | [EventEngine.cs](verify/ShadowEmpire.Sim/Events/EventEngine.cs) `DrawTiebreak` |
| `deliver.<listenerId>` | 消息投递抽样 | [MessageBus.cs](verify/ShadowEmpire.Sim/Events/MessageBus.cs) |
| `agent.<agentId>.<streamName>` | 主体分域（由 `SimRngWarmer.Prime` 预热） | [SimRngWarmer.cs](verify/ShadowEmpire.Sim/Core/SimRngWarmer.cs) |

> 第三个的**域名由调用方定**——引擎不规定 `routing` / `perception` / `impact` 之类。`verify/ShadowEmpire.Demo.CoalHill/CourtAgent.cs:41` 每个主体只租了一条 `agent.<id>.<name>`，那只是 demo 的选择。
> `SimRngWarmer.Prime` 只触发构造、不调 `NextRaw()`，因此**预热不消耗熵**，且对同一 `(agentId, streamName)` 幂等。

**分域流必须长期持有，不可每次调用重建** —— 重建即破坏可复现性。

### 排序纪律

每个跨主体 / 跨事件的遍历点都要显式排序。已知排序键：

- `WorldHistory.DueMessages` → `(tArrive, listenerId 序数, eventId)`
- 动作队列 → `(tick, seq)` 升序，`seq` 是入队序
- 同一 tick 到期计划 → 三键稳定序：`ScheduledTick` 升序 → `Tiebreak` 升序 → `Id` 升序（兜底保证全序）。`Tiebreak` **在创建时取定**，与运行次数无关

**每个排序点都应配一个"不得依赖插入序"的检验**：多注册一个无关 listener，其余消息的处理次序必须逐位不变。

### 禁用清单

- 真实时钟：`DateTime.Now` / `DateTime.UtcNow` / `Environment.TickCount`
- `new Random(` —— 一律走 `SimRNG`
- `WorldHistory` 上的 `Update` / `Delete` / `Clear` / `Remove`
- 在引擎编排代码里 `new` 具体实现

## 条件系统纪律

- `ICondition` 管语义、`WorldContext` 管强类型查询、`PathCondition` / `PathResolver` 是**唯一**认识路径字符串的地方
- **`WorldContext` 不得加 `TryRead(string)`** —— 只暴露强类型方法；加路径解析器会把扩展性锁死在"路径字符串 + double"的天花板下
- 新增条件 = **新增一个 `ICondition` 实现类**，不要往 `PathCondition.Compare` 加算子
- `ConditionStatus.Unknown` 是**结构性破坏信号**（目标不存在 / 情报未探知 / 数据缺失），引擎据此判 `Cancelled` 而非 `Waiting`
- `ICondition` 实现必须：**纯函数**、**不消耗 PRNG**、不改 `ctx`

## 通用性纪律

**引擎只认机制，不认任何一款游戏的词汇。** 这条与"只认 tick"同级：tick 是唯一时间基元，
而**势力字段名、数值调参、渠道配置、历法**统统不在引擎里。

| 通用性纪律 | 正确做法 | 反例（2026-09 已删除） |
|---|---|---|
| 字段名由**调用方自定** | `WorldContext.TryGetNationValue(id, "我的字段名", out v)`，引擎按字符串反射 | `NationField.FactionHawkPower` —— 引擎预设了鹰/鸽派 |
| 数值调参不在引擎 | 调用方在自己的 `IImpactResolver` 里加载并使用 | `TuningParams` —— 119 个 `FengShengK` / `EthnicCoef_*` / `CanguPolicyModifierScale` |
| 路径由调用方给 | `IGameDataPaths` 只留 `SeedPath` | `TuningPath` —— 引擎从不读 |
| 引擎只暴露**通用原语** | `JsonLoader.GetDouble / GetInt / Require / ParseEnum` | `JsonLoader.LoadTuning` —— 引擎持有调参 JSON 的结构知识 |
| 变化以**调用方命名的键**承载 | `ImpactResult.Changes = new[] { new FieldChange("我的字段", before, after) }` | `ImpactResult.PrevHawk / NewHawk / FengSheng …` —— 引擎把某一游戏的字段名写进世界史事实键 |
| 标签是**不透明字符串** | `Verdict` / `Outcome` / `Prototype` 只是 `string`，取值域由调用方定 | 引擎侧枚举 + 文档注释里列出 9 个具体游戏事件名 |

**判据**：换一个政治模型完全不同的游戏接入，**引擎应零改动**。
新增任何 public 字段/类型前，先问：这个名字换一个游戏还成立吗？

## 修改代码前检查清单

```
□ 引入了调用方依赖？（using 调用方命名空间 / ProjectReference）—— 禁止
□ 硬编码了游戏数据路径或具体势力名？—— 禁止
□ 新增的 public 字段/类型，换一个游戏还成立吗？—— 不成立就别进引擎（见「通用性纪律」）
□ 用了 C# 10+ 语法或可空引用标注？—— 禁止（LangVersion=9 / Nullable disable）
□ 引入了新的外部包？—— 禁止
□ 新增随机调用走了分域流且流被持久持有？
□ 新增批量处理显式排序且与插入序无关？
□ 往 WorldHistory 加了 Update/Delete/Clear/Remove？—— 禁止
□ 在编排代码里 new 了具体实现？—— 走接缝
□ 新增开关是否静默降级了？—— 缺表/重复登记/越界一律抛错
□ 补了测试（不读文件、不依赖势力名）？
□ 更新了 docs/engine/ 的对应章节？
□ 构建通过？（TreatWarningsAsErrors=true，警告即失败）
```

## 文档索引

| 文档 | 内容 |
|---|---|
| [docs/engine/README.md](docs/engine/README.md) | 引擎是什么/不是什么、硬约束速览、最小装配、术语、沿革与命名 |
| [docs/engine/architecture.md](docs/engine/architecture.md) | 分层图、依赖铁律、逐文件模块手册 |
| [docs/engine/seams.md](docs/engine/seams.md) | 接缝契约、数据形状、装配示例、扩写指引 |
| [docs/engine/build-and-testing.md](docs/engine/build-and-testing.md) | 编译约束、测试体系、二次开发、边界检查 |
| [docs/engine/time-and-determinism.md](docs/engine/time-and-determinism.md) | tick 模型、分域流、稳定排序清单 |
| [docs/engine/00-index.md](docs/engine/00-index.md) | 三大系统（事件消息 / 决策 / 世界状态）+ Sim Loop 的设计索引 |
| [adr-0009~0016](docs/engine/00-index.md) | 架构决策记录（0013 主体记忆 / 0014 两层传播模型为**草案**；0015 两条并行管线 / 0016 事实流分层保留） |

## ⚠ 装配前必读：引擎有**两条并行管线**

| | 栈一（`WorldState` 系） | **栈二（`SimWorld` 系）** |
|---|---|---|
| 世界 | `WorldState`（abstract，调用方实现） | `SimWorld`（sealed，引擎实现） |
| 事件/消息 | `EventEngine` · `MessageBus` · `PerceptionDecisionLoop` | `EventRouter` · `InFlightQueue` |
| 动作与结算 | — | `ActionSubmitter` · **`ImpactPipeline`** |
| 循环 | 三段 | **`SimLoop` 六阶段**（含 LLM 战略层） |
| **`IImpactResolver` 会被调用** | ❌ **不会** | ✅ |
| 延后调度 `ScheduledTick` | ✅ | ❌ 需调用方自建待办队列 |
| 条件系统 / `IFieldBinder` | ✅ | ❌ |
| 活体调用方 | `demos/…Demo.CoalHill` | **`games/…WarCore`（《界河》）** |

> ⚠ **装错不报错**：栈一能跑、事件落地、世界史有记录，**而世界不变**。
> 失败是静默的，且世界史计数仍在增长——只看条数会以为它在工作。
>
> 警告写在 [docs/engine/seams.md](docs/engine/seams.md) §4 开头，栈二最小装配见 §4.1，
> 决策依据见 [ADR-0015](docs/engine/adr-0015-two-parallel-stacks.md)。

## 沿革留痕（阅读代码时的陷阱）

- **程序集名与命名空间 `ShadowEmpire.Sim` 是历史名**，与本项目当前内容无对应关系，短期内不变（改名破坏引用）
- 注释里的 `ADR-0001`…`ADR-0019`、`control-manifest`、`§十五.x` 是**引擎开发期的外部档案编号**，多数不在本仓库内。本文档集在引用时会同时自述机制
- csproj 头部关于 "Unity 6" 的目标曾一度存在；**当前是纯 .NET 类库**，不含任何引擎 / 平台引用
- `docs/engine/` 中部分模块清单与用例计数可能**滞后于代码**。以 `ShadowEmpire.Sim/*.cs` 的实际文件为准

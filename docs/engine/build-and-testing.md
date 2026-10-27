# 测试、构建与二次开发指南

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第五册（末册）。
> 阅读顺序：[README](README.md) → [架构与模块手册](architecture.md) → [时间与确定性模型](time-and-determinism.md) → [接缝契约 API 参考](seams.md) → **本文**。

---

## 1. 环境与前提

| 项 | 值 | 说明 |
|---|---|---|
| 目标框架 | `net8.0` | 引擎与引擎测试均为 `net8.0` |
| 语言版本 | **C# 9** | 硬锁，见 [§3](#3-编译约束) |
| 可用 SDK | .NET SDK **10.0.401** | 唯一安装版本；能构建 `net8.0` 目标（需要 `net8.0` targeting pack） |
| 测试框架 | xUnit | `xunit 2.9.2` + `Microsoft.NET.Test.Sdk 17.11.1` |
| 解决方案 | `verify/ShadowEmpire.Sim.sln` | 只含引擎与引擎测试两个项目（见 [§2](#2-解决方案结构)） |

> Godot 客户端(`ShadowEmpire.WarGodot`,4.7.2 mono)已于 2026-10-27 移除 ——
> 前端线归 Bevy(`games/ShadowEmpire.Bevy`),引擎自始不依赖它。

**引擎零外部包依赖**：`ShadowEmpire.Sim.csproj` **没有** `PackageReference`、没有 `ProjectReference`。这是可 CI 检查的硬约束（见 [§8](#8-引擎调用方边界检查)）。

> **NuGet 源注意**：本机内网源 `nuget.kudi.repos` 可能不可达。若还原失败，检查项目内的 `nuget.config`（曾清空以走 nuget.org + 编辑器本地 `nupkgs`）。旧式项目还原时可能需要 `-p:NuGetAudit=false`。

---

## 2. 解决方案结构

本仓库的 [verify/ShadowEmpire.Sim.sln](../../verify/ShadowEmpire.Sim.sln) 只含引擎两个项目：

```
verify/ShadowEmpire.Sim.sln
├── ShadowEmpire.Sim             ← 引擎（类库，纯逻辑）
└── ShadowEmpire.Sim.Tests       ← 引擎测试（xUnit）
```

**与调用方的关系**：本仓库是**独立仓库、独立类库**，没有入口类、没有可执行程序。调用方在自己的解决方案里用 `ProjectReference` 或程序集引用引入本引擎，装配由调用方完成（最小装配见 [seams.md §4](seams.md#4-最小装配示例)）。

依赖方向（铁律）：

```
        <调用方>.Tests ──▶ <调用方> ──▶ ShadowEmpire.Sim
                                          ▲
         ShadowEmpire.Sim.Tests ─────────┘
```

**规则**：

- 调用方 → `ShadowEmpire.Sim`：**唯一允许的跨层方向**。
- `ShadowEmpire.Sim` → 任何项目：**禁止**（零出边）。引擎不认识调用方。
- 两个测试项目各自引用自己那一层。

**目录分工**：

| 位置 | 内容 |
|---|---|
| `ShadowEmpire.Sim/*.cs` | 引擎全部源码（44 个 `.cs`） |
| `ShadowEmpire.Sim.Tests/*.cs` | 引擎测试（15 个 `.cs`：12 个含用例 + 3 个测试替身） |
| `ShadowEmpire.Sim.asmdef` | 程序集定义（`noEngineReferences: true`；为沿革保留，纯 .NET 构建不消费它） |

**数据不在引擎侧**：引擎不持有任何种子 / 调参 JSON。调用方数据文件通过 `IGameDataPaths` 注入。这正是 [§5.3 判据](#53-判据删掉调用方数据引擎测试仍须全绿) 的前提。

---

## 3. 编译约束

`ShadowEmpire.Sim.csproj` 与 `.Tests.csproj` **共享同一组约束**（见 [csproj](../../verify/ShadowEmpire.Sim/ShadowEmpire.Sim.csproj#L43-L52)）：

| 约束 | 值 | 后果 |
|---|---|---|
| `TargetFramework` | `net8.0` | — |
| `LangVersion` | **`9`** | **不得使用** `record struct` / file-scoped namespace / `required` / 集合表达式 / 目标类型 `new` 以外的 C# 10+ 语法 |
| `Nullable` | **`disable`** | 不得使用 `?` 可空引用标注、`!` 抑制符 |
| `TreatWarningsAsErrors` | **`true`** | **任何警告都会让构建失败** |
| `NoWarn` | `CS1591` | 仅抑制"缺少 XML 文档注释" |
| 外部依赖 | 无 | 不得添加 `PackageReference` |

**`LangVersion=9` 的理由（沿革）**：原设计目标引擎是 Unity 6，其 C# 上限取决于 Player Settings 的 API Compatibility。9 是所有 Unity 版本都能接受的下界，故今天写的代码保证能在 Unity 6 编译。**升级触发器**：实测 Unity 6 的 API Compatibility 后，若 ≥ C# 10，**必须先改 ADR-0003 D2 的理由，再改这个属性——不得只动一个**。

> ⚠️ 注意：当前仓库中 `sim` **不再被 Unity 引用**(Unity 时代之后曾长期作为纯 .NET 类库 + Godot 客户端;Godot 前端亦已于 2026-10-27 移除,前端线归 Bevy)。`csproj` 头部注释里关于 Unity 6 的表述属**沿革留痕**，不是当前事实。但 `LangVersion=9` 仍是生效的硬约束，不要据此擅自放宽。

**`TreatWarningsAsErrors=true` 的实战影响**：最常见的失败原因是**未使用的私有字段 / 未使用的方法参数**（如 `private readonly` 注入但未消费）。加接缝参数时若暂不消费，用 `_` 前缀命名或显式消费。

---

## 4. 常用命令

在本仓库根目录执行：

```powershell
# 还原 + 构建整个解决方案
dotnet build verify/ShadowEmpire.Sim.sln

# 只构建引擎
dotnet build ShadowEmpire.Sim/ShadowEmpire.Sim.csproj

# 跑引擎测试（判据所在）
dotnet test verify/ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj

# 跑全部测试
dotnet test verify/ShadowEmpire.Sim.sln

# 只跑某个测试类
dotnet test verify/ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~SameTickOrderingTests"
```

**注意**：

- `dotnet test` 会自动先构建；改完代码不必手动 `build`。
- 输出中 `Passed! - Failed: 0, Passed: N` 是判据依据。**引擎测试的期望基线是 `Failed: 0`**。
- 若还原报 NuGet 审核相关错误，追加 `-p:NuGetAudit=false`。
- **不要用 `--filter "DisplayName~中文"`**：本项目没有任何 `[Fact(DisplayName=…)]`，xUnit 回落到 `命名空间.类.方法`，中文关键字过滤会**静默匹配 0 个用例并"通过"**。要按主题筛就用 `FullyQualifiedName~<类名>`。

---

## 5. 测试体系

### 5.1 规模与基线

| 项目 | 测试文件 | `[Fact]`/`[Theory]` 数 |
|---|---|---|
| `ShadowEmpire.Sim.Tests` | 12 含用例 + 3 替身（`TestWorldState` / `TestTarget` / `TestNationState`，0 用例） | **110** |

`[Theory]` 会按 `InlineData` 展开，故**实际执行用例数可能 ≥ 静态计数**。以 `dotnet test` 的实际输出为准。

> **计数基准（2026-09-28 实测）**：`dotnet test verify/ShadowEmpire.Sim.sln` → `Failed: 0, Passed: 110`，约 90ms。
> 其中 5 个为重建的 `SameTickOrderingTests`（守硬约束 6 的同 tick 稳定序）。
> 本表随迭代变动，改动测试后请同步更新此处，或直接运行 `dotnet test` 取实际值。

> **公共面纯化的连带影响**：多批领域规格测试（`v054_v060_ModuleTests` / `PropagationEngineTests` / `ScriptLibraryTests` / `PersonGeneratorTests` / `FactionDissensionTests` / `NpcRosterTests` / `SuccessionSystemTests` / `EventEngineScenarioTests` 等）已随「公共面纯化」**迁出引擎**，对应的 `FactionRoster` / `NpcCard` / `NationState` / `Stance` / `AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` 等领域类型也一并迁出。**当前引擎测试数 = 110**，以 `dotnet test` 实际输出为准。

### 5.2 两套测试的分工（硬纪律）

写在同一处（[ShadowEmpire.Sim.Tests.csproj](../../verify/ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj#L4-L15) 头注）：

| | 引擎测试 `ShadowEmpire.Sim.Tests` | 游戏测试（调用方侧，不在本仓库） |
|---|---|---|
| **测什么** | **只测机制**：事件三段管道、条件求值、调度器、世界状态读取 | **游戏数据与游戏行为**：seed / tuning 加载、势力口径、剧本回归 |
| **读数据文件吗** | **不读任何数据文件** | 读 |
| **依赖具体势力名 / 数值吗** | **不依赖** | 依赖 |

**违反这条纪律的典型表现**：引擎测试里出现 `"iron"` / `"sakura"` 这类具体势力 id，或 `File.ReadAllText("...json")`。这类断言**必须**搬到游戏测试项目。

### 5.3 判据：删掉调用方数据，引擎测试仍须全绿

> **把调用方的整个数据目录（seed / tuning 等 JSON 资产）删掉，`ShadowEmpire.Sim.Tests` 仍须全绿。**

这是引擎/调用方解耦是否真实成立的**单一判定标准**。它同时验证两件事：引擎不读数据文件、引擎不隐含默认路径。任何让这条判据失败的新测试，都是在把游戏内容漏进引擎。

### 5.4 测试替身怎么写

引擎**不提供接缝的默认实现**（承 [接缝纪律 S-3](seams.md)），所以引擎测试必须自己写替身。

现有公共替身只有两个，放在独立 `.cs` 文件里共用：

| 替身 | 文件 | 替的是什么 |
|---|---|---|
| `TestWorldState` | [TestWorldState.cs](../../verify/ShadowEmpire.Sim.Tests/TestWorldState.cs) | `WorldState` 抽象基类的最小实现 |
| `TestTarget` | [TestTarget.cs](../../verify/ShadowEmpire.Sim.Tests/TestTarget.cs) | `ITarget` 桩 |

其余接缝替身一律**以内联私有类写在各自测试文件里**——例如 [PerceptionDecisionBridgeTests.cs](../../verify/ShadowEmpire.Sim.Tests/PerceptionDecisionBridgeTests.cs) 里的 `FixedRouting`（固定路由）与 `UnreachableFor`（永远不可达目标）。

> 原 `TestTargetStates.cs`（`AlwaysValidTargets` / `ScriptedTargetStates`）已随 `ITargetStateProvider` 移出引擎——`EventEngine` 构造函数现为三参，不再接收目标接缝。写新测试时**不要**再找这个文件。

**要点**：

- 替身放在**独立的 `.cs` 文件**里（不要塞进用例文件），共用。
- 替身里可以写**字面量数据**（测试允许），但**不得读文件**。
- 用 `Calls` 这类计数器把"引擎是否按契约调用了我"变成可断言的事实——这是验证接缝对称性（如复合目标"两方都问一遍"）最直接的手段。

### 5.5 覆盖地图

| 测试文件 | 用例 | 覆盖对象 |
|---|---|---|
`TestSimLoopCouncil.cs` | 15 | 六阶段 Sim Loop + 朝会状态机（view 冻结 / 并行等待 / 动作合并落地）
`PerceptionDecisionBridgeTests.cs` | 12 | 双相位 tick 闭环 T1–T8：投递 → 感知 → 决议；保密门、自涉豁免、渠道不可达、到达时序、因果链
`TestEventMessageSystem.cs` | 12 | 消息信封、`PayloadRef` 位模式、去重键 `(MessageId, RecipientId)`、同 seed 回放得同 `MessageId`
`TestWorldStateSystem.cs` | 12 | `SimWorld` append-only 事实流、`WorldView` 投影与冻结、`CausalChain`
`TestDecisionCaches.cs` | 11 | `IDecisionCache` / `ITargetProfileCache` 的缓存语义与失效
`TestImpactPipeline.cs` | 11 | 动作 → `ImpactEvent` → `IImpactResolver` → 事实流的桥接
`TestBehaviorNodes.cs` | 10 | `BehaviorNodes` / `RelationDrivenNode` / `BuiltinAiDriver`
`TestPerformancePrimitives.cs` | 8 | `SimRngWarmer`、`PerceptionViewCache`、`TickScopedViewCache` 等热路径原语
`TestAgentRegistry.cs` | 5 | `IAgentRegistry` 注册与 LLM 候选筛选
`SameTickOrderingTests.cs` | 5 | **硬约束 6**：同 tick 到期计划按 `ScheduledTick → Tiebreak → Id` 稳定序；同种子两次装配逐位相同；Tiebreak 创建时取定；Id 兜底全序；插入异 tick 计划不扰动同 tick 子集
`TestRelationKey.cs` | 5 | 对称关系键 `ulong` 的对称性与哈希一致性
`ImpactResolverSeamTests.cs` | 4 | `IImpactResolver` 接缝纪律（不注入即抛错、判定权可换人；用脚本化 resolver，不依赖已迁出的参考实现）

**测试替身（0 用例）**：`TestWorldState.cs`（`WorldState` 抽象基类最小实现）· `TestTarget.cs`（`ITarget` 桩）· `TestNationState.cs`（势力状态桩，4 个中性字段 `alpha` / `beta` / `gamma` / `delta`——**故意不用游戏词汇**，以证明引擎按调用方给的任意名字反射）

> **已移出引擎的测试**：`EventEngineScenarioTests` / `CompositeTargetTests` / `TargetRetractionTests` / `TestTargetStates` 随 `RefKind` / `TargetRole` / `ITargetStateProvider` 下沉一并删除——`EventEngine` 构造函数现为三参，不再接收目标接缝。
> 领域规格测试行（`PropagationEngineTests` / `FactionDissensionTests` / `PersonGeneratorTests` / `ScriptLibraryTests` / `NpcRosterTests` / `SuccessionSystemTests` / `FactionEmergenceTests` / `AutonomousDecisionTests` / `v054_v060_*` 等）已随「公共面纯化」迁出引擎，见 [§5.1](#51-规模与基线)。

---

## 6. 如何写一个新的引擎测试

### 6.1 三条原则

1. **不读文件**——所有输入在代码里构造（`new TestWorldState(seed: N)` / 字面量 tuning / 替身接缝）。
2. **不断言具体势力名或游戏数值**——用 `"a"` / `"b"` 这类中性 id。
3. **可复现**——需要随机时显式给 `worldSeed` 字面量；跨两次运行做同一断言。

### 6.2 最小骨架

骨架与 [SameTickOrderingTests.cs](../../verify/ShadowEmpire.Sim.Tests/SameTickOrderingTests.cs) 的现有写法一致（`EventEngine` 为**三参构造**，`Resolution` **没有** `Priority` / `Interruptible`）：

```csharp
using System.Collections.Generic;
using ShadowEmpire.Sim;
using Xunit;

namespace ShadowEmpire.Sim.Tests
{
    public class MyNewMechanismTests
    {
        // ---- 装配（不读文件）----
        // WorldState 是 abstract 基类,测试需用具体实现 —— 见 ShadowEmpire.Sim.Tests/TestWorldState.cs。
        private static EventEngine NewEngine(int seed)
        {
            var world   = new TestWorldState(seed);
            var history = new WorldHistory();
            var reader  = new WorldStateReader(world);
            return new EventEngine(world, history, reader);   // 三参，无第四个接缝
        }

        private static Resolution MakeResolution(string tag, int scheduledTick)
        {
            return new Resolution
            {
                ResolvedTick   = 0,
                ScheduledTick  = scheduledTick,
                Initiator      = new TestTarget("a"),
                Targets        = new List<ITarget>(),
                Conditions     = new ConditionSet { Mode = ConditionMode.All },
                Skeleton       = new EventSkeleton
                {
                    EventType   = "Ordering",
                    Secrecy     = 0,
                    Level       = 0,
                    Description = tag,
                },
                Outcome        = ResolutionOutcome.Passed,
                Status         = ResolutionStatus.Waiting,
            };
        }

        [Fact]
        public void 同一tick到期的多条计划_处理序由三键决定且可复现()
        {
            var engine = NewEngine(seed: 42);

            // ---- 提交两条同一 tick 到期的计划 ----
            var a = engine.SubmitResolution(MakeResolution("a-ev", scheduledTick: 10));
            var b = engine.SubmitResolution(MakeResolution("b-ev", scheduledTick: 10));

            // ---- 断言：Tiebreak 在创建时取定，与推进次数无关 ----
            var aTiebreak = a.Tiebreak;
            var bTiebreak = b.Tiebreak;
            Assert.NotEqual(aTiebreak, bTiebreak);

            engine.AdvanceTo(5);                 // 未到期的一次推进
            Assert.Equal(aTiebreak, a.Tiebreak);
            Assert.Equal(bTiebreak, b.Tiebreak);

            // ---- 断言：顺序只由 ScheduledTick → Tiebreak → Id 三键决定 ----
            // 引擎不判"谁更重要"——没有 Priority，也没有 Interruptible
            var expected = aTiebreak <= bTiebreak ? a : b;

            var produced = engine.AdvanceTo(10);
            Assert.Equal(2, produced.Count);
            Assert.Equal(expected.FromResolution, produced[0].FromResolution);
        }
    }
}
```

**要点**：

- `Resolution` 上**没有** `Priority` / `Interruptible` 字段——同 tick 顺序不由它们决定（见 [time-and-determinism.md §3.4 ②](time-and-determinism.md#34-稳定排序清单)）。
- `EventEngine` **没有** `CheckIntervalTicks`、也没有 `OnPlayerConfirmationRequested`——检查点复检与玩家确认已迁出引擎（2026-09）。
- 唯一可调的公开旋钮是 `MaxPendingPerFaction`（默认 30）。

### 6.3 复现性断言怎么写

同种子跑两遍、逐位比对的写法（详见 [time-and-determinism.md §5](time-and-determinism.md)）：

```csharp
[Fact]
public void 同种子两次装配_世界史逐节点相同()
{
    var first  = RunScenario(seed: 999);
    var second = RunScenario(seed: 999);

    Assert.Equal(first.Count, second.Count);
    for (int i = 0; i < first.Count; i++)
    {
        Assert.Equal(first[i].TickNumber, second[i].TickNumber);
        Assert.Equal(first[i].EventType,  second[i].EventType);
        Assert.Equal(first[i].Description, second[i].Description);
        Assert.Equal(first[i].CauseIds,   second[i].CauseIds);
    }
}
```

**`RunScenario` 必须每次重新构造全套对象**（`WorldState` / `WorldHistory` / `EventEngine` / `MessageBus` / agents），不要复用实例——复用会掩盖"状态泄漏到下一次运行"的错误。

### 6.4 不得依赖插入序的检验

这是对 [D-4 稳定排序纪律](time-and-determinism.md#34-稳定排序清单) 的直接检验，**强烈建议每个排序点都配一个**：

```csharp
// 多注册一个无关 listener，其余消息的处理次序必须逐位不变
var baseline = RunWith(listeners: new[] { "a", "b" });
var perturbed = RunWith(listeners: new[] { "a", "b", "zzz" });

Assert.Equal(baseline.Keys.Take(2), perturbed.Keys.Take(2));   // 前三项不受影响
```

---

## 7. 二次开发指南

### 7.1 新增一个规格模块（常量 + 纯函数）

引擎的"规格模块"是**静态类 + `const` + 静态纯函数**的形态（引擎保留面内的静态纯函数模块，如 `ConditionCombinators` / `PathCondition`）。新增步骤：

1. 建 `ShadowEmpire.Sim/<Name>.cs`，`public static class`。
2. 数值一律 `public const`（或走 `TuningParams` 注入），**不写死在函数体里**。
3. 函数为**纯函数**：不消耗 PRNG、不改入参、同输入同输出。
4. 头注按既有模板：**§来源 / 拍板结论 / 关键公式 / `[LIVE]`/`[PLACEHOLDER]` 标注**。
5. 配一个 `<Name>Tests.cs`（不读文件）。
6. 在 [architecture.md §3](architecture.md) 对应分层下补一行模块简介。

> **注意**：这些规格模块**只应含机制**。含游戏专有名、领域公式或需按剧本校准的数值的模块**不得**进引擎——此类领域求解模块（传播 / 力量 / 涟漪 / 共振 / 人物 / 剧本等）已随「公共面纯化」**整体迁出引擎**（2026-09），见 [§5.1](#51-规模与基线) 与 [seams.md §2](seams.md#iimpactresolver)。

### 7.2 新增一个领域求解模块

**判据一句话：领域求解不进本引擎。**

- 若模块消费势力状态或产出 `ImpactResult`，它就是**领域求解**，应实现为 `IImpactResolver` 的实现放在引擎外，**不要**加进引擎。
- 引擎侧只保留接缝与 `ImpactEvent` / `ImpactResult` 数据形状（[ImpactTypes.cs](../../verify/ShadowEmpire.Sim/Core/ImpactTypes.cs)）。新增领域求解时**引擎代码不需要改动**。
- 引擎侧**不得**出现具体势力名 / 人名 / 剧本数值（承 csproj 头注硬约束）。

### 7.3 新增一个枚举值

引擎侧枚举（`EventSource` / `PriorityLevel` / `DeliveryChannel` / `ListenerTier` / `ConditionStatus` / `ConditionOp` / `ConditionMode` / `ResolutionOutcome` / `ResolutionStatus` / `TrustLevel` / `CauseKind` / `MutationOp` / `SimLoopState` / `SimPhase`）都是**对外契约**：

| 动作 | 影响面 |
|---|---|
| **追加**枚举值 | 相对安全。检查所有 `switch` 的 `default` 分支是否合理（引擎多处用 `default: return 0f` 而非抛错——追加值会静默走默认分支） |
| **修改/删除/重排**枚举值 | **破坏性**。JSON 反序列化按名字，但若有按序数存的存档或测试，会静默错位 |
| **改枚举的数值**（如把 `Direct` 从 0 改成 1） | **禁止** |

**注意 `switch` 的静默降级**：引擎内部分 `switch` 的 `default` 返回 `0f`（中性权重）而非抛错，新增枚举值不会报错但静默走默认分支。新增枚举值后**逐一检查消费点**。

### 7.4 新增一个数据驱动项

若某个数值将由调用方配置：

1. **先问它是不是该在引擎里。** 引擎已于 2026-09 删除 `TuningParams`（119 个字段、消费数为 0），也不再读调参 JSON。若该数值只服务于游戏内容，直接在调用方侧定义，引擎无需参与。
2. 若它**确实**是引擎机制的一部分（如 `EventEngine.MaxPendingPerFaction`），在**引擎类型**上加 `public` 属性并**给默认值**；
3. 若**必须显式配置**（无合理默认），刻意**不给 C# 默认值**，让构造 / 装载处缺项即抛错——范例是 `DeliveryTable`：调用方若未对某渠道 `Add` 规则，`MessageBus` 在投递时抛错（[MessageDelivery.cs](../../verify/ShadowEmpire.Sim/Events/MessageDelivery.cs)），**不做静默兜底**；
4. 在字段注释里标注状态：`[LIVE]`（有消费点）/ `[DEAD]`（声明但无消费）/ `[PLACEHOLDER·R5]`（数值待校准）。这套标注是既有的**死参数清算**机制，沿用即可。
5. 引擎测试**不读**任何数据文件——需要时在测试里显式 `new` 出对象。

### 7.5 修改引擎代码的前置检查清单

```
□ 是否引入了调用方依赖？（using 调用方命名空间 / ProjectReference）—— 禁止
□ 是否硬编码了游戏数据路径或具体势力名？—— 禁止
□ 是否用了 C# 10+ 语法或可空引用标注？—— 禁止（LangVersion=9 / Nullable disable）
□ 是否引入了新的外部包？—— 禁止
□ 新增随机调用是否走了分域流且流被持久持有？—— 见 D-2/D-3
□ 新增批量处理是否显式排序且与插入序无关？—— 见 D-4
□ 是否往 WorldHistory 加了 Update/Delete/Clear/Remove？—— 禁止，见 D-5
□ 是否在编排代码里 new 了具体实现？—— 禁止，走接缝
□ 新增开关是否静默降级了？—— 缺表/重复登记/越界参数一律抛错
□ 版本化注释（§二十二 / ADR-xxxx / R5-C）是否与代码现状一致？若不一致，是否留了"留痕"？
□ 是否补了测试（不读文件）？
□ 是否更新了 docs/engine/ 的对应章节？
```

---

## 8. 引擎/调用方边界检查

可作为 CI 步骤或本地自检脚本：

```powershell
$engine = "ShadowEmpire.Sim"

Write-Output "1) 引擎不得 new 具体 resolver"
rg "new ImpactResolver\(" "$engine/Core/WorldTick.cs"    # 期望 0 命中

Write-Output "2) 引擎不得 using 上层命名空间"
rg "^\s*using\s+[A-Za-z0-9_.]+\." $engine | rg -v "using System"   # 期望 0 命中

Write-Output "3) 引擎不得硬编码数据路径"
rg "data/(seed|tuning)" $engine                          # 期望 0 命中（注释除外）

Write-Output "4) 引擎不得使用 new Random("
rg "new Random\(" $engine                                # 期望 0 命中

Write-Output "5) 引擎不得引用真实时钟"
rg "DateTime\.(Now|UtcNow)|Environment\.TickCount" $engine  # 期望 0 命中

Write-Output "6) 引擎不得有 PackageReference / ProjectReference"
Select-String -Path "$engine/ShadowEmpire.Sim.csproj" -Pattern "PackageReference|ProjectReference"  # 期望 0 命中
```

命中项需逐条人工判定：**注释中的沿革提及不算违规**（如 `IImpactResolver` 头注里提到 `new ImpactResolver(` 的历史）。

---

## 9. 已知工程坑（调用方侧，引擎不涉及但会影响联调）

这些是本项目已踩过的坑，写在这里避免重复（前四条来自已移除的 Godot 客户端，留作同类前端的避坑记录）：

| 坑 | 症状 | 应对 |
|---|---|---|
| `HSplitContainer` 无 `Draggable` | 属性不存在，编译失败 | 用 `SplitOffset` 或改用 `VSplitContainer` 的对应属性 |
| `GodotObject` 派生类未加 `partial` | `GD0001` 错误 | 所有 `partial` 派生类必须加 `partial` |
| `Label` 不解析 BBCode | 标签原样显示 `[b]xx[/b]` | 改用 `RichTextLabel` |
| 合成鼠标点击受 DPI 虚拟化干扰 | UI 自检点击落点偏移 | 自检走 `-- --autotest` 参数（`OS.GetCmdlineUserArgs`），内部直接驱动 `OnDispatch`，不依赖真实点击 |
| NuGet 内网源不可达 | 还原超时/失败 | 检查 `nuget.config`；必要时追加 `-p:NuGetAudit=false` |

**引擎测试不涉及以上任何一项**——它们全在调用方 / 客户端侧。若发现引擎测试里出现了 Godot 或 UI 相关断言，说明该测试放错了项目。

---

## 10. 若要单独发布本引擎

本文档集的前提是"引擎将来会被单独发布"。若真要做，除了代码本身，还需要：

| 项 | 现状 | 发布前需处理 |
|---|---|---|
| **命名空间 / 程序集名** | `ShadowEmpire.Sim`（历史名） | 决定是否更名。**更名 = 破坏性变更**，所有 `using` 与流名（`"agent.<id>"` 等）不受影响，但调用方要改 |
| **文档** | `docs/engine/` 五册 | 随包发布或托管；确保不含调用方 GDD 内容 |
| **XML 文档注释** | 已抑制 `CS1591`（`NoWarn`） | 若要生成 API 文档，移除 `NoWarn` 并补齐注释 |
| **外部档案引用** | 注释中大量 `ADR-xxxx` / `control-manifest` / `§十五.x` | 这些是**外部档案**，多数不在仓库内。发布前要么一并发布，要么把注释里对档案的依赖改为自述（本文档集已按此原则撰写） |
| **`ImpactResolver` 等含专有语义的类** | **已迁出引擎**（2026-09）：引擎程序集内只留接缝 `IImpactResolver` 与 `ImpactEvent`/`ImpactResult` 数据形状 | 见 [seams.md §2](seams.md#iimpactresolver) |
| **目标框架** | `net8.0` + `LangVersion=9` | 若受众仅用现代 .NET，可评估放宽；但**先改文档理由再改属性**（承 ADR-0003 D2 纪律） |
| **版本号 / 打包** | 无 | 加 `Version` / `PackageId` / `GeneratePackageOnBuild` 或走源码发布 |
| **许可证** | 无 | 需明确 |

**发布前的最小验收**：

```powershell
dotnet test verify/ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj --configuration Release
# 期望：Failed: 0, Passed: >= 110

# 并且：把调用方数据目录移走后重跑，仍须全绿 —— 见 §5.3
```

---

## 11. 相关文档

| 文档 | 内容 |
|---|---|
| [README.md](README.md) | 引擎是什么/不是什么、7 条硬约束速览、最小装配、术语、沿革与命名 |
| [architecture.md](architecture.md) | 分层图、依赖铁律、A–I 模块手册、调用关系、沿革与陈旧标注 |
| [time-and-determinism.md](time-and-determinism.md) | 单一时间基元 tick、双相位 tick、稳定排序、分域流、append-only、禁止清单、验证方法 |
| [seams.md](seams.md) | 8 个注入接缝 + 1 个回调的完整契约、数据形状、最小装配、扩写指引、未决缺口 |
| **build-and-testing.md**（本文） | 环境、结构、编译约束、命令、测试体系与判据、二次开发指南、边界检查、发布准备 |
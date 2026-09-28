# 测试、构建与二次开发指南

> 本文是 `ShadowEmpire.Sim` 引擎开发文档集的第五册（末册）。
> 阅读顺序：[README](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) → [架构与模块手册](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) → [时间与确定性模型](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md) → [接缝契约 API 参考](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md) → **本文**。

---

## 1. 环境与前提

| 项 | 值 | 说明 |
|---|---|---|
| 目标框架 | `net8.0` | 引擎与引擎测试均为 `net8.0` |
| 语言版本 | **C# 9** | 硬锁，见 [§3](#3-编译约束) |
| 可用 SDK | .NET SDK **10.0.401** | 唯一安装版本；能构建 `net8.0` 目标（需要 `net8.0` targeting pack） |
| 测试框架 | xUnit | `xunit 2.9.2` + `Microsoft.NET.Test.Sdk 17.11.1` |
| 解决方案 | `NeoHarbor.slnx` | 新版 XML 解决方案格式，需要支持 `.slnx` 的 SDK/CLI |
| Godot 客户端 | 4.7.2 mono | **仅宿主侧**，引擎不依赖 |

**引擎零外部包依赖**：`ShadowEmpire.Sim.csproj` **没有** `PackageReference`、没有 `ProjectReference`。这是可 CI 检查的硬约束（见 [§8](#8-引擎宿主边界检查)）。

> **NuGet 源注意**：本机内网源 `nuget.kudi.repos` 可能不可达。若还原失败，检查项目内的 `nuget.config`（曾清空以走 nuget.org + 编辑器本地 `nupkgs`）。旧式项目还原时可能需要 `-p:NuGetAudit=false`。

---

## 2. 解决方案结构

本仓库的 [ShadowEmpire.Sim.sln](ShadowEmpire.Sim.sln) 只含引擎两个项目：

```
ShadowEmpire.Sim.sln
├── ShadowEmpire.Sim             ← 引擎（类库，纯逻辑）
└── ShadowEmpire.Sim.Tests       ← 引擎测试（xUnit）
```

**与宿主的关系**：引擎以 git submodule 挂给各宿主，由宿主在自己的解决方案里引用（例如 aaa 的 `NeoHarbor.slnx` 把它排在 `/engine/` 文件夹下）。

依赖方向（铁律）：

```
        <宿主>.Tests ──▶ <宿主> ──▶ ShadowEmpire.Sim
                                      ▲
        ShadowEmpire.Sim.Tests ───────┘
```

**规则**：

- `<宿主>` → `ShadowEmpire.Sim`：**唯一允许的跨层方向**。
- `ShadowEmpire.Sim` → 任何项目：**禁止**（零出边）。引擎不认识宿主。
- 两个测试项目各自引用自己那一层。

**目录分工**：

| 位置 | 内容 |
|---|---|
| `ShadowEmpire.Sim/*.cs` | 引擎全部源码（40 个 `.cs`） |
| `ShadowEmpire.Sim.Tests/*.cs` | 引擎测试（11 个 `.cs`，其中 1 个是共用工具） |
| `ShadowEmpire.Sim.asmdef` | Unity 宿主的程序集定义（`noEngineReferences: true`） |
| **宿主侧（本仓库外）** `game/NeoHarbor.Game/*.cs` + `*.json` | 宿主与**游戏数据**（`autonomy.json` / `chiefs.json` 等） |

**数据在宿主侧，不在引擎侧**：引擎不持有任何种子 / 调参 JSON。宿主数据文件（如 `game/NeoHarbor.Game/*.json`）通过 `IGameDataPaths` 注入。这正是 [§5.3 判据](#53-判据删掉宿主数据引擎测试仍须全绿) 的前提。

---

## 3. 编译约束

`ShadowEmpire.Sim.csproj` 与 `.Tests.csproj` **共享同一组约束**（见 [csproj](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/ShadowEmpire.Sim.csproj#L42-L52)）：

| 约束 | 值 | 后果 |
|---|---|---|
| `TargetFramework` | `net8.0` | — |
| `LangVersion` | **`9`** | **不得使用** `record struct` / file-scoped namespace / `required` / 集合表达式 / 目标类型 `new` 以外的 C# 10+ 语法 |
| `Nullable` | **`disable`** | 不得使用 `?` 可空引用标注、`!` 抑制符 |
| `TreatWarningsAsErrors` | **`true`** | **任何警告都会让构建失败** |
| `NoWarn` | `CS1591` | 仅抑制"缺少 XML 文档注释" |
| 外部依赖 | 无 | 不得添加 `PackageReference` |

**`LangVersion=9` 的理由（沿革）**：原设计目标引擎是 Unity 6，其 C# 上限取决于 Player Settings 的 API Compatibility。9 是所有 Unity 版本都能接受的下界，故今天写的代码保证能在 Unity 6 编译。**升级触发器**：实测 Unity 6 的 API Compatibility 后，若 ≥ C# 10，**必须先改 ADR-0003 D2 的理由，再改这个属性——不得只动一个**。

> ⚠️ 注意：当前仓库中 `sim` **不再被 Unity 引用**（已改为纯 .NET 类库 + Godot 客户端）。`csproj` 头部注释里关于 Unity 6 的表述属**沿革留痕**，不是当前事实。但 `LangVersion=9` 仍是生效的硬约束，不要据此擅自放宽。

**`TreatWarningsAsErrors=true` 的实战影响**：最常见的失败原因是**未使用的私有字段 / 未使用的方法参数**（如 `private readonly` 注入但未消费）。加接缝参数时若暂不消费，用 `_` 前缀命名或显式消费。

---

## 4. 常用命令

在仓库根目录执行（`d:\kudi-project\aaa`）：

```powershell
# 还原 + 构建整个解决方案
dotnet build NeoHarbor.slnx

# 只构建引擎
dotnet build ShadowEmpire.Sim/ShadowEmpire.Sim.csproj

# 跑引擎测试（判据所在）
dotnet test ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj

# 跑全部测试
dotnet test NeoHarbor.slnx

# 只跑某个测试文件对应的类
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~SameTickOrderingTests"

# 只跑名字含关键字的用例
dotnet test ShadowEmpire.Sim.Tests --filter "DisplayName~投递"
```

**注意**：

- `dotnet test` 会自动先构建；改完代码不必手动 `build`。
- 输出中 `Passed! - Failed: 0, Passed: N` 是判据依据。**引擎测试的期望基线是 `Failed: 0`。**
- 若还原报 NuGet 审核相关错误，追加 `-p:NuGetAudit=false`。

---

## 5. 测试体系

### 5.1 规模与基线

| 项目 | 测试文件 | `[Fact]`/`[Theory]` 数 |
|---|---|---|
| `ShadowEmpire.Sim.Tests` | 7（含 1 个共用工具文件，0 用例） | **41** |
| `NeoHarbor.Game.Tests` | 3 | — |

`[Theory]` 会按 `InlineData` 展开，故**实际执行用例数 ≥ 41**。

> **本轮变更（2026-XX 三轮累计）**：13 个领域规格测试（`v054_v060_ModuleTests` / `v054_v060_ChainIntegrationTests` / `PropagationEngineTests` / `ScriptLibraryTests` / `SemiColonialIndexTests` / `PersonGeneratorTests` / `D11SandboxScenariosTests` / `FactionDissensionTests` / `CanguLeaguePowerModelTests` / `R6_Harness_Test` / `R7_Harness_Test` / `R8_Harness_Test` / `TestRunHarness`）已随「公共面纯化」迁往 `policy/sim/Nirvana.Tests/Domain/`。本轮又迁出 `NpcRosterTests` / `SuccessionSystemTests` / `EventEngineScenarioTests` / `FactionEmergenceTests` / `AutonomousDecisionTests` 共 5 批 100+ 个用例（跟随 `FactionRoster` / `NpcCard` / `NationState` / `Stance` / `AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` 等迁至 policy 项目）。引擎测试数由 **361**（360 通过 + 1 跳过）经 **149** 降为 **41**（全通过）。

### 5.2 两套测试的分工（硬纪律）

写在同一处（[ShadowEmpire.Sim.Tests.csproj](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj#L4-L15) 头注）：

| | 引擎测试 `ShadowEmpire.Sim.Tests` | 游戏测试 `NeoHarbor.Game.Tests` |
|---|---|---|
| **测什么** | **只测机制**：事件三段管道、条件求值、调度器、世界状态读取 | **游戏数据与游戏行为**：seed / tuning 加载、势力口径、剧本回归 |
| **读数据文件吗** | **不读任何数据文件** | 读 |
| **依赖具体势力名 / 数值吗** | **不依赖** | 依赖 |

**违反这条纪律的典型表现**：引擎测试里出现 `"iron"` / `"sakura"` 这类具体势力 id，或 `File.ReadAllText("...json")`。这类断言**必须**搬到游戏测试项目。

### 5.3 判据：删掉宿主数据，引擎测试仍须全绿

> **把宿主的整个数据目录（`game/` 下的 JSON 资产）删掉，`ShadowEmpire.Sim.Tests` 仍须全绿。**

这是引擎/宿主解耦是否真实成立的**单一判定标准**。它同时验证两件事：引擎不读数据文件、引擎不隐含默认路径。任何让这条判据失败的新测试，都是在把游戏内容漏进引擎。

### 5.4 测试替身怎么写

引擎**不提供接缝的默认实现**（承 [接缝纪律 S-3](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md)），所以引擎测试必须自己写替身。既有范例见 [TestTargetStates.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim.Tests/TestTargetStates.cs)：

```csharp
/// <summary>所有目标一律有效（用于不关心目标门的既有场景回归）。</summary>
internal sealed class AlwaysValidTargets : ITargetStateProvider
{
    public RetractionTrigger EvaluateTarget(TargetRef target) => RetractionTrigger.None;
}

/// <summary>按目标 id 返回指定触发（用于 ADR-0019 场景）。</summary>
internal sealed class ScriptedTargetStates : ITargetStateProvider
{
    private readonly Dictionary<string, RetractionTrigger> _triggers;
    public int Calls;                       // 记录调用次数，供"引擎是否真的问了两方"这类断言

    public ScriptedTargetStates(Dictionary<string, RetractionTrigger> triggers)
    { _triggers = triggers ?? new Dictionary<string, RetractionTrigger>(); }

    public RetractionTrigger EvaluateTarget(TargetRef target)
    {
        Calls++;
        if (target == null || target.Id == null) return RetractionTrigger.None;
        return _triggers.TryGetValue(target.Id, out var t) ? t : RetractionTrigger.None;
    }
}
```

**要点**：

- 替身放在**独立的 `.cs` 文件**里（不要塞进用例文件），共用。
- 替身里可以写**字面量数据**（测试允许），但**不得读文件**。
- 用 `Calls` 这类计数器把"引擎是否按契约调用了我"变成可断言的事实——这是验证接缝对称性（如复合目标"两方都问一遍"）最直接的手段。

### 5.5 覆盖地图

| 测试文件 | 覆盖对象 |
|---|---|
`EventEngineScenarioTests.cs` | 事件三段管道端到端场景（决议 → 计划态 → 事件）
`SameTickOrderingTests.cs` | 同一 tick 到期计划的四级稳定序 + `Tiebreak` 可复现
`CompositeTargetTests.cs` | 复合目标（一对关系）的表达与撤回对称性
`TargetRetractionTests.cs` | `RetractionTrigger` 五档 → 自动撤回 / 玩家选择两条路径
`ImpactResolverSeamTests.cs` | `IImpactResolver` 接缝纪律（不注入即抛错、判定权可换人；用脚本化 resolver，不依赖已迁出的参考实现）
`PerceptionDecisionBridgeTests.cs` | 双相位 tick：投递 → 感知 → 决议 的闭环
~~`AutonomousDecisionTests.cs`~~ | **2026-XX 评审已迁至 policy 项目** [`Nirvana.Tests/Domain/AutonomousDecisionTests.cs`](file:///D:/kudi-project/policy/sim/Nirvana.Tests/Domain/AutonomousDecisionTests.cs) — `AutonomousFactionAgent` 固定优先级、冷却、在途去重、分域流（跟随 `AutonomousFactionAgent` / `AutonomyTuning` / `PerceptionLedger` 迁出）
`FactionEmergenceTests.cs` | 派系涌现 / 精英动力
~~`NpcRosterTests.cs`~~ | **2026-XX 评审已迁至 policy 项目** [`Nirvana.Tests/Domain/NpcRosterTests.cs`](file:///D:/kudi-project/policy/sim/Nirvana.Tests/Domain/NpcRosterTests.cs) — Npc 名册与 `FactionPosition` 职位（跟随 `FactionRoster` / `NpcCard` 等迁出）
~~`SuccessionSystemTests.cs`~~ | **2026-XX 评审已迁至 policy 项目** [`Nirvana.Tests/Domain/SuccessionSystemTests.cs`](file:///D:/kudi-project/policy/sim/Nirvana.Tests/Domain/SuccessionSystemTests.cs) — 继位链（跟随 `SuccessionSystem.cs` 迁出）
`TestTargetStates.cs` | 共用工具（替身接缝，0 用例）

> 原领域规格测试行（`PropagationEngineTests` / `FactionDissensionTests` / `CanguLeaguePowerModelTests` / `PersonGeneratorTests` / `ScriptLibraryTests` / `D11SandboxScenariosTests` / `SemiColonialIndexTests` / `v054_v060_*` / `R6`–`R8` / `TestRunHarness`）已随领域层**迁出引擎**，见 [§5.1](#51-规模与基线)。

---

## 6. 如何写一个新的引擎测试

### 6.1 三条原则

1. **不读文件**——所有输入在代码里构造（`new WorldState` / 字面量 tuning / 替身接缝）。
2. **不断言具体势力名或游戏数值**——用 `"a"` / `"b"` 这类中性 id。
3. **可复现**——需要随机时显式给 `worldSeed` 字面量；跨两次运行做同一断言。

### 6.2 最小骨架

```csharp
using System.Collections.Generic;
using ShadowEmpire.Sim;
using Xunit;

namespace ShadowEmpire.Sim.Tests
{
    public class MyNewMechanismTests
    {
        [Fact]
        public void 同一tick到期的两条计划_顺序由四级键决定且可复现()
        {
            // ---- 装配（不读文件）----
            var world   = new WorldState(seed: 12345);
            var history = new WorldHistory();
            var reader  = new WorldStateReader(world);
            var engine  = new EventEngine(world, history, reader,
                                          new AlwaysValidTargets());
            engine.CheckIntervalTicks = 30;                      // 进位检查间隔（tick 计数；默认 30）
            engine.OnPlayerConfirmationRequested = _ => false;   // 或按需省略

            // ---- 提交两条同一 tick 到期的计划 ----
            var a = engine.SubmitResolution(MakeResolution(id: 1, scheduledTick: 10,
                                                           priority: 0, interruptible: true));
            var b = engine.SubmitResolution(MakeResolution(id: 2, scheduledTick: 10,
                                                           priority: 1, interruptible: true));

            // ---- 断言：高优先级先落地 ----
            var produced = engine.AdvanceTo(10);
            Assert.Equal(2, produced.Count);
            Assert.Equal("b-ev", produced[0].EventType);

            // ---- 断言：Tiebreak 在创建时取定，与运行次数无关 ----
            Assert.NotEqual(a.Tiebreak, b.Tiebreak);
        }
    }
}
```

### 6.3 复现性断言怎么写

同种子跑两遍、逐位比对的写法（详见 [time-and-determinism.md §5](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md)）：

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

这是对 [D-4 稳定排序纪律](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md#34-稳定排序清单) 的直接检验，**强烈建议每个排序点都配一个**：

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
6. 在 [architecture.md §3](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) 对应分层下补一行模块简介。

> **注意**：这些规格模块**只应含机制**。含《暗流涅槃》专有名、领域公式或历史内容的模块**不得**进引擎——本轮已把此类领域求解模块（传播 / 力量 / 涟漪 / 共振 / 人物 / 剧本等）整体迁出，见 [§5.1](#51-规模与基线) 与 `docs/architecture/adr-0002-*.md`。

### 7.2 新增一个领域求解模块

会消费 `NationState` 或产出 `ImpactResult` 的模块：

- 若它对应"一次动作的成败判定"，**优先做成 `IImpactResolver` 的实现放在宿主侧**，而不是加进引擎。
- **领域求解层已整体下沉宿主域层**（`Nirvana.Core.Domain`，见 [seams.md §2.2](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md#iimpactresolver) 与 `docs/architecture/adr-0002-*.md`）：新的领域求解应落宿主域层，**不要**再加进引擎。
- 引擎侧**不得**出现具体势力名 / 人名 / 剧本数值（承 csproj 头注硬约束）。

### 7.3 新增一个枚举值

引擎侧枚举（`ImpactType` / `RetractionTrigger` / `DeliveryChannel` / `StrategyKind` / `PriorityLevel` / `EventSource` …）都是**对外契约**：

| 动作 | 影响面 |
|---|---|
| **追加**枚举值 | 相对安全。检查所有 `switch` 的 `default` 分支是否合理（引擎多处用 `default: return 0f` 而非抛错——追加值会静默走默认分支） |
| **修改/删除/重排**枚举值 | **破坏性**。JSON 反序列化按名字，但若有按序数存的存档或测试，会静默错位 |
| **改枚举的数值**（如把 `Direct` 从 0 改成 1） | **禁止** |

**注意 `switch` 的静默降级**：引擎内部分 `switch` 的 `default` 返回 `0f`（中性权重）而非抛错，新增枚举值不会报错但静默走默认分支。新增枚举值后**逐一检查消费点**。

### 7.4 新增一个数据驱动项

若某个数值将由宿主配置：

1. 在 `TuningParams`（或专用 tuning 类）加字段，**给默认值**；
2. 若**必须显式配置**（无合理默认），刻意**不给 C# 默认值**并让加载器缺项即抛错——范例是 `TuningParams.Delivery`（[TuningParams.cs](file:///d:/kudi-project/shadow-empire-sim/ShadowEmpire.Sim/TuningParams.cs#L79-L90)）：
   > **本字段无 C# 默认值**：投递是"必须显式配置"的能力，缺表即报错（`JsonLoader.LoadTuning` 抛 `InvalidDataException`），**不做静默兜底**。
3. 在字段注释里标注状态：`[LIVE]`（有消费点）/ `[DEAD]`（声明但无消费）/ `[PLACEHOLDER·R5]`（数值待校准）。这套标注是既有的**死参数清算**机制，沿用即可。
4. 引擎测试**不读**这个 JSON——需要时在测试里显式 `new` 出对象。

### 7.5 修改引擎代码的前置检查清单

```
□ 是否引入了宿主依赖？（using 宿主命名空间 / ProjectReference）—— 禁止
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

## 8. 引擎/宿主边界检查

可作为 CI 步骤或本地自检脚本：

```powershell
$engine = "ShadowEmpire.Sim"

Write-Output "1) 引擎不得 new 具体 resolver"
rg "new ImpactResolver\(" "$engine/WorldTick.cs"          # 期望 0 命中

Write-Output "2) 引擎不得 using 宿主命名空间"
rg "^\s*using\s+Nirvana\." $engine                       # 期望 0 命中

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

## 9. 已知工程坑（宿主侧，引擎不涉及但会影响联调）

这些是本项目已踩过的坑，写在这里避免重复：

| 坑 | 症状 | 应对 |
|---|---|---|
| `HSplitContainer` 无 `Draggable` | 属性不存在，编译失败 | 用 `SplitOffset` 或改用 `VSplitContainer` 的对应属性 |
| `GodotObject` 派生类未加 `partial` | `GD0001` 错误 | 所有 `partial` 派生类必须加 `partial` |
| `Label` 不解析 BBCode | 标签原样显示 `[b]xx[/b]` | 改用 `RichTextLabel` |
| 合成鼠标点击受 DPI 虚拟化干扰 | UI 自检点击落点偏移 | 自检走 `-- --autotest` 参数（`OS.GetCmdlineUserArgs`），内部直接驱动 `OnDispatch`，不依赖真实点击 |
| NuGet 内网源不可达 | 还原超时/失败 | 检查 `nuget.config`；必要时追加 `-p:NuGetAudit=false` |
| 截图自检 | 需要像素证据 | 视口 `GetImage().SavePng()` 到 `user://` |

**引擎测试不涉及以上任何一项**——它们全在宿主 / 客户端侧。若发现引擎测试里出现了 Godot 或 UI 相关断言，说明该测试放错了项目。

---

## 10. 若要单独发布本引擎

本文档集的前提是"引擎将来会被单独发布"。若真要做，除了代码本身，还需要：

| 项 | 现状 | 发布前需处理 |
|---|---|---|
| **命名空间 / 程序集名** | `ShadowEmpire.Sim`（历史名） | 决定是否更名。**更名 = 破坏性变更**，所有 `using` 与流名（`"agent.<id>"` 等）不受影响，但调用方要改 |
| **文档** | `docs/engine/` 五册 | 随包发布或托管；确保不含宿主 GDD 内容 |
| **XML 文档注释** | 已抑制 `CS1591`（`NoWarn`） | 若要生成 API 文档，移除 `NoWarn` 并补齐注释 |
| **外部档案引用** | 注释中大量 `ADR-xxxx` / `control-manifest` / `§十五.x` | 这些是**外部档案**，多数不在仓库内。发布前要么一并发布，要么把注释里对档案的依赖改为自述（本文档集已按此原则撰写） |
| **`ImpactResolver` 等含专有语义的类** | **已迁出**（ADR-0002）：引擎程序集内只留接缝 `IImpactResolver` 与 `ImpactEvent`/`ImpactResult` 数据形状 | 见 [seams.md §2.2](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md#iimpactresolver) 与 `docs/architecture/adr-0002-*.md` |
| **目标框架** | `net8.0` + `LangVersion=9` | 若受众仅用现代 .NET，可评估放宽；但**先改文档理由再改属性**（承 ADR-0003 D2 纪律） |
| **版本号 / 打包** | 无 | 加 `Version` / `PackageId` / `GeneratePackageOnBuild` 或走源码发布 |
| **许可证** | 无 | 需明确 |

**发布前的最小验收**：

```powershell
dotnet test ShadowEmpire.Sim.Tests/ShadowEmpire.Sim.Tests.csproj --configuration Release
# 期望：Failed: 0, Passed: >= 41

# 并且：把宿主数据目录移走后重跑，仍须全绿 —— 见 §5.3
```

---

## 11. 相关文档

| 文档 | 内容 |
|---|---|
| [README.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/README.md) | 引擎是什么/不是什么、7 条硬约束速览、最小装配、术语、沿革与命名 |
| [architecture.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/architecture.md) | 分层图、依赖铁律、A–I 模块手册、调用关系、沿革与陈旧标注 |
| [time-and-determinism.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/time-and-determinism.md) | 单一时间基元 tick、双相位 tick、稳定排序、分域流、append-only、禁止清单、验证方法 |
| [seams.md](file:///d:/kudi-project/shadow-empire-sim/docs/engine/seams.md) | 8 个注入接缝 + 4 个回调的完整契约、数据形状、最小装配、扩写指引、未决缺口 |
| **build-and-testing.md**（本文） | 环境、结构、编译约束、命令、测试体系与判据、二次开发指南、边界检查、发布准备 |
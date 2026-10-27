---
title: 第 11 课 · 测试纪律
---

# 第 11 课 · 测试纪律

## 唯一判定标准

::: danger 把调用方整个数据目录删掉，`ShadowEmpire.Sim.Tests` 仍须全绿
任何让这条判据失败的新测试，都是在把游戏内容漏进引擎。

这句话不是风格偏好。它是一条**可执行的**判据：把 `data/` 删了跑一遍 `dotnet test`，全绿就说明引擎测试确实没碰游戏数据。
:::

## 两套测试的分工

| | 引擎测试 `ShadowEmpire.Sim.Tests` | 游戏测试（调用方侧） |
| --- | --- | --- |
| **测什么** | **只测机制**：事件三段管道、条件求值、调度器、世界状态读取 | 游戏数据与游戏行为：seed / tuning、势力口径、剧本回归 |
| **读数据文件** | **绝不** | 读 |
| **依赖具体势力名 / 数值** | **绝不**，用 `"a"` / `"b"` 中性 id | 依赖 |

## 三个公共替身

### `TestWorldState` — `WorldState` 的最小实现

```csharp
public class TestWorldState : WorldState
{
    private readonly int _seed;
    public TestWorldState(int seed = 42) { _seed = seed; }

    public override int Seed => _seed;
    public override int CurrentTick { get; set; }
    public override object GetEntity(string entityId) => null;

    public Dictionary<string, object> Entities { get; } = new();   // 测试直接塞实体
}
```

**不读任何文件。**

### `TestTarget` — `ITarget` 桩

```csharp
public class TestTarget : ITarget
{
    public string Id { get; set; }
    public TestTarget() { }
    public TestTarget(string id) { Id = id; }
    public override string ToString() => "TestTarget(" + Id + ")";
}
```

### 其余替身内联写在各自测试文件里

| 替身 | 位置 |
| --- | --- |
| `FixedRouting` / `UnreachableFor` / `TestAgent` / `Fixture` | `PerceptionDecisionBridgeTests.cs` |
| `ScriptedResolver` | `ImpactResolverSeamTests.cs` |
| `StubRoutePlanner` | `TestEventMessageSystem.cs` |
| `StubTarget` / `StubTargets` / `StubTranslator` / `StubResolver` | `TestImpactPipeline.cs` |
| `StubAgent` / `StubCadence` | `TestSimLoopCouncil.cs` |
| `StubProfileProvider` | `TestDecisionCaches.cs` |

> 原 `TestTargetStates.cs`（`AlwaysValidTargets` / `ScriptedTargetStates`）已随 `ITargetStateProvider` 一并移出引擎——`EventEngine` 构造函数现为三参。**写新测试时不要再找这个文件。**

## 中性 id：为什么连字段名都要中性

```csharp
// TestNationState.cs:34 —— 四个字段全部中性命名
public double alpha { get; set; }
public double beta  { get; set; }
public double gamma { get; set; }
public double delta { get; set; }
```

注释明说：**字段名由调用方自定，引擎按字符串反射**。

而 seam 测试的断言长这样：

```csharp
Assert.Equal("55 -> 43", node.StateChanges["beta"]);
Assert.False(node.StateChanges.ContainsKey("hawk"));
```

第二条断言是**主动检查引擎没产出预设词汇**。历史上 `ImpactResult` 确实有 `PrevHawk` / `NewHawk` 字段，并且会把 `hawk` 这个键写进世界史事实——现在它变成了调用方自定的字符串，`"hawk"` 作为一个键名，引擎不该认识。

listenerId 同理，用 `"alpha"` / `"beta"` / `"gamma"`，而不是任何人名。

## 用计数器把「引擎是否按契约调用了我」变成断言

```csharp
private sealed class ScriptedResolver : IImpactResolver
{
    public int Calls;                                  // ★ 计数器
    public readonly List<string> NationsSeen = new();

    public ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact)
    {
        Calls++;
        NationsSeen.Add(nation.Id);
        return new ImpactResult { Verdict = "ok" };
    }
}
```

四个断言，四条契约：

```csharp
// S1 · 引擎用的是我注入的 resolver，不是它自己的
Assert.Equal(1, resolver.Calls);
Assert.Contains("beiming", resolver.NationsSeen);

// S2 · 判定权真在调用方：同输入两个 resolver → 不同结论
Assert.NotEqual(success.Verdict, failure.Verdict);

// S3 · 世界史记的是注入 resolver 算出来的数字
// ⚠ 栈二的世界史形状与 `WorldHistory` 不同：
//   - 路径是 `entities.<TargetId>.<Field>`，不是裸字段名
//   - 算子恒为 MutationOp.Set —— **净结果的绝对值**，不是增量
//   - 载荷是 PayloadRef，f32 **位模式**装在 ContentId 里（Schema="f32.v1"）
//   - `Before == After` 的项**不写行**
var change = Assert.IsType<StateChangedFact>(Assert.Single(stateChanges));
Assert.Equal("entities.beiming.beta", change.SubjectPath);
Assert.Equal(MutationOp.Set, change.Op);
Assert.Equal(43f, BitConverter.Int32BitsToSingle((int)change.Value.ContentId), 3);

// S4 · 不注入就报错，而不是静默退化
// ⚠ 构造期就抛，比 `WorldTick` 的构造体内检查更早
Assert.Throws<ArgumentNullException>(
    () => new ImpactPipeline(world, translator, null, targets));
```

> **这段代码对应 `ImpactResolverSeamTests` 的 S1–S4。**
> 2026-09-30 之前它经由 `WorldTick` 驱动；
> `WorldTick` 标记 `[Obsolete]` 后**改测 `ImpactPipeline`**
> ——而不是用 `#pragma warning disable CS0618` 压掉警告。
> 后者会让一条**已经死了的路径继续看起来有覆盖**。
> 接缝没死，只是换了注入点。

::: tip `Calls` 计数器的价值
它把「引擎有没有真的走那条路径」变成一个**可断言的事实**，而不是靠观察输出猜测。没有它，「引擎偷偷用了自己的 resolver」这种 bug 几乎不可能被发现。
:::

## 排序纪律的可执行形态

```csharp
// SameTickOrderingTests 第 ⑤ 例：插入一条异 tick 计划，同 tick 子集相对序必须逐位不变
var baseline = OrderOf(seed: 7, count: 6, scheduledTick: 10, insertOther: false);

var engine = NewEngine(seed: 7);
SubmitAll(engine, count: 6, scheduledTick: 10);
engine.SubmitResolution(MakeResolution("other", scheduledTick: 3));   // 异 tick

var produced = engine.AdvanceTo(10);
Assert.Equal("other", produced[0].Description);
Assert.Equal(baseline, perturbed);      // ★ 关键断言
```

消息侧的同构检验在 `PerceptionDecisionBridgeTests.T3`：两种注册顺序 + 两种 publish 顺序，`Assert.Equal(orderA, orderB)`。

**你加一条排序，就该写这样一个测试。** 这是硬约束 6 唯一能落地的形态。

### 防退化断言

```csharp
var distinct = new HashSet<double>();
foreach (var p in pendings) distinct.Add(p.Tiebreak);
Assert.Equal(pendings.Count, distinct.Count);   // 防止退化成"按 Id 升序"而假通过
```

如果 `Tiebreak` 全是同一个值，上面这条排序测试**照样会通过**——因为按 Id 升序和按 Tiebreak 升序在那种情况下结果一样。这条断言专门堵这个洞。

另一个：**装配不复用实例**。

```csharp
// 同种子两次装配，逐位相同 —— 但必须重新 new，不能复用
var first  = RunWith(NewEngine(seed: 99), ...);
var second = RunWith(NewEngine(seed: 99), ...);   // ← 复用会掩盖"状态泄漏到下一次运行"
Assert.Equal(first, second);
```

## 写一条新测试的模板

```csharp
[Fact]
public void 机制名_条件_期望结果()
{
    // 装配（用公共替身）
    var world   = new TestWorldState(seed: 42);
    var history = new WorldHistory();
    var reader  = new WorldStateReader(world);
    var engine  = new EventEngine(world, history, reader);

    // 驱动
    engine.SubmitResolution(MakeResolution("a", scheduledTick: 3));
    var produced = engine.AdvanceTo(5);

    // 断言：中性 id / 无文件依赖 / 不预设游戏词汇
    Assert.Equal("a", produced[0].EventType);
}
```

自检：

```text
□ 用了中性 id（"a" / "b" / "alpha" / "beta"），没有势力名？
□ 没有 File.Read* / Path.Combine("data/...")？
□ 有断言说明"引擎按契约调用了我"（计数器）？
□ 有断言说明"引擎没产出预设词汇"（ContainsKey("hawk") == false）？
□ 涉及排序的话，有"不得依赖插入序"的检验？
```

## 运行

```powershell
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln
```

按主题筛：

```powershell
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~ImpactResolverSeamTests"
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~PerceptionDecisionBridgeTests"
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~SameTickOrderingTests"
```

::: danger 不要用 `--filter "DisplayName~中文"`
本项目**没有任何** `[Fact(DisplayName=…)]`，xUnit 回落到 `命名空间.类.方法`。中文关键字过滤会**静默匹配 0 个用例**然后「通过」。

要按主题筛就用 `FullyQualifiedName~<类名>`。
:::

还原报 NuGet 审核错误时追加 `-p:NuGetAudit=false`。

## 测试覆盖分布（110 个 `[Fact]`，0 个 `[Theory]`）

| 文件 | 数量 | 覆盖 |
| --- | --- | --- |
| `TestSimLoopCouncil.cs` | 15 | 六阶段顺序、朝会状态机、PRNG 域分离、LlmCapable 硬过滤、玩家挂起 |
| `TestWorldStateSystem.cs` | 12 | append-only：重复 FactId 抛错、写过去 tick 抛错、因果链断裂抛错、view 缓存只在 Advance 清、朝会冻结、关系投影 |
| `PerceptionDecisionBridgeTests.cs` | 12 | 接缝真被调用、投递序与插入序无关、未到期不投递、慢消息被超车、在途是投影、主体只拿投递副本、缺表报错 |
| `TestEventMessageSystem.cs` | 12 | 重复入队抛错、Pull 边界、取消后仍可查、稳定排序、`IRoutePlanner` 判定权 |
| `TestDecisionCaches.cs` | 11 | 缓存键含 worldSeed、命中/未命中、容量上限、画像缓存失效 |
| `TestImpactPipeline.cs` | 11 | resolver 必须注入、稳定序 `(seq, agentId, schema)`、失败也产生事实、目标未知不中断整批 |
| `TestBehaviorNodes.cs` | 10 | `RelationDrivenNode` 四分支、`(Priority, Id)` 稳定序、无节点触发抛错 |
| `TestPerformancePrimitives.cs` | 8 | `TickScopedViewCache` 命中、`SimRngWarmer` 幂等、`SubmitRange` 批量 |
| `TestRelationKey.cs` | 5 | 对称性、ulong key 零装箱基线 |
| `TestAgentRegistry.cs` | 5 | LLM 上限、玩家排除、候选排序、重复 id 抛错 |
| `SameTickOrderingTests.cs` | 5 | 三键排序、Tiebreak 不变、同种子逐位相同、碰撞兜底、插入无关项 |
| `ImpactResolverSeamTests.cs` | 4 | 注入生效、判定权在世界史、不注入即报错 |

::: tip 用例数会变
`docs/engine/` 里的计数可能滞后于代码，**以实际运行输出为准**。
:::

## 本课小测

1. 为什么 `TestNationState` 的字段叫 `alpha` 而不是 `hawk`？
2. 你的新测试需要读 `data/tuning/channels.json` 才能跑。怎么办？
3. 为什么排序测试必须「不复用实例」？

::: details 参考答案
1. 字段名由调用方自定，引擎按字符串反射。用中性名才能证明「引擎确实按调用方给的键工作」，用 `hawk` 则无法区分是引擎内置的还是反射出来的。
2. 不该这么写。要么把那条路径留给调用方侧测试，要么把表的内容写成测试内的**字面量**（可以写字面量，不得读文件）。
3. 复用实例会掩盖「上一次运行的状态泄漏到这一次」——而这正是确定性 bug 最常见的形态。
:::

---

上一课：[第 10 课 · 动手扩展](/tutorial/10-extend) ｜ 下一课：[第 12 课 · 陷阱清单](/tutorial/12-pitfalls)

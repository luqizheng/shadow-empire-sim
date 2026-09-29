---
title: 第 7 课 · 条件系统
---

# 第 7 课 · 条件系统

## 三条纪律先记住

```text
ICondition              管语义 —— 「什么算满足」
WorldContext            管查询 —— 「怎么拿到世界的事实」
PathCondition/PathResolver   管路径 —— 唯一认识路径字符串的地方
```

1. **新增条件 = 新增一个 `ICondition` 实现类**，不要往 `PathCondition.Compare` 加算子。
2. **`WorldContext` 不得加 `TryRead(string)`** —— 只暴露强类型方法。
3. **`ICondition` 实现必须：纯函数、不消耗 PRNG、不改 `ctx`**。

## `ICondition`

```csharp
public interface ICondition
{
    string Id { get; }                  // 证据链留痕，同 ConditionSet 内应唯一
    string Describe();                 // 不得泄漏未探知的世界真相
    bool IsMatch(WorldContext ctx);    // 纯函数 / 不耗 PRNG / 不改 ctx
}

// 可选：报三态
public interface IConditionDetail
{
    ConditionVerdict EvaluateDetail(WorldContext ctx);
}
```

后两条纪律的**动机**写在源码注释里：

> `Describe()` 不得泄漏未探知的世界真相。
> 引用的状态必须可被至少一个情报渠道探知（公理 2）。

也就是说：**条件可以失败，但失败的消息不能告诉调用方一个他不该知道的事实**。Demo 里「议而未决（京师秩序 ≥ 50）」是安全的，因为它描述的是**决议自己的条件**；如果 `Describe()` 写成「京师秩序只有 12，不足 50」，那就把主角不该知道的数值泄露进了世界史。

## 三态：`Match` / `Mismatch` / `Unknown`

```csharp
public enum ConditionStatus { Match, Mismatch, Unknown }

public struct ConditionVerdict
{
    public ConditionStatus Status;
    public string Actual;
    public string Expected;

    public static ConditionVerdict Match();
    public static ConditionVerdict Mismatch(string actual, string expected);
    public static ConditionVerdict Unknown(string note);
}
```

| 状态 | 场景 | 引擎的反应 |
| --- | --- | --- |
| `Match` | 满足 | — |
| `Mismatch` | 可判定但不满足 | 决议 `Cancelled` |
| `Unknown` | **无法判定**：目标不存在 / 情报未探知 / 数据缺失 | `ConditionResult.StructurallyBroken = true` |

::: danger `Unknown` 是**结构性破坏信号**，不是「暂时不满足」
两者的语义天差地别：

- 「秩序不够 50」→ `Mismatch` → **这条决议没通过**
- 「我根本不知道京师秩序是多少」→ `Unknown` → **世界信息断了，这不是决议的错**

历史教训：早期实现里这两种情况都返回 `false`。上层无法区分，于是主角会因为一条**自己根本没听说过的消息**而放弃计划。三态就是为了修好这个。
:::

## `WorldContext`：八个成员

```csharp
public abstract class WorldContext
{
    // 六个抽象成员
    public abstract int  Tick { get; }
    public abstract bool Exists(string entityId);          // 曾登记过（死后仍 true）
    public abstract bool IsAlive(string entityId);         // 现在还在
    public abstract bool IsDissolved(string entityId);
    public abstract bool EntityExists(string entityId);
    public abstract bool TryGetEntityValue(string entityId, string field, out double value);

    // 两个便利封装
    public bool EntityValueAtLeast(string entityId, string field, double threshold);
    public bool EntityValueAtMost(string entityId, string field, double threshold);
}
```

`Exists` 与 `EntityExists` **真相来源不同**：前者走 `IEntityRegistry`，后者走 `WorldState.GetEntity != null`。两者可以互相矛盾——这是当前实现的结构性事实，依赖「实体存活」判定时要想清楚你依赖的是哪一个。

## 组合器

```csharp
public abstract class CompositeCondition : ICondition, IClonableCondition, IConditionDetail
{
    public List<ICondition> Children { get; set; }
    public string Id { get; set; }
    protected abstract string OperatorName { get; }
    // Describe() → "(A AND B AND C)"
}

public class AllOf : CompositeCondition   // params ICondition[] / (string id, params ICondition[])
public class AnyOf : CompositeCondition   // params ICondition[] / (string id, params ICondition[])
public class Not   : CompositeCondition   // (ICondition child) / (string id, ICondition child)
```

### `Unknown` 的传播规则

| 组合器 | 规则 |
| --- | --- |
| `AllOf` | 任一 `Mismatch` → **短路**返回 Mismatch；否则有 Unknown → Unknown；否则 Match |
| `AnyOf` | 任一 Match → **短路**返回 Match；无 Unknown → Mismatch；有 Unknown → Unknown |
| `Not` | `Match→Mismatch`、`Mismatch→Match`、**`Unknown→Unknown`** |

::: tip `Not` 不能把「不知道」变成「知道」
源码注释写得很直白：

> 不得把「不知道」变成「知道」。

`Not(Unknown)` 返回 `Unknown` 而不是 `Match`。这让 `Not` 在组合器树里传递不确定性，而不是抹掉它。
:::

### 只实现 `ICondition` 会丢失 Unknown

```csharp
// AllOf.EvaluateChild 的降级路径
var detail = child as IConditionDetail;
if (detail != null) return detail.EvaluateDetail(ctx);
return child.IsMatch(ctx)
     ? ConditionVerdict.Match()
     : ConditionVerdict.Mismatch("<不可判定细节>", child.Describe());
```

**只实现 `ICondition` 而不实现 `IConditionDetail` 的条件，永远无法表达 `Unknown`。** 这不是 bug——`bool` 类型里装不下第三态。但要知道这个限制：需要区分「不满足」和「不知道」的条件，实现 `IConditionDetail`。

## `PathCondition`：唯一认识路径字符串的地方

```csharp
public class PathCondition : ICondition, IConditionDetail
{
    public string Id;
    public string SubjectPath;
    public ConditionOp Op;
    public List<double> Operand = new List<double>();
    public string Note;

    public PathCondition(string id, string subjectPath, ConditionOp op, params double[] operand);
}

public enum ConditionOp { Gte, Lte, Eq, Neq, In, NotIn }

public static class PathResolver
{
    public static bool TryResolve(string subjectPath, WorldContext ctx, out double value);
    public static bool Compare(double actual, ConditionOp op, List<double> operand);
    public static string OpSymbol(ConditionOp op);
}
```

路径语法：

```text
"tick"
"entities.<entityId>.<fieldName>"
"entities.<entityId>.exists"
"entities.<entityId>.alive"
```

Demo 里的用法：

```csharp
new PathCondition("京师秩序 ≥ 50", "entities.beijing.Order", ConditionOp.Gte, 50d)
```

::: danger 两个必须知道的缺陷
**① `.exists` / `.alive` 是死代码。**
`TryResolve` 里的三段路径分支在 `.exists` / `.alive` 特判**之前**：

```csharp
if (parts.Length == 3 && parts[0] == "entities")
    return ctx.TryGetEntityValue(parts[1], parts[2], out value);   // ← 吞掉一切三段路径
// …下面才是 .exists / .alive 的特判，永远到不了
```

结果：`entities.x.exists` 会走到 `TryGetEntityValue("x", "exists")`——除非你的实体恰好有个 public 小写属性叫 `exists`，否则恒 false。

**要用存活判定，写自己的 `ICondition`**，直接调 `ctx.IsAlive(entityId)`。
:::

**② 不要往 `Compare` 加算子。**
源码里的反设计警告：

> 不得往 `PathCondition.Compare` 加新算子来表达新语义（字符串比较、集合包含等）—— 新语义应当是**新的 `ICondition` 实现**。

原因：`Compare(double, ConditionOp, List<double>)` 的签名把所有条件语义永久锁死在数值域。

## `ConditionEvaluator`

```csharp
public ConditionEvaluator(WorldContext ctx)
public ConditionResult Evaluate(ConditionSet set)
```

```csharp
public sealed class ConditionSet
{
    public ConditionMode Mode { get; set; } = ConditionMode.All;   // All / Any / Custom
    public List<ICondition> Conditions { get; set; } = new List<ICondition>();
    public string CustomExpression { get; set; }   // 已废弃，不再参与求值
}
```

求值策略：

| 模式 | 行为 |
| --- | --- |
| `All` | 逐条求值**短路**；遇 `!Resolved` → `Passed=false, StructurallyBroken=true, ActualValue="<无法判定>"`；遇 `!Passed` → 记证据并返回 |
| `Any` | **不短路**，跑完全部以收集完整 trace；全部无法判定 → `StructurallyBroken=true, ActualValue="<全部条件无法判定>"` |
| `Custom` | 条件数 == 1 → 当单个组合器求值；> 1 → 退化 `All`；== 0 → 报错文案 `"旧式字符串表达式已废弃，请改用组合器构造"` |

求值五纪律（源码注释）：

1. 纯函数
2. 不耗 PRNG
3. 短路
4. 求值顺序 = 数组序
5. **公理 2：不得引入玩家未探知的信息（实现方负责）**

::: tip `Describe()` 被 `SafeDescribe` 包了 try/catch
`Describe()` 是你的实现，抛异常不许破坏求值主流程——异常时返回 `"<describe failed>"`。
:::

::: warning `CustomExpression` 已废弃
`BoolExprParser` 被裁定废弃：它只能表达 AND/OR/NOT，表达不了「至少 2 个满足」，报错信息也差。字段保留**仅为兼容旧 JSON 反序列化**，求值时完全不读它。
:::

## 写一条自己的条件

标准姿势，四步：

### ① 写类

```csharp
public sealed class AgentAliveCondition : ICondition, IConditionDetail
{
    private readonly string _entityId;

    public AgentAliveCondition(string entityId) { _entityId = entityId; }

    public string Id => $"{_entityId}.alive";

    public string Describe() => $"{_entityId} 尚在";

    public bool IsMatch(WorldContext ctx) => IsMatch(ctx) == ConditionStatus.Match;

    public ConditionVerdict EvaluateDetail(WorldContext ctx)
    {
        if (!ctx.Exists(_entityId))
            return ConditionVerdict.Unknown($"{_entityId} 尚未被记录");
        if (!ctx.IsAlive(_entityId))
            return ConditionVerdict.Mismatch($"{_entityId} 已不在", "存活");
        return ConditionVerdict.Match();
    }
}
```

注意 `Describe()` 里**没有出现「为什么它不在」**——只陈述条件本身。

### ② 如果需要新的查询，先给 `WorldContext` 加**强类型方法**

```csharp
// WorldContext.cs:150 的纪律：扩充 = 加方法，不改已有方法签名
public abstract int IncomingMessageCount(string entityId, int sinceTick);
```

::: danger 绝对不要加这个
```csharp
// ❌ 禁止
public abstract bool TryRead(string path, out double value);
```

加了它，条件语义就被永久锁死在「路径字符串 + double」的天花板上，永远无法表达集合包含、字符串相等、关系查询。源码注释原文：

> 那会把扩展性锁死在「路径字符串 + double」的天花板下，等于回到重构前的状态。
:::

### ③ 直接塞进 `ConditionSet`

```csharp
var set = new ConditionSet { Mode = ConditionMode.All };
set.Conditions.Add(new AgentAliveCondition("nanjing"));
set.Conditions.Add(new PathCondition("京师秩序 ≥ 50", "entities.beijing.Order", ConditionOp.Gte, 50d));
```

**不碰枚举、不碰 `PathCondition.Compare`、不碰解析器。**

### ④ 纯函数自检

```text
□ 同一个 ctx 调两次，结果一样吗？
□ 抽了一次 PRNG 吗？（不能抽）
□ 改了 ctx 的任何东西吗？（不能改）
□ Describe() 会泄漏未探知的事实吗？
□ 只实现了 ICondition 而不是 IConditionDetail？→ 失去 Unknown 能力，确认这是你要的
```

## 条件在什么时候求值

**只在 `SubmitResolution` 时求值一次，引擎永不重算。**

Demo 里可以看到这条设计的实际后果：魏藻德倡言南迁要「京师秩序 ≥ 50」，而大哗之后秩序已崩，**决议被引擎当场撤下并写进世界史**——控制台上印出：

```text
议而未决（京师秩序 ≥ 50）
```

如果你想要「事件发生前再检查一次」的语义，有两种正确做法：

1. 在条件里表达时间窗口（但 tick 是唯一时间基元，条件本身不能读时间……所以这条路走不通）
2. **在调用方自己加一道检查**——比如 `ScheduledTick` 早于某个 tick 时不让它提交，或者提交后自己撤。

**不要试图让引擎替你重算。** 「条件是决议被接受时的判据，不是事件发生时的判据」——这是刻意的设计选择。

## 本课小测

1. `Not(UnknownCondition)` 返回什么？
2. 你想写一条「目标是我的盟友」的条件，该怎么做？
3. `entities.x.exists` 这条路径能用吗？
4. 为什么 `Describe()` 不能写「京师秩序只有 12」？

::: details 参考答案
1. `Unknown`，不是 `Match`。`Not` 不能把「不知道」变成「知道」。
2. 写一个 `AllyCondition : ICondition`，内部调 `ctx.TryGetEntityValue` 拿关系值（或者在 `WorldContext` 加一个强类型的关系查询方法）。**不要**给 `ConditionOp` 加 `Contains`。
3. 不能。`TryResolve` 的三段路径分支在 `.exists` / `.alive` 特判之前就返回了，这两个常量是死代码。
4. 因为它把一条**未被探知的事实**写进了条件描述，而条件描述会进世界史（`ConditionEvidence`）。主角会因此知道自己本不该知道的数值——公理 2。
:::

---

上一课：[第 6 课 · 决策层](/tutorial/06-decision) ｜ 下一课：[第 8 课 · 确定性](/tutorial/08-determinism)

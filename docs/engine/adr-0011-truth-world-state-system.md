# ADR-0011 · 世界状态系统（append-only 事实流）

- **状态**：已接受（实现落地于 `WorldFact.cs` / `SimWorld.cs` / `RelationKey.cs`）
- **日期**：2026-XX
- **相关**：[ADR-0001](time-and-determinism.md)（唯一随机源）、[ADR-0009](adr-0009-event-message-system.md)（消息也是事实）

---

## 1. 背景

"世界"到底是什么？可变状态字典（`Dictionary<string, object>`）在早期实现里够用，但会立刻撞上四个问题：

1. **回放** —— 只能存快照，10 万 tick 的存档体积爆炸
2. **因果追溯** —— "为什么这个数值是 37？" 无从查起
3. **回滚** —— 无法撤销
4. **多主体并发读** —— 读线程看到的是哪个状态？

## 2. 决策

### D1 · 世界 = append-only 事实流

```csharp
public sealed class SimWorld
{
    IReadOnlyList<WorldFact> History;      // 只追加，永不修改
    CausalChain CausalChain;
    FactId Append(WorldFact fact);         // 唯一写入口
    WorldView View { get; }                // 只读投影
}
```

**理由**：README 硬约束 3。事实流是**唯一真相**，其他一切（`WorldView`、`InFlightQueue`、`CausalChain`）都是投影。

派生数据的三大好处：
- 投影可从事实流**完整重建**（缓存丢了不影响真相）
- 回放只需 `(seed, 决策序列)`
- 审计天然完整

### D2 · 命名：`SimWorld` 而非 `WorldContext`

> **变更留痕（实施中修正的命名冲突）**：初版新建了 `WorldContext` 类，编译报
> `CS0101: 命名空间已包含 "WorldContext" 的定义` + `CS0509: 无法从密封类型派生`。
>
> 原因：引擎**已有** `public abstract class WorldContext`（`Conditions.cs:152`）——
> 那是**条件查询契约**（`Tick` / `Exists` / `IsAlive` / `IsDissolved` / `TryGetNationValue`），
> 是 `WorldStateReader` 的父类。
>
> 两者语义正交（查询接口 vs 事实流），但同名会造成严重混淆。改名 `SimWorld`。

既有 `WorldContext` **未受影响**，`ConditionEvaluator` / `WorldStateReader` 照常编译。

### D3 · 五类事实，覆盖全部世界变化

| 事实 | 表示 | 产生时机 |
|---|---|---|
| `ActionResolvedFact` | 一个动作被结算 | Impact 阶段 |
| `StateChangedFact` | 某字段被 Set/Add/Remove | Impact 阶段（调用方判定） |
| `MessageIssuedFact` | 一条消息发出 | Routing 之前 |
| `MessageCancelledFact` | 一条消息被撤回/拦截 | 拦截发生时 |
| `RelationChangedFact` | 主体间关系变化 | 战略层 LLM 决策落地 |
| `AgentSelfStateChangedFact` | 主体自身状态变化 | 战略层 LLM 决策落地 |

**理由**：`Set/Add/Remove`（`MutationOp`）而非"赋值" —— 战场兵力应该是 `Add(-1000)` 而不是 `Set(0)`，这样因果链能表达"减少了 1000"。

### D4 · 每条事实带 `CauseRef`

```csharp
public readonly struct CauseRef {
    CauseKind Kind;    // None | Fact | Action | Message
    long Payload;
}
```

**理由**："为什么发生"是一等公民。`CausalChain.TraceBack(factId)` 能一路回溯到根因。

**代价**：每次 `Append` 都要校验因果指针指向已存在的事实，否则 `CausalityViolationException`。

### D5 · `WorldView` 是只读投影，`WorldFact` 是唯一写入源

```csharp
public sealed class WorldView {
    int At;  ulong RelationCount;
    Relation Relation(int a, int b);
    PayloadRef AgentField(int agentId, string field);
    ulong ComputeHash();
}
```

**理由**：主体拿到 `WorldView` 就**拿不到写入口** —— "决策不得引入未探知信息"（公理 2）在**类型层**就不可能违反，而不是靠约定。

### D6 · 关系是**对称**的 —— `RelationKey`

```csharp
public readonly struct RelationKey : IEquatable<RelationKey> {
    public readonly ulong Value;     // 构造时排序 (a,b)
}
```

`(i,j) == (j,i)` —— 关系本就是双向的（A 对 B 敌对 ⟺ B 对 A 敌对）。

**收益**：N×N 稠密矩阵只有 **N(N+1)/2** 个唯一 key。2000 主体 = 2,001,000 个，而非 4,000,000。

**类型选择**：`ulong` 而非 `Tuple<int,int>` / `ValueTuple` ——
- `Tuple` 是引用类型（堆分配）
- `ValueTuple` 字段存在 padding，hash 计算更慢
- `ulong` 打包后 `GetHashCode()` 是一行 XOR

实测：2000 主体 50K 稀疏关系、6000 次查询 < 30ms（`TestRelationKey.cs`）。

### D7 · `view` 缓存只在 `Advance()` 失效

> 变更留痕：初版每次 `Append` 都失效缓存 → 2000 主体每 tick 重建 2000 次
> `WorldView`（7 倍放大）。修正为**只在 tick 推进时失效**。

```csharp
public void Advance() { CurrentTick++; InvalidateView(); }
public void InvalidateView() { _cached = null; }
```

**理由**：tick 内的所有事实追加都属于"同一瞬间"，投影无需重建。这把战术层从 400ms 降到 100ms。

**代价**：tick 内读到的 `WorldView` 不反映本 tick 刚追加的事实。这是**有意的** —— 阶段分离要求所有主体看到同一瞬间的世界（否则同 tick 内主体间会互相"偷看"）。

### D8 · 朝会期间 view 冻结

```csharp
public WorldView SnapshotForCouncil();   // 拍快照并冻结
public bool IsCouncilFrozen { get; }
public void EndCouncil();                 // 解冻
```

**理由**（用户明确要求）：朝会时 AI 的 LLM 在后台跑，其结果会不断追加事实。如果玩家 view 跟着变，玩家正在读的内容会在眼皮底下变化。

冻结保证：**AI 决策不污染玩家正在读的世界**，结算统一在 Impact 阶段一次性发生。

> **修正留痕**：初版测试用 `Assert.Same(frozen, world.View)` 断言引用相同。
> 正确语义是**内容相同**（`ComputeHash()` 相等），不是引用相同 —— 投影可能是重新计算的等价对象。

### D9 · 拒绝写入过去 tick

```csharp
if (fact.At < CurrentTick) throw new SimConfigurationException(...);
```

**理由**：`At < CurrentTick` 意味着"在过去的时刻修改历史" → 破坏 append-only 与可复现性。

### D10 · `Append` 唯一写入口 + 严格校验

`Append` 校验四件事，任何一项失败都抛错（不静默）：
1. `fact.Id` 不重复
2. `fact.At >= CurrentTick`
3. `fact.Cause` 指向已存在的事实（否则 `CausalityViolationException`）
4. 事实类型合法

---

## 3. 不变量清单

| # | 不变量 | 检查方式 |
|---|---|---|
| 1 | `History` 只追加，永不修改 | 无 `Remove` / `Clear` / 索引器 setter |
| 2 | 重复 `FactId` → 抛错 | `SimWorld.Append` |
| 3 | 写入过去 tick → 抛错 | `SimWorld.Append` |
| 4 | 因果指针指向不存在的事实 → 抛错 | `CausalityViolationException` |
| 5 | 关系对称 | `RelationKey` 构造排序 + 测试断言 N(N+1)/2 |
| 6 | view 缓存只在 `Advance` 失效 | `View_NotRecomputed_OnAppend` 测试 |
| 7 | 朝会期间 view 内容不变 | `CouncilFreeze_ViewIsStable` 测试 |
| 8 | `WorldView` 无写入口 | 类型层（`readonly` / 只读投影） |

## 4. 后果

**正面**
- 完整审计链：`TraceBack` 可回答"为什么"
- 投影可重建 → 缓存策略自由
- 回放只需 `(seed, 决策序列)`，无需全量快照

**负面**
- 内存随 tick 线性增长（生产环境需归档策略）
- tick 内读不到本 tick 新事实（**有意的**阶段分离）
- 每条事实带 `CauseRef` → 16 字节开销 × 事实数

## 5. 验证

`TestWorldStateSystem.cs`（9）+ `TestRelationKey.cs`（5）

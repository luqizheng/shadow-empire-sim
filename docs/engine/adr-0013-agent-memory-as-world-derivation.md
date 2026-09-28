# ADR-0013 · 主体记忆 = 世界事实的 per-agent 派生

> **状态**：草案（2026-09-22）
> **范围**：引擎 `ShadowEmpire.Sim` 决策系统的"主体记忆"语义
> **影响**：[03-decision-system.md §2.2](./03-decision-system.md)（`PerceptionView.Memory`）

---

## 1. 背景

主体决策需要"过去感知到的事"。这有两种截然不同的表达：

| 方案 | 含义 | 问题 |
|---|---|---|
| A. 决策上下文里 per-tick 临时构建 | 每个 tick 决策时按需查世界史 | "我记仇"会随 tick 重算丢失 —— 记忆断裂 |
| B. 世界派生 per-agent 持久化 | 主体记忆 = 该主体视角下世界史的派生索引 | 多一份派生成本 |
| C. 留给调用方的 `PerceptionLedger` | 引擎层无统一约定 | 引擎测试难以覆盖"决策依赖历史感知"；各实现方行为分裂 |

本 ADR 选择 **B**，理由见 §3。

---

## 2. 现状回顾

仓库 README §术语速查：

> **感知账本**：`PerceptionLedger`（已随「公共面纯化」迁出引擎）—— 主体的私有记忆：记仇/计策模式/威胁。

也就是说 **`PerceptionLedger` 是调用方层概念**。引擎层（截至 v0.3）**没有任何统一的"主体记忆"约定**，决策系统只拿到 per-tick 临时构建的"私有字段"。

这带来：
- "决策依赖历史感知"这种场景无法在引擎测试里覆盖
- 跨调用方行为分裂（不同调用方对"记忆"理解不同）
- 私字段 per-tick 重建 → 跨 tick 不连续 → "我昨天记仇的事今天忘了"

---

## 3. 决策

### D1 · 引擎层定义"最小可测试的"主体记忆 = `Memory` 字段

```csharp
public sealed class PerceptionView
{
    public AgentId              Self        { get; init; }
    public Tick                 At          { get; init; }
    public IReadOnlyList<PerceivedEvent> Events    { get; init; }
    public IPublicStateReader   PublicState { get; init; }
    public IReadOnlyList<MemorizedFact>  Memory    { get; init; }   // ← 新增
}
```

### D2 · `Memory` 来自 `WorldContext.Memories`（per-agent 派生）

```csharp
public sealed class WorldContext
{
    /// 主体记忆索引（per-agent 派生）
    public IReadOnlyDictionary<AgentId, AgentMemoryView> Memories { get; }
}

public sealed class AgentMemoryView
{
    public AgentId Self { get; init; }
    public IReadOnlyList<MemorizedFact> Facts { get; init; }
}

public readonly struct MemorizedFact
{
    public FactId    FactId    { get; init; }
    public Tick      At        { get; init; }      // 主体**当时感知到**的 tick
    public float     Salience  { get; init; }      // 重要度 0..1（由 IPersonalityDerivation 计算）
    public string    Note      { get; init; }      // 调用方写入的备注（如 "grudge" / "kindness"）
}
```

### D3 · 硬约束

| 约束 | 含义 |
|---|---|
| `Memory` 只列主体**已经感知到**的事实 | 不可绕开 `IPerceptionInterpreter` |
| "遗忘"是**写新事实**（`MemoryFactExpired`） | 不是从 list 里删 |
| "新增记忆"由 `IPerceptionInterpreter` 在感知阶段写 `MemoryFactRecorded` | **不是**决策阶段写 |
| 引擎不规定"什么是值得记住的" | 由调用方的 `IPersonalityDerivation` 注入 |

### D4 · 与 `PerceptionLedger` 的关系

- **`PerceptionLedger` 属引擎外**（已随「公共面纯化」迁出引擎），不强制下沉回引擎
- 引擎层 `Memory` 是**通用的、可测试的最小集** —— 记忆字段的事实/重要度/时间
- 引擎外的 `PerceptionLedger` 可作为 `AgentMemoryView` 的**包装 / 扩展**：
  - 复用 `Memory` 的事实列表
  - 在其上叠加"记仇/知恩/威胁模式"等专属语义

### D5 · 引擎层提供 `IPersonalityDerivation` 抽象

```csharp
public interface IPersonalityDerivation
{
    string Name    { get; }
    int    Version { get; }
    void   Derive(WorldFact fact, WorldContext ctx, AgentMemoryBuilder into);
}
```

- 内置：`DefaultPersonalityDerivation`（只保留"高 salience"事实；salience = 1 / 距离 `At` 的 tick 数）
- 调用方可注入：`PersonalityDerivation`（按主体/角色类型定 salience 曲线）

---

## 4. 与既有 ADR 的关系

| 既有 ADR | 关系 |
|---|---|
| ADR-0001（唯一随机源） | `IPersonalityDerivation` 计算 salience 时可能消耗 "perception" 域 PRNG —— 一致 |
| ADR-0009（消息系统） | `InFlightView` 属于世界，本 ADR 同原则：记忆属于世界 |
| ADR-0011（世界状态） | `MemoryFactRecorded` / `MemoryFactExpired` 是新的 `WorldFact` 子类，append-only 沿用 |

---

## 5. 不变量（永久承重墙）

> 1. **决策拿不到 `WorldContext`**：`IDecisionDriver` 签名只接受 `PerceptionView` + `DecisionContext`
> 2. **`Memory` 只来自感知**：未感知的事实永远不在 `Memory` 中 —— 类型层强制
> 3. **遗忘 = 写新事实**：不删 list
> 4. **记忆跨 tick 持续**：per-tick 临时构建为反模式

---

## 6. 测试要点

| 测试 | 断言 |
|---|---|
| 写 `MemoryFactRecorded` 后下 tick 看到 | `PerceptionView.Memory` 包含该 fact |
| 写未感知的事实 | `Memory` 不包含 |
| 写 `MemoryFactExpired` | `Memory` 不再含该 fact，但世界史含两条 |
| 决策 driver 拿不到 WorldContext | 编译期检查（接口签名） |
| 跨 tick 记忆连续 | tick=10 记住的事，tick=11 还在 |
| salience 排序 | `Memory` 按 salience desc 稳定排序 |

---

## 7. 备选方案（已拒绝）

### 7.1 记忆完全留在引擎之外

**理由**：README 已声明 `PerceptionLedger` 在引擎之外。

**否决理由**：
- 引擎层无统一约定 → 跨调用方行为分裂
- 引擎测试难以覆盖"决策依赖历史感知"
- 决策上下文里的"私有字段"沦为 per-tick 临时变量

### 7.2 记忆 = 主体的可变内存

**理由**：与决策上下文衔接直接。

**否决理由**：
- 违反 append-only
- 重启 sim 丢失所有记忆
- 与 `InFlightView`（D1-3 决策）的"应属于世界"原则不一致

---

## 8. 后续工作

1. ⏳ `MemoryFactRecorded` / `MemoryFactExpired` 加入 `WorldFact` 类型清单
3. ⏳ `IPersonalityDerivation` 接口设计 + 内置 `DefaultPersonalityDerivation`
4. ⏳ `AgentMemoryDerivation` 实现（per-agent 派生规则）
5. ⏳ 引擎测试覆盖"跨 tick 记忆连续性"
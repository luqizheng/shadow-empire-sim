# ADR-0012 · Sim Loop 编排与朝会机制

- **状态**：已接受（实现落地于 `SimLoop.cs`）
- **日期**：2026-XX
- **相关**：[ADR-0010](adr-0010-decision-system.md)（双层决策）、[ADR-0011](adr-0011-truth-world-state-system.md)（view 冻结）

---

## 1. 背景

玩家型回合策略游戏的核心节奏是**朝会**：
玩家召集 AI 谋士，看到局势，作出决策，AI 也同时在思考。

这带来三个难题：
1. 玩家决策要**看**世界，AI 决策会**改**世界 —— 玩家眼前的内容不能乱跳
2. LLM 决策慢（~2s/主体），玩家不该干等
3. tick 语义要清晰：朝会期间算不算一天？

## 2. 决策

### D1 · 六阶段循环，顺序不可合并

```
Routing → Perception → TacticalDecision → Impact → StrategicDecision → Decay
```

**不可合并的理由**：

| 相邻阶段 | 为何不能合并 |
|---|---|
| Routing → Perception | 消息先落地，感知才能看到完整的 tick 瞬间 |
| Perception → TacticalDecision | 主体必须看到**同一份**世界，不能边感知边被别人改 |
| TacticalDecision → Impact | **决定与影响必须分离** —— 否则主体 A 的动作会影响主体 B 同 tick 的决策 |
| Impact → Decay | 先落地再推进 tick |

**`Decay` 是唯一失效 `WorldView` 缓存的地方**（ADR-0011 D7）。

### D2 · 朝会期间 tick **不推进**

```csharp
public void SuspendForCouncil(CancellationToken ct) {
    _world.SnapshotForCouncil();     // 冻结 view
    _state = SimLoopState.Suspended;
    // 同步启动 AI 战略 —— 不等玩家
}
```

**理由**：朝会是一个"瞬间"，不是一个时间段。玩家和 AI 在**同一个瞬间**作决策，决策完才推进到下一 tick。

**推论**：`Decay`（`Advance()`）不在 `Suspended` 状态执行。

### D3 · AI 的 LLM 在**朝会开始瞬间**启动，不等玩家

> **用户明确要求的过程留痕**：
> 第一版设计是"玩家决策 → 等 AI 决策 → 推进 tick"。
> 用户修正为"**朝会的时候，就可以启动 LLM 了。没必要等玩家决策**"。

```csharp
_strategicTask = _strategic.RunAsync(candidates, _world, ct);   // 直接调用
```

**理由**：玩家读局势要 30 秒，AI 思考要 40 秒。串行 = 70 秒；并行 = 40 秒。

> **实施中的修正**：初版用 `Task.Run(() => ...)`，引入竞态（调用返回时
> `RunAsync` 可能还没被调过一次），违反"同步启动"契约。改为直接调用 ——
> 实现方自行决定内部并发方式。

### D4 · AI 决策**只进队列**，玩家 view 不变

```csharp
router.PlayerSubmit(actions);              // 玩家
await WaitForStrategicCompletionAsync();   // AI
var facts = RunImpact();                    // 一次性落地
```

**理由**（用户明确要求）："ai的决策入了队列，但是要等下一个tick（结算时间才会弹出来），所以不影响玩家的决策。"

玩家的决策依据是**朝会开始时冻结的快照** + 自己的意图。
AI 的动作不会在玩家眼皮底下改变世界 —— 否则玩家无法推理自己的决策后果。

### D5 · 三态机

```csharp
public enum SimLoopState { Running, Suspended, AwaitingAi }
```

| 状态 | 含义 | 允许的操作 |
|---|---|---|
| `Running` | 正常推进 | `StepAsync` / `SuspendForCouncil` |
| `Suspended` | 朝会中，AI 在跑 | `PlayerSubmit` / `EndCouncil` |
| `AwaitingAi` | 玩家已提交，等 AI | `WaitForStrategicCompletionAsync` / `EndCouncil` |

**非法转移抛 `SimConfigurationException`**（不静默）：

| 调用 | 允许状态 |
|---|---|
| `SuspendForCouncil` | 仅 `Running` |
| `PlayerSubmit` | 仅 `Suspended` |
| `StepAsync` | 仅 `Running` |
| `EndCouncil` | `Suspended` / `AwaitingAi`（**不含** `Running`） |

> **2026-09 补充 D5' · 状态机必须有出口**。本 ADR 的 §4 时序图以
> `EndCouncil() → RunDecay()` 收尾，但 D5 原文只列了两条边
> （`Running → Suspended → AwaitingAi`），**没有回程**。
> 实现照此落地后，`_state` 一旦离开 `Running` 便永不回来 ——
> `StepAsync` 与 `SuspendForCouncil` 都要求 `Running`，于是
> **一个 `SimLoop` 实例一生只开得成一次朝会**，第二次必抛异常。
>
> 补一条 `EndCouncil()`：`Suspended` / `AwaitingAi` → `Running`，
> 内部调 `SimWorld.EndCouncil()` 解冻并复位 `_state`，**不推进 tick**。
> `RunImpact()` 必须排在它之前（解冻后 `View` 即为非冻结快照）。
> 回归用例：`TestSimLoopCouncil.EndCouncil_ReturnsToRunning_SoASecondCouncilCanStart`。

### D6 · 战略节奏由游戏注入 —— `IStrategicCadence`

```csharp
public interface IStrategicCadence {
    int StrategicIntervalTicks { get; }
    bool IsPlayerSuspended(int tick);
    bool ShouldRunStrategic(int agentId, WorldView view);
}
```

**理由**（用户明确要求）："战略冷却默认 tick 数 = 由游戏制作的人决定"。

| 游戏 | `StrategicIntervalTicks` | `IsPlayerSuspended` |
|---|---|---|
| 回合制（1 tick = 1 天） | `7`（每周朝会） | 恒 `true` |
| 实时策略 | `30` | 恒 `false` |
| 回合制 | `1` | 恒 `true` |

**`ShouldRunStrategic` 是游戏制作者的 LLM 触发条件** —— "优势制作的时候决定的"：
只有"值得 LLM 决策"的主体才进候选（小国不值得，濒死的大国值得）。

### D7 · 战略层**不绑** LLM 运行时 —— `IStrategicScheduler`

```csharp
public interface IStrategicScheduler {
    Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
        IReadOnlyList<IAgent> candidates, SimWorld world, CancellationToken ct);
}
```

**理由**：`LLamaContext` 非线程安全 → 引擎内需串行化或加锁（ADR-0010 D2）。
序列化策略（单上下文串行 / 每主体独立上下文并行）是**调用方的性能决策**。

**引擎不提供默认实现** —— 无战略层的游戏传 `null` 即可（`TestSimLoopCouncil.Council_NoStrategicGame_WorksWithoutScheduler`）。

### D8 · 候选过滤：引擎硬过滤 ∧ 游戏触发条件

```csharp
foreach (var a in _registry.LlmCandidates()) {        // 引擎：LlmCapable ∧ ¬IsPlayer
    if (_cadence.ShouldRunStrategic(a.Id, view))      // 游戏：值不值得跑 LLM
        candidates.Add(a);
}
```

**两层过滤职责分离**：
- 引擎层：**技术上能不能**（`LlmCapable` + 硬上限 50）
- 游戏层：**值不值得**（战略价值）

### D9 · 稳定排序：玩家与 AI 平权

`RunImpact` 排序键：`(seq asc, agentId asc, schema ordinal)`

**理由**：玩家的动作和 AI 的动作进**同一个 `ActionQueue`**，用同一套排序规则。
没有"玩家优先"特权 —— 否则结算顺序会随 AI 数量变化，破坏可复现性。

### D9.1 · `RunImpact` 的两条路径（有意为之）

| 路径 | 条件 | 行为 |
|---|---|---|
| ①调用方接缝 | 构造 `SimLoop` 时注入 `ImpactPipeline` | `IActionTranslator` → `IImpactResolver` → 事实流。**生产路径** |
| ②骨架记账 | 未注入（`impact = null`） | 每个动作标 `succeeded=true / reason=null` 直接记账 |

> **已知权衡（2026-XX 评审确认：接受）**：骨架路径会掩盖"忘记注入 pipeline"的装配失误 ——
> 动作会静默全部成功而不报错。这与「不静默降级」原则有张力。
>
> **为何仍接受**：
> - `ImpactPipeline` 是**可选**构造参数 —— 确有"无结算需求"的游戏（如纯沙盒/编辑器）
> - 骨架路径写明 `reason=null`，与真实结算的 `reason=verdict` 可区分
> - 强制注入会让无结算游戏必须写一个 no-op resolver，纯增加仪式感
>
> 若将来要收紧，正确做法是给 `SimLoop` 加一个显式枚举
> `ImpactMode.Resolve | ImpactMode.RecordOnly`，让"选骨架"成为**声明**而非**遗漏**。

### D10 · `RunDecay` 是唯一推进 tick 的地方

```csharp
public void RunDecay() {
    _world.Advance();                                  // tick++
    _perceptionCache.InvalidateTick(_world.CurrentTick);
    _router.BeginTick(_world.CurrentTick);             // 重置消息 seq
    _submitter.BeginTick(_world.CurrentTick);          // 重置动作 seq
}
```

**seq 每 tick 重置** —— `MessageId` / `ActionId` 由 `(seed, tick, seq)` 派生（ADR-0009 D2）。
不重置会累积溢出 16 位。

`ActionSubmitter.BeginTick` 在**有未 flush 动作**时抛错 —— 防止静默丢动作。

---

## 3. 不变量清单

| # | 不变量 | 检查方式 |
|---|---|---|
| 1 | 朝会期间 tick 不变 | `CouncilStart_FreezesView_AndHoldsTick` |
| 2 | 朝会期间 view 内容不变 | `CouncilStart_ViewStaysFrozen_WhileAiRuns` |
| 3 | AI LLM 在朝会开始瞬间启动 | `CouncilStart_TriggersStrategicImmediately` |
| 4 | 玩家 view 不受 AI 决策影响 | view hash 冻结断言 |
| 5 | 非法状态转移 → 抛错 | `PlayerSubmit_OutsideCouncil_Throws` / `CouncilStart_Twice_Throws` |
| 6 | 触发条件为 false → 不调 LLM | `TriggerCondition_False_MeansNoStrategicRun` |
| 7 | 战略节奏由游戏决定 | `StrategicTick_UsesHostCadence` |
| 8 | PRNG 域分离 | `PrngDomains_AreSeparated` |
| 9 | 玩家与 AI 动作同队列同排序 | `RunImpact` 统一排序 |
| 10 | 未 flush 动作时 `BeginTick` 抛错 | `TestPerformancePrimitives` |

## 4. 时序图：一次朝会

```
时刻 t0 (CurrentTick = T)
─────────────────────────────────────────────────────────
SimLoop.SuspendForCouncil()
  ├─ SimWorld.SnapshotForCouncil()      冻结 view
  ├─ State = Suspended
  └─ IStrategicScheduler.RunAsync(...)  ← 同步启动，AI 后台思考 (~40s)
                        │
                        │  ← 玩家在 UI 上读冻结的世界 (~30s)
                        │     PlayerSubmit(...) → State = AwaitingAi
                        │              │
                        └──────────────┤
                                       ▼
              WaitForStrategicCompletionAsync()   (~10s 后 AI 追上)
                                       │
                                       ▼
                            RunImpact()   玩家 1 条 + AI 20 条 一次性落地
                                       │
                                       ▼
              EndCouncil() → RunDecay()  tick T+1，view 解冻
─────────────────────────────────────────────────────────
```

**总耗时 = max(40s, 30s) = 40s**，而非 70s。

## 5. 后果

**正面**
- 玩家 view 稳定，可推理自己的决策后果
- LLM 与玩家思考并行，墙钟时间最优
- 战略节奏 / 触发条件 / LLM 调度全在调用方，引擎零游戏知识
- 玩家与 AI 平权结算，顺序可复现

**负面**
- 状态机增加复杂度（3 态 + 非法转移抛错）
- 朝会期间世界"静止"—— 若游戏需要"玩家思考时世界也在变"，本机制不适用（但那与可复现性冲突）

## 6. 验证

`TestSimLoopCouncil.cs`（17 个测试）

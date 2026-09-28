# ADR-0010 · 决策系统（内置 AI + LLM 双层）

- **状态**：已接受（实现落地于 `IAiDriver.cs` / `BehaviorNodes.cs` / `LlmCapableAgent.cs`）
- **日期**：2026-XX
- **相关**：[ADR-0001](time-and-determinism.md)（唯一随机源）、[ADR-0009](adr-0009-event-message-system.md)（消息）、[ADR-0012](adr-0012-sim-loop.md)（编排）

---

## 1. 背景

2000 个主体，每个 tick 都要"做出决策"。若全部走 LLM，成本是 2000 × 2s = **4000 秒/tick**，完全不可行。

核心问题：**哪些决策需要 LLM？** 以及**引擎与 LLM 运行时（LLamaSharp）如何解耦？**

## 2. 决策

### D1 · 双时间尺度

| 层 | 频率 | 执行者 | LLM | 数量 |
|---|---|---|---|---|
| 战术层 | 每 tick | `BuiltinAiDriver` | ❌ 零 | 2000 |
| 战略层 | 每 N tick | `LlamaSharpStrategicDriver` | ✅ | ~20 |

**理由**：把"高频低价值"（看到敌人就打）和"低频高价值"（要不要开战、结盟、贸易）分离。战术层纯函数、零 I/O、可测；战略层才付出 LLM 成本。

### D2 · 引擎**不绑** LLamaSharp —— 调用方绑

```csharp
// 引擎只定义契约，零 NuGet 依赖
public abstract class LlmDecisionDriverBase : IAiDriver
{
    protected abstract string RenderSystemPrompt(...);
    protected abstract string RenderUserPrompt(...);
    protected abstract Task<LlmReply> CallLlmAsync(...);   // ← 调用方实现
    protected abstract IReadOnlyList<ResolvedAction> ParseActions(...);
}
```

**理由**：README 硬约束 1（引擎零第三方 NuGet）。`LLamaContext` 非线程安全、模型文件路径、GPU 层数都是**调用方**的事。

> **变更留痕（实施中修正）**：初版设计文档写的是"引擎引用 LLamaSharp"。实施时发现这与硬约束 1 直接冲突。修正为：**调用方引用 NuGet 包，引擎只提供接口**。`LlmCallOptions` / `LlmReply` 里**不含任何 LLamaSharp 类型**。

### D3 · `LlmCapable` 是可选接口，不加在 `IAgent` 上

```csharp
public interface ILlmCapableAgent { bool LlmCapable; bool IsPlayer; }
```

**理由**：引擎已有 `IAgent`（`IAgent.cs`，含 `Id` / `Catalog` / `RngStream` / `OnPerception` / `TickIntent`）。README 硬约束是"不改老代码"。

**替代方案（否决）**：给 `IAgent` 加 `bool LlmCapable { get; }` —— 干净但要改既有接口，破坏所有实现者。可选接口（pattern matching）零侵入。

### D4 · `MaxLlmCapableAgents` 硬上限，默认 50

```csharp
public interface ISimLoopConfig { int MaxLlmCapableAgents; int StrategicIntervalTicks; }
// DefaultSimLoopConfig: 50 / 7
```

**理由**：约 2000 个主体中只有 ~20 个允许 LLM。硬上限防止装配失误把 2000 个主体全标成 LLM-capable（= 4000s/tick）。

**超限抛 `SimConfigurationException`** —— 不静默截断（README 硬约束 5）。

### D5 · `IsPlayer` 主体自动排除出 LLM 候选

```csharp
// AgentRegistry.LlmCandidates() 过滤掉 IsPlayer
```

**理由**：玩家不是 LLM。玩家走 `PlayerSubmit` 通道。

### D6 · `RelationDrivenNode` —— 战术层的核心思想

**一句话：依据"我对眼前这个主体的关系"直接产出动作，零 LLM。**

```csharp
// A 看见 B 攻击了 A 的盟友
var rel = view.World.Relation(A, B);
switch (rel.Kind) {
    case "hostile": return DeclareWar(B);
    case "allied":  return SendAid(B);
    case "trade":   return OpenTrade(B);
    default:        return false;   // 中立 → 让后续节点
}
```

**关键洞察**：`RelationChangedFact` 本身是**战略层 LLM 写下的**（"我决定与 X 敌对"），战术层只**读**它。

这把"AI 是否聪明"与"AI 是否调用 LLM"完全解耦 ——
- LLM 决定**关系**（低频、有战略价值）
- 行为节点执行**关系**（高频、机械）

| 主体数 | 全 LLM | 分层 |
|---|---|---|
| 2000 | 4000 s/tick | 战术 0.1s + 战略 40s |

**中立不决策**：`default: return false` —— 让后续节点处理，不强行产出 NoOp。兜底由 `IdleNode` 显式承担。

### D7 · 行为节点按 `(Priority, Id)` 稳定排序

```csharp
_nodes.Sort((a, b) => {
    int c = a.Priority.CompareTo(b.Priority);
    return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
});
```

**理由**：README 硬约束 6（可复现 + 稳定排序）。同优先级时按 id 字典序，结果与插入顺序无关。

**首个返回 `true` 的节点胜出**；全部不触发 → 抛 `SimConfigurationException`（不静默降级，除非显式包含 `IdleNode`）。

### D8 · 目标画像缓存是一次性的（`ITargetProfileCache`）

**决策**：画像缓存是**一次性**的 —— 一次战略决策内可复用，跨 tick 丢弃。

**理由**：
- 复用跨 tick 的画像 = 缓存失效 = LLM 拿着过期认知决策 = "AI 记得三年前的事"
- LLM 决策本来就低频（每 N tick），重建成本可接受
- 目标画像是**派生数据**，可从世界史重建（append-only 的好处）

### D9 · 决策缓存 `IDecisionCache` 按内容寻址

```
cacheKey = fnv1a64(worldSeed, tick, agentId, viewHash, promptHash)
```

**理由**：同 `(tick, agentId, viewHash)` 且 prompt 未变 → 决策必然相同（`Temperature=0` + `Seed=WorldSeed`）。缓存让回放/调试跳过 LLM 调用。

### D10 · 引擎不解析载荷数值

`ReactiveDefendNode` **不读 HP 数值**，只读调用方写入的 `AgentField(agentId, "in_danger")` 标记。

**理由**：`PayloadRef.SizeBytes` 不是数值通道。引擎去解释载荷 = 引擎获得游戏知识 = 破坏解耦。

---

## 3. 不变量清单

| # | 不变量 | 检查方式 |
|---|---|---|
| 1 | 引擎零 NuGet 依赖 | `.csproj` 无 `PackageReference` |
| 2 | LLM 类型不出现在引擎公开 API | `grep LLama` 引擎目录 = 0 命中 |
| 3 | LLM-capable 主体 ≤ `MaxLlmCapableAgents` | `AgentRegistry` 构造抛错 |
| 4 | `IsPlayer` 不进 LLM 候选 | `AgentRegistry.LlmCandidates()` |
| 5 | 战术层不调 LLM | `BuiltinAiDriver` 无 LLM 依赖 |
| 6 | 节点按 `(Priority, Id)` 稳定排序 | `BuiltinAiDriver` 构造时排序 |
| 7 | 无节点触发 → 抛错（除非有 `IdleNode`） | `BuiltinAiDriver.DecideAsync` |
| 8 | 引擎不解释载荷数值 | `ReactiveDefendNode` 只读标记 |
| 9 | 取消令牌被尊重 | `BuiltinAiDriver` 每节点检查 |

## 4. 性能基线（2000 主体）

| 项 | 数值 | 说明 |
|---|---|---|
| 战术层单 tick | ~92-100 ms | 2000 × `BuiltinAiDriver` |
| 战略层单次 | ~40 s | 20 × 2s LLM |
| `PerceptionView` 缓存命中 | 400ms → 5ms | **单项最大收益** |
| 关系查询（`RelationKey`） | 2000 主体 50K 关系 < 30ms | `ulong` key vs `Tuple` |

## 5. 后果

**正面**
- LLM 成本从 4000s/tick 降到 40s
- 战术层可确定性回测
- 引擎保持零依赖，调用方可自由换模型/后端

**负面**
- 两层决策需要调用方分别装配（`BuiltinAiDriver` + 战略驱动）
- 关系由 LLM 定、行为由节点执行 —— 需要游戏侧维护关系语义（`hostile`/`allied`/`trade`/`neutral`）

## 6. 验证

`TestBehaviorNodes.cs`（9）+ `TestAgentRegistry.cs`（5）+ `TestPerformancePrimitives.cs`（8）

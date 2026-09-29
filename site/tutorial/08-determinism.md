---
title: 第 8 课 · 确定性
---

# 第 8 课 · 确定性

**同一颗种子，重跑一百次，世界逐位相同。** 这一课讲这个承诺的全部依据。

## 三个来源

| # | 破坏源 | 引擎的对策 |
| --- | --- | --- |
| 1 | **真实时钟** | 禁用清单：源码里不得出现 `DateTime.Now` / `DateTime.UtcNow` / `Environment.TickCount` |
| 2 | **随机** | 唯一随机源 `SimRNG`，按 `(worldSeed, streamName)` 派生 |
| 3 | **遍历顺序** | 每个跨主体/跨事件的遍历点显式稳定排序 |

```powershell
# 可复制运行
Ck 'DateTime\.(Now|UtcNow)|Environment\.TickCount'   # → 应 0
Ck 'new Random\('                                      # → 应 0
```

## 唯一时间基元：tick

引擎**只认 tick**：单调递增、无物理长度。

::: danger `day` / `turn` / 历法在引擎里**不存在**
```text
day      = floor(tick / ticks_per_day)     ← 你自己算
turn     = day / TurnLengthDays            ← 你自己算
年月日    ← 你自己换算
```

引擎不持有历法、不注入历法、不引用历法。`Message.TOccur` / `TArrive` / `ScheduledTick` / `EventEngine.AdvanceTo(at)` 全是 `int`。

Demo 里 `1 tick = 1 日` 是**它自己的约定**，写在 `Fmt.Calendar(tick)` 里。引擎不知道。
:::

## `SimRNG`：sfc32 + 分域派生

### 状态推进

```csharp
private uint NextRaw()
{
    unchecked
    {
        uint t = (_a + _b) | 0;
        _a = _b ^ (_b >> 9);
        _b = (_c + (_c << 3)) | 0;
        _c = (_c << 21) | (_c >> 11);
        _d = (_d + 1) | 0;
        t = (t + _d) | 0;
        _c = (_c + t) | 0;
        return t;
    }
}
```

`NextRaw` 是 **private**。调用方拿不到原始 32 位、存不了状态、无法对照其他语言实现。

### 从 `(worldSeed, streamName)` 派生

```csharp
private static uint[] DeriveSeed(int worldSeed, string streamName)
{
    const uint FNV_OFFSET = 2166136261u, FNV_PRIME = 16777619u;
    uint h = FNV_OFFSET;
    foreach (byte b in BitConverter.GetBytes(worldSeed)) { h ^= b; h *= FNV_PRIME; }
    if (streamName != null)
        foreach (byte b in Encoding.UTF8.GetBytes(streamName)) { h ^= b; h *= FNV_PRIME; }

    uint[] state = new uint[4];
    state[0] = h;
    for (int i = 1; i < 4; i++) state[i] = SplitMix32(ref state[i - 1]);
    return state;
}
```

三点：

- 输入串 = **机器字节序的 seed 4 字节** + **streamName 的 UTF-8 字节**，中间**无分隔符**。
- 32 位 FNV-1a 哈希用 splitmix32 连续拉伸成 4 个 `uint`。
- **没有预热丢弃**（教科书 sfc32 建议先扔几个输出）。

### 三个取值方法

| 方法 | 语义 | 陷阱 |
| --- | --- | --- |
| `float NextFloat(float min, float max)` | 半开 `[min, max)` | `min > max` 不校验，返回反向区间值 |
| `int NextInt(int min, int max)` | 半开 `[min, max)`，用 `% range` | **模偏差**；`max == min` → 除零；`max < min` → 越界 |
| `T WeightedRandom<T>(Dictionary<T, float>)` | 按权重抽 | **破坏确定性**，见下 |

::: danger `NextInt` 是半开区间
```csharp
int baseDelay = rng.NextInt(rule.DelayMinTicks, rule.DelayMaxTicks + 1);   // 注意 +1
```

规则登记 `(0, 3)` 表示延迟 **0/1/2**，不是 0~3。想含上界必须自己 `+1`。引擎在 `MessageBus.BuildMessage` 里就是这么写的。
:::

::: danger `WeightedRandom` 破坏确定性
```csharp
foreach (var kvp in weights) { acc += kvp.Value; lastKey = kvp.Key; if (pick < acc) return kvp.Key; }
```

它按 **`Dictionary` 枚举序**累加。而 `string.GetHashCode()` 在 .NET Core 里**每进程随机化**——同一份代码、同一个种子，两个进程可能抽出不同的 key。

需要加权抽取又要求可复现，就自己转成已排序数组再抽。
:::

## 分域流

**引擎自己建的流只有三种**：

| streamName | 用途 | 位置 | 持有方式 |
| --- | --- | --- | --- |
| `tiebreak.<pendingId>` | 同 tick 计划的 `Tiebreak` 取定 | `EventEngine.DrawTiebreak` | 建流即取且只取一次（唯一合法的重建式用法） |
| `deliver.<listenerId>` | 消息投递延迟抽样 | `MessageBus.DeliverStream` | **字典缓存，长期持有** |
| `agent.<agentId>.<streamName>` | 主体分域 | `SimRngWarmer.Prime` / 你自己 | **你持有**（`IAgent.RngStream`） |

第三种的**域名完全由调用方定**。Demo 里每个主体只租了一条 `agent.<id>.<name>`，那只是 demo 的选择。

### 铁律：流必须长期持有

::: danger 每次调用重建流 = 把随机降级成常量
sfc32 是**有状态**的：第 N 次取值取决于之前所有取值。`(seed, name)` 只决定**起点**，不决定**序列**。

```csharp
// ❌ 每次都从序列起点取值 —— 恒返回同一个值
float jitter = new SimRNG(seed, "my.jitter").NextFloat(0f, 1f);

// ✅ 字段里长期持有
private readonly SimRNG _jitter = new SimRNG(seed, "my.jitter");
public float Jitter => _jitter.NextFloat(0f, 1f);
```

`MessageBus._deliverStreams` 字典和 `IAgent.RngStream` 是引擎里仅存的两种正确范式。
:::

### 重放的两条要求

1. 种子与 `streamName` 逐字相同；
2. 每条流上的**取值次数与顺序**逐次相同。

引擎**无法**导出/导入流状态（没有 `State` / `Snapshot` / `Restore`），所以重放只能「从头重跑」。

### `SimRngWarmer` 是纸面预热

```csharp
public bool Prime(int agentId, string streamName)
{
    // _ = new SimRNG(_worldSeed, MakeAgentStreamName(agentId, streamName));
}
```

构造出来的流**立刻被丢弃**。因为 `SimRNG` 没有全局注册表，引擎无法把预热结果留给后续调用。所以 `Prime` 的可观测效果只有 `WarmedCount` 和幂等去重——头注释里「tick 内首次访问降到 100ns」的收益，**必须由你自己缓存 `IAgent.RngStream` 才成立**。

好消息是它**不消耗熵**（只构造、不 `NextRaw()`），且对同一 `(agentId, streamName)` 幂等。

### 并发

`SimRNG` 无锁、无 ThreadLocal。**多线程共享一条流 = 数据竞争 = 不可复现。** 分域流的约定本身就假定「一主体一线程」。

## 排序纪律

**每个跨主体 / 跨事件的遍历点都要显式排序。** 已知排序键：

| 排序点 | 键 | 位置 |
| --- | --- | --- |
| 主体全量遍历 | `AgentId` asc（复制 Keys 后 `Sort()`，不依赖字典枚举序） | `IAgentRegistry.All()` |
| LLM 候选 | `AgentId` asc（构造时排序） | `AgentRegistry.LlmCandidates()` |
| 路由投递 | `SortedDictionary<int, …>` | `SimLoop.RunRouting` |
| 感知发件人 | `SortedSet<int>` → 去重 + 升序 | `SimLoop.RunPerception` |
| 战术决策 | `SortedDictionary` 序 = agentId asc | `SimLoop.RunTacticalDecisionAsync` |
| 行为节点 | `Priority asc` → `Id` ordinal asc | `BuiltinAiDriver` 构造 |
| 动作队列 | `(tick, seq)` 升序，`seq` = 入队序，`BeginTick` 归零 | `ActionSubmitter` |
| Impact 批次 | `Seq asc` → `AgentId asc` → `Schema` ordinal | `ImpactPipeline.ResolveBatch` |
| 消息到期 | `(TArrive, ListenerId ordinal, EventId)` | `WorldHistory.DueMessages` |
| listener 遍历 | `ListenerId` 序数 | `MessageBus.ListenersInStableOrder` |
| 同 tick 到期计划 | `ScheduledTick` → `Tiebreak` → `Id` | `EventEngine.AdvanceTo` |
| 在途队列索引 | `recipient ↑ | arrivesAt ↑ | msgId 低16 ↑` | `InFlightQueue` |
| 战略层收件人 | `(To, ArrivesAt, Trust)` | `EventRouter.Send` |
| WorldView 哈希 | `RelationKey.Value` asc 后 FNV | `SimWorld.ComputeHash` |

### 为什么 `ListenerId` 用字符串序

```csharp
c = StringComparer.Ordinal.Compare(a.ListenerId ?? "", b.ListenerId ?? "");
```

因为「**新增或删除一个 listener，不应该改变其余消息的处理次序**」。取注册序就做不到这一点。

### 每条排序都该配一个检验

引擎测试里的标准动作：**加一条无关数据，其余的相对序必须逐位不变。**

```csharp
// 消息侧：两种注册顺序 + 两种 publish 顺序 → 处理序相同
Assert.Equal(orderA, orderB);

// 同 tick 计划侧：插入一条异 tick 计划，同 tick 子集相对序不变
var baseline = OrderOf(seed: 7, count: 6, scheduledTick: 10, insertOther: false);
engine.SubmitResolution(MakeResolution("other", scheduledTick: 3));   // 异 tick
Assert.Equal("other", produced[0].Description);
Assert.Equal(baseline, perturbed);      // ← 同 tick 子集逐位不变
```

**你加一条新的排序时，也应该写这样一个测试。** 这是硬约束 6 唯一可执行的形态。

## 缓存不能参与可复现性判定

::: danger 命中与未命中必须产出相同结果
两个决策缓存（`IDecisionCache` / `ITargetProfileProvider`）都是**派生数据**——丢了可以从世界史重建。

所以正确性论证是：**关掉缓存，结果不变**。如果关掉之后结果变了，说明模型本身不确定，问题不在缓存。

缓存设计上出问题时的正确反应是**关掉它**，不是「让缓存更聪明」。
:::

前提条件：`Temperature = 0` 且 `Seed = WorldSeed` 且 `PromptHash` 含 seed。**注意 `LlmDecisionDriverBase` 目前不填 `Seed`**（默认 0）——这个前提得你自己保证。

## 复现检查清单

改动引擎或调用方之后，按这个跑一遍：

```text
□ 同 seed 跑两次 → 控制台输出逐字符相同？
□ 换个 seed 跑 → 输出必须不同（否则随机根本没生效）
□ 进程重启后再跑一次同 seed → 仍然相同？（排除 string 哈希随机化）
□ 新增/删除一个 listener → 其余消息处理序不变？
□ 新增一条同 tick 计划 → 其余计划相对序不变？
□ 跑一遍 dotnet test → Failed: 0
```

第三条特别重要：`.NET Core` 里 `string.GetHashCode()` **每进程随机化**。只在同一进程内对比相同，是发现不了这类问题的。

## 一个真实的复现实验

Demo 的终局输出（seed 1644）：

```text
  终局 · 第 42 日
  清师逾山海关而入，故明之局，就此终了

  世界史节点  76（append-only，不删不改）
  消息副本    386 条，已抵达 352 条
  谣言变形    16 次（保真度 < 0.40 时，故事会走形）
  仍未抵达    34 条（在途投影里，它们仍在路上）

  ────────────────────────────────────────────────────────────────
  同一种子必得同一局：随机只走 SimRNG 分域流，无真实时钟。
```

换一颗种子，你会看到**另一个 42 天**——可能更长，因为某个人更早听到了某个消息，于是做了不同的事。终局天数、谁先知道、谁听到了哪个版本，全都变。这就是模拟引擎该有的样子。

## 本课小测

1. `new SimRNG(42, "x").NextFloat(0,1)` 放在方法里被调两次，两次结果一样吗？
2. 你新加了一个「遍历所有关系」的功能，要保证确定性，第一件事是什么？
3. 关掉决策缓存之后世界变了，说明什么？

::: details 参考答案
1. **一样**。每次重建流都从同一起点取第一个值，随机被降级成了常量。
2. 先把 `_relations.Keys` 排序再遍历——`Relation.GetHashCode()` 走 `string.GetHashCode()`，每进程随机化。`SimWorld.ComputeHash` 就是这么做的（`keys.Sort((a,b) => a.Value.CompareTo(b.Value))`）。
3. 说明模型本身不确定（温度不为 0、seed 没绑 worldSeed、或 prompt 不确定）。缓存只是暴露了它。正确做法是修模型或关缓存，不是调缓存。
:::

---

上一课：[第 7 课 · 条件系统](/tutorial/07-conditions) ｜ 下一课：[第 9 课 · 接缝清单](/tutorial/09-seams-checklist)

---
title: 第 12 课 · 陷阱清单
---

# 第 12 课 · 陷阱清单

全部来自引擎源码与注释。按**危害程度**排序：**静默错误 > 抛错 > 性能**。

## 一、静默给出错误结果

::: danger 1. `SecrecyDelayMul` 存的是倍率，不是「减速量」
```csharp
int delay = (int)Math.Round(baseDelay * _table.SecrecyDelayMultiplier(ev.Secrecy), ...);
```

**没有 `1 +`。** 存 `0.30` 表示机密消息跑得更快（加急件），存 `2.0` 才是慢一倍。字段文档里引用的 `delay × (1 + secrecySlowdown)` 是旧版说明。**存反了不会报错**，只会得到一个反直觉的世界。
:::

::: danger 2. `NextInt` 是半开区间 `[min, max)`
```csharp
int baseDelay = rng.NextInt(rule.DelayMinTicks, rule.DelayMaxTicks + 1);
```

引擎自己写了 `+1`。你直接用 `NextInt(min, max)` 会永远取不到 `max`。另外 `max == min` → 除零异常，`max < min` → 结果越界（`(uint)` 负数变成巨大值）。
:::

::: danger 3. `WorldStateReader` 的反射只认三种类型
`TryReadEntityValue` 的类型检查是 `float` / `double` / `int` **三者之一**。

`public long Population` / `public decimal Wealth` / `public string Name` 一律读不到 → 条件判成 `Unknown` → 决议被取消，**没有任何错误提示**。

**把所有要被条件读的值暴露成 `public double`。**
:::

::: danger 4. `EntityRegistry` 为 null 时三个查询静默返回 false
`WorldStateReader.Exists` / `IsAlive` / `IsDissolved` 在 `EntityRegistry == null` 时一律返回 `false`。

「没注入注册表」被误判成「实体不存在/已死」→ 条件判 `Unknown`。而且 `EntityExists` 走的是 `WorldState.GetEntity != null`——**两条路径真相来源不同，可以互相矛盾**。
:::

::: danger 5. `SimRNG.WeightedRandom` 破坏确定性
它按 `Dictionary` 枚举序累加权重，而 `string.GetHashCode()` 在 .NET Core 里**每进程随机化**。

用 `Dictionary<string, float>` 做权重表，两个进程可能抽出不同的 key。需要可复现就自己转成已排序数组。
:::

::: danger 6. `JsonLoader.Get*` 类型不符时静默返回 fallback
```csharp
public static double GetDouble(JsonElement parent, string propertyName, double fallback = 0.0)
```

`Require` 会抛 `InvalidDataException`，但 `GetDouble("Hp", 100)` 在 `Hp` 是字符串时返回 `100`——不报错。

**想要「不静默降级」就先 `Require` 再 `GetX`。**
:::

::: danger 7. `ComputedHash` 没有哈希主体私有字段
`WorldView.ComputeHash` 只混入 `At` + 关系表，**完全没有哈希 `_agentFields`**。

同名不同值的 `AgentSelfStateChangedFact` 会得到同一个 hash → 当缓存 key 时串味。
:::

::: danger 8. `FactId` 的 `seq` 静默截断
```csharp
ulong mid = (ulong)(ushort)(seq & 0xFFFF) << 16;    // 无范围校验
```

同一 tick 内追加第 65537 条事实时 id 回绕，被「重复 id」检查拦下——**报错信息指向「重复」，真实原因是「溢出」**。对比 `MessageId.NewId` 会抛 `SimConfigurationException`，两套处理不一致。
:::

::: danger 9. `PathResolver` 里 `.exists` / `.alive` 是死代码
```csharp
if (parts.Length == 3 && parts[0] == "entities")
    return ctx.TryGetEntityValue(parts[1], parts[2], out value);   // ← 吞掉一切三段路径
// …下面才是 .exists / .alive 特判，永远到不了
```

`entities.x.exists` 会走到 `TryGetEntityValue("x", "exists")`。**要判存活，写自己的 `ICondition` 直接调 `ctx.IsAlive(id)`。**
:::

::: danger 10. `ResolvedAction.ActionId` 引擎从不赋值
内置四个行为节点也都不设 → 全是 0 → `CauseRef.FromAction(0)` 因 `Ref == 0` 被判 `IsNone`。

**内置 AI 产生的动作，其 `ActionResolvedFact.Cause` 是 `Cause(none)`，`TraceBack` 追不上任何东西。** 依赖因果链就自己填 `ActionId`。
:::

::: danger 11. `EventRouter._msgSeq` 只由 `BeginTick` 重置
连续 `Send` 超过 65535 次不调 `BeginTick` → `MessageId.NewId` 抛 `SimConfigurationException`（seq 越界）。
:::

::: danger 12. `TickScopedViewCache.MakeKey` 的位段覆盖
```csharp
return unchecked((ulong)(uint)agentId
    | ((ulong)(uint)tick << 32)
    | ((viewHash & 0xFFFF) << 48));    // ← 覆盖了 tick 的高 16 位
```

真实布局是 `bit 63..48 = viewHash 低16`、`bit 47..32 = tick 低16`、`bit 31..0 = agentId`。

后果：① `viewHash` 高位不同的视图可能**误命中同一缓存条目**；② tick 高位丢失（当前靠 `GetOrBuild` 里的 `Clear()` 掩盖）。

**不要依赖它做视图失效判断。** 长局 + 内存敏感时注入 LRU 实现。
:::

## 二、抛错（好事，但你得知道）

::: warning 13. 缺渠道表
```text
投递参数表缺渠道 Telegraph … 请检查 data/tuning 的 delivery 段
```

Demo 故意不登记 `Telegraph`（大明没有电报）。路由一旦返回它，投递时立刻炸掉而不是悄悄即时送达——这就是「不静默降级」的具体长相。
:::

::: warning 14. 重复登记 listener
```csharp
if (_listeners.ContainsKey(listener.Id)) throw new InvalidOperationException(...);
```

注意这里用的是 `InvalidOperationException`，**不是** `SimConfigurationException`。捕获时两者都要接。
:::

::: warning 15. `PerceptionDecisionLoop` 重复装配
构造函数里做的是 `_engine.OnEventOccurred += ev => _bus.Publish(ev)`。

为同一个 `EventEngine` 建两个 `PerceptionDecisionLoop` → `Publish` 执行两次 → `RecordMessage` 抛「重复入队」。
:::

::: warning 16. `InFlightQueue` 实现了 `IRoutePlanner` 但 `Decide` 恒抛
```csharp
public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
    => throw new SimConfigurationException("引擎没有默认路由策略");
```

把它当 planner 注入会**编译通过、首次 `Send` 即炸**。
:::

::: warning 17. `BuiltinAiDriver` 一个节点都不触发
抛 `SimConfigurationException`。想安静下来就显式放一个 `IdleNode`。
:::

::: warning 18. `CausalityViolationException` 不继承 `SimConfigurationException`
它直接继承 `Exception`。`catch (SimConfigurationException)` 抓不到因果断裂。
:::

::: warning 19. `JsonLoader.LoadSeed` 恒抛 `NotImplementedException`
```
JsonLoader.LoadSeed 已下沉到调用方层……
sim 引擎不再持有 seed 解析所需的 NationState / NpcStance / AxisVector。
```

`SeedLoader.Load` 的价值是**在正确的位置抛错**（路径空 → `ArgumentNullException`；文件不存在 → `FileNotFoundException`）。seed JSON 的解析逻辑**必须你自己写**。
:::

::: warning 20. `DefaultInitiatorClassifier` 把 `"player"` 烤进了引擎
```csharp
if (initiator.Id == "player") return EventSource.Player;
```

你的游戏如果玩家 id 不叫 `"player"`，它会被归成 `WorldAutonomy`。覆盖 `EventEngine.InitiatorClassifier` 换成你自己的。
:::

::: warning 21. `DeliveryTable.Add` 静默覆盖同渠道规则
```csharp
_rules[rule.Channel] = rule;    // 重复登记不报错
```

与全局「不静默降级」纪律有张力。另外 `SecrecyDelayMul` / `TierFidelityMul` 是 `public set`——运行时替换字典就破坏回放确定性，置 null 则 `NullReferenceException`。
:::

## 三、SimLoop 的四个结构性缺口

::: danger 22. `SimLoop` 从不调用 `world.EndCouncil()`
解冻是调用方的责任。不调，view 永远冻结在朝会开始那一刻。

23. **`WaitForStrategicCompletionAsync` 不复位状态为 `Running`**
一个 `SimLoop` 实例只能开一次朝会，之后所有 `StepAsync` / `SuspendForCouncil` 永久抛错。

24. **`SimLoop` 从不调用 `IsPlayerSuspended` / `IsStrategicTick`**
宿主循环必须自己轮询来决定何时开会。

25. **`SimLoopState.AwaitingAi` 没有出口**
状态机 `Running → Suspended → AwaitingAi` 是单向的。
:::

还有两个更隐蔽的：

::: danger 26. `RunTacticalDecisionAsync` 对没有 driver 的 agent 静默 `continue`
装配漏一个 → 世界表现是「那个主体什么都不做」，零告警。

自检：`registry.All().Select(a => a.Id)` 与 `drivers.Keys` 做差集断言，放在启动时跑。

27. **没注入 `ImpactPipeline` 时走「骨架记账路径」**
所有动作被标 `succeeded = true, reason = null`。这**掩盖了「忘了注入 ImpactPipeline」这个装配错误**。
:::

## 四、语义混淆

::: warning 28. `WorldTick` 已 `[Obsolete]`（2026-09-30）
| | `ImpactPipeline`（**用这个**） | `WorldTick`（`[Obsolete]`） |
| --- | --- | --- |
| 推进 tick | ❌（Decay 的事） | ✅ **自己 `CurrentTick++`** |
| 写进哪 | `SimWorld` 事实流 | **自己的 `WorldHistory`** |
| 目标不存在 | 标失败并记事实 | **`continue` 静默丢弃**，不记也不抛 |

它曾是"可选的第二条路径"，现在是**死路**：全仓无人调用，
**且**属于**栈一**——而栈一没有影响阶段接线（`PerceptionDecisionLoop` 里
没有任何东西调用 `IImpactResolver`），会**静默地产出事件、记录世界史、而世界不变**。
上表解释它当年为什么这样写，**现在只供读旧代码时对照**。
见 [ADR-0015](../../docs/engine/adr-0015-two-parallel-stacks.md)。

29. **`InFlightQueue.Pull` 不删除、不记账**
只要没被 `SimWorld.IsCancelled` 标记就永远返回。「至多一次」是 `MessageBus.DeliverDue` 通过投递台账保证的。

30. **`MessageBus.MessagesFor(listenerId, tick)` 完全忽略 `tick`**
它返回全部历史消息，与「在途」无关。

31. **`ConditionSet.Clone()` 只做浅拷贝**
`new List<ICondition>(Conditions)`，元素仍然共享——与它注释里说的「深拷贝条件列表」不匹配。
:::

## 五、文档与代码不符（读代码时的坑）

::: warning 32. `WorldFact` 的注释写「5 类事实」，实际有 6 个 sealed 子类

33. `WorldStateReader` 的 XML 注释说 `AgentField`「无记录返回 null」
实际返回 `default(PayloadRef)`——它是 `readonly struct`，判空得写 `value.ContentId == 0 && value.Schema == null`。

34. `IEventClassifier` 注释写「5 个语义 key」，接口声明了 **6** 个方法

35. `IAgent.RngStream` 文档写流名是 `"agent.<listenerId>"`
`SimRngWarmer.MakeAgentStreamName` 拼的是 `"agent." + agentId + "." + streamName`——**格式不一致**
:::

## 六、性能陷阱

::: warning 36. `WorldHistory.RecordMessage` 是 O(n²)
重复检查用 `_messages.Exists(...)` 线性扫描，整场累积。

37. `InFlightMessages` / `DueMessages` / `MessagesFor` 每次全表线性扫描

38. `ImpactPipeline.FindFact` 在整个 `History` 上倒序线性扫描
每条事实 O(n) → 每批 O(n²)。正确但长局会退化。

39. `SimWorld.CausalChain` 每次访问重建全量索引
```csharp
public CausalChain CausalChain => new CausalChain(_history);   // 无缓存
```
热路径上反复调用会退化。取一次存起来。

40. `WorldStateReader.TryReadEntityField` 无缓存
每次两次反射（`GetProperty` + `GetField`），且 `PropertyInfo.GetValue` 对 `double` **装箱** → 24 B/op。
条件密集求值时代价明显（实测 ~165 ns/op）。

::: tip 2026-XX 起有了正解
挂 `WorldStateReader.FieldBinder`（见 `docs/engine/seams.md` §2 `IFieldBinder`）：
`FieldKey<T>` 强类型键走委托，实测 **~35 ns/op + 0 B/op**，且字段名拼错 / 类型不是
`float`·`double`·`int` 时是**编译错误**而不是静默 `Unknown` → 计划被判 `Cancelled`。
`FieldBinderValidator` 还能在**装配期**把剧本里拼错的字段名一次性拦下。
不挂 binder 也能继续用本条路径，行为不变。
参照实现见 `verify/ShadowEmpire.Demo.CoalHill/FactionField.cs`。
:::

41. `MessageBus._publishedEvents` 是无界缓存
```csharp
_publishedEvents.TryGetValue(msg.EventId, out ev);   // 可能得到 null
```
未命中时 `PerceptionEvent.Payload` 就是 null（反序列化历史消息后重投时必然发生）。
:::

## 七、不要「顺手优化」的代码

::: danger 42. `InFlightQueue.Pull` 的线性扫描 + `continue` 不要改回 `break`
原实现用 lo/hi 双界 + `break`，但 key 的高位是 recipient——某个 recipient 的 key 超过 `hi` 时，`break` 会终止**整个字典**的扫描，后面其他 recipient 的消息**全部丢失**。

43. `MakeKeyPrefix` 的 `<<16` 不要「简化」
```csharp
return ((ulong)(uint)recipient << 32) | ((ulong)(ushort)arrivesAt << 16);
```

原式漏 `<<16`，`arrivesAt` 落到 bit 0-15，与 `messageId` 低 16 位段**重叠**，导致 `Pull` 的 arrivesAt 过滤**完全失效**——延迟投递整个不工作。

（顺带：`arrivesAt` 被截成 16 位，`arrivesAt = 0` 与 `arrivesAt = 65536` 在索引里同 key。）

44. `DeliverDue` 的「先记账再交付」顺序不要调换
理由见 [第 4 课](/tutorial/04-message-perception)。

45. `WorldHistory` 不要加 `Update` / `Delete` / `Clear` / `Remove`
`Message` 类里**压根没有** `Delivered` / `Cancelled` 布尔字段——这条纪律落在数据模型上，不是 API 风格。
:::

## 八、grep 时的假阳性

::: tip 46. `MutationOp.Remove` 是载荷值，不是删除 API
`public enum MutationOp { Set, Add, Remove }` 与「WorldHistory 不得有 Remove」无关。

47. `data/(seed|tuning)` 的 1 处真实命中
`MessageDelivery.cs:227` 的异常文案里提到 `data/tuning`，是给运维看的报错信息，**不用于读写文件**。与硬约束 5 一致。

48. 剔除注释行再判违规
本仓库大量注释在讨论规则本身（`// 禁止 new Random(`），直接 `rg` 会误报。
:::

## 九、命名陷阱

::: warning 49. `ShadowEmpire.Sim` 是历史名
程序集名与命名空间与当前内容无对应关系，改名会破坏引用。

50. `SimWorld` 原名 `WorldContext`
因与 `Conditions.cs` 里的 `WorldContext`（条件查询抽象基类）冲突（`CS0101`）而改名。

51. `ITargetLookup` 曾经重名
`ImpactPipeline` 里的「int → ITarget 解析」曾与 `TargetRetraction.cs` 里的「目标是否失效」重名，导致干净 HEAD 上 `CS0101` 编译失败。

52. `Condition` 是 `PathCondition` 的空壳子类
仅为兼容旧名 / 旧 JSON。新代码直接用 `PathCondition` 或你自己的 `ICondition`。

53. `ConditionSet.CustomExpression` 已废弃
`BoolExprParser` 被裁定废弃（表达不了「至少 2 个满足」，报错信息也差）。字段保留**仅为兼容反序列化，求值时完全不读**。

54. `IAgent` 与 `ITarget` 不是同一个东西，别合并
`ITarget` 只有 `string Id`（**身份**切面，引擎只读它，可退化成纯壳——地点也是 `ITarget`）；`IAgent` 是引擎**主动回调**的**行为**切面，`ListenerRegistration.Agent` 允许为 `null`（纯观察者）。两者 id 空间也不同（`string` vs `int`），中间的桥是接缝 `ITargetLookup`。

    「`ITarget` 收到影响后要反馈，所以两者该合并」**不成立**——引擎从不回调 `ITarget`；反馈的接收端是 `IAgent.OnPerception`，且"数值变了"≠"主体知道了"（`IImpactResolver.ApplyImpact` 是**你的**裁决器在算）。发起人（`Resolution.Initiator`）也是 `ITarget`，所以"影响方 vs 承受方"不是这两者的分野线。完整论证见 [第 6 课](/tutorial/06-decision)。
:::

## 快速自检

```powershell
$e = "ShadowEmpire.Sim"
function Ck($pattern, $path = $e) {
  @(rg -nH --no-heading $pattern $path | rg -v '^\S+:\d+:\s*(///|//|\*)')
}
Ck '^\s*using\s+[A-Za-z0-9_.]+\.' | rg -v 'using System'   # → 应 0
Ck 'new Random\('                                            # → 应 0
Ck 'DateTime\.(Now|UtcNow)|Environment\.TickCount'           # → 应 0
Ck 'Update|Delete|Clear|Remove' "$e/WorldHistory.cs"          # → 应 0
Ck 'new ImpactResolver\(' "$e/Core/WorldTick.cs"               # → 应 0
```

---

上一课：[第 11 课 · 测试纪律](/tutorial/11-testing) ｜ 接下来：[案例精读 · 煤山那一夜](/case/coalhill)

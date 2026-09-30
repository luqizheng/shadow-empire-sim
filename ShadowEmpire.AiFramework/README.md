# ShadowEmpire.AiFramework

**给游戏开发者的 AI 库 —— 你不用再管模型文件、路径、prompt、解析、降级。**

它把 LLamaSharp 接到引擎的 `LlmDecisionDriverBase` 接缝上，并把三件最烦的事一次性解决：
模型自动定位、输出格式容错解析、失败可观测降级。

> **定位：调用方侧库，不是引擎的一部分。**
> `ShadowEmpire.Sim` 的七条硬约束（零 `PackageReference`、零 vendor 类型）完全不受影响 ——
> LLamaSharp 类型止步于本库内部，引擎的公开 API 一个字节都没变。

---

## 一分钟上手

### 1. 游戏项目引入后端

本库**故意不引用**后端原生包（它只提供 .dll/.so，不含任何编译期类型），
这样库本身保持平台无关，由游戏项目选一个：

```powershell
dotnet add package LLamaSharp.Backend.Vulkan.Windows   # 跨厂商 / 核显 / Intel（推荐）
# dotnet add package LLamaSharp.Backend.Cuda12.Windows  # NVIDIA 独显，最快
# dotnet add package LLamaSharp.Backend.Cpu             # 无 GPU，最慢（注意没有 .Cpu.Windows）
```

然后在 `data/ai.json` 里选：

```json
{ "model": "qwen2.5:3b", "backend": "auto" }
```

| `backend` | 含义 | 需要的原生包 |
|---|---|---|
| `"auto"` | **默认，推荐** —— CUDA/Vulkan 都放开，让 LLamaSharp 自己挑，挑不到退 CPU | 有哪个装哪个 |
| `"cuda"` | 强制 NVIDIA | `LLamaSharp.Backend.Cuda12.Windows` |
| `"vulkan"` | 强制 Vulkan（跨厂商） | `LLamaSharp.Backend.Vulkan.Windows` |
| `"cpu"` | 纯 CPU | `LLamaSharp.Backend.Cpu` |

**换后端不等于装上后端** —— 配了没装会明确报错，不会悄悄退回 CPU。

#### 防静默降级：告诉你模型实际跑在哪

配了 CUDA/Vulkan 但原生包没装时，llama.cpp 会自己退回 CPU，模型照跑不误。
本库挂日志回调统计**每一层实际落在哪个设备**，配置与实际不符时当场点出来：

```
── 计算后端 ──────────────────────────
已配置    : vulkan
操作系统  : WINDOWS
CUDA 驱动 : 未检测到
Vulkan    : 1.3.295，2 个设备
            [0] NVIDIA GeForce RTX 4060 Laptop GPU  (DISCRETE_GPU)
            [1] Intel(R) Iris(R) Xe Graphics  (INTEGRATED_GPU)
硬件匹配  : 是
实际设备  : 全部 37 层在 CPU  ← 配的是 vulkan，实际全在 CPU！
──────────────────────────────────────
```

注意「硬件匹配：是」和「实际设备：全在 CPU」**可以同时成立** —— 硬件有 ≠ 实际用上了。

想让它当场炸掉而不是只警告（开发期推荐）：

```json
{ "backend": "vulkan", "strictBackend": true }
```

#### 其它相关配置

| 键 | 默认 | 说明 |
|---|---|---|
| `avx` | `"avx2"` | CPU 指令集：`none` / `avx` / `avx2` / `avx512` |
| `allowCpuFallback` | `true` | GPU 后端加载失败时允许退 CPU。设 `false` 则当场暴露问题 |
| `strictBackend` | `false` | 后端没真正用上就抛错 |

> **后端是进程级一次性的。** LLamaSharp 0.27.0 没有 `BackendConfig` / `BackendId`
> （已反射确认这两个类型不存在），选择只能通过 `NativeLibraryConfig` 在原生库加载**之前**做一次。
> 本库所有加载入口都会自动调用，你不用手动碰。
> 但同一进程里**不能一会儿要 cuda 一会儿要 vulkan** —— 第二次调用会明确报错，而不是假装改成了。

### 2. 装配

```csharp
using ShadowEmpire.AiFramework;
using ShadowEmpire.AiFramework.Driver;
using ShadowEmpire.AiFramework.Models;
using ShadowEmpire.AiFramework.Prompts;

// ① 你自己定义"这个游戏能做什么"——引擎不认识任何游戏词汇
var actions = new ActionSchema()
    .Add("declare_war", "向目标势力宣战", new ActionParameter("target", "目标势力 id"))
    .Add("send_aid",   "输送物资",       new ActionParameter("target", "目标势力 id"),
                                       new ActionParameter("amount", "数量", required: false))
    .Add("no_op",      "按兵不动");

// ② 你自己实现"怎么把引擎里的状态读成人话"——引擎不解析 payload，只能你告诉它
sealed class MyProbe : IAgentStateProbe
{
    public string DescribeSelf(PerceptionView v) =>
        $"兵力={World.Agents.Get(v.AgentId).Troops} 财政={...}";

    public string DescribeOther(int id, PerceptionView v) => $"兵力约{TroopsOf(id)}";
}

// ③ 加载一次模型，给多个主体复用（20 个 LLM 主体共享一份 weights，不重复吃显存）
var shared = LlamaSharpDecisionDriver.LoadShared("qwen2.5:3b");
var driver = shared.CreateDriver(agentId: 1, seed: (uint)worldSeed, actions, new MyProbe());

// ④ 可选：套一层降级包装
var safe = new FallbackAiDriver(
    driver,
    new BuiltinAiDriver(agentId: 1, new IBehaviorNode[] { new RelationDrivenNode(), new IdleNode() }),
    onFallback: e => logger.Warn($"LLM 降级：tick={e.Tick} {e.Reason}"));

// ⑤ 交给引擎
var loopConfig = new DefaultSimLoopConfig { MaxLlmCapableAgents = 20, StrategicIntervalTicks = 7 };
```

就这样。没有模型路径要配，没有 prompt 模板要调，没有输出格式要正则。

---

## 三个设计决定

### ① 库不替你决定游戏语义

`ActionSchema` 初始为空，`IAgentStateProbe` 由你实现。
库**不内置**"宣战/结盟/贸易"之类词汇 —— 那是游戏的决定，不是库的。

`AiFactory.CreateDriver` 在 `schema.Count == 0` 时直接抛错，而不是"猜一个默认动作集"。

### ② 降级永远可见，不静默

引擎硬约束 5「不静默降级」和"开发者图省事"是冲突的。
`FallbackAiDriver` 把它俩调和了：

| | 行为 |
|---|---|
| LLM 正常 | 直接返回，计数不增 |
| LLM 抛错 / 超时 / 输出无法解析 | 走备用驱动，**计数 +1**，触发 `onFallback` 回调 |
| `StrictFallback = true` | 不降级，异常继续上抛 |

任何时候 `FallbackCount` 都如实反映降级次数，UI 上可以显示"本局 AI 降级 N 次"。
永远不会出现"看起来在用 AI，其实早就不用"的局面。

### ③ 确定性优先于速度

引擎要求可回放。LLamaSharp 这条路上有两个坑，本库都趟平了：

- **`InstructExecutor` 有状态**：它继承 `StatefulExecutorBase`，会把上一轮的对话累积进会话，
  而 0.27.0 **没有 `Reset()`**。直接复用会让同 seed 的两次决策给出不同结果。
  → 本库**共享 weights，但每次决策新建 context**，用完即弃。
- **采样参数由驱动锁死**：`Temperature = 0`、`Seed = 构造时给定`，
  调用方无法覆盖（覆盖了 `InMemoryDecisionCache` 就会撒谎）。

代价是每次决策多一次 context 创建 —— 相对 4~5 秒的推理时间可以忽略。

---

## ⚠ 模型兼容性（实测踩坑）

**LLamaSharp 0.27.0（截至 2026-09 的最新版）读不了 Ollama 0.34+ 产出的 qwen3.5 系列。**

```
llama_model_load: error loading model hyperparameters:
  key qwen35.rope.dimension_sections has wrong array length; expected 4, got 3
```

不是路径问题，是 GGUF 格式与 llama.cpp 版本不匹配。换个模型家族即可：

```powershell
ollama pull qwen2.5:3b     # 1.9GB，实测跑通：CPU 后端 3B ≈ 4.7s/次
ollama pull qwen2.5:7b     # 战略决策质量更好
ollama pull llama3.2:3b
```

`ModelLocator` 找不到模型时抛的异常里带这条提示。

---

## 选哪个模型

`ModelCatalog` **不内置推荐名单**——"哪个模型合适"取决于你的游戏，
它只给客观事实（参数量、架构、上下文、磁盘占用）和一个**明确标注为估算**的吞吐估计：

```csharp
foreach (var m in ModelCatalog.EnumerateLocal()) Console.WriteLine(m);
// qwen2.5:3b  [qwen2, 3.1B, ctx=32768]

Console.WriteLine(ModelCatalog.DescribeFor(model, llmAgentCount: 20, intervalTicks: 7));
// 输出单次推理秒数估计 + 20 主体全量耗时 + 偏慢时给出调参建议
```

粗略判断（CPU 后端实测 ~4.7s/次，Vulkan 会快数倍）：

| 场景 | 建议 |
|---|---|
| 迭代期 / 快速验证 | 1.5B ~ 3B |
| 战略决策（质量优先） | 7B ~ 8B，需 GPU |
| 战术层 2000 主体 | **别用 LLM** —— 用引擎自带的 `BuiltinAiDriver` |

LLM 只该用在 `MaxLlmCapableAgents`（默认 50）封顶的战略层。
战术层是规则节点的活。

---

## 容错：模型输出的现实

2B/3B 模型**不会**严格照格式输出。本库的解析器扛住了这些（全部有测试）：

| 模型实际输出 | 结果 |
|---|---|
| `<action=x><target=3</target></action>` | ✅ 解析成功 |
| `<action=x><target>3</target></action>`（嵌套写法） | ✅ 解析成功 |
| **漏掉 `<tool_call>` 开标签** | ✅ 解析成功（qwen2.5:3b 实测最常见） |
| 前面带一段自然语言 | ✅ 跳过前言 |
| 包在 ```` ```xml ```` 代码块里 | ✅ 剥离围栏 |
| 捏造了不存在的动作名 | ❌ 丢弃，退回 `no_op` |
| 必填参数为空 | ❌ 丢弃，退回 `no_op` |
| 完全不是 XML 的胡言 | ❌ 退回 `no_op` |

**永远不会崩、永远不产出非法动作**。解析不出就走 fallback，这本身就是不静默降级。

---

## 诊断

```csharp
Console.WriteLine(driver.LastPrompt);      // 实际发给模型的完整 prompt
Console.WriteLine(driver.LastRawReply);    // 模型原样吐了什么 ← 接新模型先看这个
Console.WriteLine(driver.TotalGeneratedChars);
Console.WriteLine(driver.CallCount);
```

`LastRawReply` 是接新模型时的第一站：先看它到底吐了什么，再决定改 prompt 还是改解析器。

---

## 文件一览

| 文件 | 职责 |
|---|---|
| `Driver/LlamaSharpDecisionDriver.cs` | 唯一出现 LLamaSharp 类型的文件；接引擎接缝 |
| `Driver/ComputeBackend.cs` | `auto`/`cuda`/`vulkan`/`cpu` 枚举 + 字符串解析 |
| `Driver/BackendSelector.cs` | 后端选择、硬件探测、**层实际落地**统计 |
| `Driver/FallbackAiDriver.cs` | 可观测降级包装 |
| `Models/ModelLocator.cs` | 路径 / `name:tag` / 目录扫描 → GGUF 绝对路径 |
| `Models/ModelCatalog.cs` | 枚举本机模型 + 吞吐估算（明确标注为估算） |
| `Prompts/ActionSchema.cs` | 动作声明 + schema 渲染 |
| `Prompts/PromptRenderer.cs` | 局势渲染；`IAgentStateProbe` 让你注入游戏语义 |
| `Prompts/ActionParser.cs` | 容错 XML 解析 |
| `Configuration/AiFrameworkOptions.cs` | JSON 配置读写 + 校验 |
| `AiFactory.cs` | 一步装配 / 自检 |

---

## 不做什么

- ❌ 不硬编码任何游戏词汇（外交通/军事/经济）
- ❌ 不读引擎的 payload（引擎刻意不解析，payload 是 `PayloadRef` 引用）
- ❌ 不静默换模型、不静默降级（含不静默退回 CPU）
- ❌ 不碰 `ShadowEmpire.Sim` 的任何文件
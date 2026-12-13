# ShadowEmpire.Sim

**确定性、可重放、无渲染的世界模拟内核**。仓库同时保留 C# 与 Rust 实现；**当前 C# sim 已重新启用，是快速开发、测试与迭代的实际执行路径**。

恢复 C# 的原因很直接：Rust 编译耗时无法满足当前高频测试迭代的速度要求。日常开发和验证不应被 Rust 编译阻塞，也不要求每次 C# 改动都等待 Rust 构建或对拍。Rust 实现继续保留，但其后续维护、同步与性能基准应按具体工作单独决定。

引擎不是游戏：不含 UI、渲染、存档、网络、音频。
引擎也不是应用：没有统一入口类或面向玩家的可执行程序；仓库中的 Demo 是开发和推演工具。

## 目录

| 目录 | 角色 |
|---|---|
| `verify/` | **当前活跃的 C# sim 路径**：引擎实现、机制测试、快速推演与验证工具 |
| `rust/` | Rust 版本的引擎实现及相关移植资料；保留独立维护，不作为当前 C# 快速测试的前置条件 |
| `games/ShadowEmpire.Bevy/` | Rust/Bevy 游戏实验与调用方；游戏层逻辑不属于通用模拟内核 |
| `ShadowEmpire.AiFramework/` | 调用方 C# LLM 库（既非引擎也非验证件，暂留根目录） |
| `docs/engine/` | 引擎开发文档集 |
| `site/` | 教学文档（VitePress）：`cd site && npm install && npm run dev` |

## 当前开发与维护约定

- **C# 优先满足快速迭代**：引擎机制开发、日常构建、测试、种子推演和问题定位，以 `verify/` 下的 C# sim 为当前执行路径。
- **不让 Rust 编译阻塞测试循环**：C# 改动可以独立构建和测试；除非某项工作明确涉及跨语言一致性，否则不要求同步修改 Rust，也不要求运行 Rust 构建。
- **Rust 保留但不设为门禁**：`rust/` 仍在仓库中。是否同步某项机制、运行跨语言对拍或采纳 Rust 性能数据，由对应任务明确决定；不能把 Rust 构建成功作为 C# 日常开发的前置条件。
- **游戏规则属于调用方**：通用引擎不内置 MONSTER 或其他具体游戏的势力、人物、地名、社会规则和决策逻辑。调用方负责注入影响解析、路径规划、AI 驱动和行动翻译等策略。
- **C# 语言约束**：当前 C# 项目保持 C# 9（`LangVersion=9`、`Nullable=disable`、`TreatWarningsAsErrors=true`）；Rust 代码继续遵守其自身约束。

## 引擎硬约束

1. **零反向依赖**：引擎不得引用具体游戏项目，不得出现具体势力名 / 人名 / 地名，不得硬编码游戏数据路径。
2. **唯一随机源**：随机只能走引擎提供的 `SimRNG` / `SimRng`；禁止绕过统一随机源创建随机实例。
3. **append-only 世界史**：发生过的事实只增不改；在途消息是世界史的投影，不是独立事实源。
4. **判定权在调用方**：影响解析、路径规划、AI 驱动、行动翻译、目标查找和战略调度等策略由调用方注入；引擎不擅自提供游戏专属默认规则。
5. **不静默降级**：缺配置、缺渠道表、重复注册、重复入队等非法状态必须显式报错。
6. **可复现排序**：任何跨主体 / 跨事件的迭代顺序都必须显式稳定排序。

编码标准与架构约束见 [CLAUDE.md](CLAUDE.md)；引擎说明见 [docs/engine/README.md](docs/engine/README.md) 与 [docs/engine/build-and-testing.md](docs/engine/build-and-testing.md)。

## 构建与测试

### 当前快速开发路径：C#

以下命令在仓库根目录执行，不依赖 Rust 编译：

```bash
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln

# 示例推演与验证
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --climate

# 重新生成跨语言黄金向量（仅在明确进行跨语言一致性工作时需要）
dotnet run --project verify/ParityDump
```

### Rust 路径（独立使用）

```bash
cargo test --manifest-path rust/Cargo.toml
cargo test --manifest-path games/ShadowEmpire.Bevy/Cargo.toml
```

Rust 命令不属于当前 C# 快速开发与测试的必经步骤。跨语言对拍应由明确的兼容性任务触发，而不是默认加入每次 C# 迭代。

**Bevy 前端样板**见 [games/ShadowEmpire.Bevy](games/ShadowEmpire.Bevy/README.md)。Rust 移植资料见 [rust/PORTING.md](rust/PORTING.md)。

## 数据

**本仓库不含任何游戏数据。** seed / tuning / schema 由调用方提供，通过数据路径接口注入。

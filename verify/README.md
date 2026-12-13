# verify/ —— 当前活跃的 C# sim 路径

> C# sim 已重新启用，是当前快速开发、构建、测试和推演的实际执行路径。
> 恢复原因：Rust 编译耗时无法满足当前高频测试迭代的速度要求。
> 因此 C# 日常开发不依赖 Rust 构建，也不要求每次改动都同步 Rust 或执行跨语言对拍。
> Rust 实现仍保留在仓库的 `rust/` 目录；跨语言同步与对拍由明确的兼容性任务决定。

## 各项目角色

| 项目 | 角色 |
|---|---|
| `ShadowEmpire.Sim/` | **C# 模拟引擎实现** —— 当前活跃的开发与运行底座 |
| `ShadowEmpire.Sim.Tests/` | 引擎机制测试 |
| `ShadowEmpire.Sim.sln` | C# sim 与机制测试解决方案 |
| `ParityDump/` | 跨语言黄金向量生成工具；仅在明确进行兼容性验证时使用 |
| `ShadowEmpire.WarCore/` | 界河 C#（栈二活体）；当前冻结，仅保留既有气候 golden 相关用途 |
| `ShadowEmpire.Demo.WarMap/` | 界河控制台 demo：`--verify` 同种子推演验证、`--climate` 气候推演与时间线输出 |
| `ShadowEmpire.Demo.CoalHill/` | 煤山那一夜（栈一活体调用方，推演用） |
| `ShadowEmpire.Sim.Bench/` | C# 引擎基准工具（结果见 `RESULTS.md`）；用于观察 C# 路径表现，不替代 Rust 实测数据 |

## 快速构建与测试

以下命令在仓库根目录执行，不需要先构建 Rust：

```bash
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln

# 示例推演
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --climate
```

## 跨语言兼容性工具（按需）

只有在某项工作明确要求验证 C# 与 Rust 的一致性时，才运行黄金向量生成和对应 Rust 测试：

```bash
dotnet run --project verify/ParityDump
cargo test --manifest-path rust/Cargo.toml
```

不要把这组命令加入普通 C# 开发的必经循环。若两侧实现出现差异，应在对应兼容性任务中记录差异和处理决定，不得因此阻塞 C# 快速迭代。

## 维护纪律

- **C# 路径可独立演进**：日常机制开发和测试以本目录 C# 实现为准；无需为了保持形式上的双侧同步而增加 Rust 编译等待。
- **明确跨语言目标再同步**：只有任务明确要求两种语言保持某项机制一致时，才安排两侧实现、黄金向量和对拍测试。
- **游戏层规则留在调用方**：本目录保持通用模拟能力，不引入 MONSTER 或其他游戏的专属规则、势力和人物逻辑。
- **保持项目身份稳定**：项目名 / 命名空间 / 程序集名一律不随意修改，避免破坏现有引用。

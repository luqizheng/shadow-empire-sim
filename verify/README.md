# verify/ —— .NET 数据侧(C#)

> 2026-10-27 口径更新:引擎以 Rust 为主实现(`rust/sim`,语义基准;游戏层
> `games/ShadowEmpire.Bevy` 独走);全部 .NET/C# 件收拢本目录,
> 角色 = **数据推演与数据测试**。
> C# build/test 秒级 —— 这是选 .NET 做推演与测试环的理由:
> 引擎两侧改动后,在这里快速跑种子推演与对拍,确认没断。

## 各件角色

| 件 | 角色 |
|---|---|
| `ShadowEmpire.Sim/` | 引擎的 **C# 镜像实现** —— 与 `rust/sim` 语义一致,是数据推演与数据测试的运行底座 |
| `ShadowEmpire.Sim.Tests/` | 引擎机制测试(158 个;不读任何数据文件) |
| `ShadowEmpire.Sim.sln` | 只含上面两个项目 |
| `ParityDump/` | 黄金向量生成器(RNG/warmer;读引擎私有成员)—— 跨语言一致性对拍的数据测试件 |
| `ShadowEmpire.WarCore/` | 界河 C#(栈二活体)—— **已冻结**,仅作气候跨语言 golden 的生成器 |
| `ShadowEmpire.Demo.WarMap/` | 界河控制台 demo —— **数据推演**入口:`--verify` 同种子双跑对拍、`--climate` 气候推演与时间线输出 |
| `ShadowEmpire.Demo.CoalHill/` | 煤山那一夜(栈一活体调用方,推演用) |
| `ShadowEmpire.Sim.Bench/` | 引擎基准 · **C# 镜像侧**(结果见 `RESULTS.md`) |
| `rust-bench/` | 引擎基准 · **Rust 主实现侧**(独立 Cargo 包,不进 `rust/` 工作区;结果见 `RESULTS.md`)—— 引擎语义主实现的实测以本件为准,C# 读数仅作跨语言对照 |

## 数据推演与数据测试(全在仓库根执行)

```bash
dotnet build verify/ShadowEmpire.Sim.sln            # 引擎 C# 镜像
dotnet test  verify/ShadowEmpire.Sim.sln            # 158 机制测试

dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify      # 同种子双跑推演,世界史逐条对拍
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --climate     # 5 种子气候推演 + 天气时间线

dotnet run --project verify/ParityDump              # 重生成黄金向量(须在仓库根;之后 git diff 应零变化)
```

## 纪律

- **引擎算法改动必须两侧同步**:引擎语义基准是 `rust/sim`,先改 Rust,
  再同步改本目录 C# 镜像,跑 `ParityDump` 重生成向量并提交 ——
  向量变了而两侧测试不同绿 = 对拍断裂。
- **游戏层不再镜像**:后继游戏特性只落 `games/ShadowEmpire.Bevy`;
  `ShadowEmpire.WarCore` 保持冻结,气候推演真值输出(`--climate`)是它存续的全部理由。
- 项目名 / 命名空间 / 程序集名一律不改(改名破坏引用,CLAUDE.md 已有前车之鉴)。

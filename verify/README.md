# verify/ —— .NET 数据侧(C#)【archived】

> **2026-12-10 起:本目录整体 archived / unmaintained。** 引擎以 `rust/sim` 为
> **唯一正式实现**(语义、正确性与性能基准);C# 侧停止维护 —— 不再与 Rust 同步,
> 不修复缺陷、不加回归测试、不重新生成 benchmark,C# benchmark 不属于当前
> Rust 性能基线。历史代码与历史测试数据保留,以下角色与命令为历史记录。
>
> 历史口径(2026-10-27):全部 .NET/C# 件收拢本目录,角色 = **数据推演与数据测试**;
> C# build/test 秒级,用于引擎两侧改动后快速跑种子推演与对拍。

## 各件角色(历史)

| 件 | 角色 |
|---|---|
| `ShadowEmpire.Sim/` | 引擎的 **C# 镜像实现(archived)** —— 曾与 `rust/sim` 语义一致,是历史数据推演与数据测试的运行底座 |
| `ShadowEmpire.Sim.Tests/` | 引擎机制测试(158 个;不读任何数据文件) |
| `ShadowEmpire.Sim.sln` | 只含上面两个项目 |
| `ParityDump/` | 黄金向量生成器(RNG/warmer;读引擎私有成员)—— 跨语言一致性对拍的数据测试件 |
| `ShadowEmpire.WarCore/` | 界河 C#(栈二活体)—— **已冻结**,仅作气候跨语言 golden 的生成器 |
| `ShadowEmpire.Demo.WarMap/` | 界河控制台 demo —— **数据推演**入口:`--verify` 同种子双跑对拍、`--climate` 气候推演与时间线输出 |
| `ShadowEmpire.Demo.CoalHill/` | 煤山那一夜(栈一活体调用方,推演用) |
| `ShadowEmpire.Sim.Bench/` | 引擎基准(结果见 `RESULTS.md`) |

## 数据推演与数据测试(全在仓库根执行)

```bash
dotnet build verify/ShadowEmpire.Sim.sln            # 引擎 C# 镜像
dotnet test  verify/ShadowEmpire.Sim.sln            # 158 机制测试

dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify      # 同种子双跑推演,世界史逐条对拍
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --climate     # 5 种子气候推演 + 天气时间线

dotnet run --project verify/ParityDump              # 重生成黄金向量(须在仓库根;之后 git diff 应零变化)
```

## 纪律

- **archived(2026-12-10 起)**:引擎算法改动**只改 Rust**,不再同步本目录;
  引擎语义与性能问题一律以 `rust/sim` 为准。历史命令(如下方 build/test)仅为
  复现历史数据保留。
- **游戏层不再镜像**:后继游戏特性只落 `games/ShadowEmpire.Bevy`;
  `ShadowEmpire.WarCore` 保持冻结,气候推演真值输出(`--climate`)是它存续的全部理由。
- 项目名 / 命名空间 / 程序集名一律不改(改名破坏引用,CLAUDE.md 已有前车之鉴)。

# verify/ —— C# 验证侧

> 2026-10-27 仓库结构重排:Rust 升为主实现(`rust/sim` + `games/ShadowEmpire.Bevy`),
> 全部 C# 件收拢本目录,角色 = **对拍真值源 + 快速验证环**。
> C# build/test 秒级 —— 这是它当验证环的理由:改完引擎两侧,在这里快速确认对拍没断。

## 各件角色

| 件 | 角色 |
|---|---|
| `ShadowEmpire.Sim/` | 引擎**参考实现**(真值源)—— 引擎语义以它的源码为基准 |
| `ShadowEmpire.Sim.Tests/` | 引擎机制测试(158 个;不读任何数据文件) |
| `ShadowEmpire.Sim.sln` | 只含上面两个项目 |
| `ParityDump/` | 黄金向量生成器(RNG/warmer;读引擎私有成员,真值源 = 引擎自身) |
| `ShadowEmpire.WarCore/` | 界河 C#(栈二活体)—— **已冻结**,仅作气候跨语言 golden 的真值发生器 |
| `ShadowEmpire.Demo.WarMap/` | 界河控制台 demo:`--verify` 双跑对拍、`--climate` 气候自检与真值输出 |
| `ShadowEmpire.Demo.CoalHill/` | 煤山那一夜(栈一活体调用方) |
| `ShadowEmpire.WarGodot/` | Godot 4.7 C# 前端(界河可玩演示;`.godot/` 缓存随本机路径重建) |
| `ShadowEmpire.Sim.Bench/` | 引擎基准(结果见 `RESULTS.md`) |

## 快速验证环(全在仓库根执行)

```bash
dotnet build verify/ShadowEmpire.Sim.sln            # 引擎参考实现
dotnet test  verify/ShadowEmpire.Sim.sln            # 158 机制测试

dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify      # 同种子双跑,世界史逐条对拍
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --climate     # 5 种子气候自检 + 天气时间线

dotnet run --project verify/ParityDump              # 重生成黄金向量(须在仓库根;之后 git diff 应零变化)
```

## 纪律

- **引擎算法改动必须两侧同步**:先改 `rust/sim`,同步改本目录参考实现,再跑
  `ParityDump` 重生成向量并提交 —— 向量变了而两侧测试不同绿 = 对拍断裂。
- **游戏层不再镜像**:后继游戏特性只落 `games/ShadowEmpire.Bevy`;
  `ShadowEmpire.WarCore` 保持冻结,气候真值输出(`--climate`)是它存续的全部理由。
- 项目名 / 命名空间 / 程序集名一律不改(改名破坏引用,CLAUDE.md 已有前车之鉴)。

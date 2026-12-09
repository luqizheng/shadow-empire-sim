# ShadowEmpire.Sim

**确定性、可重放、无渲染的世界模拟内核** —— 引擎为 **Rust 实现**(`rust/sim`),
**Rust 是唯一正式实现**;`verify/` 下的 .NET/C# 代码自 **2026-12 起 archived / unmaintained**
(历史代码与历史数据保留,不再修复、不加回归测试、不再重新生成 benchmark,不作为受支持实现)。

引擎不是游戏:不含 UI、渲染、存档、网络、音频。
引擎也不是应用:没有入口类、没有可执行程序。

## 目录(按主从角色)

| 目录 | 角色 |
|---|---|
| `rust/` | **引擎主实现(唯一正式实现)** —— Rust 引擎 crate(零第三方依赖)与移植规约;新引擎特性在此首发 |
| `games/ShadowEmpire.Bevy/` | **主游戏前端** —— 消费 `rust/sim`;后继游戏特性在此独走 |
| `verify/` | **.NET 数据侧(archived)** —— C# 镜像与推演件停止维护(2026-12 起),历史代码与历史数据保留(见 [verify/README](verify/README.md)) |
| `ShadowEmpire.AiFramework/` | 调用方 C# LLM 库(既非引擎也非验证件,暂留根) |
| `docs/engine/` | 引擎开发文档集 |
| `site/` | 教学文档(VitePress):`cd site && npm install && npm run dev` |

**维护策略**(2026-10 起;**2026-12 调整:C# 侧归档**):

- **引擎以 Rust 为唯一正式实现**:`rust/sim` 是引擎主实现,引擎语义、正确性与
  性能结论一律以它为准。`verify/ShadowEmpire.Sim`(C# 镜像)自 2026-12 起停止维护,
  **不再要求与 Rust 同步**,不再为其加回归测试、修缺陷或重新生成 benchmark;
  历史代码与历史测试数据保留。
- **.NET 侧(archived)曾做数据推演与数据测试**:同种子世界推演与世界史逐条对拍、
  天气时间线输出(`--verify` / `--climate`)、机制测试与跨语言黄金向量对拍 ——
  这些能力自 2026-12 起不再维护;C# benchmark 不属于当前 Rust 性能基线。
- **游戏层 Rust 独走**:后继游戏特性只落 `games/ShadowEmpire.Bevy`;
  `verify/ShadowEmpire.WarCore`(界河)冻结,仅作气候跨语言 golden 的生成器。

## 硬约束(不得破;Rust 侧同守,C# 镜像已 archived、约束描述保留为历史)

1. **零反向依赖**:引擎不得引用任何外部项目,不得出现具体势力名 / 人名 / 地名,不得硬编码数据路径。
2. **唯一随机源**:随机只能走 `SimRNG`/`SimRng`;源码中禁止出现 `new Random(`。
3. **append-only 世界史**:发生过的事实只增不改;在途消息是世界史的投影,不是独立队列。
4. **判定权在调用方**:`ImpactResolver` / `RoutePlanner` / `AiDriver` / `ActionTranslator` / `TargetLookup` / `StrategicScheduler` / `StrategicCadence` 一律必须注入,引擎不提供默认实现。
5. **不静默降级**:缺配置、缺渠道表、重复注册、重复入队一律报错。
6. **可复现排序**:任何跨主体 / 跨事件的迭代顺序都必须显式稳定排序。
7. C# 镜像实现语言上限 **C# 9**(`LangVersion=9`,`Nullable=disable`,`TreatWarningsAsErrors=true`);Rust 侧 `#![forbid(unsafe_code)]`、零第三方依赖。

编码标准与架构约束的完整入口见 [CLAUDE.md](CLAUDE.md);引擎说明见 `docs/engine/README.md` 与 `docs/engine/build-and-testing.md`。

## 构建

```bash
# Rust 主实现(唯一正式实现)
cargo test --manifest-path rust/Cargo.toml        # 引擎测试 + C# 黄金向量逐位对拍
cargo test --manifest-path games/ShadowEmpire.Bevy/Cargo.toml   # 游戏层(含跨语言气候 golden)

# .NET 数据侧(archived —— 历史命令,不再维护)
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln
dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify    # 界河双跑推演对拍
dotnet run --project verify/ParityDump                             # 重新生成黄金向量(由 C# 侧采样)
```

**Bevy 前端最小装配样板**见 [games/ShadowEmpire.Bevy](games/ShadowEmpire.Bevy/README.md) ——
演示引擎状态怎么进 Bevy(`NonSendMut` 非 Send 资源)、判定权怎么留在游戏侧、
以及「看见 ≠ 知道」的消息机制。移植规约、C#↔Rust 映射表与显式差异清单见
[rust/PORTING.md](rust/PORTING.md)。

## 数据

**本仓库不含任何游戏数据。** seed / tuning / schema 由调用方提供,通过 `IGameDataPaths` 注入。

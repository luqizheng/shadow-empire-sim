# ShadowEmpire.Sim

**确定性、可重放、无渲染的世界模拟内核**。`.NET 8` 类库（`net8.0`）。

本目录是一个**独立 git 仓库、独立类库**，不隶属任何上层应用。调用方通过 `ProjectReference` 或程序集引用引入它，并自行完成装配。

引擎不是游戏：不含 UI、渲染、存档、网络、音频。
引擎也不是应用：没有入口类、没有可执行程序。

## 内容

- `ShadowEmpire.Sim/` — net8.0 类库，纯逻辑内核（无第三方依赖、无任何平台 SDK 依赖）
- `ShadowEmpire.Sim.Tests/` — 引擎测试（只测机制，不读任何数据文件）
- `site/` — **教学文档**（VitePress）：`cd site && npm install && npm run dev` 起本地预览
- `docs/engine/` — 引擎开发文档集
- `ShadowEmpire.Sim.sln` — 只含引擎自身与引擎测试两个项目

## 硬约束（不得破）

1. **零反向依赖**：引擎不得 `ProjectReference` 任何外部项目，不得出现具体势力名 / 人名 / 地名，不得硬编码数据路径。
2. **唯一随机源**：随机只能走 `SimRNG`；源码中禁止出现 `new Random(`。
3. **append-only 世界史**：发生过的事实只增不改；在途消息是世界史的投影，不是独立队列。
4. **判定权在调用方**：`IImpactResolver` / `IMessageRouting` / `IRoutePlanner` / `IAiDriver` / `IActionTranslator` / `ITargetLookup` / `IStrategicScheduler` / `IStrategicCadence` 一律必须注入，引擎不提供默认实现。
5. **不静默降级**：缺配置、缺渠道表、重复注册、重复入队一律报错。
6. **可复现排序**：任何跨主体 / 跨事件的迭代顺序都必须显式稳定排序。
7. **语言上限 C# 9**（`LangVersion=9`，`Nullable=disable`，`TreatWarningsAsErrors=true`）。

编码标准与架构约束的完整入口见 [CLAUDE.md](CLAUDE.md)；引擎说明见 `docs/engine/README.md` 与 `docs/engine/build-and-testing.md`。

## 构建

```bash
dotnet build ShadowEmpire.Sim.sln
dotnet test  ShadowEmpire.Sim.sln
```

## Rust 移植(已完成)

引擎内核已全量移植为 Rust crate(`rust/sim`,45/46 个 C# 源文件;`WorldTick.cs`
已废弃未移植),供 Bevy 前端直接消费。移植规约、C#↔Rust 映射表、
显式差异清单与逐位对拍机制见 [rust/PORTING.md](rust/PORTING.md)。

```bash
cargo test --manifest-path rust/Cargo.toml   # Rust 单元测试 + C# 黄金向量逐位对拍
dotnet run --project tools/ParityDump        # 重新生成黄金向量(C# 为真值源)
```

**Bevy 前端最小装配样板**见 [games/ShadowEmpire.Bevy](games/ShadowEmpire.Bevy/README.md) ——
演示引擎状态怎么进 Bevy(`NonSendMut` 非 Send 资源)、判定权怎么留在游戏侧、
以及「看见 ≠ 知道」的消息机制。

## 数据

**本仓库不含任何游戏数据。** seed / tuning / schema 由调用方提供，通过 `IGameDataPaths` 注入。

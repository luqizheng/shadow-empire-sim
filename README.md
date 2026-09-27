# ShadowEmpire.Sim

《暗流涅槃》与《暮城棋局》共用的**引擎层**。本目录是独立 git 仓库，被两个宿主以 git submodule 引用。

| 宿主 | 挂载点 | 游戏层 |
|---|---|---|
| `aaa`（《暮城棋局》/ NeoHarbor） | `aaa/engine/` | `NeoHarbor.Game` |
| `policy`（《暗流涅槃》/ Nirvana） | `policy/engine/` | `Nirvana.Core` / `Nirvana.Cli` / `Nirvana.Server` |

## 内容

- `ShadowEmpire.Sim/` — net8.0 类库，纯逻辑内核（无第三方依赖、无 UnityEngine 依赖）
- `ShadowEmpire.Sim.Tests/` — 引擎侧测试（只测机制，不读任何数据文件）
- `docs/engine/` — 引擎的独立开发文档（5 册）
- `ShadowEmpire.Sim.sln` — 只含引擎两个项目

## 硬约束（不得破）

1. **零反向依赖**：引擎不得 `ProjectReference` 任何宿主项目，不得出现具体势力名 / 人名 / 地名，不得硬编码数据路径。依赖方向恒为 `宿主 → 引擎`。
2. **唯一随机源**：随机只能走 `SimRNG`；源码中禁止出现 `new Random(`。
3. **append-only 世界史**：发生过的事实只增不改；在途消息是世界史的投影，不是独立队列。
4. **判定权在宿主**：`IImpactResolver` / `ITargetStateProvider` / `IMessageRouting` / `IPerceptionInterpreter` / `IResolutionFactory` 一律必须注入，引擎不提供默认实现。
5. **不静默降级**：缺配置、缺渠道表、重复注册、重复入队一律报错。
6. **可复现排序**：任何跨主体 / 跨事件的迭代顺序都必须显式稳定排序。
7. **语言上限 C# 9**（`LangVersion=9`，`Nullable=disable`，`TreatWarningsAsErrors=true`）。

详见 `docs/engine/README.md` 与 `docs/engine/build-and-testing.md`。

## 构建

```bash
dotnet build ShadowEmpire.Sim.sln
dotnet test  ShadowEmpire.Sim.sln
```

## 数据

**本仓库不含任何游戏数据。** seed / tuning / schema 由各宿主的游戏层提供（如 `policy/sim/data/`），通过 `IGameDataPaths` 注入。
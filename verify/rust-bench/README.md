# rust-bench · ShadowEmpire.Sim 引擎内核(Rust 主实现)性能基准

独立调用方程序,测量 **Rust 引擎主实现**(`rust/sim`,栈二 `SimWorld` 系)的
可复现性能基线。**一行不改引擎生产逻辑,零第三方依赖,不做任何优化** ——
只测量与报告。

与 C# 镜像侧的 `verify/ShadowEmpire.Sim.Bench/`(含其
[RESULTS.md](../ShadowEmpire.Sim.Bench/RESULTS.md))同构对齐:同样的装配形状、
同样的负载定义、同样的档位,读数可直接对照。**C# 数据只作对照,不替代
Rust 实测**(引擎语义主实现是 Rust)。

## 测的是什么(边界先行)

| 项 | 取值 |
|---|---|
| 管线 | 只测**栈二**(`SimWorld` / `EventRouter` / `InFlightQueue` / `ActionSubmitter` / `ImpactPipeline` / `SimLoop` 六阶段)。栈一没有影响阶段,测它会得到"世界史在长、世界不变"的假绿 |
| 循环 | `SimLoop` 六阶段;战略层**不装配**(无 LLM)—— 引擎内核吞吐不含推理耗时 |
| 动作注入 | 走 `AiDriver`(每主体一个驱动,注册进 `SimLoop` 阶段③)—— 生产路径;不直接怼 `ActionSubmitter` |
| 每 tick 负载 | 纯动作组:每主体 1 个 `ResolvedAction`;消息组另计每主体 k 条消息 |
| 结算 | 每次 `apply_impact` 返回 1 条 `FieldChange`(值必变)⇒ 每动作落 **2 条事实**(`ActionResolvedFact` + `StateChangedFact`),世界真的在变 |
| 随机 | 全部 `SimRng` 分域流,装配期建流、长期持有;仓库内零 `rand` 依赖 |
| 计时 | `std::time::Instant`,阶段计时按 `SimLoop::step` 原序逐相打点;测量前每规模 40 tick 预热(丢弃) |
| 内存 | 包装 `std::alloc::System` 的计数分配器(全进程口径,各场景一致) |
| 正确性 | 每个场景跑完立即断言:driver/resolver 被调数 = N×T、事实数 = 2·N·T + 消息事实、投递/感知/在途对账;断言失败即 panic(响亮失败) |
| 确定性 | 同种子双跑,世界终态校验和(逐条事实 FNV-1a)必须逐位一致 |

## 运行

```powershell
cd verify\rust-bench
cargo build --release
cargo run --release                # 全部实验组(a b c d g)
cargo run --release -- -a          # 只跑某组;a/b/c/d/g 可任意组合
```

要求:Rust stable(实测 rustc 1.100.0);从 `verify/rust-bench/` 目录运行
(输出写在相对路径 `results/`)。全套一次约几分钟,其中 G 组(N=10000)
最重;内存不足时 G 组会按投影守卫跳过并在 CSV 里记录原因,不静默。

> 本项目**不加入** `rust/` 的 Cargo 工作区(工作区成员只有 `sim`)——
> 引擎构建与测试完全不受本基准影响;与 C# 侧基准不进 `.sln` 同约定。

## 实验组

| 组 | 内容 | 档位 |
|---|---|---|
| `-a` | **主表**:纯动作负载,每主体每 tick 1 动作 | N ∈ {50,200,500,1000,2000} × T ∈ {200,1000} |
| `-b` | **消息伸缩**:每主体每 tick 1 条消息(fanout=1,延迟 0~1),含零消息基线 | N ∈ {50..2000},25 tick |
| `-c` | **路由代价**:fanout ∈ {1,4,8};每主体消息数 k ∈ {1,4,16};大量已到期(delay=0)/ 大量未到期(delay=600) | N=500 / {500,2000} / N=1000 × 50 tick |
| `-d` | **确定性**:同种子双跑逐位比对(纯动作 + 消息负载各一档) | 短程 |
| `-g` | **探索**:N=10000(纯动作) | T ∈ {200,1000},内存守卫 24 GB |

## 输出

| 文件 | 内容 |
|---|---|
| `results/raw-summary.csv` | 每个场景一行的全量汇总(wall / ms/tick / p50 / p95 / max / actions/s / facts / 计数器 / 分阶段耗时 / 分配量 / 校验和)。每次运行重建;仓库内保留两轮标注副本 `raw-summary-runA.csv` / `raw-summary-runB.csv` 作跨进程确定性对照 |
| `results/pertick-<TAG>.csv` | 逐 tick 原始数据(总耗时 + 六阶段分相耗时 + live 内存采样) |
| `results/env.txt` | OS / CPU / 内存 / rustc / 构建配置 / 预热与重复策略 |
| `full-run.log` | 完整控制台输出(含分桶表、WorldView 探针、确定性双跑记录);`full-run-runA.log` 为另一轮存档 |
| [RESULTS.md](RESULTS.md) | 分析报告(实测事实 / 拟合推断 / 未验证假设三栏分明) |

复现判据:同机器同构建下,`raw-summary.csv` 各行的计数器列与 checksum 列
必须逐位一致(计时列允许波动);checksum 跨进程稳定 —— 可用于回归对拍。

## 结构

```
src/main.rs     实验编排、输出表、环境采集
src/harness.rs  栈二装配 + 逐 tick 六阶段驱动 + 正确性断言 + 终态校验和
src/seams.rs    调用方接缝(Agent / AiDriver / Translator / Resolver /
                Targets / RoutePlanner / Cadence)—— 引擎不给默认实现
src/stats.rs    分位数 / 最小二乘 / 逐段指数 / 分桶(手写,零依赖)
src/alloc.rs    计数全局分配器(唯一 unsafe,只包 System)
```

## 已知限制

- 计数分配器给每次分配加 2~3 次原子 RMW —— 全场景一致偏置,场景间可比,
  绝对值略偏保守。
- 单 tick 消息数受 `MessageId` seq 16 位上限约束(≤ 65 536),单 tick 事实数
  受 `FactId` seq 16 位约束 —— 本基准最大档(k=16 × N=2000 = 32 000 条消息、
  36 000 条事实)留有余量,未触顶。
- Windows 下的真实 RSS(working set)未采集;内存读数是分配器口径的
  live / peak / cumulative,与 .NET `GC.GetTotalMemory` 对照时注意口径差。

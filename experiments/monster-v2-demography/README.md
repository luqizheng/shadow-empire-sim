# MONSTER V2 — 人类无魔法人口模型 C# 校准实验

本目录是 MONSTER 游戏领域的独立人口学验证程序，不属于通用模拟引擎。它不引用 `verify/ShadowEmpire.Sim`，也不修改 Rust/C# 引擎镜像。

## 当前状态

**PROTOTYPE / VALIDATION V0.1 EXECUTED — 参数冻结状态未变，等待人工复审**

本版在 .NET 8（Release，TreatWarningsAsErrors）下通过全部自动化测试；随机抽样已替换为精确算法（见下）；JSON 配置与结构化 JSON 输出已实现；50 seeds × 6 场景批量实验已实际运行并写入 `reports/monster-v2-human-demography-csharp-validation-v0.1.md`。**参数本身仍未冻结，不得将其视为人口模型 V1.0。** 参数状态（亦记录在 `config/monster-v2-human-baseline-west7.json` 的 `parameterStatus` 字段）：

- Day 0 总人口 5,000 万：校准场景输入（CONFIRMED）。
- 年龄结构 0–14 36%、15–24 18%、25–44 27%、45–64 15%：CONFIRMED；65+ 共 4% 暂按 65–84 岁均匀拆分：ASSUMPTION（未确认为事实）。
- 出生贡献系数：PROPOSED。
- West 5/6/7 死亡曲线：PROPOSED 历史模型生命表候选。
- 95+ 年度风险：ASSUMPTION，开放组平均危险率年度化近似。
- 事件死亡 6‰：压力测试输入（PRESSURE-TEST-INPUT），不是历史普遍事实。

完整参数来源见 MONSTER 仓库：
`design/monster/monster-v2-demographic-baseline-calibration-report-v0.1.md`

## 运行

需要 .NET 8 SDK。在仓库根目录执行：

```bash
# 确定性 30 年（West 7）
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -c Release -- --years 30 --curve 7 --mode Deterministic

# CSV 与 JSON 双输出
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -c Release -- --years 30 --curve 7 --event-rate 0.006 --mode Deterministic --output west7-event.csv --json-output west7-event.json

# 随机模式（固定 seed 可复现）
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -c Release -- --years 30 --curve 7 --mode Stochastic --seed 1000 --output west7-seed1000.csv

# 从 JSON 配置运行（后续标志覆盖对应字段）
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -c Release -- --config experiments/monster-v2-demography/config/monster-v2-human-baseline-west7.json
```

测试与构建：

```bash
dotnet build experiments/monster-v2-demography/MonsterV2.Demography.sln -c Release
dotnet test experiments/monster-v2-demography/MonsterV2.Demography.sln -c Release
```

## JSON 配置（schemaVersion 1）

`config/monster-v2-human-baseline-west7.json` 是完整示例。字段：

| 字段 | 说明 | 校验 |
|---|---|---|
| `schemaVersion` | 必须 = 1 | 必填 |
| `initialPopulation` | 初始总人口 | > 0，有限 |
| `ageBuckets` | 初始年龄桶（name/minAge/maxAgeInclusive/initialShare） | 0 ≤ 年龄 ≤ 94；不重叠；份额 ≥ 0 且总和 = 1（±1e-9） |
| `birthCoefficients` | 出生贡献系数区间（minAge/maxAgeInclusive/coefficient） | 不重叠；系数 ∈ [0, 1] |
| `westLevel` | 生命表曲线 | 5 / 6 / 7 |
| `eventMortalityRate` | 年度事件死亡比例 | ∈ [0, 1) |
| `years` | 模拟年数 | ∈ [1, 500] |
| `mode` | Deterministic / Stochastic | 枚举 |
| `seed` | 随机种子 | 整数（不使用系统时间） |
| `parameterStatus` | 可选文档字段：参数状态标签 | 仅允许 CONFIRMED / ASSUMPTION / PROPOSED / PRESSURE-TEST-INPUT |

校验规则：除 `parameterStatus` 外全部字段必填；未知字段（含拼写错误）拒绝；缺失字段报错并指名；NaN/Infinity/负值拒绝（JSON 本身不接受 NaN/Infinity 字面量，越界数值如 `1e400` 亦被拒绝）。代码内默认配置与基线 JSON 数值完全一致（回归测试断言两者 30 年结果逐位相同）。

## JSON 年度输出（schemaVersion 1）

`--json-output path.json` 生成独立结构化文件（不依赖控制台/日志文本）。顶层含 `schemaVersion/curveLevel/seed/simulationMode/eventMortalityRate/initialPopulation` 与 `years` 数组；每一年含：

`year`、`start_population`、`births`、`natural_deaths`、`event_deaths`、`end_population`、`age_cohorts`（年末 96 个单岁队列，索引 95 为 95+ 开放桶）、`conservation_delta`、`curve_level`、`seed`、`simulation_mode`。

数值使用与 CSV 相同的 invariant 往返（"R"）格式，CSV 与 JSON 共享字段逐位一致；写入器在落盘前校验 `age_cohorts` 之和 = `end_population` 与年度守恒恒等式。

## 随机抽样算法

无第三方依赖；全部按已发表论文实现，不使用任何正态近似：

| 分布 | 参数范围 | 算法 |
|---|---|---|
| 二项 | n·min(p,1−p) ≤ 30 | CDF 顺序反演（精确，均值邻域 O(n·min(p,1-p))，带重启保护） |
| 二项 | n·min(p,1−p) > 30 | BTPE 拒绝抽样（Kachitvichyanukul & Schmeiser, CACM 31(2), 1988），摊还 O(1) |
| Poisson | 0 < λ < 10 | 乘积法（product of uniforms，精确） |
| Poisson | λ ≥ 10 | PTRS 变换拒绝法（Hörmann, Insurance: Math. & Econ. 12, 1993；对数 pmf 用 Loader 2002 稳定式），摊还 O(1) |
| 均匀 | — | SplitMix64（Steele/Lea/Black），状态仅由整数 seed 派生 |

说明：

- 固定 seed 完全可复现；相邻 seed 产生不同轨迹（SplitMix64 混合初始化）。
- 极大样本不做逐个体循环：BTPE/PTRS 均摊 O(1)，反演法均摊 O(n·min(p,1-p)) 且 n·min(p,1-p) ≤ 30。
- 非整数人口计数（事件死亡按比例分摊后可能出现）按 `n = floor(n) + f` 处理：`Binomial(floor(n), p)` 加一次 `Bernoulli(f·p)`，期望无偏，并截断到 n 保证队列非负。
- 统计性质由 17 个专项测试覆盖：均值/方差 6 标准误差容差、小样本卡方拟合、边界概率 0/1、非法参数快速失败、固定 seed 复现、支撑集不变量。

### 50 seeds 批量实验

在 Windows PowerShell（5.1 或 pwsh 均可）中从仓库根目录运行：

```powershell
powershell -ExecutionPolicy Bypass -File experiments/monster-v2-demography/scripts/run-50-seeds.ps1
```

默认执行 West 5/6/7 × 无事件/6‰ 事件死亡 × seeds 1000–1049，共 300 次 30 年随机模拟 + 6 次确定性参照。每个 seed 的完整年龄队列 CSV 与 JSON 保存在 `artifacts/monster-v2-demography/50-seeds/`，并生成 `summary.csv` 与 `summary.json`：

- Year 1/10/20/30 人口均值；Year 30 样本标准差与 P05/P50/P95；
- 出生/自然死亡/事件死亡总数（及单次运行均值）；
- 全部年度守恒最大绝对误差；每场景与总运行时间；
- 同场景确定性参照（Y1/10/20/30），用于与 Python 校准表对照。

汇总结果记录在 `reports/monster-v2-human-demography-csharp-validation-v0.1.md`。

## 结算定义

每年顺序：

1. 使用年初年龄队列与年龄出生贡献系数计算出生期望（随机模式：Poisson 抽样）。
2. 对年初各年龄队列结算自然死亡（随机模式：每岁二项抽样）。
3. 事件死亡预算按年初人口乘事件死亡率确定，在自然死亡后按剩余人口比例分摊（随机模式：对剩余人口整体二项抽样）。
4. 存活人口年龄推进；95+ 留在开放年龄桶（年度风险 = 开放组平均危险率年度化，非 qx=1）。
5. 新生儿加入 0 岁队列。

逐年守恒：`年末 = 年初 + 出生 - 自然死亡 - 事件死亡`。

## 重要实现限制

- 确定性年龄队列为单岁桶；1–4 岁与五岁组使用相邻边界 nqx 的恒定年度风险近似。
- 95+ 按开放组平均危险率封顶，无法表达 95 岁以上逐岁风险递增；不能把开放组 qx=1 当作年度概率。
- 出生系数仅覆盖 15–44 岁，其余年龄系数为 0。
- C# 随机流与 Python NumPy PCG64 不同：对齐按统计量（均值/标准差/分位数）而非逐 seed 轨迹；参考数据不被修改迁就 C#。
- 事件死亡整体比例分摊是设计定义，不是按岁独立抽样。
- 65+ 初始 4% 均匀拆分 65–84 是 ASSUMPTION，未确认为事实。

## 后续验收

1. ~~运行 dotnet build~~ / ~~运行自动化测试~~（78 项全部通过）。
2. ~~对照校准报告复现 Day 0 出生/死亡率与 30 年结果~~（测试覆盖）。
3. ~~运行 50 seeds（1000–1049）并记录均值、标准差、分位数~~（`reports/`）。
4. 人工独立复审：参数、风险转换、初始化、随机抽样与人口守恒。
5. 复审通过后由人工创建正式 PR；本分支不自行合并。

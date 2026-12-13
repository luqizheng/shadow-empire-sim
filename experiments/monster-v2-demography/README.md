# MONSTER V2 — 人类无魔法人口模型 C# 校准实验

本目录是 MONSTER 游戏领域的独立人口学验证程序，不属于通用模拟引擎。它不引用 `verify/ShadowEmpire.Sim`，也不修改 Rust/C# 引擎镜像。

## 当前状态

**PROTOTYPE / NOT ACCEPTED**

本版已建立独立年龄队列模型、命令行入口和基础回归测试。**尚未在 .NET 环境编译运行，也尚未完成 50 seeds 统计验收；不得将其视为人口模型 V1.0。** 参数状态：

- Day 0 总人口 5,000 万：校准场景输入。
- 年龄结构 0–14 36%、15–24 18%、25–44 27%、45–64 15%、65–84 4%：ASSUMPTION。
- 出生贡献系数：PROPOSED。
- West 5/6/7 死亡曲线：PROPOSED 历史模型生命表候选。
- 95+ 年度风险：ASSUMPTION，开放组平均危险率年度化近似。
- 事件死亡 6‰：压力测试输入，不是历史普遍事实。

完整参数来源见 MONSTER 仓库：
`design/monster/monster-v2-demographic-baseline-calibration-report-v0.1.md`

## 运行

在仓库根目录执行：

```bash
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -- --years 30 --curve 7 --mode Deterministic
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -- --years 30 --curve 7 --event-rate 0.006 --mode Deterministic --output west7-event.csv
dotnet run --project experiments/monster-v2-demography/MonsterV2.Demography -- --years 30 --curve 7 --mode Stochastic --seed 1000 --output west7-seed1000.csv
```

### 50 seeds 批量实验（临时统计工具）

在 Windows PowerShell 中从仓库根目录运行：

```powershell
pwsh -File experiments/monster-v2-demography/scripts/run-50-seeds.ps1
```

默认执行 West 5/6/7 × 无事件/6‰ 事件死亡 × seeds 1000–1049，共 300 次 30 年模拟。每个 seed 的完整年龄队列 CSV 保存在 `artifacts/monster-v2-demography/50-seeds/`，并生成 `summary.csv` 与 `summary.json`（均值、样本标准差、P05/P95）。

该脚本会先执行 Release build。它只是批量运行与汇总工具；**当前随机抽样仍是正态近似，汇总结果必须标注 PROVISIONAL，不能据此完成随机验收**。运行脚本前仍须先通过自动化测试。

## 结算定义

每年顺序：

1. 使用年初年龄队列与年龄出生贡献系数计算出生期望。
2. 对年初各年龄队列结算自然死亡。
3. 事件死亡预算按年初人口乘事件死亡率确定，在自然死亡后按剩余人口比例分摊。
4. 存活人口年龄推进；95+ 留在开放年龄桶。
5. 新生儿加入 0 岁队列。

逐年守恒：`年末 = 年初 + 出生 - 自然死亡 - 事件死亡`。

## 重要实现限制（必须在完成验收前解决）

- 当前随机二项抽样使用正态近似；Poisson 在小均值时精确抽样、大均值时使用正态近似。它不是 Python NumPy PCG64，也不是精确的通用 binomial/Poisson 实现。若需要严谨随机实验，应替换为经过测试的抽样算法，并报告与参考统计量的差异。
- 当前确定性年龄队列为单岁桶；1–4 岁与五岁组使用恒定年度风险近似。
- 当前 95+ 按开放组平均危险率封顶，无法表达 95 岁以上逐岁风险递增。
- 当前出生系数数组仅覆盖 0–44 岁，其余年龄系数为 0。
- 当前工作环境没有安装 .NET SDK，因此本轮未能运行 dotnet build/test；必须由具备 .NET 8 SDK 的执行环境验证。
- 不能把任何参考结果写死为输出；必须由模型公式计算并通过独立回归验证。

## 后续验收

1. 运行 dotnet build。
2. 运行现有自动化测试项目，并补齐边界测试。
3. 对照校准报告复现 Day 0 出生/死亡率与 30 年结果。
4. 运行 50 seeds（1000–1049）并记录均值、标准差、5%/95% 分位数。
5. 对参数、风险转换、初始化、随机抽样和人口守恒进行独立审查。

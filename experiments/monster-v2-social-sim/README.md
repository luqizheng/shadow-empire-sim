# MONSTER V2 — 人口社会行为模拟器 V0.1（第一阶段领域验证工具）

独立的 C# Console 程序，用于验证 MONSTER V2 的 NPC 社会模型、人口行为响应模型和
CA（Collective Actor，集体行动主体）形成机制。

**本程序是领域模型验证工具，不是游戏客户端，不是引擎实现，不使用 Bevy / Godot / 数据库 / LLM。**

## 1. 与 ShadowEmpire.Sim 的关系（第一阶段约束）

- 本阶段是**独立的领域模型实验，不使用 ShadowEmpire.Sim**（即使其恢复为 C# 版本也不接入）。
- **不复制** ShadowEmpire.Sim 的 Event / Message / 传播 / 世界史投影等通用机制；
  本程序内的"效果账本"只是本次验证所需的每 Tick 数值流水，不是通用事件系统。
- 只实现了完成本次验证所需的**最小执行循环**（10 阶段直线 Tick 循环，见 `SimRunner.cs`）。
- **领域模型与控制台展示解耦**：`Model/`、`Engine/`、领域结算逻辑不引用展示代码；
  每日报告 DTO 由阶段 10 生成、由应用层（SimRunner）收集，仅流向控制台 / JSON 输出。
- **保留未来接入 ShadowEmpire.Sim 的可能性，但不提前实现适配层**。接缝保持干净：
  领域类型是普通 C# 对象，阶段逻辑是 `SimState` 上的纯函数；将来由
  ShadowEmpire.Sim 负责通用模拟执行、MONSTER 负责社会领域规则。
- **不得因本程序采用了独立 Tick 循环，就认定其为未来正式引擎架构。**

## 2. 目录说明

```
experiments/monster-v2-social-sim/
├── MonsterV2.SocialSim.sln
├── MonsterV2.SocialSim/               # 模拟器主程序（Console，.NET 10 LTS）
│   ├── Program.cs                     # CLI 入口（--days/--seed/--config/--json/--log/--quiet）
│   ├── SimRunner.cs                   # 应用层：10 阶段 Tick 循环 + 报告收集
│   ├── Config/                        # 集中配置 POCO + 加载校验（不静默降级）
│   ├── Model/                         # 领域模型（人口组/世界/领主/CA/意向）——不依赖展示
│   ├── Engine/                        # 最小执行件（确定性 RNG/效果账本/人口台账/校验器）
│   ├── Phases/                        # 10 个 Tick 阶段（领域结算逻辑）
│   ├── Reporting/                     # 展示层（每日报告 DTO/控制台表格/JSON 导出）
│   └── config/village-flood-scenario.json   # 全部可调参数（清河村洪水剧本）
├── MonsterV2.SocialSim.Tests/         # xunit 单元测试（32 个，含任务书 §12 全部 10 项）
├── docs/
│   ├── TEST-REPORT.md                 # 测试报告（环境/逐用例结果/§12 映射/复核证据）
│   ├── DESIGN-MAPPING.md              # 设计规则 ↔ 程序实现对照表（含测试映射）
│   ├── ANALYSIS.md                    # 一次完整模拟的结果分析 + 尚未解决的问题
│   └── sample-run-30d.md              # 完整洪水模拟控制台输出摘录（连续过程）
└── out/                               # 本地运行产物（不入库）
```

## 3. 运行命令

```bash
cd experiments/monster-v2-social-sim

# 构建 + 测试（32 个测试应全绿）
dotnet test MonsterV2.SocialSim.sln

# 运行 30 天标准剧本（种子 42，同种子结果完全可复现）
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42

# 带每日日志与 JSON 导出
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42 \
    --log out/daily.log --json out/result.json

# 只看总结（不逐日打印）
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42 --quiet
```

参数：`--days N`（天数）、`--seed N`（随机种子）、`--config P`（配置文件，默认
`config/village-flood-scenario.json`）、`--json P`（关键状态导出）、`--log P`（每日日志）、
`--quiet`（只输出总结）、`--help`。

可复现性：相同 `--days + --seed + --config` 得到字节级一致的每日报告与 JSON
（测试 `T9` 保障；JSON 含每 Tick 的效果流水与原因）。

## 4. 模型速览

- **1 Tick = 1 天**；普通人口按聚合组模拟（不逐人），领主是唯一独立模拟的重要 NPC。
- 三个社会阶层（富农 100 / 普通农民 600 / 贫农 300）各有独立的
  承压能力、资源储备、洪水敏感度、行动条件——属性互不合并成分数。
- 行动选择考虑：当前压力、承压能力、阶层、可用资源、当前利益（缺粮/带征/修田）、
  可获得的信息板、行动风险（道路/迁徙成本）、可行替代选择（救济预期/互助）。
- CA 形成三条件：**共同目标**（同一 Tick 围绕同一目标选择请愿/集体行动）、
  **实际参与**（≥ 法定人数）、**协调机制**（具备协调能力的发起者）。
  压力再高也不直接生成 CA。
- 领主**决定 ≠ 执行**：承诺不改变任何客观条件；只有实际送达的救济才进入世界状态，
  再经由评估阶段转化为压力变化。
- 每 Tick 统一结算（效果账本 + 人口台账），强制人口守恒校验，破坏即抛错终止。

## 5. 与正式游戏 / 引擎的边界（本阶段不做）

不开发 Bevy 客户端、不实现完整 NPC 人格/国家政治/战争/经济系统、不接入 LLM、
不开发通用模拟器框架、不确定最终 Rust/Bevy 架构（第二阶段另行设计）。

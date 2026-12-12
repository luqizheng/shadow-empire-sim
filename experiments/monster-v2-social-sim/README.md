# MONSTER V2 — 人口社会行为模拟器 V0.2（人口异质性与集体行动组织机制）

基于 V0.1（`monster/population-ca-sim-v0.1`）演进的独立 C# Console 领域验证工具。
V0.2 修正 V0.1 的两个核心简化：**同一阶层内部有了真实的处境差异（Population Cohort）**，
**CA 由组织者 + 共同目标 + 协调过程形成（组织者不再由阶层决定）**。

仍不是游戏客户端、不是引擎实现；不接入 ShadowEmpire.Sim、无 Bevy/Godot/数据库/LLM；
独立最小 10 阶段 Tick 循环，不视为未来正式引擎架构；领域层与展示层解耦。

## 目录

```
experiments/monster-v2-social-sim/
├── MonsterV2.SocialSim/            主程序（.NET 10 LTS Console，零第三方依赖）
│   ├── Model/                      Cohort / Organizer / CollectiveActor / 世界 / 领主 / 意向
│   ├── Engine/                     CohortOps（分裂合并）/ EffectLedger（重定向）/ 台账 / 校验器 / RNG
│   ├── Phases/                     10 阶段 Tick 结算（信息传播、暴露分裂、组织者涌现、联络、统一结算）
│   ├── Reporting/                  控制台表格 / JSON 导出 / 实验指标 CSV
│   └── config/village-flood-scenario.json   全部参数（子组方案/暴露档/信息传播/组织者/合并容限）
├── MonsterV2.SocialSim.Tests/      28 个测试（§十 18 项必测全覆盖，全绿）
└── docs/
    ├── COHORT-MODEL.md             人口子组模型说明（§3 交付）
    ├── ORGANIZER-CA.md             组织者与 CA 形成机制说明（§3 交付）
    ├── SENSITIVITY.md              参数敏感性实验报告（§3 交付）
    ├── V0.1-V0.2-COMPARISON.md     行为对照（§3 交付）
    ├── TEST-REPORT.md              测试报告
    ├── DESIGN-MAPPING.md           设计规则 ↔ 实现 ↔ 测试对照表
    ├── ANALYSIS.md                 结果分析 + 尚未解决的问题
    └── sample-run-30d.md           30 天完整模拟记录摘录
```

## 运行

```bash
cd experiments/monster-v2-social-sim

dotnet test MonsterV2.SocialSim.sln                       # 28 个测试应全绿

# 主剧本（种子 42，30 天；子组明细 + 组织者状态逐日可见）
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42

# 带日志 / JSON / 实验指标
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42 \
    --log out/daily.log --json out/result.json

# 实验模式（§八）
dotnet run --project MonsterV2.SocialSim -- --days 30 \
    --seeds 42,43,44,45,46 --metrics out/exp/baseline.csv --no-console
dotnet run --project MonsterV2.SocialSim -- --days 30 \
    --seeds 42,43,44,45,46 --sweep ca.minparticipants=10,30,60 \
    --metrics out/exp/sweep-minpart.csv --no-console
```

参数：`--days/--seed/--seeds/--set/--sweep/--config/--json/--log/--metrics/--quiet/--help`。
同种子同配置结果字节级可复现（含子组 id 序列与结构事件序列）。

## 模型速览

- 1 Tick = 1 天；普通人口按子组聚合；领主独立模拟。
- 子组（Cohort）：同阶层内按初始烙印（亲属/债务/副业）、洪水暴露档、信息状态、
  行为记忆（求助连击/挫败/受援史）、迁徙可负担性分化；分裂（事件/信息/迁徙结果）
  与合并（状态接近且烙印/信息相容）全部按"移动不复制"，四级守恒逐 Tick 校验。
- 组织者：任何阶层的子组在真实动因（挫败）下涌现；能力抽样与阶层无关；
  联络子组、积累协调、牵头 CA、动机耗尽退出。
- CA 形成七步：共同诉求 → 子组信息 → 组织者发起 → 知情且有动因的参与池达法定人数 →
  实际联络 → 协调强度达标 → 正式形成。压力/同阶层/同村/同时请愿都不构成形成理由。
- 领主决定 ≠ 执行；只有实际送达的救济才改变世界状态并登记子组受援记忆。
- 粮食双信号：当日实际短缺（急性）与储备安全垫（慢性）独立进压力模型。

## 本阶段不做（§十二）

不实现家庭/亲属系统、完整社会阶层制度、政治制度、国家系统、组织内部派系政治、
战争、完整经济系统；不接入 ShadowEmpire.Sim；不开发 Bevy/Rust 客户端。

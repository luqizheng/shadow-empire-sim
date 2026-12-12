# 设计规则 ↔ 程序实现对照表 — V0.2

任务书《MONSTER V2 Social Simulation V0.2》逐条规则与实现的对应。
"实现"列为相对 `MonsterV2.SocialSim/` 的关键代码；V0.1 沿用的部分标注【承 V0.1】。

## 一、人口内部异质性（§三）

| 规则 | 实现 | 测试 |
|---|---|---|
| §3.1 同阶层 ≠ 同状态；聚合模拟不逐人 | `Model/Cohort.cs`（子组 = 状态相似的聚合批） | `T01` |
| §3.2 子组字段：CohortId/Region/Stratum/Count/Pressure/Capacity/Sensitivity/Resources/**MigrationAffordability**/**InformationState**/CurrentActions | Cohort 全字段一一对应；六概念保持独立不合并成分数 | `T01`、`ConfigTests.Shipped_Config_…` |
| §3.3 分裂须有因果：初始化 / 事件差异化损失 / 资源变化 / 迁徙成败 / 救济送达 / 信息传播 | 初始化 `cohortInit`；洪水暴露档分裂（`EventEffectsPhase`）；迁徙折返分裂（`ActionResolutionPhase`）；信息传播波分裂（`WorldUpdatePhase`）；救济按子组分账 | `T04`、`T07` |
| §3.4 合并须状态接近；同阶层不自动合并 | `StateSettlementPhase.MergeCohorts` + `MergeConfig`（烙印相容 + 信息一致 + 压力/资源/记忆容限） | `T05` |
| §3.5 一切移动不复制；四级守恒 | `CohortOps.MoveMembers`；`Validators`（总人口/阶层/子组/谱系/CA 来源账） | `T04`/`T05`/`T07`/`T14` + 每 Tick 全程校验 |
| （额外）分裂对统一结算的影响（§九.4） | `EffectLedger.RetargetSplit`：按人头效果按占比拆分、整组常数（债务）各承全额 | `T06` |

## 二、行动选择用子组状态（§四）

| 规则 | 实现 | 测试 |
|---|---|---|
| 权重沿用但以子组状态计算 | `ActionSelectionPhase.ComputeWeights`（internal 直测） | `T02`（资源→迁徙权重）、`T03`（信息→求助权重，不知情者恒 0） |
| 跨 Tick 状态归子组（§九.2） | SeekHelpStreak/Frustration/LastReliefTick 是 Cohort 字段；受援子组挫败归零、无短缺时挫败衰减 | `T06`（继承）、Assessment 实现 |
| 分裂继承 / 合并加权 | `CohortOps.Split`（整组继承）、`MoveMembers`（按人数加权） | `T06` |
| 不指定分化结果 | 权重全部由状态计算 + 二项抽样 | `Action_Allocation…`（`TestEnv.AssertActionSumsMatch`） |

## 三、组织者（§五、§九.1）

| 规则 | 实现 | 测试 |
|---|---|---|
| 删除阶层级 canCoordinate | 字段从 StratumConfig/JSON/代码全部移除 | `Organizer_Capability_Is_Stratum_Independent` |
| 组织者字段（Id/Region/Stratum/CohortId 来源/Capability/Connections/KnownInfo/Motivation/Availability） | `Model/Organizer.cs` 一一对应 | — |
| 产生有明确来源与因果；不随机造能人；贫农可以；富农不独占 | 初始配置（村中威望者）+ 涌现（子组挫败 ≥ 阈值；能力抽样与阶层无关；每阶层活跃上限与冷却） | `T08`（全贫农村贫农组织者牵头 CA）、`T09`（≥2 阶层来源） |
| 组织者可退出 | Motivation 闲置衰减 ≤ floor 即退出（记录原因） | `MaintainOrganizers` |

## 四、共同目标与 CA 形成（§六）

| 规则 | 实现 | 测试 |
|---|---|---|
| 七步形成过程 | `CaPhase.TryFormCa` + `ContactAndJoin` + 协调强度累积（×组织者能力） | 全链路剧本 + `T10` |
| 负面清单：压力/同阶层/同村/同时请愿/同时洪水 ≠ 形成理由 | 法定人数按"知情 + 真实动因"过滤池判定；压力/阶层/地区不在判据 | `High_Pressure_Alone_Still_Forms_No_CA`、`T10` |
| 跨阶层共同参与；保留原阶层与来源 Cohort | 参与子组带 OriginCohortId；峰值阶层构成快照 | `T11` |
| 生命周期五态 + 加入/退出/改变诉求/回归/迁出 | `ProcessExistingCa` + 谱系回归 `ReturnMembers`；集体迁徙结算 | `T13` |
| 解散不导致参与者消失 | Complete/Dissolve 前全员回归；校验器断言终态 CA 子组为 0 | `T13` + Validators |

## 五、多目标与意向分化（§七）

| 规则 | 实现 | 测试 |
|---|---|---|
| 子组各自意向；分目标统计 | `TickIntents` 按 objective × cohortId 分桶 | `T12` |
| 不同目标不得并成同一 CA | 每个 objective 独立 TryFormCa/CA；组织者一次牵头一个 CA | `T12`（同日两目标 → 两 CA、组织者各自牵头） |

## 六、实验能力（§八）

| 规则 | 实现 |
|---|---|
| 多种子批量 / 参数分布 / 组织者条件 / 协调能力 / 参与门槛 | `Program.cs --seeds/--set/--sweep`（白名单覆写）+ `Reporting/Metrics.cs`（14 类指标 CSV） |
| 指标覆盖 §八全部观察项 | 子组数量、行动比例（全期份额）、迁徙人数与成功率、CA 形成时间/参与/构成/组织者来源/完成解散、村庄与阶层终态人口 |
| 参数效应 vs 种子差异 | 同参数 5 种子给基线带，参数均值差须超带才算真效应——见 SENSITIVITY.md |

## 七、必须修复的 V0.1 问题（§九）

| # | 问题 | 修复 |
|---|---|---|
| 1 | 阶层级 canCoordinate | 已删除（配置+代码+测试三处验证） |
| 2 | 求助连击/挫败感按阶层 | 移入 Cohort 字段 |
| 3 | CA 退出恢复原子组状态 | 谱系回归 `ReturnMembers`（状态随人移动）+ `T13` |
| 4 | 分裂/合并影响结算目标 | `RetargetSplit` 按人头拆分/常数各承全额 + `T06` |
| 5 | 892/890 不一致 | v0.1 分支 worktree 双跑确认 **890**；ANALYSIS.md 已改；V0.2 文档以可复现运行为准 |
| 6 | 单一缺口混两语义 | `World.DailyShortfall`（当日实际短缺）与 `World.ReserveCushion`（储备安全垫）双信号，压力/完成判据分开使用 | `T18b` |
| 7 | 重要状态变化留原因 | 效果流水（934+ 条带 Note）、结构事件（分裂/合并/涌现/联络/退出全带 Detail）、CA 行动史、政治响应原因、每 Tick 备注 |

## 八、§十 十八项测试 ↔ 测试代码

| # | 必须验证 | 测试（`MonsterV2.SocialSim.Tests/`） |
|---|---|---|
| 1 | 同阶层多子组不同状态 | `CohortTests.T01` |
| 2 | 资源差异 → 迁徙倾向差异 | `T02` |
| 3 | 信息差异 → 求助/请愿差异 | `T03` |
| 4 | 分裂后总量守恒 | `T04` |
| 5 | 合并后总量守恒 | `T05` |
| 6 | 分裂后历史不丢 | `T06` |
| 7 | 迁徙台账正确 | `T07` |
| 8 | 贫农可成组织者 | `OrganizerTests.T08` |
| 9 | 富农非唯一来源 | `T09` |
| 10 | 无组织者不成 CA | `T10` |
| 11 | 跨阶层参与 | `CaFormationTests.T11` |
| 12 | 不同目标不并 CA | `T12` |
| 13 | 退出后正确恢复 | `T13` |
| 14 | 不重复计数 | `T14` |
| 15 | 同种子一致 | `RegressionTests.T15` |
| 16 | 异种子合理差异 | `T16` |
| 17 | 统一结算恰好一次 | `T17` |
| 18 | V0.1 验收延续 | `T18`（决定≠送达）、`T18b`（双信号）、`T18c`（30 天逐 Tick 守恒） |

其余：`ConfigTests`（配置严格校验 6 项）。合计 **28 个测试**。

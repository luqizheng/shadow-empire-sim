# 设计规则 ↔ 程序实现对照表

任务书《MONSTER V2 — C# 人口社会行为模拟器 V0.1》逐条规则与实现的对应关系。
"实现"列为关键代码位置（相对 `MonsterV2.SocialSim/`）。

## 一、总则（任务书 §1、§2 设计原则）

| # | 设计规则 | 实现 | 备注 |
|---|---|---|---|
| 1 | 1 Tick = 1 天 | `SimRunner.RunTick` | 每 Tick 依序过 10 阶段 |
| 2 | 普通人口聚合模拟，不逐个 NPC | `Model/PopulationGroup.cs`；`Engine/Rng.Binomial`（二项分配人数） | 组内无个体身份 |
| 3 | 重要 NPC 独立模拟 | `Model/LordState.cs`；`Phases/PoliticalResponsePhase.cs` | 领主为本阶段唯一独立主体，逐 Tick 决策 |
| 4 | 人口总量守恒，变化必须有记录 | `Engine/PopulationLedger.cs`；`Phases/ValidationPhase.cs`；`Engine/Validators.cs` | 初始 = 村内(普通组+CA组) + 迁出，每 Tick 强制校验，破坏抛 `SimValidationException` |
| 5 | 阶层 / 承压能力 / 当前压力 / 事件敏感度是不同概念 | `Model/PopulationGroup.cs`（四个独立字段）；测试 `PressureTests.Strata_Property_Set_Is_Not_Collapsed` | 永不合并成分数 |
| 6 | 五类基础行为属性不直接决定行动 | `Phases/ActionSelectionPhase.cs`（权重 → 归一化 → 二项分配） | 行动只出自选择管线 |
| 7 | 事件效果与主体自主行动分开 | 阶段 2（`EventEffectsPhase`）只改世界+按敏感度加压；阶段 4 独立做行动决策 | 洪水不指定任何行动 |
| 8 | 同一 Tick 统一结算 | `Engine/EffectLedger.cs`（登记→阶段 8 `StateSettlementPhase.Apply` 一次入账）；测试 `T8` | 未发生的效果不入账 |
| 9 | CA 不能由压力阈值生成 | `Phases/CaPhase.cs`（三条件缺一不可）；测试 `T3/T4/T4b` | 压力不在形成判据中 |
| 10 | LLM 不参与计算/决策 | 全库无外部调用；决策为显式规则 + 确定性 RNG | — |

## 二、第一阶段场景（§3）

| 规则 | 实现 |
|---|---|
| 村庄 1000 人：富农 100 / 普通农民 600 / 贫农 300 | `config/village-flood-scenario.json` → `village.initialPopulation` |
| 第 1 天严重洪水：农田损毁、产量下降、储备损失、生存压力上升 | `FloodConfig` + `EventEffectsPhase`（田 −55%、储备 −40%、道路中断 5 天、压力冲击 = severity×shock×敏感度） |
| 洪水只改客观世界，不指定逃亡/请愿/起义 | `EventEffectsPhase` 无任何行动写入；行动全部出自阶段 4 |

## 三、人口模型（§4）

| 规则 | 实现 |
|---|---|
| 聚合组字段：PopulationId / RegionId / SocialStratum / PopulationCount / CurrentPressure / PressureCapacity / EventSensitivity / AvailableResources / CurrentActions | `Model/PopulationGroup.cs` 一一对应 |
| 三阶层拥有不同：基础承压能力、资源储备、洪水敏感度、行动条件 | `config` → `strata.*`（capacity 80/65/50；资源 20/6/2；敏感度 0.55/1.0/1.55；迁徙安土系数 0.25/0.6/1.0；可协调 true/true/false） |
| 参数集中配置 | 全部数值在 `config/village-flood-scenario.json`；`ConfigLoader` 校验，缺字段/非法值抛 `ConfigException`（不静默降级） |

## 四、人口行动选择（§5）

| 规则 | 实现 |
|---|---|
| 八类行动：Stay/Migrate/SeekHelp/Work/MutualAid/Petition/Observe/CollectiveAction | `Model/Enums.cs`；`ActionSelectionPhase.Order` 固定枚举顺序 |
| 不只根据压力：压力、承压能力、阶层、资源、当前利益、信息、风险、替代选择 | 权重公式逐项可见（`ActionSelectionPhase.Run` 内注释）：urgency=min(load,1.2)、资源门槛 afford、安土系数 attachment、信息板 Info、道路风险 roadFactor、救济预期 aidExpectation（仅"实际送达过"才形成强预期） |
| 同一阶层可分化行动 | 权重归一化后二项抽样，多行动并存；测试 `T2`（普通农民 ≥3 种行动） |
| 决定 ≠ 成功 | 阶段 4 决定人数；阶段 7 `ActionResolutionPhase` 才按道路状态抽成败；失败损盘缠留村（报告含"决定不等于抵达"） |

## 五、CA 形成机制（§6）

| 规则 | 实现 |
|---|---|
| CA 至少记录 CaId/Name/RegionId/Objective/ParticipantCount/Coordinator/Status/CreatedTick/CurrentAction/ActionHistory | `Model/CollectiveActor.cs` 全部具备（ActionHistory append-only） |
| 形成 = 共同目标 + 实际参与 + 协调 | `CaPhase.TryFormCa`：同一 Tick 同一目标的请愿/集体行动者 ≥ minParticipants(30)；存在可协调发起者（富农/普通农民）；动员动因（挫败感或带征怨气）。任一不满足 → 仅记录备注 |
| 参与者从原组分离，不重复计数 | `Engine/GroupOps.MoveMembers`（人数/资源/压力随人移动，移动非复制）；`Validators.CheckCaConsistency` 校验记录数 == 参与组合计；测试 `T5` |
| CA 生命周期 Forming/Active/Paused/Completed/Dissolved | `CaPhase.ProcessExistingCa`：协调强度达标 → Active；领主延期 → Paused（到期再陈情）；目标达成 → Completed（全员归组）；跌破下限/长期无行动 → Dissolved |
| 加入/退出/回归 | 每 Tick 二项抽样退出（按最近领主决定调概率）、请愿/集体行动者并入；完成/解散全员按原阶层回归；测试 `T6` |

## 六、领主与政治响应（§7）

| 规则 | 实现 |
|---|---|
| 领主有粮食/资源/权柄/关系 | `Model/LordState.cs` |
| 五种决定：接受/部分接受/拒绝/延迟/无法执行 | `PoliticalResponsePhase.DecideFoodRelief` / `DecideLevyDemand` 的显式裁决阶梯；测试覆盖 CannotExecute、Reject、Defer、PartialAccept（Accept 为其 full 分支） |
| 决定 ≠ 执行成功 | 决定只产生 `Promised`；`ContinueScheduledDeliveries` 逐日按运输能力起运，道路中断 → 送达 0；粮仓见底 → 承诺修订为实送数（历史留痕）；测试 `T7`（承诺期间粮仓分毫不减、储备无跳增） |
| 只有送达才改变村民生存条件 | `Deliver()` 仅在此登记 WorldFoodDelta/PressureDelta；压力变化再经阶段 3 推导 |
| 不把决定换算成压力下降 | 压力效果只出现在"实际送达"路径；测试 `T7` 断言决定日压力无变化路径 |

## 七、Tick 结算（§8）

10 阶段与任务书 §8 建议阶段一一对应（`SimRunner.RunTick` 注释即阶段表）。
关键纪律：

- 选择（阶段 4）只读**上一 Tick 结算后**的状态 —— 未发生的行动效果不提前计算。
- 同 Tick 事件+行动+领主效果统一在阶段 8 一次入账（登记顺序稳定，与处理顺序无关）。
- 阶段 9 每 Tick 强制守恒与 CA 一致性校验，失败即终止（不静默降级）。

## 八、控制台输出与实验要求（§9、§10）

| 规则 | 实现 |
|---|---|
| 每日输出世界/人口（分层压力、承压、行动人数与比例）/CA/政治响应 | `Reporting/DailyReport.cs` + `ConsoleFormatter.FormatDaily`（CJK 对齐表格） |
| 指定天数/种子、重复运行、每日日志、最终统计、守恒检查、JSON 导出 | `Program.cs` CLI：`--days/--seed/--log/--json/--quiet`；`JsonExporter`（含 config、效果流水、CA 史、政治史、守恒对账） |
| 可复现 | `Engine/Rng`（SplitMix64 唯一随机源）；固定迭代顺序；测试 `T9` 双跑比对字节级一致 |

## 九、§12 十项必须测试 ↔ 测试代码

| # | 必须验证 | 测试（`MonsterV2.SocialSim.Tests/`） |
|---|---|---|
| 1 | 洪水后三阶层压力变化不同 | `PressureTests.T1_Flood_Produces_Different_Pressure_Changes_By_Stratum`（差值==敏感度差×冲击） |
| 2 | 同阶层内部分化行动 | `ActionSelectionTests.T2_Same_Stratum_Splits_Into_Multiple_Actions` |
| 3 | 高压力不必然形成 CA | `CaFormationTests.T3_High_Pressure_Alone_Does_Not_Form_CA`（缺口 0、压力爆表 → 无 CA） |
| 4 | 无共同目标/协调机制不得形成 CA | `CaFormationTests.T4_No_Coordination_Mechanism_No_CA…`（全贫农村）、`T4b_Pool_Split_Across_Objectives_Forms_Nothing` |
| 5 | CA 参与不重复计数 | `CaFormationTests.T5_CA_Participants_Are_Not_Double_Counted` |
| 6 | 退出后正确回归 | `CaLifecycleTests.T6_Completed_CA_Participants_Return_To_Their_Stratum_Groups`、`Membership_Moves_Are_Transfers_Not_Copies` |
| 7 | 同意未送达 → 无救济效果 | `PoliticalTests.T7_Acceptance_Without_Delivery_Changes_Nothing_For_Villagers` |
| 8 | 同 Tick 多效果统一结算 | `SettlementTests.T8_World_Food_Reserve_Equals_Sum_Of_All_Recorded_Food_Effects`（含钳制折叠）等 4 例 |
| 9 | 同种子同结果 | `DeterminismTests.T9_Same_Seed_Produces_Byte_Identical_Daily_Reports`、`Different_Seed_Changes_The_Path` |
| 10 | 每天守恒 | `ConservationTests.T10_Conservation_Holds_On_Every_Tick_Of_Full_Run`（30 天逐 Tick）等 |

其余测试：`ConfigTests`（配置集中与严格校验）、`PressureTests`（压力界/属性不合并）、
`SettlementTests.Effects_Are_Fully_Settled…` / `Flood_Damage_Is_Recorded_Exactly_Once` /
`Undecided_Actions_Produce_No_Effects`。合计 32 个，全部通过。

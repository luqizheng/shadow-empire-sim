# MONSTER V2 人口社会行为模拟器 — 测试报告

- **分支 / 提交**: `monster/population-ca-sim-v0.1` @ `ca7c2f9`
- **测试对象**: `experiments/monster-v2-social-sim/MonsterV2.SocialSim.Tests`（xunit 2.9.2）
- **运行日期**: 2026-12-12
- **环境**: Windows 10.0.26300 x64 · .NET SDK 11.0.100（目标框架 net10.0 LTS）
  · Microsoft.NET.Test.Sdk 17.11.1 · xunit.runner.visualstudio 2.8.2
- **运行命令**:
  ```
  cd experiments/monster-v2-social-sim
  dotnet test MonsterV2.SocialSim.sln --logger "console;verbosity=normal"
  ```
- **结果**: **32 个测试全部通过，0 个失败**（用例净耗时 1.03s，不含构建）

## 一、结果总览

| 测试组 | 覆盖点 | 用例数 | 结果 |
|---|---|---:|---|
| PressureTests | 阶层压力（§12-1 + 属性不合并/压力界） | 3 | ✅ 全部通过 |
| ActionSelectionTests | 行动选择（§12-2 + 分配完整性/非压力因素） | 4 | ✅ 全部通过 |
| CaFormationTests | CA 形成（§12-3/4/5） | 4 | ✅ 全部通过 |
| CaLifecycleTests | CA 生命周期与回归（§12-6） | 2 | ✅ 全部通过 |
| PoliticalTests | 领主政治响应（§12-7 + 五种决定路径） | 4 | ✅ 全部通过 |
| SettlementTests | Tick 统一结算（§12-8） | 4 | ✅ 全部通过 |
| DeterminismTests | 可复现性（§12-9） | 3 | ✅ 全部通过 |
| ConservationTests | 人口守恒（§12-10） | 3 | ✅ 全部通过 |
| ConfigTests | 配置集中与严格校验 | 5 | ✅ 全部通过 |

合计 **32** 用例，0 失败。

## 二、任务书 §12 十项必须验证 ↔ 用例映射

| # | 必须验证 | 钉住的用例 | 结论 |
|---|---|---|---|
| 1 | 洪水后三阶层压力变化不同 | `T1_Flood_Produces_Different_Pressure_Changes_By_Stratum` | ✅ |
| 2 | 同一阶层内部分化行动 | `T2_Same_Stratum_Splits_Into_Multiple_Actions` | ✅ |
| 3 | 高压力不必然形成 CA | `T3_High_Pressure_Alone_Does_Not_Form_CA` | ✅ |
| 4 | 无共同目标/协调机制不得形成 CA | `T4_No_Coordination_Mechanism_No_CA_Even_With_Enough_People`、`T4b_Pool_Split_Across_Objectives_Forms_Nothing` | ✅ |
| 5 | CA 参与不重复计数 | `T5_CA_Participants_Are_Not_Double_Counted` | ✅ |
| 6 | 退出后正确回归 | `T6_Completed_CA_Participants_Return_To_Their_Stratum_Groups`、`Membership_Moves_Are_Transfers_Not_Copies` | ✅ |
| 7 | 同意未送达 → 无救济效果 | `T7_Acceptance_Without_Delivery_Changes_Nothing_For_Villagers` | ✅ |
| 8 | 同 Tick 多效果统一结算 | `T8_World_Food_Reserve_Equals_Sum_Of_All_Recorded_Food_Effects`、`Effects_Are_Fully_Settled_At_End_Of_Every_Tick`、`Flood_Damage_Is_Recorded_Exactly_Once`、`Undecided_Actions_Produce_No_Effects` | ✅ |
| 9 | 同种子同结果 | `T9_Same_Seed_Produces_Byte_Identical_Daily_Reports`、`Different_Seed_Changes_The_Path`、`Rng_Binomial_Is_Deterministic_And_Bounded` | ✅ |
| 10 | 每天通过人口守恒检查 | `T10_Conservation_Holds_On_Every_Tick_Of_Full_Run`、`Conservation_Validator_Throws_On_Broken_Invariant`、`Migration_Ledger_Matches_Group_Books` | ✅ |

## 三、逐用例结果（本次实际运行）

### ConfigTests — 配置集中与严格校验

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Shipped_Config_Loads_And_Preserves_Stratum_Distinctions` | ✅ 通过 | 57 ms |
| `Invalid_Json_Throws` | ✅ 通过 | 1 ms |
| `Missing_Config_File_Throws` | ✅ 通过 | < 1 ms |
| `Shipped_Config_Runs_End_To_End` | ✅ 通过 | 39 ms |
| `Zero_Population_Throws` | ✅ 通过 | 5 ms |

### PressureTests — 阶层压力（§12-1 + 属性不合并/压力界）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Strata_Property_Set_Is_Not_Collapsed_Into_One_Score` | ✅ 通过 | 66 ms |
| `T1_Flood_Produces_Different_Pressure_Changes_By_Stratum` | ✅ 通过 | 27 ms |
| `Pressure_Stays_Within_Model_Bounds_Over_Long_Run` | ✅ 通过 | 20 ms |

### ActionSelectionTests — 行动选择（§12-2 + 分配完整性/非压力因素）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Information_Changes_Actions_At_Equal_Pressure` | ✅ 通过 | 96 ms |
| `Action_Allocation_Always_Sums_To_Group_Population` | ✅ 通过 | 11 ms |
| `T2_Same_Stratum_Splits_Into_Multiple_Actions` | ✅ 通过 | 5 ms |
| `Same_Pressure_Different_Resources_Yield_Different_Migration_Propensity` | ✅ 通过 | 1 ms |

### CaFormationTests — CA 形成（§12-3/4/5）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T4_No_Coordination_Mechanism_No_CA_Even_With_Enough_People` | ✅ 通过 | 97 ms |
| `T3_High_Pressure_Alone_Does_Not_Form_CA` | ✅ 通过 | 1 ms |
| `T4b_Pool_Split_Across_Objectives_Forms_Nothing` | ✅ 通过 | < 1 ms |
| `T5_CA_Participants_Are_Not_Double_Counted` | ✅ 通过 | 9 ms |

### CaLifecycleTests — CA 生命周期与回归（§12-6）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Membership_Moves_Are_Transfers_Not_Copies` | ✅ 通过 | 108 ms |
| `T6_Completed_CA_Participants_Return_To_Their_Stratum_Groups` | ✅ 通过 | 6 ms |

### PoliticalTests — 领主政治响应（§12-7 + 五种决定路径）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Lord_Defer_When_Relation_Middling_And_Stock_Short` | ✅ 通过 | 110 ms |
| `Lord_Rejects_When_Relation_Too_Hostile` | ✅ 通过 | < 1 ms |
| `T7_Acceptance_Without_Delivery_Changes_Nothing_For_Villagers` | ✅ 通过 | 2 ms |
| `Lord_CannotExecute_When_Granary_Only_Covers_Reserve_Floor` | ✅ 通过 | 1 ms |

### SettlementTests — Tick 统一结算（§12-8）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T8_World_Food_Reserve_Equals_Sum_Of_All_Recorded_Food_Effects` | ✅ 通过 | 114 ms |
| `Effects_Are_Fully_Settled_At_End_Of_Every_Tick` | ✅ 通过 | 1 ms |
| `Undecided_Actions_Produce_No_Effects` | ✅ 通过 | 2 ms |
| `Flood_Damage_Is_Recorded_Exactly_Once` | ✅ 通过 | 2 ms |

### ConservationTests — 人口守恒（§12-10）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Migration_Ledger_Matches_Group_Books` | ✅ 通过 | 114 ms |
| `Conservation_Validator_Throws_On_Broken_Invariant` | ✅ 通过 | 1 ms |
| `T10_Conservation_Holds_On_Every_Tick_Of_Full_Run` | ✅ 通过 | 2 ms |

### DeterminismTests — 可复现性（§12-9）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T9_Same_Seed_Produces_Byte_Identical_Daily_Reports` | ✅ 通过 | 128 ms |
| `Different_Seed_Changes_The_Path` | ✅ 通过 | 8 ms |
| `Rng_Binomial_Is_Deterministic_And_Bounded` | ✅ 通过 | < 1 ms |

## 四、关键行为证据（自动化断言之外，30 天种子 42 标准剧本复核）

1. **可复现性**：`--days 30 --seed 42` 双跑，30 份每日报告 JSON 逐字节一致（含
   每日行动分布、CA 历史与政治响应全序列）；异种子（7 vs 42）路径确定性地不同。
2. **人口守恒**：30 个 Tick 逐日校验 `初始 1000 == 村内 + 迁出`（含 CA 加入/退出/
   迁徙全部分组变化），终态 684 + 316 = 1000 ✓；阶层级对账同样闭合
   （富 100=96+4、普 600=438+162、贫 300=150+150）。
3. **决定 ≠ 执行**：政治测试断言"承诺未送达期间粮仓分毫不减、村庄储备无救济性跳增"；
   剧本中该窗口持续 7 天（道路中断），道路恢复当日才开始实际起运。
4. **CA 形成边界**：T3 构造"缺口 0 + 压力爆表"→ 全程无 CA；T4 全贫农村（无人可协调）
   → 数十人共同意向仍无 CA；T4b 意向分散两目标且均低于法定人数 → 均不形成。
5. **统一结算对账**：任意 Tick 的世界粮储 == 按登记顺序折叠（含 0 下限钳制）全部
   已记录粮食效果，且无跨 Tick 悬挂效果——证明事件/行动/领主执行"恰好一次"入账。

## 五、复现指引

```bash
cd experiments/monster-v2-social-sim
dotnet test MonsterV2.SocialSim.sln                                  # 本报告第一~三节
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42 --quiet --json out/r.json
#    → 终态: CA-1(救济) 第21天完成、CA-2(减税) 第17天完成、迁出 316(富4/普162/贫150)、守恒 ✓
#    → 同命令重跑, out/r.json 逐字节一致
```

已知边界与未解决问题（缺口口径、生产-行动弱耦合、无出生死亡、领主阈值未校准等
10 项）见 [ANALYSIS.md](ANALYSIS.md) §二，不属于测试失败，属第一阶段显式建模边界。

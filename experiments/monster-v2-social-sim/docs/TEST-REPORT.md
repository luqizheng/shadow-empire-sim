# MONSTER V2 人口社会行为模拟器 — 测试报告（V0.2）

- **历史基线分支 / 提交**: `monster/population-ca-sim-v0.2`（原始 V0.2 基线，自 v0.1 @ `9ea4011` 演进）
- **测试对象**: `MonsterV2.SocialSim.Tests`（xunit 2.9.2 / net10.0）
- **历史基线运行日期**: 2026-12-12
- **环境**: Windows 10.0.26300 x64 · .NET SDK 11.0.100 · Microsoft.NET.Test.Sdk 17.11.1
- **运行命令**:
  ```
  cd experiments/monster-v2-social-sim
  dotnet test MonsterV2.SocialSim.sln --logger "console;verbosity=normal"
  ```
- **历史基线结果**: **28 个测试全部通过，0 个失败**（净耗时 1.26s）

## 审查修订分支验证（2026-12-13）

本节记录 PR #8 审查修订分支的独立验证结果，与上方 V0.2 原始基线分开保存。

- **仓库**：`luqizheng/shadow-empire-sim`
- **分支**：`review/v0.2-organizer-information-tests`
- **被验证代码提交（HEAD）**：`00fcc20d0016473f697b1fab7c289484864e3e16`
- **提交说明**：`test(monster): make T10 no-organizer CA test deterministic`
- **目标框架**：`net10.0`
- **完整测试命令**：`dotnet test MonsterV2.SocialSim.sln`
- **完整测试结果**：**28 通过，0 失败，0 跳过；共 28 个测试，501 ms。**
- **T10 独立复跑**：`dotnet test MonsterV2.SocialSim.sln --filter FullyQualifiedName~T10`，**1 通过，0 失败，63 ms**。
- **验证执行者报告的工作区状态**：干净；未修改代码，未提交、未推送、未合并。

### 修订验证范围

- T10 现在直接构造达到 `MinParticipants` 的有效共同意向池，明确验证参与子组的信息门槛与动员动因，再直接调用 `CaPhase.TryFormCa`；在无组织者时断言不形成 CA，并检查 TickNotes 与守恒。
- T12 清空场景初始组织者，并断言两个目标分别由测试指定的组织者牵头。
- 粮仓救济目标要求组织者自身掌握粮仓信息；参与子组知情不会自动转移给组织者。

**解释边界**：28/28 证明当前修订代码通过现有自动化测试，不代表参数已经获得历史/经验验证，也不代表真实社会关系网络或组织者信息传播已实现。PR #8 仍为 Draft，V0.2 仍是独立实验，不因此自动成为 MONSTER V2 的 CONFIRMED 规则。

> **历史基线说明**：下方逐用例耗时、30 天行为复核及原始结果记录来自 V0.2 原始提交 `a89441e`，用于保留原始实验记录；不能将其误认为审查修订分支的逐项新测量值。审查修订分支的最新验证结果见下方“审查修订分支验证（2026-12-13）”。

## 一、结果总览

| 测试组 | 覆盖点 | 用例数 | 结果 |
|---|---|---:|---|
| CohortTests | 子组模型（§十 1-7） | 7 | ✅ 全部通过 |
| OrganizerTests | 组织者与阶层脱钩（§十 8-10） | 4 | ✅ 全部通过 |
| CaFormationTests | CA 形成与生命周期（§十 11-14 + 高压回归） | 5 | ✅ 全部通过 |
| RegressionTests | 可复现/结算/守恒回归（§十 15-18） | 6 | ✅ 全部通过 |
| ConfigTests | 配置集中与严格校验 | 6 | ✅ 全部通过 |

合计 **28** 用例，0 失败。

## 二、§十 十八项必须验证 ↔ 用例

| # | 必须验证 | 用例 | 结论 |
|---|---|---|---|
| 1 | 同一阶层多个不同状态子组 | `T01_Same_Stratum_Has_Multiple_Cohorts_With_Different_States` | ✅ |
| 2 | 资源差异→迁徙倾向差异 | `T02_Same_Stratum_Different_Resources_Yield_Different_Migration_Weights` | ✅ |
| 3 | 信息差异→求助/请愿差异 | `T03_Same_Stratum_Different_Information_Yield_Different_SeekHelp_Petition` | ✅ |
| 4 | 子组分裂守恒 | `T04_Info_Split_Keeps_Population_Conserved` | ✅ |
| 5 | 子组合并守恒 | `T05_Merge_Keeps_Population_Conserved_And_Records_Lineage` | ✅ |
| 6 | 分裂后历史不丢失 | `T06_Split_Inherits_History_And_Pending_Effects_Follow_Members` | ✅ |
| 7 | 子组迁徙台账正确 | `T07_Migration_Ledger_Tracks_Cohort_Outcomes` | ✅ |
| 8 | 贫农可成组织者 | `T08_Poor_Cohort_Can_Produce_An_Organizer_And_Form_CA` | ✅ |
| 9 | 富农非唯一来源 | `T09_Rich_Is_Not_The_Only_Organizer_Source` | ✅ |
| 10 | 无组织者不成 CA | `T10_Shared_Intent_Without_Organizer_Forms_No_CA` | ✅ |
| 11 | 跨阶层共同参与 | `T11_Different_Strata_Can_Join_One_CA` | ✅ |
| 12 | 不同目标不并 CA | `T12_Different_Objectives_Never_Merge_Into_One_CA` | ✅ |
| 13 | 退出正确恢复 | `T13_CA_Exit_Restores_Members_To_Origin_Cohort_Line` | ✅ |
| 14 | 不重复计数 | `T14_CA_Participation_Is_Never_Double_Counted` | ✅ |
| 15 | 同种子一致 | `T15_Same_Seed_Produces_Identical_Full_Run` | ✅ |
| 16 | 异种子合理差异 | `T16_Different_Seeds_Produce_Different_But_Valid_Paths` | ✅ |
| 17 | 统一结算恰好一次 | `T17_Unified_Settlement_Applies_Each_Effect_Exactly_Once` | ✅ |
| 18 | V0.1 验收延续 | `T18_V01_Acceptance_Decision_Is_Not_Delivery`、`T18b_V01_Acceptance_Dual_Food_Signals_Are_Independent`、`T18c_V01_Acceptance_Conservation_Every_Tick_30_Days` | ✅ |

## 三、逐用例结果（本次实际运行）

### ConfigTests — 配置集中与严格校验

| 用例 | 结果 | 耗时 |
|---|---|---|
| `Shipped_Config_Loads_And_Keeps_Strata_Cohort_Distinctions` | ✅ 通过 | 62 ms |
| `Invalid_Json_Throws` | ✅ 通过 | 2 ms |
| `Missing_Config_File_Throws` | ✅ 通过 | < 1 ms |
| `Cohort_Plan_Over_100_Percent_Throws` | ✅ 通过 | 20 ms |
| `Shipped_Config_Runs_End_To_End` | ✅ 通过 | 22 ms |
| `Stratum_Without_Cohort_Plan_Throws` | ✅ 通过 | 1 ms |

### CohortTests — 子组模型（§十 1-7）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T06_Split_Inherits_History_And_Pending_Effects_Follow_Members` | ✅ 通过 | 73 ms |
| `T03_Same_Stratum_Different_Information_Yield_Different_SeekHelp_Petition` | ✅ 通过 | 37 ms |
| `T01_Same_Stratum_Has_Multiple_Cohorts_With_Different_States` | ✅ 通过 | 2 ms |
| `T07_Migration_Ledger_Tracks_Cohort_Outcomes` | ✅ 通过 | 36 ms |
| `T04_Info_Split_Keeps_Population_Conserved` | ✅ 通过 | 20 ms |
| `T05_Merge_Keeps_Population_Conserved_And_Records_Lineage` | ✅ 通过 | 8 ms |
| `T02_Same_Stratum_Different_Resources_Yield_Different_Migration_Weights` | ✅ 通过 | < 1 ms |

### RegressionTests — 可复现/结算/守恒回归（§十 15-18）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T18b_V01_Acceptance_Dual_Food_Signals_Are_Independent` | ✅ 通过 | 113 ms |
| `T17_Unified_Settlement_Applies_Each_Effect_Exactly_Once` | ✅ 通过 | 86 ms |
| `T15_Same_Seed_Produces_Identical_Full_Run` | ✅ 通过 | 109 ms |
| `T18c_V01_Acceptance_Conservation_Every_Tick_30_Days` | ✅ 通过 | 38 ms |
| `T16_Different_Seeds_Produce_Different_But_Valid_Paths` | ✅ 通过 | 94 ms |
| `T18_V01_Acceptance_Decision_Is_Not_Delivery` | ✅ 通过 | 16 ms |

### CaFormationTests — CA 形成与生命周期（§十 11-14 + 高压回归）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `High_Pressure_Alone_Still_Forms_No_CA` | ✅ 通过 | 137 ms |
| `T13_CA_Exit_Restores_Members_To_Origin_Cohort_Line` | ✅ 通过 | 64 ms |
| `T14_CA_Participation_Is_Never_Double_Counted` | ✅ 通过 | 32 ms |
| `T11_Different_Strata_Can_Join_One_CA` | ✅ 通过 | 71 ms |
| `T12_Different_Objectives_Never_Merge_Into_One_CA` | ✅ 通过 | 5 ms |

### OrganizerTests — 组织者与阶层脱钩（§十 8-10）

| 用例 | 结果 | 耗时 |
|---|---|---|
| `T09_Rich_Is_Not_The_Only_Organizer_Source` | ✅ 通过 | 203 ms |
| `T08_Poor_Cohort_Can_Produce_An_Organizer_And_Form_CA` | ✅ 通过 | 8 ms |
| `T10_Shared_Intent_Without_Organizer_Forms_No_CA` | ✅ 通过 | 1 ms |
| `Organizer_Capability_Is_Stratum_Independent` | ✅ 通过 | < 1 ms |

## 四、除单测外的行为复核（30 天种子 42 主剧本）

1. **四级守恒**：30 Tick 逐日校验通过（总人口 1000 = 村内 462 + 迁出 538；
   阶层级 富 79+21 / 普 255+345 / 贫 128+172 全部闭合；子组无负数、id 唯一、谱系可达）。
2. **可复现**：双跑每日报告 JSON 逐字节一致；结构事件序列（260 条）也一致。
3. **决定 ≠ 送达**：承诺悬置期间粮仓分文不减；`T18` 用 12 天断路剧本钉死。
4. **组织者跨阶层**：终局组织者 5 名 = 普 2（含初始威望者 O-01）+ 贫 2（均为"迁徙折返"
   子组出身）+ 富 1；CA-2（减税）由富农 O-03 牵头、普通农民+富农共同参与。
5. **分裂重定向**：260 条结构事件中 260 次分裂/58 次合并后，任何 Tick 结束
   `PendingCount == 0` 且粮储 == 效果折叠值（`T17`）。

## 五、复现

```bash
dotnet test MonsterV2.SocialSim.sln
dotnet run --project MonsterV2.SocialSim -- --days 30 --seed 42 --quiet --json out/r.json
# 实验批：--seeds 42,43,44,45,46 --sweep <param=v1,v2> --metrics out/exp/x.csv
```

已知边界与未解决问题见 [ANALYSIS.md](ANALYSIS.md)。

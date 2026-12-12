# 人口子组（Cohort）模型说明 — V0.2

对应任务书 §三、§四、§九。实现：`Model/Cohort.cs`、`Engine/CohortOps.cs`、
`Phases/WorldUpdatePhase.cs`（信息分裂）、`EventEffectsPhase.cs`（暴露分裂）、
`ActionResolutionPhase.cs`（迁徙结果分裂）、`Phases/StateSettlementPhase.cs`（合并维护）。

## 1. 子组定义

一个 **Cohort** = 同地区 + 同阶层 + 关键行为状态相似的一批人口。聚合口径不变：
组内无个体身份，人数按二项抽样分配。

子组字段（`Model/Cohort.cs`，每个字段独立，永不合并为总分）：

| 字段 | 含义 | 来源 |
|---|---|---|
| CohortId / RegionId / SocialStratum | 标识（id 按创建序 C-001…） | — |
| PopulationCount | 人数 | — |
| CurrentPressure / PressureCapacity / EventSensitivity | 压力三件套（互相独立） | 阶层基础值 × 子组修正 |
| AvailableResources | 组内总行动资源 | — |
| MigrationAffordability | 迁徙可负担性 [0,1]（独立状态字段） | 人均资源 / 迁徙成本，结算时重估 |
| InformationState（GranaryKnown / NeighborKnown） | 实际获得的私有信息 | 传播波 |
| OriginTag / DebtPressure / WorkIncomeMult | 起源烙印：Kin 外部亲属 / Debt 债务 / Extra 副业 / Plain | 初始化方案 |
| SeekHelpStreak / Frustration / LastReliefTick | 跨 Tick 行为记忆（V0.1 按阶层，V0.2 归子组） | 每 Tick 更新 |

## 2. 子组何时产生（全部有明确因果，不无条件拆分）

| 动因 | 机制 | 例子 |
|---|---|---|
| 初始化 | `config.cohortInit` 按份额 + 烙印 + 乘数（§3.3 初始化） | 贫农 300 = Plain 165 + Kin 75 + Debt 60（不同资源/债务压力） |
| 事件差异化损失 | `config.floodExposure`：洪水把每个子组按暴露档（低洼/高处）分裂，分别施损 | 低洼贫农损失 65%、高处 35%（第 1 天） |
| 信息传播 | 传播波覆盖率 < 100% 时，子组按人数分裂为已知/未知（§3.3 认知差异） | "消息传入 C-011：6/8 人知晓，分裂为 C-011（未知）+ C-033（已知）" |
| 迁徙结果 | 决定迁徙者成功迁出（台账）；失败者分裂为"·折返"子组（盘缠折损 + 挫败 +1），优先并入同阶层既有折返子组（防爆炸） | 第 6 天起道路恢复，折返子组成为独特的持久身份 |

## 3. 子组何时合并（§3.4）

每 Tick 结算后贪心扫描（`StateSettlementPhase.MergeCohorts`）。合并必须同时满足：

1. 同地区 + 同阶层 + 同 CA 归属状态；
2. **起源烙印相容**（Kin/Debt/Extra 不同不得合并）；
3. **信息状态一致**（认知差异不得被合并抹平）；
4. 压力差 ≤ `merge.pressureTolerance`（4.0）；
5. 人均资源差 ≤ `resourcePerCapitaTolerance`（1.0）；
6. 行为记忆接近（求助连击相等、挫败差 ≤ 0.5）。

合并语义（`CohortOps.Merge`）：人数/资源求和；压力与记忆按人数加权；**谱系记录**
（absorbedId → survivorId，存活者取 id 较小者，确定性）。**同阶层绝不自动合并。**

## 4. 人口守恒（§3.5）

四级账目每 Tick 强制校验（`Validators`），破坏即抛错终止：

1. **总人口**：初始 == Σ子组 + 已迁出；
2. **阶层级**：初始阶层人口 == 现有 + 该阶层迁出（V0.2 新增）；
3. **子组级**：无负数子组、id 不重复、谱系表解析可达；
4. **CA 参与不重复**：CA 记录数 == 参与子组合计 == 来源子组账逐项吻合。

所有分裂/合并/迁徙/CA 进出都走 `CohortOps.MoveMembers`（移动而非复制）：
分裂 100 → 60+40 时，原子组 −100，两个新子组 +60/+40。

## 5. 分裂与统一结算的交互（§九.4）

分裂发生时，早前阶段已登记、指向原子组的**待结算效果**自动重定向
（`EffectLedger.RetargetSplit`）：

- **按人头计**的效果（缺粮压力、救济缓解等）：按人口占比拆分——效果跟着人走；
- **整组常数**效果（债务压力等 `perCapita:false`）：每个新子组各自承担全额。

这保证分裂后统一结算依然"恰好一次"（测试 `T06` 直接断言拆分金额）。

## 6. 行动选择使用子组状态（§四）

`ActionSelectionPhase.ComputeWeights` 以子组自身状态计算八类行动权重（internal 可直测）：

- 压力（本子组）、承压（本子组）、资源与**迁徙可负担性**（本子组字段）；
- 信息（本子组 Granary/Neighbor Known——不知粮仓者不可能求助）；
- 行为记忆（本子组 SeekHelpStreak/Frustration——刚受援的子组挫败归零、不再请愿）；
- 起源烙印：Kin → 绝望 ×0.7（有退路）；Debt → 每 Tick 债务压力注入；Extra → 谋生收入 ×1.6；
- 权重由状态与可行选项计算，再二项抽样分配置人数——**不为制造分化而指定结果**
  （测试 `T02`/`T03` 在同压力下断言权重差异完全由资源/信息差异引起）。

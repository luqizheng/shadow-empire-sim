namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Tuning parameters per ADR-0002 D1.
    ///
    /// G1 stub field status (R-06 dead parameter audit):
    ///   [LIVE]   - actively consumed by ImpactResolver / other sim paths
    ///   [DEAD]   - declared but no consumer; G2 either implement or remove
    ///   [PLACEHOLDER·R5] - numeric value pending R5-C calibration
    /// </summary>
    public class TuningParams
    {
        // ---- [LIVE] Core resolution coefficients ----
        public float PhysicalLossCoef = 40.0f;
        public float SuccessionVacuumCoef = 20.0f;
        public float FengShengK = 0.8f;
        public float MinPopThreshold = 50.0f;
        public float EthnicCoef_Homogeneous = 1.3f;
        public float EthnicCoef_Pluralist = 1.0f;

        // ---- [LIVE] Resolver limits (consumed by ImpactResolver / WorldTick) ----
        public int MaxImpactsPerNationPerTick = 3;
        public float SameSourceDecay = 0.5f;
        public float StabilityCollapseThreshold = 20.0f;

        // ---- [LIVE] §15.3 派系力量模型（R5-C S-1/S-2 · 2026-09-22 port）----
        // R-06 死参数清算：这 5 项原先无消费点，本 port 让它们真正进入求解路径
        // （FactionPowerModel.PositionWeight / ComputeFactionPower 的民意共振项）。
        //
        //   成员影响力_i = 职位权重 × (个人声望 / 100) × 关系网度中心性^(1/2)
        //   民意共振（主战）= +好战度 × PublicOpinionCoef
        public float PosWeight_Leader = 3.0f;
        public float PosWeight_MilitaryLeader = 2.0f;
        public float PosWeight_AssociationMember = 1.5f;
        public float PosWeight_Liaison = 1.0f;
        public float PosWeight_Staff = 0.8f;
        public float PublicOpinionCoef = 0.4f;

        // ---- [LIVE] §15.3 决策倾向 → w2 调制（R5-C S-2）----
        //   w2_国家 = w2_基础 × (1 + 决策倾向 × W2_Modulation)
        public float W2_Base = 1.0f;
        public float W2_Modulation = 0.5f;

        // ====================================================================
        // §15.4 反应矩阵 · 体制原型调制系数（R5-C S-3 · 2026-09-22 port）
        //
        // 下沉理由（公理 1 / ADR-0002 D1）：这三个原型的调制系数此前**写死在
        // ImpactResolver.GetAxisModulation 的代码常量里**，是 §六.2 三处镜像
        // （文档 / node 复算 / C#）里唯一没有 JSON 权威源的一份。本 port 把它们
        // 搬进 tuning JSON。
        //
        // ★ 浪潮型（Wave）= §16.5 封圣公式的载体，**必须保持 1.0**：
        //     净Δ(主战) = −40 + 20 + k × 58.0125   （南郑基线）
        //   若这里给 LossMul/HawkVacMul 任何非 1 的缩放，净Δ 的符号翻转点
        //   就不再是 §16.5 的 k* ≈ 0.3448 —— H23（舆论准备杠杆）与 H30（k* 定位）
        //   会**同时失效**，而这两条正是 R5-C 跑场的验收对象（T-1 / R-2 / R-4）。
        //   历史留痕：2026-09-22 前此处为 LossMul=0.4 / HawkVacMul=1.5，
        //   使南郑净Δ 恒 ≥ +14（永不翻转），与 §16.5 表 + r5_recalc.js 直接冲突。
        // ====================================================================
        public float ModWaveLossMul = 1.0f;
        public float ModWaveHawkVacMul = 1.0f;
        public float ModWaveDoveVacMul = 1.0f;
        public float ModWaveFengShengMul = 1.0f;

        // 枢轴型 = "斩首即转向"：无封圣效应（§15.4 表 · 封圣列 0）
        public float ModPivotalLossMul = 1.0f;
        public float ModPivotalHawkVacMul = 1.0f;
        public float ModPivotalDoveVacMul = 1.0f;
        public float ModPivotalFengShengMul = 0.0f;

        // 联席型 = "政策摇摆 2-4 tick"：议会拉择 → 单次冲击被摊薄
        // ⚠️ [PLACEHOLDER·R5] 这三项是**当前唯一没有文档数值来源**的一行
        //   （§15.4 表只给"摇摆"的定性描述，§16.5 只给浪潮型基线）。
        //   保留现有校准值以免推翻既有 H22 判定；口径统一登记为待裁定项。
        public float ModCoalitionLossMul = 0.025f;
        public float ModCoalitionHawkVacMul = 0.0f;
        public float ModCoalitionDoveVacMul = 0.0f;
        public float ModCoalitionFengShengMul = 0.0f;

        // ====================================================================
        // ADR-0006 D3/D8 · 投递层参数表（2026-09-25 桥实现落地）
        //
        // 归口理由（公理 1 / ADR-0002 D1）：渠道延迟与保真度是**数值**，
        // 不得写死在 MessageBus 代码里。故整表随 tuning JSON 一起加载。
        //
        // ⚠️ **本字段无 C# 默认值**（与上面各项不同）：投递是"必须显式配置"的能力，
        //   缺表即报错（JsonLoader.LoadTuning 抛 InvalidDataException），
        //   不做静默兜底 —— 承 agents/constraints.md §四.5 #7「不得静默降级」。
        //   单元测试如需用表，请在测试代码里显式构造（测试可含字面量）。
        // ====================================================================
        public DeliveryTable Delivery;

        // ====================================================================
        // §15.5.5 NPC 警觉属性 → 暗杀判定（2026-09-25 第六批「让死亡真发生」）
        //
        // 归口理由：逃脱概率表是**数值**（公理 1 / ADR-0002 D1），不得写死在代码里。
        // 表本身来自 §15.5.5.3（5 档，文档齐备）；基线是 T18/T19 未裁项 → 标 placeholder。
        // ====================================================================
        public AssassinationTuning Assassination;

        // ====================================================================
        // P-45 挑拨离间 · 样板 A 数据化（2026-09-25 · v0.62 提案稿 §三）
        //
        // 归口理由：Δ 档 / 归因率 / 封顶 / 成本全是**数值**（公理 1 / ADR-0002 D1）。
        // 目标指标 = NationState.DiplomaticRelations（§10 §9.1 · −100~+100 · 对称）。
        // ====================================================================
        public AlienationTuning Alienation;

        
        // ====================================================================
        // v0.53.1 #30 派系分歧触发器（2026-09-23 W4-2 落地）
        // §15.6 链式传播新增"派系内分歧"通道 + §20 少壮派 + §16.4 联动
        //   分裂概率 = min(基础概率 + 事件冲击 × 派系凝聚力倒数, 30%)
        //   基础概率 = 0.05 · 事件冲击 = 0.10-0.20 · 上限 = 30%
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        public float FactionSplitBaseProb = 0.05f;
        public float FactionSplitEventShock_Min = 0.10f;
        public float FactionSplitEventShock_Max = 0.20f;
        public float FactionSplitMaxProb = 0.30f;
        public float FactionCohesionHistoryWeight = 0.3f;
        public float FactionCohesionExperienceWeight = 0.4f;
        public float FactionCohesionLeaderWeight = 0.3f;
        public float FactionAlignmentThreshold_High = 0.6f;
        public float FactionAlignmentThreshold_Low = 0.4f;
        public float FactionYoungMainstreamRatio = 0.7f;
        public float FactionYoungBreakawayRatio = 0.3f;

        // ====================================================================
        // v0.53.2 #31 经济半殖民机制（2026-09-23 W4-2 落地）
        // §8.5 半殖民指数 + §15.4 economic_dependence 冲击类型
        //   半殖民指数 = 0.3×关税 + 0.3×租界 + 0.2×洋行 + 0.2×外资（Q9-A 拍板锁定）
        //   上限 = 0.8 · 触发 = 0.5 · 持续 = 3 tick · 反应强度上限 = 0.7
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        public float SemiColonialWeight_TariffAutonomy = 0.3f;
        public float SemiColonialWeight_ConcessionArea = 0.3f;
        public float SemiColonialWeight_ForeignFirm = 0.2f;
        public float SemiColonialWeight_ForeignCapital = 0.2f;
        public float SemiColonialMaxIndex = 0.8f;
        public float SemiColonialTriggerThreshold = 0.5f;
        public int SemiColonialMinSustainedTicks = 3;
        public float SemiColonialReactionStrengthCap = 0.7f;
        public float SemiColonialTariffFormulaCoeff = 0.8f;   // 反应强度公式外资权重
        public float SemiColonialForeignCapitalFormulaCoeff = 0.2f;
        public float SemiColonialHawkVacMul = 0f;            // 经济依赖不产生主战真空
        public float SemiColonialDoveVacMul = 0.8f;          // 主和派真空系数

        // ====================================================================
        // v0.53.3 #32 列强多极化补丁（2026-09-23 W4-2 落地）
        // §16.4.2 苍狼内部 5 派系层（东陲/瀚海/西洋/南洋/内陆 · Q10-A 拍板）
        // §16.4.6 第 5 类派系"列强利益集团" + §15.7 列强利益分化 AI 行为
        //   反制概率 = 力量对比 × 0.4 + 本土压力 × 0.6 · 下限 0.3 上限 0.5（Q10-A 拍板锁定）
        //   5 派制衡稳态判据：任一派系 < 50% + 力量对比 ≥ 0.3
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        public float LeaguePowerBaseContribution = 0f;
        public float LeaguePowerEconomicWeight = 0.4f;
        public float LeaguePowerMilitaryWeight = 0.3f;
        public float LeaguePowerDiplomaticWeight = 0.3f;
        public float CounterProbabilityPowerRatioWeight = 0.4f;
        public float CounterProbabilityLocalPressureWeight = 0.6f;
        public float CounterProbabilityMin = 0.3f;
        public float CounterProbabilityMax = 0.5f;
        public float MaxSingleFactionRatio = 0.5f;
        public float MinBalanceRatio = 0.3f;
        public float MaxBalanceRatio = 0.7f;
        public float CanguPolicyModifierScale = 0.4f;

        // ====================================================================
        // v0.53.5 #34 历史质感剧本库（2026-09-23 W4-2 落地 · 最小可用实现）
        // §19 第五幕 1936 西安事变 + §19 附录 B 7 节点 = 8 节点（Q12-A 拍板）
        //   触发 = (历史背景匹配) AND (玩家可做动作 ≥ 3) AND (涌现复杂度 ≥ 中)
        //   上限 = 8 · 下限 = 0 · 玩家决策空间保护（至少 3 个动作可用）
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        public int ScriptNodeCount_Core = 1;        // 第五幕（西安事变）
        public int ScriptNodeCount_AppendixB = 7;   // 附录 B 节点数
        public int ScriptNodeTotalCount = 8;        // 总节点数（Q12-A 拍板锁定）
        public int ScriptPlayerDecisionMin = 3;     // 玩家决策空间下限（公理 6）
        public float ScriptTriggerMinComplexity_Level = 2f;  // 中=2, 高=3, 低=1
        public int ScriptTriggerFrequencyPerRun_High = 1;
        public int ScriptTriggerFrequencyPerRun_Medium = 2;
        public int ScriptTriggerFrequencyPerRun_Low = 3;

        // ====================================================================
        // §15.5 动态人物生成器（R5-C S-5 · 2026-09-22 port）
        //
        //   能力 = clamp(基准 ± 随机方差, 下限 = f(稳定度), 上限 = f(人才储备))
        // §15.5 原文只给函数形式，不给数值 → 以下 5 项全部是 [PLACEHOLDER·R5]，
        // 已登记在 PLACEHOLDER_Table.md（R5-C 批次）。
        // ====================================================================
        public float PersonAbilityBaseline = 50.0f;
        public float PersonAbilitySpread = 15.0f;
        public float PersonStabilityFloorCoef = 0.5f;
        public float PersonTalentCeiling = 90.0f;
        public float PersonVoidStabilityThreshold = 20.0f;
        public float PersonRelationProbability = 0.5f;
        public float PersonSecondaryTemplateProbability = 0.3333f;

        // ====================================================================
        // 2026-09-20 解耦修订：DefaultTuningPath 已删除
        //
        // 原常量：
        //   public const string DefaultTuningPath = "sim/tuning/default.json";
        //
        // 删除理由：它让引擎知道了游戏仓库的目录结构（"sim/tuning/" 是
        // 《暗流涅槃》的布局，不是引擎的属性）。解耦后路径由游戏层通过
        // IGameDataPaths 注入，引擎只调用 JsonLoader.LoadTuning(path)。
        // ====================================================================

        // ====================================================================
        // §二十二 v0.5 传播引擎 + 紧急会议 + VIP 决策 + 类型转变（2026-09-23 W4-1 全 A 拍板）
        // §一 4 类 × 4 途径 × 距离衰减 + §二 紧急会议 + §三 VIP 决策 + §四 类型转变
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        // 传播类型权重（Q5-A）
        public float PropagationTypePublicOpinion = 0.3f;
        public float PropagationTypeEconomy = 0.7f;
        public float PropagationTypeMilitary = 0.5f;
        public float PropagationTypeIntelligence = 0.4f;
        // 传播途径权重（Q5-A）
        public float PropagationChannelInterpersonal = 0.9f;
        public float PropagationChannelIntelligence = 0.7f;
        public float PropagationChannelLeadership = 0.5f;
        public float PropagationChannelPublic = 0.3f;
        // 距离衰减（Q6-A）
        public float DistanceBaseDecay = 0.5f;
        public float DistanceScaleKm = 100f;
        // 紧急会议（Q7-A）
        public int EmergencyMeetingMaxPerTick = 1;
        public int EmergencyMeetingCooldownTicks = 3;
        // VIP 决策（Q8-A）
        public int VipDecisionMaxPerTick = 3;
        // 类型转变基础率（§四）
        public float TypeBaseRate_PublicOpinion = 0.05f;
        public float TypeBaseRate_Economy = 0.07f;
        public float TypeBaseRate_Military = 0.04f;
        public float TypeBaseRate_Intelligence = 0.03f;
        public float TypeSupportDeltaMaxTicks = 10f;
        public float TypeSupportDeltaTriggerThreshold = 0.3f;

        // ====================================================================
        // D11 集团反馈延迟 + 副作用队列 + 派系间反弹（2026-09-23 §14 评审单 8/8 全 A 拍板）
        // §15.5 人物生成器扩展 + §16.4.6 家族双层 + §6.1/§5.7 暗援代理人 + §20 派系延伸
        // 全部 [PLACEHOLDER·R5-C] · R5-C 数据回收后校准
        // ====================================================================
        // Q5-A 副作用队列封顶
        public int SideEffectQueueMaxSize = 15;
        // Q6-A 集团姿态 clamp
        public float GroupStanceClampMin = -100f;
        public float GroupStanceClampMax = 100f;
        // Q7-A 派系间反弹方向（单向一次）
        public float FactionCascadePragmatistToDoctrine = 0.5f;
        // Q4-B 集团反馈延迟（6-12 tick 随机）
        public int GroupFeedbackDelayMin = 6;
        public int GroupFeedbackDelayMax = 12;
        // D11 暗援代理人
        public int CovertAgentMaxPerFaction = 3;
        public float CovertAgentSkillBase = 0.5f;
    }

    /// <summary>
    /// §15.5.5 暗杀判定的**数值容器**（2026-09-25 第六批「让死亡真发生」）。
    ///
    /// <para>
    /// <b>本类只有数值，没有判定</b> —— 承用户 2026-09-25 拍板「事件是否成功应该由实际游戏层决定」：
    /// "暗杀成不成功"的算法在游戏层（<c>Nirvana.Core.AssassinationRules</c>），
    /// 引擎只负责把这份表从 `data/tuning/*.json` 读进来（公理 1）。
    /// </para>
    ///
    /// <para>
    /// 数值出处：逃脱概率 5 档逐条取自 <b>§15.5.5.3</b>（文档齐备）；
    /// 警觉基线属 §15.5.5.6 的 T18/T19 未裁项 → `[PLACEHOLDER·R5-C]`。
    /// </para>
    /// </summary>
    public class AssassinationTuning
    {
        /// <summary>个人警觉基线（§15.5.5.2）。⚠️ `[PLACEHOLDER·R5-C]`（T18/T19 未裁）。</summary>
        public float AlertnessBaseline = 40f;

        /// <summary>感知到暗杀计划 → 警觉 +30（§15.5.5.4 上调触发第 1 条）。</summary>
        public float AlertnessPlannedAssassination = 30f;

        // ---- §15.5.5.3 警觉区间 → 逃脱概率（5 档）----
        public float EscapeAt80Plus = 0.90f;
        public float EscapeAt60To79 = 0.60f;
        public float EscapeAt40To59 = 0.30f;
        public float EscapeAt20To39 = 0.10f;
        public float EscapeBelow20 = 0.05f;
    }

    /// <summary>
    /// P-45 挑拨离间的**数值容器**（2026-09-25 · v0.62 提案稿 §三 · 样板 A）。
    ///
    /// <para>
    /// <b>本类只有数值，没有判定</b> —— 承用户「事件是否成功应由实际游戏层决定」：
    /// Δ 怎么算、会不会被归因，在游戏层（<c>Nirvana.Core.AlienationRules</c>）；
    /// 引擎只负责把这份表从 `data/tuning/*.json` 读进来（公理 1）。
    /// </para>
    ///
    /// <para>
    /// <b>⚠️ 三个 Δ 数值全是 `[PLACEHOLDER·R5-C]`</b> —— 无文档数值来源，待跑场校准。
    /// 有文档来源的只有**形状**：Δ 按情报等级分档（提案稿 §3.1）+ 归因率复用 P-02 范式 + 5%~90% 封顶。
    /// </para>
    /// </summary>
    public class AlienationTuning
    {
        // ---- Δ 档（对 DiplomaticRelations · 按情报等级查表）----
        /// <summary>Lv.3（最低前置）→ 小档。</summary>
        public float DeltaSmall = -10f;

        /// <summary>Lv.4 → 中档。</summary>
        public float DeltaMedium = -18f;

        /// <summary>Lv.5 → 大档。</summary>
        public float DeltaLarge = -30f;

        // ---- 被归因判定（复用 P-02 范式 · 5%~90% 封顶）----
        /// <summary>无「目标反间 / 我方隐匿」输入时的回落基础率。</summary>
        public float AttributionBase = 0.40f;
        public float AttributionMin = 0.05f;
        public float AttributionMax = 0.90f;

        // ---- 代价 ----
        /// <summary>行动力成本（Q88 已裁：与 P-05 策反同级）。</summary>
        public int ActionPoints = 2;

        /// <summary>被归因 → 玩家可信度下降（Q91 已裁：不与"双方同时掉"混用）。</summary>
        public float CredibilityPenalty = -8f;

        /// <summary>情报前置门槛（P-45 原文：双方内部情报 ≥3 级）。</summary>
        public int MinIntelLevel = 3;
    }
}

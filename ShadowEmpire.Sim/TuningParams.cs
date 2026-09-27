namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Tuning parameters per ADR-0002 D1.
    ///
    /// G1 stub field status (R-06 dead parameter audit):
    ///   [LIVE]   - actively consumed by sim paths（含宿主域层求解）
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

        // ---- [LIVE] Resolver limits (consumed by 判定接缝实现 / WorldTick) ----
        public int MaxImpactsPerNationPerTick = 3;
        public float SameSourceDecay = 0.5f;
        public float StabilityCollapseThreshold = 20.0f;

        // ---- [LIVE] §15.3 派系力量模型（R5-C S-1/S-2 · 2026-09-22 port）----
        // R-06 死参数清算：这 5 项原先无消费点，本 port 让它们真正进入求解路径
        // （引擎侧 FactionPositionWeights.PositionWeight / 宿主域层 ComputeFactionPower 的民意共振项）。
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
        // 2026-09-20 解耦修订：DefaultTuningPath 已删除
        //
        // 原常量：
        //   public const string DefaultTuningPath = "sim/tuning/default.json";
        //
        // 删除理由：它让引擎知道了游戏仓库的目录结构（"sim/tuning/" 是
        // 《暗流涅槃》的布局，不是引擎的属性）。解耦后路径由游戏层通过
        // IGameDataPaths 注入，引擎只调用 JsonLoader.LoadTuning(path)。
        // ====================================================================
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
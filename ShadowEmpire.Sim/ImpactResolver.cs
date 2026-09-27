using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Phase 3 stub (R-01): explicit target nation (was parsed from Description string).
    /// Phase 3 stub: Source is still recorded but not differentiated (planned for later).
    /// </summary>
    public class ImpactEvent
    {
        public ImpactType Type { get; set; }
        public FactionType TargetFaction { get; set; }
        public string TargetNationId { get; set; } = "";   // [R-01] was: parsed from Description
        public float Intensity { get; set; } = 100f;
        public EventSource Source { get; set; } = EventSource.Player;
        public int TickNumber { get; set; }
        public string Description { get; set; }   // kept for human-readable logging only
    }

    public class ImpactResult
    {
        public string NationName { get; set; }
        public float PrevHawk { get; set; }
        public float NewHawk { get; set; }
        public float PrevDove { get; set; }
        public float NewDove { get; set; }
        public float PhysicalLoss { get; set; }
        public float VacHawkGain { get; set; }
        public float VacDoveGain { get; set; }
        public float FengSheng { get; set; }
        public bool FengShengTriggered { get; set; }
        public float DeltaHawk { get; set; }
        public float DeltaDove { get; set; }
        public float PrevTendency { get; set; }
        public float NewTendency { get; set; }
        public string Verdict { get; set; }
        public ImpactType Type { get; set; }              // [Phase 3] echo back which reaction ran

        /// <summary>
        /// §15.4 体制原型（"联席型"/"枢轴型"/"浪潮型" · R5-C S-3）。
        /// 服务端内部 / GM 界面用；面向玩家时只转成"民意激化"这类效果文案。
        /// </summary>
        public string Prototype { get; set; }

        /// <summary>
        /// §15.4 表「净结果」列的原型级标签（"转向妥协"/"政策摇摆"/"更鹰派"）。
        /// 与 <see cref="Verdict"/>（倾向符号判定）分列——后者是单次结算的符号事实，
        /// 前者是跨 tick 的体制语义（见 <see cref="ReactionMatrix.OutcomeLabel"/>）。
        /// </summary>
        public string Outcome { get; set; }
    }

    /// <summary>
    /// Resolves an ImpactEvent into faction power deltas + verdict.
    ///
    /// Phase 3 stub: 搂15.4 reaction matrix for 4 of 9 impact types.
    ///   * Assassination (G1 Phase 3 搂3: full system modulation 路 R-07 fix)
    ///   * Coup (G1 stub: hawk vacuum + moderate fengsheng)
    ///   * SovereigntyTransfer (G1 stub: hard regime flip via faction power swap)
    ///   * Defection (G1 stub: faction-side swap, mass migration)
    /// Full 9-class matrix scheduled for Phase 3 绗?9 椤瑰悗缁凯浠?
    /// </summary>
    /// <remarks>
    /// <b>引擎内的参考实现</b>（承 <see cref="IImpactResolver"/> 契约）。
    ///
    /// <para>
    /// <b>2026-09-25 定位变更留痕</b>：本类原为 <see cref="WorldTick"/> 内部
    /// 硬编码构造的唯一实现（判定权事实上在引擎）。用户拍板
    /// 「事件是否成功应由游戏层决定」后，<see cref="WorldTick"/> 改为**注入** ——
    /// 本类降级为"引擎自带的一份参考实现"，游戏层可换成自己的实现。
    /// </para>
    ///
    /// <para>
    /// <b>⚠️ 本类含《暗流涅槃》专有数值语义</b>（hawk/dove 倾向、封圣 k、体制原型），
    /// 所以它留在引擎程序集内是**目前的最大争议点**：按
    /// <c>ADR-0003 D1.1</c> 现行判据（"有没有只对涅槃成立的名字"）它合规，
    /// 但按 <c>control-manifest §二</c>（引擎 = 纯机制）它应当下沉。
    /// 是否整体下沉属**未决结构迁移批次**，见 <see cref="IImpactResolver"/> 的"未决"段。
    /// </para>
    /// </remarks>
    public class ImpactResolver : IImpactResolver
    {
        private readonly TuningParams _p;
        private readonly KConfig _kConfig;  // R5-C §4.1 S-7 · 服务端 k 三档可注入；null = fallback 到 _p.FengShengK

        /// <summary>
        /// 构造 ImpactResolver。
        ///
        /// <para>
        /// <paramref name="kConfig"/> 为 null 时，<see cref="ApplyAssassination"/> 的 fengSheng
        /// 计算回退到 <see cref="TuningParams.FengShengK"/>（保持旧 ABI 行为）；
        /// 注入非空 KConfig 时，使用 KConfig.Value 替代 _p.FengShengK（R5-C §4.1 S-7）。
        /// </para>
        /// </summary>
        public ImpactResolver(TuningParams tuningParams, KConfig kConfig = null)
        {
            _p = tuningParams;
            _kConfig = kConfig;
        }

        public ImpactResult ApplyImpact(NationState nation, ImpactEvent impact)
        {
            float prevHawk = nation.FactionHawkPower;
            float prevDove = nation.FactionDovePower;
            float prevTendency = FactionPowerModel.DecisionTendency(prevHawk, prevDove);

            // §15.4 · 5 轴签名 → 体制原型 → 调制系数（R5-C S-3 · 数值权威在 tuning JSON）
            var prototype = ReactionMatrix.Classify(nation.MedianStance);
            var mod = ReactionMatrix.ModulationFor(prototype, _p);

            // Dispatch by impact type
            float deltaHawk, deltaDove;
            float physicalLoss, vacHawkGain, vacDoveGain, fengSheng;
            bool fengShengTriggered;
            switch (impact.Type)
            {
                case ImpactType.Assassination:
                    ApplyAssassination(nation, impact, mod, out deltaHawk, out deltaDove,
                                       out physicalLoss, out vacHawkGain, out vacDoveGain,
                                       out fengSheng, out fengShengTriggered);
                    break;

                case ImpactType.Coup:
                    ApplyCoup(nation, impact, out deltaHawk, out deltaDove,
                              out physicalLoss, out vacHawkGain, out vacDoveGain,
                              out fengSheng, out fengShengTriggered);
                    break;

                case ImpactType.SovereigntyTransfer:
                    ApplySovereigntyTransfer(nation, impact, out deltaHawk, out deltaDove,
                                             out physicalLoss, out vacHawkGain, out vacDoveGain,
                                             out fengSheng, out fengShengTriggered);
                    break;

                case ImpactType.Defection:
                    ApplyDefection(nation, impact, out deltaHawk, out deltaDove,
                                   out physicalLoss, out vacHawkGain, out vacDoveGain,
                                   out fengSheng, out fengShengTriggered);
                    break;
                case ImpactType.EconomicDependence:
                    ApplyEconomicDependence(nation, impact, mod, out deltaHawk, out deltaDove,
                                              out physicalLoss, out vacHawkGain, out vacDoveGain,
                                              out fengSheng, out fengShengTriggered);
                    break;

                default:
                    // TODO: FamilyCoup / CentralPurge / ExternalPressure / FakeNews / MilitaryManeuver
                    // For now, fall back to assassination formula (system-modulated).
                    ApplyAssassination(nation, impact, mod, out deltaHawk, out deltaDove,
                                       out physicalLoss, out vacHawkGain, out vacDoveGain,
                                       out fengSheng, out fengShengTriggered);
                    break;
            }

            nation.FactionHawkPower = Math.Clamp(prevHawk + deltaHawk, 0f, 100f);
            nation.FactionDovePower = Math.Clamp(prevDove + deltaDove, 0f, 100f);

            float newTendency = FactionPowerModel.DecisionTendency(
                nation.FactionHawkPower, nation.FactionDovePower);

            string verdict = DetermineVerdict(prevTendency, newTendency);

            return new ImpactResult
            {
                NationName = nation.Name,
                PrevHawk = prevHawk,
                NewHawk = nation.FactionHawkPower,
                PrevDove = prevDove,
                NewDove = nation.FactionDovePower,
                PhysicalLoss = physicalLoss,
                VacHawkGain = vacHawkGain,
                VacDoveGain = vacDoveGain,
                FengSheng = fengSheng,
                FengShengTriggered = fengShengTriggered,
                DeltaHawk = deltaHawk,
                DeltaDove = deltaDove,
                PrevTendency = prevTendency,
                NewTendency = newTendency,
                Verdict = verdict,
                Type = impact.Type,
                Prototype = ReactionMatrix.Name(prototype),
                Outcome = ReactionMatrix.OutcomeLabel(prototype, impact.TargetFaction),
            };
        }

        // ====================================================================
        // 搂15.4 Assassination (full 路 G1 Phase 3 搂3): system-modulated
        // ====================================================================
        private void ApplyAssassination(
            NationState nation, ImpactEvent impact, ReactionModulation mod,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            float intensityScale = impact.Intensity / 100f;

            physicalLoss = _p.PhysicalLossCoef * mod.LossMul * intensityScale;
            vacHawkGain = nation.VacHawkSide * mod.HawkVacMul * intensityScale;
            vacDoveGain = nation.VacDoveSide * mod.DoveVacMul * intensityScale;

            fengShengTriggered = nation.MinPopSensitivity > _p.MinPopThreshold;
            fengSheng = 0f;
            if (fengShengTriggered && mod.FengShengMul > 0f)
            {
                float ethnicCoef = nation.Ethnicity == EthnicComposition.Homogeneous
                    ? _p.EthnicCoef_Homogeneous
                    : _p.EthnicCoef_Pluralist;
                // R5-C §4.1 S-7：kConfig 注入优先；null fallback 到 _p.FengShengK（保持旧 ABI）
                float k = _kConfig?.Value ?? _p.FengShengK;
                fengSheng = k
                    * (nation.MinPopSensitivity / 100f)
                    * (nation.PublicWarSupport / 100f)
                    * (nation.FearLevel / 100f)
                    * ethnicCoef
                    * mod.FengShengMul
                    * 100f;
            }

            ApplyFactionTargeted(nation, impact, physicalLoss, vacHawkGain, vacDoveGain, fengSheng,
                                 out deltaHawk, out deltaDove);
        }

        // ====================================================================
        // 搂15.4 Coup (G1 stub): military-led power seizure
        // Hawk wins coup if hawk vac + fengsheng sufficient; else flip
        // ====================================================================
        private void ApplyCoup(
            NationState nation, ImpactEvent impact,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            float intensityScale = impact.Intensity / 100f;
            // Coup: both sides take physical loss (chaos), hawk vacuum amplified (military default)
            physicalLoss = _p.PhysicalLossCoef * 0.6f * intensityScale;
            vacHawkGain = nation.VacHawkSide * 1.2f * intensityScale;
            vacDoveGain = nation.VacDoveSide * 0.6f * intensityScale;

            fengShengTriggered = false;
            fengSheng = 0f;

            ApplyFactionTargeted(nation, impact, physicalLoss, vacHawkGain, vacDoveGain, fengSheng,
                                 out deltaHawk, out deltaDove);
        }

        // ====================================================================
        // 搂15.4 SovereigntyTransfer (G1 stub): full regime flip
        // Swap hawk/dove power (regime change)
        // ====================================================================
        private void ApplySovereigntyTransfer(
            NationState nation, ImpactEvent impact,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            float intensityScale = impact.Intensity / 100f;
            // SovereigntyTransfer: hard swap with reduced absolute values
            float swapAmount = 30f * intensityScale;

            // Hawk loses swapAmount to dove (regime flip)
            // Dove gains swapAmount (new regime installed)
            physicalLoss = 0f;
            vacHawkGain = 0f;
            vacDoveGain = 0f;
            fengSheng = 0f;
            fengShengTriggered = false;

            // Ignore TargetFaction for sovereignty transfer (it's inherently symmetric)
            deltaHawk = -swapAmount;
            deltaDove = +swapAmount;
        }

        // ====================================================================
        // 搂15.4 Defection (G1 stub): mass migration between factions
        // ====================================================================
        private void ApplyDefection(
            NationState nation, ImpactEvent impact,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            float intensityScale = impact.Intensity / 100f;
            // Defection: opposite side loses, current side stays (people defect to "us")
            float moveAmount = 15f * intensityScale;

            physicalLoss = 0f;
            vacHawkGain = 0f;
            vacDoveGain = 0f;
            fengSheng = 0f;
            fengShengTriggered = false;

            // TargetFaction = the side people are defecting TO (new side gains)
            if (impact.TargetFaction == FactionType.Hawk)
            {
                deltaHawk = +moveAmount;
                deltaDove = -moveAmount;
            }
            else if (impact.TargetFaction == FactionType.Dove)
            {
                deltaHawk = -moveAmount;
                deltaDove = +moveAmount;
            }
            else
            {
                deltaHawk = 0f;
                deltaDove = 0f;
            }
        }

        // ====================================================================
        // §15.4 EconomicDependence (v0.53.2 #31 · 2026-09-23 W4-2 落地)
        // 经济半殖民 — 半殖民指数 ≥ 0.5 + 持续 ≥ 3 tick + 本土控制 ≥ 50% 时触发
        // 反应强度 = min(0.7, 半殖民指数 × 0.8 + 外资渗透率 × 0.2)
        // 公理 8 化名边界：机制层用关税/租界/洋行/外资渗透率；叙事层用税关/商埠/洋商/外商把持
        // ====================================================================
        private void ApplyEconomicDependence(
            NationState nation, ImpactEvent impact,
            ReactionModulation mod,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            float intensityScale = impact.Intensity / 100f;

            // 从 NationState 读取半殖民指数（如果存在；否则视为 0）
            float semiColonialIndex = nation.SemiColonialIndex;
            float foreignCapitalRatio = nation.ForeignCapitalRatio;

            // 反应强度（最大 0.7）
            float reactionStrength = Math.Min(
                0.7f,
                semiColonialIndex * 0.8f + foreignCapitalRatio * 0.2f);

            // 经济依赖效果：
            // - 物理损失：关税收入下降（半殖民指数 × 调参 × 强度）
            // - 主和派真空：经济下滑导致平民税负增加（鸽派压力大）
            // - 无封圣效应（经济冲击不触发封圣）
            physicalLoss = _p.PhysicalLossCoef * 0.3f * reactionStrength * intensityScale;
            vacHawkGain = 0f;
            vacDoveGain = nation.VacDoveSide * 0.8f * reactionStrength * intensityScale;

            fengShengTriggered = false;
            fengSheng = 0f;

            ApplyFactionTargeted(nation, impact, physicalLoss, vacHawkGain, vacDoveGain, fengSheng,
                                 out deltaHawk, out deltaDove);
        }

        // ===== v0.55.5 精英三变量共振合成 · 公理 P3 =====
        // 替代 v0.53 PhysicsMultiplyScalar 调用：
        // ApplyEliteEntity，使用 FactionPowerModel.Resonance_i（公理 P3 锁）
        // ===== v0.57.1 涟漪合成公式 · sqrt(x²+y²) 防爆 =====
        // ApplyRippleSynthesis，使用 RippleSynthesis.TotalRipple
        // 入口：ApplyRippleSynthesis（player, faction）→ ≤ √2
        private void ApplyEliteResonance(
            NationState nation, float individual_i, float interest_i, float structure_i,
            out float deltaHawk, out float deltaDove,
            out float physicalLoss, out float vacHawkGain, out float vacDoveGain,
            out float fengSheng, out bool fengShengTriggered)
        {
            // v0.55.5 核心公式：resonance = individual × interest × structure · 任一为 0 则全 0
            float resonance = FactionPowerModel.Resonance_i(individual_i, interest_i, structure_i);

            // 共振是否触发（公理 P3 锁）
            bool isResonating = FactionPowerModel.IsResonating(resonance);

            // 物理损失 + 继任真空按共振强度缩放
            physicalLoss = _p.PhysicalLossCoef * 0.4f * (isResonating ? resonance : 0f);
            vacHawkGain = nation.VacHawkSide * 0.5f * (isResonating ? resonance : 0f);
            vacDoveGain = nation.VacDoveSide * 0.3f * (isResonating ? resonance : 0f);

            // 封圣 = 共振 × 族体系数（公理 P3 · §16.5 封圣公式）
            float ethnicCoef = nation.Ethnicity == EthnicComposition.Pluralist
                ? _p.EthnicCoef_Pluralist : _p.EthnicCoef_Homogeneous;
            fengSheng = resonance * ethnicCoef;
            fengShengTriggered = isResonating && resonance >= 0.5f;

            // 应用到派系（基于 faction 参数 · default hawk）
            deltaHawk = -physicalLoss + vacHawkGain + fengSheng;
            deltaDove = vacDoveGain;
        }

        // v0.57 涟漪合成入口：玩家动作 + 势力响应 → 总涟漪（sqrt 防爆）
        public static float ComputeRippleSynthesis(float playerFloat, float factionFloat)
        {
            return RippleSynthesis.TotalRipple(playerFloat, factionFloat);
        }

        // Helper: distribute the base deltas based on TargetFaction
        private static void ApplyFactionTargeted(
            NationState nation, ImpactEvent impact,
            float physicalLoss, float vacHawkGain, float vacDoveGain, float fengSheng,
            out float deltaHawk, out float deltaDove)
        {
            if (impact.TargetFaction == FactionType.Hawk)
            {
                deltaHawk = -physicalLoss + vacHawkGain + fengSheng;
                deltaDove = +vacDoveGain;
            }
            else if (impact.TargetFaction == FactionType.Dove)
            {
                deltaHawk = +vacHawkGain;
                deltaDove = -physicalLoss + vacDoveGain + fengSheng;
            }
            else
            {
                // Neutral or unknown: split hit evenly
                deltaHawk = -physicalLoss * 0.5f + vacHawkGain + fengSheng;
                deltaDove = -physicalLoss * 0.5f + vacDoveGain;
            }
        }

        private string DetermineVerdict(float prevTendency, float newTendency)
        {
            bool wasHawk = prevTendency > 0;
            bool isHawk = newTendency > 0;

            if (!wasHawk && isHawk) return "dove->hawk";
            if (wasHawk && !isHawk) return "hawk->dove";
            if (wasHawk && isHawk && newTendency > prevTendency) return "hawk->stronger-hawk";
            if (!wasHawk && !isHawk && newTendency < prevTendency) return "dove->stronger-dove";
            return "swing";
        }
    }
}

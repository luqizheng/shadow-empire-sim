using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §15.4 反应矩阵 · 体制原型（v0.55 由 5 轴签名派生 · R5-C S-3 · 2026-09-22 port）。
    ///
    /// <para>
    /// <b>权威出处</b>：<c>docs/暗流涅槃/16_动态世界状态机.md</c> §15.4 "三种体制下的具体反应"
    /// 表 + §15.2 v0.55 状态向量重定义（体制主分类已删除，改由 <see cref="AxisVector"/> 签名派生）。
    /// </para>
    ///
    /// <para>
    /// <b>为什么只有 3 个原型</b>：§15.4 家族政变表的"五档"里，<c>神治主导</c> 需要
    /// 「教义解释权受挑战」、<c>外引敌国</c> 需要「§5.7 暗援关系」——这两个输入
    /// <b>不在 5 轴签名里</b>，无法由 <see cref="AxisVector"/> 单独判定。
    /// 本枚举只声明可由 5 轴判定的 3 个原型；五档口径的完整落地登记为待裁定项
    /// （见 R5-C 项目计划 §十 · 2026-09-22 实现记录）。
    /// </para>
    /// </summary>
    public enum ReactionPrototype
    {
        /// <summary>联席型（多轴分散 → 政策摇摆而非急转）。判定兜底档。</summary>
        Coalition = 0,

        /// <summary>枢轴型（|央地轴| ≥ 2 且 组织轴 &lt; 0 → 斩首即转向，无封圣）。</summary>
        Pivotal = 1,

        /// <summary>浪潮型（组织轴 &gt; 0 且 外压轴 &lt; 0 → 民意反向耦合，唯一可能"越打压越强"）。</summary>
        Wave = 2,
    }

    /// <summary>
    /// §15.4 反应矩阵的体制调制系数。
    ///
    /// <para>
    /// <b>公理 1 / ADR-0002</b>：这些系数<b>不在代码里写死</b>——数值权威在
    /// <c>sim/data/tuning/default.json</c>，由 <see cref="TuningParams"/> 注入，
    /// 本结构只承载"算出来的一份拷贝"。
    /// </para>
    /// </summary>
    public struct ReactionModulation
    {
        /// <summary>物理损失系数乘子（作用在 <see cref="TuningParams.PhysicalLossCoef"/> 上）。</summary>
        public float LossMul;

        /// <summary>继任真空 · 主战派侧乘子。</summary>
        public float HawkVacMul;

        /// <summary>继任真空 · 主和派侧乘子。</summary>
        public float DoveVacMul;

        /// <summary>封圣效应乘子（0 = 该原型不产生封圣效应）。</summary>
        public float FengShengMul;
    }

    /// <summary>
    /// §15.4 反应矩阵 · 原型判定 + 调制查表 + 净结果标签。
    /// </summary>
    public static class ReactionMatrix
    {
        /// <summary>
        /// 5 轴签名 → 体制原型（§15.2 v0.55 口径）。
        /// 判定顺序：浪潮型 → 枢轴型 → 联席型（兜底）。
        /// </summary>
        public static ReactionPrototype Classify(AxisVector v)
        {
            if (v.Organization > 0f && v.ExternalPressure < 0f)
                return ReactionPrototype.Wave;
            if (Math.Abs(v.CentralLocal) >= 2f && v.Organization < 0f)
                return ReactionPrototype.Pivotal;
            return ReactionPrototype.Coalition;
        }

        /// <summary>原型的中文名（仅服务端日志 / GM 界面用 · 不面向玩家）。</summary>
        public static string Name(ReactionPrototype p)
        {
            return p switch
            {
                ReactionPrototype.Coalition => "联席型",
                ReactionPrototype.Pivotal => "枢轴型",
                ReactionPrototype.Wave => "浪潮型",
                _ => "未知"
            };
        }

        /// <summary>
        /// §15.4 表「净结果」列的标签（"暗杀主战派领袖"口径）。
        ///
        /// <para>
        /// <b>注意</b>：这是<b>原型级语义标签</b>，不是倾向符号判定。
        /// §15.4 原文对联席型的净结果是「政策摇摆 2-4 tick」——一个<b>跨 tick</b>陈述，
        /// 不能用单次结算的倾向符号表达，故与 <c>ImpactResult.Verdict</c>（符号判定）
        /// 分列两个字段。
        /// </para>
        /// </summary>
        public static string OutcomeLabel(ReactionPrototype p, FactionType target)
        {
            bool hawkTarget = target != FactionType.Dove;
            return p switch
            {
                ReactionPrototype.Pivotal => hawkTarget ? "转向妥协" : "转向强硬",
                ReactionPrototype.Wave => hawkTarget ? "更鹰派" : "更鸽派",
                ReactionPrototype.Coalition => "政策摇摆",
                _ => "未定"
            };
        }

        /// <summary>
        /// 原型 → 调制系数。数值来自注入的 <see cref="TuningParams"/>（公理 1）。
        /// </summary>
        public static ReactionModulation ModulationFor(ReactionPrototype p, TuningParams t)
        {
            if (t == null) throw new ArgumentNullException(nameof(t));
            switch (p)
            {
                case ReactionPrototype.Wave:
                    return new ReactionModulation
                    {
                        LossMul = t.ModWaveLossMul,
                        HawkVacMul = t.ModWaveHawkVacMul,
                        DoveVacMul = t.ModWaveDoveVacMul,
                        FengShengMul = t.ModWaveFengShengMul,
                    };
                case ReactionPrototype.Pivotal:
                    return new ReactionModulation
                    {
                        LossMul = t.ModPivotalLossMul,
                        HawkVacMul = t.ModPivotalHawkVacMul,
                        DoveVacMul = t.ModPivotalDoveVacMul,
                        FengShengMul = t.ModPivotalFengShengMul,
                    };
                default:
                    return new ReactionModulation
                    {
                        LossMul = t.ModCoalitionLossMul,
                        HawkVacMul = t.ModCoalitionHawkVacMul,
                        DoveVacMul = t.ModCoalitionDoveVacMul,
                        FengShengMul = t.ModCoalitionFengShengMul,
                    };
            }
        }
    }
}

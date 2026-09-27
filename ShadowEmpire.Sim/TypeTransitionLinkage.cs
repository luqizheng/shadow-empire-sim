using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §二十二 v0.5 类型转变联动（2026-09-23 · §九 评审单 全 A 拍板）
    ///
    /// <para>
    /// §四 类型转变联动（涟漪 × 类型调制）：
    ///   type_support_delta = 涟漪类型基础率 × 持续 tick 数
    ///   调制方向：向上涟漪支持率 提升 · 向下涟漪支持率 下降
    /// </para>
    /// </summary>
    public static class TypeTransitionLinkage
    {
        /// <summary>类型支持率基础率（涟漪类型 · 默认值 · R5 校准后调整）。</summary>
        public const float BaseRate_PublicOpinion = 0.05f;
        public const float BaseRate_Economy = 0.07f;
        public const float BaseRate_Military = 0.04f;
        public const float BaseRate_Intelligence = 0.03f;

        /// <summary>
        /// 类型支持率变化公式。
        ///   type_support_delta = 涟漪类型基础率 × 持续 tick 数
        ///   上限 = 涟漪类型基础率 × 10 tick（防指数爆炸 · v0.57 #35 公式锁）
        /// </summary>
        public static float TypeSupportDelta(
            float rippleBaseRate,
            int sustainedTicks)
        {
            int clampedTicks = Math.Max(0, Math.Min(10, sustainedTicks));
            return rippleBaseRate * clampedTicks;
        }

        /// <summary>
        /// 类型转变触发判据 — 与 §十六 v0.53.1 #30 派系分歧联动。
        ///   触发 = type_support_delta ≥ 0.3
        /// </summary>
        public static bool ShouldTriggerTypeTransition(float typeSupportDelta)
        {
            return typeSupportDelta >= 0.3f;
        }

        /// <summary>
        /// 获取类型基础率（涟漪类型 → 基础率映射）。
        /// </summary>
        public static float GetBaseRate(PropagationEngine.PropagationType type)
        {
            switch (type)
            {
                case PropagationEngine.PropagationType.PublicOpinion: return BaseRate_PublicOpinion;
                case PropagationEngine.PropagationType.Economy: return BaseRate_Economy;
                case PropagationEngine.PropagationType.Military: return BaseRate_Military;
                case PropagationEngine.PropagationType.Intelligence: return BaseRate_Intelligence;
                default: return 0f;
            }
        }

        /// <summary>
        /// 类型转变上限（防指数爆炸 · v0.57 #35 公式锁）。
        /// </summary>
        public static float MaxTypeSupportDelta(float rippleBaseRate)
        {
            return rippleBaseRate * 10f;
        }
    }
}

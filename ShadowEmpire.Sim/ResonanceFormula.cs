using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.55.5 模块 5 · 乘法合成公式（2026-09-23 W4-2 立项稿 · 核心公式 · D5-B 拍板）
    ///
    /// <para>
    /// 个人 × 利益 × 结构 = 5 维精英三变量（resonance_i）
    /// **任一为 0 则全 0**（公理 P3 锁）
    /// 反设计锁：乘法合成 · 不许换成加法
    /// </para>
    /// </summary>
    public static class ResonanceFormula
    {
        /// <summary>
        /// 个人 × 利益 × 结构 = 5 维精英三变量
        /// resonance_i = individual_i × interest_i × structure_i
        /// 任一为 0 则全 0
        /// </summary>
        public static float Resonance_i(float individual_i, float interest_i, float structure_i)
        {
            // 任一为 0 则全 0 · 数学保证涌现感
            if (individual_i == 0f || interest_i == 0f || structure_i == 0f) return 0f;
            return individual_i * interest_i * structure_i;
        }

        /// <summary>共振总强度（5 维求和）。</summary>
        public static float TotalResonance(float[] resonances)
        {
            if (resonances == null || resonances.Length == 0) return 0f;
            float total = 0f;
            foreach (var r in resonances) total += r;
            return total;
        }

        /// <summary>共振方向判定（公理 P3 锁 · 涌现感）。</summary>
        public static bool IsResonating(float resonance_i)
        {
            return resonance_i > 0f;
        }
    }
}

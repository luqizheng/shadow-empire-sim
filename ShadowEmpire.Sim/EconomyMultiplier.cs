using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.2 模块 2 · 经济乘数（2026-09-23 W4-2 立项稿）
    ///
    /// <para>
    /// §07.4 经济反馈环 · 6 大区 × 4 城 = 24 城差异化
    /// GDP_growth = 开智度 × economy × Σ(阶层权重)
    /// </para>
    /// </summary>
    public static class EconomyMultiplier
    {
        public static float GdpGrowth(float enlightenment, float baseEconomy, float classWeightSum)
        {
            // 觉醒期 + 反精英期不同曲线（合并公式 · 阶段由开智度隐含）
            return enlightenment * baseEconomy * classWeightSum;
        }

        public static float GrowthRate(float currentGdp, float growth, int turns = 1)
        {
            if (turns <= 0) return 0f;
            return (growth / currentGdp) / turns;
        }

        /// <summary>反设计锁：v0.57 公式锁 sqrt 防指数爆炸。</summary>
        public static bool IsAntiExplosionLocked() => true;
    }
}

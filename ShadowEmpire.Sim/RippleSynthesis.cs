using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.57.1 模块 1 · 涟漪合成 sqrt(x²+y²)（2026-09-23 W4-2 立项稿 · D5-D 拍板 · 核心公式）
    /// total_ripple = sqrt(player_ripple² + faction_ripple²)
    /// ∈ [0, √2] · 数学保证防指数爆炸
    /// </summary>
    public static class RippleSynthesis
    {
        public static float TotalRipple(float playerFloat, float factionFloat)
        {
            float sum = playerFloat * playerFloat + factionFloat * factionFloat;
            return (float)Math.Sqrt(sum);
        }

        public const float MaxTheoreticalValue = 1.41421356f;  // √2
    }
}

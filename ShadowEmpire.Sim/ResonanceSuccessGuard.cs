using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.56.4 模块 4 · 共振 ≠ 必然成功反设计（2026-09-23 W4-2 立项稿 · 公理 P3 锁）
    /// success_probability = resonance × context_factor（context ≠ 1）
    /// </summary>
    public static class ResonanceSuccessGuard
    {
        public static float SuccessProbability(float resonance, float contextFactor)
        {
            return resonance * contextFactor;
        }

        public static bool IsFailureCertain(float eliteResonance, float massAwakening)
        {
            // 反设计：共振弱 + 觉醒弱 = 必然失败
            return eliteResonance < 0.3f && massAwakening < 0.3f;
        }
    }
}

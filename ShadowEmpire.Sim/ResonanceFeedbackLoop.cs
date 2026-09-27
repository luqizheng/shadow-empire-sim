using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.55.6 模块 6 · 反馈回路 30 tick 半衰期（2026-09-23 W4-2 立项稿）
    /// individual(t+1) = individual(t) + Δaction · e^(-t/30)
    /// 与 v0.54 TimeLagChain 一致 · 30 tick 半衰期
    /// 反设计锁：30+ tick 累积 · 不许立即生效
    /// </summary>
    public static class ResonanceFeedbackLoop
    {
        public const float HalfLifeTicks = 30f;
        public const float TimeDecayCoefficient = 1f / HalfLifeTicks;

        public static float UpdateIndividual(float currentValue, float deltaAction, float ticksElapsed)
        {
            float decayFactor = (float)Math.Exp(-TimeDecayCoefficient * ticksElapsed);
            return currentValue + deltaAction * decayFactor;
        }

        public static float FeedbackStrength(int ticksElapsed)
        {
            if (ticksElapsed <= 0) return 1f;
            return (float)Math.Exp(-TimeDecayCoefficient * ticksElapsed);
        }

        public static bool IsFeedbackActive(int ticksElapsed)
        {
            return ticksElapsed <= 30 * 3;  // 3 倍半衰期 = 仍有 5% 影响
        }
    }
}

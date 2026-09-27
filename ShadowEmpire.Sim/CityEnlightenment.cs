using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.1 模块 1 · 开智度 enlightenment_index（2026-09-23 W4-2 立项稿）
    ///
    /// <para>
    /// §16.4 城市状态卡新增字段 · 三态（基础 + 增量 + 累积）
    /// enlightenment_index(t+1) = enlightenment_index(t) + Δ
    /// ∈ [0, 1] · 单态不可拆分
    /// </para>
    /// </summary>
    public static class CityEnlightenment
    {
        public const float MinValue = 0f;
        public const float MaxValue = 1f;

        /// <summary>开智度增量公式。</summary>
        public static float Update(float currentValue, float delta)
        {
            float raw = currentValue + delta;
            return Math.Max(MinValue, Math.Min(MaxValue, raw));
        }

        /// <summary>是否触发觉醒期（开智度 ≥ 0.4）。</summary>
        public static bool IsAwakeningPeriod(float value) => value >= 0.4f;

        /// <summary>是否触发反精英期（开智度 ≥ 0.7）。</summary>
        public static bool IsCounterElitePeriod(float value) => value >= 0.7f;

        /// <summary>开智度传递（城市之间 · 6 tick 缓冲）。</summary>
        public static float TransmissionRate(float sourceValue, float targetValue)
        {
            if (sourceValue < 0.4f) return 0f;
            return Math.Max(0f, sourceValue - targetValue) * 0.1f;  // 10% 每 tick
        }
    }
}

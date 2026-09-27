using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.59.3 模块 3 · 概率带 ±0.15（2026-09-23 W4-2 立项稿 · D5-D 锁）
    /// 不许让概率带 ≥ 0.3（预告确定化锁 · 公理 P3）
    /// </summary>
    public static class PreviewProbabilityBand
    {
        public const float MaxBand = 0.15f;

        public static float ActualProbability(float previewProb)
        {
            float delta = (float)((new Random()).NextDouble() * 2f - 1f) * MaxBand;
            float actual = previewProb + delta;
            if (actual < 0f) actual = 0f;
            if (actual > 1f) actual = 1f;
            return actual;
        }
    }
}

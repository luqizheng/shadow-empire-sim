using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.57.3 模块 3 · 频率上限 1 次/tick（2026-09-23 W4-2 立项稿）
    /// </summary>
    public static class RippleFrequencyCap
    {
        public const int MaxPerTick = 1;

        public static bool ShouldTrigger(int triggerCountThisTick)
        {
            return triggerCountThisTick < MaxPerTick;
        }
    }
}

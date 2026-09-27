using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.57.4 模块 4 · 防爆数学保证（2026-09-23 W4-2 立项稿 · D5-D 锁）
    /// total_ripple ≤ √2（数学性质 · 不依赖 tick 数）
    /// </summary>
    public static class RippleBound
    {
        public static bool IsBoundValid(float totalRipple)
        {
            return totalRipple >= 0f && totalRipple <= 1.41421356f;
        }

        public static float BoundFor30PlusTicks()
        {
            // 30+ tick · 数学保证不超过 √2
            return 1.41421356f;
        }
    }
}

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.58.1 模块 1 · 主事件上限 2-3/tick（2026-09-23 W4-2 立项稿 · §十二.4）
    /// </summary>
    public static class MainEventCap
    {
        public const int MaxPerTick = 3;

        public static bool ShouldTrigger(int currentCount)
        {
            return currentCount < MaxPerTick;
        }

        public static int OverflowToSide(int overflowCount)
        {
            // 溢出 → 降级为副事件
            return overflowCount;
        }
    }
}

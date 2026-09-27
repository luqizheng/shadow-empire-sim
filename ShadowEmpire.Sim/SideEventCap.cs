using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.58.2 模块 2 · 副事件上限 3/tick（2026-09-23 W4-2 立项稿）
    /// </summary>
    public static class SideEventCap
    {
        public const int MaxPerTick = 3;

        public static bool ShouldTrigger(int currentCount)
        {
            return currentCount < MaxPerTick;
        }
    }
}

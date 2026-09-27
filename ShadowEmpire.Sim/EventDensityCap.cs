using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.58.3 模块 3 · 封顶 5 事件/tick（2026-09-23 W4-2 立项稿 · §十二.4）
    /// 总事件 = 主 2-3 + 副 3 = 5
    /// </summary>
    public static class EventDensityCap
    {
        public const int MaxPerTick = 5;
        public const int MaxMainEvents = 3;
        public const int MaxSideEvents = 3;

        public static bool ShouldTrigger(int mainCount, int sideCount)
        {
            int total = mainCount + sideCount;
            return total < MaxPerTick && mainCount < MaxMainEvents && sideCount < MaxSideEvents;
        }
    }
}

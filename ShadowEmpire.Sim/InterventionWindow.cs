using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.60.2 模块 2 · 4 干预窗口（2026-09-23 W4-2 立项稿）
    /// 节点前 1-2 tick · 玩家可干预
    /// </summary>
    public static class InterventionWindow
    {
        public const int MaxWindow = 2;

        public static bool IsInWindow(int currentTick, int nodeTick)
        {
            int diff = nodeTick - currentTick;
            return diff > 0 && diff <= MaxWindow;
        }
    }
}

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.59.1 模块 1 · 预判触发判据 Lv.4+（2026-09-23 W4-2 立项稿）
    /// </summary>
    public static class PreviewTrigger
    {
        public const int RequiredIntelLevel = 4;

        public static bool ShouldTrigger(int playerIntelLevel)
        {
            return playerIntelLevel >= RequiredIntelLevel;
        }
    }
}

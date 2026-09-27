using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.59.4 模块 4 · §06 §5.3 接入（2026-09-23 W4-2 立项稿）
    /// 情报等级 → 预判可见性
    /// </summary>
    public static class PreviewIntelLink
    {
        public static bool IsVisible(int playerIntelLevel)
        {
            return playerIntelLevel >= 4;
        }
    }
}

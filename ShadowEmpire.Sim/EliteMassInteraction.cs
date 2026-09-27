using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.56.2 模块 2 · 精英 ↔ 平民互动（2026-09-23 W4-2 立项稿）
    /// upper_action ↔ lower_response 反馈回路
    /// </summary>
    public static class EliteMassInteraction
    {
        public static bool ShouldTrigger(float upperAction, float lowerResponse,
                                         float threshold = 0.3f)
        {
            return upperAction >= threshold && lowerResponse >= threshold;
        }

        public static float Response(float eliteAction, float massSensitivity)
        {
            return eliteAction * massSensitivity;
        }
    }
}

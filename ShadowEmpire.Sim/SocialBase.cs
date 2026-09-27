using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.56.1 模块 1 · 社会基础判定（2026-09-23 W4-2 立项稿）
    /// social_base = organization × interest_alignment
    /// 反设计锁：社会基础 ≠ 满意度（前者是组织度 · 后者是情绪）
    /// </summary>
    public static class SocialBase
    {
        public static float Index(float organization, float interestAlignment)
        {
            return Math.Max(0f, Math.Min(1f, organization * interestAlignment));
        }

        public static bool IsOrganized(float socialBaseIndex) => socialBaseIndex >= 0.5f;
    }
}

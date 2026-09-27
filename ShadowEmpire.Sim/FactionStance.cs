using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.55.4 模块 4 · 派系立场 4 维坐标（2026-09-23 W4-2 立项稿）
    /// §20.5 派系力量 · §10.1 4 条合法性叙事
    /// 务实 / 教令 / 武人 / 中间 · 各 ∈ [0, 1]
    /// </summary>
    public static class FactionStance
    {
        public enum Faction
        {
            Pragmatist = 0,
            Doctrine = 1,
            Military = 2,
            Neutral = 3
        }

        public struct Vector
        {
            public float Pragmatist;
            public float Doctrine;
            public float Military;
            public float Neutral;

            public Vector(float p, float d, float m, float n)
            {
                Pragmatist = p; Doctrine = d; Military = m; Neutral = n;
            }

            public float Sum()
            {
                return Pragmatist + Doctrine + Military + Neutral;
            }
        }

        /// <summary>派系立场 → 主要合法性叙事映射（§10.1）。</summary>
        public static Vector NarrativeMapping(float pragmatist, float doctrine, float military, float neutral)
        {
            return new Vector(pragmatist, doctrine, military, neutral);
        }
    }
}

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.3 模块 3 · 反精英 4 派系差异化曲线（2026-09-23 W4-2 立项稿）
    ///
    /// <para>
    /// counter_elite = 开智度 × 派系响应系数
    /// 务实 0.5 / 教令 0.8 / 武人 1.2 / 中间 0.3
    /// 触发判据：counter_elite ≥ 0.4 → 离心度 +0.3（仅务实/教令）
    /// </para>
    /// </summary>
    public static class CounterEliteCurve
    {
        public enum Faction
        {
            Pragmatist = 0,
            Doctrine = 1,
            Military = 2,
            Neutral = 3
        }

        public const float PragmatistResponse = 0.5f;
        public const float DoctrineResponse = 0.8f;
        public const float MilitaryResponse = 1.2f;
        public const float NeutralResponse = 0.3f;

        public const float TriggerThreshold = 0.4f;
        public const float CentrifugalDelta = 0.3f;

        public static float Response(Faction faction)
        {
            switch (faction)
            {
                case Faction.Pragmatist: return PragmatistResponse;
                case Faction.Doctrine: return DoctrineResponse;
                case Faction.Military: return MilitaryResponse;
                case Faction.Neutral: return NeutralResponse;
                default: return 0f;
            }
        }

        public static float CounterElite(float enlightenment, Faction faction)
        {
            return enlightenment * Response(faction);
        }

        public static bool ShouldTrigger(float enlightenment, Faction faction)
        {
            return CounterElite(enlightenment, faction) >= TriggerThreshold
                && (faction == Faction.Pragmatist || faction == Faction.Doctrine);
        }
    }
}

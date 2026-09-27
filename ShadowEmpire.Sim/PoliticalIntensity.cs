using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.4 模块 4 · 政治倾向强度 4 类触发场景（2026-09-23 W4-2 立项稿）
    ///
    /// <para>
    /// political_intensity = 开智度 × 派系民粹 × 0.4
    /// 4 类：民潮 0.3 / 工运 0.5 / 学运 0.7 / 农运 0.4
    /// 频率上限：1 次/局/类型
    /// </para>
    /// </summary>
    public static class PoliticalIntensity
    {
        public enum EventType
        {
            MassUprising = 0,  // 民潮
            WorkerStrike = 1,  // 工运
            StudentMovement = 2,  // 学运
            PeasantRevolt = 3  // 农运
        }

        public const float MassUprisingRate = 0.3f;
        public const float WorkerStrikeRate = 0.5f;
        public const float StudentMovementRate = 0.7f;
        public const float PeasantRevoltRate = 0.4f;

        public const int MaxPerGamePerType = 1;
        public const float PublicOpinionCoef = 0.4f;

        public static float TriggerRate(EventType type)
        {
            switch (type)
            {
                case EventType.MassUprising: return MassUprisingRate;
                case EventType.WorkerStrike: return WorkerStrikeRate;
                case EventType.StudentMovement: return StudentMovementRate;
                case EventType.PeasantRevolt: return PeasantRevoltRate;
                default: return 0f;
            }
        }

        public static float Intensity(float enlightenment, float factionPopulism, EventType type)
        {
            return enlightenment * factionPopulism * PublicOpinionCoef;
        }

        public static bool ShouldTrigger(float intensity, EventType type)
        {
            return intensity >= TriggerRate(type);
        }
    }
}

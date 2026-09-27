using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §二十二 v0.5 传播引擎（2026-09-23 · §九 评审单 Q1-Q10 全 A 拍板）
    ///
    /// <para>
    /// §一 传播引擎（4 类 × 4 途径 × 距离衰减）— Q2-A 拍板
    ///   传播率 = 类型 × 途径 × 距离衰减
    ///   4 类：民 / 经 / 军 / 情
    ///   4 途径：间（人际）/ 报（情报）/ 领（领袖）/ 民（民间）
    /// </para>
    ///
    /// <para>
    /// §五 关键公式（v0.5 沉淀）：
    ///   传播率(r, t, p) = 类型(r) × 途径(p) × 距离衰减(distance)
    ///   距离衰减(d) = 0.5^(d/100) · d 单位 km
    ///   紧急会议 ≤ 1 次/tick + ≤ 1 次/3 tick/势力（Q7-A 拍板）
    ///   VIP 决策 ≤ 3/tick + 冷处理零成本（Q8-A 拍板）
    /// </para>
    /// </summary>
    public static class PropagationEngine
    {
        // Q5-A 拍板：传播率默认值矩阵（§一 1.3）
        public const float TypePublicOpinion = 0.3f;   // 民
        public const float TypeEconomy = 0.7f;         // 经
        public const float TypeMilitary = 0.5f;        // 军
        public const float TypeIntel = 0.4f;          // 情

        // Q5-A 拍板：途径权重
        public const float ChannelInterpersonal = 0.9f; // 间（人际）
        public const float ChannelIntelligence = 0.7f; // 报（情报）
        public const float ChannelLeadership = 0.5f;   // 领（领袖）
        public const float ChannelPublic = 0.3f;        // 民（民间）

        // Q6-A 拍板：距离衰减（§一 1.4）
        public const float DistanceBaseDecay = 0.5f;   // 基础衰减率
        public const float DistanceScaleKm = 100f;     // 距离基准（km）

        // Q7-A 拍板：紧急会议限制
        public const int EmergencyMeetingMaxPerTick = 1;      // 每 tick ≤ 1 次
        public const int EmergencyMeetingCooldownTicks = 3;   // 3 tick 冷却

        // Q8-A 拍板：VIP 决策限制
        public const int VipDecisionMaxPerTick = 3;           // 每 tick ≤ 3
        public const int ColdHandleZeroCost = 0;             // 冷处理零成本

        /// <summary>传播类型（Q5-A · 4 类）。</summary>
        public enum PropagationType
        {
            /// <summary>民意（民）。</summary>
            PublicOpinion = 0,

            /// <summary>经济（经）。</summary>
            Economy = 1,

            /// <summary>军事（军）。</summary>
            Military = 2,

            /// <summary>情报（情）。</summary>
            Intelligence = 3,
        }

        /// <summary>传播途径（Q5-A · 4 途径）。</summary>
        public enum PropagationChannel
        {
            /// <summary>人际（间）。</summary>
            Interpersonal = 0,

            /// <summary>情报（报）。</summary>
            Intelligence = 1,

            /// <summary>领袖（领）。</summary>
            Leadership = 2,

            /// <summary>民间（民）。</summary>
            Public = 3,
        }

        /// <summary>
        /// 距离衰减公式（Q6-A · 0.5^(d/100)）。
        /// </summary>
        public static float DistanceDecay(float distanceKm)
        {
            if (distanceKm < 0f) return 0f;
            return (float)Math.Pow(DistanceBaseDecay, distanceKm / DistanceScaleKm);
        }

        /// <summary>
        /// 传播率公式（Q2-A · 类型 × 途径 × 距离衰减）。
        /// </summary>
        public static float PropagationRate(
            PropagationType type,
            PropagationChannel channel,
            float distanceKm)
        {
            float typeWeight = GetTypeWeight(type);
            float channelWeight = GetChannelWeight(channel);
            float decay = DistanceDecay(distanceKm);
            return typeWeight * channelWeight * decay;
        }

        /// <summary>
        /// v0.57 涟漪合成（Q1-A · sqrt(x²+y²) 防爆公式锁）
        /// 玩家动作涟漪 + 势力响应涟漪 → 总涟漪
        /// 总涟漪 ≤ √2 ≈ 1.414（数学保证防指数爆炸 · 30+ tick 不累积）
        /// </summary>
        public static float TotalRipple(float playerFloat, float factionFloat)
        {
            // v0.57.1 公式：sqrt(player² + faction²)
            // 复用 v0.57.4 防爆保证 · 上限 √2
            return RippleSynthesis.TotalRipple(playerFloat, factionFloat);
        }

        /// <summary>
        /// v0.58 事件密度上限（Q1-A · 5 事件/tick 封顶）
        /// 主 2-3 + 副 3 = 5 封顶
        /// </summary>
        public static bool ShouldTriggerMainEvent(int currentMainCount)
        {
            return MainEventCap.ShouldTrigger(currentMainCount);
        }

        public static bool ShouldTriggerSideEvent(int currentSideCount)
        {
            return SideEventCap.ShouldTrigger(currentSideCount);
        }

        public static bool ShouldTriggerAnyEvent(int mainCount, int sideCount)
        {
            return EventDensityCap.ShouldTrigger(mainCount, sideCount);
        }

        /// <summary>
        /// v0.54.1 开智度累积更新（公理 7 锁 · ∈ [0, 1]）
        /// </summary>
        public static float UpdateEnlightenment(float currentValue, float delta)
        {
            return CityEnlightenment.Update(currentValue, delta);
        }

        /// <summary>
        /// 获取类型权重（Q5-A 默认值）。
        /// </summary>
        public static float GetTypeWeight(PropagationType type)
        {
            switch (type)
            {
                case PropagationType.PublicOpinion: return TypePublicOpinion;
                case PropagationType.Economy: return TypeEconomy;
                case PropagationType.Military: return TypeMilitary;
                case PropagationType.Intelligence: return TypeIntel;
                default: return 0f;
            }
        }

        /// <summary>
        /// 获取途径权重（Q5-A 默认值）。
        /// </summary>
        public static float GetChannelWeight(PropagationChannel channel)
        {
            switch (channel)
            {
                case PropagationChannel.Interpersonal: return ChannelInterpersonal;
                case PropagationChannel.Intelligence: return ChannelIntelligence;
                case PropagationChannel.Leadership: return ChannelLeadership;
                case PropagationChannel.Public: return ChannelPublic;
                default: return 0f;
            }
        }

        /// <summary>
        /// 5 档距离衰减表（Q6-A · 0-50km / 50-200km / 200-500km / 500-1000km / 1000+km）。
        /// </summary>
        public static float DistanceTier(float distanceKm)
        {
            if (distanceKm < 50f) return DistanceDecay(0f);          // 0-50km ≈ 1.0
            if (distanceKm < 200f) return DistanceDecay(125f);     // 50-200km
            if (distanceKm < 500f) return DistanceDecay(350f);     // 200-500km
            if (distanceKm < 1000f) return DistanceDecay(750f);    // 500-1000km
            return DistanceDecay(1500f);                            // 1000+km
        }

        /// <summary>
        /// §二 紧急会议机制（Q7-A 拍板：同时启用两个限制）。
        ///   ≤ 1 次/tick + ≤ 1 次/3 tick/势力
        /// </summary>
        public static bool CanHoldEmergencyMeeting(
            int meetingsThisTick,
            int ticksSinceLastMeeting)
        {
            return meetingsThisTick < EmergencyMeetingMaxPerTick
                && ticksSinceLastMeeting >= EmergencyMeetingCooldownTicks;
        }

        /// <summary>
        /// §三 VIP 决策边界（Q8-A 拍板：同时启用 ≤ 3/tick + 冷处理零成本）。
        /// </summary>
        public static bool CanVipMakeDecision(
            int vipDecisionsThisTick,
            bool isColdHandle)
        {
            if (isColdHandle) return true;  // 冷处理零成本
            return vipDecisionsThisTick < VipDecisionMaxPerTick;
        }

        /// <summary>
        /// §四 类型转变联动（涟漪 × 类型调制）。
        ///   type_support_delta = 涟漪类型基础率 × 持续 tick 数
        /// </summary>
        public static float TypeSupportDelta(
            float rippleBaseRate,
            int sustainedTicks)
        {
            return rippleBaseRate * Math.Max(0, sustainedTicks);
        }
    }
}

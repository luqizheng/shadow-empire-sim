using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §二十二 v0.5 VIP 决策边界（2026-09-23 · Q4-A 拍板 + Q8-A 拍板）
    ///
    /// <para>
    /// 决策空间下限保护（Q4-A 拍板）：仅涟漪触发 VIP 决策
    /// 限制（Q8-A 拍板）：≤ 3/tick + 冷处理零成本
    /// </para>
    /// </summary>
    public static class VipDecisionBoundary
    {
        public const int MaxDecisionsPerTick = 3;

        /// <summary>VIP 类型（4 类 · 与涟漪触发相关）。</summary>
        public enum VipType
        {
            /// <summary>民选 VIP（决策阈值 0.4）。</summary>
            Elected = 0,

            /// <summary>集权 VIP（决策阈值 0.7）。</summary>
            Authoritarian = 1,

            /// <summary>教权 VIP（决策阈值 0.6）。</summary>
            Theocratic = 2,

            /// <summary>武人 VIP（决策阈值 0.8）。</summary>
            Military = 3,
        }

        /// <summary>
        /// VIP 决策空间下限保护（Q4-A 拍板）。
        ///   决策空间 = max(0, 涟漪触发 VIP 数)
        ///   玩家决策空间 ≥ 2（公理 6 多人博弈）
        /// </summary>
        public static int DecisionSpaceLowerBound(int rippleTriggeredVipCount)
        {
            return Math.Max(0, rippleTriggeredVipCount);
        }

        /// <summary>
        /// VIP 决策是否可执行（Q8-A 拍板 · 双限制）。
        ///   - 条件 1: 涟漪触发（仅涟漪触发 VIP 决策）
        ///   - 条件 2: ≤ 3/tick
        /// </summary>
        public static bool CanVipDecide(
            int decisionsThisTick,
            bool isRippleTriggered)
        {
            if (!isRippleTriggered) return false;
            return decisionsThisTick < MaxDecisionsPerTick;
        }

        /// <summary>
        /// VIP 决策阈值（按 VIP 类型差异化）。
        /// </summary>
        public static float DecisionThreshold(VipType vipType)
        {
            switch (vipType)
            {
                case VipType.Elected: return 0.4f;
                case VipType.Authoritarian: return 0.7f;
                case VipType.Theocratic: return 0.6f;
                case VipType.Military: return 0.8f;
                default: return 0.5f;
            }
        }

        /// <summary>
        /// 冷处理机制（Q8-A 拍板 · 零成本）。
        ///   玩家选择"不主动决策" → VIP 自行处理 · 零行动力成本
        /// </summary>
        public static bool IsColdHandleValid(bool playerChooseNoAction)
        {
            return playerChooseNoAction;  // 冷处理零成本
        }
    }
}

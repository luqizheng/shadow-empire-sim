using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// §二十二 v0.5 紧急会议机制（2026-09-23 · Q3-A 拍板 + Q7-A 拍板）
    ///
    /// <para>
    /// 触发判据（Q3-A 拍板）：涟漪触发阈值满足即召开（§二 2.2）
    /// 限制（Q7-A 拍板）：≤ 1 次/tick + ≤ 1 次/3 tick/势力
    /// </para>
    ///
    /// <para>
    /// 紧急会议 ≠ 普通会议（§二 2.3）：
    ///   - 紧急会议：涟漪触发的应急反应 · 玩家被动响应
    ///   - 普通会议：玩家主动召集的常规会议
    /// </para>
    ///
    /// <para>
    /// ⚠️ 配额边界（2026-09-25 用户拍板「甲 · 维持双轨」）：
    ///   本类配额（MaxPerTick / CooldownTicks）= **VIP 权力层紧急会议**专用，
    ///   **≠** ADR-0006 D6 的「幕僚信息层中断总账」（全局 36 次/局 + 任意 4 tick ≤2 次）。
    ///   两者可同一 tick 各触发一次，互不占用对方配额。
    ///   **勿用 D6 的 36 次/局改写本类常量**，反之亦然。详见 ADR-0006 D6「边界声明」块。
    /// </para>
    /// </summary>
    public static class EmergencyMeeting
    {
        public const int MaxPerTick = 1;
        public const int CooldownTicks = 3;

        /// <summary>
        /// 紧急会议触发判据（Q3-A 拍板 · 涟漪触发阈值满足即召开）。
        /// </summary>
        public static bool ShouldTrigger(
            float rippleIntensity,
            float triggerThreshold)
        {
            return rippleIntensity >= triggerThreshold;
        }

        /// <summary>
        /// 紧急会议是否可召开（Q7-A 拍板 · 双限制）。
        ///   - 条件 1: 同一 tick 内 ≤ 1 次
        ///   - 条件 2: 同一势力 ≤ 1 次/3 tick
        /// </summary>
        public static bool CanHold(
            int meetingsThisTick,
            int ticksSinceLastByThisFaction)
        {
            if (meetingsThisTick >= MaxPerTick) return false;
            if (ticksSinceLastByThisFaction < CooldownTicks) return false;
            return true;
        }

        /// <summary>
        /// 紧急会议结果状态（§二 2.3 普通 vs 紧急对照）。
        /// </summary>
        public enum Outcome
        {
            /// <summary>会议成功（决策通过）。</summary>
            Passed,

            /// <summary>会议失败（决策未通过）。</summary>
            Failed,

            /// <summary>会议被取消（条件不满足）。</summary>
            Cancelled,
        }

        /// <summary>
        /// 紧急会议模拟（简化版 · 返回结果）。
        /// </summary>
        public static Outcome Simulate(
            bool canHold,
            float decisionThreshold)
        {
            if (!canHold) return Outcome.Cancelled;
            // 简化：决策阈值 > 0.5 视为通过
            return decisionThreshold > 0.5f ? Outcome.Passed : Outcome.Failed;
        }
    }
}

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// D11 派系间反弹（2026-09-23 §14 评审单 Q7-A 拍板）
    ///
    /// <para>
    /// Q7-A 拍板：派系间反弹方向 = 单向一次（务实派 -10 → 教令派 +5 · **不递归** · E3 防护）
    /// 防止 cascade 失控 + 简化玩家认知
    /// </para>
    /// </summary>
    public static class FactionStanceCascade
    {
        /// <summary>反弹因子（务实派 → 教令派）。</summary>
        public const float PragmatistToDoctrineFactor = 0.5f;  // -10 × 0.5 = +5

        /// <summary>
        /// 派系间反弹（Q7-A · 单向一次）。
        ///   输入: 源派系 · 源delta
        ///   输出: 目标派系delta
        ///   防递归: 不继续传递
        /// </summary>
        public static float Cascade(
            string sourceFaction,
            float sourceDelta,
            string targetFaction)
        {
            if (sourceFaction == targetFaction) return 0f;
            if (sourceFaction == "务实派" && targetFaction == "教令派")
            {
                return sourceDelta * PragmatistToDoctrineFactor;  // 负负得正
            }
            return 0f;
        }

        /// <summary>
        /// 集团反馈延迟（Q4-B 拍板 · 6-12 tick 随机）。
        ///   不在当前 tick 立即触发副作用 · 延迟 N tick 后揭示
        /// </summary>
        public static int RandomFeedbackDelay(Random rng, int min = 6, int max = 12)
        {
            return rng.Next(min, max + 1);
        }

        /// <summary>
        /// 集团反馈延迟精确性测试（Q4-B 关联 · E2 防护）。
        ///   延迟必须精确（不漂移）· 用 seed 决定 RNG
        /// </summary>
        public static int DeterministicFeedbackDelay(int seed, int min = 6, int max = 12)
        {
            return new Random(seed).Next(min, max + 1);
        }
    }
}

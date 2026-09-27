using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// D11 沙盒 4 条 C# 实现（2026-09-23 §14 §7.1 沙盒场景库 · 9-12 tick 可跑）
    ///
    /// <para>
    /// S-D11-01: 6 动作 × 双轴 · 主效果与副作用分离 (12 tick)
    /// S-D11-02: 派系间博弈反弹 · 集团姿态级联 (12 tick)
    /// S-D11-03: 撤换 = 集团灭门威胁 · 副作用强度 (11 tick)
    /// S-D11-04: 集团反馈延迟精确性 · 不漂移 (11 tick)
    /// </para>
    /// </summary>
    public static class D11SandboxScenarios
    {
        // ===== 6 动作枚举（D10-G · §6）=====
        public enum SixActions
        {
            /// <summary>任命（最强正向 · 含最高副作用）</summary>
            Appoint = 0,

            /// <summary>听从（次强正向）</summary>
            Obey = 1,

            /// <summary>表扬（中等正向）</summary>
            Praise = 2,

            /// <summary>赏赐（弱正向 + 离心）</summary>
            Reward = 3,

            /// <summary>撤换（强负向 · 集团灭门威胁）</summary>
            Replace = 4,

            /// <summary>冷落（弱负向 · 离心累积）</summary>
            Neglect = 5,
        }

        // ===== S-D11-01: 6 动作 × 双轴 · 主效果与副作用分离 (12 tick) =====

        /// <summary>动作记录（主效果 + 副作用 双轴）。</summary>
        public sealed class ActionRecord
        {
            public SixActions Action { get; set; }
            public float MainEffect { get; set; }   // 主效果（玩家可见 · 目标层）
            public float SideEffect { get; set; }  // 副作用（隐藏 · 累积后果）
            public int CreatedTick { get; set; }
            public int RevealTick { get; set; }      // 副作用揭示 tick（Q4-B · 6-12 tick 延迟）
        }

        /// <summary>
        /// S-D11-01: 6 动作双轴 - 主效果（直接）+ 副作用（累积后果）
        ///   任命 +30 主 / +5 副（最快 · 副作用最高）
        ///   听从 +20 主 / +3 副
        ///   表扬 +10 主 / +2 副
        ///   赏赐 +5 主 / -3 副（离心）
        ///   撤换 -25 主 / +30 副（灭门威胁 · S-D11-03）
        ///   冷落 -5 主 / -8 副（离心累积）
        /// </summary>
        public static ActionRecord ExecuteAction(SixActions action, int currentTick)
        {
            var record = new ActionRecord
            {
                Action = action,
                CreatedTick = currentTick,
            };
            switch (action)
            {
                case SixActions.Appoint:
                    record.MainEffect = 30f;
                    record.SideEffect = 5f;
                    break;
                case SixActions.Obey:
                    record.MainEffect = 20f;
                    record.SideEffect = 3f;
                    break;
                case SixActions.Praise:
                    record.MainEffect = 10f;
                    record.SideEffect = 2f;
                    break;
                case SixActions.Reward:
                    record.MainEffect = 5f;
                    record.SideEffect = -3f;
                    break;
                case SixActions.Replace:
                    record.MainEffect = -25f;
                    record.SideEffect = 30f;
                    break;
                case SixActions.Neglect:
                    record.MainEffect = -5f;
                    record.SideEffect = -8f;
                    break;
            }
            return record;
        }

        // ===== S-D11-02: 派系间博弈反弹 · 集团姿态级联 (12 tick) =====

        /// <summary>
        /// S-D11-02 派系间反弹（Q7-A · 单向一次 + 不递归）
        ///   务实派 -10 → 教令派 +5（务实派变动 × 0.5）
        ///   教令派变动不会继续反弹回务实派
        /// </summary>
        public static Dictionary<string, float> SimulateFactionCascade(
            Dictionary<string, float> initialStance,
            Random rng)
        {
            var result = new Dictionary<string, float>(initialStance);

            // 单次反弹扫描
            if (initialStance.ContainsKey("务实派") && initialStance.ContainsKey("教令派"))
            {
                float pragDelta = initialStance["务实派"];
                float doctrineDelta = FactionStanceCascade.Cascade(
                    "务实派", pragDelta, "教令派");
                if (result.ContainsKey("教令派"))
                    result["教令派"] = GroupStance.Update(result["教令派"], doctrineDelta);
                // 不递归 - 教令派变动不再传递
            }

            return result;
        }

        // ===== S-D11-03: 撤换 = 集团灭门威胁 · 副作用强度 (11 tick) =====

        /// <summary>
        /// S-D11-03 撤换副作用测试
        ///   主效果：-25（直接削弱）
        ///   副作用：+30（累积威胁 · 集团灭门）
        ///   副作用揭示 tick：6-12 tick 后（Q4-B 拍板）
        ///   副作用队列封顶：15 条（Q5-A 拍板）
        /// </summary>
        public static SideEffectQueue.SideEffect GenerateReplaceThreat(
            string targetGroup,
            int currentTick,
            Random rng)
        {
            int revealTick = currentTick + FactionStanceCascade.RandomFeedbackDelay(rng);

            return new SideEffectQueue.SideEffect
            {
                Id = currentTick,
                Action = "撤换",
                SourceId = targetGroup,
                ImpactValue = 30f,  // S-D11-03 副作用强度
                CreatedTick = currentTick,
            };
        }

        /// <summary>
        /// S-D11-03 副作用队列封顶测试
        ///   连续撤换触发副作用 → 队列超过 15 → FIFO 立即揭示最早的
        /// </summary>
        public static int SimulateQueueOverflow(
            int totalActions,
            SideEffectQueue.Queue queue)
        {
            int revealedCount = 0;
            for (int tick = 1; tick <= totalActions; tick++)
            {
                if (queue.IsFull)
                {
                    queue.Dequeue();
                    revealedCount++;
                }
                queue.Enqueue(new SideEffectQueue.SideEffect
                {
                    Id = tick,
                    Action = "撤换",
                    SourceId = "group_" + tick,
                    ImpactValue = 30f,
                    CreatedTick = tick,
                });
            }
            return revealedCount;
        }

        // ===== S-D11-04: 集团反馈延迟精确性 · 不漂移 (11 tick) =====

        /// <summary>
        /// S-D11-04 反馈延迟确定性（Q4-B · 用 seed 决定 RNG · 不漂移）
        ///   同 seed → 同延迟
        /// </summary>
        public static int DeterministicFeedbackDelay(int seed)
        {
            return FactionStanceCascade.DeterministicFeedbackDelay(seed);
        }

        /// <summary>
        /// S-D11-04 双种子一致性测试
        ///   seed1 = seed2 → delay1 = delay2（防漂移）
        /// </summary>
        public static bool IsDeterministic(int seed1, int seed2)
        {
            return DeterministicFeedbackDelay(seed1) == DeterministicFeedbackDelay(seed2);
        }
    }
}

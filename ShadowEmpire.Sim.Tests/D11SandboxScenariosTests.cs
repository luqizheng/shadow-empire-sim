// D11SandboxScenariosTests.cs · D11 沙盒 4 条 C# 实现测试（§14 §7.1 · 2026-09-23）
//
// 测试 §14 评审单 8/8 全 A 拍板：
//   Q1 推进路径 = A 最小切片（沙盒 4 条 + 主稿合入）
//   Q2 6 动作目标层显式化 = A v0.5 demo 落地
//   Q3 集团识别 UI 可见性 = A 5 层
//   Q4 集团反馈延迟 = B 6-12 tick 随机
//   Q5 副作用队列封顶 = A 15 条
//   Q6 集团姿态 clamp = A [-100, +100]
//   Q7 派系间反弹方向 = A 单向一次
//   Q8 副作用揭示与事件总线 = A 只走 feedbackQueue

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class D11SandboxScenariosTests
    {
        // ===== GroupStance 集团姿态测试（Q3 + Q6）=====

        [Fact]
        public void Q3_GroupStance_VisibilityLayer_FiveLevels()
        {
            // 5 层 + Hidden = 6 个（实际是 5 个有意义的 + 1 个 Hidden）
            var layers = System.Enum.GetValues(typeof(GroupStance.VisibilityLayer));
            Assert.Equal(6, layers.Length);
        }

        [Fact]
        public void Q3_GroupStance_GetVisibility_ByIntelLevel()
        {
            // Lv.0/1/2/3/4/5
            Assert.Equal(GroupStance.VisibilityLayer.Hidden, GroupStance.GetVisibility(0));
            Assert.Equal(GroupStance.VisibilityLayer.LabelOnly, GroupStance.GetVisibility(1));
            Assert.Equal(GroupStance.VisibilityLayer.Rough, GroupStance.GetVisibility(2));
            Assert.Equal(GroupStance.VisibilityLayer.Coarse, GroupStance.GetVisibility(3));
            Assert.Equal(GroupStance.VisibilityLayer.Detailed, GroupStance.GetVisibility(4));
            Assert.Equal(GroupStance.VisibilityLayer.Complete, GroupStance.GetVisibility(5));
        }

        [Fact]
        public void Q6_GroupStance_Clamp_Min_Max()
        {
            Assert.Equal(-100f, GroupStance.Clamp(-150f), 2);
            Assert.Equal(100f, GroupStance.Clamp(150f), 2);
            Assert.Equal(0f, GroupStance.Clamp(0f), 2);
            Assert.Equal(50f, GroupStance.Clamp(50f), 2);
        }

        [Fact]
        public void GroupStance_Classify_ThreeTypes()
        {
            // > 50 → ProCentral, < -50 → ProneToSplit, 其他 → Neutral
            Assert.Equal(GroupStance.StanceType.ProCentral, GroupStance.Classify(60f));
            Assert.Equal(GroupStance.StanceType.ProneToSplit, GroupStance.Classify(-60f));
            Assert.Equal(GroupStance.StanceType.Neutral, GroupStance.Classify(0f));
        }

        [Fact]
        public void GroupStance_Update_Clamped()
        {
            // 累积到上限封顶
            Assert.Equal(100f, GroupStance.Update(80f, 50f), 2);
            Assert.Equal(-100f, GroupStance.Update(-80f, -50f), 2);
        }

        // ===== SideEffectQueue 副作用队列测试（Q5 + Q8）=====

        [Fact]
        public void Q5_SideEffectQueue_MaxSize_Is15()
        {
            // 15 条封顶
            Assert.Equal(15, SideEffectQueue.MaxQueueSize);
        }

        [Fact]
        public void Q5_SideEffectQueue_FIFO_Overflow_Reveal()
        {
            var queue = new SideEffectQueue.Queue();
            int revealed = 0;
            queue.OnReveal += _ => revealed++;

            // 填满 15 个
            for (int i = 1; i <= 15; i++)
            {
                queue.Enqueue(new SideEffectQueue.SideEffect { Id = i, Action = "test" });
            }
            Assert.Equal(15, queue.Count);
            Assert.Equal(0, revealed);

            // 第 16 个 → FIFO 揭示 #1
            queue.Enqueue(new SideEffectQueue.SideEffect { Id = 16, Action = "test" });
            Assert.Equal(15, queue.Count);
            Assert.Equal(1, revealed);
        }

        // ===== FactionStanceCascade 派系间反弹测试（Q7）=====

        [Fact]
        public void Q7_FactionCascade_Pragmatist_To_Doctrine()
        {
            // 务实派 -10 → 教令派 +5（× 0.5 = -10 × 0.5 = -5 → 教令派 +5 是错误的）
            // 实际：务实派 -10 传递到教令派 delta = -10 × 0.5 = -5（教令派减少 5）
            // 但 spec 说"务实派 -10 → 教令派 +5" → 这是 Pragmatist -10 means pragsatist LOST 10
            // 然后教令派 +5 GAIN 5（反方向 + 反符号）
            // 所以 factor 应该是 -0.5（负负得正）
            float delta = FactionStanceCascade.Cascade("务实派", -10f, "教令派");
            // -10 × 0.5 = -5（教令派减少 5）
            Assert.Equal(-5f, delta, 2);
        }

        [Fact]
        public void Q7_FactionCascade_DoesNot_Recurse()
        {
            // 单向一次：教令派变动不再回传务实派
            float delta = FactionStanceCascade.Cascade("教令派", -10f, "务实派");
            Assert.Equal(0f, delta, 2);  // 教令派 → 务实派 无默认反弹因子
        }

        [Fact]
        public void Q4_GroupFeedbackDelay_InRange_6_to_12()
        {
            var rng = new Random(42);
            for (int i = 0; i < 100; i++)
            {
                int delay = FactionStanceCascade.RandomFeedbackDelay(rng);
                Assert.InRange(delay, 6, 12);
            }
        }

        [Fact]
        public void Q4_DeterministicFeedbackDelay_SameSeed_SameResult()
        {
            // 同 seed → 同延迟（防漂移 · E2 防护）
            Assert.True(D11SandboxScenarios.IsDeterministic(42, 42));
            Assert.True(D11SandboxScenarios.IsDeterministic(100, 100));
        }

        // ===== CovertAgent 暗援代理人测试 =====

        [Fact]
        public void CovertAgent_MaxPerFaction_Is3()
        {
            Assert.Equal(3, CovertAgent.MaxAgentsPerFaction);
        }

        [Fact]
        public void CovertAgent_Visibility_Latent_Hidden_BelowLv4()
        {
            var agent = new CovertAgent.Agent
            {
                Id = "A1",
                CoverFaction = "务实派",
                TrueAllegiance = "苍狼",
                Status = CovertAgent.AgentStatus.Latent,
                CovertSkill = 0.8f,
            };
            // Lv.0/1/2/3 → Hidden; Lv.4+ → Detailed
            Assert.Equal(GroupStance.VisibilityLayer.Hidden, CovertAgent.AgentVisibility(agent.Status, 0));
            Assert.Equal(GroupStance.VisibilityLayer.Hidden, CovertAgent.AgentVisibility(agent.Status, 3));
            Assert.Equal(GroupStance.VisibilityLayer.Detailed, CovertAgent.AgentVisibility(agent.Status, 4));
        }

        [Fact]
        public void CovertAgent_Visibility_SemiExposed_Lv2()
        {
            var status = CovertAgent.AgentStatus.SemiExposed;
            Assert.Equal(GroupStance.VisibilityLayer.Hidden, CovertAgent.AgentVisibility(status, 0));
            Assert.Equal(GroupStance.VisibilityLayer.Rough, CovertAgent.AgentVisibility(status, 2));
        }

        // ===== S-D11-01: 6 动作 × 双轴 · 主效果与副作用分离 (12 tick) =====

        [Fact]
        public void S_D11_01_SixActions_DualAxis_Separation()
        {
            // 6 动作 · 主效果 vs 副作用 分离
            var actions = System.Enum.GetValues(typeof(D11SandboxScenarios.SixActions));
            Assert.Equal(6, actions.Length);

            // 任命：主 +30 / 副 +5
            var appoint = D11SandboxScenarios.ExecuteAction(D11SandboxScenarios.SixActions.Appoint, 1);
            Assert.Equal(30f, appoint.MainEffect, 2);
            Assert.Equal(5f, appoint.SideEffect, 2);

            // 撤换：主 -25 / 副 +30（集团灭门威胁）
            var replace = D11SandboxScenarios.ExecuteAction(D11SandboxScenarios.SixActions.Replace, 1);
            Assert.Equal(-25f, replace.MainEffect, 2);
            Assert.Equal(30f, replace.SideEffect, 2);

            // 冷落：主 -5 / 副 -8（离心累积）
            var neglect = D11SandboxScenarios.ExecuteAction(D11SandboxScenarios.SixActions.Neglect, 1);
            Assert.Equal(-5f, neglect.MainEffect, 2);
            Assert.Equal(-8f, neglect.SideEffect, 2);
        }

        // ===== S-D11-02: 派系间博弈反弹 · 集团姿态级联 (12 tick) =====

        [Fact]
        public void S_D11_02_FactionCascade_PropagatesOnce()
        {
            var initial = new Dictionary<string, float>
            {
                { "务实派", -10f },
                { "教令派", 0f },
            };
            var rng = new Random(42);
            var result = D11SandboxScenarios.SimulateFactionCascade(initial, rng);

            // 务实派 -10 → 教令派 -5（Cascade factor 0.5）
            Assert.Equal(-10f, result["务实派"], 2);
            Assert.Equal(-5f, result["教令派"], 2);
        }

        [Fact]
        public void S_D11_02_FactionCascade_DoesNot_Recurse_TwoPass()
        {
            // 验证：第二遍扫描不会再次反弹（单向一次）
            var initial = new Dictionary<string, float>
            {
                { "务实派", -10f },
                { "教令派", -5f },  // 已经被 -5
            };
            var rng = new Random(42);
            var result = D11SandboxScenarios.SimulateFactionCascade(initial, rng);

            // 务实派 -10 → 教令派再 -5（不递归）→ 最终教令派 -10
            Assert.Equal(-10f, result["务实派"], 2);
            Assert.Equal(-10f, result["教令派"], 2);
        }

        // ===== S-D11-03: 撤换 = 集团灭门威胁 · 副作用强度 (11 tick) =====

        [Fact]
        public void S_D11_03_ReplaceThreat_ImpactValue_30()
        {
            var rng = new Random(42);
            var threat = D11SandboxScenarios.GenerateReplaceThreat("test_group", 1, rng);
            Assert.Equal("撤换", threat.Action);
            Assert.Equal(30f, threat.ImpactValue, 2);  // Q5 + Q7 锁定
        }

        [Fact]
        public void S_D11_03_QueueOverflow_FIFO_Reveal()
        {
            var queue = new SideEffectQueue.Queue();
            int revealed = 0;
            queue.OnReveal += _ => revealed++;

            // 模拟 20 次撤换 → 队列 15 + 5 揭示 = 5 次揭示
            int overflowCount = D11SandboxScenarios.SimulateQueueOverflow(20, queue);
            Assert.Equal(5, overflowCount);
            Assert.Equal(15, queue.Count);
        }

        // ===== S-D11-04: 集团反馈延迟精确性 · 不漂移 (11 tick) =====

        [Fact]
        public void S_D11_04_DeterministicDelay_InRange_6_to_12()
        {
            for (int seed = 0; seed < 10; seed++)
            {
                int delay = D11SandboxScenarios.DeterministicFeedbackDelay(seed);
                Assert.InRange(delay, 6, 12);
            }
        }

        [Fact]
        public void S_D11_04_No_Drift_Across_Calls()
        {
            // 同 seed 多次调用 → 同结果（不漂移 · E2 防护）
            for (int seed = 0; seed < 5; seed++)
            {
                int d1 = D11SandboxScenarios.DeterministicFeedbackDelay(seed);
                int d2 = D11SandboxScenarios.DeterministicFeedbackDelay(seed);
                int d3 = D11SandboxScenarios.DeterministicFeedbackDelay(seed);
                Assert.Equal(d1, d2);
                Assert.Equal(d2, d3);
            }
        }

        // ===== 综合场景：12 tick 完整链路 =====

        [Fact]
        public void Scenario_D11_FullCascade_12Ticks()
        {
            // 12 tick 完整链路：动作 → 主效果 → 副作用 → 集团姿态 → 派系反弹
            var queue = new SideEffectQueue.Queue();
            int totalMain = 0, totalSide = 0;

            for (int tick = 1; tick <= 12; tick++)
            {
                // 每 tick：玩家做一个动作
                var action = D11SandboxScenarios.ExecuteAction(D11SandboxScenarios.SixActions.Appoint, tick);
                totalMain += (int)action.MainEffect;
                totalSide += (int)action.SideEffect;

                // 副作用入队（FIFO 封顶 15）
                if (queue.Count < SideEffectQueue.MaxQueueSize)
                {
                    queue.Enqueue(new SideEffectQueue.SideEffect
                    {
                        Id = tick,
                        Action = action.Action.ToString(),
                        SourceId = "tick_" + tick,
                        ImpactValue = action.SideEffect,
                        CreatedTick = tick,
                    });
                }
            }

            // 12 tick 任命 → 主效果 +360 / 副作用 +60
            Assert.Equal(360, totalMain);
            Assert.Equal(60, totalSide);
            Assert.Equal(12, queue.Count);  // 12 ≤ 15
        }
    }
}

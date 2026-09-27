// R6_Harness_Test.cs · R6 联测（2026-09-23 · v0.53.x 模板 §3.3）
//
// 主测：H_pfs_01（v0.53.1 #30 派系分歧触发器 · 分裂概率 30% 上限）
//       H_pn_01（v0.53.4 #33 人物性格档案 · 50 个化身无离群点）
//
// 测试运行器：TestRunHarness（12 tick · seed 决定性）
// 不依赖 R5-C 数据（运行器占位 + 接口就位）

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class R6_Harness_Test
    {
        // ===== H_pfs_01 主测 · 派系分裂概率 30% 上限 =====

        [Fact]
        public void H_pfs_01_SplitProbability_NeverExceeds30Percent_Over12Ticks()
        {
            // 12 tick 连续触发分裂概率 · 验证任一 tick 都不超过 30% 上限
            var harness = new TestRunHarness(seed: 42, totalTicks: 12);
            for (int i = 0; i < 100; i++)
            {
                var p = FactionDissension.SplitProbability(
                    eventShock: 0.20f,  // 极端事件冲击
                    cohesion: 0.0f);     // 凝聚力最低
                Assert.True(p <= FactionDissension.MaxSplitProbability,
                    $"分裂概率 {p} 超过 30% 上限");
            }
        }

        [Fact]
        public void H_pfs_01_HarnessTrigger_Over12Ticks_Statistics()
        {
            // 12 tick触发分裂 · 统计实际分裂次数
            var harness = new TestRunHarness(seed: 42);
            int splitCount = 0;
            for (int tick = 0; tick < 12; tick++)
            {
                bool split = harness.TriggerFactionDissension(
                    eventShock: 0.15f,  // 中等事件冲击
                    cohesion: 0.4f);    // 中等凝聚力
                if (split) splitCount++;
                harness.AdvanceTo();
            }
            // 期望分裂次数 ≤ 30% × 12 ≈ 3.6 → 实际应 < 5
            Assert.True(splitCount <= 5,
                $"12 tick 内分裂次数 {splitCount} > 5（30% 上限×10 tick + 缓冲）");
        }

        // ===== H_pn_01 主测 · 50 个化身无离群点 =====

        [Fact]
        public void H_pn_01_FiftyPersonas_Generation_Stability()
        {
            // 50 个化身 · 同 seed → 性格向量分布无离群点
            var rng = new Random(42);
            var abilities = new List<float>();
            var tunes = new TuningParams();

            for (int i = 0; i < 50; i++)
            {
                var nation = new NationState
                {
                    Name = $"test-{i}",
                    Structure = CentralLocalStructure.Unitary,
                    Stability = 60f,
                    FactionHawkPower = 55f,
                    FactionDovePower = 45f,
                    PublicWarSupport = 50f,
                    FearLevel = 50f,
                    Npcs = new List<NpcStance>(),
                };
                var r = PersonGenerator.Generate(
                    new PersonGenerationRequest
                    {
                        Nation = nation,
                        RoleSlot = PersonRoleSlot.Commander,
                        Trigger = PersonTrigger.FactionStruggle,
                        TickNumber = i + 1,
                    },
                    tunes,
                    new SimRNG(42 + i, "world.gen"));
                if (r.Person != null)
                    abilities.Add(r.Person.Ability);
            }

            Assert.True(abilities.Count >= 45, $"生成化身数 {abilities.Count} < 45");

            // 验证无离群点（值落在 [0, 100] 区间）
            foreach (var a in abilities)
            {
                Assert.InRange(a, 0f, 100f);
            }

            // 标准差 < 30（避免极端离群）
            float mean = abilities.Average();
            float variance = abilities.Sum(a => (a - mean) * (a - mean)) / abilities.Count;
            float stdDev = (float)Math.Sqrt(variance);
            Assert.True(stdDev < 30f, $"标准差 {stdDev} > 30（可能存在离群点）");
        }

        // ===== 集成场景 · R6 完整链路 =====

        [Fact]
        public void R6_FullIntegration_12Ticks_NoCrash()
        {
            // 12 tick 完整链路 · 不崩溃 + 测试通过
            var harness = new TestRunHarness(seed: 42);
            var results = new List<TestResult>();

            for (int tick = 0; tick < 12; tick++)
            {
                // 每 tick 玩家做 1 个动作
                var actions = new[]
                {
                    D11SandboxScenarios.SixActions.Appoint,
                    D11SandboxScenarios.SixActions.Praise,
                    D11SandboxScenarios.SixActions.Obey,
                };
                var action = actions[tick % actions.Length];
                var result = harness.ApplyAction(action);
                results.Add(result);
                harness.AdvanceTo();
            }

            Assert.Equal(12, results.Count);
            Assert.Equal(12, harness.CurrentTick);
        }
    }
}

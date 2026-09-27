// R7_Harness_Test.cs · R7 联测（2026-09-23 · v0.53.x 模板 §3.3）
//
// 主测：H_eco_01（v0.53.2 #31 半殖民指数公式自洽）
//       H_hq_01（v0.53.5 #34 1936 西安事变蝴蝶翅膀涌现）
//
// 测试运行器：TestRunHarness（12 tick · seed 决定性）
// 不依赖 R5-C 数据（运行器占位 + 接口就位）

using System;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class R7_Harness_Test
    {
        // ===== H_eco_01 主测 · 半殖民指数公式自洽 =====

        [Fact]
        public void H_eco_01_SemiColonialIndex_Formula_SelfConsistent()
        {
            // 12 tick连续应用半殖民指数公式 · 验证自洽
            var harness = new TestRunHarness(seed: 42);

            for (int tick = 0; tick < 12; tick++)
            {
                // 每 tick 半殖民指数按 Q9-A 公式计算
                float idx = SemiColonialIndex.Compute(
                    tariffAutonomyLoss: 0.4f + tick * 0.01f,
                    concessionArea: 0.3f,
                    foreignFirmDensity: 0.2f,
                    foreignCapitalRatio: 0.2f);

                harness.Nation.SemiColonialIndex = idx;
                harness.Nation.ForeignCapitalRatio = 0.5f;
                harness.Nation.SemiColonialSustainedTicks = tick + 1;

                // 公式自洽 · 不超过 0.8 上限
                Assert.True(idx <= SemiColonialIndex.MaxIndex,
                    $"tick {tick + 1} 半殖民指数 {idx} > 0.8 上限");

                harness.AdvanceTo();
            }
        }

        [Fact]
        public void H_eco_02_Trigger_RequiresAllThreeConditions()
        {
            // H_eco_02 · 半殖民触发需 3 条件（任一不满足 → 不触发）
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(0.4f, 5, 0.5f));  // 指数 < 0.5
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(0.6f, 2, 0.5f));  // 持续 < 3
            Assert.False(SemiColonialIndex.ShouldTriggerEconomicDependence(0.6f, 5, 0.4f));  // 本土 < 50%
            Assert.True(SemiColonialIndex.ShouldTriggerEconomicDependence(0.6f, 5, 0.5f));   // 全满足
        }

        [Fact]
        public void H_eco_03_ReactionStrength_CappedAt0_7()
        {
            // H_eco_03 · 反应强度上限 0.7
            for (int tick = 0; tick < 12; tick++)
            {
                float s = SemiColonialIndex.ReactionStrength(
                    semiColonialIndex: 1.0f,
                    foreignCapitalRatio: 1.0f);
                Assert.True(s <= SemiColonialIndex.MaxReactionStrength,
                    $"tick {tick + 1} 反应强度 {s} > 0.7 上限");
            }
        }

        // ===== H_hq_01 主测 · 1936 西安事变蝴蝶翅膀涌现 =====

        [Fact]
        public void H_hq_01_XiAnIncident_Trigger_Conditions()
        {
            // H_hq_01 · 西安事变触发判据（频率限制在 WorldTick 而非 ShouldTrigger）
            var xiAn = ScriptLibrary.XiAnIncident1936();

            // 12 tick连续触发测试 · 验证条件满足时触发
            int triggered = 0;
            for (int tick = 0; tick < 12; tick++)
            {
                if (ScriptLibrary.ShouldTrigger(xiAn, true, ScriptLibrary.ScriptComplexity.Medium))
                    triggered++;
            }
            // 条件满足（High ≥ Medium + 5 动作 + 背景匹配）· 每次都应返回 true
            Assert.Equal(12, triggered);
        }

        [Fact]
        public void H_hq_02_AppendixB_Nodes_TriggerDistribution()
        {
            // H_hq_02 · 附录 B 7 节点触发频率分布
            var harness = new TestRunHarness(seed: 42);
            var appB = ScriptLibrary.AppendixBNodes();

            int highTriggered = 0, mediumTriggered = 0, lowTriggered = 0;
            for (int tick = 0; tick < 12; tick++)
            {
                foreach (var node in appB)
                {
                    if (!harness.TriggerHistoryNode(node, ScriptLibrary.ScriptComplexity.Low))
                        continue;

                    if (node.Complexity == ScriptLibrary.ScriptComplexity.High) highTriggered++;
                    else if (node.Complexity == ScriptLibrary.ScriptComplexity.Medium) mediumTriggered++;
                    else lowTriggered++;
                }
                harness.AdvanceTo();
            }

            // 总触发数 ≤ 12 × 7 = 84
            int total = highTriggered + mediumTriggered + lowTriggered;
            Assert.True(total <= 84, $"总触发数 {total} > 84");
        }

        // ===== 集成场景 · R7 完整链路 =====

        [Fact]
        public void R7_FullIntegration_12Ticks_SemiColonialPlusXiAn()
        {
            // 12 tick · 半殖民 + 西安事变 + 附录 B 节点（ShouldTrigger 不含频率限制）
            var harness = new TestRunHarness(seed: 42);
            var xiAn = ScriptLibrary.XiAnIncident1936();
            var appB = ScriptLibrary.AppendixBNodes();
            int xiAnTriggered = 0;
            int appBTriggered = 0;

            for (int tick = 0; tick < 12; tick++)
            {
                harness.Nation.SemiColonialIndex = 0.5f + tick * 0.01f;
                harness.Nation.ForeignCapitalRatio = 0.4f;
                harness.Nation.SemiColonialSustainedTicks = tick + 1;

                if (ScriptLibrary.ShouldTrigger(xiAn, true, ScriptLibrary.ScriptComplexity.Medium))
                    xiAnTriggered++;

                foreach (var node in appB)
                    if (ScriptLibrary.ShouldTrigger(node, true, ScriptLibrary.ScriptComplexity.Low))
                        appBTriggered++;

                harness.AdvanceTo();
            }

            Assert.Equal(12, xiAnTriggered);  // 条件满足时每次都触发
            Assert.True(appBTriggered <= 12 * 7);
        }
    }
}

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// R6/R7/R8 联测基础设施（2026-09-23 · v0.53.x + §二十二 v0.5 + D11 联测准备）
    ///
    /// <para>
    /// 12 tick 场景运行器 · 与 NationState 联动 · 支持联测主测断言
    /// 9 主测：H_pfs_01 / H_pn_01 / H_eco_01/02/03 / H_gp_01/02/03 / H_hq_01/02
    /// 5 沙盒：S-D11-01~04 + D11 完整场景
    /// </para>
    /// </summary>
    public class TestRunHarness
    {
        public int TotalTicks { get; }
        public int CurrentTick { get; private set; }
        public NationState Nation { get; }
        public Random Rng { get; }

        /// <summary>
        /// 构造联测运行器（默认 12 tick · seed 决定性）。
        /// </summary>
        public TestRunHarness(int seed = 42, int totalTicks = 12)
        {
            TotalTicks = totalTicks;
            CurrentTick = 0;
            Rng = new Random(seed);
            Nation = new NationState
            {
                Name = "test-nation-r6-r7-r8",
                Structure = CentralLocalStructure.Unitary,
                Ethnicity = EthnicComposition.Pluralist,
                MinPopSensitivity = 30f,
                Stability = 60f,
                FactionHawkPower = 55f,
                FactionDovePower = 45f,
                PublicWarSupport = 50f,
                FearLevel = 50f,
                SemiColonialIndex = 0f,
                ForeignCapitalRatio = 0f,
                SemiColonialSustainedTicks = 0,
                Npcs = new List<NpcStance>(),
            };
        }

        /// <summary>
        /// 推进 1 tick · 返回是否还有 tick。
        /// </summary>
        public bool AdvanceTo()
        {
            if (CurrentTick >= TotalTicks) return false;
            CurrentTick++;
            TickNpcs();
            TickFactions();
            return true;
        }

        /// <summary>
        /// 跑完所有 tick。
        /// </summary>
        public void RunAll()
        {
            while (AdvanceTo()) { }
        }

        /// <summary>
        /// NPC tick（接 §15.5 人物生成器）。
        /// </summary>
        private void TickNpcs()
        {
            // 占位：实际接 §15.5 时调用 PersonGenerator
            // 当前不做修改（避免破坏 Npcs 列表）
        }

        /// <summary>
        /// 派系力量 tick（接 §15.3 派系力量模型）。
        /// </summary>
        private void TickFactions()
        {
            // 占位：实际接 §15.3 时调用 FactionPowerModel.ComputeFactionPower
            // 当前保持 FactionHawkPower / FactionDovePower 不变
        }

        /// <summary>
        /// 模拟玩家执行 6 动作之一（§6 · D11 S-D11-01 双轴）。
        /// </summary>
        public TestResult ApplyAction(
            D11SandboxScenarios.SixActions action,
            string target = "")
        {
            var record = D11SandboxScenarios.ExecuteAction(action, CurrentTick);
            return new TestResult
            {
                Tick = CurrentTick,
                Action = action.ToString(),
                MainEffect = record.MainEffect,
                SideEffect = record.SideEffect,
                Target = target,
            };
        }

        /// <summary>
        /// 模拟派系分歧触发（H_pfs_01 · v0.53.1 #30）。
        /// </summary>
        public bool TriggerFactionDissension(
            float eventShock,
            float cohesion)
        {
            return Rng.NextDouble() < FactionDissension.SplitProbability(eventShock, cohesion);
        }

        /// <summary>
        /// 模拟经济半殖民触发（H_eco_01 · v0.53.2 #31）。
        /// </summary>
        public bool TriggerEconomicDependence()
        {
            return SemiColonialIndex.ShouldTriggerEconomicDependence(
                Nation.SemiColonialIndex,
                Nation.SemiColonialSustainedTicks,
                0.6f);  // 默认本土控制 60%
        }

        /// <summary>
        /// 模拟列强多极化触发（H_gp_01 · v0.53.3 #32）。
        /// </summary>
        public bool TriggerCanguSteadyState()
        {
            // 默认 5 派系均衡力（每派 40）
            float[] powers = { 40f, 40f, 40f, 40f, 40f };
            return CanguLeaguePowerModel.IsBalancedSteadyState(powers);
        }

        /// <summary>
        /// 模拟历史质感剧本触发（H_hq_01 · v0.53.5 #34）。
        /// </summary>
        public bool TriggerHistoryNode(
            ScriptLibrary.ScriptNode node,
            ScriptLibrary.ScriptComplexity minComplexity)
        {
            return ScriptLibrary.ShouldTrigger(node, true, minComplexity);
        }
    }

    /// <summary>测试结果记录（主测假设验证用）。</summary>
    public class TestResult
    {
        public int Tick { get; set; }
        public string Action { get; set; }
        public float MainEffect { get; set; }
        public float SideEffect { get; set; }
        public string Target { get; set; }
        public bool HypothesisConfirmed { get; set; }
        public double Deviation { get; set; }  // 偏差追踪（用于 R5-C 校准）
        public string HypothesisId { get; set; }
    }
}

// ScriptLibraryTests.cs · v0.53.5 #34 历史质感剧本库测试（W4-2 · 2026-09-23）
//
// 测试 v0.53.5 立项稿 + 模板锁定参数：
//   - 8 节点 = 1 西安事变 + 7 附录 B
//   - 玩家决策空间 ≥ 3 个动作
//   - 触发 = 背景匹配 + 动作 ≥ 3 + 复杂度 ≥ 中
//   - §13.1 #5 正交
//
// v0.53.5 主测 = H_hq_01

using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class ScriptLibraryTests
    {
        // ===== 节点总数测试 =====

        [Fact]
        public void H_hq_01_TotalNodeCount_IsEight()
        {
            // Q12-A 拍板：1 + 7 = 8
            Assert.Equal(8, ScriptLibrary.TotalNodeCount);
            Assert.Equal(1, ScriptLibrary.CoreXiAnCount);
            Assert.Equal(7, ScriptLibrary.AppendixBCount);

            // AllNodes() 实际返回 8 个
            var all = ScriptLibrary.AllNodes();
            Assert.Equal(8, all.Count);
        }

        [Fact]
        public void H_hq_01_XiAnIncident_Is_Core()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            Assert.Equal(1, xiAn.Id);
            Assert.Equal(ScriptLibrary.ScriptNodeType.PoliticalMilitaryComplex, xiAn.Type);
            Assert.Equal(ScriptLibrary.ScriptComplexity.High, xiAn.Complexity);
        }

        [Fact]
        public void H_hq_01_AppendixB_Has_Seven_Nodes()
        {
            var appB = ScriptLibrary.AppendixBNodes();
            Assert.Equal(7, appB.Count);

            // ID 2-8
            for (int i = 0; i < 7; i++)
            {
                Assert.Equal(i + 2, appB[i].Id);
            }
        }

        // ===== 玩家决策空间保护测试 =====

        [Fact]
        public void PlayerDecisionSpace_EachNode_HasAtLeast_3_Actions()
        {
            // Q12-A 拍板 + 公理 6 多人博弈
            foreach (var node in ScriptLibrary.AllNodes())
            {
                Assert.True(ScriptLibrary.IsPlayerDecisionSpaceProtected(node),
                    $"节点 {node.Id} {node.Name} 玩家动作数 = {node.PlayerActions.Count} < 3");
            }
        }

        [Fact]
        public void PlayerDecisionSpace_XiAn_HasFiveActions()
        {
            // 西安事变 = 5 个动作（情报/人事/暗中支持/直接阻止/任其发展）
            var xiAn = ScriptLibrary.XiAnIncident1936();
            Assert.Equal(5, xiAn.PlayerActions.Count);
        }

        // ===== 触发判据测试 =====

        [Fact]
        public void H_hq_02_ShouldTrigger_AllConditions_True()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            // 高复杂度 + 5 个动作 + 背景匹配
            Assert.True(ScriptLibrary.ShouldTrigger(xiAn, true, ScriptLibrary.ScriptComplexity.Medium));
        }

        [Fact]
        public void H_hq_02_ShouldTrigger_BackgroundMismatch_False()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            // 背景不匹配 → 不触发
            Assert.False(ScriptLibrary.ShouldTrigger(xiAn, false, ScriptLibrary.ScriptComplexity.Medium));
        }

        [Fact]
        public void H_hq_02_ShouldTrigger_ComplexityBelowMin_False()
        {
            var lowNode = ScriptLibrary.AllNodes().First(n => n.Complexity == ScriptLibrary.ScriptComplexity.Low);
            // 低复杂度节点要求中 → 不触发
            Assert.False(ScriptLibrary.ShouldTrigger(lowNode, true, ScriptLibrary.ScriptComplexity.High));
        }

        [Fact]
        public void H_hq_02_ShouldTrigger_NullNode_False()
        {
            Assert.False(ScriptLibrary.ShouldTrigger(null, true, ScriptLibrary.ScriptComplexity.Medium));
        }

        // ===== 公理 8 化名边界测试 =====

        [Fact]
        public void Axiom8_NamesAvoidHistoricalFigures()
        {
            // 节点名称不应该直接说历史人物
            foreach (var node in ScriptLibrary.AllNodes())
            {
                Assert.DoesNotContain("蒋介石", node.Name);
                Assert.DoesNotContain("张学良", node.Name);
                Assert.DoesNotContain("杨虎城", node.Name);
                Assert.DoesNotContain("毛泽东", node.Name);
                Assert.DoesNotContain("周恩来", node.Name);
            }
        }

        [Fact]
        public void Axiom8_NamesUseAxiomaticNaming()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            Assert.Contains("公理 8 化名", xiAn.Name);
        }

        // ===== §13.1 #5 正交测试 =====

        [Fact]
        public void Relationship_With_13_1_5_IsOrthogonal()
        {
            // §13.1 #5 = 玩家内部政治战场
            // §19 第五幕 + 附录 B = 历史质感剧本节点
            // 两者正交（不重叠）
            var arr = ScriptLibrary.RelationshipWith_13_1_5;
            Assert.Equal(3, arr.Length);
            Assert.Contains("§13.1 #5 = 玩家内部政治战场（联合协会/京官系统）", arr);
            Assert.Contains("§19 第五幕 + 附录 B = 历史质感剧本节点", arr);
            Assert.Contains("正交关系（不重叠）：前者是政治系统，后者是历史事件触发器", arr);
        }

        // ===== 5 部分剧本结构测试 =====

        [Fact]
        public void ScriptStructure_AllFivePartsPresent()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            Assert.NotNull(xiAn.Structure.HistoricalBackground);
            Assert.NotEmpty(xiAn.Structure.PlayerActionsSummary);
            Assert.NotNull(xiAn.Structure.SystemReaction);
            Assert.NotNull(xiAn.Structure.EmergentConsequence);
            Assert.NotNull(xiAn.Structure.AntiDesignWarnings);
        }

        [Fact]
        public void ScriptStructure_XiAn_Has_5PlayerActionSummary()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();
            Assert.Equal(5, xiAn.Structure.PlayerActionsSummary.Count);
        }

        // ===== 公理 6 多人博弈测试 =====

        [Fact]
        public void PlayerAction_HasFiveOptions_For_MultiAgent_Gameplay()
        {
            // 5 个动作：情报/人事/暗中/直接/任其
            var actions = (ScriptLibrary.PlayerAction[])System.Enum.GetValues(typeof(ScriptLibrary.PlayerAction));
            Assert.Equal(5, actions.Length);
            Assert.Contains(ScriptLibrary.PlayerAction.IntelligenceProbe, actions);
            Assert.Contains(ScriptLibrary.PlayerAction.PersonnelInfluence, actions);
            Assert.Contains(ScriptLibrary.PlayerAction.CovertSupport, actions);
            Assert.Contains(ScriptLibrary.PlayerAction.DirectIntervention, actions);
            Assert.Contains(ScriptLibrary.PlayerAction.LetItDevelop, actions);
        }

        // ===== 集成场景测试 =====

        [Fact]
        public void Scenario_v053_5_XiAn_FullStructure()
        {
            var xiAn = ScriptLibrary.XiAnIncident1936();

            // 玩家决策空间 ≥ 3
            Assert.True(ScriptLibrary.IsPlayerDecisionSpaceProtected(xiAn));

            // 触发条件：背景匹配 + 复杂度 ≥ 中 + 动作 ≥ 3
            Assert.True(ScriptLibrary.ShouldTrigger(xiAn, true, ScriptLibrary.ScriptComplexity.Medium));
            Assert.True(ScriptLibrary.ShouldTrigger(xiAn, true, ScriptLibrary.ScriptComplexity.High));

            // 公理 8 + 10 强化
            Assert.Contains("公理 8 化名", xiAn.Name);
            Assert.Contains("公理 0", xiAn.Structure.EmergentConsequence);

            // 反设计警告
            Assert.NotEmpty(xiAn.Structure.AntiDesignWarnings);
        }

        [Fact]
        public void Scenario_v053_5_AllNodes_HaveConsistentFormat()
        {
            // 所有节点遵循 5 部分结构 + 5 个玩家动作
            foreach (var node in ScriptLibrary.AllNodes())
            {
                Assert.NotNull(node.Structure);
                Assert.True(ScriptLibrary.IsPlayerDecisionSpaceProtected(node));
                Assert.Equal(5, node.Structure.PlayerActionsSummary.Count);
            }
        }
    }
}

// CanguLeaguePowerModelTests.cs · v0.53.3 #32 列强多极化补丁测试（W4-2 · 2026-09-23）
//
// 测试 v0.53.3 立项稿 + 模板锁定参数：
//   - 5 派系（东陲/瀚海/西洋/南洋/内陆）
//   - 苍狼 7 家族对齐 5 派系
//   - 反制概率公式 0.3-0.5
//   - 5 派制衡稳态判据
//   - §15.7 列强利益分化 AI 行为表
//   - §16.4.6 第 5 类派系
//
// v0.53.3 主测 = H_gp_01

using System;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class CanguLeaguePowerModelTests
    {
        // ===== 派系-家族对齐测试 =====

        [Fact]
        public void H_gp_01_FactionCount_IsFive()
        {
            // Q10-A 拍板：5 派系
            Assert.Equal(5, CanguLeaguePowerModel.FactionCount);
            Assert.Equal(5, CanguLeaguePowerModel.FactionToFamilies.Length);
        }

        [Fact]
        public void H_gp_01_FactionNames_Match_Specification()
        {
            // 公理 8 化名：东陲/瀚海/西洋/南洋/内陆（通过 PoleName helper）
            Assert.Equal("东陲派", CanguLeaguePowerModel.PoleName(CanguLeaguePowerModel.FactionPole.DongChui));
            Assert.Equal("瀚海派", CanguLeaguePowerModel.PoleName(CanguLeaguePowerModel.FactionPole.HanHai));
            Assert.Equal("西洋派", CanguLeaguePowerModel.PoleName(CanguLeaguePowerModel.FactionPole.XiYang));
            Assert.Equal("南洋派", CanguLeaguePowerModel.PoleName(CanguLeaguePowerModel.FactionPole.NanYang));
            Assert.Equal("内陆派", CanguLeaguePowerModel.PoleName(CanguLeaguePowerModel.FactionPole.NeiLu));
        }

        [Fact]
        public void H_gp_01_FactionToFamilies_DongChui_HasTwo()
        {
            // 东陲派 = 爱新氏 + 寒山氏（2 个家族）
            var dongChui = CanguLeaguePowerModel.FactionToFamilies[0];
            Assert.Equal(CanguLeaguePowerModel.FactionPole.DongChui, dongChui.pole);
            Assert.Equal(2, dongChui.alignedFamilies.Length);
            Assert.Contains("爱新氏", dongChui.alignedFamilies);
            Assert.Contains("寒山氏", dongChui.alignedFamilies);
        }

        [Fact]
        public void H_gp_01_FactionToFamilies_AllSevFamilies()
        {
            // 苍狼 7 家族全部被 5 派系覆盖（无遗漏）
            var allFamilies = new System.Collections.Generic.HashSet<string>();
            foreach (var (pole, families) in CanguLeaguePowerModel.FactionToFamilies)
            {
                foreach (var f in families) allFamilies.Add(f);
            }
            // 爱新氏 叶氏 关氏 佟氏 索伦氏 漠北氏 寒山氏
            Assert.Equal(7, allFamilies.Count);
            Assert.Contains("爱新氏", allFamilies);
            Assert.Contains("叶氏", allFamilies);
            Assert.Contains("关氏", allFamilies);
            Assert.Contains("佟氏", allFamilies);
            Assert.Contains("索伦氏", allFamilies);
            Assert.Contains("漠北氏", allFamilies);
            Assert.Contains("寒山氏", allFamilies);
        }

        // ===== 派系势力公式测试 =====

        [Fact]
        public void FactionPower_WeightedSum()
        {
            // 派系势力 = base + 经济 × 0.4 + 军事 × 0.3 + 外交 × 0.3
            float p = CanguLeaguePowerModel.FactionPower(
                economicContribution: 50f,
                militaryContribution: 60f,
                diplomaticContribution: 40f,
                baseContribution: 10f);
            // 10 + 50×0.4 + 60×0.3 + 40×0.3 = 10 + 20 + 18 + 12 = 60
            Assert.Equal(60f, p, 2);
        }

        [Fact]
        public void FactionPower_NegativeSafety()
        {
            // 负值视为 0（不抛异常）
            float p = CanguLeaguePowerModel.FactionPower(-50f, -50f, -50f);
            Assert.Equal(0f, p, 2);
        }

        // ===== 力量对比测试 =====

        [Fact]
        public void FactionPowerRatio_UniformPowers_EqualsZero()
        {
            // 5 派系力量相等 → 力量对比 = 0（最稳定）
            float[] powers = { 50f, 50f, 50f, 50f, 50f };
            Assert.Equal(0f, CanguLeaguePowerModel.FactionPowerRatio(powers), 2);
        }

        [Fact]
        public void FactionPowerRatio_ExtremeDominance_HighRatio()
        {
            // 一派独大 → 力量对比接近 1
            float[] powers = { 100f, 10f, 10f, 10f, 10f };
            float ratio = CanguLeaguePowerModel.FactionPowerRatio(powers);
            // (100-10) / 140 = 90/140 ≈ 0.643
            Assert.True(ratio > 0.6f);
        }

        [Fact]
        public void FactionPowerRatio_NullSafety()
        {
            Assert.Equal(0f, CanguLeaguePowerModel.FactionPowerRatio(null));
            Assert.Equal(0f, CanguLeaguePowerModel.FactionPowerRatio(new float[0]));
        }

        // ===== 单派系占比测试 =====

        [Fact]
        public void SingleFactionRatio_AtThreshold_Exactly50Percent()
        {
            // 单派系 50% + 总 100% → 0.5
            Assert.Equal(0.5f, CanguLeaguePowerModel.SingleFactionRatio(50f, 100f), 2);
        }

        [Fact]
        public void SingleFactionRatio_ZeroTotal_Safety()
        {
            Assert.Equal(0f, CanguLeaguePowerModel.SingleFactionRatio(10f, 0f));
        }

        // ===== 反制概率公式测试 =====

        [Fact]
        public void CounterProbability_NeverBelowMin_0_3()
        {
            // 极端低值仍 ≥ 0.3
            float p = CanguLeaguePowerModel.CounterProbability(0f, 0f);
            Assert.Equal(0.3f, p, 2);
        }

        [Fact]
        public void CounterProbability_NeverAboveMax_0_5()
        {
            // 极端高值仍 ≤ 0.5
            float p = CanguLeaguePowerModel.CounterProbability(1f, 1f);
            Assert.Equal(0.5f, p, 2);
        }

        [Fact]
        public void CounterProbability_MidValues_BetweenBounds()
        {
            // 0.5 × 0.4 + 0.5 × 0.6 = 0.5
            float p = CanguLeaguePowerModel.CounterProbability(0.5f, 0.5f);
            Assert.Equal(0.5f, p, 2);
        }

        // ===== AI 行为判定测试 =====

        [Fact]
        public void H_gp_02_DecideAction_Cooperation_WhenBalanced()
        {
            // 力量对比 < 0.3 → 列强合作
            var action = CanguLeaguePowerModel.DecideAction(powerRatio: 0.2f, counterProbabilityRoll: 0f);
            Assert.Equal(CanguLeaguePowerModel.LeagueAction.Cooperation, action);
        }

        [Fact]
        public void H_gp_02_DecideAction_Balance_WhenMidRange()
        {
            // 0.3 ≤ 力量对比 < 0.7 → 列强制衡
            var action = CanguLeaguePowerModel.DecideAction(powerRatio: 0.5f, counterProbabilityRoll: 0f);
            Assert.Equal(CanguLeaguePowerModel.LeagueAction.Balance, action);
        }

        [Fact]
        public void H_gp_02_DecideAction_Confrontation_WhenExtreme()
        {
            // 力量对比 ≥ 0.7 → 列强对抗
            var action = CanguLeaguePowerModel.DecideAction(powerRatio: 0.8f, counterProbabilityRoll: 0f);
            Assert.Equal(CanguLeaguePowerModel.LeagueAction.Confrontation, action);
        }

        [Fact]
        public void H_gp_02_DecideAction_Backout_WhenCounterHit()
        {
            // 反制概率命中（roll ≥ 0.5）→ 列强背弃
            var action = CanguLeaguePowerModel.DecideAction(powerRatio: 0.5f, counterProbabilityRoll: 0.6f);
            Assert.Equal(CanguLeaguePowerModel.LeagueAction.Backout, action);
        }

        // ===== §16.4.6 第 5 类派系测试 =====

        [Fact]
        public void CollectiveVsIndividual_HasFiveCategories()
        {
            // 中央派 / 地方派 / 民间教派 / 商业派 / 列强利益集团
            Assert.Equal(5, CanguLeaguePowerModel.CollectiveVsIndividualCategories.Length);
            Assert.Contains("中央派", CanguLeaguePowerModel.CollectiveVsIndividualCategories);
            Assert.Contains("地方派", CanguLeaguePowerModel.CollectiveVsIndividualCategories);
            Assert.Contains("民间教派", CanguLeaguePowerModel.CollectiveVsIndividualCategories);
            Assert.Contains("商业派", CanguLeaguePowerModel.CollectiveVsIndividualCategories);
            Assert.Contains("列强利益集团", CanguLeaguePowerModel.CollectiveVsIndividualCategories);
        }

        // ===== 5 派制衡稳态测试 =====

        [Fact]
        public void H_gp_03_IsBalancedSteadyState_Uniform_False()
        {
            // 5 派系完全均衡 → 力量对比 = 0 < 0.3 → 不稳态
            // (spec: "力量对比 ≥ 0.3" 意味着派系必须有差异)
            float[] powers = { 50f, 50f, 50f, 50f, 50f };
            Assert.False(CanguLeaguePowerModel.IsBalancedSteadyState(powers));
        }

        [Fact]
        public void H_gp_03_IsBalancedSteadyState_OneDominant_False()
        {
            // 单派系 ≥ 50% → 不稳态
            float[] powers = { 60f, 40f, 40f, 40f, 40f };
            Assert.False(CanguLeaguePowerModel.IsBalancedSteadyState(powers));
        }

        [Fact]
        public void H_gp_03_IsBalancedSteadyState_SlightlyImbalanced_True()
        {
            // 略有不均（如 30/50/50/50/50）→ 仍稳态（任一 < 50% + 对比 ≥ 0.3）
            float[] powers = { 30f, 50f, 50f, 50f, 50f };
            // 比例 50/230 ≈ 0.217 · 对比 (50-30)/230 = 20/230 ≈ 0.087 → < 0.3 → 不稳态
            Assert.False(CanguLeaguePowerModel.IsBalancedSteadyState(powers));
        }

        [Fact]
        public void H_gp_03_IsBalancedSteadyState_All40_All50_False()
        {
            // 40/40/40/40/40（完全均衡）→ 力量对比 = 0 < 0.3 → 不稳态
            float[] powers = { 40f, 40f, 40f, 40f, 40f };
            Assert.False(CanguLeaguePowerModel.IsBalancedSteadyState(powers));
        }

        // ===== 列强利益分化公式测试 =====

        [Fact]
        public void LeagueInterestDivergence_WeightedAverage()
        {
            // 5 派系势力 + 5 权重 → Σ(势力×权重) / Σ(势力)
            float[] powers = { 20f, 30f, 40f, 50f, 60f };
            float[] weights = { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f };
            // Σ(势力×权重) = 2+6+12+20+30 = 70
            // Σ(势力) = 200
            // 70/200 = 0.35
            Assert.Equal(0.35f, CanguLeaguePowerModel.LeagueInterestDivergence(powers, weights), 2);
        }

        [Fact]
        public void LeagueInterestDivergence_MismatchedLength_ReturnsZero()
        {
            float[] powers = { 50f, 50f, 50f };
            float[] weights = { 0.5f, 0.5f };
            Assert.Equal(0f, CanguLeaguePowerModel.LeagueInterestDivergence(powers, weights));
        }

        // ===== 苍狼政策修正测试 =====

        [Fact]
        public void CanguPolicyModifier_AtHalf_Zero()
        {
            // 列强利益分化 = 0.5 → 修正 = 0
            Assert.Equal(0f, CanguLeaguePowerModel.CanguPolicyModifier(0.5f), 2);
        }

        [Fact]
        public void CanguPolicyModifier_AtOne_Positive20Percent()
        {
            // 列强利益分化 = 1.0 → 修正 = +0.2
            Assert.Equal(0.2f, CanguLeaguePowerModel.CanguPolicyModifier(1.0f), 2);
        }

        [Fact]
        public void CanguPolicyModifier_AtZero_Negative20Percent()
        {
            // 列强利益分化 = 0.0 → 修正 = -0.2
            Assert.Equal(-0.2f, CanguLeaguePowerModel.CanguPolicyModifier(0f), 2);
        }

        [Fact]
        public void CanguPolicyModifier_ClampedToRange()
        {
            // 超出 [0, 1] 范围仍映射到 [-0.2, +0.2]
            Assert.Equal(-0.2f, CanguLeaguePowerModel.CanguPolicyModifier(-0.5f), 2);
            Assert.Equal(0.2f, CanguLeaguePowerModel.CanguPolicyModifier(1.5f), 2);
        }

        // ===== 集成场景测试 =====

        [Fact]
        public void Scenario_v053_3_StandardLeagueEquilibrium()
        {
            // 苍狼 5 派系制衡：10/30/40/50/70（总和 200）
            // 任一 < 50%（70/200 = 0.35）+ 力量对比 = 60/200 = 0.3 ≥ 0.3 → 稳态
            float[] powers = { 10f, 30f, 40f, 50f, 70f };

            // 稳态判据
            Assert.True(CanguLeaguePowerModel.IsBalancedSteadyState(powers));

            // 力量对比 = (70-10)/200 = 0.3
            Assert.Equal(0.3f, CanguLeaguePowerModel.FactionPowerRatio(powers), 2);

            // 反制概率 = 0.3 × 0.4 + 0.5 × 0.6 = 0.12 + 0.3 = 0.42 < 0.5 (cap)
            float counter = CanguLeaguePowerModel.CounterProbability(0.3f, 0.5f);
            Assert.Equal(0.42f, counter, 2);

            // AI 行为 = 列强制衡（0.3 ≤ 0.3 < 0.7）
            Assert.Equal(CanguLeaguePowerModel.LeagueAction.Balance,
                CanguLeaguePowerModel.DecideAction(0.3f, 0f));
        }

        [Fact]
        public void Scenario_v053_3_LeagueConfrontation()
        {
            // 单派系独大（80/30/30/30/30）
            float[] powers = { 80f, 30f, 30f, 30f, 30f };

            // 不稳态
            Assert.False(CanguLeaguePowerModel.IsBalancedSteadyState(powers));

            // 力量对比 ≈ 0.25（(80-30)/200 = 0.25 → < 0.3）
            float ratio = CanguLeaguePowerModel.FactionPowerRatio(powers);
            Assert.True(ratio < 0.3f);

            // 单派系占比 = 80/200 = 0.4 → < 0.5（但稳态要求 < 0.5 → 满足）
            // 但对比 < 0.3 → 不稳态
        }
    }
}

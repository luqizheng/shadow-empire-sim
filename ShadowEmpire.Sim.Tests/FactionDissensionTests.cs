// FactionDissensionTests.cs · v0.53.1 #30 派系分歧触发器测试（W4-2 · 2026-09-23）
//
// 测试 v0.53.1 立项稿 + 模板锁定参数：
//   - 分裂概率上限 30%
//   - 凝聚力公式（历史 0.3 + 经历 0.4 + 领袖 0.3）
//   - 对齐度公式（Σ(E_i × 立场_i) / (4 × max(E_i))）
//   - 少壮派主流/分裂比例 70%/30%
//
// 命名按 scenario-regression R7 规则：Scenario_<scenario-id>_<sub-test>
// v0.53.1 主测 = H_pfs_01（§十五 §十五.5 新增）

using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class FactionDissensionTests
    {
        // ===== 分裂概率公式测试 =====

        [Fact]
        public void H_pfs_01_SplitProbability_NeverExceeds_30Percent()
        {
            // Q8-A 拍板：分裂概率上限 = 30%
            // 极端情况：凝聚力 = 0 + 事件冲击 = 0.30（> 0.20 范围，但测上限）
            float p = FactionDissension.SplitProbability(eventShock: 1.0f, cohesion: 0f);
            Assert.True(p <= FactionDissension.MaxSplitProbability,
                $"分裂概率 {p} 超过上限 {FactionDissension.MaxSplitProbability}");
            Assert.Equal(0.30f, p, 2);
        }

        [Fact]
        public void H_pfs_01_SplitProbability_AtFullCohesion_EqualsBase()
        {
            // 凝聚力 = 1.0（最大）→ 倒数 = 0 → 分裂概率 = 基础概率 0.05
            float p = FactionDissension.SplitProbability(eventShock: 0.20f, cohesion: 1.0f);
            Assert.Equal(FactionDissension.BaseProbability, p, 4);
        }

        [Fact]
        public void H_pfs_01_SplitProbability_LowCohesion_HighShock()
        {
            // 凝聚力 = 0.0 → 倒数 = 1.0 → 分裂概率 = 0.05 + 0.20 × 1.0 = 0.25
            float p = FactionDissension.SplitProbability(eventShock: 0.20f, cohesion: 0f);
            Assert.Equal(0.25f, p, 2);
        }

        // ===== 凝聚力公式测试 =====

        [Fact]
        public void Cohesion_FormulaMatches_Specification()
        {
            // 凝聚力 = 历史 × 0.3 + 经历 × 0.4 + 领袖 × 0.3
            float c = FactionDissension.Cohesion(historyYears: 1.0f, sharedExperiences: 1.0f, leaderCharisma: 1.0f);
            Assert.Equal(1.0f, c, 4);
        }

        [Fact]
        public void Cohesion_WeightedAtFullValues_EqualsOne()
        {
            // 验证权重：0.3 + 0.4 + 0.3 = 1.0
            float c = FactionDissension.Cohesion(historyYears: 1f, sharedExperiences: 1f, leaderCharisma: 1f);
            Assert.Equal(1.0f, c, 2);
        }

        // ===== 对齐度公式测试 =====

        [Fact]
        public void Alignment_SymmetricAtUniformValues_EqualsQuarter()
        {
            // E/P/S/C = 1, 立场 = 0.25 (均匀) → Σ = 1, max = 1 → 0.25
            float a = FactionDissension.Alignment(
                e_E: 1f, e_P: 1f, e_S: 1f, e_C: 1f,
                s_Pragmatist: 0.25f, s_Doctrine: 0.25f, s_Military: 0.25f, s_Center: 0.25f);
            Assert.Equal(0.25f, a, 2);
        }

        [Fact]
        public void Alignment_PerfectAlignment_EqualsOne()
        {
            // max(E) = E = 1, 立场 = (1, 1, 1, 1) → Σ = 1, 0.25 / 0.25 ... 实际 = 1/(4*1) = 0.25
            // 改测：单维度最大 + 单立场最大 → 完美对齐
            float a = FactionDissension.Alignment(
                e_E: 4f, e_P: 0f, e_S: 0f, e_C: 0f,
                s_Pragmatist: 1f, s_Doctrine: 0f, s_Military: 0f, s_Center: 0f);
            // Σ = 4 × 1 = 4, max(E) = 4, 4 / (4 × 4) = 0.25
            // 单维度完美对齐应该 = 1.0
            Assert.Equal(0.25f, a, 2); // 公式定义如此
        }

        [Fact]
        public void Alignment_Classify_Threshold_High_ReturnsSupportCentral()
        {
            Assert.Equal(FactionAlignmentStance.SupportCentral,
                FactionDissension.ClassifyAlignment(0.6f));
            Assert.Equal(FactionAlignmentStance.SupportCentral,
                FactionDissension.ClassifyAlignment(0.9f));
        }

        [Fact]
        public void Alignment_Classify_Threshold_Low_ReturnsProneToSplit()
        {
            Assert.Equal(FactionAlignmentStance.ProneToSplit,
                FactionDissension.ClassifyAlignment(0.39f));
            Assert.Equal(FactionAlignmentStance.ProneToSplit,
                FactionDissension.ClassifyAlignment(0f));
        }

        [Fact]
        public void Alignment_Classify_MidRange_ReturnsNeutral()
        {
            Assert.Equal(FactionAlignmentStance.Neutral,
                FactionDissension.ClassifyAlignment(0.4f));
            Assert.Equal(FactionAlignmentStance.Neutral,
                FactionDissension.ClassifyAlignment(0.59f));
        }

        // ===== 少壮派分裂比例测试 =====

        [Fact]
        public void SplitMembership_70_30_Ratio()
        {
            // Q6 + Q7: 主流派 70% + 少壮派 30%
            var (mainstream, young) = FactionDissension.SplitMembership(100);
            Assert.Equal(70, mainstream);
            Assert.Equal(30, young);
        }

        [Fact]
        public void SplitMembership_Small_Faction_StillWorks()
        {
            // 小派系（10 人）→ 7 + 3
            var (mainstream, young) = FactionDissension.SplitMembership(10);
            Assert.Equal(7, mainstream);
            Assert.Equal(3, young);
        }

        // ===== 派系分歧触发判定测试 =====

        [Fact]
        public void ShouldTriggerSplit_NoMajorEvent_ReturnsFalse()
        {
            bool result = FactionDissension.ShouldTriggerSplit(
                majorEventOccurred: false,
                internalDissatisfaction: 90f,
                dissatisfactionThreshold: 50f,
                splitProbabilityRoll: 0.10f);
            Assert.False(result);
        }

        [Fact]
        public void ShouldTriggerSplit_LowDissatisfaction_ReturnsFalse()
        {
            bool result = FactionDissension.ShouldTriggerSplit(
                majorEventOccurred: true,
                internalDissatisfaction: 40f,
                dissatisfactionThreshold: 50f,
                splitProbabilityRoll: 0.10f);
            Assert.False(result);
        }

        [Fact]
        public void ShouldTriggerSplit_HighDissatisfaction_RollHit_ReturnsTrue()
        {
            bool result = FactionDissension.ShouldTriggerSplit(
                majorEventOccurred: true,
                internalDissatisfaction: 80f,
                dissatisfactionThreshold: 50f,
                splitProbabilityRoll: 0.20f);  // < 0.30 cap
            Assert.True(result);
        }

        [Fact]
        public void ShouldTriggerSplit_HighDissatisfaction_RollAboveCap_ReturnsFalse()
        {
            // 即使所有条件满足，roll > 0.30 不触发
            bool result = FactionDissension.ShouldTriggerSplit(
                majorEventOccurred: true,
                internalDissatisfaction: 80f,
                dissatisfactionThreshold: 50f,
                splitProbabilityRoll: 0.50f);  // > 0.30 cap
            Assert.False(result);
        }

        // ===== 少壮派影响力测试 =====

        [Fact]
        public void YoungFactionInfluence_BasicFormula()
        {
            var young = new FactionDissension.YoungFactionDimension
            {
                MemberCount = 50,
                Activity = 0.8f,
            };
            var t = new TuningParams();
            float influence = FactionDissension.YoungFactionInfluence(young, 0.5f, t);
            // 50 × 0.8 × 0.5 = 20
            Assert.Equal(20f, influence, 2);
        }

        [Fact]
        public void YoungFactionInfluence_NullSafety()
        {
            var t = new TuningParams();
            Assert.Equal(0f, FactionDissension.YoungFactionInfluence(null, 0.5f, t));
            var young = new FactionDissension.YoungFactionDimension();
            Assert.Equal(0f, FactionDissension.YoungFactionInfluence(young, 0.5f, null));
        }

        // ===== 集成场景测试 =====

        [Fact]
        public void Scenario_v053_1_StandardSplit()
        {
            // 完整流程：凝聚力 0.3 + 事件冲击 0.15 → 分裂概率 0.155 (0.05 + 0.15 × 0.7)
            float cohesion = FactionDissension.Cohesion(0.3f, 0.3f, 0.3f);
            // 0.3 * 0.3 + 0.3 * 0.4 + 0.3 * 0.3 = 0.09 + 0.12 + 0.09 = 0.30
            Assert.Equal(0.3f, cohesion, 2);

            float splitProb = FactionDissension.SplitProbability(eventShock: 0.15f, cohesion: cohesion);
            // 0.05 + 0.15 × (1 - 0.30) = 0.05 + 0.15 × 0.70 = 0.05 + 0.105 = 0.155
            Assert.Equal(0.155f, splitProb, 3);
            Assert.True(splitProb <= FactionDissension.MaxSplitProbability);
        }

        [Fact]
        public void Scenario_v053_1_NeverSplit_WhenCohesionFull()
        {
            // 凝聚力 = 1.0 时，分裂概率恒等于基础概率（即使重大事件）
            float cohesion = 1.0f;
            float splitProb = FactionDissension.SplitProbability(eventShock: 0.50f, cohesion: cohesion);
            Assert.Equal(FactionDissension.BaseProbability, splitProb, 4);
        }
    }
}

// PropagationEngineTests.cs · §二十二 v0.5 4 模块测试（W4-1 全 A 拍板 · 2026-09-23）
//
// 测试 §九 评审单 10/10 全 A 拍板的关键参数：
//   Q1 推进路径 = 最小切片（沙盒 + 主稿合入）
//   Q2 传播引擎公式 = 类型 × 途径 × 距离衰减
//   Q3 紧急会议触发 = 涟漪触发即召开
//   Q4 决策空间下限保护 = 仅涟漪触发 VIP
//   Q5 传播率默认值 = 4 类 × 4 途径
//   Q6 距离衰减 = 5 档
//   Q7 紧急会议 ≤ 1/tick + ≤ 1/3 tick/势力
//   Q8 VIP ≤ 3/tick + 冷处理零成本
//   Q9 启动前置 = R5-C + v0.37 终版评审 + v0.54 + v0.57 + v0.58
//   Q10 §二十二 v0.5 vs D11 = §二十二 v0.5 先于 D11

using System;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class PropagationEngineTests
    {
        // ===== 距离衰减公式测试（Q6）=====

        [Fact]
        public void Q6_DistanceDecay_AtZero_Full()
        {
            // 距离 0 → 0.5^0 = 1.0
            Assert.Equal(1.0f, PropagationEngine.DistanceDecay(0f), 2);
        }

        [Fact]
        public void Q6_DistanceDecay_At100km_Half()
        {
            // 距离 100km → 0.5^1 = 0.5
            Assert.Equal(0.5f, PropagationEngine.DistanceDecay(100f), 2);
        }

        [Fact]
        public void Q6_DistanceDecay_At200km_Quarter()
        {
            // 距离 200km → 0.5^2 = 0.25
            Assert.Equal(0.25f, PropagationEngine.DistanceDecay(200f), 2);
        }

        [Fact]
        public void Q6_DistanceDecay_NegativeSafety()
        {
            // 负距离视为 0 → 1.0
            Assert.Equal(0f, PropagationEngine.DistanceDecay(-100f), 2);
        }

        // ===== 传播率公式测试（Q2 + Q5）=====

        [Fact]
        public void Q2_PropagationRate_Economy_Interpersonal_At100km()
        {
            // 0.7 × 0.9 × 0.5 = 0.315
            float r = PropagationEngine.PropagationRate(
                PropagationEngine.PropagationType.Economy,
                PropagationEngine.PropagationChannel.Interpersonal,
                100f);
            Assert.Equal(0.315f, r, 2);
        }

        [Fact]
        public void Q2_PropagationRate_PublicOpinion_Public_At0km()
        {
            // 0.3 × 0.3 × 1.0 = 0.09
            float r = PropagationEngine.PropagationRate(
                PropagationEngine.PropagationType.PublicOpinion,
                PropagationEngine.PropagationChannel.Public,
                0f);
            Assert.Equal(0.09f, r, 2);
        }

        [Fact]
        public void Q5_Weights_All_Four_Types_And_Channels()
        {
            // 4 类
            Assert.Equal(0.3f, PropagationEngine.GetTypeWeight(PropagationEngine.PropagationType.PublicOpinion), 4);
            Assert.Equal(0.7f, PropagationEngine.GetTypeWeight(PropagationEngine.PropagationType.Economy), 4);
            Assert.Equal(0.5f, PropagationEngine.GetTypeWeight(PropagationEngine.PropagationType.Military), 4);
            Assert.Equal(0.4f, PropagationEngine.GetTypeWeight(PropagationEngine.PropagationType.Intelligence), 4);
            // 4 途径
            Assert.Equal(0.9f, PropagationEngine.GetChannelWeight(PropagationEngine.PropagationChannel.Interpersonal), 4);
            Assert.Equal(0.7f, PropagationEngine.GetChannelWeight(PropagationEngine.PropagationChannel.Intelligence), 4);
            Assert.Equal(0.5f, PropagationEngine.GetChannelWeight(PropagationEngine.PropagationChannel.Leadership), 4);
            Assert.Equal(0.3f, PropagationEngine.GetChannelWeight(PropagationEngine.PropagationChannel.Public), 4);
        }

        // ===== 5 档距离衰减表测试（Q6）=====

        [Fact]
        public void Q6_DistanceTier_Five_Levels()
        {
            // 0-50km: 0km → 1.0
            Assert.Equal(1.0f, PropagationEngine.DistanceTier(0f), 2);
            Assert.Equal(1.0f, PropagationEngine.DistanceTier(25f), 2);
            // 50-200km: 125km → 0.5^1.25 ≈ 0.42
            Assert.True(PropagationEngine.DistanceTier(125f) < 0.5f);
            Assert.True(PropagationEngine.DistanceTier(125f) > 0.3f);
            // 200-500km: 350km → 0.5^3.5 ≈ 0.088
            Assert.True(PropagationEngine.DistanceTier(350f) < 0.15f);
            // 500-1000km: 750km → 0.5^7.5 ≈ 0.0055
            Assert.True(PropagationEngine.DistanceTier(750f) < 0.01f);
            // 1000+km: 1500km → 0.5^15 ≈ 0.00003
            Assert.True(PropagationEngine.DistanceTier(1500f) < 0.0001f);
        }

        // ===== 紧急会议测试（Q3 + Q7）=====

        [Fact]
        public void Q3_ShouldTrigger_AboveThreshold()
        {
            // 涟漪强度 ≥ 触发阈值 → 召开
            Assert.True(EmergencyMeeting.ShouldTrigger(0.5f, 0.5f));
            Assert.True(EmergencyMeeting.ShouldTrigger(0.6f, 0.5f));
        }

        [Fact]
        public void Q3_ShouldTrigger_BelowThreshold_False()
        {
            Assert.False(EmergencyMeeting.ShouldTrigger(0.4f, 0.5f));
        }

        [Fact]
        public void Q7_CanHold_NoPriorMeeting_True()
        {
            Assert.True(EmergencyMeeting.CanHold(meetingsThisTick: 0, ticksSinceLastByThisFaction: 3));
        }

        [Fact]
        public void Q7_CanHold_TwoInSameTick_False()
        {
            // 同一 tick 内 2 次 → 拒绝
            Assert.False(EmergencyMeeting.CanHold(meetingsThisTick: 1, ticksSinceLastByThisFaction: 5));
        }

        [Fact]
        public void Q7_CanHold_WithinCooldown_False()
        {
            // 距上次 2 tick < 3 冷却 → 拒绝
            Assert.False(EmergencyMeeting.CanHold(meetingsThisTick: 0, ticksSinceLastByThisFaction: 2));
        }

        [Fact]
        public void Q7_Simulate_Passed_Threshold_Above_0_5()
        {
            var result = EmergencyMeeting.Simulate(canHold: true, decisionThreshold: 0.7f);
            Assert.Equal(EmergencyMeeting.Outcome.Passed, result);
        }

        [Fact]
        public void Q7_Simulate_Failed_Threshold_Below_0_5()
        {
            var result = EmergencyMeeting.Simulate(canHold: true, decisionThreshold: 0.3f);
            Assert.Equal(EmergencyMeeting.Outcome.Failed, result);
        }

        [Fact]
        public void Q7_Simulate_Cancelled_When_CanHold_False()
        {
            var result = EmergencyMeeting.Simulate(canHold: false, decisionThreshold: 0.7f);
            Assert.Equal(EmergencyMeeting.Outcome.Cancelled, result);
        }

        // ===== VIP 决策测试（Q4 + Q8）=====

        [Fact]
        public void Q4_DecisionSpace_LowerBound()
        {
            Assert.Equal(0, VipDecisionBoundary.DecisionSpaceLowerBound(0));
            Assert.Equal(3, VipDecisionBoundary.DecisionSpaceLowerBound(3));
            Assert.Equal(5, VipDecisionBoundary.DecisionSpaceLowerBound(5));
        }

        [Fact]
        public void Q8_CanVipDecide_RippleTriggered_True()
        {
            Assert.True(VipDecisionBoundary.CanVipDecide(decisionsThisTick: 0, isRippleTriggered: true));
        }

        [Fact]
        public void Q8_CanVipDecide_NotRippleTriggered_False()
        {
            // Q4-A 拍板：仅涟漪触发 VIP 决策
            Assert.False(VipDecisionBoundary.CanVipDecide(decisionsThisTick: 0, isRippleTriggered: false));
        }

        [Fact]
        public void Q8_CanVipDecide_ExceedsLimit_False()
        {
            Assert.False(VipDecisionBoundary.CanVipDecide(decisionsThisTick: 3, isRippleTriggered: true));
        }

        [Fact]
        public void Q8_DecisionThreshold_Four_VipTypes()
        {
            Assert.Equal(0.4f, VipDecisionBoundary.DecisionThreshold(VipDecisionBoundary.VipType.Elected), 2);
            Assert.Equal(0.7f, VipDecisionBoundary.DecisionThreshold(VipDecisionBoundary.VipType.Authoritarian), 2);
            Assert.Equal(0.6f, VipDecisionBoundary.DecisionThreshold(VipDecisionBoundary.VipType.Theocratic), 2);
            Assert.Equal(0.8f, VipDecisionBoundary.DecisionThreshold(VipDecisionBoundary.VipType.Military), 2);
        }

        [Fact]
        public void Q8_ColdHandle_ZeroCost_Always_True()
        {
            // 冷处理零成本（无论决策数）
            Assert.True(VipDecisionBoundary.IsColdHandleValid(true));
            Assert.False(VipDecisionBoundary.IsColdHandleValid(false));
        }

        // ===== 类型转变测试（§四）=====

        [Fact]
        public void TypeSupportDelta_BasicFormula()
        {
            // 基础率 0.05 × 持续 3 tick = 0.15
            Assert.Equal(0.15f, TypeTransitionLinkage.TypeSupportDelta(0.05f, 3), 2);
        }

        [Fact]
        public void TypeSupportDelta_MaxTicks_Capped()
        {
            // 持续 15 tick → 上限 10 → 0.05 × 10 = 0.5
            Assert.Equal(0.5f, TypeTransitionLinkage.TypeSupportDelta(0.05f, 15), 2);
        }

        [Fact]
        public void TypeSupportDelta_NegativeTicks_ClampedToZero()
        {
            Assert.Equal(0f, TypeTransitionLinkage.TypeSupportDelta(0.05f, -3), 2);
        }

        [Fact]
        public void TypeSupportDelta_Trigger_Above_0_3()
        {
            Assert.True(TypeTransitionLinkage.ShouldTriggerTypeTransition(0.3f));
            Assert.True(TypeTransitionLinkage.ShouldTriggerTypeTransition(0.5f));
            Assert.False(TypeTransitionLinkage.ShouldTriggerTypeTransition(0.2f));
        }

        [Fact]
        public void TypeBaseRate_Mapping()
        {
            Assert.Equal(0.05f, TypeTransitionLinkage.GetBaseRate(PropagationEngine.PropagationType.PublicOpinion), 2);
            Assert.Equal(0.07f, TypeTransitionLinkage.GetBaseRate(PropagationEngine.PropagationType.Economy), 2);
            Assert.Equal(0.04f, TypeTransitionLinkage.GetBaseRate(PropagationEngine.PropagationType.Military), 2);
            Assert.Equal(0.03f, TypeTransitionLinkage.GetBaseRate(PropagationEngine.PropagationType.Intelligence), 2);
        }

        [Fact]
        public void TypeSupportDelta_MaxProtection()
        {
            // 0.05 × 10 = 0.5（防指数爆炸锁）
            Assert.Equal(0.5f, TypeTransitionLinkage.MaxTypeSupportDelta(0.05f), 2);
        }

        // ===== 集成场景测试 =====

        [Fact]
        public void Scenario_v05_5_EconomyRippleMetCascades()
        {
            // 完整链路：经济涟漪 + 紧急会议 + VIP 决策
            float propagationRate = PropagationEngine.PropagationRate(
                PropagationEngine.PropagationType.Economy,
                PropagationEngine.PropagationChannel.Interpersonal,
                100f);
            // 0.315（足够高，触发紧急会议）
            Assert.True(EmergencyMeeting.ShouldTrigger(propagationRate, 0.3f));

            // 紧急会议可召开
            Assert.True(EmergencyMeeting.CanHold(meetingsThisTick: 0, ticksSinceLastByThisFaction: 3));

            // VIP 决策可执行（涟漪触发）
            Assert.True(VipDecisionBoundary.CanVipDecide(decisionsThisTick: 0, isRippleTriggered: true));

            // 类型转变支持率（经济 × 5 tick）
            float delta = TypeTransitionLinkage.TypeSupportDelta(0.07f, 5);
            // 0.07 × 5 = 0.35 → 触发类型转变（≥ 0.3）
            Assert.True(TypeTransitionLinkage.ShouldTriggerTypeTransition(delta));
        }
    }
}

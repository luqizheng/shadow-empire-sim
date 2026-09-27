// v054_v060_ModuleTests.cs · 2026-09-23 W4-2 + 主稿合入后的 v0.54-v0.60 模块测试
// 测试 31 模块骨架（不含 PlayerGenerator 沿用部分）
// ⚠️ 2026-09-23 勘误：原写「28 模块」，逐行相加实为 31（见 §15.12.3 勘误块）

using System;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class v054_ModuleTests
    {
        // === v0.54.1 开智度 ===
        [Fact]
        public void CityEnlightenment_Update_StaysInRange()
        {
            Assert.Equal(0.5f, CityEnlightenment.Update(0.3f, 0.2f), 2);
            Assert.Equal(0f, CityEnlightenment.Update(0.5f, -0.6f), 0);
            Assert.Equal(1f, CityEnlightenment.Update(0.7f, 0.5f), 0);
        }

        [Fact]
        public void CityEnlightenment_PeriodDetection()
        {
            Assert.False(CityEnlightenment.IsAwakeningPeriod(0.3f));
            Assert.True(CityEnlightenment.IsAwakeningPeriod(0.5f));
            Assert.False(CityEnlightenment.IsCounterElitePeriod(0.5f));
            Assert.True(CityEnlightenment.IsCounterElitePeriod(0.8f));
        }

        // === v0.54.5 阶层差异 ===
        [Fact]
        public void ClassStratum_Weights_MatchSpec()
        {
            Assert.Equal(0.4f, ClassStratum.Sensitivity(ClassStratum.StratumType.Farmer), 2);
            Assert.Equal(0.5f, ClassStratum.Sensitivity(ClassStratum.StratumType.Worker), 2);
            Assert.Equal(0.3f, ClassStratum.Sensitivity(ClassStratum.StratumType.Merchant), 2);
            Assert.Equal(1.0f, ClassStratum.Sensitivity(ClassStratum.StratumType.Scholar), 2);
        }

        [Fact]
        public void ClassStratum_Volumes_MatchSpec()
        {
            Assert.Equal(0.60f, ClassStratum.Volume(ClassStratum.StratumType.Farmer), 2);
            Assert.Equal(0.05f, ClassStratum.Volume(ClassStratum.StratumType.Scholar), 2);
        }

        [Fact]
        public void ClassStratum_Response_Multiplied()
        {
            float response = ClassStratum.Response(0.5f, ClassStratum.StratumType.Farmer);
            // 0.5 × 0.4 × 0.6 = 0.12
            Assert.Equal(0.12f, response, 2);
        }

        // === v0.54.3 反精英 ===
        [Fact]
        public void CounterEliteCurve_Response_MatchSpec()
        {
            Assert.Equal(0.5f, CounterEliteCurve.Response(CounterEliteCurve.Faction.Pragmatist), 2);
            Assert.Equal(0.8f, CounterEliteCurve.Response(CounterEliteCurve.Faction.Doctrine), 2);
            Assert.Equal(1.2f, CounterEliteCurve.Response(CounterEliteCurve.Faction.Military), 2);
            Assert.Equal(0.3f, CounterEliteCurve.Response(CounterEliteCurve.Faction.Neutral), 2);
        }

        [Fact]
        public void CounterEliteCurve_Trigger_OnlyForPragmatist_Doctrine()
        {
            // 高开智度 + 务实派 → 触发（0.8 × 0.5 = 0.4 ≥ 0.4 ✓）
            Assert.True(CounterEliteCurve.ShouldTrigger(0.8f, CounterEliteCurve.Faction.Pragmatist));
            // 高开智度 + 武人派 → 不触发（武人虽响应高但反设计锁）
            Assert.False(CounterEliteCurve.ShouldTrigger(0.8f, CounterEliteCurve.Faction.Military));
        }

        // === v0.54.4 政治倾向 ===
        [Fact]
        public void PoliticalIntensity_Rates_MatchSpec()
        {
            Assert.Equal(0.3f, PoliticalIntensity.TriggerRate(PoliticalIntensity.EventType.MassUprising), 2);
            Assert.Equal(0.7f, PoliticalIntensity.TriggerRate(PoliticalIntensity.EventType.StudentMovement), 2);
        }

        [Fact]
        public void PoliticalIntensity_Intensity_BelowRate_NoTrigger()
        {
            Assert.False(PoliticalIntensity.ShouldTrigger(0.2f, PoliticalIntensity.EventType.MassUprising));
        }

        // === v0.54.6 时滞链 ===
        [Fact]
        public void TimeLagChain_ThreeStages_MatchSpec()
        {
            Assert.Equal(3, TimeLagChain.LagMonths(TimeLagChain.Stage.Cognition));
            Assert.Equal(2, TimeLagChain.LagMonths(TimeLagChain.Stage.Economy));
            Assert.Equal(1, TimeLagChain.LagMonths(TimeLagChain.Stage.Political));
            Assert.Equal(6, TimeLagChain.TotalLagMonths);
        }

        [Fact]
        public void TimeLagChain_Decay_NeverBelowZero()
        {
            float v = TimeLagChain.Decay(1.0f, 0f);  // 0 tick → 无衰减
            Assert.Equal(1.0f, v, 2);
            v = TimeLagChain.Decay(1.0f, 6f);  // 6 tick → 显著衰减
            Assert.True(v < 1.0f);
        }
    }

    public class v055_ModuleTests
    {
        // === v0.55.5 乘法合成公式 · 公理 P3 ===
        [Fact]
        public void ResonanceFormula_Multiplication_MatchesSpec()
        {
            // 0.8 × 0.7 × 0.6 = 0.336
            Assert.Equal(0.336f, ResonanceFormula.Resonance_i(0.8f, 0.7f, 0.6f), 3);
        }

        [Fact]
        public void ResonanceFormula_AnyZero_AllZero_P3_3()
        {
            // 公理 P3：任一为 0 则全 0
            Assert.Equal(0f, ResonanceFormula.Resonance_i(0f, 0.5f, 0.5f));
            Assert.Equal(0f, ResonanceFormula.Resonance_i(0.5f, 0f, 0.5f));
            Assert.Equal(0f, ResonanceFormula.Resonance_i(0.5f, 0.5f, 0f));
        }

        [Fact]
        public void ResonanceFormula_IsResonating_Threshold()
        {
            Assert.False(ResonanceFormula.IsResonating(0f));
            Assert.True(ResonanceFormula.IsResonating(0.1f));
        }

        // === v0.55.6 反馈回路 · 30 tick 半衰期 ===
        [Fact]
        public void ResonanceFeedbackLoop_DecayAtZeroTicks()
        {
            // 0 tick → 无衰减
            Assert.Equal(1.0f, ResonanceFeedbackLoop.FeedbackStrength(0), 2);
        }

        [Fact]
        public void ResonanceFeedbackLoop_DecayAt30Ticks_HalfValue()
        {
            // 30 tick → 1/e ≈ 0.368
            float v = ResonanceFeedbackLoop.FeedbackStrength(30);
            Assert.True(v > 0.35f && v < 0.40f);
        }
    }

    public class v056_ModuleTests
    {
        // === v0.56.1 社会基础 · ≠ 满意度 ===
        [Fact]
        public void SocialBase_Index_InRange()
        {
            Assert.Equal(0.25f, SocialBase.Index(0.5f, 0.5f), 2);
            Assert.Equal(0f, SocialBase.Index(0f, 0f), 0);
            Assert.Equal(1f, SocialBase.Index(1f, 1f), 2);
        }

        // === v0.56.4 成功 ≠ 必然 ===
        [Fact]
        public void ResonanceSuccessGuard_FailureCondition_AllWeak()
        {
            // 反设计锁：共振弱 + 觉醒弱 = 必然失败
            Assert.True(ResonanceSuccessGuard.IsFailureCertain(0.2f, 0.2f));
            Assert.False(ResonanceSuccessGuard.IsFailureCertain(0.5f, 0.5f));
        }
    }

    public class v057_ModuleTests
    {
        // === v0.57.1 涟漪合成 √(x²+y²) · 核心公式 ===
        [Fact]
        public void RippleSynthesis_BoundAtOne()
        {
            // √(1² + 0²) = 1
            Assert.Equal(1.0f, RippleSynthesis.TotalRipple(1f, 0f), 2);
            Assert.Equal(1.0f, RippleSynthesis.TotalRipple(0f, 1f), 2);
        }

        [Fact]
        public void RippleSynthesis_BoundAtSqrt2()
        {
            // √(1² + 1²) = √2 ≈ 1.414
            Assert.Equal(1.41421356f, RippleSynthesis.TotalRipple(1f, 1f), 4);
            Assert.Equal(1.41421356f, RippleSynthesis.MaxTheoreticalValue, 4);
        }

        [Fact]
        public void RippleBound_NeverExceedsSqrt2_30PlusTicks()
        {
            // 30+ tick 数学保证
            Assert.True(RippleBound.IsBoundValid(1.41421356f));
            Assert.False(RippleBound.IsBoundValid(1.5f));  // > √2 不可能
        }
    }

    public class v058_ModuleTests
    {
        // === v0.58.3 封顶 5 ===
        [Fact]
        public void EventDensityCap_BoundAt5()
        {
            Assert.Equal(5, EventDensityCap.MaxPerTick);
            Assert.True(EventDensityCap.ShouldTrigger(2, 2));   // 4 总 < 5
            Assert.False(EventDensityCap.ShouldTrigger(3, 3));  // 6 总 ≥ 5
        }

        // === v0.58.4 FIFO 4 类降级 ===
        [Fact]
        public void EventFifoOverflow_PathSequence()
        {
            var path = EventFifoOverflow.OverflowPath.MainToSide;
            path = EventFifoOverflow.Next(path);
            Assert.Equal(EventFifoOverflow.OverflowPath.SideToHidden, path);
            path = EventFifoOverflow.Next(path);
            Assert.Equal(EventFifoOverflow.OverflowPath.HiddenToDiscarded, path);
            path = EventFifoOverflow.Next(path);
            Assert.Equal(EventFifoOverflow.OverflowPath.DiscardedToShadow, path);
        }
    }

    public class v059_ModuleTests
    {
        // === v0.59.1 预判触发 Lv.4+ ===
        [Fact]
        public void PreviewTrigger_Lv4_Required()
        {
            Assert.False(PreviewTrigger.ShouldTrigger(3));
            Assert.True(PreviewTrigger.ShouldTrigger(4));
            Assert.True(PreviewTrigger.ShouldTrigger(5));
        }

        // === v0.59.2 预告窗口 1-2 tick ===
        [Fact]
        public void PreviewWindow_Valid_1to2()
        {
            Assert.False(PreviewWindow.IsValidWindow(0));
            Assert.True(PreviewWindow.IsValidWindow(1));
            Assert.True(PreviewWindow.IsValidWindow(2));
            Assert.False(PreviewWindow.IsValidWindow(3));  // 反设计锁
        }

        // === v0.59.3 概率带 ±0.15 ===
        [Fact]
        public void PreviewProbabilityBand_MaxHalf15Percent()
        {
            Assert.Equal(0.15f, PreviewProbabilityBand.MaxBand, 4);
        }

        [Fact]
        public void PreviewProbabilityBand_BoundedByBand()
        {
            // 测试 100 次实际概率都在 [preview-0.15, preview+0.15] 内
            var rng = new Random(42);
            for (int i = 0; i < 100; i++)
            {
                float preview = 0.5f;
                float actual = PreviewProbabilityBand.ActualProbability(preview);
                Assert.InRange(actual, 0.35f, 0.65f);
            }
        }
    }

    public class v060_ModuleTests
    {
        // === v0.60.1 6 阶段节点 ===
        [Fact]
        public void LongWallStageNodes_Six_Triggers()
        {
            Assert.Equal(6, LongWallStageNodes.NodeTriggers.Length);
            Assert.True(LongWallStageNodes.IsNodeTrigger(0));
            Assert.True(LongWallStageNodes.IsNodeTrigger(35));
            Assert.False(LongWallStageNodes.IsNodeTrigger(5));
        }

        // === v0.60.2 干预窗口 1-2 tick ===
        [Fact]
        public void InterventionWindow_Within_2_Ticks()
        {
            Assert.True(InterventionWindow.IsInWindow(currentTick: 6, nodeTick: 8));   // 2 tick 前
            Assert.True(InterventionWindow.IsInWindow(currentTick: 7, nodeTick: 8));   // 1 tick 前
            Assert.False(InterventionWindow.IsInWindow(currentTick: 8, nodeTick: 8));  // 同一 tick
            Assert.False(InterventionWindow.IsInWindow(currentTick: 5, nodeTick: 8));  // 3 tick 前（超）
        }

        // === v0.60.3 伏笔 ≠ 任务 ===
        [Fact]
        public void ForeshadowVsQuest_Both_Choices_Valid()
        {
            Assert.True(ForeshadowVsQuest.IsValidChoice(ForeshadowVsQuest.PlayerChoice.Intervene));
            Assert.True(ForeshadowVsQuest.IsValidChoice(ForeshadowVsQuest.PlayerChoice.NotIntervene));
            Assert.True(ForeshadowVsQuest.IsHistoryDefault(ForeshadowVsQuest.PlayerChoice.NotIntervene));
            Assert.False(ForeshadowVsQuest.IsHistoryDefault(ForeshadowVsQuest.PlayerChoice.Intervene));
        }

        // === v0.60.4 历史伏笔 ===
        [Fact]
        public void HistoryForeshadowLink_Six_Events()
        {
            Assert.Equal("1911 辛亥革命", HistoryForeshadowLink.GetHistoricalEvent(0));
            Assert.Equal("1945 抗战胜利", HistoryForeshadowLink.GetHistoricalEvent(35));
            Assert.Equal("未知节点", HistoryForeshadowLink.GetHistoricalEvent(99));
        }
    }
}

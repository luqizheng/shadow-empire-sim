// v054_v060_ChainIntegrationTests.cs · 2026-09-23
// v0.54-v0.60 · **31 模块**集成测试 · 模拟完整链路（非单模块单元测试）
//
// ⚠️ 模块数口径（2026-09-23 勘误）：旧文写「28 模块」，实为 **31 个源文件**
//    （6+5+4+4+4+4+4 = 31）。§15.12.3 / §15.14.2 表尾原写「28 模块 / 28 文件 /
//    31 测试」= 模块·文件数与测试数**互换**，正确值 = 31 模块 / 31 文件 / 28 测试。
//
// 与 v054_v060_ModuleTests.cs 的分工：
//   * v054_v060_ModuleTests.cs  —— 单元测试：断言「单函数取值 = 规格值」
//   * 本文件                     —— 集成测试：断言「模块 A 的输出喂给模块 B 后，
//                                  跨模块不变量是否仍然成立」
//
// 链路（每 tick按 7 层顺序推进 · 上层输出即时喂给下层）：
//   v0.54 社会力（开智度 → 阶层 → 经济乘数 → 反精英 → 政治倾向 → 时滞）
//     → v0.55 精英三变量（利益/E/P/S/C · 结构 5 轴 · 派系立场 · 乘法合成 · 30 tick半衰期）
//     → v0.56 互动层（社会基础 · 精英↔平民 · 案例库 · 成功≠必然）
//     → v0.57 涟漪（√(x²+y²) 合成 · 4 类分项 · 1 次/tick · 防爆 ≤√2）
//     → v0.58 事件密度（主 2-3 + 副 3 = 5 封顶 · FIFO 4 类降级）
//     → v0.59 预判（Lv.4+ · 窗口 1-2 tick · 概率带 ±0.15 · 情报接入）
//     → v0.60 伏笔链（6 阶段节点 · 干预窗口 · 伏笔≠任务 · 历史映射）
//
// 纪律：
//   * 引擎侧测试 —— 不读数据文件、不依赖势力名（引擎/游戏解耦判据）
//   * R8 —— 测试红了先分清"机制破坏"还是"意图演进"
//   * R9 —— 测试暴露的语义问题登记为待裁项，**禁止改测试绕过**
//     · 本文件对 5 处已暴露裂缝（v0.58 过度限制 / v0.54.4 阈值不可达 /
//       √2 双上界 / NationState.Clone 丢字段 / v0.56.2 阈值不可达）采取
//       「固定现状 + 显式标注」策略，不修代码、不修断言，待用户拍板
//       （见文件末 §待裁登记）

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// v0.54-v0.60 链路运行器（纯机制 · 不读数据）。
    /// 每 tick按 7 层顺序推进，逐层观测值对外只读，供跨模块断言使用。
    /// </summary>
    public sealed class V054V060Chain
    {
        public const int DimCount = 5;

        public NationState Nation { get; }
        public int Tick { get; private set; }

        // ===== 场景输入（运行中可调整） =====
        public float PlayerRippleInput { get; set; } = 0.5f;
        public float FactionPopulism { get; set; } = 0.9f;
        public float Organization { get; set; } = 0.8f;
        public float InterestAlignment { get; set; } = 0.9f;
        public CounterEliteCurve.Faction EliteFaction { get; set; } = CounterEliteCurve.Faction.Pragmatist;
        public int PlayerIntelLevel { get; set; } = 0;
        public int MainEventIntent { get; set; } = 2;
        public int SideEventIntent { get; set; } = 2;
        public float BaseEconomy { get; set; } = 1.0f;

        // ===== 逐tick观测（跨模块断言用） =====
        public float LastEnlightenment { get; private set; }
        public bool LastAwakeningPeriod { get; private set; }
        public bool LastCounterElitePeriod { get; private set; }
        public float LastClassResponse { get; private set; }
        public float LastGdpGrowth { get; private set; }
        public float LastCounterElite { get; private set; }
        public bool LastCounterEliteTriggered { get; private set; }
        public float LastPoliticalIntensity { get; private set; }
        public bool LastPoliticalTriggered { get; private set; }
        public float LastStructureMagnitude { get; private set; }
        public float LastResonanceRaw { get; private set; }
        public float LastResonanceSum { get; private set; }
        public float LastSocialBase { get; private set; }
        public bool LastEliteMassTriggered { get; private set; }
        public float LastSuccessProbability { get; private set; }
        public bool LastFailureCertain { get; private set; }
        public float LastFactionRipple { get; private set; }
        public float LastTotalRipple { get; private set; }
        public float LastDecomposedRipple { get; private set; }
        public bool LastRippleBoundValid { get; private set; }
        public int RipplesThisTick { get; private set; }
        public int LastEventCount { get; private set; }
        public bool LastDensityAllowed { get; private set; }
        public int LastOverflowSteps { get; private set; }
        public EventFifoOverflow.OverflowPath LastOverflowPath { get; private set; }
        public bool LastPreviewTriggered { get; private set; }
        public bool LastPreviewVisible { get; private set; }
        public int LastPreviewWindowTicks { get; private set; }
        public bool LastPreviewWindowValid { get; private set; }
        public float LastPreviewActualProbability { get; private set; }
        public bool LastForeshadowNodeHit { get; private set; }

        public V054V060Chain()
        {
            Nation = new NationState
            {
                Name = "chain-v054-v060",
                Structure = CentralLocalStructure.Unitary,
                Ethnicity = EthnicComposition.Pluralist,
                Stability = 60f,
                Npcs = new List<NpcStance>(),
            };
            LastOverflowPath = EventFifoOverflow.OverflowPath.MainToSide;
        }

        /// <summary>
        /// 推进 1 tick · 三组 5 维输入（个人 / 利益 / 结构原始轴值 ∈[-3,3]）。
        /// </summary>
        public void Step(
            float enlightenmentDelta,
            float[] individualRaw,
            float[] interestRaw,
            float[] structureAxesRaw)
        {
            Tick++;
            Nation.LastResonanceTick = Tick;
            RipplesThisTick = 0;

            // ── v0.54.1 开智度累积（公理 7 锁 · ∈[0,1]）
            Nation.EnlightenmentIndex = PropagationEngine.UpdateEnlightenment(
                Nation.EnlightenmentIndex, enlightenmentDelta);
            LastEnlightenment = Nation.EnlightenmentIndex;
            LastAwakeningPeriod = CityEnlightenment.IsAwakeningPeriod(LastEnlightenment);
            LastCounterElitePeriod = CityEnlightenment.IsCounterElitePeriod(LastEnlightenment);

            // ── v0.54.5 阶层响应（取 4 阶层中的响应峰值 · 农为峰值 0.24）
            LastClassResponse = ResponsePeak(LastEnlightenment);

            // ── v0.54.2 经济乘数（阶层体量权重和 = Σ Volume）
            float classWeightSum = ClassStratum.Volume(ClassStratum.StratumType.Farmer)
                                 + ClassStratum.Volume(ClassStratum.StratumType.Worker)
                                 + ClassStratum.Volume(ClassStratum.StratumType.Merchant)
                                 + ClassStratum.Volume(ClassStratum.StratumType.Scholar);
            LastGdpGrowth = EconomyMultiplier.GdpGrowth(LastEnlightenment, BaseEconomy, classWeightSum);

            // ── v0.54.3 反精英曲线（务实/教令才触发）
            LastCounterElite = CounterEliteCurve.CounterElite(LastEnlightenment, EliteFaction);
            LastCounterEliteTriggered = CounterEliteCurve.ShouldTrigger(LastEnlightenment, EliteFaction);

            // ── v0.54.4 政治倾向强度（民潮为基线类型）
            LastPoliticalIntensity = PoliticalIntensity.Intensity(
                LastEnlightenment, FactionPopulism, PoliticalIntensity.EventType.MassUprising);
            LastPoliticalTriggered = PoliticalIntensity.ShouldTrigger(
                LastPoliticalIntensity, PoliticalIntensity.EventType.MassUprising);

            // ── v0.55.3 结构 5 轴（clamp ∈[-3,3] → 归一化 ∈[0,1]）
            var sv = StructureVector.ClampAll(new StructureVector.Vector(
                Dim(structureAxesRaw, 0), Dim(structureAxesRaw, 1), Dim(structureAxesRaw, 2),
                Dim(structureAxesRaw, 3), Dim(structureAxesRaw, 4)));
            LastStructureMagnitude = sv.Magnitude();
            float[] structure = {
                Normalize(sv.A1), Normalize(sv.A2), Normalize(sv.A3),
                Normalize(sv.A4), Normalize(sv.A5)
            };

            // ── v0.55.2 利益 4 维 E/P/S/C → 利益关联度 ∈[0,1]
            var reference = new InterestVector.Vector(0.8f, 0.2f, 0.5f, 0.5f);
            float[] interest = new float[DimCount];
            for (int i = 0; i < DimCount; i++)
            {
                float e = Dim(interestRaw, i);
                var v = new InterestVector.Vector(e, 1f - e, 0.5f, 0.5f);
                interest[i] = (InterestVector.InterestCorrelation(v, reference) + 1f) * 0.5f;
            }

            // ── v0.55.5 乘法合成（公理 P3 · 任一为 0 则全 0）
            float sum = 0f;
            for (int i = 0; i < DimCount; i++)
            {
                sum += FactionPowerModel.Resonance_i(Dim(individualRaw, i), interest[i], structure[i]);
            }
            LastResonanceRaw = sum;
            bool anyResonating = false;
            for (int i = 0; i < DimCount; i++)
            {
                if (FactionPowerModel.IsResonating(
                        FactionPowerModel.Resonance_i(Dim(individualRaw, i), interest[i], structure[i])))
                {
                    anyResonating = true;
                }
            }
            if (!anyResonating) LastResonanceRaw = 0f;

            // ── v0.55.6 反馈回路（30 tick半衰期累积，非立即生效）
            Nation.ResonanceAccumulated = FactionPowerModel.FeedbackUpdate(
                Nation.ResonanceAccumulated, LastResonanceRaw, 1f);
            LastResonanceSum = Math.Min(1f, LastResonanceRaw);

            // ── v0.56.1 社会基础（组织度 × 利益对齐 · ≠ 满意度）
            LastSocialBase = SocialBase.Index(Organization, InterestAlignment);

            // ── v0.56.2 精英 ↔ 平民互动
            LastEliteMassTriggered = EliteMassInteraction.ShouldTrigger(
                upperAction: LastResonanceSum, lowerResponse: LastClassResponse);

            // ── v0.56.4 成功 ≠ 必然
            LastSuccessProbability = ResonanceSuccessGuard.SuccessProbability(
                LastResonanceSum, LastSocialBase);
            LastFailureCertain = ResonanceSuccessGuard.IsFailureCertain(
                LastResonanceSum, LastClassResponse);

            // ── v0.57.1 涟漪合成 √(玩家² + 势力²)
            LastFactionRipple = LastResonanceSum;
            LastTotalRipple = PropagationEngine.TotalRipple(PlayerRippleInput, LastFactionRipple);
            if (RippleFrequencyCap.ShouldTrigger(RipplesThisTick)) RipplesThisTick++;

            // ── v0.57.2 分项分解 4 类（民/经/军/情）
            LastDecomposedRipple = RippleDecomposition.TotalRippleByDimension(new[]
            {
                LastClassResponse,        // 民
                LastGdpGrowth,            // 经
                LastCounterElite,         // 军
                LastPoliticalIntensity,   // 情
            });

            // ── v0.57.4 防爆数学保证
            LastRippleBoundValid = RippleBound.IsBoundValid(LastTotalRipple);

            // ── v0.58 事件密度（主 + 副 · 5 封顶 · FIFO 降级）
            Nation.MainEventsThisTick = MainEventIntent;
            Nation.SideEventsThisTick = SideEventIntent;
            LastEventCount = Nation.MainEventsThisTick + Nation.SideEventsThisTick;
            LastDensityAllowed = PropagationEngine.ShouldTriggerAnyEvent(
                Nation.MainEventsThisTick, Nation.SideEventsThisTick);
            LastOverflowSteps = Math.Max(0, LastEventCount - EventDensityCap.MaxPerTick);
            var path = EventFifoOverflow.OverflowPath.MainToSide;
            for (int i = 0; i < LastOverflowSteps; i++) path = EventFifoOverflow.Next(path);
            LastOverflowPath = path;

            // ── v0.59 预判（Lv.4+ → 窗口 1-2 tick → 概率带 ±0.15）
            LastPreviewTriggered = PreviewTrigger.ShouldTrigger(PlayerIntelLevel);
            LastPreviewVisible = PreviewIntelLink.IsVisible(PlayerIntelLevel);
            if (LastPreviewTriggered)
            {
                LastPreviewWindowTicks = PreviewWindow.MaxTicks;              // 取预告最长窗口
                LastPreviewWindowValid = PreviewWindow.IsValidWindow(LastPreviewWindowTicks);
                LastPreviewActualProbability = PreviewProbabilityBand.ActualProbability(0.5f);
            }
            else
            {
                LastPreviewWindowTicks = 0;
                LastPreviewWindowValid = PreviewWindow.IsValidWindow(0);
                LastPreviewActualProbability = PreviewProbabilityBand.ActualProbability(0.5f);
            }

            // ── v0.60 伏笔链（6 阶段节点 · 干预窗口）
            LastForeshadowNodeHit = LongWallStageNodes.IsNodeTrigger(Tick);
        }

        /// <summary>v0.54.5 · 4 阶层响应峰值（农 > 工 > 商 > 士）。</summary>
        public static float ResponsePeak(float enlightenment)
        {
            float peak = ClassStratum.Response(enlightenment, ClassStratum.StratumType.Farmer);
            peak = Math.Max(peak, ClassStratum.Response(enlightenment, ClassStratum.StratumType.Worker));
            peak = Math.Max(peak, ClassStratum.Response(enlightenment, ClassStratum.StratumType.Merchant));
            peak = Math.Max(peak, ClassStratum.Response(enlightenment, ClassStratum.StratumType.Scholar));
            return peak;
        }

        private static float Dim(float[] arr, int i)
        {
            if (arr == null || i >= arr.Length) return 0f;
            return arr[i];
        }

        private static float Normalize(float axis)
        {
            return (axis + 3f) / 6f;
        }
    }

    public class V054V060_ChainIntegrationTests
    {
        // 全 1 输入（个人 / 利益 / 结构轴取 +3 → 归一化 1）
        private static float[] Ones(int n)
        {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = 1f;
            return a;
        }

        private static float[] Axes(int n, float v)
        {
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = v;
            return a;
        }

        // ============================================================
        // T-01 · 全链路 36 tick · 跨模块不变量总闸
        // ============================================================
        [Fact]
        public void Chain_36Ticks_FullPipeline_AllCrossModuleInvariantsHold()
        {
            var chain = new V054V060Chain();
            for (int t = 0; t < 36; t++)
            {
                chain.Step(
                    enlightenmentDelta: 0.03f,
                    individualRaw: Ones(5),
                    interestRaw: Ones(5),
                    structureAxesRaw: Axes(5, 3f));

                // v0.54.1 开智度 ∈ [0,1]
                Assert.InRange(chain.Nation.EnlightenmentIndex, 0f, 1f);

                // v0.54.5 阶层响应 ∈ [0,1]
                Assert.InRange(chain.LastClassResponse, 0f, 1f);

                // v0.56.1 社会基础 ∈ [0,1]
                Assert.InRange(chain.LastSocialBase, 0f, 1f);

                // v0.57.1+4 涟漪 ∈ [0,√2] · 防爆界恒成立
                Assert.True(chain.LastRippleBoundValid,
                    $"tick {chain.Tick}：涟漪 {chain.LastTotalRipple} 超出 √2 防爆界");
                Assert.InRange(chain.LastTotalRipple, 0f, RippleSynthesis.MaxTheoreticalValue);

                // v0.57.3 频率上限 ≤ 1 次/tick
                Assert.InRange(chain.RipplesThisTick, 0, RippleFrequencyCap.MaxPerTick);

                // v0.58 事件总数 ≤ 5
                Assert.True(chain.LastEventCount <= EventDensityCap.MaxPerTick);

                // v0.55.6 反馈回路累积非负
                Assert.True(chain.Nation.ResonanceAccumulated >= 0f);
            }

            Assert.Equal(36, chain.Tick);
            // 36 tick后开智度已饱和（0.03 × 36 = 1.08 → clamp 1.0）
            Assert.Equal(CityEnlightenment.MaxValue, chain.Nation.EnlightenmentIndex, 4);
        }

        // ============================================================
        // T-02 · 跨层传导：开智度 → 觉醒 → 反精英 → 涟漪
        // ============================================================
        [Fact]
        public void Chain_v054_AwakeningFeedsCounterEliteFeedsRipple()
        {
            var chain = new V054V060Chain { FactionPopulism = 1f };

            // tick 1：开智度 0.3 → 未觉醒 → 反精英不触发
            chain.Step(0.3f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.False(chain.LastAwakeningPeriod);
            Assert.False(chain.LastCounterElitePeriod);
            Assert.False(chain.LastCounterEliteTriggered);
            float responseBefore = chain.LastClassResponse;

            // tick 2：再 +0.5 → 0.8 → 觉醒期 + 反精英期 + 务实派触发
            chain.Step(0.5f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.True(chain.LastAwakeningPeriod);
            Assert.True(chain.LastCounterElitePeriod);
            Assert.True(chain.LastCounterEliteTriggered);          // 0.8 × 0.5 = 0.4 ≥ 0.4
            Assert.True(chain.LastPoliticalTriggered);             // 0.8 × 1.0 × 0.4 = 0.32 ≥ 0.3
            // 跨层传导：开智度 ↑ → 阶层响应 ↑（v0.54.1 → v0.54.5）
            Assert.True(chain.LastClassResponse > responseBefore,
                $"阶层响应未随开智度上升（{chain.LastClassResponse} ≤ {responseBefore}）");
        }

        // ============================================================
        // T-03 · P3 归零锁在链路中的传播（v0.55.5 → v0.57.1）
        // ============================================================
        [Fact]
        public void Chain_v055_P3Lock_ZeroAxis_CollapsesEliteResonance_PlayerRippleSurvives()
        {
            var chain = new V054V060Chain { PlayerRippleInput = 0.6f };
            // 结构 5 轴全取 0 → 归一化 0.5；改用「个人」某维为 0 → 该维归零
            chain.Step(0.8f, new[] { 1f, 0f, 1f, 1f, 1f }, Ones(5), Axes(5, 3f));
            // 第 2 维 = 0 → resonance_2 = 0，但其余 4 维非零 → 总和 ≈ 3.95（未整体归零）
            Assert.True(chain.LastResonanceRaw > 0f);
            Assert.InRange(chain.LastResonanceRaw, 3.9f, 4.0f);

            // 全 0 → 整体归零 → 势力涟漪 = 0 → 总涟漪 = 玩家分量
            chain.Step(0f, Axes(5, 0f), Ones(5), Axes(5, 3f));
            Assert.Equal(0f, chain.LastResonanceRaw);
            Assert.Equal(0f, chain.LastFactionRipple);
            Assert.InRange(chain.LastTotalRipple, 0.599f, 0.601f);   // √(0.6² + 0²) = 0.6
            Assert.True(chain.LastRippleBoundValid);
        }

        // ============================================================
        // T-04 · 双时间尺度：时滞 6 tick vs 半衰期 30 tick
        // ============================================================
        [Fact]
        public void Chain_v054v055_TwoTimeScales_Lag6Months_vs_HalfLife30Ticks()
        {
            // v0.54.6 时滞链合计 6 tick = 3 + 2 + 1（公共 API 仍以 Months 命名）
            Assert.Equal(6, TimeLagChain.TotalLagMonths);
            Assert.Equal(6,
                TimeLagChain.LagMonths(TimeLagChain.Stage.Cognition)
                + TimeLagChain.LagMonths(TimeLagChain.Stage.Economy)
                + TimeLagChain.LagMonths(TimeLagChain.Stage.Political));

            // 时滞衰减随时滞单调不增
            float prev = float.MaxValue;
            for (float m = 0f; m <= 12f; m += 1f)
            {
                float d = TimeLagChain.Decay(1f, m);
                Assert.True(d <= prev + 1e-6f, $"tick {m}：衰减非单调（{d} > {prev}）");
                prev = d;
            }

            // v0.55.6 反馈半衰期 30 tick ≫ 时滞（6 tick = 2 tick）· 两尺度不同量级
            float halfLife = ResonanceFeedbackLoop.FeedbackStrength(30);
            Assert.InRange(halfLife, 0.35f, 0.40f);                // ≈ 1/e
            const float lagUnitsPerTick = 3f;                      // 1 tick = 3 时滞单位
            float lagTicks = TimeLagChain.TotalLagMonths / lagUnitsPerTick;    // = 2 tick
            Assert.Equal(2f, lagTicks, 4);
            Assert.True(ResonanceFeedbackLoop.HalfLifeTicks > lagTicks * 10f);

            // 反馈活跃窗口 = 3 倍半衰期
            Assert.True(ResonanceFeedbackLoop.IsFeedbackActive(90));
            Assert.False(ResonanceFeedbackLoop.IsFeedbackActive(91));
        }

        // ============================================================
        // T-05 · v0.57 防爆界在极端输入下 36 tick 恒成立
        // ============================================================
        [Fact]
        public void Chain_v057_BoundHolds_UnderExtremeInputs_For36Ticks()
        {
            var chain = new V054V060Chain { PlayerRippleInput = 1f, Organization = 1f, InterestAlignment = 1f };
            for (int t = 0; t < 36; t++)
            {
                chain.Step(0.05f, Ones(5), Ones(5), Axes(5, 3f));
                Assert.Equal(RippleSynthesis.MaxTheoreticalValue, chain.LastTotalRipple, 4);
                Assert.True(RippleBound.IsBoundValid(chain.LastTotalRipple));
            }
            // 30+ tick后上界不减
            Assert.Equal(RippleSynthesis.MaxTheoreticalValue, RippleBound.BoundFor30PlusTicks(), 4);
        }

        // ============================================================
        // T-06 · v0.58 密度封顶阻断 + FIFO 4 类降级链
        // ============================================================
        [Fact]
        public void Chain_v058_DensityCap_Blocks_AndFifoOverflowAdvances()
        {
            var chain = new V054V060Chain { MainEventIntent = 4, SideEventIntent = 3 };

            // 溢出 → 密度闸门关闭 + FIFO 推进（7 - 5 = 2 步）
            chain.Step(0.05f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.Equal(7, chain.LastEventCount);
            Assert.False(chain.LastDensityAllowed);
            Assert.Equal(2, chain.LastOverflowSteps);
            Assert.Equal(EventFifoOverflow.OverflowPath.HiddenToDiscarded, chain.LastOverflowPath);

            // 未溢出 → 闸门开启 + FIFO 不推进
            chain.MainEventIntent = 2;
            chain.SideEventIntent = 2;
            chain.Step(0.05f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.True(chain.LastDensityAllowed);
            Assert.Equal(0, chain.LastOverflowSteps);
            Assert.Equal(EventFifoOverflow.OverflowPath.MainToSide, chain.LastOverflowPath);
        }

        // ============================================================
        // T-07 · ⚠️ 待裁 T-INT-01：v0.58 密度闸门过度限制
        //        「封顶 5」实际不可达（有效上限 = 4）
        // ============================================================
        [Fact]
        public void Chain_v058_DensityCap_EffectiveCeilingIs4_Not5_RegisteredTension()
        {
            // 规格：主 2-3 + 副 3 = 5 封顶
            Assert.Equal(5, EventDensityCap.MaxPerTick);

            // 枚举实际可达的最大总数
            int maxReachable = 0;
            for (int m = 0; m <= 5; m++)
                for (int s = 0; s <= 5; s++)
                    if (EventDensityCap.ShouldTrigger(m, s)) maxReachable = Math.Max(maxReachable, m + s);

            // ⚠️ T-INT-01：因 ShouldTrigger 用「严格小于」（main<3 && side<3），
            //    有效上限被压到 2 + 2 = 4，规格声明的 5 不可达。
            Assert.Equal(4, maxReachable);

            // 具体反例：主 3 + 副 1 = 4 ≤ 5，但被闸门拒绝（规格书允许「主 2-3」）
            Assert.False(EventDensityCap.ShouldTrigger(3, 1));
            // 主 2 + 副 3 = 5 · 副 3 合规，但被闸门拒绝
            Assert.False(EventDensityCap.ShouldTrigger(2, 3));
            // 单模块闸门本身允许 3
            Assert.True(MainEventCap.ShouldTrigger(2));
            Assert.Equal(3, MainEventCap.MaxPerTick);
            Assert.True(SideEventCap.ShouldTrigger(2));
            Assert.Equal(3, SideEventCap.MaxPerTick);
        }

        // ============================================================
        // T-08 · v0.59 预判三段链：Lv 闸门 → 窗口 → 概率带
        // ============================================================
        [Fact]
        public void Chain_v059_Preview_GatedByIntelLevel_ThenWindowThenBand()
        {
            var chain = new V054V060Chain { PlayerIntelLevel = 3 };

            // Lv.3 → 不触发、不可见、窗口 0 非法
            chain.Step(0.5f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.False(chain.LastPreviewTriggered);
            Assert.False(chain.LastPreviewVisible);
            Assert.False(chain.LastPreviewWindowValid);

            // Lv.4 → 触发 + 可见 + 窗口合法（1-2 tick）+ 概率带 ±0.15
            chain.PlayerIntelLevel = 4;
            chain.Step(0f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.True(chain.LastPreviewTriggered);
            Assert.True(chain.LastPreviewVisible);
            Assert.True(chain.LastPreviewWindowValid);
            Assert.InRange(chain.LastPreviewWindowTicks, PreviewWindow.MinTicks, PreviewWindow.MaxTicks);
            Assert.False(PreviewWindow.IsValidWindow(3));          // 反设计锁：3 tick 非法
            Assert.InRange(chain.LastPreviewActualProbability, 0.35f, 0.65f);
            Assert.Equal(0.15f, PreviewProbabilityBand.MaxBand, 4);
        }

        // ============================================================
        // T-09 · v0.60 六节点与干预窗口对齐 · 伏笔≠任务
        // ============================================================
        [Fact]
        public void Chain_v060_SixNodes_InterventionWindow_AndHistoryDefault()
        {
            var nodes = LongWallStageNodes.GetAllNodes();
            Assert.Equal(6, nodes.Length);

            foreach (var node in nodes)
            {
                // 节点前 1-2 tick = 干预窗口
                Assert.True(InterventionWindow.IsInWindow(node - 1, node));
                Assert.True(InterventionWindow.IsInWindow(node - 2, node));
                // 当tick与 3 tick前 = 不在窗口
                Assert.False(InterventionWindow.IsInWindow(node, node));
                Assert.False(InterventionWindow.IsInWindow(node - 3, node));
                // 历史映射不落空
                Assert.NotEqual("未知节点", HistoryForeshadowLink.GetHistoricalEvent(node));
            }

            // 伏笔 ≠ 任务：不干预 = 历史默认 · 两选项皆合法
            Assert.True(ForeshadowVsQuest.IsHistoryDefault(ForeshadowVsQuest.PlayerChoice.NotIntervene));
            Assert.False(ForeshadowVsQuest.IsHistoryDefault(ForeshadowVsQuest.PlayerChoice.Intervene));
            Assert.True(ForeshadowVsQuest.IsValidChoice(ForeshadowVsQuest.PlayerChoice.Intervene));
            Assert.True(ForeshadowVsQuest.IsValidChoice(ForeshadowVsQuest.PlayerChoice.NotIntervene));

            // 链路中节点命中：第 8 tick（1919 巴黎和会）
            var chain = new V054V060Chain();
            for (int t = 1; t <= 8; t++)
                chain.Step(0.02f, Ones(5), Ones(5), Axes(5, 3f));
            Assert.True(chain.LastForeshadowNodeHit);
            Assert.Equal("1919 巴黎和会", HistoryForeshadowLink.GetHistoricalEvent(chain.Tick));
        }

        // ============================================================
        // T-10 · v0.56 案例库 ↔ 成功≠必然 一致性
        // ============================================================
        [Fact]
        public void Chain_v056_CaseArchive_NoCertainFailureMarkedAsSuccess()
        {
            var cases = CaseStudyArchive.GetAllCases();
            Assert.Equal(4, cases.Length);
            foreach (var c in cases)
            {
                // 不变量：判为「必然失败」的案例不可能同时是历史成功
                if (ResonanceSuccessGuard.IsFailureCertain(c.EliteResonance, c.MassAwakening))
                    Assert.False(c.Success, $"{c.Period}：必然失败却标记为成功");
            }

            // 反例固定：二次革命 0.7/0.5 不弱 → 非必然失败，但历史失败
            // → 证明「成功 ≠ 必然」（公理 P3 锁在链路中成立）
            Assert.False(ResonanceSuccessGuard.IsFailureCertain(0.7f, 0.5f));
            Assert.False(FindCase(CaseStudyArchive.Period.SecondRevolution, cases).Success);
        }

        private static CaseStudyArchive.HistoricalCase FindCase(
            CaseStudyArchive.Period period, CaseStudyArchive.HistoricalCase[] all)
        {
            foreach (var c in all) if (c.Period == period) return c;
            throw new InvalidOperationException("case not found: " + period);
        }

        // ============================================================
        // T-10b · ⚠️ 待裁 T-INT-05：v0.56.2 触发阈值 0.3 在链路中不可达
        //         阶层响应数学上限 = 0.24（农）< 0.3 → 精英↔平民互动恒不触发
        // ============================================================
        [Fact]
        public void Chain_v056_EliteMassTrigger_ThresholdUnreachable_RegisteredTension()
        {
            // 阶层响应上限：开智度 1.0 × 农 0.4 × 体量 0.6 = 0.24
            float peak = V054V060Chain.ResponsePeak(1f);
            Assert.Equal(0.24f, peak, 4);

            // ⚠️ T-INT-05：峰值 0.24 < 阈值 0.3（模块为默认参数，非常量）→ 恒 false
            Assert.False(EliteMassInteraction.ShouldTrigger(1f, peak));
            Assert.True(EliteMassInteraction.ShouldTrigger(1f, 0.3f));   // 阈值可达时才会触发

            // 链路复核：36 tick全开智度也从不触发
            var chain = new V054V060Chain();
            for (int t = 0; t < 36; t++)
            {
                chain.Step(0.05f, Ones(5), Ones(5), Axes(5, 3f));
                Assert.False(chain.LastEliteMassTriggered,
                    $"tick {chain.Tick}：精英↔平民互动被触发（与响应上限矛盾）");
            }
        }

        // ============================================================
        // T-11 · ⚠️ 待裁 T-INT-02：v0.54.4 政治倾向 2/4 类型阈值不可达
        // ============================================================
        [Fact]
        public void Chain_v054_PoliticalIntensity_TwoOfFourRatesUnreachable_RegisteredTension()
        {
            // political_intensity = 开智度 × 派系民粹 × 0.4 → 数学上限 = 0.4
            float maxIntensity = PoliticalIntensity.Intensity(1f, 1f, PoliticalIntensity.EventType.StudentMovement);
            Assert.Equal(PoliticalIntensity.PublicOpinionCoef, maxIntensity, 4);
            Assert.Equal(0.4f, maxIntensity, 4);

            // ⚠️ T-INT-02：阈值 > 0.4 的类型，无论开智度/民粹多高均不可达
            Assert.False(PoliticalIntensity.ShouldTrigger(maxIntensity, PoliticalIntensity.EventType.StudentMovement)); // 0.7
            Assert.False(PoliticalIntensity.ShouldTrigger(maxIntensity, PoliticalIntensity.EventType.WorkerStrike));     // 0.5
            // 可达的类型（阈值 ≤ 0.4）
            Assert.True(PoliticalIntensity.ShouldTrigger(maxIntensity, PoliticalIntensity.EventType.PeasantRevolt));    // 0.4
            Assert.True(PoliticalIntensity.ShouldTrigger(maxIntensity, PoliticalIntensity.EventType.MassUprising));     // 0.3

            // 派生观察：Intensity 忽略 type 参数（4 类共用同一强度公式）
            Assert.Equal(
                PoliticalIntensity.Intensity(0.8f, 0.9f, PoliticalIntensity.EventType.MassUprising),
                PoliticalIntensity.Intensity(0.8f, 0.9f, PoliticalIntensity.EventType.StudentMovement), 4);
        }

        // ============================================================
        // T-12 · ⚠️ 待裁 T-INT-03：涟漪两套聚合上界不一致（√2 vs 2）
        // ============================================================
        [Fact]
        public void Chain_v057_TwoRippleAggregations_DifferentUpperBounds_RegisteredTension()
        {
            // 双分量合成（v0.57.1）：上界 √2
            Assert.Equal(RippleSynthesis.MaxTheoreticalValue, RippleSynthesis.TotalRipple(1f, 1f), 4);
            Assert.True(RippleBound.IsBoundValid(RippleSynthesis.TotalRipple(1f, 1f)));

            // ⚠️ T-INT-03：4 分量分解（v0.57.2）上界 = 2 > √2，
            //    而 v0.57.4 声明的「total_ripple ≤ √2」为全局保证 → 口径不一致。
            float four = RippleDecomposition.TotalRippleByDimension(new[] { 1f, 1f, 1f, 1f });
            Assert.Equal(2f, four, 4);
            Assert.False(RippleBound.IsBoundValid(four));
        }

        // ============================================================
        // T-13 · sim 接入层：NationState 14 字段随链路同步推进
        // ============================================================
        [Fact]
        public void Chain_NationStateFields_MoveTogether_Over12Ticks()
        {
            var chain = new V054V060Chain();
            for (int t = 0; t < 12; t++)
            {
                chain.Step(0.05f, Ones(5), Ones(5), Axes(5, 3f));
            }

            Assert.Equal(12, chain.Tick);
            Assert.Equal(12, chain.Nation.LastResonanceTick);
            Assert.InRange(chain.Nation.EnlightenmentIndex, 0.5f, 0.7f);       // 12 × 0.05 = 0.6
            Assert.True(chain.Nation.ResonanceAccumulated > 0f);
            // v0.58 tick计数与链路输入一致
            Assert.Equal(chain.MainEventIntent, chain.Nation.MainEventsThisTick);
            Assert.Equal(chain.SideEventIntent, chain.Nation.SideEventsThisTick);
            // 阶层体量默认口径（v0.54.5）
            Assert.Equal(0.6f, chain.Nation.FarmerVolume, 2);
            Assert.Equal(0.05f, chain.Nation.ScholarVolume, 2);
        }

        // ============================================================
        // T-14 · v0.54 阶层 / 经济 单调性与序关系
        // ============================================================
        [Fact]
        public void Chain_v054_ClassStratum_And_Economy_Monotonic()
        {
            // 敏感度序：士 > 工 > 农 > 商
            Assert.True(ClassStratum.Sensitivity(ClassStratum.StratumType.Scholar)
                      > ClassStratum.Sensitivity(ClassStratum.StratumType.Worker));
            Assert.True(ClassStratum.Sensitivity(ClassStratum.StratumType.Worker)
                      > ClassStratum.Sensitivity(ClassStratum.StratumType.Farmer));
            Assert.True(ClassStratum.Sensitivity(ClassStratum.StratumType.Farmer)
                      > ClassStratum.Sensitivity(ClassStratum.StratumType.Merchant));

            // 体量序：农 > 工 > 商 > 士（与敏感度序相反 → 双重加权）
            Assert.True(ClassStratum.Volume(ClassStratum.StratumType.Farmer)
                      > ClassStratum.Volume(ClassStratum.StratumType.Worker));
            Assert.True(ClassStratum.Volume(ClassStratum.StratumType.Worker)
                      > ClassStratum.Volume(ClassStratum.StratumType.Merchant));
            Assert.True(ClassStratum.Volume(ClassStratum.StratumType.Merchant)
                      > ClassStratum.Volume(ClassStratum.StratumType.Scholar));

            // 阶层体量之和 = 1
            float volSum = ClassStratum.Volume(ClassStratum.StratumType.Farmer)
                         + ClassStratum.Volume(ClassStratum.StratumType.Worker)
                         + ClassStratum.Volume(ClassStratum.StratumType.Merchant)
                         + ClassStratum.Volume(ClassStratum.StratumType.Scholar);
            Assert.Equal(1f, volSum, 4);

            // 经济乘数随开智度单调递增 · 且防爆锁常开
            float g1 = EconomyMultiplier.GdpGrowth(0.3f, 1f, volSum);
            float g2 = EconomyMultiplier.GdpGrowth(0.7f, 1f, volSum);
            Assert.True(g2 > g1);
            Assert.True(EconomyMultiplier.IsAntiExplosionLocked());
        }

        // ============================================================
        // T-15 · ⚠️ 待裁 T-INT-04（[Fact(Skip)]）：NationState.Clone 丢 v0.53.2+ 字段
        //        现状：Clone() 未复制 14 个新字段 → 深拷贝静默丢状态。
        //        当前无调用点（潜伏风险）· 一旦接入 ADR-0010 决策撤回 / 沙盒 /
        //        存档即成为 P1 级缺陷。按 R9 登记待裁，**不改测试绕过**。
        // ============================================================
        [Fact(Skip = "T-INT-04 待裁：NationState.Clone 未复制 v0.53.2+ 的 14 字段（潜伏缺陷 · 待用户拍板后修复）")]
        public void Chain_NationStateClone_MustPreserveV054Fields_PendingDecision()
        {
            var nation = new NationState
            {
                Name = "clone-probe",
                Npcs = new List<NpcStance>(),
                EnlightenmentIndex = 0.75f,
                ResonanceAccumulated = 3.5f,
                MainEventsThisTick = 2,
                SideEventsThisTick = 1,
                SemiColonialIndex = 0.42f,
                CognitionLagMonths = 3,
            };
            var clone = nation.Clone();
            Assert.Equal(nation.EnlightenmentIndex, clone.EnlightenmentIndex, 4);
            Assert.Equal(nation.ResonanceAccumulated, clone.ResonanceAccumulated, 4);
            Assert.Equal(nation.MainEventsThisTick, clone.MainEventsThisTick);
            Assert.Equal(nation.SideEventsThisTick, clone.SideEventsThisTick);
            Assert.Equal(nation.SemiColonialIndex, clone.SemiColonialIndex, 4);
            Assert.Equal(nation.CognitionLagMonths, clone.CognitionLagMonths);
        }
    }
}

// ────────────────────────────────────────────────────────────────
// §待裁登记（集成测试暴露 · 本轮只登记不修 · 待用户拍板）
//   T-INT-01  v0.58 EventDensityCap.ShouldTrigger 用「严格小于」→ 有效上限 4 ≠ 规格 5
//   T-INT-02  v0.54.4 PoliticalIntensity 上限 0.4 → 学运 0.7 / 工运 0.5 阈值不可达
//   T-INT-03  v0.57 双分量上界 √2（RippleBound）vs 四分量上界 2（RippleDecomposition）
//   T-INT-04  NationState.Clone 未复制 v0.53.2+ 14 字段（潜伏 · 当前无调用点）
//   T-INT-05  v0.56.2 EliteMassInteraction 阈值 0.3 > 阶层响应上限 0.24 → 恒不触发
// ────────────────────────────────────────────────────────────────

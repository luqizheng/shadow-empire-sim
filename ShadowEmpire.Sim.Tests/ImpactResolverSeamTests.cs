// ImpactResolverSeamTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// 「成败判定归游戏层」接缝的回归（用户 2026-09-25 拍板 · 方案 A）。
//
// 断言四件事：
//   S1 WorldTick 用的是**注入的** resolver，不是引擎内建的那个
//   S2 同一输入 + 两个不同 resolver -> 两个不同结论（判定权真在调用方）
//   S3 世界史记的是**注入 resolver 产出的**数字
//   S4 不注入 = 报错，**不静默退化**（引擎不提供默认实现）
//
// 本文件不读任何数据文件（control-manifest §二：引擎测试禁读数据文件）——
// TuningParams 与 resolver 都在测试代码内构造。

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 动作数值核算与成败判定的接缝（ADR-0003 D1.1 收严 · 方案 A）。
    /// </summary>
    public class ImpactResolverSeamTests
    {
        // ====================================================================
        // 测试替身：一个"游戏层实现"的最小样本
        // ====================================================================

        /// <summary>
        /// 脚本化 resolver —— **完全由调用方决定**数值与成败。
        ///
        /// 它的存在本身就是被测对象：若引擎仍在自己算，本类的返回值不会出现在结果里。
        /// </summary>
        private sealed class ScriptedResolver : IImpactResolver
        {
            private readonly string _verdict;
            private readonly string _outcome;
            private readonly float _hawkDelta;

            public int Calls;
            public readonly List<string> NationsSeen = new List<string>();

            public ScriptedResolver(string verdict, string outcome, float hawkDelta)
            {
                _verdict = verdict;
                _outcome = outcome;
                _hawkDelta = hawkDelta;
            }

            public ImpactResult ApplyImpact(NationState nation, ImpactEvent impact)
            {
                Calls++;
                NationsSeen.Add(nation.Name);

                float prevHawk = nation.FactionHawkPower;
                float prevDove = nation.FactionDovePower;
                nation.FactionHawkPower = prevHawk + _hawkDelta;

                return new ImpactResult
                {
                    NationName = nation.Name,
                    PrevHawk = prevHawk,
                    NewHawk = nation.FactionHawkPower,
                    PrevDove = prevDove,
                    NewDove = nation.FactionDovePower,
                    DeltaHawk = _hawkDelta,
                    DeltaDove = 0f,
                    Verdict = _verdict,
                    Outcome = _outcome,
                    Type = impact.Type,
                };
            }
        }

        // ====================================================================
        // 夹具
        // ====================================================================

        private static WorldState BuildWorld(float hawk, float dove)
        {
            var world = new WorldState(seed: 42);
            world.Nations["beiming"] = new NationState
            {
                Name = "beiming",
                MinPopSensitivity = 5f,
                FactionHawkPower = hawk,
                FactionDovePower = dove,
                Stability = 60f,
            };
            return world;
        }

        private static ImpactEvent Assassinate(string nationId)
        {
            return new ImpactEvent
            {
                Type = ImpactType.Assassination,
                TargetFaction = FactionType.Hawk,
                TargetNationId = nationId,
                Intensity = 100f,
                Source = EventSource.Player,
            };
        }

        // ====================================================================
        // S1 · 引擎用的是注入的 resolver
        // ====================================================================

        [Fact]
        public void S1_WorldTickUsesInjectedResolver()
        {
            var world = BuildWorld(hawk: 55f, dove: 45f);
            var resolver = new ScriptedResolver("game-layer-verdict", "game-layer-outcome", -10f);
            var tick = new WorldTick(world, new TuningParams(), resolver);

            var results = tick.ResolveTick(new List<ImpactEvent> { Assassinate("beiming") });

            Assert.Equal(1, resolver.Calls);
            Assert.Contains("beiming", resolver.NationsSeen);

            var r = Assert.Single(results);
            Assert.Equal("game-layer-verdict", r.Verdict);
            Assert.Equal("game-layer-outcome", r.Outcome);
            Assert.Equal(45f, r.NewHawk, 4);
        }

        // ====================================================================
        // S2 · 判定权真在调用方：同输入、不同 resolver -> 不同结论
        // ====================================================================

        [Fact]
        public void S2_TwoResolversProduceTwoDifferentConclusions()
        {
            var success = RunWith(new ScriptedResolver("succeeded", "target-dead", -12f));
            var failure = RunWith(new ScriptedResolver("failed", "target-escaped", +3f));

            Assert.NotEqual(success.Verdict, failure.Verdict);
            Assert.NotEqual(success.NewHawk, failure.NewHawk);

            // 关键：两个结论都不是引擎给的（引擎已不再持有判定入口）
            Assert.Equal("succeeded", success.Verdict);
            Assert.Equal("failed", failure.Verdict);
        }

        private static ImpactResult RunWith(ScriptedResolver resolver)
        {
            var world = BuildWorld(hawk: 55f, dove: 45f);
            var tick = new WorldTick(world, new TuningParams(), resolver);
            var results = tick.ResolveTick(new List<ImpactEvent> { Assassinate("beiming") });
            return Assert.Single(results);
        }

        // ====================================================================
        // S3 · 世界史记的是注入 resolver 产出的数字
        // ====================================================================

        [Fact]
        public void S3_HistoryRecordsTheInjectedResolversNumbers()
        {
            var world = BuildWorld(hawk: 55f, dove: 45f);
            var resolver = new ScriptedResolver("succeeded", "target-dead", -12f);
            var tick = new WorldTick(world, new TuningParams(), resolver);

            tick.ResolveTick(new List<ImpactEvent> { Assassinate("beiming") });

            var node = Assert.Single(tick.History.GetAllNodes());
            Assert.Equal("Assassination", node.EventType);
            Assert.Equal("55.0 -> 43.0", node.StateChanges["hawk"]);
            Assert.Equal("target-dead", node.StateChanges["outcome"]);
        }

        // ====================================================================
        // S4 · 不注入 = 报错（引擎不提供默认实现）
        // ====================================================================

        [Fact]
        public void S4_MissingResolverThrows_NoSilentFallback()
        {
            var world = BuildWorld(hawk: 55f, dove: 45f);

            var ex = Assert.Throws<ArgumentNullException>(
                () => new WorldTick(world, new TuningParams(), null));

            Assert.Equal("resolver", ex.ParamName);
        }

        // ====================================================================
        // S5 · 引擎自带的参考实现仍满足契约（可被游戏层换掉，但今天仍可用）
        // ====================================================================

        [Fact]
        public void S5_EngineReferenceImplementationStillSatisfiesTheContract()
        {
            IImpactResolver reference = new ImpactResolver(new TuningParams());
            var world = BuildWorld(hawk: 55f, dove: 45f);
            var tick = new WorldTick(world, new TuningParams(), reference);

            var results = tick.ResolveTick(new List<ImpactEvent> { Assassinate("beiming") });

            var r = Assert.Single(results);
            Assert.Equal("beiming", r.NationName);

            // 参考实现若不可用，KConfig 注入点（R5-C S-7）随之失效 —— 一并守护
            IImpactResolver withK = new ImpactResolver(new TuningParams(), new KConfig(KBracket.Low, 0.3f));
            Assert.NotNull(withK);
        }
    }
}

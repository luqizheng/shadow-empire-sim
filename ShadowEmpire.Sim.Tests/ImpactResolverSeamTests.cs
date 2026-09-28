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
            private readonly WorldState _world;

            public int Calls;
            public readonly List<string> NationsSeen = new List<string>();

            public ScriptedResolver(WorldState world, string verdict, string outcome, float hawkDelta)
            {
                _world = world;
                _verdict = verdict;
                _outcome = outcome;
                _hawkDelta = hawkDelta;
            }

            public ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact)
            {
                Calls++;
                // 2026-XX 抽象清理：引擎只传 ITarget —— 数值读取由宿主自己完成。
                // 真实宿主的 ImpactResolver 通过 _world.GetNation(nation.Id) 拿 nation 实例、
                // 反射读字段（条款值: fOW CurrentFactionHawkPower / ...）。
                // 本测试桩模拟这条路径:
                string name = nation?.Id ?? "unknown";
                NationsSeen.Add(name);

                var nationObj = _world.GetNation(name) as TestNationState;
                float prevHawk = nationObj != null ? nationObj.factionHawkPower : 0f;
                float prevDove = nationObj != null ? nationObj.factionDovePower : 0f;
                if (nationObj != null)
                {
                    nationObj.factionHawkPower = prevHawk + _hawkDelta;
                }

                return new ImpactResult
                {
                    NationName = name,
                    PrevHawk = prevHawk,
                    NewHawk = prevHawk + _hawkDelta,
                    PrevDove = prevDove,
                    NewDove = prevDove,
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
            var world = new TestWorldState(seed: 42);
            world.Nations["beiming"] = new TestNationState
            {
                Name = "beiming",
                minPopSensitivity = 5f,
                factionHawkPower = hawk,
                factionDovePower = dove,
                stability = 60f,
            };
            return world;
        }

        private static ImpactEvent Assassinate(string nationId)
        {
            return new ImpactEvent
            {
                // ImpactType.Assassination 已随「公共面纯化」迁出引擎。
                // sim 引擎侧改为 int（按枚举序数：Assassination=0）。具体语义由游戏侧定义。
                Type = 0,
                // FactionType.Hawk 已随「公共面纯化」迁出引擎，
                // sim 引擎侧改为 int（0 = Hawk / 1 = Dove）。
                TargetFaction = 0,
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
            var resolver = new ScriptedResolver(world, "game-layer-verdict", "game-layer-outcome", -10f);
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
            var success = RunWith(world => new ScriptedResolver(world, "succeeded", "target-dead", -12f));
            var failure = RunWith(world => new ScriptedResolver(world, "failed", "target-escaped", +3f));

            Assert.NotEqual(success.Verdict, failure.Verdict);
            Assert.NotEqual(success.NewHawk, failure.NewHawk);

            // 关键：两个结论都不是引擎给的（引擎已不再持有判定入口）
            Assert.Equal("succeeded", success.Verdict);
            Assert.Equal("failed", failure.Verdict);
        }

        private static ImpactResult RunWith(System.Func<WorldState, ScriptedResolver> factory)
        {
            var world = BuildWorld(hawk: 55f, dove: 45f);
            var resolver = factory(world);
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
            var resolver = new ScriptedResolver(world, "succeeded", "target-dead", -12f);
            var tick = new WorldTick(world, new TuningParams(), resolver);

            tick.ResolveTick(new List<ImpactEvent> { Assassinate("beiming") });

            var node = Assert.Single(tick.History.GetAllNodes());
            // impact.Type 已迁至 policy 端（int 协议字段）。
            // sim 引擎写入历史用 ToString() 整数值；具体语义由 policy 端消费。
            Assert.Equal("0", node.EventType);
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
    }
}

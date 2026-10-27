// ImpactResolverSeamTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// 「成败判定归游戏层」接缝的回归（用户 2026-09-25 拍板 · 方案 A）。
//
// 断言四件事：
//   S1 引擎用的是**注入的** resolver，不是引擎内建的那个
//   S2 同一输入 + 两个不同 resolver -> 两个不同结论（判定权真在调用方）
//   S3 世界史记的是**注入 resolver 产出的**数字
//   S4 不注入 = 报错，**不静默退化**（引擎不提供默认实现）
//
// ── 2026-09-30 · 改测 ImpactPipeline（ADR-0015）──────────────────────────
// 本文件原先全经由 `WorldTick` 驱动。`WorldTick` 已标记 [Obsolete]——
// 它是全仓孤儿，且其所属的 `WorldState` 栈**没有影响阶段接线**
// （`PerceptionDecisionLoop` 里没有任何东西调用 IImpactResolver）。
//
// 但**这条接缝本身没死**：它经由栈二的 `ImpactPipeline` 继续服役
// （活体调用方 `verify/ShadowEmpire.WarCore/Battle.cs`）。
// 所以这里**改测到活的那条路上**，而不是用 #pragma 压掉警告——
// 后者会让一条已死的路径继续看起来有覆盖。
//
// S4 的形状也变了：`ImpactPipeline` 构造期就拒 null（S-1 纪律），
// 而 `WorldTick` 曾经把 null 检查推迟到构造体内。两者都是"编译期/构造期抛错"，
// 断言的是同一个性质：**不静默退化**。
//
// 本文件不读任何数据文件（control-manifest §二：引擎测试禁读数据文件）——
// resolver 替身在测试代码内内联构造。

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
        /// <summary>主体 id。ITarget.Id 必须是数字串——ResolveTarget 只做 int.TryParse。</summary>
        private const int BeimingId = 7;
        private const string BeimingKey = "beiming";

        // ====================================================================
        // 测试替身
        // ====================================================================

        /// <summary>
        /// 脚本化 resolver —— **完全由调用方决定**数值与成败。
        ///
        /// 它的存在本身就是被测对象：若引擎仍在自己算，本类的返回值不会出现在结果里。
        ///
        /// <para>⚠ 栈二里 resolver **不持有引擎的世界**，它持有**调用方自己的状态对象**
        /// ——引擎只把 <see cref="ITarget"/>（只有 <c>Id</c>）递进来。</para>
        /// </summary>
        private sealed class ScriptedResolver : IImpactResolver
        {
            private readonly string _verdict;
            private readonly string _outcome;
            private readonly float _betaDelta;
            private readonly Dictionary<string, TestNationState> _nations;

            public int Calls;
            public readonly List<string> NationsSeen = new List<string>();

            public ScriptedResolver(
                Dictionary<string, TestNationState> nations,
                string verdict, string outcome, float hawkDelta)
            {
                _nations = nations;
                _verdict = verdict;
                _outcome = outcome;
                _betaDelta = hawkDelta;
            }

            public ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact)
            {
                Calls++;
                // 引擎只传 ITarget —— 数值读取与变化登记由调用方自己完成。
                // 真实调用方通过自己的 id→对象映射拿实例；本测试桩模拟这条路径：
                string key = ResolveKey(nation?.Id);
                NationsSeen.Add(key);

                TestNationState nationObj;
                _nations.TryGetValue(key, out nationObj);
                float prevBeta = nationObj != null ? nationObj.beta : 0f;
                float prevGamma = nationObj != null ? nationObj.gamma : 0f;
                if (nationObj != null)
                {
                    nationObj.beta = prevBeta + _betaDelta;
                }

                return new ImpactResult
                {
                    TargetId = key,
                    // 字段名由本测试桩自定 —— 引擎不提供字段名表（见通用性纪律）
                    Changes = new[]
                    {
                        new FieldChange("beta", prevBeta, prevBeta + _betaDelta),
                        new FieldChange("gamma", prevGamma, prevGamma),
                    },
                    Verdict = _verdict,
                    Outcome = _outcome,
                    Type = impact.Type,
                };
            }

            /// <summary>ITarget.Id 是数字串；这里把它映回调用方自己的键。</summary>
            private static string ResolveKey(string targetId)
            {
                if (targetId == BeimingKey) return BeimingKey;
                int n;
                if (int.TryParse(targetId, out n) && n == BeimingId) return BeimingKey;
                return "unknown";
            }
        }

        /// <summary>动作 → 冲击事件。Payload 里的目标 id 必须是数字串。</summary>
        private sealed class PassThroughTranslator : IActionTranslator
        {
            public ImpactEvent Translate(ResolvedAction action, WorldView view)
            {
                return new ImpactEvent
                {
                    Type = 0,
                    TargetId = action.Schema,          // 数字串
                    Intensity = 100f,
                    Source = EventSource.Player,
                    Description = action.Payload,
                };
            }
        }

        /// <summary>int agentId → ITarget。Id 必须是数字串（ResolveTarget 的前提）。</summary>
        private sealed class ScriptedTargetLookup : ITargetLookup
        {
            private readonly Dictionary<int, ITarget> _byId = new Dictionary<int, ITarget>();
            public int Misses;

            public ScriptedTargetLookup()
            {
                _byId[BeimingId] = new TestTarget(BeimingId.ToString());
            }

            public ITarget Get(int agentId)
            {
                ITarget t;
                if (_byId.TryGetValue(agentId, out t)) return t;
                Misses++;
                return null;
            }
        }

        // ====================================================================
        // 夹具
        // ====================================================================

        private static Dictionary<string, TestNationState> BuildNations()
        {
            return new Dictionary<string, TestNationState>
            {
                {
                    BeimingKey, new TestNationState
                    { Id = BeimingKey, alpha = 5f, beta = 55f, gamma = 45f, delta = 60f }
                },
            };
        }

        private static ResolvedAction Assassinate()
        {
            return new ResolvedAction
            {
                ActionId = 1, AgentId = BeimingId, Seq = 0,
                Schema = BeimingId.ToString(), Payload = "assassinate",
            };
        }

        /// <summary>跑一批动作，返回结算结果（模拟 SimLoop.RunImpact 的那一段）。</summary>
        private static ImpactPipeline.ImpactBatchResult Resolve(
            IImpactResolver resolver, out ScriptedTargetLookup lookup)
        {
            var world = new SimWorld(42);
            var translator = new PassThroughTranslator();
            lookup = new ScriptedTargetLookup();
            var pipeline = new ImpactPipeline(world, translator, resolver, lookup);
            return pipeline.ResolveBatch(new List<ResolvedAction> { Assassinate() });
        }

        // ====================================================================
        // S1 · 引擎用的是注入的 resolver
        // ====================================================================

        [Fact]
        public void S1_PipelineUsesInjectedResolver()
        {
            var nations = BuildNations();
            var resolver = new ScriptedResolver(nations, "game-layer-verdict", "game-layer-outcome", -10f);
            ScriptedTargetLookup lookup;
            var batch = Resolve(resolver, out lookup);

            Assert.Equal(1, resolver.Calls);
            Assert.Contains(BeimingKey, resolver.NationsSeen);
            Assert.Equal(0, lookup.Misses);

            var r = Assert.Single(batch.Results);
            Assert.Equal("game-layer-verdict", r.Verdict);
            Assert.Equal("game-layer-outcome", r.Outcome);
            Assert.Equal(45f, r.Changes[0].After, 4);
        }

        // ====================================================================
        // S2 · 判定权真在调用方：同输入、不同 resolver -> 不同结论
        // ====================================================================

        [Fact]
        public void S2_TwoResolversProduceTwoDifferentConclusions()
        {
            var success = RunWith(nations =>
                new ScriptedResolver(nations, "succeeded", "target-dead", -12f));
            var failure = RunWith(nations =>
                new ScriptedResolver(nations, "failed", "target-escaped", +3f));

            Assert.NotEqual(success.Verdict, failure.Verdict);
            Assert.NotEqual(success.Changes[0].After, failure.Changes[0].After);

            // 关键：两个结论都不是引擎给的（引擎已不再持有判定入口）
            Assert.Equal("succeeded", success.Verdict);
            Assert.Equal("failed", failure.Verdict);
        }

        private static ImpactResult RunWith(Func<Dictionary<string, TestNationState>, ScriptedResolver> factory)
        {
            ScriptedTargetLookup lookup;
            var batch = Resolve(factory(BuildNations()), out lookup);
            return Assert.Single(batch.Results);
        }

        // ====================================================================
        // S3 · 世界史记的是注入 resolver 产出的数字
        // ====================================================================

        [Fact]
        public void S3_HistoryRecordsTheInjectedResolversNumbers()
        {
            var nations = BuildNations();
            var resolver = new ScriptedResolver(nations, "succeeded", "target-dead", -12f);

            var world = new SimWorld(42);
            var pipeline = new ImpactPipeline(
                world, new PassThroughTranslator(), resolver, new ScriptedTargetLookup());
            pipeline.ResolveBatch(new List<ResolvedAction> { Assassinate() });

            // 成败事实：理由就是**注入 resolver 的判定语**
            var resolved = Assert.IsType<ActionResolvedFact>(Assert.Single(Find(world, f => f is ActionResolvedFact)));
            Assert.True(resolved.Succeeded);
            Assert.Equal("succeeded", resolved.Reason);

            // 键来自调用方的 ImpactResult.Changes —— 引擎不产生任何预设词汇。
            // 本替身把 beta 的变化登记为 "beta"，历史里就出现 "beta"，
            // 而不再是引擎写死的 "hawk"。
            // gamma 前后同值（45 → 45），按契约**不写行**。
            var change = Assert.IsType<StateChangedFact>(Assert.Single(Find(world, f => f is StateChangedFact)));
            Assert.Equal("entities." + BeimingKey + ".beta", change.SubjectPath);
            Assert.Equal(MutationOp.Set, change.Op);

            // 载荷是 f32 的**位模式**——引擎不解释，只提供稳定的槽位
            Assert.Equal("f32.v1", change.Value.Schema);
            Assert.Equal(4, change.Value.SizeBytes);
            float written = BitConverter.Int32BitsToSingle((int)change.Value.ContentId);
            Assert.Equal(43f, written, 3);
        }

        private static List<WorldFact> Find(SimWorld world, Func<WorldFact, bool> predicate)
        {
            var list = new List<WorldFact>();
            foreach (var f in world.History)
            {
                if (predicate(f)) list.Add(f);
            }
            return list;
        }

        // ====================================================================
        // S4 · 不注入 = 报错（引擎不提供默认实现）
        // ====================================================================

        [Fact]
        public void S4_MissingResolverThrows_NoSilentFallback()
        {
            var world = new SimWorld(42);
            var translator = new PassThroughTranslator();
            var lookup = new ScriptedTargetLookup();

            // 构造期即抛 —— S-1 纪律「不注入 = 编译不过」的运行期孪生
            Assert.Throws<ArgumentNullException>(() =>
                new ImpactPipeline(world, translator, null, lookup));
            Assert.Throws<ArgumentNullException>(() =>
                new ImpactPipeline(world, null, new ScriptedResolver(BuildNations(), "v", "o", 0f), lookup));
        }
    }
}

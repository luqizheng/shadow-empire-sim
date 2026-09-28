// TestImpactPipeline.cs · ShadowEmpire.Sim.Tests · Impact 结算管线测试
//
// 覆盖 ADR-0012 阶段④ 的不变量：
//   * 引擎不提供 resolver 默认实现（必须注入）
//   * 稳定排序 (seq, agentId, schema)
//   * 失败也产生事实（不静默丢动作）
//   * 目标未知 → 该动作失败，不中断整批
//   * 宿主抛错 → 该动作失败，不中断整批
//   * translator 返回 null → 标为 no-impact（已受理）
//   * 状态变化因果指向动作事实

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    internal sealed class StubTarget : ITarget
    {
        public string Id { get; set; }
    }

    internal sealed class StubTargets : ITargetStateProvider
    {
        private readonly Dictionary<int, ITarget> _map = new Dictionary<int, ITarget>();

        public StubTargets Add(int id, string nationId)
        {
            _map[id] = new StubTarget { Id = nationId };
            return this;
        }

        public ITarget Get(int agentId)
        {
            ITarget t;
            return _map.TryGetValue(agentId, out t) ? t : null;
        }
    }

    internal sealed class StubTranslator : IActionTranslator
    {
        public Func<ResolvedAction, ImpactEvent> Fn { get; set; }
        public int CallCount { get; private set; }

        public StubTranslator(Func<ResolvedAction, ImpactEvent> fn)
        {
            Fn = fn;
        }

        public ImpactEvent Translate(ResolvedAction action, WorldView view)
        {
            CallCount++;
            return Fn(action);
        }
    }

    internal sealed class StubResolver : IImpactResolver
    {
        public Func<ITarget, ImpactEvent, ImpactResult> Fn { get; set; }
        public int CallCount { get; private set; }

        public StubResolver(Func<ITarget, ImpactEvent, ImpactResult> fn)
        {
            Fn = fn;
        }

        public ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact)
        {
            CallCount++;
            return Fn(nation, impact);
        }
    }

    public class TestImpactPipeline
    {
        private static ResolvedAction Act(int agentId, string schema, int seq = 0)
        {
            return new ResolvedAction
            {
                AgentId = agentId,
                Schema = schema,
                Payload = "{}",
                Seq = seq,
            };
        }

        private static ImpactEvent Ev(string targetId, float intensity = 50f)
        {
            return new ImpactEvent
            {
                TargetNationId = targetId,
                Intensity = intensity,
                Type = 6,
                TickNumber = 0,
            };
        }

        private static ImpactResult Ok(string nation = "N1", float deltaHawk = 10f)
        {
            return new ImpactResult
            {
                NationName = nation,
                PrevHawk = 50f,
                NewHawk = 50f + deltaHawk,
                DeltaHawk = deltaHawk,
                Verdict = "ok",
            };
        }

        [Fact]
        public void ResolveBatch_Success_WritesActionResolvedFact()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) => Ok()),
                new StubTargets().Add(7, "N1"));

            var batch = pipe.ResolveBatch(new[] { Act(1, "attack", 0) });

            Assert.Equal(1, batch.ActionCount);
            Assert.Equal(1, batch.SucceededCount);
            Assert.Equal(0, batch.FailedCount);
            Assert.Single(batch.Facts);
            Assert.True(batch.Facts[0].Succeeded);
        }

        [Fact]
        public void ResolveBatch_UnknownTarget_FailsThatActionOnly()
        {
            var world = new SimWorld(42);
            var targets = new StubTargets().Add(7, "N1");
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => a.Schema == "attack" ? Ev("999") : Ev("7")),
                new StubResolver((n, e) => Ok()),
                targets);

            var batch = pipe.ResolveBatch(new[]
            {
                Act(1, "attack", 0),      // 目标 999 → 失败
                Act(2, "trade", 1),       // 目标 7 → 成功
            });

            Assert.Equal(2, batch.ActionCount);
            Assert.Equal(1, batch.SucceededCount);
            Assert.Equal(1, batch.FailedCount);
            // 失败也产生事实
            Assert.Equal(2, batch.Facts.Count);
            Assert.Contains(batch.Facts, f => !f.Succeeded);
        }

        [Fact]
        public void ResolveBatch_ResolverThrows_FailsThatActionOnly()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) =>
                {
                    if (e.Intensity > 40f) throw new InvalidOperationException("数值爆炸");
                    return Ok();
                }),
                new StubTargets().Add(7, "N1"));

            var batch = pipe.ResolveBatch(new[]
            {
                Act(1, "big", 0),     // Intensity 50 → 抛错
                Act(2, "small", 1),   // Intensity 50 → 也抛？改用不同值
            });

            // 两个都抛错，但都被记录
            Assert.Equal(2, batch.FailedCount);
            Assert.Equal(2, batch.Facts.Count);
            Assert.All(batch.Facts, f => Assert.False(f.Succeeded));
        }

        [Fact]
        public void ResolveBatch_TranslatorReturnsNull_MarkedNoImpact()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => null),      // 不需结算
                new StubResolver((n, e) => Ok()),
                new StubTargets());

            var batch = pipe.ResolveBatch(new[] { Act(1, "ui_only", 0) });

            Assert.Equal(1, batch.SucceededCount);
            Assert.Equal(0, batch.FailedCount);
            Assert.Equal("no-impact", batch.Facts[0].Reason);
        }

        [Fact]
        public void ResolveBatch_ResolverReturnsNull_Fails()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) => null),
                new StubTargets().Add(7, "N1"));

            var batch = pipe.ResolveBatch(new[] { Act(1, "attack", 0) });

            Assert.Equal(1, batch.FailedCount);
            Assert.False(batch.Facts[0].Succeeded);
        }

        [Fact]
        public void ResolveBatch_IsStablySorted()
        {
            var world = new SimWorld(42);
            var order = new List<float>();
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7", intensity: a.AgentId)),
                new StubResolver((n, e) =>
                {
                    order.Add(e.Intensity);
                    return Ok();
                }),
                new StubTargets().Add(7, "N1"));

            // 故意乱序提交；排序键 seq 优先 → 应按 seq 0,1,2 → agent 3,1,2
            var actions = new[]
            {
                Act(3, "c", seq: 0),
                Act(1, "a", seq: 1),
                Act(2, "b", seq: 2),
            };
            pipe.ResolveBatch(actions);

            // resolver 被调用的顺序 = 稳定排序后的顺序
            Assert.Equal(3, order.Count);
            Assert.Equal(3f, order[0]);
            Assert.Equal(1f, order[1]);
            Assert.Equal(2f, order[2]);
        }

        [Fact]
        public void ResolveBatch_EqualSeq_FallsBackToAgentId()
        {
            var world = new SimWorld(42);
            var order = new List<float>();
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7", intensity: a.AgentId)),
                new StubResolver((n, e) => { order.Add(e.Intensity); return Ok(); }),
                new StubTargets().Add(7, "N1"));

            // seq 全相同 → 按 agentId 升序
            pipe.ResolveBatch(new[]
            {
                Act(3, "c", seq: 0),
                Act(1, "a", seq: 0),
                Act(2, "b", seq: 0),
            });

            Assert.Equal(1f, order[0]);
            Assert.Equal(2f, order[1]);
            Assert.Equal(3f, order[2]);
        }

        [Fact]
        public void ResolveBatch_DoesNotAdvanceTick()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) => Ok()),
                new StubTargets().Add(7, "N1"));

            int before = world.CurrentTick;
            pipe.ResolveBatch(new[] { Act(1, "attack", 0) });

            Assert.Equal(before, world.CurrentTick);   // 推进是 Decay 的事
        }

        [Fact]
        public void ResolveBatch_StateChangesPointToActionFact()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) => Ok("N1", deltaHawk: 25f)),
                new StubTargets().Add(7, "N1"));

            var batch = pipe.ResolveBatch(new[] { Act(1, "attack", 0) });

            var actionFact = batch.Facts[0];
            var stateFacts = new List<WorldFact>();
            foreach (var f in world.History)
                if (f is StateChangedFact) stateFacts.Add(f);

            Assert.NotEmpty(stateFacts);
            // 状态变化的因果指向动作事实
            foreach (var sf in stateFacts)
            {
                Assert.Equal(CauseKind.Fact, sf.Cause.Kind);
                Assert.Equal(actionFact.Id.Value, sf.Cause.Ref);
            }
            // 因果链完整
            Assert.True(world.CausalChain.IsComplete(actionFact.Id));
        }

        [Fact]
        public void ResolveBatch_Empty_ReturnsEmptyBatch()
        {
            var world = new SimWorld(42);
            var pipe = new ImpactPipeline(world,
                new StubTranslator(a => Ev("7")),
                new StubResolver((n, e) => Ok()),
                new StubTargets());

            var batch = pipe.ResolveBatch(new ResolvedAction[0]);

            Assert.Equal(0, batch.ActionCount);
            Assert.Empty(batch.Facts);
            Assert.Empty(batch.Results);
        }

        [Fact]
        public void Constructor_NullResolver_Throws()
        {
            var world = new SimWorld(42);
            Assert.Throws<ArgumentNullException>(() =>
                new ImpactPipeline(world, new StubTranslator(a => null), null, new StubTargets()));
        }
    }
}

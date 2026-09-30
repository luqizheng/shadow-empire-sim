// TestSimLoopCouncil.cs · ShadowEmpire.Sim.Tests · 编排循环与朝会状态机测试
//
// 覆盖 docs/engine/05-sim-loop.md §3.6 的不变量：
//   * 朝会开始 tick 不变、view 冻结、AI 战略同步启动
//   * 玩家提交后等 AI 完成
//   * PRNG 域分离
//   * 阶段顺序
//   * LlmCapable 硬过滤

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>测试桩 agent。</summary>
    internal sealed class StubAgent : IAgent, ILlmCapableAgent
    {
        public int Id { get; set; }
        public BehaviorCatalog Catalog { get; } = new BehaviorCatalog();
        public SimRNG RngStream { get; }
        public bool LlmCapable { get; set; }
        public bool IsPlayer { get; set; }

        public StubAgent(int id, bool llmCapable = false, bool isPlayer = false)
        {
            Id = id;
            LlmCapable = llmCapable;
            IsPlayer = isPlayer;
            RngStream = new SimRNG(42, "agent." + id);
        }

        public void OnPerception(PerceptionEvent evt) { }
        public void TickIntent(int tick) { }
    }

    /// <summary>测试桩 cadence：可控挂起与触发条件。</summary>
    internal sealed class StubCadence : IStrategicCadence
    {
        public int StrategicIntervalTicks { get; set; } = 7;
        public bool Suspend { get; set; } = true;
        public bool AlwaysTrigger { get; set; } = true;
        public int TriggerCallCount { get; private set; }

        public bool IsPlayerSuspended(int tick) => Suspend;

        public bool ShouldRunStrategic(int agentId, WorldView view)
        {
            TriggerCallCount++;
            return AlwaysTrigger;
        }

        // C# 9 下接口默认方法不会被继承 —— 显式转发
        public bool IsStrategicTick(int tick)
        {
            if (StrategicIntervalTicks <= 0)
                throw new SimConfigurationException(
                    $"StrategicIntervalTicks must be positive, got {StrategicIntervalTicks}");
            return tick % StrategicIntervalTicks == 0;
        }
    }

    /// <summary>测试桩战略调度器：记录被调用的主体，异步返回固定动作。</summary>
    internal sealed class StubStrategicScheduler : IStrategicScheduler
    {
        public List<int> ReceivedAgents { get; } = new List<int>();
        public int CallCount { get; private set; }
        public TimeSpan Delay { get; set; } = TimeSpan.Zero;

        public async Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
            IReadOnlyList<IAgent> candidates, SimWorld world, CancellationToken ct)
        {
            CallCount++;
            var result = new SortedDictionary<int, IReadOnlyList<ResolvedAction>>();

            foreach (var a in candidates)
            {
                ReceivedAgents.Add(a.Id);
            }

            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, ct).ConfigureAwait(false);

            foreach (var a in candidates)
            {
                result[a.Id] = new[]
                {
                    new ResolvedAction { AgentId = a.Id, Schema = "strategic_move", Payload = "{}" }
                };
            }
            return result;
        }
    }

    public class TestSimLoopCouncil
    {
        private sealed class Rig
        {
            public SimWorld World;
            public SimLoop Loop;
            public StubStrategicScheduler Strategic;
            public StubCadence Cadence;
            public AgentRegistry Registry;
        }

        private static Rig MakeRig(int agentCount = 3, int llmCount = 2)
        {
            var world = new SimWorld(42);
            var queue = new InFlightQueue(world);
            var planner = new StubRoutePlanner();
            var router = new EventRouter(world, queue, planner, 42);
            router.BeginTick(0);

            var agents = new List<IAgent>();
            for (int i = 1; i <= agentCount; i++)
                agents.Add(new StubAgent(i, llmCapable: i <= llmCount));

            var registry = new AgentRegistry(agents, new DefaultSimLoopConfig());
            var submitter = new ActionSubmitter();
            submitter.BeginTick(0);
            var cache = new TickScopedViewCache();
            var cadence = new StubCadence();
            var strategic = new StubStrategicScheduler();

            var drivers = new Dictionary<int, IAiDriver>();
            for (int i = 1; i <= agentCount; i++)
                drivers[i] = new BuiltinAiDriver(i, new IBehaviorNode[] { new IdleNode() });

            var loop = new SimLoop(world, router, registry, submitter, cache,
                cadence, strategic, drivers);

            return new Rig
            {
                World = world,
                Loop = loop,
                Strategic = strategic,
                Cadence = cadence,
                Registry = registry,
            };
        }

        [Fact]
        public async Task StepAsync_AdvancesTick()
        {
            var rig = MakeRig();
            int before = rig.World.CurrentTick;

            await rig.Loop.StepAsync();

            Assert.Equal(before + 1, rig.World.CurrentTick);
        }

        [Fact]
        public async Task StepAsync_ProducesActionResolvedFacts()
        {
            var rig = MakeRig(agentCount: 2, llmCount: 0);
            await rig.Loop.StepAsync();

            // 每个 agent 产出 no_op → 一条 ActionResolvedFact each
            Assert.Equal(2, rig.World.FactCount);
        }

        [Fact]
        public void CouncilStart_FreezesView_AndHoldsTick()
        {
            var rig = MakeRig();
            int tickBefore = rig.World.CurrentTick;

            rig.Loop.SuspendForCouncil();

            Assert.Equal(SimLoopState.Suspended, rig.Loop.State);
            Assert.Equal(tickBefore, rig.World.CurrentTick);   // tick 不变
            Assert.True(rig.World.IsCouncilFrozen);
        }

        [Fact]
        public void CouncilStart_TriggersStrategicImmediately()
        {
            var rig = MakeRig(agentCount: 3, llmCount: 2);
            rig.Loop.SuspendForCouncil();

            // 同步启动 —— 不等玩家
            Assert.Equal(1, rig.Strategic.CallCount);
            // 只有 LlmCapable 的 2 个主体进候选
            Assert.Equal(2, rig.Strategic.ReceivedAgents.Count);
            Assert.Contains(1, rig.Strategic.ReceivedAgents);
            Assert.Contains(2, rig.Strategic.ReceivedAgents);
            Assert.DoesNotContain(3, rig.Strategic.ReceivedAgents);
        }

        [Fact]
        public void CouncilStart_ViewStaysFrozen_WhileAiRuns()
        {
            var rig = MakeRig(agentCount: 1, llmCount: 1);
            rig.Loop.SuspendForCouncil();
            Assert.True(rig.World.IsCouncilFrozen);

            var frozenHash = rig.World.View.ComputeHash();

            // AI 战略期间追加事实（模拟 AI 决策落地）
            rig.World.Append(new RelationChangedFact(rig.World.NextFactId(),
                rig.World.CurrentTick, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            // view 内容仍是冻结快照（AI 决策不污染玩家正在读的世界）
            Assert.True(rig.World.IsCouncilFrozen);
            Assert.Equal(frozenHash, rig.World.View.ComputeHash());
            Assert.Null(rig.World.View.Relation(1, 2));

            // 朝会结束 + 推进 → AI 决策才可见
            rig.World.EndCouncil();
            rig.World.Advance();
            Assert.Equal("hostile", rig.World.View.Relation(1, 2).Kind);
        }

        [Fact]
        public async Task Council_PlayerSubmitThenAwaitAi()
        {
            var rig = MakeRig(agentCount: 2, llmCount: 2);
            rig.Strategic.Delay = TimeSpan.FromMilliseconds(30);

            rig.Loop.SuspendForCouncil();
            Assert.Equal(SimLoopState.Suspended, rig.Loop.State);

            rig.Loop.PlayerSubmit(new[]
            {
                new ResolvedAction { AgentId = 1, Schema = "player_move", Payload = "{}" }
            });
            Assert.Equal(SimLoopState.AwaitingAi, rig.Loop.State);

            bool gotAi = await rig.Loop.WaitForStrategicCompletionAsync(CancellationToken.None);
            Assert.True(gotAi);

            // Impact 落地：玩家 1 条 + AI 2 条 = 3 条事实
            var facts = rig.Loop.RunImpact();
            Assert.Equal(3, facts.Count);
        }

        [Fact]
        public void Council_NoStrategicGame_WorksWithoutScheduler()
        {
            var world = new SimWorld(42);
            var queue = new InFlightQueue(world);
            var router = new EventRouter(world, queue, new StubRoutePlanner(), 42);
            router.BeginTick(0);

            var registry = new AgentRegistry(
                new List<IAgent> { new StubAgent(1) }, new DefaultSimLoopConfig());
            var submitter = new ActionSubmitter();
            submitter.BeginTick(0);

            var loop = new SimLoop(world, router, registry, submitter,
                new TickScopedViewCache(), new StubCadence(), null,
                new Dictionary<int, IAiDriver>
                {
                    [1] = new BuiltinAiDriver(1, new IBehaviorNode[] { new IdleNode() })
                });

            loop.SuspendForCouncil();
            Assert.Equal(SimLoopState.Suspended, loop.State);

            loop.PlayerSubmit(new ResolvedAction[0]);
            Assert.Equal(SimLoopState.AwaitingAi, loop.State);
        }

        [Fact]
        public void PlayerSubmit_OutsideCouncil_Throws()
        {
            var rig = MakeRig();
            Assert.Throws<SimConfigurationException>(() =>
                rig.Loop.PlayerSubmit(new ResolvedAction[0]));
        }

        [Fact]
        public void CouncilStart_Twice_Throws()
        {
            var rig = MakeRig();
            rig.Loop.SuspendForCouncil();
            Assert.Throws<SimConfigurationException>(() =>
                rig.Loop.SuspendForCouncil());
        }

        // =================================================================
        // 状态机出口（ADR-0012 D4 / §4 时序图的 EndCouncil）
        //
        // 回归背景：状态机此前**只有** Running → Suspended → AwaitingAi 两条边，
        // 没有任何路径把 _state 写回 Running。于是第一次朝会之后
        // StepAsync 与 SuspendForCouncil 永久抛 SimConfigurationException ——
        // 一个 SimLoop 实例一生只开得成一次朝会。
        // =================================================================

        [Fact]
        public async Task EndCouncil_ReturnsToRunning_SoASecondCouncilCanStart()
        {
            var rig = MakeRig(agentCount: 2, llmCount: 2);

            for (int round = 0; round < 2; round++)
            {
                rig.Loop.SuspendForCouncil();
                Assert.Equal(SimLoopState.Suspended, rig.Loop.State);
                Assert.True(rig.World.IsCouncilFrozen);

                rig.Loop.PlayerSubmit(new[]
                {
                    new ResolvedAction { AgentId = 1, Schema = "player_move", Payload = "{}" }
                });
                Assert.Equal(SimLoopState.AwaitingAi, rig.Loop.State);

                Assert.True(await rig.Loop.WaitForStrategicCompletionAsync(CancellationToken.None));
                rig.Loop.RunImpact();

                rig.Loop.EndCouncil();
                Assert.Equal(SimLoopState.Running, rig.Loop.State);
                Assert.False(rig.World.IsCouncilFrozen);

                rig.Loop.RunDecay();
            }

            // 两轮朝会后 tick 推进了两次 —— 同一个 SimLoop 实例
            Assert.Equal(2, rig.World.CurrentTick);
        }

        [Fact]
        public async Task EndCouncil_ThenStepAsync_AdvancesAgain()
        {
            // 无战略层的游戏：朝会 → 收尾 → 回到常规推进。此前第二步必抛异常。
            var rig = MakeRig(agentCount: 1, llmCount: 0);

            rig.Loop.SuspendForCouncil();
            rig.Loop.PlayerSubmit(new ResolvedAction[0]);
            await rig.Loop.WaitForStrategicCompletionAsync(CancellationToken.None);
            rig.Loop.EndCouncil();

            int before = rig.World.CurrentTick;
            await rig.Loop.StepAsync();
            Assert.Equal(before + 1, rig.World.CurrentTick);
        }

        [Fact]
        public void EndCouncil_WhileRunning_Throws()
        {
            // 不静默降级：没有朝会可结束时必须报错
            var rig = MakeRig();
            Assert.Throws<SimConfigurationException>(() => rig.Loop.EndCouncil());
        }

        [Fact]
        public void StrategicTick_UsesHostCadence()
        {
            var cadence = new StubCadence { StrategicIntervalTicks = 7 };
            Assert.True(cadence.IsStrategicTick(0));
            Assert.True(cadence.IsStrategicTick(7));
            Assert.True(cadence.IsStrategicTick(14));
            Assert.False(cadence.IsStrategicTick(3));
        }

        [Fact]
        public void StrategicTick_NonPositiveInterval_Throws()
        {
            var cadence = new StubCadence { StrategicIntervalTicks = 0 };
            Assert.Throws<SimConfigurationException>(() => cadence.IsStrategicTick(1));
        }

        [Fact]
        public void TriggerCondition_False_MeansNoStrategicRun()
        {
            var rig = MakeRig(agentCount: 3, llmCount: 3);
            rig.Cadence.AlwaysTrigger = false;

            rig.Loop.SuspendForCouncil();

            // 触发条件为 false → 候选为空 → 不调 LLM
            Assert.Equal(0, rig.Strategic.CallCount);
        }

        [Fact]
        public void PrngDomains_AreSeparated()
        {
            var tactical = new SimRNG(42, "decision-tactical");
            var strategic = new SimRNG(42, "decision-strategic");

            var t = new float[5];
            var s = new float[5];
            for (int i = 0; i < 5; i++) { t[i] = tactical.NextFloat(0, 1); s[i] = strategic.NextFloat(0, 1); }

            // 序列不同（域隔离生效）
            Assert.NotEqual(t[0], s[0]);
        }

        [Fact]
        public async Task RunImpact_WithoutPipeline_UsesSkeletonAccounting()
        {
            var rig = MakeRig(agentCount: 2, llmCount: 0);
            await rig.Loop.StepAsync();
            // 2 个 no_op → 2 条 ActionResolvedFact，全部 succeeded
            Assert.Equal(2, rig.World.FactCount);
        }

        [Fact]
        public async Task RunImpact_WithPipeline_GoesThroughHostSeams()
        {
            var world = new SimWorld(42);
            var queue = new InFlightQueue(world);
            var router = new EventRouter(world, queue, new StubRoutePlanner(), 42);
            router.BeginTick(0);

            var registry = new AgentRegistry(
                new List<IAgent> { new StubAgent(1) }, new DefaultSimLoopConfig());
            var submitter = new ActionSubmitter();
            submitter.BeginTick(0);

            // 调用方接缝：no_op 不需结算 → translator 返回 null
            int resolverCalls = 0;
            var pipeline = new ImpactPipeline(world,
                new StubTranslator(a => null),
                new StubResolver((n, e) => { resolverCalls++; return new ImpactResult(); }),
                new StubTargets());

            var loop = new SimLoop(world, router, registry, submitter,
                new TickScopedViewCache(), new StubCadence(), null,
                new Dictionary<int, IAiDriver>
                {
                    [1] = new BuiltinAiDriver(1, new IBehaviorNode[] { new IdleNode() })
                },
                pipeline);

            await loop.StepAsync();

            // 走的是 pipeline：translator 返回 null → no-impact
            Assert.Equal(1, world.FactCount);
            Assert.Equal(0, resolverCalls);       // 无冲击，不调 resolver
        }
    }
}
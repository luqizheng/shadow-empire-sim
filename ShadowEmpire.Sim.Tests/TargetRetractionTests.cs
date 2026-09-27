// TargetRetractionTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// ADR-0019（决策目标消失撤回）+ S-E-11（同日互相影响）+ S-D-06（假消息）的引擎侧回归。
//
// 对应用户 2026-09-25 口述的三条承重墙：
//   G1/G3 目标无效 → "实际事件"无效（**不依赖手写条件** · 自动门）
//   G4/G5 被驱逐 / 出走 → 交玩家选择
//   G6    派生事件不回撤（ADR-0019 D5 · 公理 5）
//   G7    **但是消息是可以传的**（目标状态与投递零耦合）
//   G8    假消息不改世界真值（"甲已离开，去了海外"）

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class TargetRetractionTests
    {
        // ====================================================================
        // 夹具
        // ====================================================================

        private sealed class Fixture
        {
            public WorldState World { get; private set; }
            public WorldHistory History { get; private set; }
            public WorldStateReader Reader { get; private set; }
            public SimpleGameCalendar Calendar { get; private set; }
            public EventEngine Engine { get; private set; }
            public Dictionary<string, RetractionTrigger> Triggers { get; private set; }
            public ScriptedTargetStates TargetStates { get; private set; }

            public static Fixture Build()
            {
                var f = new Fixture();
                f.World = new WorldState(seed: 42);
                f.History = new WorldHistory();
                f.Calendar = new SimpleGameCalendar();
                f.Reader = new WorldStateReader(f.World, f.Calendar);

                f.World.Nations["beiming"] = new NationState
                {
                    Name = "beiming",
                    MinPopSensitivity = 5f,
                    FactionHawkPower = 55f,
                    FactionDovePower = 45f,
                    Stability = 60f,
                };

                f.Triggers = new Dictionary<string, RetractionTrigger>();
                f.TargetStates = new ScriptedTargetStates(f.Triggers);

                f.Engine = new EventEngine(
                    f.World, f.History, f.Reader, f.Calendar,
                    f.TargetStates, new EntityRegistry());
                return f;
            }

            /// <summary>世界真值：某目标现在是什么状态（None = 有效）。</summary>
            public void SetTargetState(string targetId, RetractionTrigger trigger)
            {
                Triggers[targetId] = trigger;
            }

            public PendingOccurrence Submit(
                int scheduledDay, string targetId,
                RevalidationMode revalMode = RevalidationMode.None)
            {
                return Engine.SubmitResolution(MakeResolution(scheduledDay, targetId, revalMode));
            }
        }

        private static Resolution MakeResolution(
            int scheduledDay, string targetId,
            RevalidationMode revalMode = RevalidationMode.None)
        {
            return new Resolution
            {
                ResolvedDay = 0,
                ScheduledDay = scheduledDay,
                Initiator = new SubjectRef(RefKind.SimEngine, "seed"),
                Targets = new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, targetId, TargetRole.Primary, 1.0),
                },
                // ★ 刻意留空条件：目标门必须**不依赖**手写条件也能生效
                Conditions = new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = revalMode,
                },
                Skeleton = new EventSkeleton
                {
                    EventType = "Assassination",
                    Secrecy = 1,
                    Level = 3,
                    Description = "针对 " + targetId,
                },
                Outcome = ResolutionOutcome.Passed,
                Status = ResolutionStatus.Waiting,
                OriginLayer = AgentLayer.SimEngine,
            };
        }

        private static List<CausalNode> NodesOfType(WorldHistory h, string type)
        {
            var list = new List<CausalNode>();
            foreach (var n in h.GetAllNodes())
            {
                if (n.EventType == type) list.Add(n);
            }
            return list;
        }

        // ====================================================================
        // G1 · 目标死亡 → 执行日自动撤回（**且不依赖任何手写条件**）
        // ====================================================================

        [Fact]
        public void G1_DeadTarget_AutoCancelsAtExecutionDay_WithoutAnyCondition()
        {
            var f = Fixture.Build();

            // RevalidationMode.None = 连条件重算都不做 —— 门必须独立生效
            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia", revalMode: RevalidationMode.None);
            Assert.NotNull(p);

            // 提交时目标还有效；到执行日之间才死 —— 这正是"检查点 3"要抓的情形
            f.SetTargetState("npc_jia", RetractionTrigger.TargetDeath);

            var produced = f.Engine.AdvanceTo(day: 3);

            Assert.Empty(produced);                                  // 事件未发生
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Equal(RetractionTrigger.TargetDeath, p.RetractionTrigger);
            Assert.Equal("npc_jia", p.RetractionTargetId);

            // 归因留痕（P4）：能追到"为何没发生" + 具体成因
            var cancelled = Assert.Single(NodesOfType(f.History, "PendingCancelled"));
            Assert.Equal("TargetDeath", cancelled.StateChanges["retractionTrigger"]);
            Assert.Equal("npc_jia", cancelled.StateChanges["retractionTarget"]);
            Assert.Contains("自动撤回", cancelled.Description);
        }

        // ====================================================================
        // G2 · 目标有效 → 照常落地（门不得误伤）
        // ====================================================================

        [Fact]
        public void G2_ValidTarget_ExecutesNormally()
        {
            var f = Fixture.Build();
            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia");

            var produced = f.Engine.AdvanceTo(day: 3);

            var ev = Assert.Single(produced);
            Assert.Equal("Assassination", ev.EventType);
            Assert.Equal(ResolutionStatus.Triggered, p.Status);
            Assert.Equal(RetractionTrigger.None, p.RetractionTrigger);
        }

        // ====================================================================
        // G3 · 检查点 1「决策生成时」：目标已无效则不产出计划态
        // ====================================================================

        [Fact]
        public void G3_DeadTargetAtResolutionTime_ProducesNoPending()
        {
            var f = Fixture.Build();
            f.SetTargetState("npc_jia", RetractionTrigger.TargetDisappeared);

            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia");

            Assert.Null(p);                                          // 不产出计划态
            Assert.Empty(f.Engine.InFlight());

            var cancelled = Assert.Single(NodesOfType(f.History, "PendingCancelled"));
            Assert.Equal("TargetDisappeared", cancelled.StateChanges["retractionTrigger"]);
        }

        // ====================================================================
        // G4 / G5 · 玩家选择类（出走）→ 挂起 → 撤回 / 继续
        // ====================================================================

        [Fact]
        public void G4_FledTarget_HangsForPlayerChoice_ThenPlayerAborts()
        {
            var f = Fixture.Build();
            f.SetTargetState("npc_jia", RetractionTrigger.TargetFled);

            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia");
            var produced = f.Engine.AdvanceTo(day: 3);

            Assert.Empty(produced);                                  // 世界暂停等玩家
            Assert.True(p.AwaitingPlayerConfirmation);
            Assert.Single(NodesOfType(f.History, "TargetChoiceRequested"));

            // 玩家撤回 = Aborted
            var ev = f.Engine.ResolvePlayerConfirmation(p.Id, approved: false, day: 4);

            Assert.Null(ev);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Equal(RetractionTrigger.TargetFled, p.RetractionTrigger);
            Assert.False(p.AwaitingPlayerConfirmation);              // 终态清挂起标志
        }

        [Fact]
        public void G5_FledTarget_PlayerApproves_ThenExecutes()
        {
            var f = Fixture.Build();
            f.SetTargetState("npc_jia", RetractionTrigger.TargetFled);

            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia");
            f.Engine.AdvanceTo(day: 3);
            Assert.True(p.AwaitingPlayerConfirmation);

            var ev = f.Engine.ResolvePlayerConfirmation(p.Id, approved: true, day: 3);

            Assert.NotNull(ev);
            Assert.Equal("Assassination", ev.EventType);
            Assert.Single(f.Engine.Occurred);
        }

        // ====================================================================
        // G6 · 派生事件不回撤（ADR-0019 D5 · 公理 5）
        // ====================================================================

        [Fact]
        public void G6_AlreadyOccurredEventsAreNotRetracted()
        {
            var f = Fixture.Build();

            // 第一件事：目标有效 → 落地
            var first = f.Submit(scheduledDay: 3, targetId: "npc_jia");
            var ev = Assert.Single(f.Engine.AdvanceTo(day: 3));
            Assert.Equal(ResolutionStatus.Triggered, first.Status);

            int nodesAfterFirst = f.History.GetAllNodes().Count;

            // 之后目标才无效 —— 只能影响**此后**的计划，不能回撤已发生的事
            var second = f.Submit(scheduledDay: 5, targetId: "npc_jia");
            Assert.NotNull(second);
            f.SetTargetState("npc_jia", RetractionTrigger.TargetDeath);
            Assert.Empty(f.Engine.AdvanceTo(day: 5));
            Assert.Equal(ResolutionStatus.Cancelled, second.Status);

            // 第一件事原封不动（append-only：只增不改）
            Assert.Contains(f.Engine.Occurred, e => e.Id == ev.Id);
            Assert.Equal(ResolutionStatus.Triggered, first.Status);
            Assert.True(f.History.GetAllNodes().Count > nodesAfterFirst);
            Assert.Contains(f.History.GetAllNodes(), n => n.Id == ev.HistoryNodeId);
        }

        // ====================================================================
        // G7 · **但是消息是可以传的**（目标状态与投递零耦合）
        // ====================================================================

        [Fact]
        public void G7_MessagesStillFlowEvenWhenTargetIsNowInvalid()
        {
            var f = Fixture.Build();

            // 消息层与目标状态**零耦合**：MessageBus 构造根本不接受 ITargetStateProvider
            var table = new DeliveryTable();
            table.Add(new DeliveryChannelRule(DeliveryChannel.Direct, 2, 2, 1.0));
            var bus = new MessageBus(f.History, table, new AlwaysDirectRouting(), worldSeed: 42);
            var collector = new CollectingAgent();
            bus.Register("alpha", ListenerTier.Spymaster, collector);

            // 事件发生时目标还有效 → 入队
            bus.Publish(new OccurredEvent
            {
                Id = 901,
                TOccur = 0,
                Secrecy = 1,
                Level = 3,
                EventType = "Assassination",
                Targets = new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_jia", TargetRole.Primary, 1.0),
                },
            });

            // 之后目标变成"已死" —— 但关于他的消息照传不误
            f.SetTargetState("npc_jia", RetractionTrigger.TargetDeath);

            Assert.Equal(1, bus.DeliverDue(day: 2));
            Assert.Single(collector.Perceived);
        }

        private sealed class AlwaysDirectRouting : IMessageRouting
        {
            public DeliveryChannel? ChannelFor(
                OccurredEvent ev, string listenerId, ListenerTier tier)
            {
                return DeliveryChannel.Direct;
            }
        }

        private sealed class CollectingAgent : IAgent
        {
            public readonly List<PerceptionEvent> Perceived = new List<PerceptionEvent>();

            public CollectingAgent()
            {
                Catalog = new BehaviorCatalog();
                RngStream = new SimRNG(1, "agent.collect");
            }

            public int Id { get { return 1; } }
            public AgentLayer Layer { get { return AgentLayer.Faction; } }
            public BehaviorCatalog Catalog { get; private set; }
            public SimRNG RngStream { get; private set; }
            public float FactionHawkInfluence { get; set; }
            public float FactionDoveInfluence { get; set; }

            public void OnPerception(PerceptionEvent evt) { Perceived.Add(evt); }
            public void TickIntent(int day) { }
        }

        // ====================================================================
        // G8 · 假消息不改世界真值（"甲已离开，去了海外"）
        // ====================================================================

        [Fact]
        public void G8_FalseRumorDoesNotChangeWorldTruth()
        {
            var f = Fixture.Build();
            // 世界真值：甲**有效**（既没死也没走）

            var table = new DeliveryTable();
            table.Add(new DeliveryChannelRule(DeliveryChannel.Direct, 2, 2, 0.8));
            var bus = new MessageBus(f.History, table, new AlwaysDirectRouting(), worldSeed: 42);
            var collector = new CollectingAgent();
            bus.Register("alpha", ListenerTier.Spymaster, collector);

            // 我散布假消息："甲已经离开，去了海外"
            // 载体是**真实事件**（"有人散布了该谣言"是事实），其内容为假
            bus.Publish(new OccurredEvent
            {
                Id = 902,
                TOccur = 0,
                Secrecy = 1,
                Level = 2,
                EventType = "RumorSpread",
                Description = "有人声称甲已经离开，去了海外",
                Targets = new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_jia", TargetRole.Bystander, 0.0),
                },
            });

            // ① 假消息照常投递（接收者会信）
            Assert.Equal(1, bus.DeliverDue(day: 2));
            Assert.Single(collector.Perceived);

            // ② 但世界真值没变 → 针对甲的实际事件照常执行
            var p = f.Submit(scheduledDay: 3, targetId: "npc_jia");
            var produced = f.Engine.AdvanceTo(day: 3);

            var ev = Assert.Single(produced);
            Assert.Equal("Assassination", ev.EventType);
            Assert.Equal(ResolutionStatus.Triggered, p.Status);
        }

        // ====================================================================
        // G9 · 只有首要目标构成撤回理由（Bystander 死亡不使决策失效）
        // ====================================================================

        [Fact]
        public void G9_BystanderDeathDoesNotRetractTheDecision()
        {
            var f = Fixture.Build();
            f.SetTargetState("npc_bystander", RetractionTrigger.TargetDeath);

            var r = MakeResolution(scheduledDay: 3, targetId: "npc_jia");
            r.Targets.Add(new TargetRef(
                RefKind.Npc, "npc_bystander", TargetRole.Bystander, 0.0));
            var p = f.Engine.SubmitResolution(r);

            var produced = f.Engine.AdvanceTo(day: 3);

            Assert.Single(produced);                                 // 旁观者死了不影响
            Assert.Equal(ResolutionStatus.Triggered, p.Status);
        }

        // ====================================================================
        // G10 · 不注入目标状态源 = 编译不过 / 传 null = 报错（不静默退化）
        // ====================================================================

        [Fact]
        public void G10_MissingTargetStateProviderThrows()
        {
            var world = new WorldState(seed: 42);
            var history = new WorldHistory();
            var calendar = new SimpleGameCalendar();
            var reader = new WorldStateReader(world, calendar);

            var ex = Assert.Throws<ArgumentNullException>(
                () => new EventEngine(world, history, reader, calendar, null));

            Assert.Equal("targetStates", ex.ParamName);
        }
    }
}

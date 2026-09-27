// AutonomousDecisionTests.cs · ShadowEmpire.Sim.Tests · xUnit
//
// 自治 AI 决策层（2026-09-27）回归测试：
//   记仇(边际递减/时间衰减) · 反间(窗口/同族计数) · 结盟(共同威胁)
//   概率开火 · 冷却/在途去重 · 确定性 · 公理2(未投递不可知) · 闭环落地
//
// 全部游戏无关：不读任何数据文件，tuning 在代码内构造。

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class AutonomousDecisionTests
    {
        // ====================================================================
        // 游戏层接缝的测试实现
        // ====================================================================

        /// <summary>
        /// 测试用解读器：Raid=武力族，Smear=阴谋族；目标是自己=HarmedMe，
        /// 目标是别人=HarmedOther；严重度取 Level/5。
        /// </summary>
        private sealed class TestInterpreter : IPerceptionInterpreter
        {
            public PerceptionSignal Interpret(OccurredEvent ev, string selfId)
            {
                var primaries = ev.PrimaryTargets();
                TargetRef primary = primaries.Count > 0 ? primaries[0] : null;
                bool targetsMe = primary != null
                    && string.Equals(primary.Id, selfId, StringComparison.Ordinal);

                string family;
                if (string.Equals(ev.EventType, "Raid", StringComparison.Ordinal))
                    family = "force";
                else if (string.Equals(ev.EventType, "Smear", StringComparison.Ordinal))
                    family = "intrigue";
                else
                    return null;

                return new PerceptionSignal
                {
                    EventId = ev.Id,
                    Day = ev.TOccur,
                    InitiatorId = ev.Initiator != null ? ev.Initiator.Id : null,
                    Relation = targetsMe ? SignalRelation.HarmedMe : SignalRelation.HarmedOther,
                    OtherSubjectId = targetsMe ? null : (primary != null ? primary.Id : null),
                    SchemeFamily = family,
                    Severity = ev.Level / 5.0,
                };
            }
        }

        /// <summary>测试用工厂：报复→RevengeAttack，反间→ExposePlot，结盟→AllianceOffer。</summary>
        private sealed class TestFactory : IResolutionFactory
        {
            public Resolution Build(StrategicIntent intent)
            {
                string eventType;
                switch (intent.Kind)
                {
                    case StrategyKind.Retaliate: eventType = "RevengeAttack"; break;
                    case StrategyKind.CounterScheme: eventType = "ExposePlot"; break;
                    default: eventType = "AllianceOffer"; break;
                }

                return new Resolution
                {
                    ResolvedDay = intent.Day,
                    ScheduledDay = intent.Day,
                    Initiator = new SubjectRef(RefKind.Faction, intent.SelfId),
                    Targets = new List<TargetRef>
                    {
                        new TargetRef(RefKind.Faction, intent.TargetId, TargetRole.Primary, 1.0),
                    },
                    Conditions = new ConditionSet
                    {
                        Mode = ConditionMode.All,
                        RevalMode = RevalidationMode.None,
                    },
                    Skeleton = new EventSkeleton
                    {
                        EventType = eventType,
                        Secrecy = 1,
                        Level = 2,
                        Description = eventType,
                    },
                    Outcome = ResolutionOutcome.Passed,
                    Status = ResolutionStatus.Waiting,
                    OriginLayer = AgentLayer.Faction,
                };
            }
        }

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
            public DeliveryTable Table { get; private set; }
            public MessageBus Bus { get; private set; }
            public PerceptionDecisionLoop Loop { get; private set; }

            private int _nextAgentId = 1;

            public static Fixture Build(int seed = 42, int directDelay = 0)
            {
                var f = new Fixture();
                f.World = new WorldState(seed: seed);
                f.History = new WorldHistory();
                f.Calendar = new SimpleGameCalendar();
                f.Reader = new WorldStateReader(f.World, f.Calendar);
                f.Engine = new EventEngine(
                    f.World, f.History, f.Reader, f.Calendar,
                    new AlwaysValidTargets(), new EntityRegistry());

                f.Table = new DeliveryTable();
                f.Table.Add(new DeliveryChannelRule(
                    DeliveryChannel.Direct, directDelay, directDelay, 1.0));
                f.Table.Add(new DeliveryChannelRule(DeliveryChannel.Telegraph, 0, 1, 0.9));
                f.Table.Add(new DeliveryChannelRule(DeliveryChannel.Newspaper, 3, 10, 0.8));
                for (int s = 0; s <= 4; s++) f.Table.SecrecyDelayMul[s] = 1.0;
                for (int t = 0; t <= 4; t++) f.Table.TierFidelityMul[t] = 1.0;

                f.Bus = new MessageBus(
                    f.History, f.Table, new FixedRouting(DeliveryChannel.Direct), seed);
                f.Loop = new PerceptionDecisionLoop(f.Engine, f.Bus);
                return f;
            }

            public AutonomousFactionAgent RegisterFaction(
                string factionId, AutonomyTuning tuning)
            {
                var agent = new AutonomousFactionAgent(
                    _nextAgentId++, factionId, World.Seed,
                    Engine, new TestInterpreter(), new TestFactory(), tuning);
                Bus.Register(factionId, ListenerTier.Spymaster, agent);
                return agent;
            }

            /// <summary>经真实引擎发起一个势力间动作（落地即带 HistoryNodeId + 消息）。</summary>
            public OccurredEvent Originate(
                string eventType, string initiator, string target, int day, int level = 3)
            {
                var r = new Resolution
                {
                    ResolvedDay = day,
                    ScheduledDay = day,
                    Initiator = new SubjectRef(RefKind.Faction, initiator),
                    Targets = new List<TargetRef>
                    {
                        new TargetRef(RefKind.Faction, target, TargetRole.Primary, 1.0),
                    },
                    Conditions = new ConditionSet
                    {
                        Mode = ConditionMode.All,
                        RevalMode = RevalidationMode.None,
                    },
                    Skeleton = new EventSkeleton
                    {
                        EventType = eventType,
                        Secrecy = 1,
                        Level = level,
                        Description = eventType,
                    },
                    Outcome = ResolutionOutcome.Passed,
                    Status = ResolutionStatus.Waiting,
                    OriginLayer = AgentLayer.Faction,
                };
                Engine.SubmitResolution(r);

                var produced = Engine.AdvanceTo(day);
                for (int i = produced.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(produced[i].EventType, eventType, StringComparison.Ordinal))
                        return produced[i];
                }
                throw new InvalidOperationException("Originate 未找到落地事件：" + eventType);
            }

            /// <summary>发起 + 投递 + 决策，一步完成。</summary>
            public void Act(
                string eventType, string initiator, string target, int day, int level = 3)
            {
                Originate(eventType, initiator, target, day, level);
                Loop.TickTo(day);
            }

            public PerceptionDecisionResult Step(int day)
            {
                return Loop.TickTo(day);
            }
        }

        private sealed class FixedRouting : IMessageRouting
        {
            private readonly DeliveryChannel _channel;
            public FixedRouting(DeliveryChannel channel) { _channel = channel; }

            public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
            {
                return _channel;
            }
        }

        /// <summary>确定性测试用 tuning：概率恒 1，其余按参数。</summary>
        private static AutonomyTuning CertainTuning(
            double retaliateThreshold = 1.0,
            int counterRequired = 3,
            double allianceThreshold = 1.0,
            int grudgeHalflife = 180,
            int threatHalflife = 180,
            int patternWindow = 1000,
            double diminishing = 0.5,
            int cooldown = 30)
        {
            return new AutonomyTuning
            {
                GrudgeDiminishingPerHit = diminishing,
                GrudgeHalflifeDays = grudgeHalflife,
                RetaliateThreshold = retaliateThreshold,
                RetaliateMinProb = 1.0,
                RetaliateMaxProb = 1.0,
                CounterSchemeRepeatsRequired = counterRequired,
                CounterSchemeMinProb = 1.0,
                CounterSchemeMaxProb = 1.0,
                PatternWindowDays = patternWindow,
                CounterSchemeCooldownDays = cooldown,
                ThreatHalflifeDays = threatHalflife,
                AllianceThreshold = allianceThreshold,
                AllianceMinProb = 1.0,
                AllianceMaxProb = 1.0,
                AllianceCooldownDays = 60,
                RetaliateCooldownDays = cooldown,
            };
        }

        private static TargetRef FirstTarget(Resolution r)
        {
            return r.Targets.Count > 0 ? r.Targets[0] : null;
        }

        // ====================================================================
        // 记仇：边际递减 + 阈值闸门
        // ====================================================================

        [Fact]
        public void Grudge_DiminishingMargin_ThresholdGatesRetaliation()
        {
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", CertainTuning(counterRequired: 99));
            f.RegisterFaction("b", CertainTuning(counterRequired: 99));

            // severity=.6, dim=.5：0.6 → 0.9 → 1.05（阈值 1.0）
            f.Act("Raid", "b", "a", day: 0);
            Assert.Empty(a.Submitted);

            f.Act("Raid", "b", "a", day: 1);
            Assert.Empty(a.Submitted);

            f.Act("Raid", "b", "a", day: 2);
            var r = Assert.Single(a.Submitted);
            Assert.Equal("RevengeAttack", r.Skeleton.EventType);
            Assert.Equal("b", FirstTarget(r).Id);

            // 因果链指向驱动事件（且事件真有世界史节点）
            Assert.NotEmpty(r.CauseIds);
            Assert.All(r.CauseIds, id => Assert.True(id > 0));
        }

        [Fact]
        public void Grudge_TimeDecay_CanKeepScoreBelowThreshold()
        {
            var t = CertainTuning(grudgeHalflife: 10, counterRequired: 99);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Raid", "b", "a", day: 0);   // .6
            f.Act("Raid", "b", "a", day: 1);   // .9
            // 第 10 天：旧账 .9 × 0.5^0.9 ≈ .484；再加 .15 → 仍 < 1
            f.Act("Raid", "b", "a", day: 10);
            Assert.Empty(a.Submitted);
        }

        // ====================================================================
        // 反间：窗口内同族重复计数
        // ====================================================================

        [Fact]
        public void CounterScheme_RepeatedFamilyWithinWindow_Fires()
        {
            // 抬高报复阈值，隔离出反间行为
            var t = CertainTuning(retaliateThreshold: 10.0);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Smear", "b", "a", day: 0);
            f.Act("Smear", "b", "a", day: 1);
            Assert.Empty(a.Submitted);

            f.Act("Smear", "b", "a", day: 2);
            var r = Assert.Single(a.Submitted);
            Assert.Equal("ExposePlot", r.Skeleton.EventType);
            Assert.Equal("b", FirstTarget(r).Id);
        }

        [Fact]
        public void CounterScheme_DifferentFamiliesCountSeparately()
        {
            var t = CertainTuning(retaliateThreshold: 10.0);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Smear", "b", "a", day: 0);   // intrigue ×1
            f.Act("Smear", "b", "a", day: 1);   // intrigue ×2
            f.Act("Raid", "b", "a", day: 2);    // force ×1
            Assert.Empty(a.Submitted);
        }

        [Fact]
        public void CounterScheme_OutsideWindowNotCounted()
        {
            var t = CertainTuning(retaliateThreshold: 10.0, patternWindow: 10);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Smear", "b", "a", day: 0);
            f.Act("Smear", "b", "a", day: 1);
            // day12 查询 cutoff=2：day0、day1 都出窗 → 仅 1 次
            f.Act("Smear", "b", "a", day: 12);
            Assert.Empty(a.Submitted);
        }

        // ====================================================================
        // 结盟：共同威胁
        // ====================================================================

        [Fact]
        public void Alliance_CommonThreat_FiresTowardOther_AndIsSymmetric()
        {
            // 关掉报复/反间干扰；severity=1.0（level 5）；威胁不衰减以精确过阈
            var t = CertainTuning(retaliateThreshold: 10.0, counterRequired: 99, threatHalflife: 0);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            var b = f.RegisterFaction("b", t);
            f.RegisterFaction("c", t);

            f.Act("Raid", "c", "a", day: 0, level: 5);
            f.Act("Raid", "c", "b", day: 1, level: 5);

            var aOffer = Assert.Single(a.Submitted);
            Assert.Equal("AllianceOffer", aOffer.Skeleton.EventType);
            Assert.Equal("b", FirstTarget(aOffer).Id);

            var bOffer = Assert.Single(b.Submitted);
            Assert.Equal("a", FirstTarget(bOffer).Id);
        }

        [Fact]
        public void Alliance_NoThreatToMe_NoOffer()
        {
            var t = CertainTuning(retaliateThreshold: 10.0, counterRequired: 99, threatHalflife: 0);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            var b = f.RegisterFaction("b", t);
            f.RegisterFaction("c", t);

            // a 只看见 c 打 b，自己没受过威胁 → 不结盟
            f.Act("Raid", "c", "b", day: 0, level: 5);
            Assert.Empty(a.Submitted);
        }

        // ====================================================================
        // 公理2：未投递的事件无法驱动决策
        // ====================================================================

        [Fact]
        public void Axiom2_UndeliveredEventCannotDriveDecision()
        {
            var f = Fixture.Build(directDelay: 5);
            var a = f.RegisterFaction("a", CertainTuning());
            f.RegisterFaction("b", CertainTuning());

            f.Originate("Raid", "b", "a", day: 0, level: 5);

            Assert.Equal(0, f.Step(day: 0).Delivered);
            Assert.Empty(a.Submitted);

            f.Step(day: 4);
            Assert.Empty(a.Submitted);

            var atDay5 = f.Step(day: 5);
            // 目标 a 与发起方 b 各有一条延迟副本（自涉豁免同样走投递）
            Assert.Equal(2, atDay5.Delivered);
            Assert.Single(a.Submitted);
        }

        // ====================================================================
        // 冷却 + 在途意图去重
        // ====================================================================

        [Fact]
        public void CooldownAndOpenIntent_PreventDuplicateSubmission()
        {
            var t = CertainTuning(cooldown: 30);
            var f = Fixture.Build();
            var a = f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Raid", "b", "a", day: 0, level: 5);
            Assert.Single(a.Submitted);

            // 无新消息：在途意图拦截
            f.Step(day: 1);
            Assert.Single(a.Submitted);

            // 决议落地（计划态终结），但冷却未过
            f.Engine.AdvanceTo(2);
            f.Step(day: 2);
            Assert.Single(a.Submitted);

            // 冷却到期 + 新伤害 → 第二次
            f.Act("Raid", "b", "a", day: 30, level: 5);
            Assert.Equal(2, a.Submitted.Count);
        }

        // ====================================================================
        // 闭环：AI 决议真能落地并传播消息
        // ====================================================================

        [Fact]
        public void FullLoop_AIResolutionLandsAndPropagatesMessage()
        {
            var t = CertainTuning();
            var f = Fixture.Build();
            f.RegisterFaction("a", t);
            f.RegisterFaction("b", t);

            f.Act("Raid", "b", "a", day: 0, level: 5);

            // AI 决议 ScheduledDay=0，下一次推进落地
            var landed = f.Engine.AdvanceTo(1);
            var revenge = Assert.Single(landed);
            Assert.Equal("RevengeAttack", revenge.EventType);

            // 落地即产生给 b 的消息（唯一传播路径）
            var messages = f.History.GetAllMessages();
            Assert.Contains(messages, m =>
                m.ListenerId == "b" && m.EventId == revenge.Id);
        }

        // ====================================================================
        // 确定性：同 seed 两次跑，提交序列逐字段一致
        // ====================================================================

        [Fact]
        public void Determinism_SameSeed_ProducesIdenticalSubmissions()
        {
            var run1 = RunDeterminismScenario(seed: 42);
            var run2 = RunDeterminismScenario(seed: 42);

            Assert.True(run1.Count > 0, "场景应至少产出一条决议，否则断言无意义");
            Assert.Equal(run1, run2);
        }

        private static List<string> RunDeterminismScenario(int seed)
        {
            // 默认 tuning：保留概率开火，检验随机流可复现
            var f = Fixture.Build(seed: seed);
            f.RegisterFaction("a", new AutonomyTuning());
            f.RegisterFaction("b", new AutonomyTuning());

            for (int day = 0; day < 7; day++)
            {
                f.Act("Raid", "b", "a", day: day, level: 5);
            }

            var snapshots = new List<string>();
            var agents = f.Bus.Listeners;
            for (int i = 0; i < agents.Count; i++)
            {
                var auto = agents[i].Agent as AutonomousFactionAgent;
                if (auto == null) continue;
                for (int k = 0; k < auto.Submitted.Count; k++)
                {
                    var r = auto.Submitted[k];
                    snapshots.Add(
                        auto.FactionId + " > " + r.Skeleton.EventType
                        + " → " + (FirstTarget(r) != null ? FirstTarget(r).Id : "?")
                        + " @D" + r.ScheduledDay
                        + " causes[" + string.Join(",", r.CauseIds) + "]");
                }
            }
            return snapshots;
        }
    }
}

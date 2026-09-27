// PerceptionDecisionBridgeTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// ADR-0006 D1/D3/D4/D7/D8 + ADR-0005 D8 的「桥」回归测试。
//
// 验证用户 2026-09-25 提出的四个特性：
//   ① 消息有时间顺序        -> T3 / T4
//   ② 事件有成功与否        -> T7（走真实 EventEngine 状态机）
//   ③ 事件产生消息          -> T1 / T2
//   ④ 消息 → 主体决策 → 诱发事件（闭环）-> T6 / T7
//
// 承 agents/constraints.md §四.5：
//   #8 任何"某主体知道了某件事"必须经 Message（T6 断言主体只拿得到投递副本）
//   #9 队列状态不得独立于 WorldHistory（T5 断言在途 = 投影）
//
// 本文件**不改任何机制**——只断言既有 ADR 条款在代码里成立。

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 感知-决策闭环（ADR-0006 + ADR-0005 D8）回归。
    /// </summary>
    public class PerceptionDecisionBridgeTests
    {
        // ====================================================================
        // 测试替身
        // ====================================================================

        /// <summary>
        /// 记录感知、并在相位 2 提交一条决议的主体（ADR-0005 D1 的最小实现）。
        ///
        /// <para>
        /// 它是闭环的**右半边**：收到投递 → 做决策 → 产出决议 → 该决议未来落地成新事件。
        /// 放在测试工程而非引擎（control-manifest §二：业务逻辑实现不进引擎）。
        /// </para>
        /// </summary>
        private sealed class TestAgent : IAgent
        {
            private readonly EventEngine _engine;
            private readonly int _replyDelayDays;

            public readonly List<PerceptionEvent> Perceived = new List<PerceptionEvent>();
            public readonly List<Resolution> Submitted = new List<Resolution>();

            public TestAgent(int id, EventEngine engine, int replyDelayDays = 0)
            {
                Id = id;
                _engine = engine;
                _replyDelayDays = replyDelayDays;
                Catalog = new BehaviorCatalog();
                RngStream = new SimRNG(1, "agent.test." + id);
            }

            public int Id { get; private set; }
            public AgentLayer Layer { get { return AgentLayer.Faction; } }
            public BehaviorCatalog Catalog { get; private set; }
            public SimRNG RngStream { get; private set; }
            public float FactionHawkInfluence { get; set; }
            public float FactionDoveInfluence { get; set; }

            public void OnPerception(PerceptionEvent evt)
            {
                Perceived.Add(evt);
            }

            /// <summary>
            /// 相位 2 · 意图。收到过投递就提交一条新决议 —— 因果链指向那条消息的源事件。
            /// </summary>
            public void TickIntent(int day)
            {
                if (Perceived.Count == 0) return;

                var last = Perceived[Perceived.Count - 1];
                var sourceEvent = last.Payload as OccurredEvent;

                int today = day;

                var r = new Resolution
                {
                    ResolvedDay = today,
                    ScheduledDay = today + _replyDelayDays,
                    Initiator = new SubjectRef(RefKind.Faction, ListenerIdFor(Id)),
                    Targets = new List<TargetRef>(),
                    Conditions = new ConditionSet
                    {
                        Mode = ConditionMode.All,
                        RevalMode = RevalidationMode.None,
                    },
                    Skeleton = new EventSkeleton
                    {
                        EventType = "CounterMove",
                        Secrecy = 2,
                        Level = 2,
                        Description = "主体对投递做出的反应",
                    },
                    Outcome = ResolutionOutcome.Passed,
                    Status = ResolutionStatus.Waiting,
                    OriginLayer = AgentLayer.Faction,
                };

                // 因果链：指向源事件在世界史里的节点（ADR-0004 D1 / ADR-0008 D1）
                if (sourceEvent != null && sourceEvent.HistoryNodeId >= 0)
                {
                    r.CauseIds.Add(sourceEvent.HistoryNodeId);
                }

                Submitted.Add(r);
                _engine.SubmitResolution(r);
            }
        }

        /// <summary>固定渠道路由（测试替身）。ADR-0006 D3 的真实路由属游戏层，这里只要确定性。</summary>
        private sealed class FixedRouting : IMessageRouting
        {
            private readonly DeliveryChannel _channel;

            public FixedRouting(DeliveryChannel channel) { _channel = channel; }

            public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
            {
                return _channel;
            }
        }

        /// <summary>对指定 listener 返回"渠道不可达"（不投递）。</summary>
        private sealed class UnreachableFor : IMessageRouting
        {
            private readonly string _blockedId;
            private readonly DeliveryChannel _channel;

            public UnreachableFor(string blockedId, DeliveryChannel channel)
            {
                _blockedId = blockedId;
                _channel = channel;
            }

            public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
            {
                if (string.Equals(listenerId, _blockedId, StringComparison.Ordinal)) return null;
                return _channel;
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

            /// <summary>
            /// 装配引擎 + 投递表 + 总线 + 闭环。
            /// <paramref name="directDelayMin"/>/<paramref name="directDelayMax"/> 只改 Direct 渠道，
            /// 使"未到期不投递"这类时间断言可控。
            /// </summary>
            public static Fixture Build(
                int directDelayMin = 0,
                int directDelayMax = 0,
                IMessageRouting routing = null,
                int seed = 42)
            {
                var f = new Fixture();
                f.World = new WorldState(seed: seed);
                f.History = new WorldHistory();
                f.Calendar = new SimpleGameCalendar();
                f.Reader = new WorldStateReader(f.World, f.Calendar);
                f.Engine = new EventEngine(
                    f.World, f.History, f.Reader, f.Calendar,
                    new AlwaysValidTargets(), new EntityRegistry());

                f.World.Nations["beiming"] = new NationState
                {
                    Name = "beiming",
                    MinPopSensitivity = 5f,
                    FactionHawkPower = 55f,
                    FactionDovePower = 45f,
                    Stability = 60f,
                };

                f.Table = TestTable(directDelayMin, directDelayMax);
                f.Bus = new MessageBus(
                    f.History, f.Table, routing ?? new FixedRouting(DeliveryChannel.Direct), seed);
                f.Loop = new PerceptionDecisionLoop(f.Engine, f.Bus);
                return f;
            }

            public TestAgent RegisterAgent(string listenerId, int agentId, ListenerTier tier,
                int replyDelayDays = 0)
            {
                var agent = new TestAgent(agentId, Engine, replyDelayDays);
                Bus.Register(listenerId, tier, agent);
                return agent;
            }

            /// <summary>任意 id 的本源事件（总线测试直接构造，不走 EventEngine）。</summary>
            public static OccurredEvent MakeEvent(
                int id, int tOccur, int secrecy, SubjectRef initiator = null)
            {
                return new OccurredEvent
                {
                    Id = id,
                    TOccur = tOccur,
                    Secrecy = secrecy,
                    Level = 3,
                    EventType = "Assassination",
                    Description = "测试事件 #" + id,
                    Initiator = initiator,
                    Causes = new List<int>(),
                    Targets = new List<TargetRef>(),
                };
            }
        }

        /// <summary>
        /// 测试用投递表：Direct 渠道延迟可调；其余渠道沿用 ADR-0006 D3 默认表。
        /// 机密 / 听众档乘子置 1.0（中性）——与 tuning JSON 当前值一致。
        /// </summary>
        private static DeliveryTable TestTable(int directDelayMin, int directDelayMax)
        {
            var t = new DeliveryTable();
            t.Add(new DeliveryChannelRule(DeliveryChannel.Direct, directDelayMin, directDelayMax, 1.0));
            t.Add(new DeliveryChannelRule(DeliveryChannel.Telegraph, 0, 1, 0.9));
            t.Add(new DeliveryChannelRule(DeliveryChannel.Newspaper, 3, 10, 0.8));
            t.Add(new DeliveryChannelRule(DeliveryChannel.Courier, 10, 30, 0.7));
            t.Add(new DeliveryChannelRule(DeliveryChannel.WordOfMouth, 30, 90, 0.4));
            for (int secrecy = 0; secrecy <= 4; secrecy++) t.SecrecyDelayMul[secrecy] = 1.0;
            for (int tier = 0; tier <= 4; tier++) t.TierFidelityMul[tier] = 1.0;
            return t;
        }

        private static string ListenerIdFor(int agentId)
        {
            // 与测试里注册用的 listenerId 保持一致的简单映射
            switch (agentId)
            {
                case 1: return "alpha";
                case 2: return "beta";
                case 3: return "gamma";
                default: return "agent" + agentId;
            }
        }

        // ====================================================================
        // ③ 事件产生消息（D1 / D4）
        // ====================================================================

        [Fact]
        public void T1_EventProducesOneMessagePerVisibleListener_SecrecyGatesLowerTiers()
        {
            var f = Fixture.Build();
            f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);       // 档 4
            f.RegisterAgent("beta", 2, ListenerTier.OrdinaryMember);   // 档 1
            f.RegisterAgent("gamma", 3, ListenerTier.FactionCore);     // 档 3

            // 机密 3（"少数人知"）：档 1 看不见，档 3/4 看得见
            var ev = Fixture.MakeEvent(id: 101, tOccur: 0, secrecy: 3);
            var messages = f.Bus.Publish(ev);

            Assert.Equal(2, messages.Count);
            Assert.Contains(messages, m => m.ListenerId == "alpha");
            Assert.Contains(messages, m => m.ListenerId == "gamma");
            Assert.DoesNotContain(messages, m => m.ListenerId == "beta");

            // 入队即入史（D7）
            Assert.Equal(2, f.History.GetAllMessages().Count);
        }

        [Fact]
        public void T2_InitiatorIsExemptFromSecrecyGate()
        {
            var f = Fixture.Build();
            f.RegisterAgent("beta", 2, ListenerTier.OrdinaryMember);   // 档 1

            // 机密 3，但 beta 是发起者 -> 自涉豁免（D4）
            var ev = Fixture.MakeEvent(
                id: 102, tOccur: 0, secrecy: 3,
                initiator: new SubjectRef(RefKind.Faction, "beta"));
            var messages = f.Bus.Publish(ev);

            Assert.Single(messages);
            Assert.Equal("beta", messages[0].ListenerId);
        }

        [Fact]
        public void T2b_UnreachableChannelProducesNoMessage()
        {
            // alpha 渠道不可达 -> 不产生消息（但可见性判定本身通过）
            var f = Fixture.Build(routing: new UnreachableFor("alpha", DeliveryChannel.Direct));
            f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
            f.RegisterAgent("gamma", 3, ListenerTier.FactionCore);

            var messages = f.Bus.Publish(Fixture.MakeEvent(id: 103, tOccur: 0, secrecy: 2));

            Assert.Single(messages);
            Assert.Equal("gamma", messages[0].ListenerId);
        }

        // ====================================================================
        // ① 消息有时间顺序（D3 / D8）
        // ====================================================================

        [Fact]
        public void T3_DeliveryOrderIsStableAndIndependentOfInsertionOrder()
        {
            // 同一批事件在两种注册顺序下，出队序列必须一致（D8 禁依赖集合插入序）
            var orderA = DeliverySequence(registerAlphaFirst: true, publishAlphaEventFirst: true);
            var orderB = DeliverySequence(registerAlphaFirst: false, publishAlphaEventFirst: false);

            Assert.Equal(orderA, orderB);

            // 期望的稳定序 = (tArrive, listenerId 序数, eventId)
            //   tArrive 相同 -> 先 alpha 后 beta；同 listener 内按 eventId
            Assert.Equal(
                new List<string> { "alpha:201", "alpha:202", "beta:201", "beta:202" },
                orderA);
        }

        private static List<string> DeliverySequence(
            bool registerAlphaFirst, bool publishAlphaEventFirst)
        {
            var f = Fixture.Build(directDelayMin: 2, directDelayMax: 2);

            if (registerAlphaFirst)
            {
                f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
                f.RegisterAgent("beta", 2, ListenerTier.Spymaster);
            }
            else
            {
                f.RegisterAgent("beta", 2, ListenerTier.Spymaster);
                f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
            }

            var ev201 = Fixture.MakeEvent(id: 201, tOccur: 0, secrecy: 1);
            var ev202 = Fixture.MakeEvent(id: 202, tOccur: 0, secrecy: 1);
            if (publishAlphaEventFirst)
            {
                f.Bus.Publish(ev201);
                f.Bus.Publish(ev202);
            }
            else
            {
                f.Bus.Publish(ev202);
                f.Bus.Publish(ev201);
            }

            var seq = new List<string>();
            foreach (var m in f.History.DueMessages(day: 2))
            {
                seq.Add(m.ListenerId + ":" + m.EventId);
            }
            return seq;
        }

        [Fact]
        public void T4_MessageNotDeliveredBeforeTArrive()
        {
            var f = Fixture.Build(directDelayMin: 2, directDelayMax: 2);
            var agent = f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);

            f.Bus.Publish(Fixture.MakeEvent(id: 301, tOccur: 0, secrecy: 1));
            var msg = f.History.GetAllMessages()[0];
            Assert.Equal(2, msg.TArrive);
            Assert.Equal(0, msg.TOccur);

            // 第 1 天：还在路上
            Assert.Equal(0, f.Bus.DeliverDue(day: 1));
            Assert.Empty(agent.Perceived);

            // 第 2 天：抵达
            Assert.Equal(1, f.Bus.DeliverDue(day: 2));
            Assert.Single(agent.Perceived);

            // 幂等：再投一次不会重复交付
            Assert.Equal(0, f.Bus.DeliverDue(day: 3));
            Assert.Single(agent.Perceived);
        }

        [Fact]
        public void T4b_LaterEventCanOvertakeEarlierOne_WhenChannelIsFaster()
        {
            // 同一发生日、不同渠道 -> 不同抵达日："消息在路上"的核心（D3）
            var f = Fixture.Build();
            f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
            f.Table.Add(new DeliveryChannelRule(DeliveryChannel.Newspaper, 3, 3, 0.8));

            var slow = new MessageBus(f.History, f.Table, new FixedRouting(DeliveryChannel.Newspaper), 42);
            slow.Register("alpha", ListenerTier.Spymaster, null);
            var mSlow = slow.Publish(Fixture.MakeEvent(id: 401, tOccur: 0, secrecy: 1));

            var fast = new MessageBus(f.History, f.Table, new FixedRouting(DeliveryChannel.Direct), 42);
            fast.Register("alpha", ListenerTier.Spymaster, null);
            var mFast = fast.Publish(Fixture.MakeEvent(id: 402, tOccur: 0, secrecy: 1));

            Assert.Equal(3, mSlow[0].TArrive);
            Assert.Equal(0, mFast[0].TArrive);

            // 第 3 天两条都到期，但顺序按 tArrive：先 fast(402) 后 slow(401)
            var due = f.History.DueMessages(day: 3);
            Assert.Equal(402, due[0].EventId);
            Assert.Equal(401, due[1].EventId);
        }

        // ====================================================================
        // ④-前半 · 在途 = 世界史投影（D7 · 红线 #9）
        // ====================================================================

        [Fact]
        public void T5_InFlightMessagesAreAProjectionOfWorldHistory()
        {
            var f = Fixture.Build(directDelayMin: 5, directDelayMax: 5);
            f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
            var agent = f.Bus.Find("alpha").Agent;

            f.Bus.Publish(Fixture.MakeEvent(id: 501, tOccur: 0, secrecy: 1));

            // tOccur(0) <= day < tArrive(5) -> 在途
            Assert.Single(f.History.InFlightMessages(day: 0));
            Assert.Single(f.Bus.InFlight(day: 2));
            // 已抵达 -> 不在途
            Assert.Empty(f.History.InFlightMessages(day: 5));

            // 投影来自 WorldHistory，不是独立队列：清空"外部容器"无从谈起 ——
            // 唯一的写入口是 History.RecordMessage（append-only）
            Assert.Single(f.History.GetAllMessages());

            // 投递后台账追记（append-only），投影随之变化
            f.Bus.DeliverDue(day: 5);
            Assert.True(f.History.IsMessageDelivered(501, "alpha"));
            Assert.Empty(f.History.InFlightMessages(day: 5));
            Assert.NotNull(agent);
        }

        [Fact]
        public void T5b_DuplicateEnqueueThrows()
        {
            var f = Fixture.Build();
            f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);
            var messages = f.Bus.Publish(Fixture.MakeEvent(id: 601, tOccur: 0, secrecy: 1));

            Assert.Throws<InvalidOperationException>(
                () => f.History.RecordMessage(messages[0].Clone()));
        }

        // ====================================================================
        // ④-后半 · 消息 → 主体感知 → 决策 → 诱发事件（闭环）
        // ====================================================================

        [Fact]
        public void T6_PerceptionCarriesTheDeliveryCopy_NotGlobalState()
        {
            var f = Fixture.Build();
            var agent = f.RegisterAgent("alpha", 1, ListenerTier.Spymaster);

            f.Bus.Publish(Fixture.MakeEvent(id: 701, tOccur: 0, secrecy: 1));
            f.Bus.DeliverDue(day: 0);

            var p = Assert.Single(agent.Perceived);

            // 主体拿到的是一条**投递副本**（红线 #8：不得绕过 Message 读全局状态）
            Assert.NotNull(p.Message);
            Assert.Equal(701, p.Message.EventId);
            Assert.Equal(DeliveryChannel.Direct, p.Message.Channel);
            Assert.Equal(1.0, p.Message.Fidelity, 6);

            // 内容 = 该消息所指事件
            var ev = Assert.IsType<OccurredEvent>(p.Payload);
            Assert.Equal(701, ev.Id);
        }

        [Fact]
        public void T7_FullLoop_EventToMessageToDecisionToNewEvent_CausalChainConnected()
        {
            // ---------- 起点：一条本源事件经事件引擎落地 ----------
            var f = Fixture.Build(directDelayMin: 0, directDelayMax: 0);
            var agent = f.RegisterAgent("alpha", 1, ListenerTier.Spymaster, replyDelayDays: 3);

            var seedResolution = new Resolution
            {
                ResolvedDay = 0,
                ScheduledDay = 0,
                Initiator = new SubjectRef(RefKind.SimEngine, "seed"),
                Targets = new List<TargetRef>(),
                Conditions = new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.None,
                },
                Skeleton = new EventSkeleton
                {
                    EventType = "Assassination",
                    Secrecy = 1,
                    Level = 3,
                    Description = "本源事件",
                },
                Outcome = ResolutionOutcome.Passed,
                Status = ResolutionStatus.Waiting,
                OriginLayer = AgentLayer.SimEngine,
            };
            f.Engine.SubmitResolution(seedResolution);

            // ---------- ① + ③：事件落地 → 自动产生消息（OnEventOccurred 已接线）----------
            var seedEvents = f.Engine.AdvanceTo(day: 0);
            var ev1 = Assert.Single(seedEvents);
            Assert.Single(f.History.GetAllMessages());

            // ---------- ④ 前半：投递 → 主体感知 ----------
            var tick0 = f.Loop.TickTo(day: 0);
            Assert.Equal(1, tick0.Delivered);
            Assert.Equal(1, tick0.AgentsTicked);
            Assert.Single(agent.Perceived);

            // ---------- ④ 后半：主体决策 → 产出新决议（相位 2 内已提交）----------
            var reply = Assert.Single(agent.Submitted);
            Assert.Contains(ev1.HistoryNodeId, reply.CauseIds);

            // ---------- ⑤：新决议到期 → 新事件落地，因果链连通 ----------
            int replyDay = 3;
            var produced = f.Engine.AdvanceTo(replyDay);
            var ev2 = Assert.Single(produced);

            Assert.Equal("CounterMove", ev2.EventType);
            Assert.Contains(ev1.HistoryNodeId, ev2.Causes);

            // ② 事件有成败：状态机落在**计划态**上（ADR-0008 D1），
            //    Resolution 对象本身只是输入快照 —— 断言要看 PendingOccurrence。
            var pendingReply = f.Engine.GetPending(reply.Id);
            Assert.NotNull(pendingReply);
            Assert.Equal(ResolutionStatus.Triggered, pendingReply.Status);
            Assert.Equal(Reversibility.Irreversible, pendingReply.Reversibility);
            Assert.True(pendingReply.HistoryNodeId >= 0);

            // 两条事件 + 决议记录 + 投递节点全部留痕（公理 5）
            var nodes = f.History.GetAllNodes();
            Assert.Contains(nodes, n => n.EventType == "ResolutionRecorded");
            Assert.Contains(nodes, n => n.EventType == "Occurred:Assassination");
            Assert.Contains(nodes, n => n.EventType == "Occurred:CounterMove");
        }

        [Fact]
        public void T7b_SecondHopMessageAlsoFlows_ChainContinues()
        {
            // 闭环的"下一圈"：新事件同样产生消息并投递（不是只跑一轮）
            var f = Fixture.Build(directDelayMin: 0, directDelayMax: 0);
            var agent = f.RegisterAgent("alpha", 1, ListenerTier.Spymaster, replyDelayDays: 2);

            f.Bus.Publish(Fixture.MakeEvent(id: 801, tOccur: 0, secrecy: 1));
            f.Loop.TickTo(day: 0);
            Assert.Single(agent.Submitted);

            // 第 1 轮决议在第 2 天落地 -> 产生新事件 -> 自动入投递
            var produced = f.Engine.AdvanceTo(day: 2);
            Assert.Single(produced);
            Assert.Equal(2, f.History.GetAllMessages().Count);

            // 第二轮 tick 把它投给主体 -> 主体再次决策
            var tick2 = f.Loop.TickTo(day: 2);
            Assert.Equal(1, tick2.Delivered);
            Assert.Equal(2, agent.Perceived.Count);
            Assert.Equal(2, agent.Submitted.Count);
        }

        // ====================================================================
        // 参数表纪律（ADR-0006 D3 · 缺表报错不静默兜底）
        // ====================================================================

        [Fact]
        public void T8_DeliveryTable_MissingChannelThrows_AndValidatesRanges()
        {
            var t = new DeliveryTable();

            Assert.Throws<InvalidOperationException>(() => t.Get(DeliveryChannel.Telegraph));

            Assert.Throws<ArgumentOutOfRangeException>(
                () => t.Add(new DeliveryChannelRule(DeliveryChannel.Telegraph, 0, 1, 1.5)));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => t.Add(new DeliveryChannelRule(DeliveryChannel.Telegraph, 5, 1, 0.9)));

            t.Add(new DeliveryChannelRule(DeliveryChannel.Telegraph, 0, 1, 0.9));
            Assert.True(t.Has(DeliveryChannel.Telegraph));
            Assert.Equal(0.9, t.Get(DeliveryChannel.Telegraph).FidelityBase, 6);
        }
    }
}

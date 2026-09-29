// CourtAgent.cs · 煤山那一夜 · 决策主体（IAgent 的调用方实现）
//
// 引擎对主体的要求只有五个成员：Id / Catalog / RngStream / OnPerception / TickIntent。
// 本类把「一个人知道了一件事」到「这个人因此做了一个决定」这段逻辑写死成剧本：
//
//   相位 1（OnPerception）：投递抵达 → 记进私有感知账本，附上渠道 / 延迟 / 保真度
//   相位 2（TickIntent） ：翻剧本 → 命中触发门的那一条 → SubmitResolution
//                          → 引擎产出计划态（可撤销）→ 若干日后落地成事件
//                          → 事件又经 MessageBus 变成新的在途消息 → 回到相位 1
//
// 注意这里没有任何「全局状态直读」：CourtAgent 只能看见自己收到过的 PerceptionEvent，
// 换句话说，它知道什么，完全由信道与保真度决定。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    internal sealed class CourtAgent : IAgent
    {
        private readonly Court _court;
        private readonly List<Step> _script;
        private readonly List<Learned> _learned = new List<Learned>();
        private readonly HashSet<string> _committed = new HashSet<string>();

        public CourtAgent(int id, string name, ListenerTier tier, Court court)
        {
            Id = id;
            Name = name;
            Place = CourtRouting.ListenerPlace(name);
            Tier = tier;
            _court = court;
            _script = Script.For(name);

            Catalog = new BehaviorCatalog();
            for (int i = 0; i < _script.Count; i++) Catalog.Add();

            // 分域流：按 CLAUDE.md 的约定命名 agent.<id>.<name>，构造后长期持有。
            // 不重建 —— 重建即破坏可复现性。
            RngStream = new SimRNG(court.Seed, "agent." + id + "." + name);
        }

        // ---- IAgent ----

        public int Id { get; private set; }

        public BehaviorCatalog Catalog { get; private set; }

        public SimRNG RngStream { get; private set; }

        public void OnPerception(PerceptionEvent evt)
        {
            var ev = evt.Payload as OccurredEvent;
            if (ev == null) return;                       // 非投递来源的内部触发，本 demo 不处理

            bool self = ev.Initiator != null
                && string.Equals(ev.Initiator.Id, Name, StringComparison.Ordinal);

            var learned = Chronicle.Make(Name, Place, evt, ev, self, RngStream);
            _learned.Add(learned);
            _court.Chronicle.RecordLearning(learned);
        }

        public void TickIntent(int tick)
        {
            for (int i = 0; i < _script.Count; i++)
            {
                var step = _script[i];
                if (_committed.Contains(step.Key)) continue;
                if (step.Trigger == null) continue;

                // 触发门同时交出「促成这次决定的那条情报」——
                // 它会成为决议的因果指针，这样世界史里的链条不会串台。
                Learned cause = step.Trigger(this);
                if (cause == null) continue;

                // 一日一策：即使同时命中两条，也只走最靠前的一条，
                // 这样叙事有先后，因果链也读得顺。
                _committed.Add(step.Key);
                Commit(step, tick, cause);
                return;
            }
        }

        // ---- 剧本查询（供 When 使用） ----

        public string Name { get; private set; }

        public string Place { get; private set; }

        public ListenerTier Tier { get; private set; }

        /// <summary>这个主体听说过的全部事情（先后即投递顺序）。</summary>
        public List<Learned> Knowings { get { return _learned; } }

        /// <summary>是否知道某件事（不论真假、不论保真度）。</summary>
        public bool Knows(string beat)
        {
            return First(beat) != null;
        }

        /// <summary>第一次听说某事的那条情报（没有则 null）。</summary>
        public Learned First(string beat)
        {
            for (int i = 0; i < _learned.Count; i++)
                if (_learned[i].EventType == beat) return _learned[i];
            return null;
        }

        /// <summary>是否只听到了谣言版本。</summary>
        public bool OnlyRumor(string beat)
        {
            for (int i = 0; i < _learned.Count; i++)
                if (_learned[i].EventType == beat && !_learned[i].Distorted) return false;
            return Knows(beat);
        }

        /// <summary>首次听说某事的日（tick）。未闻返回 -1。</summary>
        public int FirstKnownTick(string beat)
        {
            for (int i = 0; i < _learned.Count; i++)
                if (_learned[i].EventType == beat) return _learned[i].Tick;
            return -1;
        }

        // ---- 提交决议 ----

        private void Commit(Step step, int tick, Learned cause)
        {
            var resolution = new Resolution
            {
                ResolvedTick = tick,
                ScheduledTick = tick + step.LeadDays,
                Initiator = new CourtRef(Name),
                Targets = new List<ITarget> { new CourtRef(step.Place) },
                Skeleton = new EventSkeleton
                {
                    EventType = step.EventType,
                    Geo = new GeoRef(step.Place, 0.0),
                    Secrecy = step.Secrecy,
                    Level = 3,
                    Description = step.Title,
                },
                Outcome = ResolutionOutcome.Passed,
                Conditions = step.Conditions,
            };
            if (cause != null && cause.CausalNodeId >= 0) resolution.Causes.Add(cause.CausalNodeId);

            // 引擎在这里做四件事：决议入史、条件求值、配额闸门、产出计划态。
            // 返回 null = 条件不满足或配额已满（引擎已把 PendingCancelled 写进世界史）。
            var pending = _court.Engine.SubmitResolution(resolution);
            if (pending != null) _court.RegisterStep(resolution.Id, step);

            _court.Chronicle.RecordIntent(this, step, pending, tick, resolution.Id);
        }
    }
}

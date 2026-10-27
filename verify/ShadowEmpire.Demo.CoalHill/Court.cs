// Court.cs · 煤山那一夜 · 引擎装配
//
// 这一层是**调用方**（caller）。它做的事只有四件，全部按 docs/engine/seams.md §4 的
// 最小装配来：
//   1. 提供 WorldState 的实现（引擎只认 Seed / CurrentTick / GetEntity）
//   2. 实现并注入全部接缝：IMessageRouting、IImpactResolver 之外的每个问号都要答
//   3. 把 OnEventOccurred 接到 MessageBus.Publish —— 传播从此只有一条路径
//   4. 登记 listener，把十二个人挂到总线上
//
// 本 demo 用不到 WorldTick / IImpactResolver：那条链路结算的是「数值冲击」，
// 而这里要演的是「消息怎么走、谁先知道、知道之后做什么」—— 三段事件管道
// （决议 → 计划态 → 已发生）+ 投递层就够用了。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    internal sealed class Court
    {
        private readonly Dictionary<int, Step> _stepByResolution = new Dictionary<int, Step>();

        private Court(int seed)
        {
            Seed = seed;
        }

        public int Seed { get; private set; }

        public CourtWorld World { get; private set; }

        public WorldHistory History { get; private set; }

        public EventEngine Engine { get; private set; }

        public MessageBus Bus { get; private set; }

        public PerceptionDecisionLoop Loop { get; private set; }

        public Chronicle Chronicle { get; private set; }

        public List<CourtAgent> Agents { get; private set; }

        /// <summary>本场是否已见终局。</summary>
        public bool Ended { get; private set; }

        /// <summary>终局那一日（tick）。未终局为 -1。</summary>
        public int EndTick { get; private set; }

        /// <summary>终局那句话。</summary>
        public string EndLine { get; private set; }

        // ====================================================================
        // 装配
        // ====================================================================

        public static Court Build(int seed)
        {
            var court = new Court(seed);

            // ---- 1. 世界状态 + 世界史（append-only）----
            court.World = new CourtWorld(seed);
            court.History = new WorldHistory();

            // ---- 2. 事件引擎（三参构造：世界、世界史、状态读取器）----
            //
            // FieldBinder 是可选接缝：挂上之后，剧本里的 entities.<id>.<field>
            // 路径由强类型委托求值（实测 160 ns/24 B → 43 ns/0 B），
            // 且字段名对不上会在下面的 ValidateScriptPaths 里当场抛错，
            // 而不是一路静默到「决议被判 Cancelled」。
            var reader = new WorldStateReader(court.World)
            {
                FieldBinder = FactionField.BuildBinder(),
            };
            court.Engine = new EventEngine(court.World, court.History, reader);
            court.Engine.MaxPendingPerFaction = 8;      // 调参属调用方，不进引擎

            // ---- 3. 投递层：渠道由地理与机密决定（接缝 IMessageRouting）----
            court.Bus = new MessageBus(
                court.History,
                DeliveryRules.Build(),
                new CourtRouting(),
                seed);

            // ---- 4. 闭环：事件落地 → 自动产生消息（这是唯一的一条传播路径）----
            court.Loop = new PerceptionDecisionLoop(court.Engine, court.Bus);

            court.Chronicle = new Chronicle(court.History);

            // 引擎的 OnEventOccurred 已经被闭环接到 Publish 上；
            // 我们再 += 自己的观察逻辑（引擎文档 §6.3：优先用 += 追加观察，别改判定）。
            court.Engine.OnEventOccurred += court.OnOccurred;

            // ---- 5. 登记十二个 listener ----
            court.Agents = new List<CourtAgent>();
            court.Roster(Roles.All());

            // ---- 5b. 剧本路径体检 ----
            // 全部条件里的字段名逐个过一遍绑定表。字段名拼错在这里就抛，
            // 而不是等到某个主体走到那条条件时被静默判成 Unknown → Cancelled。
            FieldBinderValidator.ValidateConditions(
                reader.FieldBinder, ScriptConditions(), "煤山那一夜·剧本");

            // ---- 6. 落第一子：崇祯十七年三月十九，煤山 ----
            court.SeedTheDeath();

            return court;
        }

        private void Roster(string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                var agent = new CourtAgent(i + 1, name, TierOf(name), this);
                Agents.Add(agent);
                Bus.Register(new CourtRef(name), agent.Tier, agent);
            }
        }

        /// <summary>渗透度（ListenerTier）。这是「离消息源头有多近」，不是「多重要」。</summary>
        private static ListenerTier TierOf(string name)
        {
            switch (name)
            {
                case Roles.Wang:
                case Roles.DashunSpy:
                case Roles.QingSpy:
                    return ListenerTier.Spymaster;        // 档 4 · 天子近侍与内线
                case Roles.Shenji:
                case Roles.Wusangui:
                case Roles.Dashun:
                case Roles.Qing:
                    return ListenerTier.FactionCore;       // 档 3 · 势力核心
                case Roles.Shoufu:
                case Roles.Bingbu:
                case Roles.Jiangnan:
                case Roles.Nanjing:
                    return ListenerTier.Vip;              // 档 2 · 达官与乡绅
                case Roles.Liumin:
                    return ListenerTier.Populace;         // 档 0 · 平民
                default:
                    throw new SimConfigurationException(
                        "未登记的主体：" + name + " —— 先在 Roles 里定名，再在 TierOf 里定档");
            }
        }

        private void SeedTheDeath()
        {
            var origin = new Resolution
            {
                ResolvedTick = 0,
                ScheduledTick = 0,
                Initiator = new CourtRef("崇祯帝"),
                Targets = new List<ITarget> { new CourtRef(Geography.Capital) },
                Skeleton = new EventSkeleton
                {
                    EventType = Beats.EmperorDies,
                    Geo = new GeoRef(Geography.Capital, 0.0),
                    Secrecy = 4,                       // 绝密：此刻只有亲见者与内线知道
                    Level = 4,
                    Description = "崇祯十七年三月十九，帝自缢于煤山，衣袖留血书八字：勿伤百姓一人",
                },
                Outcome = ResolutionOutcome.Passed,
            };

            var pending = Engine.SubmitResolution(origin);
            if (pending == null) throw new SimConfigurationException("本源事件未能落地");

            RegisterStep(origin.Id, new Step
            {
                Key = "origin",
                EventType = Beats.EmperorDies,
                Place = Geography.Capital,
                Title = origin.Skeleton.Description,
                Effects = new[]
                {
                    new Effect("beijing", FactionField.Fear, +20),
                    new Effect("beijing", FactionField.Order, -6),
                    new Effect("beijing", FactionField.Morale, -8),
                },
            });
        }

        // ====================================================================
        // 推进
        // ====================================================================

        /// <summary>
        /// 推进一日。引擎只认 tick ——「一日」是本 demo 的派生量（1 tick = 1 日），
        /// 历法也在本层，不进引擎。
        /// </summary>
        public PerceptionDecisionResult RunDay(int tick)
        {
            World.CurrentTick = tick;
            return Loop.AdvanceTo(tick);      // ① 到期计划落地 → ② 消息送达 → ③ 各部起意
        }

        public void RegisterStep(int resolutionId, Step step)
        {
            _stepByResolution[resolutionId] = step;
        }

        /// <summary>事件落地回调：结算剧本效果，并判断是否终局。</summary>
        private void OnOccurred(OccurredEvent ev)
        {
            Step step = null;
            if (_stepByResolution.TryGetValue(ev.FromResolution, out step))
                _stepByResolution.Remove(ev.FromResolution);     // 一次性结算

            if (step != null) World.Apply(step.Effects);

            if (step != null && step.Terminal && !Ended)
            {
                Ended = true;
                EndTick = ev.TOccur;
                EndLine = ev.Description;
            }

            Chronicle.RecordEvent(ev, step);
        }

        /// <summary>名册上有多少人。</summary>
        public int RosterSize()
        {
            return Agents.Count;
        }

        /// <summary>直接听到「帝崩」本身的人数（亲见者与内线，永远只有这么几个）。</summary>
        public int HeardCount()
        {
            int n = 0;
            for (int i = 0; i < Agents.Count; i++)
                if (Agents[i].Knows(Beats.EmperorDies)) n++;
            return n;
        }

        /// <summary>听说「京城完了」的人数 —— 听到帝崩或京师大哗都算。</summary>
        public int AwareCount()
        {
            int n = 0;
            for (int i = 0; i < Agents.Count; i++)
                if (FirstAwareTick(Agents[i]) >= 0) n++;
            return n;
        }

        /// <summary>
        /// 收集全部剧本里的条件，供装配期校验。
        ///
        /// <para>
        /// 遍历顺序按 <see cref="Agents"/> 的**登记序**（确定性），
        /// 且 <c>FieldBinderValidator</c> 内部还会把问题列表按 Ordinal 排序 ——
        /// 报错次序与登记顺序无关。
        /// </para>
        /// </summary>
        private static List<ICondition> ScriptConditions()
        {
            var all = new List<ICondition>();
            var roster = Roles.All();

            for (int i = 0; i < roster.Length; i++)
            {
                var steps = Script.For(roster[i]);
                if (steps == null) continue;

                for (int s = 0; s < steps.Count; s++)
                {
                    var set = steps[s].Conditions;
                    if (set == null || set.Conditions == null) continue;
                    for (int c = 0; c < set.Conditions.Count; c++)
                        all.Add(set.Conditions[c]);
                }
            }
            return all;
        }

        /// <summary>该主体最早在第几日知道「京城完了」（未闻返回 -1）。</summary>
        public static int FirstAwareTick(CourtAgent a)
        {
            int dies = a.FirstKnownTick(Beats.EmperorDies);
            int riot = a.FirstKnownTick(Beats.CapitalRiot);
            if (dies < 0) return riot;
            if (riot < 0) return dies;
            return Math.Min(dies, riot);
        }
    }
}

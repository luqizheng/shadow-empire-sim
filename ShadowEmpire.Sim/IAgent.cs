using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// ADR-0005 v0.38.1 + v0.38.3 approved: 4-layer IAgent hierarchy.
    /// G1 Phase 3 stub: interface definitions + sim engine triggers.
    /// Implementations deferred to Phase 3 第 10 项.
    /// </summary>
    public enum AgentLayer
    {
        SimEngine,
        Faction,
        Group,
        Npc
    }

    /// <summary>
    /// Behavior stub (ADR-0005 D5: BehaviorCatalog 上限 = 69, 三层各 23).
    /// G2: enrich with payload, preconditions, side-effects.
    /// </summary>
    public class Behavior
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public AgentLayer Layer { get; set; }
        public string Description { get; set; }
    }

    /// <summary>
    /// Common interface for all 4 agent layers.
    /// </summary>
    public interface IAgent
    {
        int Id { get; }
        AgentLayer Layer { get; }
        BehaviorCatalog Catalog { get; }
        SimRNG RngStream { get; }
        void OnPerception(PerceptionEvent evt);
        void TickIntent(int tick);
        float FactionHawkInfluence { get; set; }
        float FactionDoveInfluence { get; set; }
    }

    /// <summary>
    /// 可选的「tick 感知」主体（2026-09-27 自治决策层新增）。
    ///
    /// <para>
    /// 实现本接口后，<see cref="PerceptionDecisionLoop"/>
    /// 会在 <c>TickIntent</c> 之前调用 <see cref="OnTick"/>。
    /// 不实现本接口的既有主体行为完全不变。
    /// </para>
    /// </summary>
    public interface ITickAwareAgent
    {
        void OnTick(int tick);
    }

    public interface IFactionAgent : IAgent
    {
        string FactionId { get; }
        IEnumerable<IGroupAgent> SubGroups { get; }
        void DeclareWar(string targetFactionId);
        void MakePeace(string targetFactionId);
        void FormAlliance(string targetFactionId);
    }

    public interface IGroupAgent : IAgent
    {
        string GroupId { get; }
        string ParentFactionId { get; }
        IEnumerable<INpcAgent> Members { get; }
        int Vote(Proposal p);
        void ReplaceVipNpc(VipNpc oldVip);
        void GenerateNewVipNpc(VipNpcPosition pos);
    }

    public interface INpcAgent : IAgent
    {
        string NpcId { get; }
        string Name { get; }
        VipNpc VipNpc { get; }
        Alertness Alertness { get; }
        RelationshipSet Relationships { get; }
        PersonalAgenda Agenda { get; }
        void OnPurgeAttempt(PurgeAttempt ctx);
    }

    public class BehaviorCatalog
    {
        public const int MaxPerLayer = 23;
        public const int MaxTotal = 69;
        public int Count { get; private set; }
        public void Add(Behavior b) { Count++; }
    }

    /// <summary>
    /// 感知事件 = 一次投递抵达主体（ADR-0006 D1 + ADR-0005 D1 的接口落点）。
    ///
    /// <para>
    /// <b>2026-09-25 桥实现补字段</b>：增 <see cref="Message"/>。原形态只有
    /// <c>Tick</c> + <c>Payload</c>，主体无法区分"我收到了哪条投递副本、走什么渠道、
    /// 保真度多少"—— 而这三项正是 D3/D4 的全部内容（fidelity 还是三档置信度的来源）。
    /// </para>
    ///
    /// <para>
    /// <b>纪律</b>（agents/constraints.md §四.5 #8）：主体感知**只能**来自
    /// <see cref="MessageBus"/> 的投递。不得由调用方直接塞入全局状态。
    /// <see cref="Message"/> 为 null 表示"非投递来源的内部触发"，属例外情形，
    /// 引擎侧不得以它作为读取世界真相的入口。
    /// </para>
    /// </summary>
    public class PerceptionEvent
    {
        public int Tick { get; set; }

        /// <summary>投递内容。约定为 <see cref="OccurredEvent"/>（同一程序集内不强类型化，保留既有宽松契约）。</summary>
        public object Payload { get; set; }

        /// <summary>本次投递副本（eventId / tArrive / fidelity / channel）。null = 非投递来源。</summary>
        public Message Message { get; set; }
    }

    public class Proposal
    {
        public string Id { get; set; }
        public string Description { get; set; }
    }

    public class VipNpc
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public int BreakProgress { get; set; }
        public float Consensus { get; set; }
    }

    public enum VipNpcPosition { Chairman, CoreStaff, Deputy, Advisor }

    public class Alertness
    {
        public float Value { get; set; }
    }

    public class RelationshipSet
    {
        private readonly List<Relationship> _rels = new();
        public IReadOnlyList<Relationship> Relationships => _rels;
        public void Add(Relationship r) => _rels.Add(r);
    }

    public class Relationship
    {
        public string SourceNpcId { get; set; }
        public string TargetNpcId { get; set; }
        public RelationshipType Type { get; set; }
        public int Degree { get; set; }
    }

    public enum RelationshipType { Spouse, Comrade, Enemy, PoliticalOpponent, Mentor, Friend, Neutral }

    public class PersonalAgenda
    {
        public float FaithConflict { get; set; }
        public float AmbitionConflict { get; set; }
        public float ExternalTemptation { get; set; }
        public float MoralAwakening { get; set; }
        public float TreatmentDissatisfaction { get; set; }
    }

    public class PurgeAttempt
    {
        public string TargetNpcId { get; set; }
        public int ExecutorGroupId { get; set; }
    }
}

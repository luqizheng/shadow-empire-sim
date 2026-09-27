using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // ADR-0008 D1 · 管道阶段 2 与阶段 3
    //   PendingOccurrence（计划态 · 持有中 · 可撤销）
    //   OccurredEvent（已发生 · append-only · 公理 5）
    // ============================================================================

    /// <summary>
    /// 计划态（ADR-0008 D1 阶段 2）。
    ///
    /// 这是本 ADR 最重要的新增概念——事件不是"点"，可能是"跨 tick 持有的候选态"。
    /// 用户例子「换家主」需要连续 8 个检查间隔（tick 计）检查、支持率跌破就撤销：
    /// 这不是一个事件，是一个活着的状态机实例。
    /// </summary>
    public class PendingOccurrence
    {
        /// <summary>计划 id（单调递增）。</summary>
        public int Id { get; set; }

        /// <summary>来源决议 id。</summary>
        public int FromResolution { get; set; }

        /// <summary>到期 tick（绝对值）。</summary>
        public int ScheduledTick { get; set; }

        /// <summary>条件集（每个检查点重新求值）。</summary>
        public ConditionSet Conditions { get; set; }

        /// <summary>状态。</summary>
        public ResolutionStatus Status { get; set; } = ResolutionStatus.Waiting;

        /// <summary>检查进度（null = 无周期性检查，到期即执行）。</summary>
        public CheckProgress Progress { get; set; }

        /// <summary>发起人（快照，非活引用）。</summary>
        public SubjectRef Initiator { get; set; }

        /// <summary>目标人（快照）。落地时不得引用活对象。</summary>
        public List<TargetRef> Targets { get; set; } = new List<TargetRef>();

        /// <summary>事件骨架（快照）。</summary>
        public EventSkeleton Skeleton { get; set; }

        /// <summary>决策层级。</summary>
        public AgentLayer OriginLayer { get; set; }

        /// <summary>决议 tick（保留"决策→发生"间隔的证据）。</summary>
        public int ResolvedTick { get; set; }

        /// <summary>优先级。</summary>
        public int Priority { get; set; }

        /// <summary>可否被中断。</summary>
        public bool Interruptible { get; set; } = true;

        /// <summary>可逆性。</summary>
        public Reversibility Reversibility { get; set; } = Reversibility.Reversible;

        /// <summary>父事件（因果链）。</summary>
        public List<int> CauseIds { get; set; } = new List<int>();

        /// <summary>被哪个新决议取代（-1 = 无）。</summary>
        public int SupersededBy { get; set; } = -1;

        /// <summary>
        /// 同一 tick 排序的**随机 tiebreak 键**（2026-09-25 · 用户「必要的随机」：甲称帝 vs 张山暗杀同一 tick）。
        ///
        /// <para>
        /// 由 `tiebreak.&lt;pendingId&gt;` 域流在**计划创建时一次性**取定并随计划持久，故：
        /// </para>
        /// <list type="number">
        ///   <item><b>同种子逐位可复现</b>（ADR-0001 D2 分域流）；</item>
        ///   <item><b>新增 / 删除一个计划不扰动其余计划的次序</b> —— 这正是"tick 级批次洗牌"
        ///         做不到的：洗牌会因为同一 tick 多了一个事件而改变别人的先后，违反
        ///         ADR-0006 D8「新增/删除一个主体不改变其他主体的序列」的初衷。</item>
        /// </list>
        /// </summary>
        public double Tiebreak { get; set; }

        /// <summary>终结者（ADR-0008 D8.8）。</summary>
        public string ClosedBy { get; set; }

        /// <summary>证据链。</summary>
        public ConditionEvidence Evidence { get; set; }

        /// <summary>写入世界史的节点 id。</summary>
        public int HistoryNodeId { get; set; } = -1;

        /// <summary>玩家可见性。</summary>
        public ResolutionVisibility Visibility { get; set; } = ResolutionVisibility.Full;

        /// <summary>是否处于"等待玩家确认"的挂起态（D7.5 分支 C 玩家路由）。</summary>
        public bool AwaitingPlayerConfirmation { get; set; }

        /// <summary>挂起开始 tick（用于超时判定）。</summary>
        public int ConfirmationHangSince { get; set; } = -1;

        /// <summary>
        /// 目标撤回触发（ADR-0019 D2 · <see cref="RetractionTrigger.None"/> = 非目标撤回）。
        /// 供终态留痕与归因（P4：「为何没发生」必须能追到具体成因）。
        /// </summary>
        public RetractionTrigger RetractionTrigger { get; set; } = RetractionTrigger.None;

        /// <summary>被判定无效的目标 id（归因用 · P4）。</summary>
        public string RetractionTargetId { get; set; }

        public PendingOccurrence() { }

        public PendingOccurrence Clone()
        {
            var p = new PendingOccurrence
            {
                Id = Id,
                FromResolution = FromResolution,
                ScheduledTick = ScheduledTick,
                Conditions = Conditions == null ? null : Conditions.Clone(),
                Status = Status,
                Progress = Progress == null ? null : Progress.Clone(),
                Initiator = Initiator == null ? null : Initiator.Clone(),
                Skeleton = Skeleton == null ? null : Skeleton.Clone(),
                OriginLayer = OriginLayer,
                ResolvedTick = ResolvedTick,
                Priority = Priority,
                Interruptible = Interruptible,
                Reversibility = Reversibility,
                CauseIds = new List<int>(CauseIds ?? new List<int>()),
                SupersededBy = SupersededBy,
                Tiebreak = Tiebreak,
                ClosedBy = ClosedBy,
                Evidence = Evidence == null ? null : Evidence.Clone(),
                HistoryNodeId = HistoryNodeId,
                Visibility = Visibility,
                AwaitingPlayerConfirmation = AwaitingPlayerConfirmation,
                ConfirmationHangSince = ConfirmationHangSince,
                RetractionTrigger = RetractionTrigger,
                RetractionTargetId = RetractionTargetId,
                Targets = new List<TargetRef>(),
            };
            if (Targets != null)
            {
                for (int i = 0; i < Targets.Count; i++)
                {
                    p.Targets.Add(Targets[i] == null ? null : Targets[i].Clone());
                }
            }
            return p;
        }

        /// <summary>是否为终态（不再推进）。</summary>
        public bool IsTerminal
        {
            get
            {
                return Status == ResolutionStatus.Triggered
                    || Status == ResolutionStatus.Cancelled
                    || Status == ResolutionStatus.Expired
                    || Status == ResolutionStatus.Superseded;
            }
        }
    }

    /// <summary>
    /// 已发生事件（ADR-0008 D1 阶段 3）。
    ///
    /// 扩展 ADR-0006 D1 的 Event：新增 initiator / targets / fromResolution / resolvedTick。
    /// 一旦落地即 append-only，受公理 5 保护（reversibility = Irreversible）。
    /// </summary>
    public class OccurredEvent
    {
        /// <summary>事件 id（单调递增，全局唯一）。</summary>
        public int Id { get; set; }

        /// <summary>发生 tick。"tick 1.4"→ 这里是 1.4，不是 1.1。</summary>
        public int TOccur { get; set; }

        /// <summary>发生地 + 影响半径。</summary>
        public GeoRef Geo { get; set; }

        /// <summary>机密程度 0-4。</summary>
        public int Secrecy { get; set; }

        /// <summary>客观级别 0-5。</summary>
        public int Level { get; set; }

        /// <summary>事件源（既有枚举，R-12 零消费点之一）。</summary>
        public EventSource Source { get; set; }

        /// <summary>父事件（写入 WorldHistory.CauseIds，解 R-08）。</summary>
        public List<int> Causes { get; set; } = new List<int>();

        // ---- ADR-0008 新增 4 字段 ----

        /// <summary>发起人（属性 2）。</summary>
        public SubjectRef Initiator { get; set; }

        /// <summary>目标人（属性 3，落地时快照）。</summary>
        public List<TargetRef> Targets { get; set; } = new List<TargetRef>();

        /// <summary>谁决议的（因果链上溯）。</summary>
        public int FromResolution { get; set; }

        /// <summary>决议 tick（保留"决策→发生"间隔的证据）。</summary>
        public int ResolvedTick { get; set; }

        /// <summary>事件类型（对应 ImpactType 或自定义）。</summary>
        public string EventType { get; set; }

        /// <summary>描述（展示用）。</summary>
        public string Description { get; set; }

        /// <summary>决策层级。</summary>
        public AgentLayer OriginLayer { get; set; }

        /// <summary>写入世界史的节点 id。</summary>
        public int HistoryNodeId { get; set; } = -1;

        public OccurredEvent() { }

        public OccurredEvent Clone()
        {
            var e = new OccurredEvent
            {
                Id = Id,
                TOccur = TOccur,
                Geo = Geo == null ? null : Geo.Clone(),
                Secrecy = Secrecy,
                Level = Level,
                Source = Source,
                Causes = new List<int>(Causes ?? new List<int>()),
                Initiator = Initiator == null ? null : Initiator.Clone(),
                FromResolution = FromResolution,
                ResolvedTick = ResolvedTick,
                EventType = EventType,
                Description = Description,
                OriginLayer = OriginLayer,
                HistoryNodeId = HistoryNodeId,
                Targets = new List<TargetRef>(),
            };
            if (Targets != null)
            {
                for (int i = 0; i < Targets.Count; i++)
                {
                    e.Targets.Add(Targets[i] == null ? null : Targets[i].Clone());
                }
            }
            return e;
        }

        /// <summary>取出所有 Primary 目标（供 ImpactResolver 使用）。</summary>
        public List<TargetRef> PrimaryTargets()
        {
            var list = new List<TargetRef>();
            if (Targets == null) return list;
            for (int i = 0; i < Targets.Count; i++)
            {
                if (Targets[i] != null && Targets[i].Role == TargetRole.Primary)
                    list.Add(Targets[i]);
            }
            return list;
        }

        /// <summary>取出所有 Bystander（仅投递，不受效果）。</summary>
        public List<TargetRef> Bystanders()
        {
            var list = new List<TargetRef>();
            if (Targets == null) return list;
            for (int i = 0; i < Targets.Count; i++)
            {
                if (Targets[i] != null && Targets[i].Role == TargetRole.Bystander)
                    list.Add(Targets[i]);
            }
            return list;
        }

        /// <summary>产出该事件的纯效果目标（排除 Bystander）。</summary>
        public List<TargetRef> EffectTargets()
        {
            var list = new List<TargetRef>();
            if (Targets == null) return list;
            for (int i = 0; i < Targets.Count; i++)
            {
                var t = Targets[i];
                if (t != null && t.Role != TargetRole.Bystander)
                    list.Add(t);
            }
            return list;
        }
    }
}

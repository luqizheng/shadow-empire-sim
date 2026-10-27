using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // ADR-0008 D1 · 管道阶段 2 与阶段 3
    //   PendingOccurrence（计划态 · 持有中 · 可撤销）
    //   OccurredEvent（已发生 · append-only · 公理 5）
    //
    // 2026-XX 抽象清理：删除所有游戏业务字段
    //   * Progress / CheckAnchor / CheckRecord —— 检查点进度（游戏机制）
    //   * RetractionTrigger / RetractionTargetId —— 撤回痕迹
    //   * AwaitingPlayerConfirmation / ConfirmationHangSince —— 玩家确认挂起
    //   * RevalMode / VoteReq / PlayerReq —— 引擎不再重算条件
    //   计划态只保留"决议 → 何时发生 → 已被通知"的最小集合。
    // ============================================================================

    /// <summary>
    /// 计划态（ADR-0008 D1 阶段 2）。
    ///
    /// 决议被受理后实例化的可撤销态。计划态在 ScheduledTick 之前可被
    /// <see cref="EventEngine.CancelPending"/> 撤销（接缝返回 IsValid? — 调用方决定原因）。
    /// </summary>
    public class PendingOccurrence
    {
        public int Id { get; set; }
        public int FromResolution { get; set; }
        public int ScheduledTick { get; set; }

        /// <summary>同一 tick 排序的随机 tiebreak 键（按 ADR-0001 D2 分域流）。</summary>
        public double Tiebreak { get; set; }

        public ResolutionStatus Status { get; set; } = ResolutionStatus.Waiting;
        public ITarget Initiator { get; set; }
        public List<ITarget> Targets { get; set; } = new List<ITarget>();
        public EventSkeleton Skeleton { get; set; }
        public int ResolvedTick { get; set; }

        public List<int> CauseIds { get; set; } = new List<int>();

        public int SupersededBy { get; set; } = -1;

        public string ClosedBy { get; set; }
        public ConditionEvidence Evidence { get; set; }
        public int HistoryNodeId { get; set; } = -1;

        public PendingOccurrence() { }

        public PendingOccurrence Clone()
        {
            return new PendingOccurrence
            {
                Id = Id,
                FromResolution = FromResolution,
                ScheduledTick = ScheduledTick,
                Tiebreak = Tiebreak,
                Status = Status,
                Initiator = Initiator,
                Skeleton = Skeleton == null ? null : Skeleton.Clone(),
                ResolvedTick = ResolvedTick,
                CauseIds = new List<int>(CauseIds ?? new List<int>()),
                SupersededBy = SupersededBy,
                ClosedBy = ClosedBy,
                Evidence = Evidence == null ? null : Evidence.Clone(),
                HistoryNodeId = HistoryNodeId,
                Targets = new List<ITarget>(Targets ?? new List<ITarget>()),
            };
        }

        public bool IsTerminal
        {
            get { return Status == ResolutionStatus.Triggered || Status == ResolutionStatus.Cancelled; }
        }
    }

    /// <summary>
    /// 已发生事件（ADR-0006 D1 · append-only · 公理 5）。
    ///
    /// 一旦落地即不可撤回。Initiator / Targets 是 ITarget 引用。
    /// </summary>
    public class OccurredEvent
    {
        public int Id { get; set; }
        public int TOccur { get; set; }
        public GeoRef Geo { get; set; }
        public int Secrecy { get; set; }
        public int Level { get; set; }
        public EventSource Source { get; set; }
        public List<int> Causes { get; set; } = new List<int>();

        public ITarget Initiator { get; set; }
        public List<ITarget> Targets { get; set; } = new List<ITarget>();
        public int FromResolution { get; set; }
        public int ResolvedTick { get; set; }
        public string EventType { get; set; }
        public string Description { get; set; }
        public int HistoryNodeId { get; set; } = -1;

        public OccurredEvent() { }

        public OccurredEvent Clone()
        {
            return new OccurredEvent
            {
                Id = Id,
                TOccur = TOccur,
                Geo = Geo == null ? null : Geo.Clone(),
                Secrecy = Secrecy,
                Level = Level,
                Source = Source,
                Causes = new List<int>(Causes ?? new List<int>()),
                Initiator = Initiator,
                FromResolution = FromResolution,
                ResolvedTick = ResolvedTick,
                EventType = EventType,
                Description = Description,
                HistoryNodeId = HistoryNodeId,
                Targets = new List<ITarget>(Targets ?? new List<ITarget>()),
            };
        }

        /// <summary>所有目标（2026-XX：引擎不再区分角色）。</summary>
        public List<ITarget> AllTargets()
        {
            return Targets == null ? new List<ITarget>() : new List<ITarget>(Targets);
        }
    }
}
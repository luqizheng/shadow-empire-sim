using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件引擎（**2026-XX 抽象清理最终版**）。
    ///
    /// <para>
    /// <b>职责</b>（极简）：
    /// </para>
    /// <list type="number">
    ///   <item><see cref="SubmitResolution"/>：决议入史 + 创建计划态（含条件检查 + 配额闸门）</item>
    ///   <item><see cref="AdvanceTo"/>：按 tick 推进到期计划 → 落地成 OccurredEvent</item>
    ///   <item><see cref="OnEventOccurred"/>：事件落地通知</item>
    ///   <item>全部状态变迁写入 <see cref="WorldHistory"/></item>
    /// </list>
    ///
    /// <para>
    /// <b>不负责</b>（已下沉宿主层 / 接缝）：
    /// </para>
    /// <list type="bullet">
    ///   <item>评估"目标还算不算有效"——属游戏状态系统（ITargetStateProvider 已删除）</item>
    ///   <item>玩家确认/投票——属游戏交互（OnPlayerConfirmationRequested 等已删除）</item>
    ///   <item>检查点进度（连续 N 个间隔达标）——属游戏机制（CheckProgress 已删除）</item>
    ///   <item>二次确认（Reconfirm）——属游戏决策（已删除）</item>
    ///   <item>到期重算条件（Recheck）——属游戏策略（已删除）</item>
    /// </list>
    /// </summary>
    public class EventEngine
    {
        private readonly WorldState _world;
        private readonly WorldHistory _history;
        private readonly WorldStateReader _reader;
        private readonly ConditionEvaluator _evaluator;

        private readonly List<PendingOccurrence> _pending = new List<PendingOccurrence>();
        private readonly List<OccurredEvent> _occurred = new List<OccurredEvent>();

        private int _nextResolutionId = 1;
        private int _nextPendingId = 1;
        private int _nextOccurredId = 1;

        /// <summary>展示职责接缝（决议/事件/进度的字符串与字典形状）。</summary>
        public IEventFormatter Formatter { get; set; } = new DefaultEventFormatter();

        /// <summary>事件原因分类接缝（6 个语义 key → 落盘字符串）。</summary>
        public IEventClassifier Classifier { get; set; } = new DefaultEventClassifier();

        /// <summary>发起人归并接缝（ITarget → EventSource）。</summary>
        public IInitiatorClassifier InitiatorClassifier { get; set; } = new DefaultInitiatorClassifier();

        /// <summary>
        /// 计划态数量上限（**默认 30 = `[GAME-TUNING-DEFAULT]`**，宿主装配时应从
        /// <c>TuningParams.MaxPendingPerFaction</c> 读入并覆盖）。
        /// </summary>
        public int MaxPendingPerFaction { get; set; } = 30;

        /// <summary>事件落地时通知外部（供 EventBus 接管）。</summary>
        public Action<OccurredEvent> OnEventOccurred { get; set; }

        public EventEngine(
            WorldState world,
            WorldHistory history,
            WorldStateReader reader)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _evaluator = new ConditionEvaluator(_reader);
        }

        // ====================================================================
        // 只读访问
        // ====================================================================

        public IReadOnlyList<PendingOccurrence> Pending { get { return _pending.AsReadOnly(); } }
        public IReadOnlyList<OccurredEvent> Occurred { get { return _occurred.AsReadOnly(); } }

        public List<PendingOccurrence> InFlight()
        {
            var list = new List<PendingOccurrence>();
            for (int i = 0; i < _pending.Count; i++)
            {
                if (!_pending[i].IsTerminal) list.Add(_pending[i]);
            }
            return list;
        }

        public PendingOccurrence GetPending(int id)
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].Id == id) return _pending[i];
            }
            return null;
        }

        // ====================================================================
        // 阶段 1 → 阶段 2：决议提交
        // ====================================================================

        /// <summary>
        /// 提交决议。产出计划态（可撤销）。
        ///
        /// <para>
        /// 流程：
        /// </para>
        /// <list type="number">
        ///   <item>决议入史（"1.1 号定的"）</item>
        ///   <item>决议 Outcome != Passed → 不产出计划态（决议未通过）</item>
        ///   <item>配额满则检查,无空位 → 不产出计划态</item>
        ///   <item>条件检查（仅在 SubmitResolution 时刻；引擎不重算）</item>
        ///   <item>产出计划态,挂上 StableId/CauseIds</item>
        /// </list>
        /// </summary>
        public PendingOccurrence SubmitResolution(Resolution r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));

            if (r.Id <= 0) r.Id = _nextResolutionId++;
            else if (r.Id >= _nextResolutionId) _nextResolutionId = r.Id + 1;

            // 决议入史
            r.HistoryNodeId = RecordHistory(
                tick: r.ResolvedTick,
                type: Classifier.ResolutionRecorded(),
                description: Formatter.DescribeResolution(r),
                causeIds: r.Causes);

            // 未通过 → 不产出计划态
            if (r.Outcome != ResolutionOutcome.Passed)
            {
                r.Status = ResolutionStatus.Cancelled;
                r.ClosedBy = "决议未通过: " + r.Outcome;
                RecordHistory(
                    tick: r.ResolvedTick,
                    type: Classifier.PendingCancelled(),
                    description: "决议未通过，未生成计划: " + Formatter.DescribeResolution(r),
                    causeIds: new List<int> { r.HistoryNodeId });
                return null;
            }

            // 配额闸门
            if (CountInFlightFor(r.Initiator) >= MaxPendingPerFaction)
            {
                r.Status = ResolutionStatus.Cancelled;
                r.ClosedBy = "计划态配额已满";
                RecordHistory(
                    tick: r.ResolvedTick,
                    type: Classifier.PendingCancelled(),
                    description: "计划态配额已满，拒绝新计划: " + Formatter.DescribeResolution(r),
                    causeIds: new List<int> { r.HistoryNodeId });
                return null;
            }

            // 条件检查（仅在 SubmitResolution 时刻）
            if (r.Conditions != null && r.Conditions.Conditions != null && r.Conditions.Conditions.Count > 0)
            {
                var result = _evaluator.Evaluate(r.Conditions);
                if (result.StructurallyBroken || !result.Passed)
                {
                    r.Status = ResolutionStatus.Cancelled;
                    r.ClosedBy = "决议条件不满足: " + (result.FailedConditionId ?? "<unknown>");
                    r.Evidence = result.ToEvidence();
                    RecordHistory(
                        tick: r.ResolvedTick,
                        type: Classifier.PendingCancelled(),
                        description: "决议条件不满足: " + Formatter.DescribeResolution(r)
                            + " · " + (result.FailedConditionId ?? "<unknown>"),
                        causeIds: new List<int> { r.HistoryNodeId });
                    return null;
                }
            }

            int pendingId = _nextPendingId++;
            var p = new PendingOccurrence
            {
                Id = pendingId,
                FromResolution = r.Id,
                ScheduledTick = r.ScheduledTick,
                Tiebreak = DrawTiebreak(pendingId),
                Status = ResolutionStatus.Waiting,
                Initiator = r.Initiator,
                Skeleton = r.Skeleton == null ? null : r.Skeleton.Clone(),
                ResolvedTick = r.ResolvedTick,
                CauseIds = new List<int>(r.Causes ?? new List<int>()) { r.HistoryNodeId },
                Targets = new List<ITarget>(r.Targets ?? new List<ITarget>()),
            };

            _pending.Add(p);
            return p;
        }

        /// <summary>
        /// 同一 tick 到期计划的处理序（2026-XX 简化 · 仅 2 键）：
        ///   1. ScheduledTick 升序
        ///   2. Tiebreak 升序（同种子可复现）
        ///   3. Id 升序（兜底保证全序）
        /// </summary>
        private static int ComparePendingStable(PendingOccurrence a, PendingOccurrence b)
        {
            if (a.ScheduledTick != b.ScheduledTick)
                return a.ScheduledTick.CompareTo(b.ScheduledTick);
            int byTiebreak = a.Tiebreak.CompareTo(b.Tiebreak);
            if (byTiebreak != 0) return byTiebreak;
            return a.Id.CompareTo(b.Id);
        }

        /// <summary>
        /// 按 `tiebreak.&lt;pendingId&gt;` 域流取同一 tick 排序键（ADR-0001 D2 分域流）。
        /// </summary>
        private double DrawTiebreak(int pendingId)
        {
            return new SimRNG(_world.Seed, "tiebreak." + pendingId).NextFloat(0f, 1f);
        }

        // ====================================================================
        // 按 tick 推进
        // ====================================================================

        /// <summary>
        /// 推进到指定 tick。处理所有到期事项。
        /// </summary>
        public List<OccurredEvent> AdvanceTo(int tick)
        {
            var produced = new List<OccurredEvent>();

            var due = new List<PendingOccurrence>();
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.IsTerminal) continue;
                if (p.ScheduledTick <= tick) due.Add(p);
            }

            // 稳定序：ScheduledTick → Tiebreak → Id
            due.Sort(ComparePendingStable);

            for (int i = 0; i < due.Count; i++)
            {
                var ev = TriggerPending(due[i], tick);
                if (ev != null) produced.Add(ev);
            }

            return produced;
        }

        // ====================================================================
        // 终结动作
        // ====================================================================

        /// <summary>落地：Pending → Occurred，写入世界史。</summary>
        private OccurredEvent TriggerPending(PendingOccurrence p, int tick)
        {
            var ev = new OccurredEvent
            {
                Id = _nextOccurredId++,
                TOccur = tick,
                Geo = p.Skeleton != null && p.Skeleton.Geo != null ? p.Skeleton.Geo.Clone() : null,
                Secrecy = p.Skeleton != null ? p.Skeleton.Secrecy : 0,
                Level = p.Skeleton != null ? p.Skeleton.Level : 0,
                Source = InitiatorClassifier.Classify(p.Initiator),
                Causes = new List<int>(p.CauseIds ?? new List<int>()),
                Initiator = p.Initiator,
                FromResolution = p.FromResolution,
                ResolvedTick = p.ResolvedTick,
                EventType = p.Skeleton != null ? p.Skeleton.EventType : "Unknown",
                Description = p.Skeleton != null ? p.Skeleton.Description : null,
                Targets = new List<ITarget>(p.Targets ?? new List<ITarget>()),
            };

            ev.HistoryNodeId = RecordHistory(
                tick: tick,
                type: Classifier.OccurredPrefix() + ev.EventType,
                description: Formatter.DescribeOccurred(ev),
                causeIds: ev.Causes,
                stateChanges: Formatter.BuildOccurredChanges(ev));

            p.Status = ResolutionStatus.Triggered;
            p.ClosedBy = "Triggered at tick " + tick;
            p.HistoryNodeId = ev.HistoryNodeId;

            _occurred.Add(ev);

            if (OnEventOccurred != null) OnEventOccurred(ev);
            return ev;
        }

        /// <summary>撤销：写入 PendingCancelled。</summary>
        public void CancelPending(PendingOccurrence p, int tick, string reason, ConditionResult result = null)
        {
            if (p == null || p.IsTerminal) return;

            p.Status = ResolutionStatus.Cancelled;
            p.ClosedBy = reason;
            if (result != null) p.Evidence = result.ToEvidence();

            RecordHistory(
                tick: tick,
                type: Classifier.PendingCancelled(),
                description: "计划 #" + p.Id + " 撤销: " + reason,
                causeIds: new List<int>(p.CauseIds),
                stateChanges: Formatter.BuildEvidenceChanges(p));
        }

        /// <summary>超期：写入 PendingExpired。</summary>
        public void ExpirePending(PendingOccurrence p, int tick, string reason)
        {
            if (p == null || p.IsTerminal) return;

            p.Status = ResolutionStatus.Cancelled;
            p.ClosedBy = reason ?? "超期";

            RecordHistory(
                tick: tick,
                type: Classifier.PendingExpired(),
                description: "计划 #" + p.Id + " 超期: " + p.ClosedBy,
                causeIds: new List<int>(p.CauseIds),
                stateChanges: Formatter.BuildEvidenceChanges(p));
        }

        // ====================================================================
        // 世界史写入（承 ADR-0004）
        // ====================================================================

        private int RecordHistory(
            int tick,
            string type,
            string description,
            List<int> causeIds,
            Dictionary<string, string> stateChanges = null)
        {
            var node = _history.RecordEvent(
                tickNumber: tick,
                eventType: type,
                description: description,
                causeIds: causeIds,
                stateChanges: stateChanges);
            return node.Id;
        }

        // ====================================================================
        // 辅助
        // ====================================================================

        private int CountInFlightFor(ITarget initiator)
        {
            if (initiator == null) return 0;
            int n = 0;
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.IsTerminal) continue;
                if (p.Initiator == null) continue;
                if (string.Equals(p.Initiator.Id, initiator.Id, StringComparison.Ordinal))
                    n++;
            }
            return n;
        }
    }
}
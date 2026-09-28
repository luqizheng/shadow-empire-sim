using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件引擎（ADR-0008 D1/D7/D7.5）。
    ///
    /// 职责：
    ///   1. 决议 → 计划态的转化（SubmitResolution）
    ///   2. 按 tick 推进（AdvanceTo），检查点触发（D7）
    ///   3. 执行前校验三分支（D7.5）
    ///   4. 全部状态变迁写入 WorldHistory（公理 5，含"未发生"留痕）
    ///
    /// 不负责：
    ///   * 决策机制本身（ADR-0007）
    ///   * 事件落地后的传播（ADR-0006，由 EventBus 接管）
    ///   * 条件语义的正确性（由 ConditionEvaluator + WorldContext 决定）
    /// </summary>
    public class EventEngine
    {
        private readonly WorldState _world;
        private readonly WorldHistory _history;
        private readonly WorldStateReader _reader;
        private readonly ConditionEvaluator _evaluator;
        private readonly IEntityRegistry _entities;

        /// <summary>
        /// 目标状态判定源（ADR-0019 D2/D6 · 用户 2026-09-25「这是实际游戏必须返回的」）。
        /// **必须注入**：引擎对"谁死了/谁出走了/谁被驱逐了"零知识。
        /// </summary>
        private readonly ITargetStateProvider _targetStates;

        private readonly List<PendingOccurrence> _pending = new List<PendingOccurrence>();
        private readonly List<OccurredEvent> _occurred = new List<OccurredEvent>();

        private int _nextResolutionId = 1;
        private int _nextPendingId = 1;
        private int _nextOccurredId = 1;

        /// <summary>计划态数量上限（ADR-0008 待裁定 #4，建议 30/势力）。</summary>
        public int MaxPendingPerFaction { get; set; } = 30;

        /// <summary>
        /// 检查点复检间隔（tick 计数，引擎不感知其物理时长）。默认 30；
        /// 用于初始化 <see cref="CheckAnchor"/>——由 host 按其 tick 密度换算注入。
        /// </summary>
        public int CheckIntervalTicks { get; set; } = 30;

        /// <summary>回调：事件落地时通知外部（供 EventBus 接管）。</summary>
        public Action<OccurredEvent> OnEventOccurred { get; set; }

        /// <summary>
        /// 回调：某条决议**没能成为事件**（= "这件事没有发生"），2026-09-25 第六批追加。
        ///
        /// <para>
        /// <b>为什么需要它</b>：<see cref="OnEventOccurred"/> 只报"发生了什么"，而
        /// **"什么没有发生"同样是玩家必须知道的**（承 ADR-0006 D11「漏报必须事后可见」
        /// 的同源逻辑）—— 用户要看见的正是"称帝那条还没到就作废了"。未发生本来就写世界史，
        /// 但没有回调 → 服务端只能靠轮询或扫历史才能发现。
        /// </para>
        ///
        /// <para>
        /// <b>为什么是中立三参数而不是"计划被撤销"</b>：未发生有**两个入口** ——
        /// ① 检查点 1（决策生成时目标已无效 → **根本不产出计划态**）
        /// ② 执行 tick 撤销 / 超期（有计划态但被 `CancelPending` / `ExpirePending`）。
        /// 两者都没有 `OccurredEvent`，若只对有计划态的那条发通知，入口 ① 就会静默
        /// —— 而那恰恰是"人已经死了，你还派人去"的情形。故参数取
        /// **（发起人, 事件类型, 原因）**，与具体载体解耦。
        /// </para>
        ///
        /// <para><b>不改变任何判定</b>，纯观察口。</para>
        /// </summary>
        public Action<SubjectRef, string, string> OnNotOccurred { get; set; }

        /// <summary>回调：需要玩家确认时通知外部（供 UI 弹窗）。返回 true = 玩家同意执行。</summary>
        public Func<PendingOccurrence, bool> OnPlayerConfirmationRequested { get; set; }

        /// <summary>回调：需要 AI 重新投票时通知外部。返回 true = 投票通过。</summary>
        public Func<PendingOccurrence, bool> OnVoteReconfirmRequested { get; set; }

        /// <summary>
        /// 装配事件引擎。
        ///
        /// <para>
        /// <b>2026-09-25 · 目标状态接缝</b>：新增 <paramref name="targetStates"/>（必填）——
        /// ADR-0019 的"目标消失 → 决策撤回"需要"目标还算不算有效"这个答案，
        /// 而它只能由游戏层给出（用户拍板：「这是实际游戏必须返回的」）。
        /// 不注入 = 编译不过，**不静默退化**（承 <see cref="IImpactResolver"/> 同款纪律）。
        /// </para>
        ///
        /// <para>
        /// <paramref name="entities"/> 仍为可选（<see cref="WorldContext"/> 的
        /// <c>entities.X.alive</c> 路径条件用），与 <paramref name="targetStates"/> 分工不同：
        /// 前者供**条件求值**读取实体状态，后者供**目标撤回判定**给出成因分类。
        /// </para>
        /// </summary>
        public EventEngine(
            WorldState world,
            WorldHistory history,
            WorldStateReader reader,
            ITargetStateProvider targetStates,
            IEntityRegistry entities = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _targetStates = targetStates ?? throw new ArgumentNullException(
                nameof(targetStates),
                "必须注入 ITargetStateProvider —— 目标状态（有效/无效）由实际游戏层返回，"
                + "引擎不提供默认实现（2026-09-25 用户拍板 · 见 ITargetStateProvider 头注）");
            _entities = entities;

            if (_reader.EntityRegistry == null && entities != null)
            {
                _reader.EntityRegistry = entities;
            }

            _evaluator = new ConditionEvaluator(_reader);
        }

        // ====================================================================
        // 只读访问
        // ====================================================================

        public IReadOnlyList<PendingOccurrence> Pending { get { return _pending.AsReadOnly(); } }
        public IReadOnlyList<OccurredEvent> Occurred { get { return _occurred.AsReadOnly(); } }

        /// <summary>在途（尚未终结）的计划态。</summary>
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
        // 阶段 1 → 阶段 2：决议提交（ADR-0008 D1）
        // ====================================================================

        /// <summary>
        /// 提交决议。产出计划态（可撤销）。
        ///
        /// 若决议 Outcome != Passed（被否决 / 独裁反噬），仍写入历史但不产出计划态。
        /// </summary>
        public PendingOccurrence SubmitResolution(Resolution r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));

            if (r.Id <= 0) r.Id = _nextResolutionId++;
            else if (r.Id >= _nextResolutionId) _nextResolutionId = r.Id + 1;

            // 决议本身入史（"1.1 号定的"）
            r.HistoryNodeId = RecordHistory(
                tick: r.ResolvedTick,
                type: "ResolutionRecorded",
                description: DescribeResolution(r),
                causeIds: r.CauseIds);

            // 未通过 → 不产出计划态
            if (r.Outcome != ResolutionOutcome.Passed)
            {
                r.Status = ResolutionStatus.Cancelled;
                r.ClosedBy = "决议未通过: " + r.Outcome;
                RecordHistory(
                    tick: r.ResolvedTick,
                    type: "PendingCancelled",
                    description: "决议未通过，未生成计划: " + DescribeResolution(r),
                    causeIds: new List<int> { r.HistoryNodeId });
                return null;
            }

            // 配额闸门（ADR-0008 D9 连带）
            if (CountInFlightFor(r.Initiator) >= MaxPendingPerFaction)
            {
                r.Status = ResolutionStatus.Cancelled;
                r.ClosedBy = "计划态配额已满";
                RecordHistory(
                    tick: r.ResolvedTick,
                    type: "PendingCancelled",
                    description: "计划态配额已满，拒绝新计划: " + DescribeResolution(r),
                    causeIds: new List<int> { r.HistoryNodeId });
                return null;
            }

            // ============================================================
            // ADR-0019 D6 · 检查点 1「决策生成时（立即检查）」
            //
            // 只处理**自动类**（死亡 / 消失 / 前提失效）—— 这类目标无效在决策生成时
            // 已成事实，直接不产出计划态（"后继对他的实际事件是无效的"）。
            //
            // **玩家选择类**（被驱逐 / 出走）刻意留到检查点 3 —— 那是"临门一脚还要不要
            // 继续"的问题，在生成计划时问没有意义。
            // ============================================================
            var retractionAtResolve = RetractionPolicy.Evaluate(r.Targets, _targetStates);
            if (!retractionAtResolve.IsValid
                && RetractionPolicy.IsAutomatic(retractionAtResolve.Trigger))
            {
                r.Status = ResolutionStatus.Cancelled;
                r.ClosedBy = "决策生成时" + retractionAtResolve + "（自动撤回）";
                RecordHistory(
                    tick: r.ResolvedTick,
                    type: "PendingCancelled",
                    description: "目标无效，未生成计划: " + DescribeResolution(r)
                        + " · " + retractionAtResolve,
                    causeIds: new List<int> { r.HistoryNodeId },
                    stateChanges: RetractionChanges(retractionAtResolve));
                NotifyNotOccurred(
                    r.Initiator, r.Skeleton == null ? null : r.Skeleton.EventType,
                    "决策生成时" + retractionAtResolve);
                return null;
            }

            int pendingId = _nextPendingId++;
            var p = new PendingOccurrence
            {
                Id = pendingId,
                FromResolution = r.Id,
                ScheduledTick = r.ScheduledTick,
                Tiebreak = DrawTiebreak(pendingId),
                Conditions = r.Conditions == null ? new ConditionSet() : r.Conditions.Clone(),
                Status = ResolutionStatus.Waiting,
                Progress = r.Progress == null ? null : r.Progress.Clone(),
                Initiator = r.Initiator == null ? null : r.Initiator.Clone(),
                Skeleton = r.Skeleton == null ? null : r.Skeleton.Clone(),
                ResolvedTick = r.ResolvedTick,
                Priority = r.Priority,
                Interruptible = r.Interruptible,
                Reversibility = Reversibility.Reversible,
                CauseIds = new List<int>(r.CauseIds ?? new List<int>()) { r.HistoryNodeId },
                Visibility = r.Visibility,
                Targets = new List<TargetRef>(),
            };

            // ADR-0008 待裁定 #12（2026-09-21 采纳为断言）：
            // 拒绝 Reconfirm + PlayerReq 共存的计划 —— 共存会让 Reconfirm 被静默绕过。
            p.Conditions.Validate();

            if (r.Targets != null)
            {
                for (int i = 0; i < r.Targets.Count; i++)
                {
                    p.Targets.Add(r.Targets[i] == null ? null : r.Targets[i].Clone());
                }
            }

            // 初始化检查锚点（ADR-0008 D3：锚定间隔内偏移）
            if (p.Progress != null && p.Progress.Anchor == null && p.Progress.Required > 0)
            {
                p.Progress.Anchor = new CheckAnchor(
                    anchorOffset: r.ResolvedTick % CheckIntervalTicks,
                    intervalTicks: CheckIntervalTicks,
                    firstCheckTick: r.ResolvedTick + CheckIntervalTicks);
            }

            _pending.Add(p);
            return p;
        }

        // ====================================================================
        // 按 tick 推进（ADR-0008 D1 状态机 + D7 + D7.5）
        // ====================================================================

        /// <summary>
        /// 推进到指定 tick。处理所有到期事项。
        ///
        /// 处理顺序（承 ADR-0006 D8 稳定序）：
        ///   (ScheduledTick, PendingId) 三元组排序 —— 禁止依赖插入序。
        ///
        /// 返回本次推进中产出的事件。
        /// </summary>
        public List<OccurredEvent> AdvanceTo(int tick)
        {
            var produced = new List<OccurredEvent>();

            // 1. 检查点推进（可能触发计划提前落地）
            AdvanceChecks(tick);

            // 2. 到期计划处理（稳定序）
            var due = new List<PendingOccurrence>();
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.IsTerminal) continue;
                if (p.ScheduledTick <= tick) due.Add(p);
            }

            // 稳定序：ScheduledTick asc → Id asc
            due.Sort(ComparePendingStable);

            for (int i = 0; i < due.Count; i++)
            {
                var ev = ProcessDue(due[i], tick);
                if (ev != null) produced.Add(ev);
            }

            return produced;
        }

        /// <summary>
        /// 同一 tick 到期计划的处理序（2026-09-25 扩展 · 用户「**必要的随机**」）。
        ///
        /// <para>
        /// <b>四级键</b>：
        /// </para>
        /// <list type="number">
        ///   <item><b>到期 tick 升序</b> —— 先到期先处理（不变）。</item>
        ///   <item><b>优先级降序</b> —— 高者先落地（ADR-0008 D8.6.1 `priority` **首次被消费**；
        ///         原文用途为"闸门满时谁被挤掉"，本文把它扩展到同一 tick 排序）。</item>
        ///   <item><b>不可打断者在前</b> —— <c>interruptible=false</c> = 「不让路」，
        ///         即"旁边有什么大事我都按原时刻执行"（ADR-0008 D8.6.2 **首次被消费**）。</item>
        ///   <item><b>随机 tiebreak 升序</b> —— 同优先级 + 同可打断性时**掷随机**
        ///         （用户例子：甲称帝 vs 张山暗杀同一 tick，两种先后都必须可达）。
        ///         键在计划创建时由 `tiebreak.&lt;pendingId&gt;` 域流取定，同种子可复现。</item>
        ///   <item><b>Id 升序</b> —— 兜底保证全序（防 tiebreak 浮点碰撞），
        ///         使排序结果与遍历 / 集合插入序无关（承 ADR-0006 D8 · R-13 教训）。</item>
        /// </list>
        /// </summary>
        private static int ComparePendingStable(PendingOccurrence a, PendingOccurrence b)
        {
            if (a.ScheduledTick != b.ScheduledTick)
                return a.ScheduledTick.CompareTo(b.ScheduledTick);

            if (a.Priority != b.Priority)
                return ((int)b.Priority).CompareTo((int)a.Priority);    // 高优先级在前（5 档离散枚举，Critical=100 最大）

            if (a.Interruptible != b.Interruptible)
                return a.Interruptible ? 1 : -1;                  // 不可打断者在前

            int byTiebreak = a.Tiebreak.CompareTo(b.Tiebreak);
            if (byTiebreak != 0) return byTiebreak;

            return a.Id.CompareTo(b.Id);
        }

        /// <summary>
        /// 按 `tiebreak.&lt;pendingId&gt;` 域流取同一 tick 排序键（ADR-0001 D2 分域流）。
        ///
        /// <para>
        /// <b>为什么按 pendingId 分域而不是"洗一次牌"</b>：每个计划各有一个**稳定键**，
        /// 于是同一 tick 新增 / 删除一个计划**不会改变其余计划的先后** —— 这正是
        /// ADR-0006 D8 那条"新增/删除一个主体不改变其他主体的序列"的初衷。
        /// tick 级批次洗牌做不到这一点（多一个事件就重洗，别人跟着变）。
        /// </para>
        /// <para>
        /// <b>为什么每域只取一次值</b>：计划 id 单调递增、从不复用，故每个域恰好取一次
        /// —— 不存在"每次调用都从同一初值开始"的重复问题（承 SimRuntime 人物流的教训）。
        /// </para>
        /// </summary>
        private double DrawTiebreak(int pendingId)
        {
            return new SimRNG(_world.Seed, "tiebreak." + pendingId).NextFloat(0f, 1f);
        }

        /// <summary>
        /// 推进所有未完成计划态的检查点（ADR-0008 D7）。
        ///
        /// 用户例子：连续 8 个检查间隔达标（tick 计）→ 8/8 触发。
        /// v0.2 裁定：任一检查失败 → 直接 Cancelled（不重置、不续算）。
        /// </summary>
        private void AdvanceChecks(int tick)
        {
            // 快照遍历（AdvanceChecks 内部可能新增/终结计划）
            var snapshot = new List<PendingOccurrence>(_pending);

            for (int i = 0; i < snapshot.Count; i++)
            {
                var p = snapshot[i];
                if (p.IsTerminal) continue;
                if (p.Progress == null) continue;
                if (p.Progress.Anchor == null) continue;
                if (p.AwaitingPlayerConfirmation) continue;   // 挂起中不推进检查

                var anchor = p.Progress.Anchor;

                // 计算下一个检查 tick
                int nextCheck = anchor.LastCheckTick < 0
                    ? anchor.FirstCheckTick
                    : anchor.LastCheckTick + anchor.IntervalTicks;

                if (nextCheck > tick) continue;

                RunCheck(p, nextCheck);

                // 检查可能已终结计划（Cancelled）或完成进度（不终结，等 ScheduledTick）
                anchor.LastCheckTick = nextCheck;
            }
        }

        /// <summary>执行一次检查。</summary>
        private void RunCheck(PendingOccurrence p, int checkTick)
        {
            var progress = p.Progress;
            int before = progress.Current;

            var result = _evaluator.Evaluate(p.Conditions);

            var record = new CheckRecord(checkTick, before, before, CheckOutcome.None);

            if (result.StructurallyBroken)
            {
                // 结构性破坏 → 立即撤销（D7.5 分支 B 的检查点版本）
                record.Outcome = CheckOutcome.StructurallyBroken;
                record.FailedConditionId = result.FailedConditionId;
                record.ActualValue = result.ActualValue;
                record.ProgressAfter = before;
                progress.Records.Add(record);
                progress.LastOutcome = CheckOutcome.StructurallyBroken;

                CancelPending(p, checkTick, "条件结构性破坏: " + result.FailedConditionId, result);
                return;
            }

            if (!result.Passed)
            {
                // v0.2 裁定：失败即撤销，不保留部分进度
                record.Outcome = CheckOutcome.Failed;
                record.FailedConditionId = result.FailedConditionId;
                record.ActualValue = result.ActualValue;
                record.ProgressAfter = before;
                progress.Records.Add(record);
                progress.LastOutcome = CheckOutcome.Failed;

                CancelPending(p, checkTick,
                    "检查未达标（曾达 " + before + "/" + progress.Required + "）", result);
                return;
            }

            // 达标 → 进度推进
            progress.Current = before + 1;
            progress.LastOutcome = CheckOutcome.Passed;
            record.Outcome = CheckOutcome.Passed;
            record.ProgressAfter = progress.Current;
            progress.Records.Add(record);
        }

        /// <summary>
        /// 执行前校验（ADR-0008 D7.5）。
        /// 三分支：条件仍满足 → 落地 / 结构性破坏 → 撤销 / 需确认 → 挂起重征意见。
        /// </summary>
        private OccurredEvent ProcessDue(PendingOccurrence p, int tick)
        {
            // --- 等待玩家确认的挂起态 ---
            if (p.AwaitingPlayerConfirmation)
            {
                return ResumeFromConfirmation(p, tick);
            }

            // ============================================================
            // ADR-0019 D6 · 检查点 3「执行 tick 中」
            //
            // 目标门**先于**条件重算：目标都没了，条件满不满足已无意义。
            // 自动类（死亡 / 消失 / 前提失效）→ 直接撤回；
            // 玩家选择类（被驱逐 / 出走）→ 世界暂停，等玩家作答。
            // ============================================================
            var retraction = RetractionPolicy.Evaluate(p.Targets, _targetStates);
            if (!retraction.IsValid)
            {
                if (RetractionPolicy.IsAutomatic(retraction.Trigger))
                {
                    CancelPending(p, tick, "执行 tick " + retraction + "（自动撤回）", null, retraction);
                    return null;
                }
                return EnterTargetChoice(p, tick, retraction);
            }

            var conditions = p.Conditions ?? new ConditionSet();

            // --- D7.5 分支：无校验模式，直接落地 ---
            if (conditions.RevalMode == RevalidationMode.None)
            {
                return TriggerPending(p, tick);
            }

            // --- 重新求值条件 ---
            var result = _evaluator.Evaluate(conditions);

            // 分支 B：结构性破坏 → 撤销
            if (result.StructurallyBroken)
            {
                CancelPending(p, tick, "执行 tick 条件结构性破坏: " + result.FailedConditionId, result);
                return null;
            }

            // 分支 B'：条件不再满足 → 撤销
            if (!result.Passed)
            {
                CancelPending(p, tick, "执行 tick 条件不满足: " + result.FailedConditionId, result);
                return null;
            }

            // 分支 C：需重新征求意见
            if (conditions.RevalMode == RevalidationMode.Reconfirm)
            {
                return EnterConfirmation(p, tick, conditions);
            }

            // 分支 A：条件仍满足 → 落地
            return TriggerPending(p, tick);
        }

        /// <summary>D7.5 分支 C：进入二次确认（挂起）。</summary>
        private OccurredEvent EnterConfirmation(PendingOccurrence p, int tick, ConditionSet conditions)
        {
            var route = conditions.ConfirmRoute;

            // 按发起人类型自动路由
            if (route == ConfirmationRoute.ByInitiatorKind)
            {
                bool isPlayer = p.Initiator != null && p.Initiator.Kind == RefKind.Player;
                route = isPlayer
                    ? ConfirmationRoute.ForcePlayerPrompt
                    : ConfirmationRoute.ForceVote;
            }

            if (route == ConfirmationRoute.ForcePlayerPrompt)
            {
                // 玩家路由：世界暂停等弹窗
                p.AwaitingPlayerConfirmation = true;
                p.ConfirmationHangSince = tick;

                if (OnPlayerConfirmationRequested != null)
                {
                    bool approved = OnPlayerConfirmationRequested(p);
                    // 回调同步返回则立即结算；返回 false 表示"UI 未就绪/异步"，
                    // 保持挂起，由 ResolvePlayerConfirmation 显式结算。
                    if (approved)
                    {
                        return ResumeFromConfirmation(p, tick);
                    }
                    // 注意：不在此处撤销——玩家可能尚未真正作答。
                }
                return null;
            }

            // AI 路由：再次执行投票
            bool votePassed = true;
            if (OnVoteReconfirmRequested != null)
            {
                votePassed = OnVoteReconfirmRequested(p);
            }

            if (!votePassed)
            {
                CancelPending(p, tick, "执行 tick 二次投票未通过", null);
                return null;
            }

            // 二次确认产出的不是"重试"，是新决议（D7.5 关键点 1）
            SupersedeAndRetrigger(p, tick);
            return TriggerPending(p, tick);
        }

        /// <summary>
        /// ADR-0019 D4 ·「玩家选择」分支（目标被驱逐 / 出走）。
        ///
        /// <para>
        /// 与 D7.5 分支 C **共用同一套挂起载体**（<see cref="PendingOccurrence.AwaitingPlayerConfirmation"/>）——
        /// 不新造机制：两者都是"世界暂停等玩家作答"，只是一个问"要不要执行"，
        /// 一个问"目标没了 / 跑了，还继续吗"。
        /// </para>
        ///
        /// <para>
        /// <b>⚠️ 本批次只开两条出口</b>：玩家撤回 = Aborted（`Cancelled`）· 玩家同意 = 继续原计划。
        /// ADR-0019 D4 的 <b>Partial（部分调整）/ Retargeted（重新定向）尚未实现</b>，登记待补。
        /// </para>
        /// </summary>
        private OccurredEvent EnterTargetChoice(
            PendingOccurrence p, int tick, TargetRetraction retraction)
        {
            p.AwaitingPlayerConfirmation = true;
            p.ConfirmationHangSince = tick;
            p.RetractionTrigger = retraction.Trigger;
            p.RetractionTargetId = retraction.TargetId;

            RecordHistory(
                tick: tick,
                type: "TargetChoiceRequested",
                description: "计划 #" + p.Id + " 目标无效，等玩家选择: " + retraction,
                causeIds: new List<int>(p.CauseIds),
                stateChanges: RetractionChanges(retraction));

            if (OnPlayerConfirmationRequested != null)
            {
                bool approved = OnPlayerConfirmationRequested(p);
                if (approved) return ResumeFromConfirmation(p, tick);
            }
            // 返回 false / 未装回调 = 保持挂起，由 ResolvePlayerConfirmation 显式结算
            return null;
        }

        /// <summary>D7.5：挂起中的计划恢复（玩家已作答）。</summary>
        private OccurredEvent ResumeFromConfirmation(PendingOccurrence p, int tick)
        {
            p.AwaitingPlayerConfirmation = false;

            // 再次校验条件（玩家思考期间世界可能已变）
            var result = _evaluator.Evaluate(p.Conditions);
            if (result.StructurallyBroken || !result.Passed)
            {
                CancelPending(p, tick, "确认期间条件失效: " + result.FailedConditionId, result);
                return null;
            }

            SupersedeAndRetrigger(p, tick);
            return TriggerPending(p, tick);
        }

        /// <summary>
        /// D7.5 关键点 1：二次确认产生新决议，旧决议标 Superseded。
        /// </summary>
        private void SupersedeAndRetrigger(PendingOccurrence p, int tick)
        {
            // 记录旧决议被取代（留痕，ADR-0008 待裁定 #10：两条都入史）
            var oldNode = RecordHistory(
                tick: tick,
                type: "ResolutionSuperseded",
                description: "二次确认产生新决议，旧计划 #" + p.Id + " 被取代",
                causeIds: new List<int>(p.CauseIds));

            // 新计划（新 id、新 causeIds、不继承旧进度）
            int newPendingId = _nextPendingId++;
            var newPending = new PendingOccurrence
            {
                Id = newPendingId,
                FromResolution = p.FromResolution,
                ScheduledTick = tick,                            // 新计划同一 tick 生效
                Tiebreak = DrawTiebreak(newPendingId),
                Conditions = p.Conditions == null ? new ConditionSet() : p.Conditions.Clone(),
                Status = ResolutionStatus.Waiting,
                Progress = null,                               // 不继承进度（v0.2 裁定）
                Initiator = p.Initiator == null ? null : p.Initiator.Clone(),
                Skeleton = p.Skeleton == null ? null : p.Skeleton.Clone(),
                ResolvedTick = tick,
                Priority = p.Priority,
                Interruptible = p.Interruptible,
                Reversibility = Reversibility.Reversible,
                CauseIds = new List<int>(p.CauseIds) { oldNode },
                Visibility = p.Visibility,
                Targets = new List<TargetRef>(),
            };
            if (p.Targets != null)
            {
                for (int i = 0; i < p.Targets.Count; i++)
                {
                    newPending.Targets.Add(p.Targets[i] == null ? null : p.Targets[i].Clone());
                }
            }
            // 新计划不再需要二次确认（已确认过）
            if (newPending.Conditions != null)
            {
                newPending.Conditions.RevalMode = RevalidationMode.None;
            }

            p.Status = ResolutionStatus.Superseded;
            p.SupersededBy = newPending.Id;
            p.ClosedBy = "被新计划 #" + newPending.Id + " 取代";

            _pending.Add(newPending);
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
                Source = SourceFromInitiator(p.Initiator),
                Causes = new List<int>(p.CauseIds ?? new List<int>()),
                Initiator = p.Initiator == null ? null : p.Initiator.Clone(),
                FromResolution = p.FromResolution,
                ResolvedTick = p.ResolvedTick,
                EventType = p.Skeleton != null ? p.Skeleton.EventType : "Unknown",
                Description = p.Skeleton != null ? p.Skeleton.Description : null,
                Targets = new List<TargetRef>(),
            };
            if (p.Targets != null)
            {
                for (int i = 0; i < p.Targets.Count; i++)
                {
                    ev.Targets.Add(p.Targets[i] == null ? null : p.Targets[i].Clone());
                }
            }

            ev.HistoryNodeId = RecordHistory(
                tick: tick,
                type: "Occurred:" + ev.EventType,
                description: DescribeOccurred(ev),
                causeIds: ev.Causes,
                stateChanges: BuildOccurredChanges(ev));

            p.Status = ResolutionStatus.Triggered;
            p.ClosedBy = "Triggered at tick " + tick;
            p.Reversibility = Reversibility.Irreversible;   // 已落地，公理 5 保护
            p.HistoryNodeId = ev.HistoryNodeId;

            // ADR-0008 待裁定 #11：落地也是终态，挂起标志同样必须归零
            // （走 Reconfirm 路径落地时会留下 AwaitingPlayerConfirmation=true）。
            ClearConfirmationHang(p);

            _occurred.Add(ev);

            if (OnEventOccurred != null) OnEventOccurred(ev);
            return ev;
        }

        /// <summary>撤销：写入 PendingCancelled（ADR-0008 D2，未发生也要留痕）。</summary>
        private void CancelPending(
            PendingOccurrence p, int tick, string reason, ConditionResult result,
            TargetRetraction retraction = null)
        {
            p.Status = ResolutionStatus.Cancelled;
            p.ClosedBy = reason;
            if (result != null) p.Evidence = result.ToEvidence();

            // 目标撤回归因（ADR-0019 D2 · P4）——供 BuildEvidenceChanges 写入世界史
            if (retraction != null)
            {
                p.RetractionTrigger = retraction.Trigger;
                p.RetractionTargetId = retraction.TargetId;
            }

            // ADR-0008 待裁定 #11（2026-09-21 采纳）：终态必须清确认挂起标志。
            // 理由：撤销后若 AwaitingPlayerConfirmation 仍为 true，UI 会误以为"仍在等玩家"，
            // 且该标志只对非终态有意义（终态计划不再等待任何外部输入）。
            ClearConfirmationHang(p);

            RecordHistory(
                tick: tick,
                type: "PendingCancelled",
                description: "计划 #" + p.Id + " 撤销: " + reason
                    + (p.Progress != null ? "（进度 " + p.Progress.Current + "/" + p.Progress.Required + "）" : ""),
                causeIds: new List<int>(p.CauseIds),
                stateChanges: BuildEvidenceChanges(p));

            NotifyNotOccurred(
                p.Initiator, p.Skeleton == null ? null : p.Skeleton.EventType, reason);
        }

        private void NotifyNotOccurred(SubjectRef initiator, string eventType, string reason)
        {
            if (OnNotOccurred != null) OnNotOccurred(initiator, eventType, reason);
        }

        /// <summary>超期：写入 PendingExpired。</summary>
        public void ExpirePending(PendingOccurrence p, int tick, string reason)
        {
            if (p == null || p.IsTerminal) return;

            p.Status = ResolutionStatus.Expired;
            p.ClosedBy = reason ?? "超期";

            // ADR-0008 待裁定 #11：同 CancelPending，终态清确认挂起标志。
            ClearConfirmationHang(p);

            RecordHistory(
                tick: tick,
                type: "PendingExpired",
                description: "计划 #" + p.Id + " 超期: " + p.ClosedBy,
                causeIds: new List<int>(p.CauseIds),
                stateChanges: BuildEvidenceChanges(p));
        }

        /// <summary>
        /// 清理确认挂起状态（ADR-0008 待裁定 #11）。
        /// 进入终态（Cancelled / Expired / Occurred）时，挂起标志与挂起时刻都必须归零——
        /// 否则 UI 轮询 <c>AwaitingPlayerConfirmation</c> 时会看到"已撤销但仍在等玩家"的矛盾态。
        /// </summary>
        private static void ClearConfirmationHang(PendingOccurrence p)
        {
            p.AwaitingPlayerConfirmation = false;
            p.ConfirmationHangSince = -1;
        }

        // ====================================================================
        // 玩家确认 / 二次投票的外部结算入口
        // ====================================================================

        /// <summary>玩家对挂起计划作答。approved = true 执行，false 撤回。</summary>
        public OccurredEvent ResolvePlayerConfirmation(int pendingId, bool approved, int tick)
        {
            var p = GetPending(pendingId);
            if (p == null || !p.AwaitingPlayerConfirmation) return null;

            if (!approved)
            {
                // D7.5 关键点 4：二次确认撤回不产生政治成本
                CancelPending(p, tick, "玩家在二次确认时撤回（不产生政治成本）", null);
                return null;
            }

            return ResumeFromConfirmation(p, tick);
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

        private int CountInFlightFor(SubjectRef initiator)
        {
            if (initiator == null) return 0;
            int n = 0;
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.IsTerminal) continue;
                if (p.Initiator == null) continue;
                if (p.Initiator.Kind == initiator.Kind
                    && string.Equals(p.Initiator.Id, initiator.Id, StringComparison.Ordinal))
                    n++;
            }
            return n;
        }

        /// <summary>
        /// 由发起主体类型决定事件源（2026-XX 评审 · 替代 <c>SourceFromLayer</c>）。
        ///
        /// <para>
        /// <b>规则</b>：<c>Initiator.Kind == Player</c> → <see cref="EventSource.Player"/>；
        /// 其余所有 <see cref="SubjectRef"/>（Faction / Group / Npc / City 等）
        /// 一律归 <see cref="EventSource.WorldAutonomy"/>。
        /// null 发起主体（系统引擎触发）→ <see cref="EventSource.SimEngineTrigger"/>。
        /// </para>
        ///
        /// <para>
        /// 历史：本函数原形是 <c>SourceFromLayer(AgentLayer)</c>，把 4 层枚举
        /// 归并成 4 档 EventSource。删除 <see cref="AgentLayer"/> 之后归并维度
        /// 收窄为"是不是玩家发起"，语义更明确。
        /// </para>
        /// </summary>
        private static EventSource SourceFromInitiator(SubjectRef initiator)
        {
            if (initiator == null) return EventSource.SimEngineTrigger;
            if (initiator.Kind == RefKind.Player) return EventSource.Player;
            return EventSource.WorldAutonomy;
        }

        private static string DescribeResolution(Resolution r)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("决议#").Append(r.Id);
            sb.Append(" [").Append(r.Outcome).Append(']');
            if (r.Initiator != null) sb.Append(" 发起=").Append(r.Initiator);
            sb.Append(" 决议=T").Append(r.ResolvedTick);
            sb.Append(" 预定=T").Append(r.ScheduledTick);
            if (r.Progress != null && r.Progress.Required > 0)
                sb.Append(" 进度=").Append(r.Progress.Current).Append('/').Append(r.Progress.Required);
            if (r.Targets != null && r.Targets.Count > 0)
            {
                sb.Append(" 目标=[");
                for (int i = 0; i < r.Targets.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(r.Targets[i]);
                }
                sb.Append(']');
            }
            return sb.ToString();
        }

        private static string DescribeOccurred(OccurredEvent e)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("事件#").Append(e.Id);
            sb.Append(" [").Append(e.EventType).Append(']');
            if (e.Initiator != null) sb.Append(" 发起=").Append(e.Initiator);
            sb.Append(" 发生=T").Append(e.TOccur);
            sb.Append(" (决议=T").Append(e.ResolvedTick).Append(')');
            if (e.Targets != null && e.Targets.Count > 0)
            {
                sb.Append(" 目标=[");
                for (int i = 0; i < e.Targets.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(e.Targets[i]);
                }
                sb.Append(']');
            }
            return sb.ToString();
        }

        private static Dictionary<string, string> BuildOccurredChanges(OccurredEvent e)
        {
            var d = new Dictionary<string, string>();
            d["tOccur"] = e.TOccur.ToString();
            d["resolvedTick"] = e.ResolvedTick.ToString();
            d["leadTime"] = (e.TOccur - e.ResolvedTick).ToString();
            if (e.Initiator != null) d["initiator"] = e.Initiator.ToString();
            d["targetCount"] = (e.Targets == null ? 0 : e.Targets.Count).ToString();
            return d;
        }

        private static Dictionary<string, string> BuildEvidenceChanges(PendingOccurrence p)
        {
            var d = new Dictionary<string, string>();
            d["closedBy"] = p.ClosedBy ?? "";
            if (p.Progress != null)
            {
                d["progress"] = p.Progress.Current + "/" + p.Progress.Required;
            }
            // ADR-0019 · 目标撤回归因（P4："为何没发生"必须可追到具体成因）
            if (p.RetractionTrigger != RetractionTrigger.None)
            {
                d["retractionTrigger"] = p.RetractionTrigger.ToString();
                d["retractionTarget"] = p.RetractionTargetId ?? "";
            }
            if (p.Evidence != null)
            {
                d["evidence.conditionId"] = p.Evidence.ConditionId ?? "";
                d["evidence.expected"] = p.Evidence.Expected ?? "";
                d["evidence.actual"] = p.Evidence.Actual ?? "";
            }
            return d;
        }

        /// <summary>目标撤回的留痕字段（供 CancelPending 之外的写入点复用）。</summary>
        private static Dictionary<string, string> RetractionChanges(TargetRetraction retraction)
        {
            var d = new Dictionary<string, string>();
            d["retractionTrigger"] = retraction.Trigger.ToString();
            d["retractionTarget"] = retraction.TargetId ?? "";
            return d;
        }
    }
}

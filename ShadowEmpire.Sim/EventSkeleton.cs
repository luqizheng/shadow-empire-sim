using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // ADR-0008 · 事件骨架与"决策→发生"管道
    //
    // 三段管道：
    //   Resolution（决议）→ PendingOccurrence（计划态·可撤销）→ OccurredEvent（已发生）
    //
    // 时间单位：一律 int tick（ADR-0001）。tick 单调递增、无物理长度；
    //   历法/回合/天全部下沉宿主层，引擎只记 tick 计数。
    //
    // LangVersion=9 约束（ADR-0003 D2）：不得使用 record struct / file-scoped
    //   namespace / required / 集合表达式。Nullable 已 disable。
    // ============================================================================

    /// <summary>
    /// 引用种类（ADR-0008 D4）。发起人与目标人共用。
    /// </summary>
    public enum RefKind
    {
        Faction,
        Group,
        Npc,
        City,

        /// <summary>系统引擎触发的世界自治事件（引擎侧触发，无具体发起主体）。</summary>
        SimEngine,

        /// <summary>玩家（守夜使）。</summary>
        Player,
    }

    /// <summary>
    /// 目标语义（ADR-0008 D5）。
    /// "打谁"与"扶谁"是两个语义，只有一个 TargetId 无法区分。
    /// </summary>
    public enum TargetRole
    {
        /// <summary>首要目标（斩首对象）。</summary>
        Primary,

        /// <summary>次要目标（波及对象）。</summary>
        Secondary,

        /// <summary>受益方（扶持对象）。</summary>
        Beneficiary,

        /// <summary>
        /// 旁观者：仅被投递（可能泄露情报），不受直接效果。
        /// 这是 ADR-0006 D4「可见性 = 投递判定」的落点——
        /// 精确区分"知道了 ≠ 被影响了"。
        /// </summary>
        Bystander,
    }

    /// <summary>
    /// 条件模式（ADR-0008 D6）。
    /// </summary>
    public enum ConditionMode
    {
        /// <summary>全部满足（短路：遇 false 停）。</summary>
        All,

        /// <summary>任一满足（短路：遇 true 停）。</summary>
        Any,

        /// <summary>
        /// 自定义布尔组合。只允许写"条件间的布尔组合"，
        /// 不允许写任意代码/表达式树（否则违反 ADR-0002 + 不可复现）。
        /// </summary>
        Custom,
    }

    /// <summary>
    /// 条件算子（ADR-0008 D6）。
    /// </summary>
    public enum ConditionOp
    {
        Gte,
        Lte,
        Eq,
        Neq,
        In,
        NotIn,
    }

    /// <summary>
    /// 执行前校验模式（ADR-0008 D7.5）。
    /// </summary>
    public enum RevalidationMode
    {
        /// <summary>到期直接执行，不重查。低风险常规动作。</summary>
        None,

        /// <summary>到期重查条件，结构性破坏则撤销。暗杀 / 调查（目标可能已死）。</summary>
        Recheck,

        /// <summary>
        /// 到期挂起，重新征求意见。
        /// 仅用于"政治上不可逆"的动作（宣战 / 处决 / 称帝）。
        /// 反设计警告：不得作默认——否则弹窗打爆玩家时间预算。
        /// </summary>
        Reconfirm,
    }

    /// <summary>
    /// 二次确认路由（ADR-0008 D7.5）。
    /// </summary>
    public enum ConfirmationRoute
    {
        /// <summary>按发起人类型自动路由（Player → 弹窗 / 其他 → 投票）。</summary>
        ByInitiatorKind,

        /// <summary>强制玩家弹窗。</summary>
        ForcePlayerPrompt,

        /// <summary>强制走投票。</summary>
        ForceVote,
    }

    /// <summary>
    /// 决议状态（ADR-0008 D1 状态机）。
    ///
    /// v0.2 裁定（2026-09-20 21:41）：失败即 Cancelled，不保留部分进度。
    /// 术语 Interrupted 保留供追溯，但不再产出。
    /// </summary>
    public enum ResolutionStatus
    {
        /// <summary>待执行（等待 scheduledTick 或等待检查点推进）。</summary>
        Waiting,

        /// <summary>已落地（进度满 / 到期条件满足）。</summary>
        Triggered,

        /// <summary>已撤销（条件结构性破坏 / 检查失败 / 二次确认否决）。</summary>
        Cancelled,

        /// <summary>已超期（始终未满足）。</summary>
        Expired,

        /// <summary>被新决议取代（D7.5：二次确认产出的不是重试，是新决议）。</summary>
        Superseded,

        /// <summary>
        /// [已否决 · 2026-09-20] 原设计为"某次检查失败 → 进度重置"。
        /// 用户裁定改为直接 Cancelled，理由："避免重复计算压力"。
        /// 保留此枚举值供追溯，sim 不得产出。
        /// </summary>
        InterruptedLegacy,
    }

    /// <summary>
    /// 检查结果（ADR-0008 D7）。
    /// </summary>
    public enum CheckOutcome
    {
        /// <summary>尚未检查。</summary>
        None,

        /// <summary>本次达标。</summary>
        Passed,

        /// <summary>本次不达标。</summary>
        Failed,

        /// <summary>条件结构性破坏（目标不存在等）→ 直接撤销。</summary>
        StructurallyBroken,
    }

    /// <summary>
    /// 发起人 / 目标人引用（ADR-0008 D4/D5）。
    /// </summary>
    public class SubjectRef
    {
        public RefKind Kind { get; set; }
        public string Id { get; set; }

        public SubjectRef() { }

        public SubjectRef(RefKind kind, string id)
        {
            Kind = kind;
            Id = id;
        }

        public override string ToString()
        {
            return Kind + ":" + (Id ?? "<null>");
        }

        public SubjectRef Clone()
        {
            return new SubjectRef(Kind, Id);
        }
    }

    /// <summary>
    /// 目标引用（ADR-0008 D5）。含语义角色与分配权重。
    /// </summary>
    public class TargetRef
    {
        public RefKind Kind { get; set; }
        public string Id { get; set; }
        public TargetRole Role { get; set; }

        /// <summary>多目标时的分配权重（0-1）。单目标时必须 = 1.0。</summary>
        public double Weight { get; set; }

        /// <summary>
        /// **复合目标的第二方**（2026-09-25 · Q87 已裁）。
        ///
        /// <para>
        /// 用户原话：「**目标可以是复合目标，sim 引擎要支持，怎样使用是实际游戏设计的问题**」。
        /// 语义：本引用指向**两方之间的关系**（如「A ↔ B 的关系」），而不是任何单一方。
        /// <c>null</c> / 空 = **单一目标**（既有语义 · 默认）。
        /// </para>
        ///
        /// <para>
        /// <b>引擎只负责"能表达"</b> —— 怎么用（哪条策略用、前置是什么、Δ 怎么算）
        /// 属**游戏层**。与 <see cref="IImpactResolver"/> / <see cref="ITargetStateProvider"/> /
        /// <see cref="IMessageRouting"/> 三个接缝同款分工。
        /// </para>
        ///
        /// <para>
        /// <b>⚠️ 边界（刻意保守）</b>：只支持**二元**（一对）；三元及以上不支持
        /// （策略规格只要求"一对"· YAGNI）。**不新增 `RefKind`** —— 复用既有枚举表达"第二方是什么"，
        /// 避免把结构塞进字符串（那正是本项目反复反对的"路径字符串"模式）。
        /// </para>
        /// </summary>
        public string SecondaryId { get; set; }

        /// <summary>复合目标第二方的种类（<see cref="SecondaryId"/> 非空时有意义）。</summary>
        public RefKind SecondaryKind { get; set; }

        /// <summary>是否**复合目标**（一对关系）。既有单目标代码路径全部不受影响。</summary>
        public bool IsComposite { get { return !string.IsNullOrEmpty(SecondaryId); } }

        public TargetRef() { Weight = 1.0; }

        public TargetRef(RefKind kind, string id, TargetRole role, double weight)
        {
            Kind = kind;
            Id = id;
            Role = role;
            Weight = weight;
        }

        /// <summary>复合目标（一对）的便利构造。</summary>
        public TargetRef(
            RefKind kind, string id,
            RefKind secondaryKind, string secondaryId,
            TargetRole role, double weight)
        {
            Kind = kind;
            Id = id;
            SecondaryKind = secondaryKind;
            SecondaryId = secondaryId;
            Role = role;
            Weight = weight;
        }

        public override string ToString()
        {
            if (IsComposite)
            {
                return Role + "(" + Kind + ":" + (Id ?? "<null>")
                    + " ↔ " + SecondaryKind + ":" + (SecondaryId ?? "<null>")
                    + " w=" + Weight.ToString("F2") + ")";
            }
            return Role + "(" + Kind + ":" + (Id ?? "<null>") + " w=" + Weight.ToString("F2") + ")";
        }

        public TargetRef Clone()
        {
            return new TargetRef(Kind, Id, Role, Weight)
            {
                SecondaryKind = SecondaryKind,
                SecondaryId = SecondaryId,
            };
        }
    }

    /// <summary>
    /// 路径式条件（ADR-0008 D6 · 2026-09-21 更名）。
    ///
    /// 原名 Condition。接口化重构后：
    ///   * 条件本体是接口 <see cref="ICondition"/>（IsMatch / Id / Describe）
    ///   * 路径式实现迁至 <see cref="PathCondition"/>（见 PathCondition.cs）
    ///   * 此处保留 Condition 作为 PathCondition 的**别名**
    ///     （继承 + 构造函数转发），使既有 seed / 剧本 JSON、
    ///     以及场景回归测试的 `new Condition(...)` 写法零改动。
    ///
    /// 新代码请直接用 PathCondition 或实现 ICondition。
    /// </summary>
    public class Condition : PathCondition
    {
        public Condition() : base() { }

        public Condition(string id, string subjectPath, ConditionOp op, params double[] operand)
            : base(id, subjectPath, op, operand) { }
    }

    /// <summary>
    /// 条件集（ADR-0008 D6 + D7.5 扩展 · 2026-09-21 接口化）。
    ///
    /// 投票要求与玩家确认**独立于普通条件**：
    ///   * 投票是"过程"（有 Ballots、有 Outcome），不是状态断言
    ///   * 玩家确认是"外部输入"（世界暂停），不是世界状态读取
    ///
    /// 变更留痕（2026-09-21）：
    ///   Conditions 类型 List&lt;Condition&gt; → List&lt;ICondition&gt;。
    ///   目的：条件可被任意实现替换（组合器 / 代码条件 / 数据条件），
    ///   扩展不再受"路径字符串 + 六算子"限制。
    /// </summary>
    public class ConditionSet
    {
        public ConditionMode Mode { get; set; } = ConditionMode.All;

        /// <summary>
        /// 条件列表（求值顺序 = 数组序，不得重排）。
        ///
        /// 用法：
        ///   * Mode=All  —— 全部满足（短路）
        ///   * Mode=Any  —— 任一满足（短路）
        ///   * Mode=Custom —— 列表中直接放一个组合器（AllOf / AnyOf / Not）；
        ///                    多个条件则隐式 AllOf
        /// </summary>
        public List<ICondition> Conditions { get; set; } = new List<ICondition>();

        /// <summary>
        /// [已废弃 · 2026-09-21] 自定义模式的布尔组合表达式字符串。
        ///
        /// 原由 BoolExprParser 解析（仅支持 AND/OR/NOT + 条件 id）。
        /// 用户裁定废弃，改用组合器（AllOf / AnyOf / Not）——
        /// 表达式解析器只能表达 AND/OR/NOT，加新语义必须改语法，
        /// 且报错信息差；组合器是纯 C# 对象，可嵌套、可单测。
        ///
        /// 字段保留仅为兼容旧 JSON 反序列化，**不再参与求值**。
        /// </summary>
        public string CustomExpression { get; set; }

        // ---- 特殊条件（不可用普通 Condition 表达）----

        /// <summary>发起人投票要求（承 §15.10.3 的 7 票制，门槛 ≥4）。null = 不要求。</summary>
        public VoteRequirement VoteReq { get; set; }

        /// <summary>玩家确认要求。null = 不要求。</summary>
        public PlayerConfirmation PlayerReq { get; set; }

        // ---- D7.5 执行前校验 ----

        /// <summary>执行前校验模式。</summary>
        public RevalidationMode RevalMode { get; set; } = RevalidationMode.Recheck;

        /// <summary>二次确认路由。</summary>
        public ConfirmationRoute ConfirmRoute { get; set; } = ConfirmationRoute.ByInitiatorKind;

        /// <summary>
        /// 校验条件集的自洽性（ADR-0008 待裁定 #12 · 2026-09-21 采纳为断言）。
        ///
        /// <para>
        /// <b>禁止 <c>RevalMode == Reconfirm</c> 与 <c>PlayerReq != null</c> 共存。</b>
        /// 理由：两者语义正交 ——
        /// </para>
        /// <list type="bullet">
        ///   <item><c>PlayerReq</c> 是「<b>这个条件本身</b>要求玩家已确认过」——它在首次检查时
        ///     就会参与求值，未确认即判 false。</item>
        ///   <item><c>Reconfirm</c> 是「<b>执行 tick</b>重新征求意见」的开关——只在计划到期时生效。</item>
        /// </list>
        /// <para>
        /// 共存时：<c>ConditionEvaluator.Evaluate</c> 会先因 <c>PlayerReq</c> 未满足而返回 <c>Passed=false</c>，
        /// 于是 <c>ProcessDue</c> 走<b>分支 B'（Cancelled）</b>，<b>永远到不了分支 C（二次确认）</b>。
        /// 即 <c>Reconfirm</c> 被静默绕过 —— 一个"看起来配了二次确认"的计划实际永不确认。
        /// </para>
        /// <para>需要"首次投票/确认 + 执行 tick 再确认"时，用 <c>VoteReq.VoteOnResolve</c> 表达，
        /// 不要用 <c>PlayerReq</c>（见 <see cref="VoteRequirement.VoteOnResolve"/> 的说明）。</para>
        /// </summary>
        /// <exception cref="InvalidOperationException">当 Reconfirm 与 PlayerReq 共存时。</exception>
        public void Validate()
        {
            if (RevalMode == RevalidationMode.Reconfirm && PlayerReq != null)
            {
                throw new InvalidOperationException(
                    "ConditionSet 不自洽：RevalMode=Reconfirm 与 PlayerReq 不可共存（ADR-0008 待裁定 #12）。"
                    + " PlayerReq 在首次检查即参与求值，会让计划走 Cancelled 分支，"
                    + " Reconfirm（执行 tick 二次确认）被静默绕过。"
                    + " 需『首次确认 + 执行 tick 再确认』时请改用 VoteReq.VoteOnResolve。");
            }
        }

        public ConditionSet Clone()
        {
            var cs = new ConditionSet
            {
                Mode = Mode,
                CustomExpression = CustomExpression,
                RevalMode = RevalMode,
                ConfirmRoute = ConfirmRoute,
                Conditions = new List<ICondition>(),
                VoteReq = VoteReq == null ? null : VoteReq.Clone(),
                PlayerReq = PlayerReq == null ? null : PlayerReq.Clone(),
            };
            if (Conditions != null)
            {
                for (int i = 0; i < Conditions.Count; i++)
                {
                    cs.Conditions.Add(PathCondition.CloneCondition(Conditions[i]));
                }
            }
            return cs;
        }
    }

    /// <summary>
    /// 投票要求（ADR-0008 D6 特殊条件）。
    /// 复用 §15.10.3：票位 主席3 + 核心2 + 副1 + 顾问1 = 7，门槛 ≥4。
    /// </summary>
    public class VoteRequirement
    {
        /// <summary>票主引用（按 SubjectRef 标识）。</summary>
        public List<SubjectRef> BallotHolders { get; set; } = new List<SubjectRef>();

        /// <summary>总票数（默认 7）。</summary>
        public int TotalVotes { get; set; } = 7;

        /// <summary>通过门槛（默认 4）。</summary>
        public int PassingThreshold { get; set; } = 4;

        /// <summary>
        /// 是否在首次发起时投票（true）还是仅在执行 tick 投票（false）。
        /// 两者都要时为 true（首次）+ RevalMode=Reconfirm（执行 tick 再投）。
        /// </summary>
        public bool VoteOnResolve { get; set; } = true;

        public VoteRequirement Clone()
        {
            var v = new VoteRequirement
            {
                TotalVotes = TotalVotes,
                PassingThreshold = PassingThreshold,
                VoteOnResolve = VoteOnResolve,
                BallotHolders = new List<SubjectRef>(),
            };
            if (BallotHolders != null)
            {
                for (int i = 0; i < BallotHolders.Count; i++)
                {
                    v.BallotHolders.Add(BallotHolders[i] == null ? null : BallotHolders[i].Clone());
                }
            }
            return v;
        }
    }

    /// <summary>
    /// 玩家确认要求（ADR-0008 D6 特殊条件）。
    /// 这是"世界暂停 + 外部输入"，必须有独立的挂起机制。
    /// </summary>
    public class PlayerConfirmation
    {
        /// <summary>提示文案（弹窗展示）。</summary>
        public string Prompt { get; set; }

        /// <summary>确认超时（tick）。0 = 不超时（世界一直暂停等玩家）。</summary>
        public int TimeoutTicks { get; set; }

        /// <summary>超时后默认动作。</summary>
        public ResolutionStatus TimeoutDefault { get; set; } = ResolutionStatus.Cancelled;

        /// <summary>撤回是否触发政治成本（D7.5 关键点 4：二次确认撤回不产生政治成本）。</summary>
        public bool WithdrawHasPoliticalCost { get; set; } = false;

        public PlayerConfirmation Clone()
        {
            return new PlayerConfirmation
            {
                Prompt = Prompt,
                TimeoutTicks = TimeoutTicks,
                TimeoutDefault = TimeoutDefault,
                WithdrawHasPoliticalCost = WithdrawHasPoliticalCost,
            };
        }
    }

    /// <summary>
    /// 检查点锚定（ADR-0008 D3）。
    ///
    /// 用户例子："支持率在 tick 9 检查过，下次隔一个间隔再查"
    /// → 记录**间隔内偏移**（绝对 tick % IntervalTicks），而非历法日号。
    ///
    /// 硬约束：
    ///   * 整数 tick 加法，不得用 Math.Pow（ADR-0001 D4）
    ///   * 无历法语义：<see cref="AnchorOffset"/> = -1 表示未锚定，
    ///     首次检查按 <see cref="FirstCheckTick"/> 起算
    /// </summary>
    public class CheckAnchor
    {
        /// <summary>间隔内偏移（绝对 tick % IntervalTicks）。-1 = 未锚定。</summary>
        public int AnchorOffset { get; set; } = -1;

        /// <summary>检查间隔（tick 计数）。</summary>
        public int IntervalTicks { get; set; } = 30;

        /// <summary>首次求值（绝对 tick）。</summary>
        public int FirstCheckTick { get; set; }

        /// <summary>上次检查（绝对 tick）。-1 = 尚未检查。</summary>
        public int LastCheckTick { get; set; } = -1;

        public CheckAnchor() { }

        public CheckAnchor(int anchorOffset, int intervalTicks, int firstCheckTick)
        {
            AnchorOffset = anchorOffset;
            IntervalTicks = intervalTicks;
            FirstCheckTick = firstCheckTick;
            LastCheckTick = -1;
        }

        public CheckAnchor Clone()
        {
            return new CheckAnchor
            {
                AnchorOffset = AnchorOffset,
                IntervalTicks = IntervalTicks,
                FirstCheckTick = FirstCheckTick,
                LastCheckTick = LastCheckTick,
            };
        }
    }

    /// <summary>
    /// 检查进度（ADR-0008 D7）。
    ///
    /// 用户例子：连续 8 个检查间隔达标（tick 计）→ 8/8 发起更换领导人。
    /// v0.2 裁定：任一检查失败 → 直接 Cancelled（不重置、不续算）。
    /// </summary>
    public class CheckProgress
    {
        /// <summary>当前进度（0..Required）。</summary>
        public int Current { get; set; }

        /// <summary>需要达成的检查次数（例：8）。</summary>
        public int Required { get; set; }

        /// <summary>检查 tick 锚定。</summary>
        public CheckAnchor Anchor { get; set; }

        /// <summary>上次检查结果。</summary>
        public CheckOutcome LastOutcome { get; set; } = CheckOutcome.None;

        /// <summary>历史检查记录（供 evidence / UI 展示"曾差 N 次就成功"）。</summary>
        public List<CheckRecord> Records { get; set; } = new List<CheckRecord>();

        public CheckProgress() { }

        public CheckProgress(int required, CheckAnchor anchor)
        {
            Required = required;
            Anchor = anchor;
        }

        public bool IsComplete { get { return Current >= Required; } }

        /// <summary>进度比例（0-1），供 UI 进度条。</summary>
        public double Ratio
        {
            get { return Required <= 0 ? 0.0 : (double)Current / Required; }
        }

        public CheckProgress Clone()
        {
            var p = new CheckProgress
            {
                Current = Current,
                Required = Required,
                LastOutcome = LastOutcome,
                Anchor = Anchor == null ? null : Anchor.Clone(),
                Records = new List<CheckRecord>(),
            };
            if (Records != null)
            {
                for (int i = 0; i < Records.Count; i++)
                {
                    p.Records.Add(Records[i] == null ? null : Records[i].Clone());
                }
            }
            return p;
        }
    }

    /// <summary>单次检查记录（ADR-0008 D7 evidence）。</summary>
    public class CheckRecord
    {
        /// <summary>检查发生的绝对 tick。</summary>
        public int Tick { get; set; }

        /// <summary>检查前的进度。</summary>
        public int ProgressBefore { get; set; }

        /// <summary>检查后的进度。</summary>
        public int ProgressAfter { get; set; }

        public CheckOutcome Outcome { get; set; }

        /// <summary>导致失败的条件 id（evidence，供因果链 UI 与 bug 复现）。</summary>
        public string FailedConditionId { get; set; }

        /// <summary>失败时的实际值（人类可读）。</summary>
        public string ActualValue { get; set; }

        public CheckRecord() { }

        public CheckRecord(int tick, int before, int after, CheckOutcome outcome)
        {
            Tick = tick;
            ProgressBefore = before;
            ProgressAfter = after;
            Outcome = outcome;
        }

        public CheckRecord Clone()
        {
            return new CheckRecord
            {
                Tick = Tick,
                ProgressBefore = ProgressBefore,
                ProgressAfter = ProgressAfter,
                Outcome = Outcome,
                FailedConditionId = FailedConditionId,
                ActualValue = ActualValue,
            };
        }
    }

    /// <summary>
    /// 事件骨架（ADR-0008 D1）。决议携带的"到期后实例化成什么"的模板。
    /// </summary>
    public class EventSkeleton
    {
        /// <summary>事件类型（对应 ImpactType 或自定义）。</summary>
        public string EventType { get; set; }

        /// <summary>发生地。</summary>
        public GeoRef Geo { get; set; }

        /// <summary>机密程度 0-4（ADR-0006 D4）。</summary>
        public int Secrecy { get; set; }

        /// <summary>客观级别 0-5（与原五档涟漪对齐）。</summary>
        public int Level { get; set; }

        /// <summary>描述（展示用）。</summary>
        public string Description { get; set; }

        public EventSkeleton Clone()
        {
            return new EventSkeleton
            {
                EventType = EventType,
                Geo = Geo == null ? null : Geo.Clone(),
                Secrecy = Secrecy,
                Level = Level,
                Description = Description,
            };
        }
    }

    /// <summary>地理引用（复用 ADR-0006 D1 的 GeoRef 概念）。</summary>
    public class GeoRef
    {
        /// <summary>地点 id（城市 / 区域）。</summary>
        public string PlaceId { get; set; }

        /// <summary>影响半径（公里）。</summary>
        public double RadiusKm { get; set; }

        public GeoRef() { }

        public GeoRef(string placeId, double radiusKm)
        {
            PlaceId = placeId;
            RadiusKm = radiusKm;
        }

        public GeoRef Clone()
        {
            return new GeoRef(PlaceId, RadiusKm);
        }
    }

    /// <summary>
    /// 决议（ADR-0008 D1 阶段 1）。
    ///
    /// 这是**决策的产出**——投票完了之后那个东西以什么形态进入世界。
    /// "tick 1.1 定的"= ResolvedTick；"tick 1.4 发生"= ScheduledTick。
    /// </summary>
    public class Resolution
    {
        /// <summary>单调递增，全局唯一（承 ADR-0004 D1 的 Id 单调性）。</summary>
        public int Id { get; set; }

        /// <summary>决议 tick（"tick 1.1 定的"）。绝对 tick。</summary>
        public int ResolvedTick { get; set; }

        /// <summary>预定发生 tick（"定在 tick 1.4"）。绝对 tick。</summary>
        public int ScheduledTick { get; set; }

        /// <summary>属性 2：发起人。</summary>
        public SubjectRef Initiator { get; set; }

        /// <summary>属性 3：目标人（多目标，可为空 = 无特定目标）。</summary>
        public List<TargetRef> Targets { get; set; } = new List<TargetRef>();

        /// <summary>属性 4：发生条件。</summary>
        public ConditionSet Conditions { get; set; }

        /// <summary>属性 5：检查进度（null = 无周期性检查）。</summary>
        public CheckProgress Progress { get; set; }

        /// <summary>到期后实例化成什么事件。</summary>
        public EventSkeleton Skeleton { get; set; }

        /// <summary>决议产出（Passed / Rejected / DictatorshipBacklash，承 ADR-0007 D3）。</summary>
        public ResolutionOutcome Outcome { get; set; }

        /// <summary>当前状态。</summary>
        public ResolutionStatus Status { get; set; } = ResolutionStatus.Waiting;

        /// <summary>决议时的机密度快照（ADR-0008 D8.7）。</summary>
        public int SecrecyAtResolution { get; set; }

        /// <summary>
        /// 优先级（ADR-0008 D8.1）。
        /// <para>
        /// 5 档离散枚举（见 <see cref="PriorityLevel"/>）：
        /// Critical / High / Medium / Low / Minimal。
        /// <b>不允许跨档插值</b>，引擎在 <see cref="EventEngine.SubmitResolution"/>
        /// 入口处做范围守卫。默认 = <see cref="PriorityLevel.Medium"/>。
        /// </para>
        /// <para>
        /// 用途：① 闸门满时谁被挤掉（ADR-0008 D8.1 原句）；
        /// ② 同 tick 排序键第 2 级（<see cref="EventEngine.ComparePendingStable"/>）。
        /// </para>
        /// </summary>
        public PriorityLevel Priority { get; set; } = PriorityLevel.Medium;

        /// <summary>可否被更高优先级事件中断（ADR-0008 D8.2）。</summary>
        public bool Interruptible { get; set; } = true;

        /// <summary>可逆性等级（ADR-0008 D8.4）。把公理 5 从全时态收窄到已发生态。</summary>
        public Reversibility Reversibility { get; set; } = Reversibility.Reversible;

        /// <summary>父事件（因果链）。</summary>
        public List<int> CauseIds { get; set; } = new List<int>();

        /// <summary>被哪个新决议取代（D7.5：二次确认产出新决议）。</summary>
        public int SupersededBy { get; set; } = -1;

        /// <summary>终结者（ADR-0008 D8.8）。Triggered by 系统 / Cancelled by X / Expired by 超期。</summary>
        public string ClosedBy { get; set; }

        /// <summary>证据链（ADR-0008 D8.5）。哪个条件值导致了这个结局。</summary>
        public ConditionEvidence Evidence { get; set; }

        /// <summary>世界史节点 id（决议写入世界史时的记录）。</summary>
        public int HistoryNodeId { get; set; } = -1;

        /// <summary>玩家可见性（ADR-0008 D8.3）。</summary>
        public ResolutionVisibility Visibility { get; set; } = ResolutionVisibility.Full;

        public Resolution() { }

        /// <summary>深拷贝（承 ADR-0004 D1 + control-manifest §九 禁浅拷贝）。</summary>
        public Resolution Clone()
        {
            var r = new Resolution
            {
                Id = Id,
                ResolvedTick = ResolvedTick,
                ScheduledTick = ScheduledTick,
                Initiator = Initiator == null ? null : Initiator.Clone(),
                Conditions = Conditions == null ? null : Conditions.Clone(),
                Progress = Progress == null ? null : Progress.Clone(),
                Skeleton = Skeleton == null ? null : Skeleton.Clone(),
                Outcome = Outcome,
                Status = Status,
                SecrecyAtResolution = SecrecyAtResolution,
                Priority = Priority,
                Interruptible = Interruptible,
                Reversibility = Reversibility,
                CauseIds = new List<int>(CauseIds ?? new List<int>()),
                SupersededBy = SupersededBy,
                ClosedBy = ClosedBy,
                Evidence = Evidence == null ? null : Evidence.Clone(),
                HistoryNodeId = HistoryNodeId,
                Visibility = Visibility,
                Targets = new List<TargetRef>(),
            };
            if (Targets != null)
            {
                for (int i = 0; i < Targets.Count; i++)
                {
                    r.Targets.Add(Targets[i] == null ? null : Targets[i].Clone());
                }
            }
            return r;
        }
    }

    /// <summary>决议产出（承 ADR-0007 D3）。</summary>
    public enum ResolutionOutcome
    {
        Passed,
        Rejected,

        /// <summary>玩家强行 0 票方案（ADR-0007 D4）。</summary>
        DictatorshipBacklash,
    }

    /// <summary>可逆性等级（ADR-0008 D8.4）。</summary>
    public enum Reversibility
    {
        /// <summary>未发生，可撤销。（世界史保护的是"发生过的事"）</summary>
        Reversible,

        /// <summary>已落地，永不可撤（受公理 5 保护）。</summary>
        Irreversible,
    }

    /// <summary>玩家可见性（ADR-0008 D8.3）。</summary>
    public enum ResolutionVisibility
    {
        /// <summary>决议可见 / 进度可见 / 条件明细需情报。建议默认。</summary>
        Full,

        /// <summary>仅"有这个决议"可见，进度与条件均需情报。</summary>
        ExistenceOnly,

        /// <summary>完全不可见（如 AI 势力的秘密决议）。</summary>
        Hidden,
    }

    /// <summary>证据链（ADR-0008 D8.5）。</summary>
    public class ConditionEvidence
    {
        /// <summary>导致结局的条件 id。</summary>
        public string ConditionId { get; set; }

        /// <summary>该条件的期望值（人类可读）。</summary>
        public string Expected { get; set; }

        /// <summary>实际值（人类可读）。</summary>
        public string Actual { get; set; }

        /// <summary>额外说明。</summary>
        public string Note { get; set; }

        public ConditionEvidence() { }

        public ConditionEvidence(string conditionId, string expected, string actual)
        {
            ConditionId = conditionId;
            Expected = expected;
            Actual = actual;
        }

        public ConditionEvidence Clone()
        {
            return new ConditionEvidence
            {
                ConditionId = ConditionId,
                Expected = Expected,
                Actual = Actual,
                Note = Note,
            };
        }
    }
}

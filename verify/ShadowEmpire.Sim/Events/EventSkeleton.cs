using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // ADR-0008 · 事件骨架与"决策→发生"管道
    //
    // 三段管道：
    //   Resolution（决议）→ PendingOccurrence（计划态·可撤销）→ OccurredEvent（已发生）
    //
    // 时间单位：一律 int tick（ADR-0001）。tick 单调递增、无物理长度。
    //
    // 2026-XX 抽象清理（最深层）：
    //   * RefKind / TargetRef / TargetRole / SubjectRef → 全部删除，统一为 ITarget { string Id }
    //   * RetractionTrigger 5 档枚举 + ITargetStateProvider 接缝 → 删除（引擎不评估 target 是否有效）
    //   * PlayerConfirmation / VoteRequirement / ConfirmationRoute → 删除（玩家投票是游戏逻辑）
    //   * RevalidationMode / ConditionMode / ConditionOp → 删除（条件只求值一次，不重算）
    //   * CheckAnchor / CheckProgress / CheckRecord → 删除（检查点进度是游戏逻辑）
    //   引擎只剩"决议 → 计划态 → 已发生事件"三段管道。
    // ============================================================================

    /// <summary>
    /// 决议状态机（ADR-0008 D1）。
    /// </summary>
    public enum ResolutionStatus
    {
        /// <summary>待执行（等待 scheduledTick）。</summary>
        Waiting,

        /// <summary>已落地。</summary>
        Triggered,

        /// <summary>已撤销。</summary>
        Cancelled,
    }

    /// <summary>
    /// 路径式条件（ADR-0008 D6 · 2026-XX 更名）。
    ///
    /// 旧名 Condition。接口化重构后：
    ///   * 条件本体是接口 <see cref="ICondition"/>（IsMatch / Id / Describe）
    ///   * 路径式实现迁至 <see cref="PathCondition"/>（见 PathCondition.cs）
    /// </summary>
    public class Condition : PathCondition
    {
        public Condition() : base() { }

        public Condition(string id, string subjectPath, ConditionOp op, params double[] operand)
            : base(id, subjectPath, op, operand) { }
    }

    /// <summary>
    /// 条件算子（ADR-0008 D6 · 引擎机制层）。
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
    /// 条件集（ADR-0008 D6 · 2026-XX 简化）。
    ///
    /// <para>
    /// <b>仅在 SubmitResolution 时刻检查一次</b>（引擎不重算）。
    /// 引擎负责语义：Mode.All/Any/Custom + 短路。条件是否满足由 <see cref="WorldContext"/>
    /// 查询世界状态 —— 优先走调用方注入的 <see cref="IFieldBinder"/>（强类型、零反射），
    /// 未注入时回退 <see cref="WorldStateReader"/> 的反射路径。
    /// </para>
    /// </summary>
    public class ConditionSet
    {
        public ConditionMode Mode { get; set; } = ConditionMode.All;

        public List<ICondition> Conditions { get; set; } = new List<ICondition>();

        /// <summary>
        /// [已废弃 · 2026-XX] 自定义模式的布尔组合表达式字符串。
        /// 字段保留仅为兼容旧 JSON 反序列化，不再参与求值。
        /// </summary>
        public string CustomExpression { get; set; }

        public ConditionSet Clone()
        {
            return new ConditionSet
            {
                Mode = Mode,
                CustomExpression = CustomExpression,
                Conditions = new List<ICondition>(Conditions ?? new List<ICondition>()),
            };
        }
    }

    /// <summary>
    /// 条件模式（ADR-0008 D6 · 引擎机制层）。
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
    /// 事件骨架（ADR-0008 D1）。决议携带的"到期后实例化成什么"的模板。
    /// </summary>
    public class EventSkeleton
    {
        public string EventType { get; set; }
        public GeoRef Geo { get; set; }
        public int Secrecy { get; set; }
        public int Level { get; set; }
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

    /// <summary>地理引用（ADR-0006 D1）。</summary>
    public class GeoRef
    {
        public string PlaceId { get; set; }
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
    /// 这是决策的产出 —— 投票完了之后那个东西以什么形态进入世界。
    /// "tick 1.1 定的"= ResolvedTick；"tick 1.4 发生"= ScheduledTick。
    /// </summary>
    public class Resolution
    {
        public int Id { get; set; }
        public int ResolvedTick { get; set; }
        public int ScheduledTick { get; set; }
        public ITarget Initiator { get; set; }
        public List<ITarget> Targets { get; set; } = new List<ITarget>();
        public ConditionSet Conditions { get; set; }
        public EventSkeleton Skeleton { get; set; }
        public ResolutionOutcome Outcome { get; set; }
        public ResolutionStatus Status { get; set; } = ResolutionStatus.Waiting;
        public int SecrecyAtResolution { get; set; }
        public List<int> Causes { get; set; } = new List<int>();
        public string ClosedBy { get; set; }
        public ConditionEvidence Evidence { get; set; }
        public int HistoryNodeId { get; set; } = -1;

        public Resolution() { }

        public Resolution Clone()
        {
            return new Resolution
            {
                Id = Id,
                ResolvedTick = ResolvedTick,
                ScheduledTick = ScheduledTick,
                Initiator = Initiator,
                Conditions = Conditions == null ? null : Conditions.Clone(),
                Skeleton = Skeleton == null ? null : Skeleton.Clone(),
                Outcome = Outcome,
                Status = Status,
                SecrecyAtResolution = SecrecyAtResolution,
                Causes = new List<int>(Causes ?? new List<int>()),
                ClosedBy = ClosedBy,
                Evidence = Evidence == null ? null : Evidence.Clone(),
                HistoryNodeId = HistoryNodeId,
                Targets = new List<ITarget>(Targets ?? new List<ITarget>()),
            };
        }
    }

    /// <summary>决议产出（承 ADR-0007 D3）。</summary>
    public enum ResolutionOutcome
    {
        Passed,
        Rejected,
    }

    /// <summary>证据链（ADR-0008 D8.5）。</summary>
    public class ConditionEvidence
    {
        public string ConditionId { get; set; }
        public string Expected { get; set; }
        public string Actual { get; set; }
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